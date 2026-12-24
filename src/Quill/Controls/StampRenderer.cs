using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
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

    /// <summary>Padding for offscreen stroke targets and <see cref="InkSurface"/> bounds, culling
    /// and wet dirty rects: covers <see cref="PadFor(PenStroke, PenLook?)"/> plus any wide
    /// concentric airbrush halo so strokes never clip.</summary>
    public static float BakePadFor(PenStroke s, PenLook? look = null) => BakePadFor(s.Pen, s.Size, look);

    public static float BakePadFor(PenType pen, float size, PenLook? look = null)
    {
        float pad = PadFor(pen, size, look);
        var resolved = look != null && look.Pen == pen ? look : PenLooks.Default(pen);
        if (resolved is AirbrushLook air && air.ExtraRad.Length > 0)
        {
            float maxExtra = 1f;
            for (int i = 0; i < air.ExtraRad.Length; i++)
                if (air.ExtraRad[i] > maxExtra) maxExtra = air.ExtraRad[i];
            float maxRad = Math.Max(air.RadMin, Math.Max(0.5f, size) * (air.RadBase + air.RadPress));
            // StampAtlas soft dab cells wobble up to +/-15% (non-zero pixels span <= 30.5 px from center vs UnitRadius 26).
            const float softDabMaxFactor = 31f / StampAtlas.UnitRadius;
            pad = Math.Max(pad, maxRad * maxExtra * softDabMaxFactor + 6f);
        }
        else if (resolved is CrayonLook cr)
        {
            float maxRad = Math.Max(cr.RadMin, Math.Max(0.5f, size) * (cr.RadBase + cr.RadPress));
            float wob = 1f + cr.EdgeWobble;
            float spread = MathF.Max(cr.OffsetSpread, cr.CrumbSpread) * 0.5f * wob;
            float maxSpr = maxRad * MathF.Max(cr.ChunkRBase + cr.ChunkRSpan, cr.CoreFillRad) * 1.6f;
            pad = Math.Max(pad, maxRad * spread + maxSpr + cr.JitterXY + 8f);
        }
        else if (resolved is BrushLook br)
        {
            float maxRad = Math.Max(br.RadMin, Math.Max(0.5f, size) * (br.RadBase + br.RadPress));
            float wob = 1f + br.EdgeWobble;
            float step = Math.Max(br.SpacingMin, Math.Max(0.5f, size) * br.SpacingFactor * 1.32f);
            float bodySpan = Math.Max(maxRad * br.BodyRadMul * br.BodyAspect, step * br.BristleLenMul) * 1.25f;
            pad = Math.Max(pad, maxRad * br.FlatWidth * wob + bodySpan + 8f);
        }
        else if (resolved is WatercolorLook wc)
        {
            float maxRad = Math.Max(wc.RadMin, Math.Max(0.5f, size) * (wc.RadBase + wc.RadPress));
            float wob = 1f + wc.EdgeWobble;
            float maxAsp = 1f + wc.DabAspectSpan * 0.5f;
            const float wcCellFactor = 31f / WatercolorAtlas.UnitRadius;
            pad = Math.Max(pad, maxRad * wob * (wc.DabJitter + maxAsp * wcCellFactor) + 8f);
        }
        else if (resolved is MarkerLook mk)
        {
            float maxScale = 1f + MathF.Abs(mk.PressWidth) * 0.5f;
            float maxHw = Math.Max(mk.MinWidth * 0.5f, Math.Max(0.5f, size) * mk.WidthMul * 0.5f * maxScale);
            float maxHt = Math.Max(mk.MinWidth * 0.35f, maxHw * mk.ThinRatio);
            pad = Math.Max(pad, MathF.Sqrt(maxHw * maxHw + maxHt * maxHt) + mk.EdgeSoftness * 2f + 6f);
        }
        else if (resolved is LineLook ll)
        {
            pad = Math.Max(pad, ll.Law.Width(Math.Max(0.5f, size), 1f) * 0.5f + 4f);
        }
        else if (resolved is PatternLook pl)
        {
            pad = Math.Max(pad, pl.BandWidth(size) * 0.5f + 4f);
        }
        else if (resolved is SpatterLook sp)
        {
            float sz = Math.Max(0.5f, size);
            float reach = Math.Max(sp.RadMin, sz * (sp.RadBase + sp.RadPress)) * (1f + sp.Stray);
            pad = Math.Max(pad, reach + sp.DropMin + sz * (sp.DropBase + sp.DropSpan) + 6f);
        }
        return pad;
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
        float step = StampSpacing(s, quality, look);

        if (n == 1)
        {
            if (startPoint == 0)
            {
                float p0 = PenRenderVersion.EvaluateStampedPressure(s, pts[0].Pressure);
                EmitStampAt(s, look, new Vector2(pts[0].X, pts[0].Y), offset, p0, 0f, 0.3f, 0f, step,
                    seed, 0u, rNorm, gNorm, bNorm, op, quality, dest);
                stamps = 1;
            }
            return (stamps, dest.Count - before, startArc);
        }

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
                    EmitStampAt(s, look, new Vector2(a.X, a.Y), offset, p0, 0f, 0.25f, 0f, step,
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

            float ang = look is BrushLook ? LocalBrushAngle(pts, i) : BackwardAngle(pts, i);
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
                EmitStampAt(s, look, worldPos, offset, pr, ang, speed, targetArc, step,
                    seed, (uint)k, rNorm, gNorm, bNorm, op, quality, dest);
                stamps++;
            }
        }

        // Guarantee a very short two-point micro-tap (< 1 spacing) still leaves a mark.
        if (startPoint <= 1 && s.ArcStart == 0f && stamps == 0 && arc < step)
        {
            float p0 = PenRenderVersion.EvaluateStampedPressure(s, pts[0].Pressure);
            EmitStampAt(s, look, new Vector2(pts[0].X, pts[0].Y), offset, p0, BackwardAngle(pts, n - 1), 0.25f, 0f, step,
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
        PenLook? look = null) =>
        DrawDirectInternal(ds, rc, s, offset, pointLimit, color, layerMul, quality, look, singleBandPreview: false);

    internal static (int Stamps, int Sprites) DrawDirectFastPreview(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke s,
        Vector2 offset,
        int pointLimit,
        Color color,
        float layerMul) =>
        DrawDirectInternal(ds, rc, s, offset, pointLimit, color, layerMul, PenQualityLevel.Fast, null, singleBandPreview: true);

    internal static CanvasBitmap AtlasFor(ICanvasResourceCreator rc, PenLook? look) => look switch
    {
        WatercolorLook => WatercolorAtlas.GetBitmap(rc),
        BrushLook => BrushHairAtlas.GetBitmap(rc),
        _ => StampAtlas.GetBitmap(rc)
    };

    private static (int Stamps, int Sprites) DrawDirectInternal(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke s,
        Vector2 offset,
        int pointLimit,
        Color color,
        float layerMul,
        PenQualityLevel quality,
        PenLook? look,
        bool singleBandPreview)
    {
        var resolvedLook = look != null && look.Pen == s.Pen ? look : PenLooks.Default(s.Pen);
        // The markers, the line pens and the pattern pens fade their whole stroke themselves.
        if (layerMul is > 0f and < 0.999f && resolvedLook is not (MarkerLook or LineLook or PatternLook) && s.Points.Count > 0)
        {
            // 74.6: a layer's opacity belongs to the finished stroke, as the cached bitmap is blitted with it.
            // Handed to every stamp, the overlapping stamps would add up to almost full strength again.
            s.GetBounds(out float lx0, out float ly0, out float lx1, out float ly1);
            float layerPad = BakePadFor(s, resolvedLook);
            using var faded = ds.CreateLayer(Math.Clamp(layerMul, 0f, 1f),
                new Rect(lx0 + offset.X - layerPad, ly0 + offset.Y - layerPad,
                         Math.Max(2f, lx1 - lx0 + layerPad * 2f), Math.Max(2f, ly1 - ly0 + layerPad * 2f)));
            return DrawDirectInternal(ds, rc, s, offset, pointLimit, color, 1f, quality, look, singleBandPreview);
        }
        if (resolvedLook is MarkerLook markerLook)
        {
            // The quick preview of a page being panned leaves the soft edge out: one blur per stroke is
            // what made a page full of Marker 3 late, and the settled repaint puts it back.
            if (singleBandPreview && markerLook.EdgeSoftness > 0f) markerLook = markerLook with { EdgeSoftness = 0f };
            int segs = DrawMarkerRibbon(ds, rc, s, offset, pointLimit, color, layerMul, quality, markerLook);
            return (segs, segs);
        }
        if (resolvedLook is WatercolorLook wcLook)
        {
            return DrawWatercolorDirect(ds, rc, s, offset, pointLimit, color, layerMul, quality, wcLook);
        }
        if (resolvedLook is LineLook or PatternLook)
        {
            int parts = ShapePens.Draw(ds, rc, s, offset, pointLimit, color, layerMul, resolvedLook);
            return (parts, parts);
        }

        var list = RentSpriteList();
        try
        {
            var (stamps, sprites, _) = CollectSprites(
                s, offset, 0, pointLimit, s.ArcStart, color, layerMul, quality, list, resolvedLook);
            if (list.Count > 0)
            {
                var atlas = AtlasFor(rc, resolvedLook);
                var grain = resolvedLook?.Grain;
                float strokeOp = resolvedLook is BrushLook br && br.StrokeOpacity < 0.999f ? br.StrokeOpacity : 1f;
                CanvasActiveLayer? opLayer = null;
                if (strokeOp < 0.999f)
                {
                    s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
                    float pad = BakePadFor(s, resolvedLook);
                    var clip = new Rect(bx0 + offset.X - pad, by0 + offset.Y - pad,
                        Math.Max(2f, bx1 - bx0 + pad * 2f), Math.Max(2f, by1 - by0 + pad * 2f));
                    opLayer = ds.CreateLayer(strokeOp, clip);
                }
                try
                {
                    if (grain is { Mask: true })
                    {
                        DrawSpriteListMasked(ds, rc, atlas, list, grain, offset, resolvedLook!.StraightTint, singleBandPreview);
                    }
                    else
                    {
                        DrawSpriteListFast(ds, atlas, list);
                    }
                }
                finally
                {
                    opLayer?.Dispose();
                }
            }
            return (stamps, sprites);
        }
        finally
        {
            ReturnSpriteList(list);
        }
    }

    public static void DrawSpriteListFast(CanvasDrawingSession ds, CanvasBitmap atlas, List<SpriteCmd> list)
    {
        if (list.Count == 0) return;
        var span = CollectionsMarshal.AsSpan(list);
        if (NativeSpriteBatch.TryDrawAll(ds, atlas, span)) return;
        using var sb = ds.CreateSpriteBatch();
        DrawSpriteList(sb, atlas, list);
    }

    internal static void DrawSpriteSubsetFast(
        CanvasDrawingSession ds, CanvasBitmap atlas, List<SpriteCmd> list,
        float wx, float wy, float wx1, float wy1,
        int band, bool unmaskedOnly, bool straightTint)
    {
        if (list.Count == 0) return;
        var span = CollectionsMarshal.AsSpan(list);
        if (NativeSpriteBatch.TryDrawTileSubset(ds, atlas, span, wx, wy, wx1, wy1, band, unmaskedOnly, straightTint))
            return;
        using var sb = ds.CreateSpriteBatch();
        for (int i = 0; i < span.Length; i++)
        {
            ref readonly var sp = ref span[i];
            if (unmaskedOnly ? !sp.Unmasked : (band >= 0 && sp.Unmasked)) continue;
            float r = EffectiveRadius(in sp);
            if (sp.Position.X + r < wx || sp.Position.X - r > wx1 ||
                sp.Position.Y + r < wy || sp.Position.Y - r > wy1)
                continue;
            Vector4 tint;
            if (band >= 0)
            {
                float w = BandWeight(band, sp.Pressure);
                if (w <= 0.002f) continue;
                tint = straightTint
                    ? new Vector4(sp.PremulTint.X, sp.PremulTint.Y, sp.PremulTint.Z, sp.PremulTint.W * w)
                    : sp.PremulTint * w;
            }
            else
            {
                tint = sp.PremulTint;
            }
            sb.DrawFromSpriteSheet(
                atlas, sp.Position, sp.SourceRect, tint,
                StampAtlas.CenterOrigin, sp.Rotation, sp.Scale, CanvasSpriteFlip.None);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float EffectiveRadius(in SpriteCmd sp) =>
        MathF.Max(sp.WorldRadius, MathF.Max(sp.Scale.X, sp.Scale.Y) * (StampAtlas.CellSize * 0.71f)) + 2f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float BandWeight(int band, float pressure)
    {
        float u = Math.Clamp(pressure, 0f, 1f) * 2f;
        return band == 0 ? 1f - u : band == 1 ? 1f - MathF.Abs(u - 1f) : u - 1f;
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
        List<SpriteCmd> list, GrainSpec grain, Vector2 offset, bool straightTint = false, bool singleBandPreview = false)
    {
        var span = CollectionsMarshal.AsSpan(list);
        if (span.Length == 0) return;

        if (singleBandPreview)
        {
            float pSum = 0f;
            int mCount = 0;
            float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
            bool anyUnmasked = false;
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var cmd = ref span[i];
                if (cmd.Unmasked) { anyUnmasked = true; continue; }
                pSum += cmd.Pressure;
                mCount++;
                float r = EffectiveRadius(in cmd) + 2f;
                if (cmd.Position.X - r < bx0) bx0 = cmd.Position.X - r;
                if (cmd.Position.Y - r < by0) by0 = cmd.Position.Y - r;
                if (cmd.Position.X + r > bx1) bx1 = cmd.Position.X + r;
                if (cmd.Position.Y + r > by1) by1 = cmd.Position.Y + r;
            }
            var prevAa0 = ds.Antialiasing;
            if (prevAa0 != CanvasAntialiasing.Aliased) ds.Antialiasing = CanvasAntialiasing.Aliased;
            try
            {
                if (mCount > 0)
                {
                    float avgP = pSum / mCount;
                    int band = avgP < 0.33f ? 0 : avgP < 0.67f ? 1 : 2;
                    var clipRect = new Rect(bx0, by0, Math.Max(1f, bx1 - bx0), Math.Max(1f, by1 - by0));
                    bool zeroOff = offset.X == 0f && offset.Y == 0f;
                    CanvasImageBrush? owned = null;
                    var brush = zeroOff
                        ? GrainField.GetDefaultBrushes(rc, grain)[band]
                        : (owned = new CanvasImageBrush(rc, GrainField.GetMasks(rc, grain)[band])
                        {
                            ExtendX = CanvasEdgeBehavior.Wrap, ExtendY = CanvasEdgeBehavior.Wrap,
                            Interpolation = CanvasImageInterpolation.Linear,
                            Transform = Matrix3x2.CreateScale(grain.TexelWorld) * Matrix3x2.CreateTranslation(offset)
                        });
                    try
                    {
                        using var layer = ds.CreateLayer(brush, clipRect);
                        if (!NativeSpriteBatch.TryDrawMaskedAll(ds, atlas, span))
                        {
                            using var sb = ds.CreateSpriteBatch();
                            for (int i = 0; i < span.Length; i++)
                            {
                                ref readonly var cmd = ref span[i];
                                if (cmd.Unmasked) continue;
                                sb.DrawFromSpriteSheet(atlas, cmd.Position, cmd.SourceRect, cmd.PremulTint,
                                    StampAtlas.CenterOrigin, cmd.Rotation, cmd.Scale, CanvasSpriteFlip.None);
                            }
                        }
                    }
                    finally { owned?.Dispose(); }
                }
                if (anyUnmasked && !NativeSpriteBatch.TryDrawUnmasked(ds, atlas, span))
                {
                    using var sb2 = ds.CreateSpriteBatch();
                    for (int i = 0; i < span.Length; i++)
                    {
                        ref readonly var cmd = ref span[i];
                        if (!cmd.Unmasked) continue;
                        sb2.DrawFromSpriteSheet(atlas, cmd.Position, cmd.SourceRect, cmd.PremulTint,
                            StampAtlas.CenterOrigin, cmd.Rotation, cmd.Scale, CanvasSpriteFlip.None);
                    }
                }
            }
            finally
            {
                if (prevAa0 != CanvasAntialiasing.Aliased) ds.Antialiasing = prevAa0;
            }
            return;
        }

        Span<bool> hasBand = stackalloc bool[3];
        Span<float> minX = stackalloc float[3];
        Span<float> minY = stackalloc float[3];
        Span<float> maxX = stackalloc float[3];
        Span<float> maxY = stackalloc float[3];
        for (int b = 0; b < 3; b++)
        {
            minX[b] = float.MaxValue; minY[b] = float.MaxValue;
            maxX[b] = float.MinValue; maxY[b] = float.MinValue;
        }
        bool hasUnmasked = false;

        for (int i = 0; i < span.Length; i++)
        {
            ref readonly var cmd = ref span[i];
            if (cmd.Unmasked) { hasUnmasked = true; continue; }
            float r = EffectiveRadius(in cmd) + 2f;
            float x0 = cmd.Position.X - r, y0 = cmd.Position.Y - r;
            float x1 = cmd.Position.X + r, y1 = cmd.Position.Y + r;
            for (int b = 0; b < 3; b++)
            {
                if (BandWeight(b, cmd.Pressure) <= 0.002f) continue;
                hasBand[b] = true;
                if (x0 < minX[b]) minX[b] = x0;
                if (y0 < minY[b]) minY[b] = y0;
                if (x1 > maxX[b]) maxX[b] = x1;
                if (y1 > maxY[b]) maxY[b] = y1;
            }
        }

        var prevAa = ds.Antialiasing;
        if (prevAa != CanvasAntialiasing.Aliased)
            ds.Antialiasing = CanvasAntialiasing.Aliased;
        try
        {
            if (hasBand[0] || hasBand[1] || hasBand[2])
            {
                bool zeroOffset = offset.X == 0f && offset.Y == 0f;
                var cachedBrushes = zeroOffset ? GrainField.GetDefaultBrushes(rc, grain) : null;
                var masks = zeroOffset ? null : GrainField.GetMasks(rc, grain);
                var brushXf = zeroOffset ? default : Matrix3x2.CreateScale(grain.TexelWorld) * Matrix3x2.CreateTranslation(offset);
                for (int band = 0; band < 3; band++)
                {
                    if (!hasBand[band]) continue;
                    var clipRect = new Rect(minX[band], minY[band],
                        Math.Max(1f, maxX[band] - minX[band]),
                        Math.Max(1f, maxY[band] - minY[band]));
                    CanvasImageBrush? ownedBrush = null;
                    var brush = cachedBrushes != null
                        ? cachedBrushes[band]
                        : (ownedBrush = new CanvasImageBrush(rc, masks![band])
                        {
                            ExtendX = CanvasEdgeBehavior.Wrap,
                            ExtendY = CanvasEdgeBehavior.Wrap,
                            Interpolation = CanvasImageInterpolation.Linear,
                            Transform = brushXf
                        });
                    try
                    {
                        using var layer = ds.CreateLayer(brush, clipRect);
                        if (!NativeSpriteBatch.TryDrawBand(ds, atlas, span, band, straightTint))
                        {
                            using var sb = ds.CreateSpriteBatch();
                            for (int i = 0; i < span.Length; i++)
                            {
                                ref readonly var cmd = ref span[i];
                                if (cmd.Unmasked) continue;
                                float w = BandWeight(band, cmd.Pressure);
                                if (w <= 0.002f) continue;
                                sb.DrawFromSpriteSheet(atlas, cmd.Position, cmd.SourceRect,
                                    straightTint ? new Vector4(cmd.PremulTint.X, cmd.PremulTint.Y, cmd.PremulTint.Z, cmd.PremulTint.W * w) : cmd.PremulTint * w,
                                    StampAtlas.CenterOrigin, cmd.Rotation, cmd.Scale, CanvasSpriteFlip.None);
                            }
                        }
                    }
                    finally
                    {
                        ownedBrush?.Dispose();
                    }
                }
            }

            if (hasUnmasked)
            {
                if (!NativeSpriteBatch.TryDrawUnmasked(ds, atlas, span))
                {
                    using var sb2 = ds.CreateSpriteBatch();
                    for (int i = 0; i < span.Length; i++)
                    {
                        ref readonly var cmd = ref span[i];
                        if (!cmd.Unmasked) continue;
                        sb2.DrawFromSpriteSheet(atlas, cmd.Position, cmd.SourceRect, cmd.PremulTint,
                            StampAtlas.CenterOrigin, cmd.Rotation, cmd.Scale, CanvasSpriteFlip.None);
                    }
                }
            }
        }
        finally
        {
            if (prevAa != CanvasAntialiasing.Aliased)
                ds.Antialiasing = prevAa;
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
        float pad = BakePadFor(s);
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
        ww = pxW / (double)scale;
        wh = pxH / (double)scale;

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

    /// <summary>74.6: turns premultiplied canvas pixels into the straight-alpha ones the vector
    /// exporters expect of an ink image, at a layer's opacity.</summary>
    public static byte[] StraightAlpha(byte[] premultiplied, float layerMul)
    {
        UnpremultiplyInPlace(premultiplied);
        if (layerMul < 1f)
            for (int i = 3; i < premultiplied.Length; i += 4)
                premultiplied[i] = (byte)MathF.Round(premultiplied[i] * Math.Clamp(layerMul, 0f, 1f));
        return premultiplied;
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
        float step,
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
        if (s.Pen >= PenType.SpeedPen)
        {
            // The pens of CONCEPTS-REF 75 share the older pens' recipes, so the look says which one draws.
            switch (look)
            {
                case PencilLook pencil:
                    EmitPencilStamp(pencil, s.Size, worldPos, offset, pr, ang, arc,
                        strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                    break;
                case CharcoalLook charcoal:
                    EmitCharcoalStamp(charcoal, s.Size, worldPos, offset, pr, arc,
                        strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                    break;
                case CrayonLook crayon:
                    EmitCrayonStamp(crayon, s.Size, worldPos, offset, pr, ang, arc,
                        strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                    break;
                case BrushLook brush:
                    EmitBrushStamp(brush, s.Size, worldPos, offset, pr, ang, speed, arc, step,
                        strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                    break;
                case SpatterLook spatter:
                    EmitSpatterStamp(spatter, s.Size, worldPos, offset, pr, stampIndex,
                        ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                    break;
            }
            return;
        }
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
            case PenType.Crayon:
                if (look is CrayonLook cr)
                    EmitCrayonStamp(cr, s.Size, worldPos, offset, pr, ang, arc,
                        strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
            case PenType.Brush:
                if (look is BrushLook br)
                    EmitBrushStamp(br, s.Size, worldPos, offset, pr, ang, speed, arc, step,
                        strokeSeed, stampIndex, ref rng, rNorm, gNorm, bNorm, op, quality, dest);
                break;
            case PenType.Watercolor:
                if (look is WatercolorLook wc)
                    EmitWatercolorStamp(wc, s.Size, worldPos, offset, pr, arc,
                        strokeSeed, stampIndex, ref rng, quality, dest);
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
            float qMul = quality switch { PenQualityLevel.Fast => 1.32f, PenQualityLevel.High => 0.85f, _ => 1.0f };
            float a = Math.Clamp(L.SheenAlpha * heavy * (0.6f + 0.8f * rng2.NextFloat()) * op * qMul, 0f, 1f);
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

        float airQMul = quality switch { PenQualityLevel.Fast => 1.32f, PenQualityLevel.High => 0.85f, _ => 1.0f };
        for (int e = 0; e < L.ExtraRad.Length; e++)
        {
            if (L.ExtraEvery > 1 && L.ExtraRad[e] >= 0.9f && (stampIndex % (uint)L.ExtraEvery) != 0) continue;
            float er = rad * L.ExtraRad[e];
            float ea = Math.Clamp((L.DabAlphaBase + L.DabAlphaPress * pr) * dwell * op * L.ExtraAlpha[e] * airQMul, 0f, 1f);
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

    /// <summary>
    /// Drops thrown off a loaded brush: mostly fine ones, now and then a big one, thinning out away from the
    /// stroke. How many land grows with pressure.
    /// </summary>
    private static void EmitSpatterStamp(
        SpatterLook L,
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        uint stampIndex,
        ref StampRng rng,
        float rNorm,
        float gNorm,
        float bNorm,
        float op,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        // Every drop is there at every quality: leaving some out would move the picture, not coarsen it. The
        // spacing alone changes, so the count per stamp makes up for it.
        float qMul = quality switch { PenQualityLevel.Fast => 1.32f, PenQualityLevel.High => 0.85f, _ => 1f };
        float expected = (L.Drops + L.DropsPress * pr) * qMul;
        int drops = (int)expected;
        if (rng.NextFloat() < expected - drops) drops++;
        float reach = Math.Max(L.RadMin, size * (L.RadBase + L.RadPress * pr));

        for (int i = 0; i < drops; i++)
        {
            float th = rng.NextFloat() * MathF.Tau;
            float d = reach * MathF.Pow(rng.NextFloat(), L.Falloff);
            if (rng.NextFloat() < L.StrayShare) d = reach * (1f + L.Stray * rng.NextFloat());
            float big = MathF.Pow(rng.NextFloat(), L.SizePower);
            float r = L.DropMin + size * (L.DropBase + L.DropSpan * big);
            float alpha = Math.Clamp((L.AlphaBase + L.AlphaSpan * rng.NextFloat()) * op, 0f, 1f);
            float stretch = 1f + L.Stretch * rng.NextFloat();
            var at = new Vector2(worldPos.X + MathF.Cos(th) * d + offset.X, worldPos.Y + MathF.Sin(th) * d + offset.Y);
            Drop(ref rng, at, r, stretch, th);
            if (r <= L.SplashFrom) continue;
            // A big drop lands uneven: smaller ones run out of its rim.
            int rim = 2 + (int)(rng.NextFloat() * 3f);
            float turn = rng.NextFloat() * MathF.Tau;
            for (int k = 0; k < rim; k++)
            {
                float a = turn + MathF.Tau * k / rim + (rng.NextFloat() - 0.5f) * 1.2f;
                float small = r * (0.28f + 0.34f * rng.NextFloat());
                float away = r * (0.72f + 0.30f * rng.NextFloat());
                Drop(ref rng, at + new Vector2(MathF.Cos(a), MathF.Sin(a)) * away, small, 1f + L.Stretch * 2f * rng.NextFloat(), a);
            }

            void Drop(ref StampRng own, Vector2 pos, float radius, float longer, float turned)
            {
                float sc = Math.Max(0.012f, radius / 22f);
                dest.Add(new SpriteCmd(
                    pos,
                    StampAtlas.SourceRect(StampAtlas.DotStart + (int)(own.NextUInt() & (StampAtlas.DotCount - 1))),
                    Tint(L, rNorm, gNorm, bNorm, alpha),
                    turned,
                    new Vector2(sc * longer, sc),
                    radius * longer * 1.5f + 0.5f,
                    pr,
                    true));
            }
        }
    }

    private static int GenericCell(int kind, uint r) => kind switch
    {
        1 => StampAtlas.DotStart + (int)(r & (StampAtlas.DotCount - 1)),
        2 => StampAtlas.SoftDabStart + (int)(r & (StampAtlas.SoftDabCount - 1)),
        3 => StampAtlas.FlakeStart + (int)(r & (StampAtlas.FlakeCount - 1)),
        _ => StampAtlas.BlobStart + (int)(r & (StampAtlas.BlobCount - 1))
    };

    /// <summary>
    /// Waxy crayon: chunky, tooth-catching wax deposits with ragged outer crumbs and optional
    /// creamy core or heavy-pressure burnish sheen.
    /// </summary>
    private static void EmitCrayonStamp(
        CrayonLook L,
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
        int chunks = L.Chunks[qi];
        int crumbs = L.Crumbs[qi];
        float chunkComp = L.ChunkComp[qi];
        float crumbComp = L.CrumbComp[qi];
        float qMul = quality switch { PenQualityLevel.Fast => 1.32f, PenQualityLevel.High => 0.85f, _ => 1.0f };

        float rad = Math.Max(L.RadMin, size * (L.RadBase + L.RadPress * pr));
        float nx = -MathF.Sin(ang);
        float ny = MathF.Cos(ang);

        float wobR = 1f, wobL = 1f;
        if (L.EdgeWobble > 0f)
        {
            float wx0 = arc / Math.Max(0.5f, L.EdgeWobbleLen);
            wobR = 1f + L.EdgeWobble * (2f * EdgeNoise(strokeSeed, 11u, wx0) - 1f);
            wobL = 1f + L.EdgeWobble * (2f * EdgeNoise(strokeSeed, 12u, wx0) - 1f);
        }

        float[]? gfield = null;
        float gTexel = 1f;
        int toothMode = L.ToothMode;
        if (toothMode == 1)
        {
            if (L.Grain == null) toothMode = 0;
            else { gfield = GrainField.GetField(L.Grain); gTexel = L.Grain.TexelWorld; }
        }

        var rng2 = new StampRng(strokeSeed ^ 0xC4A70111u, stampIndex);

        // Optional creamy under-core (thickens heavy waxy strokes)
        if (L.CoreFillAlpha > 0f)
        {
            float coreA = Math.Clamp(L.CoreFillAlpha * (0.35f + 0.65f * pr) * op * qMul, 0f, 1f);
            if (coreA >= 0.004f)
            {
                float coreR = rad * L.CoreFillRad;
                int cCell = StampAtlas.SoftDabStart + (int)(rng2.NextUInt() & (StampAtlas.SoftDabCount - 1));
                float sc = Math.Max(0.015f, coreR / StampAtlas.UnitRadius);
                dest.Add(new SpriteCmd(
                    new Vector2(worldPos.X + offset.X, worldPos.Y + offset.Y),
                    StampAtlas.SourceRect(cCell),
                    Tint(L, rNorm, gNorm, bNorm, coreA),
                    rng2.NextFloat() * MathF.Tau,
                    new Vector2(sc, sc),
                    coreR * 1.2f,
                    pr));
            }
        }

        // Layer 1: main wax chunks
        for (int k = 0; k < chunks; k++)
        {
            float u = rng.NextFloat() - 0.5f;
            if (L.EdgeBell > 0f)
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
                float tooth = toothMode == 1 ? GrainField.At(gfield!, gTexel, wx, wy) : PaperTooth.At(wx, wy);
                cover = PaperTooth.SmoothStep(L.CoverLo0 - L.CoverLoPress * pr, L.CoverHi0 - L.CoverHiPress * pr, tooth);
            }
            if (cover < L.CoverCut)
            {
                rng.Skip(4);
                continue;
            }

            float alpha = Math.Clamp((L.AlphaBase + L.AlphaPress * pr) * cover * (L.AlphaVarBase + L.AlphaVarSpan * rng.NextFloat()) * op * chunkComp, 0f, 1f);
            if (alpha < 0.004f)
            {
                rng.Skip(3);
                continue;
            }

            float chunkR = rad * (L.ChunkRBase + L.ChunkRSpan * rng.NextFloat());
            float rndRot = rng.NextFloat();
            float rot = L.RotFollow >= 0.99f
                ? ang + (rndRot - 0.5f) * L.RotJitter
                : (L.RotFollow <= 0.01f ? rndRot * MathF.Tau : ang * L.RotFollow + (rndRot - 0.5f) * (L.RotJitter + (1f - L.RotFollow) * MathF.Tau));
            int cell = GenericCell(L.ChunkShape, rng.NextUInt());
            float sc = Math.Max(0.014f, chunkR / L.ChunkScaleDiv);

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sc, sc * L.ChunkYScale),
                chunkR * 1.6f,
                pr));
        }

        // Layer 2: ragged outer wax crumbs along the stroke margins (masked with the same paper grain)
        for (int k = 0; k < crumbs; k++)
        {
            float side = (rng.NextUInt() & 1u) == 0 ? 1f : -1f;
            float edgeU = (0.38f + 0.55f * rng.NextFloat()) * side;
            float off = edgeU * rad * L.CrumbSpread * 0.5f * (side > 0f ? wobR : wobL);
            float jx = (rng.NextFloat() - 0.5f) * rad * 0.25f;
            float jy = (rng.NextFloat() - 0.5f) * rad * 0.25f;
            float wx = worldPos.X + nx * off + jx;
            float wy = worldPos.Y + ny * off + jy;

            float alpha = Math.Clamp((L.CrumbAlphaBase + L.CrumbAlphaPress * pr) * (0.55f + 0.9f * rng.NextFloat()) * op * crumbComp, 0f, 1f);
            if (alpha < 0.004f) { rng.Skip(2); continue; }
            float crumbR = rad * (L.CrumbRBase + L.CrumbRSpan * rng.NextFloat());
            float rot = rng.NextFloat() * MathF.Tau;
            int cell = GenericCell(L.CrumbShape, rng.NextUInt());
            float sc = Math.Max(0.012f, crumbR / L.CrumbScaleDiv);

            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sc, sc),
                crumbR * 1.5f,
                pr));
        }

        // Optional heavy-pressure wax burnish sheen
        if (L.SheenAlpha > 0f && pr > L.SheenFrom)
        {
            float heavy = (pr - L.SheenFrom) / Math.Max(0.01f, 1f - L.SheenFrom);
            float off = (rng2.NextFloat() - 0.5f) * rad * L.OffsetSpread * 0.55f;
            float wx = worldPos.X + nx * off;
            float wy = worldPos.Y + ny * off;
            float a = Math.Clamp(L.SheenAlpha * heavy * (0.6f + 0.8f * rng2.NextFloat()) * op * qMul, 0f, 1f);
            int cell = StampAtlas.FlakeStart + (int)(rng2.NextUInt() & (StampAtlas.FlakeCount - 1));
            float sc = Math.Max(0.015f, rad * 0.45f / 15.5f);
            var (sr, sg, sb) = SheenTone(rNorm, gNorm, bNorm, L.SheenLift);
            dest.Add(new SpriteCmd(
                new Vector2(wx + offset.X, wy + offset.Y),
                StampAtlas.SourceRect(cell),
                Tint(L, sr, sg, sb, a),
                ang + (rng2.NextFloat() - 0.5f) * 0.4f,
                new Vector2(sc, sc),
                rad,
                pr));
        }
    }

    private static int BrushHairCell(int shapeMode, uint r) => shapeMode switch
    {
        1 => 4 + (int)(r & 1u),         // crisp fine ink hairs
        2 => 6 + (int)(r & 1u),         // multi-filament hog-bristle clusters
        3 => 2 + (int)(r % 6u),         // mixed fine + cluster
        _ => 1 + (int)(r % 3u),         // silky soft tapered hairs
    };

    /// <summary>
    /// Expressive hair brush: elongated wet ink core plus persistent stroke-locked bristle tracks
    /// that curve along the stroke tangent and split into dry-brush streaks at high speed or light pressure.
    /// Uses <see cref="BrushHairAtlas"/> with isotropic scaling so rotation tracks any stroke angle cleanly.
    /// </summary>
    private static void EmitBrushStamp(
        BrushLook L,
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float ang,
        float speed,
        float arc,
        float step,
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
        int bristles = L.Bristles[qi];
        float bodyComp = L.BodyComp[qi];
        float bristleComp = L.BristleComp[qi];

        float prPow = MathF.Pow(Math.Clamp(pr, 0.01f, 1f), L.PressExp);
        float rad = Math.Max(L.RadMin, size * (L.RadBase + L.RadPress * prPow));
        float nx = -MathF.Sin(ang);
        float ny = MathF.Cos(ang);

        float wob = 1f;
        if (L.EdgeWobble > 0f)
            wob = 1f + L.EdgeWobble * (2f * EdgeNoise(strokeSeed, 31u, arc / Math.Max(1f, L.EdgeWobbleLen)) - 1f);

        float sp = Math.Clamp(speed, 0f, 1f);

        // Layer 1: central wet ink body (thins when moving fast into dry-brush)
        if (L.BodyAlphaBase > 0f || L.BodyAlphaPress > 0f)
        {
            float dryBody = Math.Clamp(1f - L.BodyDryFade * sp * (1.15f - 0.55f * pr), 0.05f, 1f);
            float bodyAlpha = Math.Clamp((L.BodyAlphaBase + L.BodyAlphaPress * pr) * dryBody * op * bodyComp, 0f, 1f);
            if (bodyAlpha >= 0.004f)
            {
                float bodyHalfLen = Math.Max(rad * L.BodyRadMul * L.BodyAspect, step * 1.4f);
                float bodySc = Math.Max(0.015f, bodyHalfLen / BrushHairAtlas.UnitHalfLen);
                int bodyCell = L.BodyShape == 1 ? 1 : 0;
                dest.Add(new SpriteCmd(
                    new Vector2(worldPos.X + offset.X, worldPos.Y + offset.Y),
                    BrushHairAtlas.SourceRect(bodyCell),
                    Tint(L, rNorm, gNorm, bNorm, bodyAlpha),
                    ang + (rng.NextFloat() - 0.5f) * L.RotJitter * 0.5f,
                    new Vector2(bodySc, bodySc),
                    bodyHalfLen * 1.15f,
                    pr));
            }
        }

        // Layer 2: persistent stroke-locked bristle tracks distributed across the brush width
        for (int b = 0; b < bristles; b++)
        {
            float baseSlot = bristles > 1 ? ((b + 0.5f) / bristles - 0.5f) * 2f : 0f;
            float permJit = (LatticeHash(strokeSeed, 21u, b) - 0.5f) * (1.15f / Math.Max(1, bristles));
            float u = Math.Clamp(baseSlot + permJit, -1f, 1f);
            if (L.EdgeBell > 0f)
            {
                float au = MathF.Abs(u);
                u = MathF.Sign(u) * MathF.Pow(au, 1f + L.EdgeBell * 0.75f);
            }
            if (L.BristleWander > 0f)
            {
                float drift = (2f * EdgeNoise(strokeSeed, (uint)(100 + b), arc / Math.Max(2f, L.BristleWanderLen)) - 1f) * L.BristleWander;
                u = Math.Clamp(u + drift, -1.08f, 1.08f);
            }

            // Dry-brush bristle splitting along continuous arc streaks
            float vis = 1f;
            if (L.DrySplit > 0f)
            {
                float load = EdgeNoise(strokeSeed, (uint)(200 + b), arc / Math.Max(2f, L.DryStreakLen));
                float dryThresh = L.DrySplit * (0.18f + 0.58f * sp + 0.34f * (1f - pr)) * (0.42f + 0.78f * MathF.Abs(u));
                vis = PaperTooth.SmoothStep(dryThresh - 0.14f, dryThresh + 0.14f, load);
                if (vis < 0.02f) continue;
            }

            float off = u * rad * L.FlatWidth * wob;
            float edgeFall = 1f - 0.25f * L.EdgeBell * u * u;
            float bVar = 0.72f + 0.56f * LatticeHash(strokeSeed, 25u, b);
            float alpha = Math.Clamp((L.BristleAlphaBase + L.BristleAlphaPress * pr) * vis * edgeFall * bVar * op * bristleComp, 0f, 1f);
            if (alpha < 0.004f) continue;

            float thick = Math.Max(0.45f, rad * (L.BristleThickBase + L.BristleThickSpan * LatticeHash(strokeSeed, 23u, b)));
            float halfLen = Math.Max(step * 1.45f, thick * L.BristleLenMul);
            float sc = Math.Max(0.015f, halfLen / BrushHairAtlas.UnitHalfLen);
            int cell = BrushHairCell(L.BristleShape, (uint)(b * 7 + (int)(strokeSeed & 7u)));
            float rot = ang + (rng.NextFloat() - 0.5f) * L.RotJitter;

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + nx * off + offset.X, worldPos.Y + ny * off + offset.Y),
                BrushHairAtlas.SourceRect(cell),
                Tint(L, rNorm, gNorm, bNorm, alpha),
                rot,
                new Vector2(sc, sc),
                halfLen * 1.15f,
                pr));
        }
    }

    /// <summary>
    /// Emits inverted-coverage watercolor dabs from <see cref="WatercolorAtlas"/> for
    /// <see cref="CanvasBlend.Min"/> max accumulation in a scratch buffer (study 3.5).
    /// </summary>
    private static void EmitWatercolorStamp(
        WatercolorLook L,
        float size,
        Vector2 worldPos,
        Vector2 offset,
        float pr,
        float arc,
        uint strokeSeed,
        uint stampIndex,
        ref StampRng rng,
        PenQualityLevel quality,
        List<SpriteCmd> dest)
    {
        int qi = (int)quality;
        int dabs = L.Dabs[qi];
        float rad = Math.Max(L.RadMin, size * (L.RadBase + L.RadPress * pr));
        if (L.EdgeWobble > 0f)
            rad *= 1f + L.EdgeWobble * (2f * EdgeNoise(strokeSeed, 41u, arc / Math.Max(1f, L.EdgeWobbleLen)) - 1f);

        float strength = Math.Clamp(L.PressAlphaMin + (1f - L.PressAlphaMin) * pr, 0.25f, 1f);
        int tier = Math.Clamp((int)MathF.Round((strength - 0.25f) / 0.75f * (WatercolorAtlas.TierCount - 1)), 0, WatercolorAtlas.TierCount - 1);

        for (int i = 0; i < dabs; i++)
        {
            float jScale = i == 0 ? L.DabJitter * 0.55f : L.DabJitter;
            float jx = (rng.NextFloat() - 0.5f) * rad * jScale;
            float jy = (rng.NextFloat() - 0.5f) * rad * jScale;
            float rLocal = i == 0 ? rad : rad * (0.86f + 0.18f * rng.NextFloat());
            float sc = Math.Max(0.02f, rLocal / WatercolorAtlas.UnitRadius);
            float asp = L.DabAspectSpan > 0f ? 1f + L.DabAspectSpan * (rng.NextFloat() - 0.5f) : 1f;
            float rot = rng.NextFloat() * MathF.Tau;
            int shape = L.ShapeVariant == 0
                ? (int)(rng.NextUInt() & 1u)
                : 2 + (int)(rng.NextUInt() & 1u);

            dest.Add(new SpriteCmd(
                new Vector2(worldPos.X + jx + offset.X, worldPos.Y + jy + offset.Y),
                WatercolorAtlas.SourceRect(shape, tier),
                Vector4.One,
                rot,
                new Vector2(sc * asp, sc / asp),
                rLocal * MathF.Max(asp, 1f / asp) * (31f / WatercolorAtlas.UnitRadius),
                pr));
        }
    }

    /// <summary>
    /// Draws watercolor dabs into an offscreen scratch target using <see cref="CanvasBlend.Min"/>
    /// (De Morgan max accumulation: <c>max(A,B) = 1 - min(1-A, 1-B)</c>), then composites once
    /// onto <paramref name="ds"/> through a wet-fringe transfer curve and optional world-locked
    /// cold-press paper granulation mask. Pure Win2D built-ins (no custom HLSL).
    /// </summary>
    private static (int Stamps, int Sprites) DrawWatercolorDirect(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke s,
        Vector2 offset,
        int pointLimit,
        Color color,
        float layerMul,
        PenQualityLevel quality,
        WatercolorLook L)
    {
        var pts = s.Points;
        int n = Math.Min(pointLimit, pts.Count);
        if (n <= 0 || layerMul <= 0f) return (0, 0);

        float op = Math.Clamp((s.Opacity ?? 1f) * layerMul, 0.02f, 1f) * (color.A / 255f);
        var list = RentSpriteList();
        try
        {
            var (stamps, sprites, _) = CollectSprites(
                s, offset, 0, n, s.ArcStart, color, layerMul, quality, list, L);
            if (list.Count == 0) return (stamps, sprites);

            // Compute tight world bounds of emitted sprites (never clipped)
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < list.Count; i++)
            {
                var sp = list[i];
                float r = EffectiveRadius(in sp);
                if (sp.Position.X - r < minX) minX = sp.Position.X - r;
                if (sp.Position.Y - r < minY) minY = sp.Position.Y - r;
                if (sp.Position.X + r > maxX) maxX = sp.Position.X + r;
                if (sp.Position.Y + r > maxY) maxY = sp.Position.Y + r;
            }

            var m = ds.Transform;
            float dsScale = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
            float scale = float.IsFinite(dsScale) && dsScale > 0.1f ? Math.Clamp(dsScale, 1f, 4f) : 1f;

            int maxSide = Math.Min(2048, (int)rc.Device.MaximumBitmapSizeInPixels);
            double rawW = Math.Max(2.0, maxX - minX);
            double rawH = Math.Max(2.0, maxY - minY);
            if (rawW * scale > maxSide - 2 || rawH * scale > maxSide - 2)
            {
                float f = (float)Math.Min((maxSide - 2) / (rawW * scale), (maxSide - 2) / (rawH * scale));
                scale *= f;
            }

            double wx = Math.Floor(minX * scale) / scale;
            double wy = Math.Floor(minY * scale) / scale;
            int pxW = Math.Clamp((int)Math.Ceiling((maxX - wx) * scale), 1, maxSide);
            int pxH = Math.Clamp((int)Math.Ceiling((maxY - wy) * scale), 1, maxSide);
            double ww = pxW / (double)scale;
            double wh = pxH / (double)scale;

            using var scratch = new CanvasRenderTarget(rc, pxW, pxH, 96f);
            using (var sds = scratch.CreateDrawingSession())
            {
                sds.Clear(Colors.White);
                sds.Transform = Matrix3x2.CreateTranslation((float)-wx, (float)-wy) * Matrix3x2.CreateScale(scale);
                DrawWatercolorSpritesMin(sds, WatercolorAtlas.GetBitmap(rc), list);
            }

            CompositeWatercolorScratch(ds, rc, scratch, new Rect(wx, wy, ww, wh), color, op, L, offset);
            return (stamps, sprites);
        }
        finally
        {
            ReturnSpriteList(list);
        }
    }

    internal static void DrawWatercolorSpritesMin(CanvasDrawingSession sds, CanvasBitmap wcAtlas, List<SpriteCmd> list)
    {
        if (list.Count == 0) return;
        var prevBlend = sds.Blend;
        var prevAa = sds.Antialiasing;
        sds.Antialiasing = CanvasAntialiasing.Aliased;
        sds.Blend = CanvasBlend.Min;
        try
        {
            DrawSpriteListFast(sds, wcAtlas, list);
        }
        finally
        {
            sds.Blend = prevBlend;
            sds.Antialiasing = prevAa;
        }
    }

    internal static void DrawWatercolorSubsetMin(
        CanvasDrawingSession sds, CanvasBitmap wcAtlas, List<SpriteCmd> list,
        float wx, float wy, float wx1, float wy1)
    {
        if (list.Count == 0) return;
        var prevBlend = sds.Blend;
        var prevAa = sds.Antialiasing;
        sds.Antialiasing = CanvasAntialiasing.Aliased;
        sds.Blend = CanvasBlend.Min;
        try
        {
            DrawSpriteSubsetFast(sds, wcAtlas, list, wx, wy, wx1, wy1, band: -1, unmaskedOnly: false, straightTint: true);
        }
        finally
        {
            sds.Blend = prevBlend;
            sds.Antialiasing = prevAa;
        }
    }

    private static float[] BuildWatercolorTable(WatercolorLook L)
    {
        const int n = 64;
        var tbl = new float[n];
        float fc = Math.Clamp(L.FringeCenter, 0.08f, 0.85f);
        float fw = Math.Max(0.05f, L.FringeWidth);
        float soft = Math.Clamp(L.EdgeSoftness, 0.04f, 0.6f);
        float riseEnd = Math.Max(0.06f, fc * (0.65f + 0.55f * soft));
        for (int i = 1; i < n; i++)
        {
            float c = i / (float)(n - 1);
            float edgeIn = PaperTooth.SmoothStep(0f, riseEnd, c);
            float dist = (c - fc) / fw;
            float bump = MathF.Exp(-1.35f * dist * dist);
            float a = edgeIn * (L.InteriorAlpha + (L.FringeAlpha - L.InteriorAlpha) * bump);
            tbl[i] = Math.Clamp(a, 0f, 1f);
        }
        tbl[0] = 0f;
        return tbl;
    }

    internal static void CompositeWatercolorScratch(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        CanvasBitmap scratch,
        Rect dstRect,
        Color color,
        float op,
        WatercolorLook L,
        Vector2 offset) =>
        CompositeWatercolorScratch(ds, rc, scratch, dstRect, new Rect(0, 0, scratch.Size.Width, scratch.Size.Height), color, op, L, offset);

    internal static void CompositeWatercolorScratch(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        CanvasBitmap scratch,
        Rect dstRect,
        Rect srcRect,
        Color color,
        float op,
        WatercolorLook L,
        Vector2 offset)
    {
        float cR = color.R / 255f;
        float cG = color.G / 255f;
        float cB = color.B / 255f;

        using var invert = new ColorMatrixEffect
        {
            Source = scratch,
            ClampOutput = true,
            ColorMatrix = new Matrix5x4
            {
                M11 = -1f, M22 = -1f, M33 = 0f, M44 = 1f,
                M51 = 1f,  M52 = 1f,  M53 = 0f, M54 = 0f,
            }
        };

        using var fringe = new TableTransferEffect
        {
            Source = invert,
            RedTable = BuildWatercolorTable(L),
            GreenDisable = true,
            BlueDisable = true,
            AlphaDisable = true,
            ClampOutput = true,
        };

        ColorMatrixEffect? rCopy = null;
        ColorMatrixEffect? gCopy = null;
        ArithmeticCompositeEffect? mul = null;
        ICanvasImage alphaSrc = fringe;

        try
        {
            if (L.PressAlphaMin < 0.99f)
            {
                rCopy = new ColorMatrixEffect
                {
                    Source = fringe,
                    ClampOutput = true,
                    ColorMatrix = new Matrix5x4 { M11 = 1f, M12 = 1f, M13 = 1f, M44 = 1f }
                };
                gCopy = new ColorMatrixEffect
                {
                    Source = fringe,
                    ClampOutput = true,
                    ColorMatrix = new Matrix5x4 { M21 = 1f, M22 = 1f, M23 = 1f, M44 = 1f }
                };
                mul = new ArithmeticCompositeEffect
                {
                    Source1 = rCopy,
                    Source2 = gCopy,
                    MultiplyAmount = 1f,
                    Source1Amount = 0f,
                    Source2Amount = 0f,
                    Offset = 0f,
                    ClampOutput = true,
                };
                alphaSrc = mul;
            }

            using var tint = new ColorMatrixEffect
            {
                Source = alphaSrc,
                ClampOutput = true,
                // ColorMatrixEffect operates in straight-alpha space (unpremultiplies, applies matrix,
                // re-premultiplies by output A). Putting straight RGB in M51..M53 and alpha in M14
                // avoids double-premultiplying the color into grey on translucent watercolor washes.
                ColorMatrix = new Matrix5x4
                {
                    M51 = cR,
                    M52 = cG,
                    M53 = cB,
                    M14 = op,
                }
            };

            if (L.Grain is { Mask: true } grain)
            {
                bool zeroOff = offset.X == 0f && offset.Y == 0f;
                CanvasImageBrush? ownedBrush = null;
                var brush = zeroOff
                    ? GrainField.GetDefaultBrushes(rc, grain)[1]
                    : (ownedBrush = new CanvasImageBrush(rc, GrainField.GetMasks(rc, grain)[1])
                    {
                        ExtendX = CanvasEdgeBehavior.Wrap,
                        ExtendY = CanvasEdgeBehavior.Wrap,
                        Interpolation = CanvasImageInterpolation.Linear,
                        Transform = Matrix3x2.CreateScale(grain.TexelWorld) * Matrix3x2.CreateTranslation(offset)
                    });
                try
                {
                    using var layer = ds.CreateLayer(brush, dstRect);
                    ds.DrawImage(tint, dstRect, srcRect);
                }
                finally
                {
                    ownedBrush?.Dispose();
                }
            }
            else
            {
                ds.DrawImage(tint, dstRect, srcRect);
            }
        }
        finally
        {
            mul?.Dispose();
            gCopy?.Dispose();
            rCopy?.Dispose();
        }
    }

    /// <summary>
    /// Vector chisel-nib Marker rendered in ONE single pass (using a single winding-filled
    /// <see cref="CanvasGeometry"/> of swept chisel convex hulls) so self-overlaps within one
    /// stroke NEVER darken, while separate overlapping strokes layer naturally.
    /// </summary>
    private static int DrawMarkerRibbon(
        CanvasDrawingSession ds,
        ICanvasResourceCreator rc,
        PenStroke s,
        Vector2 offset,
        int pointLimit,
        Color color,
        float layerMul,
        PenQualityLevel quality,
        MarkerLook L)
    {
        var pts = s.Points;
        int n = Math.Min(pointLimit, pts.Count);
        if (n <= 0 || layerMul <= 0f) return 0;

        float op = MarkerOpacity(s, color, layerMul, L);
        if (n > MarkerWholeMax)
        {
            DrawMarkerInChunks(ds, rc, s, offset, n, color, op, quality, L);
            return n - 1;
        }

        if (L.EdgeSoftness > 0.05f)
        {
            s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
            float pad = BakePadFor(s, L);
            var clip = new Rect(bx0 + offset.X - pad, by0 + offset.Y - pad,
                Math.Max(2f, bx1 - bx0 + pad * 2f), Math.Max(2f, by1 - by0 + pad * 2f));
            using var layer = ds.CreateLayer(op, clip);
            using var geo = BuildMarkerRibbon(rc, s, offset, 0, n - 1, quality, L);
            FillMarker(ds, rc, geo, Color.FromArgb(255, color.R, color.G, color.B), L);
        }
        else
        {
            byte outA = (byte)Math.Clamp((int)MathF.Round(op * 255f), 1, 255);
            using var geo = BuildMarkerRibbon(rc, s, offset, 0, n - 1, quality, L);
            ds.FillGeometry(geo, Color.FromArgb(outA, color.R, color.G, color.B));
        }

        return Math.Max(1, n - 1);
    }

    /// <summary>Points per piece when a marker stroke is laid down piece by piece, and how many points two
    /// neighbouring pieces share. One outline for the whole stroke costs more than its length: a stroke that
    /// keeps crossing itself took 23 ms a frame at 3,000 points and 190 ms at 8,000 (CONCEPTS-REF 73).</summary>
    internal const int MarkerChunk = 96, MarkerChunkOverlap = 12;
    /// <summary>Saved strokes up to this many points are filled as one outline, exactly as on the pick sheet.</summary>
    internal const int MarkerWholeMax = 768;

    /// <summary>Rounded to a whole level of 255, so every way of drawing a marker comes out the same.</summary>
    internal static float MarkerOpacity(PenStroke s, Color color, float layerMul, MarkerLook L) =>
        Math.Clamp(MathF.Round(Math.Clamp((s.Opacity ?? 1f) * layerMul * L.BaseAlpha, 0.02f, 1f) * color.A), 1f, 255f) / 255f;

    /// <summary>Lays one ribbon down opaque: crisp, or with the soft felt bleed around it.</summary>
    private static void FillMarker(CanvasDrawingSession ds, ICanvasResourceCreator rc, CanvasGeometry geo, Color solid, MarkerLook L)
    {
        if (L.EdgeSoftness <= 0.05f)
        {
            ds.FillGeometry(geo, solid);
            return;
        }
        using var cl = new CanvasCommandList(rc);
        using (var clds = cl.CreateDrawingSession())
            clds.FillGeometry(geo, solid);
        using var blur = new GaussianBlurEffect
        {
            Source = cl,
            BlurAmount = Math.Clamp(L.EdgeSoftness * 0.85f, 0.2f, 4f),
            BorderMode = EffectBorderMode.Soft,
        };
        ds.DrawImage(blur);
        ds.FillGeometry(geo, Color.FromArgb(235, solid.R, solid.G, solid.B));
    }

    /// <summary>Adds the piece <c>[first .. last]</c> to an opaque mask (white = no ink, black = ink), keeping at
    /// every pixel whichever of old and new is darker. So a piece can be drawn again as it grows, and pieces
    /// that share points or cross each other never darken: the same rule as one outline for the whole stroke.
    /// <paramref name="work"/> is a scratch target of the mask's own size.</summary>
    internal static void AddMarkerPiece(
        CanvasRenderTarget mask, CanvasRenderTarget work, Matrix3x2 worldToPx, CanvasGeometry piece, MarkerLook L)
    {
        using (var wds = work.CreateDrawingSession())
        {
            wds.Clear(Colors.White);
            wds.Transform = worldToPx;
            FillMarker(wds, work, piece, Colors.Black, L);
        }
        using var mds = mask.CreateDrawingSession();
        mds.Antialiasing = CanvasAntialiasing.Aliased;
        mds.Blend = CanvasBlend.Min;
        // A sprite, because DrawImage refuses every blend but the ordinary one.
        using var sb = mds.CreateSpriteBatch(CanvasSpriteSortMode.None, CanvasImageInterpolation.NearestNeighbor);
        sb.Draw(work, Vector2.Zero);
    }

    /// <summary>Colours a mask from <see cref="AddMarkerPiece"/> in once, at the stroke's opacity.</summary>
    internal static void CompositeMarkerMask(
        CanvasDrawingSession ds, CanvasBitmap mask, Rect dst, Rect src, Color color, float op)
    {
        using var tint = new ColorMatrixEffect
        {
            Source = mask,
            ClampOutput = true,
            ColorMatrix = new Matrix5x4
            {
                M51 = color.R / 255f, M52 = color.G / 255f, M53 = color.B / 255f,
                M14 = -op, M54 = op,
            }
        };
        ds.DrawImage(tint, dst, src);
    }

    /// <summary>The next piece of a marker stroke that starts at <paramref name="first"/>: its last point, and
    /// where the piece after it starts. Drawing live and drawing from the file cut at the same places.</summary>
    internal static (int Last, int Next) MarkerPiece(int first, int count) =>
        count - 1 - first > MarkerChunk
            ? (first + MarkerChunk, first + MarkerChunk - MarkerChunkOverlap)
            : (count - 1, count);

    private static void DrawMarkerInChunks(
        CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s, Vector2 offset, int n,
        Color color, float op, PenQualityLevel quality, MarkerLook L)
    {
        s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
        float pad = BakePadFor(s, L);
        var m = ds.Transform;
        float dsScale = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        float scale = float.IsFinite(dsScale) && dsScale > 0.1f ? Math.Clamp(dsScale, 1f, 4f) : 1f;
        int maxSide = Math.Min(2048, (int)rc.Device.MaximumBitmapSizeInPixels);
        double rawW = bx1 - bx0 + pad * 2.0, rawH = by1 - by0 + pad * 2.0;
        double fit = Math.Min((maxSide - 2) / (rawW * scale), (maxSide - 2) / (rawH * scale));
        if (fit < 1.0) scale *= (float)fit;
        double wx = Math.Floor((bx0 - pad) * scale) / scale, wy = Math.Floor((by0 - pad) * scale) / scale;
        int pxW = Math.Clamp((int)Math.Ceiling((bx1 + pad - wx) * scale), 1, maxSide);
        int pxH = Math.Clamp((int)Math.Ceiling((by1 + pad - wy) * scale), 1, maxSide);
        var worldToPx = Matrix3x2.CreateTranslation((float)-wx, (float)-wy) * Matrix3x2.CreateScale(scale);

        using var mask = new CanvasRenderTarget(rc, pxW, pxH, 96f);
        using var work = new CanvasRenderTarget(rc, pxW, pxH, 96f);
        using (var mds = mask.CreateDrawingSession()) mds.Clear(Colors.White);
        for (int first = 0; first < n;)
        {
            var (last, next) = MarkerPiece(first, n);
            using var geo = BuildMarkerRibbon(rc, s, Vector2.Zero, first, last, quality, L);
            AddMarkerPiece(mask, work, worldToPx, geo, L);
            first = next;
        }
        CompositeMarkerMask(ds, mask,
            new Rect(wx + offset.X, wy + offset.Y, pxW / (double)scale, pxH / (double)scale),
            new Rect(0, 0, pxW, pxH), color, op);
    }

    /// <summary>The outline of points <c>[first .. last]</c>: the swept nib as one winding-filled figure.</summary>
    internal static CanvasGeometry BuildMarkerRibbon(
        ICanvasResourceCreator rc, PenStroke s, Vector2 offset, int first, int last, PenQualityLevel quality, MarkerLook L)
    {
        var pts = s.Points;
        float radAng = L.NibAngleDeg * (MathF.PI / 180f);
        var u = new Vector2(MathF.Cos(radAng), MathF.Sin(radAng));
        var v = new Vector2(-u.Y, u.X);

        int tipVerts = L.TipRoundness <= 0.01f ? 4 : (quality == PenQualityLevel.Fast ? 6 : quality == PenQualityLevel.High ? 10 : 8);
        float minStepSq = quality == PenQualityLevel.Fast ? 1.4f * 1.4f : 0.25f * 0.25f;

        {
            using var pb = new CanvasPathBuilder(rc);
            pb.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);

            Span<Vector2> polyA = stackalloc Vector2[12];
            Span<Vector2> polyB = stackalloc Vector2[12];
            Span<Vector2> combined = stackalloc Vector2[24];
            Span<Vector2> hull = stackalloc Vector2[24];

            void MakeTip(Vector2 center, float pressure, Span<Vector2> dst)
            {
                float pr = PenRenderVersion.EvaluateStampedPressure(s, pressure);
                float pScale = Math.Max(0.25f, 1f + L.PressWidth * (pr - 0.5f));
                float hw = Math.Max(L.MinWidth * 0.5f, s.Size * L.WidthMul * 0.5f * pScale);
                float ht = Math.Max(L.MinWidth * 0.35f, hw * L.ThinRatio);

                if (tipVerts == 4)
                {
                    dst[0] = center + u * hw + v * ht;
                    dst[1] = center - u * hw + v * ht;
                    dst[2] = center - u * hw - v * ht;
                    dst[3] = center + u * hw - v * ht;
                }
                else
                {
                    // Rounded stadium / bullet-chisel profile
                    float cornerR = MathF.Min(hw, ht) * Math.Clamp(L.TipRoundness, 0.1f, 1f);
                    float coreU = MathF.Max(0f, hw - cornerR);
                    float coreV = MathF.Max(0f, ht - cornerR);
                    for (int k = 0; k < tipVerts; k++)
                    {
                        float th = k * MathF.Tau / tipVerts;
                        float ct = MathF.Cos(th), st = MathF.Sin(th);
                        float pu = MathF.Sign(ct) * coreU + ct * cornerR;
                        float pv = MathF.Sign(st) * coreV + st * cornerR;
                        dst[k] = center + u * pu + v * pv;
                    }
                }
            }

            void EmitPoly(ReadOnlySpan<Vector2> p, int count)
            {
                if (count < 3) return;
                pb.BeginFigure(p[0]);
                for (int k = 1; k < count; k++) pb.AddLine(p[k]);
                pb.EndFigure(CanvasFigureLoop.Closed);
            }

            if (last <= first)
            {
                MakeTip(new Vector2(pts[first].X, pts[first].Y) + offset, pts[first].Pressure, polyA);
                EmitPoly(polyA, tipVerts);
            }
            else
            {
                var prevPt = new Vector2(pts[first].X, pts[first].Y) + offset;
                MakeTip(prevPt, pts[first].Pressure, polyA);
                bool anySeg = false;

                for (int i = first + 1; i <= last; i++)
                {
                    var curPt = new Vector2(pts[i].X, pts[i].Y) + offset;
                    float dx = curPt.X - prevPt.X;
                    float dy = curPt.Y - prevPt.Y;
                    if (i < last && dx * dx + dy * dy < minStepSq) continue;

                    MakeTip(curPt, pts[i].Pressure, polyB);
                    for (int k = 0; k < tipVerts; k++)
                    {
                        combined[k] = polyA[k];
                        combined[tipVerts + k] = polyB[k];
                    }
                    int hc = ConvexHullCcw(combined[..(tipVerts * 2)], hull);
                    EmitPoly(hull, hc);
                    anySeg = true;

                    polyB[..tipVerts].CopyTo(polyA);
                    prevPt = curPt;
                }

                if (!anySeg)
                    EmitPoly(polyA, tipVerts);
            }

            return CanvasGeometry.CreatePath(pb);
        }
    }

    private static int ConvexHullCcw(Span<Vector2> pts, Span<Vector2> outHull)
    {
        int n = pts.Length;
        if (n <= 2)
        {
            pts.CopyTo(outHull);
            return n;
        }
        // Insertion sort by (X, Y) — tiny n (8..20), zero allocations
        for (int i = 1; i < n; i++)
        {
            var key = pts[i];
            int j = i - 1;
            while (j >= 0 && (pts[j].X > key.X || (pts[j].X == key.X && pts[j].Y > key.Y)))
            {
                pts[j + 1] = pts[j];
                j--;
            }
            pts[j + 1] = key;
        }

        static float Cross(Vector2 o, Vector2 a, Vector2 b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        int k = 0;
        for (int i = 0; i < n; i++)
        {
            while (k >= 2 && Cross(outHull[k - 2], outHull[k - 1], pts[i]) <= 1e-6f) k--;
            outHull[k++] = pts[i];
        }
        int t = k + 1;
        for (int i = n - 2; i >= 0; i--)
        {
            while (k >= t && Cross(outHull[k - 2], outHull[k - 1], pts[i]) <= 1e-6f) k--;
            outHull[k++] = pts[i];
        }
        return Math.Max(1, k - 1);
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

    private static float LocalBrushAngle(List<StrokePoint> pts, int idx)
    {
        var a = pts[Math.Max(0, idx - 1)];
        var b = pts[idx];
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1e-4f) return BackwardAngle(pts, idx);
        float ux = dx / len, uy = dy / len;
        if (idx >= 2)
        {
            var prev = pts[idx - 2];
            float pdx = a.X - prev.X, pdy = a.Y - prev.Y;
            float plen = MathF.Sqrt(pdx * pdx + pdy * pdy);
            if (plen > 1e-4f)
            {
                float pux = pdx / plen, puy = pdy / plen;
                // Only blend with previous segment when turning smoothly (dot > 0.5)
                if (ux * pux + uy * puy > 0.5f)
                {
                    ux = ux * 0.72f + pux * 0.28f;
                    uy = uy * 0.72f + puy * 0.28f;
                }
            }
        }
        return MathF.Atan2(uy, ux);
    }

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

    /// <summary>
    /// Direct2D bulk <c>ID2D1SpriteBatch::AddSprites</c> submitter via Win2D's
    /// <c>ICanvasResourceWrapperNative</c> interop. Submits all sprites in a single COM
    /// call instead of one WinRT call per sprite (eliminating ~90% of CPU marshaling
    /// overhead on dense strokes while producing bit-identical GPU output). Falls back
    /// cleanly to <see cref="CanvasSpriteBatch"/> if interop is unavailable.
    /// </summary>
    private static class NativeSpriteBatch
    {
        private static Guid IidWrapper = new("5F10688D-EA55-4D55-A3B0-4DDB55C0C20A");
        private static Guid IidDc3 = new("235a7496-8351-414c-bcd4-6672ab2d8e00");
        private static Guid IidBitmap = new("a2296057-ea42-4099-983b-539fb6505426");

        private const int SlotGetNativeResource = 3;
        private const int SlotDc3CreateSpriteBatch = 106;
        private const int SlotDc3DrawSpriteBatch = 107;
        private const int SlotSbAddSprites = 4;
        private const uint D2dInterpLinear = 1;
        private const uint D2dSpriteOptionsNone = 0;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetNativeResourceFn(nint self, nint device, float dpi, ref Guid iid, out nint resource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateSpriteBatchFn(nint dc3, out nint spriteBatch);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DrawSpriteBatchFn(nint dc3, nint spriteBatch, uint startIndex, uint spriteCount, nint bitmap, uint interpolationMode, uint spriteOptions);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AddSpritesFn(
            nint spriteBatch, uint spriteCount,
            nint dstRects, nint srcRects, nint colors, nint transforms,
            uint dstStride, uint srcStride, uint colorStride, uint xfStride);

        [StructLayout(LayoutKind.Sequential)]
        private struct RectF { public float Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RectU { public uint Left, Top, Right, Bottom; }

        private sealed class Buffers
        {
            public readonly RectF[] SharedDst = { new() { Left = -StampAtlas.CenterOrigin.X, Top = -StampAtlas.CenterOrigin.Y, Right = StampAtlas.CellSize - StampAtlas.CenterOrigin.X, Bottom = StampAtlas.CellSize - StampAtlas.CenterOrigin.Y } };
            public RectU[] Src = new RectU[1024];
            public Vector4[] Colors = new Vector4[1024];
            public Matrix3x2[] Xf = new Matrix3x2[1024];

            public void Ensure(int n)
            {
                if (Src.Length >= n) return;
                int cap = Src.Length;
                while (cap < n) cap <<= 1;
                Src = new RectU[cap];
                Colors = new Vector4[cap];
                Xf = new Matrix3x2[cap];
            }
        }

        [ThreadStatic] private static Buffers? _bufs;
        private static Buffers GetBufs(int need)
        {
            var b = _bufs ??= new Buffers();
            b.Ensure(need);
            return b;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteSprite(Buffers b, int idx, in SpriteCmd cmd, Vector4 tint)
        {
            uint sx = (uint)cmd.SourceRect.X;
            uint sy = (uint)cmd.SourceRect.Y;
            b.Src[idx] = new RectU { Left = sx, Top = sy, Right = sx + (uint)cmd.SourceRect.Width, Bottom = sy + (uint)cmd.SourceRect.Height };
            b.Colors[idx] = tint;
            float c = MathF.Cos(cmd.Rotation);
            float s = MathF.Sin(cmd.Rotation);
            b.Xf[idx] = new Matrix3x2(
                c * cmd.Scale.X, s * cmd.Scale.Y,
                -s * cmd.Scale.X, c * cmd.Scale.Y,
                cmd.Position.X, cmd.Position.Y);
        }

        public static bool TryDrawAll(CanvasDrawingSession ds, CanvasBitmap atlas, ReadOnlySpan<SpriteCmd> span)
        {
            int n = span.Length;
            if (n == 0) return true;
            var b = GetBufs(n);
            for (int i = 0; i < n; i++)
                WriteSprite(b, i, in span[i], span[i].PremulTint);
            return Submit(ds, atlas, b, n);
        }

        public static bool TryDrawBand(CanvasDrawingSession ds, CanvasBitmap atlas, ReadOnlySpan<SpriteCmd> span, int band, bool straightTint)
        {
            var b = GetBufs(span.Length);
            int count = 0;
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var cmd = ref span[i];
                if (cmd.Unmasked) continue;
                float w = BandWeight(band, cmd.Pressure);
                if (w <= 0.002f) continue;
                var tint = straightTint
                    ? new Vector4(cmd.PremulTint.X, cmd.PremulTint.Y, cmd.PremulTint.Z, cmd.PremulTint.W * w)
                    : cmd.PremulTint * w;
                WriteSprite(b, count++, in cmd, tint);
            }
            return count == 0 || Submit(ds, atlas, b, count);
        }

        public static bool TryDrawMaskedAll(CanvasDrawingSession ds, CanvasBitmap atlas, ReadOnlySpan<SpriteCmd> span)
        {
            var b = GetBufs(span.Length);
            int count = 0;
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var cmd = ref span[i];
                if (cmd.Unmasked) continue;
                WriteSprite(b, count++, in cmd, cmd.PremulTint);
            }
            return count == 0 || Submit(ds, atlas, b, count);
        }

        public static bool TryDrawUnmasked(CanvasDrawingSession ds, CanvasBitmap atlas, ReadOnlySpan<SpriteCmd> span)
        {
            var b = GetBufs(span.Length);
            int count = 0;
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var cmd = ref span[i];
                if (!cmd.Unmasked) continue;
                WriteSprite(b, count++, in cmd, cmd.PremulTint);
            }
            return count == 0 || Submit(ds, atlas, b, count);
        }

        public static bool TryDrawTileSubset(
            CanvasDrawingSession ds, CanvasBitmap atlas, ReadOnlySpan<SpriteCmd> span,
            float wx, float wy, float wx1, float wy1,
            int band, bool unmaskedOnly, bool straightTint)
        {
            var b = GetBufs(span.Length);
            int count = 0;
            for (int i = 0; i < span.Length; i++)
            {
                ref readonly var sp = ref span[i];
                if (unmaskedOnly ? !sp.Unmasked : (band >= 0 && sp.Unmasked)) continue;
                float r = EffectiveRadius(in sp);
                if (sp.Position.X + r < wx || sp.Position.X - r > wx1 ||
                    sp.Position.Y + r < wy || sp.Position.Y - r > wy1)
                    continue;
                Vector4 tint;
                if (band >= 0)
                {
                    float w = BandWeight(band, sp.Pressure);
                    if (w <= 0.002f) continue;
                    tint = straightTint
                        ? new Vector4(sp.PremulTint.X, sp.PremulTint.Y, sp.PremulTint.Z, sp.PremulTint.W * w)
                        : sp.PremulTint * w;
                }
                else
                {
                    tint = sp.PremulTint;
                }
                WriteSprite(b, count++, in sp, tint);
            }
            return count == 0 || Submit(ds, atlas, b, count);
        }

        private sealed record CachedFn<T>(nint Ptr, T Fn) where T : Delegate;

        private static CachedFn<GetNativeResourceFn>? _cachedGetNative;
        private static CachedFn<CreateSpriteBatchFn>? _cachedCreateSb;
        private static CachedFn<DrawSpriteBatchFn>? _cachedDrawSb;
        private static CachedFn<AddSpritesFn>? _cachedAddSprites;

        private static T ResolveFn<T>(ref CachedFn<T>? slot, nint fnPtr) where T : Delegate
        {
            var cached = Volatile.Read(ref slot);
            if (cached != null && cached.Ptr == fnPtr) return cached.Fn;
            var fn = Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
            Volatile.Write(ref slot, new CachedFn<T>(fnPtr, fn));
            return fn;
        }

        private static bool TryGetNative(object winrtObj, ref Guid targetIid, out nint nativePtr)
        {
            nativePtr = nint.Zero;
            if (winrtObj is not WinRT.IWinRTObject ro) return false;
            nint unk = ro.NativeObject.ThisPtr;
            if (unk == nint.Zero) return false;
            int hr = Marshal.QueryInterface(unk, ref IidWrapper, out nint wrapperPtr);
            if (hr < 0 || wrapperPtr == nint.Zero) return false;
            try
            {
                nint vtbl = Marshal.ReadIntPtr(wrapperPtr);
                nint fnPtr = Marshal.ReadIntPtr(vtbl, SlotGetNativeResource * nint.Size);
                var fn = ResolveFn(ref _cachedGetNative, fnPtr);
                hr = fn(wrapperPtr, nint.Zero, 0f, ref targetIid, out nativePtr);
                return hr >= 0 && nativePtr != nint.Zero;
            }
            finally
            {
                Marshal.Release(wrapperPtr);
            }
        }

        private static bool Submit(CanvasDrawingSession ds, CanvasBitmap atlas, Buffers b, int count)
        {
            nint dc3 = nint.Zero;
            nint bmp = nint.Zero;
            nint batch = nint.Zero;
            try
            {
                if (!TryGetNative(ds, ref IidDc3, out dc3)) return false;
                if (!TryGetNative(atlas, ref IidBitmap, out bmp)) return false;

                nint dcVtbl = Marshal.ReadIntPtr(dc3);
                nint createPtr = Marshal.ReadIntPtr(dcVtbl, SlotDc3CreateSpriteBatch * nint.Size);
                var createSb = ResolveFn(ref _cachedCreateSb, createPtr);
                if (createSb(dc3, out batch) < 0 || batch == nint.Zero) return false;

                nint sbVtbl = Marshal.ReadIntPtr(batch);
                nint addPtr = Marshal.ReadIntPtr(sbVtbl, SlotSbAddSprites * nint.Size);
                var addSprites = ResolveFn(ref _cachedAddSprites, addPtr);

                var hDst = GCHandle.Alloc(b.SharedDst, GCHandleType.Pinned);
                var hSrc = GCHandle.Alloc(b.Src, GCHandleType.Pinned);
                var hCol = GCHandle.Alloc(b.Colors, GCHandleType.Pinned);
                var hXf = GCHandle.Alloc(b.Xf, GCHandleType.Pinned);
                try
                {
                    int hr = addSprites(
                        batch, (uint)count,
                        hDst.AddrOfPinnedObject(),
                        hSrc.AddrOfPinnedObject(),
                        hCol.AddrOfPinnedObject(),
                        hXf.AddrOfPinnedObject(),
                        0u, 16u, 16u, 24u);
                    if (hr < 0) return false;
                }
                finally
                {
                    hXf.Free();
                    hCol.Free();
                    hSrc.Free();
                    hDst.Free();
                }

                var prevAa = ds.Antialiasing;
                if (prevAa != CanvasAntialiasing.Aliased)
                    ds.Antialiasing = CanvasAntialiasing.Aliased;
                try
                {
                    nint drawPtr = Marshal.ReadIntPtr(dcVtbl, SlotDc3DrawSpriteBatch * nint.Size);
                    var drawSb = ResolveFn(ref _cachedDrawSb, drawPtr);
                    drawSb(dc3, batch, 0u, (uint)count, bmp, D2dInterpLinear, D2dSpriteOptionsNone);
                }
                finally
                {
                    if (prevAa != CanvasAntialiasing.Aliased)
                        ds.Antialiasing = prevAa;
                }
                return true;
            }
            finally
            {
                if (batch != nint.Zero) Marshal.Release(batch);
                if (bmp != nint.Zero) Marshal.Release(bmp);
                if (dc3 != nint.Zero) Marshal.Release(dc3);
            }
        }
    }
}
