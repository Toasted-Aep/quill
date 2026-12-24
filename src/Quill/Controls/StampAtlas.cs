using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace Quill.Controls;

/// <summary>
/// Procedural stamp sprite sheet generated in pure C# at start-up and uploaded
/// once per <see cref="CanvasDevice"/> for <see cref="CanvasSpriteBatch"/>.
///
/// <para>Layout: 8 columns x 4 rows of 64x64 cells (512x256, 512 KB BGRA8
/// premultiplied white). Each cell keeps a 3 px transparent gutter so linear
/// sampling never bleeds across neighbours:
/// <list type="bullet">
/// <item>0..15: 16 irregular 6..9-corner blobs for Charcoal smudge and grain</item>
/// <item>16..23: 8 elongated graphite flakes for Pencil</item>
/// <item>24..27: 4 soft radial gradient dabs for Airbrush</item>
/// <item>28..31: 4 crisp anti-aliased specks for Charcoal dust and Airbrush spray</item>
/// </list></para>
/// </summary>
public static class StampAtlas
{
    public const int Columns = 8;
    public const int Rows = 4;
    public const int CellCount = Columns * Rows;
    public const int CellSize = 64;
    public const int Width = Columns * CellSize;
    public const int Height = Rows * CellSize;
    public const float UnitRadius = 26f;

    public const int BlobStart = 0;
    public const int BlobCount = 16;
    public const int FlakeStart = 16;
    public const int FlakeCount = 8;
    public const int SoftDabStart = 24;
    public const int SoftDabCount = 4;
    public const int DotStart = 28;
    public const int DotCount = 4;

    public static readonly Vector2 CenterOrigin = new(CellSize * 0.5f, CellSize * 0.5f);

    private static readonly byte[] Pixels = BuildAtlasPixels();
    private static readonly Rect[] CellRects = BuildCellRects();
    private static readonly object Sync = new();
    private static readonly ConditionalWeakTable<CanvasDevice, CanvasBitmap> ByDevice = new();

    public static ReadOnlySpan<byte> RawPixels => Pixels;

    public static Rect SourceRect(int cellIndex) => CellRects[cellIndex & (CellCount - 1)];

    public static int CachedDeviceCount
    {
        get
        {
            lock (Sync)
            {
                int count = 0;
                foreach (var _ in ByDevice) count++;
                return count;
            }
        }
    }

    public static CanvasBitmap GetBitmap(ICanvasResourceCreator rc)
    {
        var dev = rc.Device;
        lock (Sync)
        {
            if (ByDevice.TryGetValue(dev, out var existing))
                return existing;
            var created = CanvasBitmap.CreateFromBytes(
                dev, Pixels, Width, Height,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f, CanvasAlphaMode.Premultiplied);
            ByDevice.AddOrUpdate(dev, created);
            return created;
        }
    }

    /// <summary>
    /// Evicts the cached atlas entry for <paramref name="lostDevice"/> (or all entries
    /// when <c>null</c>) on Win2D device recovery (<c>NewDevice</c>). Entries are
    /// detached without forcibly disposing a bitmap another device or background thread
    /// (e.g. <c>ThumbnailCache</c>) may still be drawing from.
    /// </summary>
    public static void Invalidate(CanvasDevice? lostDevice = null)
    {
        lock (Sync)
        {
            if (lostDevice != null)
                ByDevice.Remove(lostDevice);
            else
                ByDevice.Clear();
        }
        WatercolorAtlas.Invalidate(lostDevice);
        BrushHairAtlas.Invalidate(lostDevice);
    }

    private static Rect[] BuildCellRects()
    {
        var rects = new Rect[CellCount];
        for (int i = 0; i < CellCount; i++)
        {
            int col = i % Columns;
            int row = i / Columns;
            rects[i] = new Rect(col * CellSize, row * CellSize, CellSize, CellSize);
        }
        return rects;
    }

