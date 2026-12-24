using Quill.Models;

namespace Quill.Controls;

/// <summary>
/// One record per stamped pen holding EVERY number that shapes its look, so a look can be chosen
/// from a pick sheet and become the default exactly (variants.json lists these values).
///
/// <para>The defaults reproduce the 870fd20 hard-coded recipe bit for bit: every field here is the
/// constant that used to sit inline in <see cref="StampRenderer"/>, and every new feature
/// (world-locked grain mask, smooth tooth gating, edge wobble, spacing jitter, sheen, extra mist
/// layers, ...) is OFF at its default. The random stream per stamp is unchanged: all new
/// randomness comes from a second, separate stream that is only touched when a feature is on.</para>
///
/// <para>Per-quality arrays are indexed by <see cref="PenQualityLevel"/> (Fast, Normal, High).</para>
/// </summary>
public abstract record PenLook
{
    public string Name { get; init; } = "Now";

    // ---- spacing and bounds -------------------------------------------------------------
    /// <summary>Stamp spacing = max(SpacingMin, size * SpacingFactor * qualityMul).</summary>
    public float SpacingFactor { get; init; }
    public float SpacingMin { get; init; }
    /// <summary>0 = stamps sit at exact arc multiples (today). &gt; 0 shifts each stamp along the
    /// path by up to +/- SpacingJitter/2 of a step (breaks the bead chain).</summary>
    public float SpacingJitter { get; init; }
    /// <summary>Bitmap pad = max(PadMin, size * PadMul + PadAdd).</summary>
    public float PadMul { get; init; }
    public float PadAdd { get; init; }
    public float PadMin { get; init; }

    /// <summary>false = the 870fd20 premultiplied tint (alpha applied to the colour twice: coloured and white ink
    /// look too dim on a dark page). true = straight tint, so ink colour and coverage are both exact.</summary>
    public bool StraightTint { get; init; }

    /// <summary>World-locked grain (null = none). See <see cref="GrainSpec"/>.</summary>
    public GrainSpec? Grain { get; init; }

    public abstract PenType Pen { get; }

    public float Pad(float size) => Math.Max(PadMin, Math.Max(0.5f, size) * PadMul + PadAdd);
}

/// <summary>
/// A world-locked grain field (multi-octave, tileable, smooth-sampled) used in two ways:
/// as an opacity MASK over the stamped stroke (so the texture lines up between stamps, because
/// it is a property of the page and not of each stamp), and as the tooth that gates individual
/// grains (<c>ToothMode = 1</c>). Mask contrast follows pressure: Lo/Hi hold the smoothstep edges
/// at light, mid and heavy pressure, so light pressure catches only the peaks and heavy pressure
/// fills the valleys.
/// </summary>
public sealed record GrainSpec
{
    /// <summary>True = multiply the stroke by the grain mask (needs a drawing session; the wet-stamp
    /// tiles do not apply it yet).</summary>
    public bool Mask { get; init; } = true;
    /// <summary>World px per grain texel (smaller = finer grain).</summary>
    public float TexelWorld { get; init; } = 0.6f;
    /// <summary>Octave weights: coarse hills (about 19 texel cells), medium (5), fine (1.5),
    /// and uncorrelated per-texel speckle.</summary>
    public float Coarse { get; init; } = 0.25f;
    public float Medium { get; init; } = 0.45f;
    public float Fine { get; init; } = 0.60f;
    public float Speckle { get; init; } = 0.25f;
    /// <summary>Domain warp in texels (0 = none); makes the grain organic instead of lattice-like.</summary>
    public float Warp { get; init; } = 3f;
    public int Seed { get; init; } = 7;
    /// <summary>Field side in texels (power of two, at least 512). The grain repeats every Res * TexelWorld world px,
    /// so 2048 at 0.5 repeats only every 1000 px.</summary>
    public int Res { get; init; } = 512;
    /// <summary>Smoothstep edges on the rank-normalised field (0..1, so 0.6 exposes about 40%)
    /// at light, mid and heavy pressure.</summary>
    public float[] Lo { get; init; } = { 0.55f, 0.35f, 0.10f };
    public float[] Hi { get; init; } = { 0.80f, 0.65f, 0.45f };
    /// <summary>Mask value where the grain is "valley" (0 = nothing, 1 = full).</summary>
    public float Floor { get; init; } = 0f;
    /// <summary>Mask value where the grain is "peak".</summary>
    public float Gain { get; init; } = 1f;

    private string? _fieldKey;
    private string? _maskKey;

    /// <summary>Cache key for the generated field (octaves only).</summary>
    public string FieldKey => _fieldKey ??=
        FormattableString.Invariant($"{Coarse:R}|{Medium:R}|{Fine:R}|{Speckle:R}|{Warp:R}|{Seed}|{Res}");

    /// <summary>Cache key for the generated mask bitmaps.</summary>
    public string MaskKey => _maskKey ??= FormattableString.Invariant(
        $"{FieldKey}|{string.Join(",", Lo)}|{string.Join(",", Hi)}|{Floor:R}|{Gain:R}");
}

public sealed record PencilLook : PenLook
{
    public PencilLook()
    {
        SpacingFactor = 0.12f; SpacingMin = 0.5f; PadMul = 1.8f; PadAdd = 4f; PadMin = 4f;
    }

