using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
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
        float WorldRadius,
        float Pressure = 0f,
        bool Unmasked = false);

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

    public static float PadFor(PenStroke s, PenLook? look = null) => PadFor(s.Pen, s.Size, look);

    public static float PadFor(PenType pen, float size, PenLook? look = null)
    {
        float sz = Math.Max(0.5f, size);
        look ??= PenLooks.Default(pen);
        if (look != null && look.Pen == pen) return look.Pad(size);
        return pen switch
        {
            PenType.Pencil => Math.Max(4f, sz * 1.8f + 4f),
            PenType.Charcoal => Math.Max(6f, sz * 3.2f + 6f),
            PenType.Airbrush => Math.Max(6f, sz * 2.5f + 6f),
            _ => Math.Max(4f, sz * 2.5f + 6f)
        };
    }

    public static float StampSpacing(PenStroke s, PenQualityLevel quality, PenLook? look = null)
    {
        float sz = Math.Max(0.5f, s.Size);
        float qMul = quality switch
        {
            PenQualityLevel.Fast => 1.32f,
            PenQualityLevel.High => 0.85f,
            _ => 1.0f
        };
        look ??= PenLooks.Default(s.Pen);
        if (look != null && look.Pen == s.Pen)
            return Math.Max(look.SpacingMin, sz * look.SpacingFactor * qMul);
        return Math.Max(0.6f, sz * 0.16f * qMul);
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
        List<SpriteCmd> dest,
        PenLook? look = null)
    {
        look ??= PenLooks.Default(s.Pen);
        if (look != null && look.Pen != s.Pen) look = PenLooks.Default(s.Pen);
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
                EmitStampAt(s, look, new Vector2(pts[0].X, pts[0].Y), offset, p0, 0f, 0.3f, 0f,
                    seed, 0u, rNorm, gNorm, bNorm, op, quality, dest);
                stamps = 1;
            }
            return (stamps, dest.Count - before, startArc);
        }

        float step = StampSpacing(s, quality, look);
        float spacingJitter = look?.SpacingJitter ?? 0f;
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
                    EmitStampAt(s, look, new Vector2(a.X, a.Y), offset, p0, 0f, 0.25f, 0f,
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
                if (spacingJitter > 0f)
                {
                    var jr = new StampRng(seed ^ 0x5BD1E995u, (uint)k);
                    targetArc += (jr.NextFloat() - 0.5f) * spacingJitter * step;
                }
                float t = Math.Clamp((targetArc - arc0) / segLen, 0f, 1f);
                var worldPos = new Vector2(a.X + dx * t, a.Y + dy * t);
                float pr = prA + (prB - prA) * t;
                EmitStampAt(s, look, worldPos, offset, pr, ang, speed, targetArc,
                    seed, (uint)k, rNorm, gNorm, bNorm, op, quality, dest);
                stamps++;
            }
        }

        // Guarantee a very short two-point micro-tap (< 1 spacing) still leaves a mark.
        if (startPoint <= 1 && s.ArcStart == 0f && stamps == 0 && arc < step)
        {
            float p0 = PenRenderVersion.EvaluateStampedPressure(s, pts[0].Pressure);
            EmitStampAt(s, look, new Vector2(pts[0].X, pts[0].Y), offset, p0, BackwardAngle(pts, n - 1), 0.25f, 0f,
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
        PenQualityLevel quality,
        PenLook? look = null)
    {
        var list = RentSpriteList();
        try
        {
            var (stamps, sprites, _) = CollectSprites(
                s, offset, 0, pointLimit, s.ArcStart, color, layerMul, quality, list, look);
            if (list.Count > 0)
            {
                var atlas = StampAtlas.GetBitmap(rc);
                var grain = (look ?? PenLooks.Default(s.Pen))?.Grain;
                if (grain is { Mask: true })
                {
                    DrawSpriteListMasked(ds, rc, atlas, list, grain, offset, (look ?? PenLooks.Default(s.Pen))?.StraightTint ?? false);
                }
                else
                {
                    using var sb = ds.CreateSpriteBatch();
                    DrawSpriteList(sb, atlas, list);
                }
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
    /// Draws the sprites through a world-locked grain mask: the stamps lay down the graphite or
    /// charcoal, then the page's own grain decides where it lands, so the texture lines up
    /// between stamps instead of being a property of each one. Three masks (light, mid, heavy
    /// pressure) are blended by each sprite's pressure, so light pressure catches only the peaks
    /// and heavy pressure fills the valleys. Dust specks stay unmasked.
    /// </summary>
    public static void DrawSpriteListMasked(
        CanvasDrawingSession ds, ICanvasResourceCreator rc, CanvasBitmap atlas,
        List<SpriteCmd> list, GrainSpec grain, Vector2 offset, bool straightTint = false)
    {
        var masks = GrainField.GetMasks(rc, grain);
        var brushXf = Matrix3x2.CreateScale(grain.TexelWorld) * Matrix3x2.CreateTranslation(offset);
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);
        for (int band = 0; band < 3; band++)
        {
            using var brush = new CanvasImageBrush(rc, masks[band])
            {
                ExtendX = CanvasEdgeBehavior.Wrap,
                ExtendY = CanvasEdgeBehavior.Wrap,
                Interpolation = CanvasImageInterpolation.Linear,
                Transform = brushXf
            };
            using var layer = ds.CreateLayer(brush);
            using var sb = ds.CreateSpriteBatch();
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var cmd = ref span[i];
                if (cmd.Unmasked) continue;
                float u = Math.Clamp(cmd.Pressure, 0f, 1f) * 2f;
                float w = band == 0 ? 1f - u : band == 1 ? 1f - MathF.Abs(u - 1f) : u - 1f;
                if (w <= 0.002f) continue;
                sb.DrawFromSpriteSheet(atlas, cmd.Position, cmd.SourceRect,
                    straightTint ? new Vector4(cmd.PremulTint.X, cmd.PremulTint.Y, cmd.PremulTint.Z, cmd.PremulTint.W * w) : cmd.PremulTint * w,
                    StampAtlas.CenterOrigin, cmd.Rotation, cmd.Scale, CanvasSpriteFlip.None);
            }
        }
        using (var sb2 = ds.CreateSpriteBatch())
        {
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var cmd = ref span[i];
                if (!cmd.Unmasked) continue;
                sb2.DrawFromSpriteSheet(atlas, cmd.Position, cmd.SourceRect, cmd.PremulTint,
                    StampAtlas.CenterOrigin, cmd.Rotation, cmd.Scale, CanvasSpriteFlip.None);
            }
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
        PenLook? look,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float ang,
        float speed,
        float arc,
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
                EmitPencilStamp(look as PencilLook ?? PenLooks.PencilDefault, s.Size, worldPos, offset, pr, ang, arc,
                    strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
            case PenType.Charcoal:
                EmitCharcoalStamp(look as CharcoalLook ?? PenLooks.CharcoalDefault, s.Size, worldPos, offset, pr, arc,
                    strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
            case PenType.Airbrush:
                EmitAirbrushStamp(look as AirbrushLook ?? PenLooks.AirbrushDefault, s.Size, worldPos, offset, pr, speed,
                    strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
        }
    }

    // Smooth 1-D value noise along the stroke (0..1), seeded per stroke and salt, so edge wobble is
    // a function of arc length alone (stateless: full bake, incremental stamping and erased
    // fragments all see the same edge).
    private static float EdgeNoise(uint strokeSeed, uint salt, float x)
    {
        float f = MathF.Floor(x);
        float t = x - f;
        t = t * t * (3f - 2f * t);
        int i = (int)f;
        float a = LatticeHash(strokeSeed, salt, i);
        float b = LatticeHash(strokeSeed, salt, i + 1);
        return a + (b - a) * t;
    }

    private static int PencilCell(int kind, uint r) => kind switch
    {
        1 => StampAtlas.DotStart + (int)(r & (StampAtlas.DotCount - 1)),
        2 => StampAtlas.SoftDabStart + (int)(r & (StampAtlas.SoftDabCount - 1)),
        _ => StampAtlas.FlakeStart + (int)(r & (StampAtlas.FlakeCount - 1))
    };

    // kind 0 = polygon blob, 1 = crisp round speck, 2 = soft radial cloud
    private static int CharcoalCell(int kind, uint r) => kind switch
    {
        1 => StampAtlas.DotStart + (int)(r & (StampAtlas.DotCount - 1)),
        2 => StampAtlas.SoftDabStart + (int)(r & (StampAtlas.SoftDabCount - 1)),
        _ => StampAtlas.BlobStart + (int)(r & (StampAtlas.BlobCount - 1))
    };

    private static float LatticeHash(uint strokeSeed, uint salt, int i)
    {
        uint h = strokeSeed ^ (salt * 0x9E3779B1u) ^ ((uint)i * 0x85EBCA6Bu);
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        h *= 0x297A2D39u;
        h ^= h >> 15;
        return (h >> 8) * (1f / 16777216f);
    }

    /// <summary>Premultiplied tint of the ink, moved towards the opposite tone (white for dark ink,
    /// black for light ink) by <paramref name="lift"/>: the graphite sheen colour.</summary>
    private static (float R, float G, float B) SheenTone(float r, float g, float b, float lift)
    {
        float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        float target = lum < 0.5f ? 1f : 0f;
        return (r + (target - r) * lift, g + (target - g) * lift, b + (target - b) * lift);
    }

    /// <summary>
    /// Graphite pencil: elongated flakes oriented along the stroke tangent, gated by
    /// <see cref="PaperTooth"/> in world coordinates so light pressure catches only paper peaks
    /// and heavy pressure fills the valleys and widens/darkens the mark.
    /// </summary>
    private static void EmitPencilStamp(
        PencilLook L,
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float ang,
        float arc,
        uint strokeSeed,
        uint stampIndex,
        ref StampRng rng,
        float rNorm,
        float gNorm,
        float bNorm,
        float op,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        int qi = (int)quality;
        int flakes = L.Flakes[qi];
        float alphaComp = L.AlphaComp[qi];

        float rad = Math.Max(L.RadMin, size * (L.RadBase + L.RadPress * pr));
        float nx = -MathF.Sin(ang);
        float ny = MathF.Cos(ang);

        bool bell = L.EdgeBell > 0f;
        bool sheen = L.SheenAlpha > 0f;
        StampRng rng2 = (bell || sheen) ? new StampRng(strokeSeed ^ 0xC0FFEE11u, stampIndex) : default;
        float wobL = 1f, wobR = 1f;
        if (L.EdgeWobble > 0f)
        {
            float wx0 = arc / Math.Max(0.5f, L.EdgeWobbleLen);
            wobR = 1f + L.EdgeWobble * (2f * EdgeNoise(strokeSeed, 1u, wx0) - 1f);
            wobL = 1f + L.EdgeWobble * (2f * EdgeNoise(strokeSeed, 2u, wx0) - 1f);
        }

        float[]? gfield = null;
        float gTexel = 1f;
        int toothMode = L.ToothMode;
        if (toothMode == 1)
        {
            if (L.Grain == null) toothMode = 0;
            else { gfield = GrainField.GetField(L.Grain); gTexel = L.Grain.TexelWorld; }
        }

        for (int k = 0; k < flakes; k++)
        {
            float u = rng.NextFloat() - 0.5f;
            if (bell)
            {
                float tri = (rng2.NextFloat() + rng2.NextFloat() - 1f) * 0.5f;
                u = (1f - L.EdgeBell) * u + L.EdgeBell * tri;
            }
            float off = u * rad * L.OffsetSpread;
            if (L.EdgeWobble > 0f) off *= off >= 0f ? wobR : wobL;
            float jx = (rng.NextFloat() - 0.5f) * L.JitterXY;
            float jy = (rng.NextFloat() - 0.5f) * L.JitterXY;
            float wx = worldPos.X + nx * off + jx;
            float wy = worldPos.Y + ny * off + jy;

            float cover;
            if (toothMode == 2)
            {
                cover = 1f;
            }
            else
            {
                float tooth = toothMode == 1
                    ? GrainField.At(gfield!, gTexel, wx, wy)
                    : PaperTooth.At(wx, wy);
                cover = PaperTooth.SmoothStep(L.CoverLo0 - L.CoverLoPress * pr, L.CoverHi0 - L.CoverHiPress * pr, tooth);
            }
            if (cover < L.CoverCut)
            {
                // Advance RNG identically whether the grain lands or skips on tooth.
                rng.Skip(4);
                continue;
            }

            float alpha = (L.AlphaBase + L.AlphaPress * pr) * cover * (L.AlphaVarBase + L.AlphaVarSpan * rng.NextFloat()) * op * alphaComp;
            alpha = Math.Clamp(alpha, 0f, 1f);
            if (alpha < L.AlphaMin)
            {
                rng.Skip(3);
                continue;
            }

            float flakeR = rad * (L.FlakeRBase + L.FlakeRSpan * rng.NextFloat());
            float rot = ang + (rng.NextFloat() - 0.5f) * L.RotJitter;
            int cell = PencilCell(L.ShapeKind, rng.NextUInt());
            float scale = Math.Max(L.FlakeScaleMin, flakeR / L.FlakeScaleDiv);

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(scale, scale * L.FlakeYScale),
                flakeR * 1.9f,
                pr));
        }

        if (sheen && pr > L.SheenFrom)
        {
            float heavy = (pr - L.SheenFrom) / Math.Max(0.01f, 1f - L.SheenFrom);
            float off = (rng2.NextFloat() - 0.5f) * rad * L.OffsetSpread * 0.7f;
            float wx = worldPos.X + nx * off;
            float wy = worldPos.Y + ny * off;
            float a = Math.Clamp(L.SheenAlpha * heavy * (0.6f + 0.8f * rng2.NextFloat()) * op, 0f, 1f);
            int cell = StampAtlas.FlakeStart + (int)(rng2.NextUInt() & (StampAtlas.FlakeCount - 1));
            float sc = Math.Max(L.FlakeScaleMin, rad * 0.55f / L.FlakeScaleDiv);
            var (sr, sg, sb) = SheenTone(rNorm, gNorm, bNorm, L.SheenLift);
            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, sr, sg, sb, a),
                ang + (rng2.NextFloat() - 0.5f) * L.RotJitter,
                new Vector2(sc, sc * L.FlakeYScale),
                rad,
                pr));
        }
    }

    /// <summary>
    /// Soft vine/willow charcoal: three layered grain passes per stamp — faint wide
    /// smudge blobs, paper-tooth-gated crumbly grain blobs of varied aspect and
    /// rotation, and loose dust specks thrown beyond the stroke edge.
    /// </summary>
    private static void EmitCharcoalStamp(
        CharcoalLook L,
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float arc,
        uint strokeSeed,
        uint stampIndex,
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
        int qi = (int)quality;
        int smudges = L.Smudges[qi], grains = L.Grains[qi], specks = L.Specks[qi];
        float smudgeComp = L.SmudgeComp[qi], grainComp = L.GrainComp[qi];

        float rad = Math.Max(L.RadMin, size * (L.RadBase + L.RadPress * pr));
        if (L.EdgeWobble > 0f)
            rad *= 1f + L.EdgeWobble * (2f * EdgeNoise(strokeSeed, 3u, arc / Math.Max(0.5f, L.EdgeWobbleLen)) - 1f);

        float[]? gfield = null;
        float gTexel = 1f;
        int toothMode = L.ToothMode;
        if (toothMode == 1)
        {
            if (L.Grain == null) toothMode = 0;
            else { gfield = GrainField.GetField(L.Grain); gTexel = L.Grain.TexelWorld; }
        }

        // Layer 1: faint wide smudge blobs
        for (int k = 0; k < smudges; k++)
        {
            float wx = worldPos.X + (rng.NextFloat() - 0.5f) * rad * L.SmudgeSpread;
            float wy = worldPos.Y + (rng.NextFloat() - 0.5f) * rad * L.SmudgeSpread;
            float alpha = Math.Clamp((L.SmudgeAlphaBase + L.SmudgeAlphaPress * pr) * op * smudgeComp, 0f, 1f);
            float blobR = rad * (L.SmudgeRBase + L.SmudgeRSpan * rng.NextFloat());
            float rot = rng.NextFloat() * MathF.Tau;
            float aspect = L.SmudgeAspectBase + L.SmudgeAspectSpan * rng.NextFloat();
            int cell = CharcoalCell(L.SmudgeShape == 1 ? 2 : 0, rng.NextUInt());
            float sY = Math.Max(0.015f, blobR / L.SmudgeScaleDiv);
            float sX = sY * aspect;

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sX, sY),
                blobR * 1.4f,
                pr));
        }

        // Layer 2: tooth-gated crumbly grain blobs
        for (int k = 0; k < grains; k++)
        {
            float wx = worldPos.X + (rng.NextFloat() - 0.5f) * rad * L.GrainSpread;
            float wy = worldPos.Y + (rng.NextFloat() - 0.5f) * rad * L.GrainSpread;
            float cover;
            if (toothMode == 2)
            {
                cover = 1f;
            }
            else
            {
                float tooth = toothMode == 1 ? GrainField.At(gfield!, gTexel, wx, wy) : PaperTooth.At(wx, wy);
                cover = PaperTooth.SmoothStep(L.CoverLo0 - L.CoverLoPress * pr, L.CoverHi0 - L.CoverHiPress * pr, tooth);
            }
            if (cover < L.CoverCut)
            {
                rng.Skip(5);
                continue;
            }

            float alpha = Math.Clamp((L.GrainAlphaBase + L.GrainAlphaPress * pr) * cover * (L.GrainVarBase + L.GrainVarSpan * rng.NextFloat()) * op * grainComp, 0f, 1f);
            if (alpha < 0.004f)
            {
                rng.Skip(4);
                continue;
            }

            float grainR = rad * (L.GrainRBase + L.GrainRSpan * rng.NextFloat());
            float rot = rng.NextFloat() * MathF.Tau;
            float aspect = L.GrainAspectBase + L.GrainAspectSpan * rng.NextFloat();
            int cell = CharcoalCell(L.GrainShape, rng.NextUInt());
            float sY = Math.Max(0.012f, grainR / L.GrainScaleDiv);
            float sX = sY * aspect;

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sX, sY),
                grainR * 1.7f,
                pr));
        }

        // Layer 3: loose dust specks thrown beyond the edge
        for (int k = 0; k < specks; k++)
        {
            float th = rng.NextFloat() * MathF.Tau;
            float d = rad * (L.SpeckDistBase + L.SpeckDistSpan * rng.NextFloat());
            float alpha = Math.Clamp((L.SpeckAlphaBase + L.SpeckAlphaSpan * rng.NextFloat()) * op, 0f, 1f);
            float dotR = L.SpeckRBase + L.SpeckRSpan * rng.NextFloat();
            int cell = StampAtlas.DotStart + (int)(rng.NextUInt() & (StampAtlas.DotCount - 1));
            if (pr < L.SpeckMinPressure) continue;
            float s = Math.Max(0.012f, dotR / 22f);

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + MathF.Cos(th) * d + offset.X, worldPos.Y + MathF.Sin(th) * d + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                0f,
                new Vector2(s, s),
                dotR + 0.5f,
                pr,
                true));
        }
    }

    /// <summary>
    /// Soft spray airbrush: translucent radial mist dabs whose density builds up as
    /// the stylus slows or lingers, accompanied by fine centrally weighted spray dots.
    /// </summary>
    private static void EmitAirbrushStamp(
        AirbrushLook L,
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float speed,
        uint strokeSeed,
        uint stampIndex,
        ref StampRng rng,
        float rNorm,
        float gNorm,
        float bNorm,
        float op,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        int qi = (int)quality;
        int dabs = L.Dabs[qi], dots = L.Dots[qi];
        float dabComp = L.DabComp[qi];

        float rad = Math.Max(L.RadMin, size * (L.RadBase + L.RadPress * pr));
        float dwell = L.DwellBase - L.DwellSpeed * Math.Clamp(speed, 0f, 1f);

        bool needRng2 = L.DabAlphaJitter > 0f || L.DabAspectJitter > 0f || L.ExtraRad.Length > 0 || L.SpeckMode == 1;
        StampRng rng2 = needRng2 ? new StampRng(strokeSeed ^ 0xA17B5EEDu, stampIndex) : default;

        for (int i = 0; i < dabs; i++)
        {
            float jx = i == 0 ? 0f : (rng.NextFloat() - 0.5f) * rad * L.DabJitter;
            float jy = i == 0 ? 0f : (rng.NextFloat() - 0.5f) * rad * L.DabJitter;
            float alpha = Math.Clamp((L.DabAlphaBase + L.DabAlphaPress * pr) * dwell * op * dabComp, 0f, 1f);
            if (L.DabAlphaJitter > 0f)
                alpha = Math.Clamp(alpha * (1f + L.DabAlphaJitter * (2f * rng2.NextFloat() - 1f)), 0f, 1f);
            int cell = StampAtlas.SoftDabStart + (int)(rng.NextUInt() & (StampAtlas.SoftDabCount - 1));
            float rot = rng.NextFloat() * MathF.Tau;
            float s = Math.Max(0.02f, rad / StampAtlas.UnitRadius);
            float sx = s, sy = s;
            if (L.DabAspectJitter > 0f)
            {
                float asp = 1f + L.DabAspectJitter * (2f * rng2.NextFloat() - 1f);
                sx = s * asp;
                sy = s / asp;
            }

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + jx + offset.X, worldPos.Y + jy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sx, sy),
                rad,
                pr));
        }

        for (int e = 0; e < L.ExtraRad.Length; e++)
        {
            if (L.ExtraEvery > 1 && L.ExtraRad[e] >= 0.9f && (stampIndex % (uint)L.ExtraEvery) != 0) continue;
            float er = rad * L.ExtraRad[e];
            float ea = Math.Clamp((L.DabAlphaBase + L.DabAlphaPress * pr) * dwell * op * L.ExtraAlpha[e], 0f, 1f);
            if (L.DabAlphaJitter > 0f)
                ea = Math.Clamp(ea * (1f + L.DabAlphaJitter * (2f * rng2.NextFloat() - 1f)), 0f, 1f);
            int cell = StampAtlas.SoftDabStart + (int)(rng2.NextUInt() & (StampAtlas.SoftDabCount - 1));
            float rot = rng2.NextFloat() * MathF.Tau;
            float es = Math.Max(0.02f, er / StampAtlas.UnitRadius);
            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + offset.X, worldPos.Y + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, ea),
                rot,
                new Vector2(es, es),
                er,
                pr));
        }

        for (int k = 0; k < dots; k++)
        {
            float th = rng.NextFloat() * MathF.Tau;
            float bellV = (rng.NextFloat() + rng.NextFloat() + rng.NextFloat() - 1.5f) * L.SpeckSpread;
            float d = rad * MathF.Abs(bellV);
            if (L.SpeckMode == 1)
                d = rad * (L.SpeckInner + L.SpeckBand * rng2.NextFloat());
            float alpha = Math.Clamp((L.SpeckAlphaBase + L.SpeckAlphaSpan * rng.NextFloat()) * (L.SpeckPressBase + L.SpeckPressSpan * pr) * op, 0f, 1f);
            float dotR = L.SpeckRBase + L.SpeckRSpan * rng.NextFloat();
            int cell = StampAtlas.DotStart + (int)(rng.NextUInt() & (StampAtlas.DotCount - 1));
            float s = Math.Max(0.012f, dotR / 22f);

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + MathF.Cos(th) * d + offset.X, worldPos.Y + MathF.Sin(th) * d + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                0f,
                new Vector2(s, s),
                dotR + 0.5f,
                pr,
                true));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 PremulTint(float r, float g, float b, float a) =>
        new(r * a, g * a, b * a, a);

    /// <summary>The sprite batch multiplies the sprite by a STRAIGHT (not premultiplied) tint and premultiplies it
    /// itself, so the 870fd20 premultiplied tint applies alpha to the colour twice: white or coloured ink on a dark
    /// page comes out about alpha times too dim. <see cref="PenLook.StraightTint"/> passes the colour straight.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 Tint(PenLook look, float r, float g, float b, float a) =>
        look.StraightTint ? new Vector4(r, g, b, a) : PremulTint(r, g, b, a);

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