    private static byte[] BuildAtlasPixels()
    {
        var buf = new byte[Width * Height * 4];
        uint rng = 0x9E3779B9u;
        float Next()
        {
            rng += 0x6D2B79F5u;
            uint z = rng;
            z = (z ^ (z >> 15)) * (z | 1u);
            z ^= z + (z ^ (z >> 7)) * (z | 61u);
            return ((z ^ (z >> 14)) >> 8) * (1f / 16777216f);
        }

        // 0..15: irregular blobs (aspect 1.0..1.3)
        for (int i = 0; i < BlobCount; i++)
        {
            float aspect = 1.0f + 0.28f * Next();
            RasterizePolygonCell(buf, BlobStart + i, 6 + (int)(Next() * 4f), aspect, 18f, Next, microGrain: true);
        }

        // 16..23: elongated graphite flakes (aspect ~1.65..1.85 along X, narrower Y)
        for (int i = 0; i < FlakeCount; i++)
        {
            float aspect = 1.62f + 0.24f * Next();
            RasterizePolygonCell(buf, FlakeStart + i, 7 + (int)(Next() * 3f), aspect, 15.5f, Next, microGrain: true);
        }

        // 24..27: soft radial dabs
        for (int i = 0; i < SoftDabCount; i++)
        {
            RasterizeSoftDabCell(buf, SoftDabStart + i, i, Next);
        }

        // 28..31: crisp/soft specks
        for (int i = 0; i < DotCount; i++)
        {
            RasterizeDotCell(buf, DotStart + i, 24f - i * 1.5f);
        }

        return buf;
    }

    private static void RasterizePolygonCell(byte[] buf, int cell, int corners, float aspectX, float baseR,
        Func<float> next, bool microGrain)
    {
        Span<Vector2> poly = stackalloc Vector2[12];
        int k = Math.Clamp(corners, 6, 10);
        float maxExtent = 1f;
        for (int i = 0; i < k; i++)
        {
            float th = (float)i / k * MathF.Tau + (next() - 0.5f) * 0.45f;
            float rr = baseR * (0.58f + 0.68f * next());
            float px = MathF.Cos(th) * rr * aspectX;
            float py = MathF.Sin(th) * rr;
            poly[i] = new Vector2(px, py);
            maxExtent = MathF.Max(maxExtent, MathF.Max(MathF.Abs(px), MathF.Abs(py)));
        }

        // Fit inside SafeRadius (28 px) so a 4 px transparent gutter always remains
        const float safeLimit = 28f;
        if (maxExtent > safeLimit)
        {
            float scale = safeLimit / maxExtent;
            for (int i = 0; i < k; i++) poly[i] *= scale;
        }

        int ox = (cell % Columns) * CellSize;
        int oy = (cell / Columns) * CellSize;
        float cx = CellSize * 0.5f;
        float cy = CellSize * 0.5f;
        uint cellSeed = (uint)(cell * 747796405 + 2891336453);

        for (int py = 3; py < CellSize - 3; py++)
        {
            for (int px = 3; px < CellSize - 3; px++)
            {
                int inside = 0;
                for (int sy = 0; sy < 4; sy++)
                {
                    float y = py + (sy + 0.5f) * 0.25f - cy;
                    for (int sx = 0; sx < 4; sx++)
                    {
                        float x = px + (sx + 0.5f) * 0.25f - cx;
                        if (PointInPolygon(poly[..k], x, y)) inside++;
                    }
                }
                if (inside == 0) continue;

                float cov = inside * (1f / 16f);
                if (microGrain)
                {
                    uint h = cellSeed ^ (uint)(px * 374761393 + py * 668265263);
                    h = (h ^ (h >> 13)) * 1274126177u;
                    float m = ((h >> 16) & 0xFF) * (1f / 255f);
                    cov *= 0.84f + 0.16f * m;
                }
                WritePremulWhite(buf, ox + px, oy + py, cov);
            }
        }
    }