    /// <summary>Which pen this look belongs to: several pens share this record type (CONCEPTS-REF 75).</summary>
    public PenType ForPen { get; init; } = PenType.Pencil;
    public override PenType Pen => ForPen;

    // flakes per stamp and alpha compensation, per quality (Fast, Normal, High)
    public int[] Flakes { get; init; } = { 2, 3, 4 };
    public float[] AlphaComp { get; init; } = { 1.42f, 1.0f, 0.80f };

    // mark radius = max(RadMin, size * (RadBase + RadPress * pressure))
    public float RadMin { get; init; } = 0.35f;
    public float RadBase { get; init; } = 0.22f;
    public float RadPress { get; init; } = 0.34f;

    // flake placement across the stroke and tiny positional jitter
    public float OffsetSpread { get; init; } = 1.6f;
    public float JitterXY { get; init; } = 0.8f;
    /// <summary>0 = uniform across the width (hard, crisp edge, today); 1 = bell-shaped (soft edge).</summary>
    public float EdgeBell { get; init; } = 0f;
    /// <summary>Per-side edge ragged-ness: width modulated by smooth noise along the stroke, 0 = none.</summary>
    public float EdgeWobble { get; init; } = 0f;
    /// <summary>World px per edge wobble feature.</summary>
    public float EdgeWobbleLen { get; init; } = 9f;

    /// <summary>0 = hard-texel PaperTooth gate (today); 1 = smooth world-locked grain field gate;
    /// 2 = no per-flake gate (use the grain mask alone).</summary>
    public int ToothMode { get; init; } = 0;
    public float CoverLo0 { get; init; } = 0.78f;
    public float CoverLoPress { get; init; } = 0.72f;
    public float CoverHi0 { get; init; } = 0.95f;
    public float CoverHiPress { get; init; } = 0.55f;
    public float CoverCut { get; init; } = 0.04f;

    // flake alpha = (AlphaBase + AlphaPress * pr) * cover * (AlphaVarBase + AlphaVarSpan * rnd) * op * comp
    public float AlphaBase { get; init; } = 0.10f;
    public float AlphaPress { get; init; } = 0.34f;
    public float AlphaVarBase { get; init; } = 0.7f;
    public float AlphaVarSpan { get; init; } = 0.6f;
    public float AlphaMin { get; init; } = 0.004f;

    // flake size = rad * (FlakeRBase + FlakeRSpan * rnd); rotation jitter in radians
    public float FlakeRBase { get; init; } = 0.5f;
    public float FlakeRSpan { get; init; } = 0.6f;
    public float RotJitter { get; init; } = 0.9f;
    /// <summary>Flake sprite scale = flakeR / FlakeScaleDiv (the atlas flake is about 31 px long).</summary>
    public float FlakeScaleDiv { get; init; } = 15.5f;
    public float FlakeScaleMin { get; init; } = 0.015f;
    /// <summary>Scales the flake across its short axis (1 = atlas shape, &lt; 1 = needle-like grain).</summary>
    public float FlakeYScale { get; init; } = 1f;
    /// <summary>Stamp shape: 0 = elongated graphite flake (today), 1 = crisp round speck,
    /// 2 = soft radial dab. Set FlakeScaleDiv to suit (flake 15.5, speck 22, soft dab 26).</summary>
    public int ShapeKind { get; init; } = 0;

    /// <summary>Graphite sheen: a faint lighter flake over heavy pressure. 0 = off.</summary>
    public float SheenAlpha { get; init; } = 0f;
    /// <summary>How far the sheen tint moves towards the opposite tone of the ink (0..1).</summary>
    public float SheenLift { get; init; } = 0.5f;
    /// <summary>Pressure above which the sheen appears.</summary>
    public float SheenFrom { get; init; } = 0.6f;
}

public sealed record CharcoalLook : PenLook
{
    public CharcoalLook()
    {
        SpacingFactor = 0.18f; SpacingMin = 0.65f; PadMul = 3.2f; PadAdd = 6f; PadMin = 6f;
    }

    /// <summary>Which pen this look belongs to: several pens share this record type (CONCEPTS-REF 75).</summary>
    public PenType ForPen { get; init; } = PenType.Charcoal;
    public override PenType Pen => ForPen;

    // per quality (Fast, Normal, High)
    public int[] Smudges { get; init; } = { 1, 1, 3 };
    public int[] Grains { get; init; } = { 2, 4, 7 };
    public int[] Specks { get; init; } = { 1, 2, 4 };
    public float[] SmudgeComp { get; init; } = { 1.90f, 1.85f, 0.72f };
    public float[] GrainComp { get; init; } = { 1.75f, 1.22f, 0.76f };

    public float RadMin { get; init; } = 0.5f;
    public float RadBase { get; init; } = 0.55f;
    public float RadPress { get; init; } = 1.0f;
    /// <summary>Radius modulated along the stroke by smooth noise (ragged width), 0 = none.</summary>
    public float EdgeWobble { get; init; } = 0f;
    public float EdgeWobbleLen { get; init; } = 11f;

