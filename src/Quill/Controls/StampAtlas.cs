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