    private static void RasterizeSoftDabCell(byte[] buf, int cell, int variant, Func<float> next)
    {
        int ox = (cell % Columns) * CellSize;
        int oy = (cell / Columns) * CellSize;
        float cx = CellSize * 0.5f;
        float cy = CellSize * 0.5f;
        float ph = next() * MathF.Tau;
        float wobAmt = variant == 0 ? 0f : 0.05f * variant;

        for (int py = 2; py < CellSize - 2; py++)
        {
            for (int px = 2; px < CellSize - 2; px++)
            {
                float dx = px + 0.5f - cx;
                float dy = py + 0.5f - cy;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                if (wobAmt > 0f && r > 0.5f)
                {
                    float ang = MathF.Atan2(dy, dx);
                    r *= 1f + wobAmt * MathF.Sin(ang * 3f + ph);
                }
                float t = r / UnitRadius;
                if (t >= 1f) continue;

                // Matches softDab radial falloff: 1.0 at centre, ~0.55 at 0.55, 0 at 1.0
                float u = 1f - t;
                float cov = u * u * (2.2f - 1.2f * u);
                WritePremulWhite(buf, ox + px, oy + py, Math.Clamp(cov, 0f, 1f));
            }
        }
    }

    private static void RasterizeDotCell(byte[] buf, int cell, float radius)
    {
        int ox = (cell % Columns) * CellSize;
        int oy = (cell / Columns) * CellSize;
        float cx = CellSize * 0.5f;
        float cy = CellSize * 0.5f;

        for (int py = 3; py < CellSize - 3; py++)
        {
            for (int px = 3; px < CellSize - 3; px++)
            {
                float dx = px + 0.5f - cx;
                float dy = py + 0.5f - cy;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                float cov = Math.Clamp(radius + 0.6f - d, 0f, 1f);
                if (cov <= 0f) continue;
                WritePremulWhite(buf, ox + px, oy + py, cov);
            }
        }
    }

    private static bool PointInPolygon(ReadOnlySpan<Vector2> poly, float x, float y)
    {
        bool inside = false;
        int n = poly.Length;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var pi = poly[i];
            var pj = poly[j];
            if (((pi.Y > y) != (pj.Y > y)) &&
                (x < (pj.X - pi.X) * (y - pi.Y) / (pj.Y - pi.Y) + pi.X))
            {
                inside = !inside;
            }
        }
        return inside;
    }

    private static void WritePremulWhite(byte[] buf, int x, int y, float alpha)
    {
        byte v = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
        int idx = (y * Width + x) * 4;
        buf[idx] = v;       // B
        buf[idx + 1] = v;   // G
        buf[idx + 2] = v;   // R
        buf[idx + 3] = v;   // A
    }
}

/// <summary>
/// Inverted-coverage dab atlas for Watercolor wet-fringe accumulation via
/// <see cref="CanvasBlend.Min"/> (De Morgan max accumulation: <c>max(A,B) = 1 - min(1-A, 1-B)</c>).
///
/// <para>Layout: 4 organic shapes x 32 pressure-strength tiers of 64x64 cells (256x2048, 2 MB BGRA8
/// with <c>A = 255</c> everywhere so premultiplication never distorts R/G channels and every 3 px
/// cell gutter holds <c>(255,255,255,255)</c>, the identity element for <see cref="CanvasBlend.Min"/>):
/// <list type="bullet">
/// <item><b>R channel:</b> <c>1 - discProfile(r)</c>, full <c>[0..1]</c> smooth radial falloff
/// independent of pressure so the wet fringe always tracks the stroke's true outer boundary.</item>
/// <item><b>G channel:</b> <c>1 - tierStrength * fullMask(r)</c>, smoothly encoding pressure-driven
/// pigment concentration across 32 tiers (0.25..1.00).</item>
/// </list></para>
/// </summary>
public static class WatercolorAtlas
{
    public const int ShapeCount = 4;
    public const int TierCount = 32;
    public const int CellSize = 64;
    public const int Width = ShapeCount * CellSize;
    public const int Height = TierCount * CellSize;
    public const float UnitRadius = 26f;