    // layer 1: faint wide smudge blobs
    public float SmudgeSpread { get; init; } = 1.4f;
    public float SmudgeAlphaBase { get; init; } = 0.035f;
    public float SmudgeAlphaPress { get; init; } = 0.04f;
    public float SmudgeRBase { get; init; } = 0.7f;
    public float SmudgeRSpan { get; init; } = 0.5f;
    public float SmudgeAspectBase { get; init; } = 0.90f;
    public float SmudgeAspectSpan { get; init; } = 0.36f;
    /// <summary>0 = irregular polygon blob (today), 1 = soft radial cloud.</summary>
    public int SmudgeShape { get; init; } = 0;
    public float SmudgeScaleDiv { get; init; } = 18f;

    // layer 2: tooth-gated crumbly grain
    public float GrainSpread { get; init; } = 1.5f;
    /// <summary>0 = hard-texel PaperTooth gate (today); 1 = smooth grain field gate; 2 = no gate (mask alone).</summary>
    public int ToothMode { get; init; } = 0;
    public float CoverLo0 { get; init; } = 0.62f;
    public float CoverLoPress { get; init; } = 0.55f;
    public float CoverHi0 { get; init; } = 0.88f;
    public float CoverHiPress { get; init; } = 0.40f;
    public float CoverCut { get; init; } = 0.05f;
    public float GrainAlphaBase { get; init; } = 0.10f;
    public float GrainAlphaPress { get; init; } = 0.22f;
    public float GrainVarBase { get; init; } = 0.6f;
    public float GrainVarSpan { get; init; } = 0.8f;
    public float GrainRBase { get; init; } = 0.16f;
    public float GrainRSpan { get; init; } = 0.34f;
    public float GrainAspectBase { get; init; } = 0.75f;
    public float GrainAspectSpan { get; init; } = 0.85f;
    /// <summary>0 = irregular polygon blob (today), 1 = crisp round speck, 2 = soft radial cloud.</summary>
    public int GrainShape { get; init; } = 0;
    public float GrainScaleDiv { get; init; } = 18f;

    // layer 3: loose dust beyond the edge
    public float SpeckDistBase { get; init; } = 0.8f;
    public float SpeckDistSpan { get; init; } = 0.9f;
    public float SpeckAlphaBase { get; init; } = 0.24f;
    public float SpeckAlphaSpan { get; init; } = 0.30f;
    public float SpeckRBase { get; init; } = 0.35f;
    public float SpeckRSpan { get; init; } = 0.50f;
    /// <summary>Dust only appears when pressure is above this (0 = always).</summary>
    public float SpeckMinPressure { get; init; } = 0f;
}

public sealed record AirbrushLook : PenLook
{
    public AirbrushLook()
    {
        SpacingFactor = 0.22f; SpacingMin = 0.65f; PadMul = 2.5f; PadAdd = 6f; PadMin = 6f;
    }

    public override PenType Pen => PenType.Airbrush;

    // per quality (Fast, Normal, High)
    public int[] Dabs { get; init; } = { 1, 1, 2 };
    public int[] Dots { get; init; } = { 2, 4, 6 };
    public float[] DabComp { get; init; } = { 1.32f, 1.0f, 0.44f };

    // mist radius = max(RadMin, size * (RadBase + RadPress * pressure))
    public float RadMin { get; init; } = 0.8f;
    public float RadBase { get; init; } = 0.9f;
    public float RadPress { get; init; } = 1.1f;
    /// <summary>Build-up where the pen slows: dwell = DwellBase - DwellSpeed * speed (speed 0 slow .. 1 fast).</summary>
    public float DwellBase { get; init; } = 1.35f;
    public float DwellSpeed { get; init; } = 0.70f;

    public float DabJitter { get; init; } = 0.14f;
    public float DabAlphaBase { get; init; } = 0.038f;
    public float DabAlphaPress { get; init; } = 0.052f;
    /// <summary>Random alpha spread per dab (0 = none): dithers the 8-bit banding of the long falloff.</summary>
    public float DabAlphaJitter { get; init; } = 0f;
    /// <summary>Random squash of each dab (0 = perfect circles).</summary>
    public float DabAspectJitter { get; init; } = 0f;
    /// <summary>Extra concentric mist layers: radius multiplier and alpha multiplier of the main dab.
    /// A tight core plus a wide halo gives a longer, more even falloff.</summary>
    public float[] ExtraRad { get; init; } = Array.Empty<float>();
    public float[] ExtraAlpha { get; init; } = Array.Empty<float>();
    /// <summary>The extra layers are only stamped on every Nth stamp (1 = every stamp). Fewer, stronger dabs keep each
    /// dab well above the 8-bit rounding step, which otherwise tints thin coloured mist on a black page. Layers narrower than
    /// the main dab (radius multiplier below 0.9) are always stamped on every stamp: a sparse tight core would bead.</summary>
    public int ExtraEvery { get; init; } = 1;

    // fine speckle
    public float SpeckSpread { get; init; } = 0.9f;
    public float SpeckAlphaBase { get; init; } = 0.22f;
    public float SpeckAlphaSpan { get; init; } = 0.35f;
    public float SpeckPressBase { get; init; } = 0.72f;
    public float SpeckPressSpan { get; init; } = 0.40f;
    public float SpeckRBase { get; init; } = 0.30f;
    public float SpeckRSpan { get; init; } = 0.35f;
    /// <summary>0 = centrally weighted bell (today); 1 = only the outer fringe, between
    /// SpeckInner and SpeckInner + SpeckBand times the radius.</summary>
    public int SpeckMode { get; init; } = 0;
    public float SpeckInner { get; init; } = 0.75f;
    public float SpeckBand { get; init; } = 0.5f;
}

