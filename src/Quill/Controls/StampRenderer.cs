using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Quill.Models;
using Quill.Services;
using Windows.Foundation;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// Procedural GPU stamp renderer on <see cref="CanvasSpriteBatch"/> (CONCEPTS-REF 63).
///
/// <para>Walks a stroke path by global arc-length multiples (<c>k * spacing</c>) and
/// derives a stateless random stream from <c>(stroke.Seed, k)</c> plus a backward
/// 3-point tangent window, so incremental wet stamping while drawing, full baking at
/// commit, and erased fragments carrying <see cref="PenStroke.ArcStart"/> emit the
/// exact same stamps at the exact same world coordinates.</para>
/// </summary>
public static class StampRenderer
{
    public const int PreviewSeed = PenRenderVersion.PreviewSeed;

    private static uint _seedCounter = (uint)Environment.TickCount ^ 0x9E3779B9u;

    public readonly record struct SpriteCmd(
        Vector2 Position,
        Rect SourceRect,
        Vector4 PremulTint,
        float Rotation,
        Vector2 Scale,
        float WorldRadius);

    public static int LatestRv(PenType pen) => PenRenderVersion.LatestRv(pen);
    public static bool UsesStampEngine(PenStroke s) => PenRenderVersion.UsesStampEngine(s);
    public static PenQualityLevel ParseQuality(string? value) => PenRenderVersion.ParseQuality(value);
    public static float MaxWidth(PenStroke s) => PenRenderVersion.MaxStampWidth(s);

    public static int NextSeed()
    {
        uint next = Interlocked.Add(ref _seedCounter, 0x9E3779B9u);
        next ^= next >> 16;
        next *= 0x85EBCA6Bu;
        next ^= next >> 13;
        int s = (int)(next & 0x7FFFFFFFu);
        return s == 0 ? 1 : s;
    }

    public static float PadFor(PenStroke s) => PadFor(s.Pen, s.Size);

    public static float PadFor(PenType pen, float size)
    {
        float sz = Math.Max(0.5f, size);
        return pen switch
        {
            PenType.Pencil => Math.Max(4f, sz * 1.8f + 4f),
            PenType.Charcoal => Math.Max(6f, sz * 3.2f + 6f),
            PenType.Airbrush => Math.Max(6f, sz * 2.5f + 6f),
            _ => Math.Max(4f, sz * 2.5f + 6f)
        };
    }

    public static float StampSpacing(PenStroke s, PenQualityLevel quality)
    {
        float sz = Math.Max(0.5f, s.Size);
        float qMul = quality switch
        {
            PenQualityLevel.Fast => 1.32f,
            PenQualityLevel.High => 0.85f,
            _ => 1.0f
        };
        return s.Pen switch
        {
            PenType.Pencil => Math.Max(0.5f, sz * 0.12f * qMul),
            PenType.Charcoal => Math.Max(0.65f, sz * 0.18f * qMul),
            PenType.Airbrush => Math.Max(0.65f, sz * 0.22f * qMul),
            _ => Math.Max(0.6f, sz * 0.16f * qMul)
        };
    }