    public static readonly Vector2 CenterOrigin = new(CellSize * 0.5f, CellSize * 0.5f);

    private static readonly byte[] Pixels = BuildPixels();
    private static readonly Rect[] CellRects = BuildCellRects();
    private static readonly object Sync = new();
    private static readonly ConditionalWeakTable<CanvasDevice, CanvasBitmap> ByDevice = new();

    public static Rect SourceRect(int shape, int tier)
    {
        int s = shape & (ShapeCount - 1);
        int t = Math.Clamp(tier, 0, TierCount - 1);
        return CellRects[t * ShapeCount + s];
    }

    public static CanvasBitmap GetBitmap(ICanvasResourceCreator rc)
    {
        var dev = rc.Device;
        lock (Sync)
        {
            if (ByDevice.TryGetValue(dev, out var existing))
                return existing;
            var created = CanvasBitmap.CreateFromBytes(
                dev, Pixels, Width, Height,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f, CanvasAlphaMode.Premultiplied);
            ByDevice.AddOrUpdate(dev, created);
            return created;
        }
    }

    public static void Invalidate(CanvasDevice? lostDevice = null)
    {
        lock (Sync)
        {
            if (lostDevice != null) ByDevice.Remove(lostDevice);
            else ByDevice.Clear();
        }
    }

    private static Rect[] BuildCellRects()
    {
        var rects = new Rect[ShapeCount * TierCount];
        for (int t = 0; t < TierCount; t++)
            for (int s = 0; s < ShapeCount; s++)
                rects[t * ShapeCount + s] = new Rect(s * CellSize, t * CellSize, CellSize, CellSize);
        return rects;
    }

    private static byte[] BuildPixels()
    {
        var buf = new byte[Width * Height * 4];
        // Fill entire buffer with opaque white (1,1,1,1) = Min-blend identity (0 coverage)
        Array.Fill(buf, (byte)255);

        float[] ph1 = { 0.3f, 1.9f, 4.1f, 5.4f };
        float[] ph2 = { 1.1f, 3.5f, 0.7f, 2.8f };
        float[] wob = { 0.025f, 0.055f, 0.075f, 0.105f };

        float cx = CellSize * 0.5f;
        float cy = CellSize * 0.5f;

        // Precompute radial cov and fullMask per shape (4 x 64 x 64)
        var shapeCov = new float[ShapeCount][];
        var shapeMask = new float[ShapeCount][];
        for (int s = 0; s < ShapeCount; s++)
        {
            var covArr = new float[CellSize * CellSize];
            var maskArr = new float[CellSize * CellSize];
            for (int py = 3; py < CellSize - 3; py++)
            {
                for (int px = 3; px < CellSize - 3; px++)
                {
                    float dx = px + 0.5f - cx;
                    float dy = py + 0.5f - cy;
                    float r = MathF.Sqrt(dx * dx + dy * dy);
                    if (r > 0.5f)
                    {
                        float ang = MathF.Atan2(dy, dx);
                        float w = wob[s] * (0.62f * MathF.Sin(ang * 3f + ph1[s]) + 0.38f * MathF.Sin(ang * 5f + ph2[s]));
                        r *= 1f + w;
                    }
                    float u = r / UnitRadius;
                    if (u >= 1f) continue;

                    // R coverage profile: 1.0 in inner core (u <= 0.30), smooth cubic falloff to 0 at u = 1.0
                    float tCov = Math.Clamp((1f - u) / 0.70f, 0f, 1f);
                    float cov = tCov * tCov * (3f - 2f * tCov);

                    // G envelope mask: smooth roll-off across outer half so pressure transitions inside a
                    // self-overlapping scribble blend gently without hard rings
                    float tMask = Math.Clamp((1f - u) / 0.55f, 0f, 1f);
                    float mask = tMask * tMask * (3f - 2f * tMask);

                    int k = py * CellSize + px;
                    covArr[k] = cov;
                    maskArr[k] = mask;
                }
            }
            shapeCov[s] = covArr;
            shapeMask[s] = maskArr;
        }

        for (int tier = 0; tier < TierCount; tier++)
        {
            float strength = 0.25f + 0.75f * (tier / (float)(TierCount - 1));
            int oy = tier * CellSize;
            for (int s = 0; s < ShapeCount; s++)
            {
                int ox = s * CellSize;
                var covArr = shapeCov[s];
                var maskArr = shapeMask[s];
                for (int py = 3; py < CellSize - 3; py++)
                {
                    for (int px = 3; px < CellSize - 3; px++)
                    {
                        int k = py * CellSize + px;
                        float cov = covArr[k];
                        float mask = maskArr[k];
                        if (cov <= 0f && mask <= 0f) continue;
                        byte invR = (byte)Math.Clamp((int)MathF.Round((1f - cov) * 255f), 0, 255);
                        byte invG = (byte)Math.Clamp((int)MathF.Round((1f - strength * mask) * 255f), 0, 255);
                        int idx = ((oy + py) * Width + (ox + px)) * 4;
                        buf[idx] = 255;       // B
                        buf[idx + 1] = invG;  // G
                        buf[idx + 2] = invR;  // R
                        buf[idx + 3] = 255;   // A (opaque)
                    }
                }
            }
        }
        return buf;
    }
}