public sealed record CrayonLook : PenLook
{
    public CrayonLook()
    {
        SpacingFactor = 0.14f; SpacingMin = 0.55f; PadMul = 2.4f; PadAdd = 6f; PadMin = 6f;
        StraightTint = true;
    }

    /// <summary>Which pen this look belongs to: several pens share this record type (CONCEPTS-REF 75).</summary>
    public PenType ForPen { get; init; } = PenType.Crayon;
    public override PenType Pen => ForPen;

    // per quality (Fast, Normal, High)
    public int[] Chunks { get; init; } = { 3, 5, 8 };
    public int[] Crumbs { get; init; } = { 1, 2, 4 };
    public float[] ChunkComp { get; init; } = { 1.55f, 1.0f, 0.72f };
    public float[] CrumbComp { get; init; } = { 1.45f, 1.0f, 0.70f };

    // mark radius = max(RadMin, size * (RadBase + RadPress * pr))
    public float RadMin { get; init; } = 0.6f;
    public float RadBase { get; init; } = 0.55f;
    public float RadPress { get; init; } = 0.65f;

    public float OffsetSpread { get; init; } = 1.65f;
    public float JitterXY { get; init; } = 0.8f;
    public float EdgeBell { get; init; } = 0.15f;
    public float EdgeWobble { get; init; } = 0.20f;
    public float EdgeWobbleLen { get; init; } = 8f;

    /// <summary>0 = PaperTooth gate; 1 = smooth GrainField gate; 2 = mask alone.</summary>
    public int ToothMode { get; init; } = 2;
    public float CoverLo0 { get; init; } = 0.65f;
    public float CoverLoPress { get; init; } = 0.55f;
    public float CoverHi0 { get; init; } = 0.90f;
    public float CoverHiPress { get; init; } = 0.45f;
    public float CoverCut { get; init; } = 0.04f;

    // main wax chunks
    public float AlphaBase { get; init; } = 0.22f;
    public float AlphaPress { get; init; } = 0.42f;
    public float AlphaVarBase { get; init; } = 0.65f;
    public float AlphaVarSpan { get; init; } = 0.70f;
    public float ChunkRBase { get; init; } = 0.24f;
    public float ChunkRSpan { get; init; } = 0.44f;
    public float ChunkYScale { get; init; } = 0.82f;
    /// <summary>0 = blob, 1 = crisp dot, 2 = soft dab, 3 = flake.</summary>
    public int ChunkShape { get; init; } = 0;
    public float ChunkScaleDiv { get; init; } = 18f;
    /// <summary>0 = fully random rotation, 1 = follows stroke tangent +/- RotJitter.</summary>
    public float RotFollow { get; init; } = 0.35f;
    public float RotJitter { get; init; } = 0.8f;

    // ragged outer wax crumbs
    public float CrumbSpread { get; init; } = 2.0f;
    public float CrumbAlphaBase { get; init; } = 0.14f;
    public float CrumbAlphaPress { get; init; } = 0.24f;
    public float CrumbRBase { get; init; } = 0.12f;
    public float CrumbRSpan { get; init; } = 0.24f;
    public int CrumbShape { get; init; } = 0;
    public float CrumbScaleDiv { get; init; } = 20f;

    // optional creamy wax under-core (thickens heavy strokes smoothly)
    public float CoreFillAlpha { get; init; } = 0f;
    public float CoreFillRad { get; init; } = 0.78f;

    // optional wax burnish sheen on heavy pressure
    public float SheenAlpha { get; init; } = 0f;
    public float SheenLift { get; init; } = 0.45f;
    public float SheenFrom { get; init; } = 0.65f;
}

public sealed record BrushLook : PenLook
{
    public BrushLook()
    {
        SpacingFactor = 0.14f; SpacingMin = 0.45f; PadMul = 2.6f; PadAdd = 6f; PadMin = 6f;
        StraightTint = true;
    }

    /// <summary>Which pen this look belongs to: several pens share this record type (CONCEPTS-REF 75).</summary>
    public PenType ForPen { get; init; } = PenType.Brush;
    public override PenType Pen => ForPen;

    // per quality (Fast, Normal, High)
    public int[] Bristles { get; init; } = { 5, 8, 12 };
    public float[] BodyComp { get; init; } = { 1.32f, 1.0f, 0.85f };
    public float[] BristleComp { get; init; } = { 1.48f, 1.0f, 0.72f };

    // radius = max(RadMin, size * (RadBase + RadPress * pr^PressExp))
    public float RadMin { get; init; } = 0.35f;
    public float RadBase { get; init; } = 0.12f;
    public float RadPress { get; init; } = 1.45f;
    public float PressExp { get; init; } = 1.6f;

    /// <summary>Lateral bristle spread factor (1 = normal round, &gt; 1 = broad flat hog-bristle).</summary>
    public float FlatWidth { get; init; } = 1.0f;
    /// <summary>0 = uniform flat bristle fan, 1 = denser toward center (pointed sable round).</summary>
    public float EdgeBell { get; init; } = 0.45f;
    public float EdgeWobble { get; init; } = 0.08f;
    public float EdgeWobbleLen { get; init; } = 14f;