    /// <summary>
    /// Emits deterministic sprites for points <c>[startPoint .. pointLimit - 1]</c>
    /// into <paramref name="dest"/>. When <paramref name="startPoint"/> is 0 and
    /// <paramref name="pointLimit"/> is 1, emits a single tap stamp; otherwise walks
    /// segments from <c>Math.Max(1, startPoint)</c> to <c>pointLimit - 1</c> starting
    /// at cumulative arc length <paramref name="startArc"/>.
    /// </summary>
    public static (int Stamps, int Sprites, float EndArc) CollectSprites(
        PenStroke s,
        Vector2 offset,
        int startPoint,
        int pointLimit,
        float startArc,
        Color color,
        float layerMul,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        var pts = s.Points;
        int n = Math.Min(pointLimit, pts.Count);
        if (n <= 0 || layerMul <= 0f) return (0, 0, startArc);

        float op = Math.Clamp((s.Opacity ?? 1f) * layerMul, 0.02f, 1f) * (color.A / 255f);
        float rNorm = color.R / 255f;
        float gNorm = color.G / 255f;
        float bNorm = color.B / 255f;
        uint seed = (uint)(s.Seed != 0 ? s.Seed : PreviewSeed);

        int stamps = 0;
        int before = dest.Count;

        if (n == 1)
        {
            if (startPoint == 0)
            {
                float p0 = PenRenderVersion.EvaluateStampedPressure(s, pts[0].Pressure);
                EmitStampAt(s, new Vector2(pts[0].X, pts[0].Y), offset, p0, 0f, 0.3f,
                    seed, 0u, rNorm, gNorm, bNorm, op, quality, dest);
                stamps = 1;
            }
            return (stamps, dest.Count - before, startArc);
        }

        float step = StampSpacing(s, quality);
        float arc = startArc;
        int firstSeg = Math.Max(1, startPoint);

        for (int i = firstSeg; i < n; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float segLen = MathF.Sqrt(dx * dx + dy * dy);

            if (segLen <= 1e-5f)
            {
                if (i == 1 && s.ArcStart == 0f && startPoint <= 1 && stamps == 0)
                {
                    float p0 = PenRenderVersion.EvaluateStampedPressure(s, a.Pressure);
                    EmitStampAt(s, new Vector2(a.X, a.Y), offset, p0, 0f, 0.25f,
                        seed, 0u, rNorm, gNorm, bNorm, op, quality, dest);
                    stamps++;
                }
                continue;
            }

            float arc0 = arc;
            float arc1 = arc0 + segLen;
            arc = arc1;

            int kStart = (i == 1 && s.ArcStart == 0f && arc0 == 0f)
                ? 0
                : (int)MathF.Floor(arc0 / step) + 1;
            int kEnd = (int)MathF.Floor(arc1 / step);
            if (kStart > kEnd) continue;

            float ang = BackwardAngle(pts, i);
            float speed = BackwardSpeed(pts, i);
            float prA = PenRenderVersion.EvaluateStampedPressure(s, a.Pressure);
            float prB = PenRenderVersion.EvaluateStampedPressure(s, b.Pressure);

            for (int k = kStart; k <= kEnd; k++)
            {
                float targetArc = k * step;
                float t = Math.Clamp((targetArc - arc0) / segLen, 0f, 1f);
                var worldPos = new Vector2(a.X + dx * t, a.Y + dy * t);
                float pr = prA + (prB - prA) * t;
                EmitStampAt(s, worldPos, offset, pr, ang, speed,
                    seed, (uint)k, rNorm, gNorm, bNorm, op, quality, dest);
                stamps++;
            }
        }

        // Guarantee a very short two-point micro-tap (< 1 spacing) still leaves a mark.
        if (startPoint <= 1 && s.ArcStart == 0f && stamps == 0 && arc < step)
        {
            float p0 = PenRenderVersion.EvaluateStampedPressure(s, pts[0].Pressure);
            EmitStampAt(s, new Vector2(pts[0].X, pts[0].Y), offset, p0, BackwardAngle(pts, n - 1), 0.25f,
                seed, 0u, rNorm, gNorm, bNorm, op, quality, dest);
            stamps = 1;
        }

        return (stamps, dest.Count - before, arc);
    }

    public static (int Stamps, int Sprites) DrawDirect(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke s,
        Vector2 offset,
        int pointLimit,
        Color color,
        float layerMul,
        PenQualityLevel quality)
    {
        var list = RentSpriteList();
        try
        {
            var (stamps, sprites, _) = CollectSprites(
                s, offset, 0, pointLimit, s.ArcStart, color, layerMul, quality, list);
            if (list.Count > 0)
            {
                var atlas = StampAtlas.GetBitmap(rc);
                using var sb = ds.CreateSpriteBatch();
                DrawSpriteList(sb, atlas, list);
            }
            return (stamps, sprites);
        }
        finally
        {
            ReturnSpriteList(list);
        }
    }