/// <summary>
/// Elongated tapered bristle-hair sprite sheet for <see cref="BrushLook"/> so isotropic scaling
/// combined with <c>Rotation = strokeAngle</c> aligns every hair filament cleanly along the stroke
/// tangent in both Win2D <see cref="CanvasSpriteBatch"/> and Direct2D <c>ID2D1SpriteBatch</c>.
///
/// <para>Layout: 4 columns x 2 rows of 64x64 cells (256x128, 128 KB BGRA8 premul white, 3 px gutter):
/// <list type="bullet">
/// <item>0..3: silky soft-edged tapered hairs (wide body to fine strand, aspect 3.2:1 to 7.5:1)</item>
/// <item>4..5: crisp fine ink hairs (aspect 5.5:1 and 8:1)</item>
/// <item>6..7: multi-filament bristle clusters (parallel micro-hairs along X)</item>
/// </list></para>
/// </summary>
public static class BrushHairAtlas
{
    public const int Columns = 4;
    public const int Rows = 2;
    public const int CellCount = Columns * Rows;
    public const int CellSize = 64;
    public const int Width = Columns * CellSize;
    public const int Height = Rows * CellSize;
    public const float UnitHalfLen = 25f;

    public static readonly Vector2 CenterOrigin = new(CellSize * 0.5f, CellSize * 0.5f);

    private static readonly byte[] Pixels = BuildPixels();
    private static readonly Rect[] CellRects = BuildCellRects();
    private static readonly object Sync = new();
    private static readonly ConditionalWeakTable<CanvasDevice, CanvasBitmap> ByDevice = new();

    public static Rect SourceRect(int cell) => CellRects[cell & (CellCount - 1)];

    public static CanvasBitmap GetBitmap(ICanvasResourceCreator rc)
    {
        var dev = rc.Device;
        lock (Sync)
        {
            if (ByDevice.TryGetValue(dev, out var existing))
                return existing;
            var created = CanvasBitmap.CreateFromBytes(
                dev, Pixels, Width, Height,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f, CanvasAlphaMode.Premultiplied);
            ByDevice.AddOrUpdate(dev, created);
            return created;
        }
    }

    public static void Invalidate(CanvasDevice? lostDevice = null)
    {
        lock (Sync)
        {
            if (lostDevice != null) ByDevice.Remove(lostDevice);
            else ByDevice.Clear();
        }
    }

    private static Rect[] BuildCellRects()
    {
        var rects = new Rect[CellCount];
        for (int i = 0; i < CellCount; i++)
            rects[i] = new Rect((i % Columns) * CellSize, (i / Columns) * CellSize, CellSize, CellSize);
        return rects;
    }