    // central wet ink body
    public float BodyAlphaBase { get; init; } = 0.30f;
    public float BodyAlphaPress { get; init; } = 0.55f;
    public float BodyRadMul { get; init; } = 0.72f;
    public float BodyAspect { get; init; } = 1.8f;
    /// <summary>0 = blob, 1 = dot, 2 = soft dab, 3 = flake.</summary>
    public int BodyShape { get; init; } = 2;
    public float BodyScaleDiv { get; init; } = 26f;
    /// <summary>How much high stroke speed thins the central wet body into dry bristles (0..1).</summary>
    public float BodyDryFade { get; init; } = 0.45f;

    // continuous stroke-locked bristle tracks
    public float BristleAlphaBase { get; init; } = 0.24f;
    public float BristleAlphaPress { get; init; } = 0.42f;
    public float BristleThickBase { get; init; } = 0.14f;
    public float BristleThickSpan { get; init; } = 0.16f;
    public float BristleLenMul { get; init; } = 2.8f;
    public int BristleShape { get; init; } = 2;
    public float BristleScaleDiv { get; init; } = 26f;
    public float BristleWander { get; init; } = 0.12f;
    public float BristleWanderLen { get; init; } = 28f;
    /// <summary>Dry-brush bristle splitting on fast strokes and light pressure (0..1).</summary>
    public float DrySplit { get; init; } = 0.45f;
    public float DryStreakLen { get; init; } = 22f;
    public float RotJitter { get; init; } = 0.06f;

    /// <summary>Overall wash/ink translucency multiplier (1 = opaque ink, &lt; 1 = glazing brush).</summary>
    public float StrokeOpacity { get; init; } = 1.0f;
}

public sealed record WatercolorLook : PenLook
{
    public WatercolorLook()
    {
        SpacingFactor = 0.16f; SpacingMin = 0.6f; PadMul = 2.8f; PadAdd = 10f; PadMin = 10f;
        StraightTint = true;
    }

    public override PenType Pen => PenType.Watercolor;

    // per quality (Fast, Normal, High)
    public int[] Dabs { get; init; } = { 1, 1, 2 };

    // radius = max(RadMin, size * (RadBase + RadPress * pr))
    public float RadMin { get; init; } = 1.2f;
    public float RadBase { get; init; } = 0.85f;
    public float RadPress { get; init; } = 0.95f;
    public float EdgeWobble { get; init; } = 0.16f;
    public float EdgeWobbleLen { get; init; } = 14f;
    public float DabJitter { get; init; } = 0.10f;
    public float DabAspectSpan { get; init; } = 0.16f;
    /// <summary>0 = smooth organic water drop, 1 = livelier irregular bloom drop.</summary>
    public int ShapeVariant { get; init; } = 0;

    // wet-fringe transfer curve over max-accumulated scratch buffer
    /// <summary>Flat translucent interior wash opacity (0..1).</summary>
    public float InteriorAlpha { get; init; } = 0.38f;
    /// <summary>Darker coffee-ring pigment rim opacity along outer stroke edge (0..1).</summary>
    public float FringeAlpha { get; init; } = 0.78f;
    /// <summary>Coverage position in (0..1) where the wet fringe peaks.</summary>
    public float FringeCenter { get; init; } = 0.34f;
    /// <summary>Width of the wet fringe rim in coverage units.</summary>
    public float FringeWidth { get; init; } = 0.24f;
    /// <summary>Outer boundary feathering width before the fringe peak.</summary>
    public float EdgeSoftness { get; init; } = 0.18f;
    /// <summary>Wash strength multiplier at zero pressure (scales linearly to 1.0 at full pressure).</summary>
    public float PressAlphaMin { get; init; } = 0.60f;
}

public sealed record MarkerLook : PenLook
{
    public MarkerLook()
    {
        SpacingFactor = 0.5f; SpacingMin = 1f; PadMul = 1.8f; PadAdd = 6f; PadMin = 6f;
        StraightTint = true;
    }

    /// <summary>Which marker this look belongs to: several pens share this one record type.</summary>
    public PenType ForPen { get; init; } = PenType.Marker;
    public override PenType Pen => ForPen;

    /// <summary>Fixed chisel nib angle in degrees.</summary>
    public float NibAngleDeg { get; init; } = 45f;
    /// <summary>Chisel long-axis width multiplier relative to stroke Size.</summary>
    public float WidthMul { get; init; } = 1.55f;
    /// <summary>Ratio of chisel short thickness to chisel long width (0.15..0.85).</summary>
    public float ThinRatio { get; init; } = 0.24f;
    /// <summary>Pressure width sensitivity: scale = 1 + PressWidth * (pr - 0.5).</summary>
    public float PressWidth { get; init; } = 0f;
    /// <summary>Single-pass uniform ink alpha (overlaps within one stroke never darken).</summary>
    public float BaseAlpha { get; init; } = 0.78f;
    /// <summary>0 = crisp flat chisel corners, &gt; 0 = rounded stadium/bullet chisel corners (0..1).</summary>
    public float TipRoundness { get; init; } = 0f;
    /// <summary>0 = razor-sharp vector edge, &gt; 0 = soft felt bleed halo in world px (still one-pass).</summary>
    public float EdgeSoftness { get; init; } = 0f;
    public float MinWidth { get; init; } = 1.0f;
}