    public static void DrawSpriteList(CanvasSpriteBatch sb, CanvasBitmap atlas, List<SpriteCmd> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            ref readonly var cmd = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list)[i];
            sb.DrawFromSpriteSheet(
                atlas,
                cmd.Position,
                cmd.SourceRect,
                cmd.PremulTint,
                StampAtlas.CenterOrigin,
                cmd.Rotation,
                cmd.Scale,
                CanvasSpriteFlip.None);
        }
    }

    /// <summary>
    /// Renders a stamped stroke offscreen for vector PDF and SVG/HTML export, returning
    /// straight-alpha BGRA8 pixels sized to the stroke's padded world bounds so the
    /// exported document matches the live canvas mark.
    /// </summary>
    public static PdfVectorImage? RenderExportImage(
        ICanvasResourceCreator rc,
        PenStroke s,
        Color color,
        float layerMul,
        PenQualityLevel quality,
        float exportScale = 2f)
    {
        if (s.Points.Count == 0 || layerMul <= 0f) return null;
        s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
        float pad = PadFor(s);
        double wx = bx0 - pad;
        double wy = by0 - pad;
        double ww = Math.Max(2.0, (bx1 - bx0) + pad * 2.0);
        double wh = Math.Max(2.0, (by1 - by0) + pad * 2.0);

        int maxSide = Math.Min(2048, (int)rc.Device.MaximumBitmapSizeInPixels);
        float scale = Math.Clamp(exportScale, 1f, 4f);
        if (ww * scale > maxSide || wh * scale > maxSide)
        {
            float f = (float)Math.Min(maxSide / (ww * scale), maxSide / (wh * scale));
            scale *= f;
        }
        int pxW = Math.Max(1, (int)Math.Ceiling(ww * scale));
        int pxH = Math.Max(1, (int)Math.Ceiling(wh * scale));

        using var rt = new CanvasRenderTarget(rc, pxW, pxH, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation((float)-wx, (float)-wy) *
                           Matrix3x2.CreateScale(scale);
            DrawDirect(ds, rc, s, Vector2.Zero, s.Points.Count, color, layerMul, quality);
        }

        byte[] premul = rt.GetPixelBytes();
        UnpremultiplyInPlace(premul);
        return new PdfVectorImage(wx, wy, ww, wh, pxW, pxH, premul);
    }

    private static void UnpremultiplyInPlace(byte[] bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (a == 0)
            {
                bgra[i] = bgra[i + 1] = bgra[i + 2] = 0;
            }
            else if (a < 255)
            {
                int inv = (255 * 256 + (a >> 1)) / a;
                bgra[i] = (byte)Math.Min(255, (bgra[i] * inv) >> 8);
                bgra[i + 1] = (byte)Math.Min(255, (bgra[i + 1] * inv) >> 8);
                bgra[i + 2] = (byte)Math.Min(255, (bgra[i + 2] * inv) >> 8);
            }
        }
    }

    private static void EmitStampAt(
        PenStroke s,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float ang,
        float speed,
        uint strokeSeed,
        uint stampIndex,
        float rNorm,
        float gNorm,
        float bNorm,
        float op,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        var rng = new StampRng(strokeSeed, stampIndex);
        switch (s.Pen)
        {
            case PenType.Pencil:
                EmitPencilStamp(s.Size, worldPos, offset, pr, ang, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
            case PenType.Charcoal:
                EmitCharcoalStamp(s.Size, worldPos, offset, pr, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
            case PenType.Airbrush:
                EmitAirbrushStamp(s.Size, worldPos, offset, pr, speed, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
        }
    }

    /// <summary>
    /// Graphite pencil: elongated flakes oriented along the stroke tangent, gated by
    /// <see cref="PaperTooth"/> in world coordinates so light pressure catches only
    /// paper peaks and heavy pressure fills the valleys and widens/darkens the mark.
    /// </summary>
    private static void EmitPencilStamp(
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float ang,
        ref StampRng rng,
        float rNorm,
        float gNorm,
        float bNorm,
        float op,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        int flakes = quality switch
        {
            PenQualityLevel.Fast => 2,
            PenQualityLevel.High => 4,
            _ => 3
        };
        float alphaComp = quality switch
        {
            PenQualityLevel.Fast => 1.42f,
            PenQualityLevel.High => 0.80f,
            _ => 1.0f
        };

        float rad = Math.Max(0.35f, size * (0.22f + 0.34f * pr));
        float nx = -MathF.Sin(ang);
        float ny = MathF.Cos(ang);

        for (int k = 0; k < flakes; k++)
        {
            float off = (rng.NextFloat() - 0.5f) * rad * 1.6f;
            float jx = (rng.NextFloat() - 0.5f) * 0.8f;
            float jy = (rng.NextFloat() - 0.5f) * 0.8f;
            float wx = worldPos.X + nx * off + jx;
            float wy = worldPos.Y + ny * off + jy;

            float tooth = PaperTooth.At(wx, wy);
            float cover = PaperTooth.SmoothStep(0.78f - 0.72f * pr, 0.95f - 0.55f * pr, tooth);
            if (cover < 0.04f)
            {
                // Advance RNG identically whether the grain lands or skips on tooth.
                rng.Skip(4);
                continue;
            }

            float alpha = (0.10f + 0.34f * pr) * cover * (0.7f + 0.6f * rng.NextFloat()) * op * alphaComp;
            alpha = Math.Clamp(alpha, 0f, 1f);
            if (alpha < 0.004f)
            {
                rng.Skip(3);
                continue;
            }

            float flakeR = rad * (0.5f + 0.6f * rng.NextFloat());
            float rot = ang + (rng.NextFloat() - 0.5f) * 0.9f;
            int cell = StampAtlas.FlakeStart + (int)(rng.NextUInt() & (StampAtlas.FlakeCount - 1));
            float scale = Math.Max(0.015f, flakeR / 15.5f);

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                PremulTint(rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(scale, scale),
                flakeR * 1.9f));
        }
    }

    /// <summary>
    /// Soft vine/willow charcoal: three layered grain passes per stamp — faint wide
    /// smudge blobs, paper-tooth-gated crumbly grain blobs of varied aspect and
    /// rotation, and loose dust specks thrown beyond the stroke edge.
    /// </summary>
    private static void EmitCharcoalStamp(
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        ref StampRng rng,
        float rNorm,
        float gNorm,
        float bNorm,
        float op,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        // Quality safety valve (owner decision 3): Normal trims per-stamp blob/speck count
        // with alpha compensation so a 2,000-stamp Charcoal commit stays well under 25 ms;
        // High enables the full 14-sprite three-layer density, Fast drops to 4 sprites.
        (int smudges, int grains, int specks, float smudgeComp, float grainComp) = quality switch
        {
            PenQualityLevel.Fast => (1, 2, 1, 1.90f, 1.75f),
            PenQualityLevel.High => (3, 7, 4, 0.72f, 0.76f),
            _ => (1, 4, 2, 1.85f, 1.22f)
        };

        float rad = Math.Max(0.5f, size * (0.55f + 1.0f * pr));

        // Layer 1: faint wide smudge blobs
        for (int k = 0; k < smudges; k++)
        {
            float wx = worldPos.X + (rng.NextFloat() - 0.5f) * rad * 1.4f;
            float wy = worldPos.Y + (rng.NextFloat() - 0.5f) * rad * 1.4f;
            float alpha = Math.Clamp((0.035f + 0.04f * pr) * op * smudgeComp, 0f, 1f);
            float blobR = rad * (0.7f + 0.5f * rng.NextFloat());
            float rot = rng.NextFloat() * MathF.Tau;
            float aspect = 0.90f + 0.36f * rng.NextFloat();
            int cell = StampAtlas.BlobStart + (int)(rng.NextUInt() & (StampAtlas.BlobCount - 1));
            float sY = Math.Max(0.015f, blobR / 18f);
            float sX = sY * aspect;

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                PremulTint(rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sX, sY),
                blobR * 1.4f));
        }

        // Layer 2: tooth-gated crumbly grain blobs
        for (int k = 0; k < grains; k++)
        {
            float wx = worldPos.X + (rng.NextFloat() - 0.5f) * rad * 1.5f;
            float wy = worldPos.Y + (rng.NextFloat() - 0.5f) * rad * 1.5f;
            float cover = PaperTooth.SmoothStep(0.62f - 0.55f * pr, 0.88f - 0.40f * pr, PaperTooth.At(wx, wy));
            if (cover < 0.05f)
            {
                rng.Skip(5);
                continue;
            }

            float alpha = Math.Clamp((0.10f + 0.22f * pr) * cover * (0.6f + 0.8f * rng.NextFloat()) * op * grainComp, 0f, 1f);
            if (alpha < 0.004f)
            {
                rng.Skip(4);
                continue;
            }

            float grainR = rad * (0.16f + 0.34f * rng.NextFloat());
            float rot = rng.NextFloat() * MathF.Tau;
            float aspect = 0.75f + 0.85f * rng.NextFloat();
            int cell = StampAtlas.BlobStart + (int)(rng.NextUInt() & (StampAtlas.BlobCount - 1));
            float sY = Math.Max(0.012f, grainR / 18f);
            float sX = sY * aspect;

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                PremulTint(rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sX, sY),
                grainR * 1.7f));
        }

        // Layer 3: loose dust specks thrown beyond the edge
        for (int k = 0; k < specks; k++)
        {
            float th = rng.NextFloat() * MathF.Tau;
            float d = rad * (0.8f + 0.9f * rng.NextFloat());
            float alpha = Math.Clamp((0.24f + 0.30f * rng.NextFloat()) * op, 0f, 1f);
            float dotR = 0.35f + 0.50f * rng.NextFloat();
            int cell = StampAtlas.DotStart + (int)(rng.NextUInt() & (StampAtlas.DotCount - 1));
            float s = Math.Max(0.012f, dotR / 22f);

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + MathF.Cos(th) * d + offset.X, worldPos.Y + MathF.Sin(th) * d + offset.Y),
                StampAtlas.SourceRect(cell),
                PremulTint(rNorm, gNorm, bNorm, alpha),
                0f,
                new Vector2(s, s),
                dotR + 0.5f));
        }
    }

    /// <summary>
    /// Soft spray airbrush: translucent radial mist dabs whose density builds up as
    /// the stylus slows or lingers, accompanied by fine centrally weighted spray dots.
    /// </summary>
    private static void EmitAirbrushStamp(
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float speed,
        ref StampRng rng,
        float rNorm,
        float gNorm,
        float bNorm,
        float op,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        (int dabs, int dots, float dabComp) = quality switch
        {
            PenQualityLevel.Fast => (1, 2, 1.32f),
            PenQualityLevel.High => (2, 6, 0.44f),
            _ => (1, 4, 1.0f)
        };

        float rad = Math.Max(0.8f, size * (0.9f + 1.1f * pr));
        float dwell = 1.35f - 0.70f * Math.Clamp(speed, 0f, 1f);

        for (int i = 0; i < dabs; i++)
        {
            float jx = i == 0 ? 0f : (rng.NextFloat() - 0.5f) * rad * 0.14f;
            float jy = i == 0 ? 0f : (rng.NextFloat() - 0.5f) * rad * 0.14f;
            float alpha = Math.Clamp((0.038f + 0.052f * pr) * dwell * op * dabComp, 0f, 1f);
            int cell = StampAtlas.SoftDabStart + (int)(rng.NextUInt() & (StampAtlas.SoftDabCount - 1));
            float rot = rng.NextFloat() * MathF.Tau;
            float s = Math.Max(0.02f, rad / StampAtlas.UnitRadius);

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + jx + offset.X, worldPos.Y + jy + offset.Y),
                StampAtlas.SourceRect(cell),
                PremulTint(rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(s, s),
                rad));
        }

        for (int k = 0; k < dots; k++)
        {
            float th = rng.NextFloat() * MathF.Tau;
            float bell = (rng.NextFloat() + rng.NextFloat() + rng.NextFloat() - 1.5f) * 0.9f;
            float d = rad * MathF.Abs(bell);
            float alpha = Math.Clamp((0.22f + 0.35f * rng.NextFloat()) * (0.72f + 0.40f * pr) * op, 0f, 1f);
            float dotR = 0.30f + 0.35f * rng.NextFloat();
            int cell = StampAtlas.DotStart + (int)(rng.NextUInt() & (StampAtlas.DotCount - 1));
            float s = Math.Max(0.012f, dotR / 22f);

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + MathF.Cos(th) * d + offset.X, worldPos.Y + MathF.Sin(th) * d + offset.Y),
                StampAtlas.SourceRect(cell),
                PremulTint(rNorm, gNorm, bNorm, alpha),
                0f,
                new Vector2(s, s),
                dotR + 0.5f));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 PremulTint(float r, float g, float b, float a) =>
        new(r * a, g * a, b * a, a);

    private static float BackwardAngle(List<StrokePoint> pts, int idx)
    {
        int i0 = Math.Max(0, idx - 3);
        var a = pts[i0];
        var b = pts[idx];
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        if (MathF.Abs(dx) + MathF.Abs(dy) < 1e-4f && idx > 0)
        {
            a = pts[idx - 1];
            dx = b.X - a.X;
            dy = b.Y - a.Y;
        }
        return MathF.Atan2(dy, dx);
    }

    private static float BackwardSpeed(List<StrokePoint> pts, int idx)
    {
        int i0 = Math.Max(0, idx - 3);
        int span = idx - i0;
        if (span <= 0) return 0.35f;
        float dist = 0f;
        for (int j = i0 + 1; j <= idx; j++)
        {
            float dx = pts[j].X - pts[j - 1].X;
            float dy = pts[j].Y - pts[j - 1].Y;
            dist += MathF.Sqrt(dx * dx + dy * dy);
        }
        float avgGap = dist / span;
        return Math.Clamp((avgGap - 0.8f) / 7.5f, 0f, 1f);
    }

    [ThreadStatic] private static List<SpriteCmd>? _pooledList;

    private static List<SpriteCmd> RentSpriteList()
    {
        var list = _pooledList;
        if (list != null)
        {
            _pooledList = null;
            list.Clear();
            return list;
        }
        return new List<SpriteCmd>(512);
    }

    private static void ReturnSpriteList(List<SpriteCmd> list)
    {
        list.Clear();
        if (list.Capacity <= 32768)
            _pooledList = list;
    }

    private struct StampRng
    {
        private uint _state;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public StampRng(uint strokeSeed, uint stampIndex)
        {
            uint h = strokeSeed ^ (stampIndex * 0x9E3779B9u + 0x7F4A7C15u);
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            _state = h ^ (h >> 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint NextUInt()
        {
            _state += 0x6D2B79F5u;
            uint z = _state;
            z = (z ^ (z >> 15)) * (z | 1u);
            z ^= z + (z ^ (z >> 7)) * (z | 61u);
            return z ^ (z >> 14);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float NextFloat() => (NextUInt() >> 8) * (1f / 16777216f);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Skip(int count)
        {
            _state += (uint)(count * 0x6D2B79F5);
        }
    }
}