    private static byte[] BuildPixels()
    {
        var buf = new byte[Width * Height * 4];
        float cx = CellSize * 0.5f;
        float cy = CellSize * 0.5f;

        void WriteCell(int cell, Func<float, float, float> eval)
        {
            int ox = (cell % Columns) * CellSize;
            int oy = (cell / Columns) * CellSize;
            for (int py = 3; py < CellSize - 3; py++)
            {
                for (int px = 3; px < CellSize - 3; px++)
                {
                    float cov = Math.Clamp(eval(px + 0.5f - cx, py + 0.5f - cy), 0f, 1f);
                    if (cov <= 0f) continue;
                    byte v = (byte)Math.Clamp((int)MathF.Round(cov * 255f), 0, 255);
                    int idx = ((oy + py) * Width + (ox + px)) * 4;
                    buf[idx] = v; buf[idx + 1] = v; buf[idx + 2] = v; buf[idx + 3] = v;
                }
            }
        }

        static float TaperedStrand(float dx, float dy, float halfLen, float halfThick, float softness)
        {
            float ux = MathF.Abs(dx) / halfLen;
            if (ux >= 1f) return 0f;
            float taper = MathF.Sqrt(MathF.Max(0f, 1f - ux * ux));
            float localHalfY = MathF.Max(0.4f, halfThick * (0.25f + 0.75f * taper));
            float uy = MathF.Abs(dy) / localHalfY;
            if (uy >= 1f) return 0f;
            float ex = 1f - ux;
            float ey = 1f - uy;
            float fx = Math.Clamp(ex / MathF.Max(0.08f, softness), 0f, 1f);
            float fy = Math.Clamp(ey / MathF.Max(0.08f, softness), 0f, 1f);
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            return fx * fy;
        }

        // 0..3: silky soft tapered hairs (wide body to fine filament)
        WriteCell(0, (dx, dy) => TaperedStrand(dx, dy, 25f, 11.5f, 0.70f));
        WriteCell(1, (dx, dy) => TaperedStrand(dx, dy, 25f, 7.2f, 0.65f));
        WriteCell(2, (dx, dy) => TaperedStrand(dx, dy, 25f, 4.6f, 0.60f));
        WriteCell(3, (dx, dy) => TaperedStrand(dx, dy, 25f, 3.0f, 0.55f));

        // 4..5: crisp tapered ink filaments
        WriteCell(4, (dx, dy) => TaperedStrand(dx, dy, 24f, 4.2f, 0.30f));
        WriteCell(5, (dx, dy) => TaperedStrand(dx, dy, 25f, 2.6f, 0.28f));

        // 6..7: multi-filament parallel bristle clusters
        WriteCell(6, (dx, dy) =>
        {
            float c0 = TaperedStrand(dx, dy - 5.2f, 23f, 2.4f, 0.45f);
            float c1 = TaperedStrand(dx + 1.5f, dy, 25f, 2.8f, 0.45f);
            float c2 = TaperedStrand(dx - 1.2f, dy + 5.0f, 22f, 2.3f, 0.45f);
            return MathF.Max(c0, MathF.Max(c1, c2));
        });
        WriteCell(7, (dx, dy) =>
        {
            float c0 = TaperedStrand(dx - 1.0f, dy - 7.0f, 22f, 1.9f, 0.40f);
            float c1 = TaperedStrand(dx + 1.0f, dy - 2.3f, 25f, 2.2f, 0.40f);
            float c2 = TaperedStrand(dx - 0.5f, dy + 2.4f, 24f, 2.1f, 0.40f);
            float c3 = TaperedStrand(dx + 1.2f, dy + 7.2f, 21f, 1.8f, 0.40f);
            return MathF.Max(MathF.Max(c0, c1), MathF.Max(c2, c3));
        });

        return buf;
    }
}