/// <summary>The default looks of the pens drawn from a record, all chosen by the owner from pick
/// sheets and all with <see cref="PenLook.StraightTint"/> on: Pencil F, Charcoal C, Airbrush C
/// (2026-12-22), then Crayon D, Watercolor D, Brush A and Marker A, D and F as Marker 1, 2 and 3
/// (2026-12-24). The earlier 870fd20 looks are kept under <c>*870fd20</c> for tests only.</summary>
public static class PenLooks
{
    /// <summary>870fd20 Pencil look (tests only).</summary>
    public static readonly PencilLook Pencil870fd20 = new();

    /// <summary>870fd20 Charcoal look (tests only).</summary>
    public static readonly CharcoalLook Charcoal870fd20 = new();

    /// <summary>870fd20 Airbrush look (tests only).</summary>
    public static readonly AirbrushLook Airbrush870fd20 = new();

    /// <summary>Owner's chosen Pencil look (pick sheet F): world-locked fine graphite grain mask,
    /// crisp round specks with slight edge softness and wobble, graphite sheen on heavy strokes,
    /// and straight colour tint.</summary>
    public static readonly PencilLook PencilDefault = new()
    {
        Name = "F",
        SpacingFactor = 0.12f,
        SpacingMin = 0.5f,
        SpacingJitter = 0.9f,
        PadMul = 1.8f,
        PadAdd = 4f,
        PadMin = 4f,
        StraightTint = true,
        Flakes = new[] { 4, 6, 8 },
        AlphaComp = new[] { 1.75f, 1.12f, 0.84f },
        RadMin = 0.35f,
        RadBase = 0.25f,
        RadPress = 0.37f,
        OffsetSpread = 1.5f,
        JitterXY = 0.8f,
        EdgeBell = 0.2f,
        EdgeWobble = 0.14f,
        EdgeWobbleLen = 7f,
        ToothMode = 2,
        CoverLo0 = 0.78f,
        CoverLoPress = 0.72f,
        CoverHi0 = 0.95f,
        CoverHiPress = 0.55f,
        CoverCut = 0.04f,
        AlphaBase = 0.10f,
        AlphaPress = 0.34f,
        AlphaVarBase = 0.55f,
        AlphaVarSpan = 0.9f,
        AlphaMin = 0.004f,
        FlakeRBase = 0.22f,
        FlakeRSpan = 0.45f,
        RotJitter = 2.2f,
        FlakeScaleDiv = 22f,
        FlakeScaleMin = 0.015f,
        FlakeYScale = 1f,
        ShapeKind = 1,
        SheenAlpha = 0.32f,
        SheenLift = 0.6f,
        SheenFrom = 0.55f,
        Grain = new GrainSpec
        {
            Mask = true,
            TexelWorld = 0.46f,
            Coarse = 0.15f,
            Medium = 0.3f,
            Fine = 0.8f,
            Speckle = 0.3f,
            Warp = 3f,
            Seed = 11,
            Res = 2048,
            Lo = new[] { 0.45f, 0.25f, 0f },
            Hi = new[] { 0.95f, 0.75f, 0.5f },
            Floor = 0.04f,
            Gain = 1f,
        },
    };

    /// <summary>Owner's chosen Charcoal look (pick sheet C): world-locked coarse grain mask,
    /// soft radial smudge, round crumbs, sparse pressure-gated dust, ragged width, and straight
    /// colour tint.</summary>
    public static readonly CharcoalLook CharcoalDefault = new()
    {
        Name = "C",
        SpacingFactor = 0.18f,
        SpacingMin = 0.65f,
        SpacingJitter = 0.9f,
        PadMul = 3.2f,
        PadAdd = 6f,
        PadMin = 6f,
        StraightTint = true,
        Smudges = new[] { 1, 1, 3 },
        Grains = new[] { 5, 10, 16 },
        Specks = new[] { 0, 1, 2 },
        SmudgeComp = new[] { 2.4f, 1.85f, 0.52f },
        GrainComp = new[] { 2.95f, 1.2f, 0.68f },
        RadMin = 0.5f,
        RadBase = 0.55f,
        RadPress = 1f,
        EdgeWobble = 0.18f,
        EdgeWobbleLen = 10f,
        SmudgeSpread = 1.4f,
        SmudgeAlphaBase = 0.02f,
        SmudgeAlphaPress = 0.03f,
        SmudgeRBase = 0.7f,
        SmudgeRSpan = 0.5f,
        SmudgeAspectBase = 0.9f,
        SmudgeAspectSpan = 0.36f,
        SmudgeShape = 1,
        SmudgeScaleDiv = 18f,
        GrainSpread = 1.5f,
        ToothMode = 2,
        CoverLo0 = 0.62f,
        CoverLoPress = 0.55f,
        CoverHi0 = 0.88f,
        CoverHiPress = 0.4f,
        CoverCut = 0.05f,
        GrainAlphaBase = 0.10f,
        GrainAlphaPress = 0.22f,
        GrainVarBase = 0.5f,
        GrainVarSpan = 1f,
        GrainRBase = 0.06f,
        GrainRSpan = 0.22f,
        GrainAspectBase = 0.6f,
        GrainAspectSpan = 0.9f,
        GrainShape = 1,
        GrainScaleDiv = 22f,
        SpeckDistBase = 0.95f,
        SpeckDistSpan = 0.8f,
        SpeckAlphaBase = 0.05f,
        SpeckAlphaSpan = 0.3f,
        SpeckRBase = 0.18f,
        SpeckRSpan = 0.75f,
        SpeckMinPressure = 0.35f,
        Grain = new GrainSpec
        {
            Mask = true,
            TexelWorld = 0.9f,
            Coarse = 0.35f,
            Medium = 0.55f,
            Fine = 0.45f,
            Speckle = 0.15f,
            Warp = 4f,
            Seed = 23,
            Res = 2048,
            Lo = new[] { 0.4f, 0.18f, 0f },
            Hi = new[] { 0.92f, 0.68f, 0.42f },
            Floor = 0.04f,
            Gain = 1f,
        },
    };

