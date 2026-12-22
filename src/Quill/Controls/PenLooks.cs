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

    public override PenType Pen => PenType.Pencil;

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

    public override PenType Pen => PenType.Charcoal;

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

/// <summary>The default looks of the three stamped pens (chosen by the owner on 2026-12-22 from
/// the pick sheet: Pencil F, Charcoal C, Airbrush C, each with <see cref="PenLook.StraightTint"/>
/// on). The earlier 870fd20 looks are kept under <c>*870fd20</c> for tests only.</summary>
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

    public static PenLook? Default(PenType pen) => pen switch
    {
        PenType.Pencil => PencilDefault,
        PenType.Charcoal => CharcoalDefault,
        PenType.Airbrush => AirbrushDefault,
        _ => null
    };
}