    /// <summary>Owner's chosen Airbrush look (pick sheet C): wide smooth falloff with an extra
    /// halo layer, dithered dab alpha/aspect, outer-fringe speckle, and straight colour tint.</summary>
    public static readonly AirbrushLook AirbrushDefault = new()
    {
        Name = "C",
        SpacingFactor = 0.7f,
        SpacingMin = 0.65f,
        SpacingJitter = 0f,
        PadMul = 2.5f,
        PadAdd = 6f,
        PadMin = 6f,
        StraightTint = true,
        Dabs = new[] { 1, 1, 2 },
        Dots = new[] { 2, 3, 5 },
        DabComp = new[] { 3.3f, 2.45f, 1.14f },
        RadMin = 0.8f,
        RadBase = 0.9f,
        RadPress = 1.1f,
        DwellBase = 1.35f,
        DwellSpeed = 0.7f,
        DabJitter = 0.14f,
        DabAlphaBase = 0.038f,
        DabAlphaPress = 0.052f,
        DabAlphaJitter = 0.12f,
        DabAspectJitter = 0.04f,
        ExtraRad = new[] { 1.8f },
        ExtraAlpha = new[] { 1.4f },
        ExtraEvery = 2,
        SpeckSpread = 0.9f,
        SpeckAlphaBase = 0.12f,
        SpeckAlphaSpan = 0.2f,
        SpeckPressBase = 0.72f,
        SpeckPressSpan = 0.4f,
        SpeckRBase = 0.3f,
        SpeckRSpan = 0.35f,
        SpeckMode = 1,
        SpeckInner = 0.7f,
        SpeckBand = 0.55f,
        Grain = null,
    };

    /// <summary>Owner's chosen Crayon look (pick sheet 2, D): a sharp wax pencil. Narrow crisp broken
    /// edge, fine tight grain, wide pressure range.</summary>
    public static readonly CrayonLook CrayonDefault = new()
    {
        Name = "D",
        SpacingFactor = 0.12f,
        SpacingMin = 0.45f,
        SpacingJitter = 0.85f,
        PadMul = 2.4f,
        PadAdd = 6f,
        PadMin = 6f,
        StraightTint = true,
        // Normal is the owner's pick. Fast and High are set to give the same strength as Normal: the sheet's
        // own Fast drew 15% too little wax and its High 10% too much (Apply2Check section 4).
        Chunks = new[] { 7, 6, 9 },
        Crumbs = new[] { 1, 1, 2 },
        ChunkComp = new[] { 1.24f, 1.0f, 0.62f },
        CrumbComp = new[] { 1.40f, 1.0f, 0.70f },
        RadMin = 0.45f,
        RadBase = 0.28f,
        RadPress = 0.58f,
        OffsetSpread = 1.38f,
        JitterXY = 0.8f,
        EdgeBell = 0.05f,
        EdgeWobble = 0.18f,
        EdgeWobbleLen = 5.5f,
        ToothMode = 2,
        AlphaBase = 0.18f,
        AlphaPress = 0.46f,
        AlphaVarBase = 0.60f,
        AlphaVarSpan = 0.80f,
        ChunkRBase = 0.14f,
        ChunkRSpan = 0.24f,
        ChunkYScale = 0.72f,
        ChunkShape = 3,
        ChunkScaleDiv = 16.5f,
        RotFollow = 0.85f,
        RotJitter = 0.45f,
        CrumbSpread = 1.52f,
        CrumbAlphaBase = 0.10f,
        CrumbAlphaPress = 0.18f,
        CrumbRBase = 0.08f,
        CrumbRSpan = 0.14f,
        CrumbShape = 1,
        CrumbScaleDiv = 22f,
        CoreFillAlpha = 0f,
        SheenAlpha = 0f,
        Grain = new GrainSpec
        {
            Mask = true,
            TexelWorld = 0.45f,
            Coarse = 0.14f,
            Medium = 0.36f,
            Fine = 0.78f,
            Speckle = 0.24f,
            Warp = 2.8f,
            Seed = 53,
            Res = 2048,
            Lo = new[] { 0.48f, 0.26f, 0.02f },
            Hi = new[] { 0.92f, 0.70f, 0.42f },
            Floor = 0.04f,
            Gain = 1f,
        },
    };

    /// <summary>Owner's chosen Watercolor look (pick sheet 2, D): rich juicy pigment. A deep wash that
    /// goes from pale to dark with pressure, with a bold pooling rim on soft hot-press paper.</summary>
    public static readonly WatercolorLook WatercolorDefault = new()
    {
        Name = "D",
        SpacingFactor = 0.15f,
        SpacingMin = 0.55f,
        SpacingJitter = 0f,
        PadMul = 2.8f,
        PadAdd = 10f,
        PadMin = 10f,
        StraightTint = true,
        Dabs = new[] { 1, 1, 2 },
        RadMin = 1.0f,
        RadBase = 0.72f,
        RadPress = 0.96f,
        EdgeWobble = 0.14f,
        EdgeWobbleLen = 14f,
        DabJitter = 0.07f,
        DabAspectSpan = 0.14f,
        ShapeVariant = 0,
        InteriorAlpha = 0.60f,
        FringeAlpha = 0.92f,
        FringeCenter = 0.30f,
        FringeWidth = 0.24f,
        EdgeSoftness = 0.18f,
        PressAlphaMin = 0.30f,
        Grain = new GrainSpec
        {
            Mask = true,
            TexelWorld = 0.65f,
            Coarse = 0.22f,
            Medium = 0.48f,
            Fine = 0.42f,
            Speckle = 0.08f,
            Warp = 3.2f,
            Seed = 79,
            Res = 2048,
            Lo = new[] { 0.10f, 0.10f, 0.10f },
            Hi = new[] { 0.90f, 0.90f, 0.90f },
            Floor = 0.76f,
            Gain = 1f,
        },
    };

    /// <summary>Owner's chosen Brush look (pick sheet 2, A): a fine pointed sable. Silky wet taper,
    /// velvety edges, no dry split.</summary>
    public static readonly BrushLook BrushDefault = new()
    {
        Name = "A",
        SpacingFactor = 0.12f,
        SpacingMin = 0.40f,
        SpacingJitter = 0f,
        PadMul = 2.6f,
        PadAdd = 6f,
        PadMin = 6f,
        StraightTint = true,
        Bristles = new[] { 4, 6, 9 },
        BodyComp = new[] { 1.32f, 1.0f, 0.85f },
        BristleComp = new[] { 1.50f, 1.0f, 0.72f },
        RadMin = 0.35f,
        RadBase = 0.12f,
        RadPress = 1.35f,
        PressExp = 1.50f,
        FlatWidth = 0.68f,
        EdgeBell = 1.0f,
        EdgeWobble = 0.03f,
        EdgeWobbleLen = 20f,
        BodyAlphaBase = 0.55f,
        BodyAlphaPress = 0.45f,
        BodyRadMul = 0.90f,
        BodyAspect = 1.55f,
        BodyShape = 0,
        BodyDryFade = 0.05f,
        BristleAlphaBase = 0.30f,
        BristleAlphaPress = 0.46f,
        BristleThickBase = 0.16f,
        BristleThickSpan = 0.14f,
        BristleLenMul = 2.4f,
        BristleShape = 0,
        BristleWander = 0.03f,
        BristleWanderLen = 36f,
        DrySplit = 0f,
        DryStreakLen = 30f,
        RotJitter = 0.02f,
        StrokeOpacity = 1.0f,
        Grain = null,
    };

    /// <summary>Marker 1 (pick sheet 2, A): a classic 45 degree alcohol chisel. Crisp flat nib, one even
    /// see-through tint per stroke, and a second stroke over it deepens it.</summary>
    public static readonly MarkerLook Marker1Default = Marker(PenType.Marker1, "A", edgeSoftness: 0f);

    /// <summary>Marker 2 (pick sheet 2, D): a rounded felt tip that widens with pressure.</summary>
    public static readonly MarkerLook Marker2Default = Marker(PenType.Marker2, "D", edgeSoftness: 0f);

    /// <summary>Marker 3 (pick sheet 2, F): a chisel that widens with pressure and bleeds softly at the edge.</summary>
    public static readonly MarkerLook Marker3Default = Marker(PenType.Marker3, "F", edgeSoftness: 1.6f);

    // The nib's own numbers live in PenRenderVersion.NibOf, which the previews and the shapes ask too.
    private static MarkerLook Marker(PenType pen, string name, float edgeSoftness)
    {
        var nib = PenRenderVersion.NibOf(pen)!.Value;
        return new MarkerLook
        {
            ForPen = pen,
            Name = name,
            NibAngleDeg = nib.AngleDeg,
            WidthMul = nib.WidthMul,
            ThinRatio = nib.ThinRatio,
            PressWidth = nib.PressWidth,
            BaseAlpha = nib.BaseAlpha,
            MinWidth = nib.MinWidth,
            TipRoundness = nib.TipRoundness,
            EdgeSoftness = edgeSoftness,
        };
    }

    /// <summary>The look a pen draws with, or null for a pen that has none. The classic Marker has none on
    /// purpose. Must name every pen <see cref="PenRenderVersion.HasPenLook"/> names (PenEngineProof checks).</summary>
    public static PenLook? Default(PenType pen) => pen switch
    {
        PenType.Pencil => PencilDefault,
        PenType.Charcoal => CharcoalDefault,
        PenType.Airbrush => AirbrushDefault,
        PenType.Crayon => CrayonDefault,
        PenType.Watercolor => WatercolorDefault,
        PenType.Brush => BrushDefault,
        PenType.Marker1 => Marker1Default,
        PenType.Marker2 => Marker2Default,
        PenType.Marker3 => Marker3Default,
        _ => AppPenLooks.Default(pen)
    };
}
