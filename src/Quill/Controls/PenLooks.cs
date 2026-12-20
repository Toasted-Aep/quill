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

    /// <summary>Cache key for the generated field (octaves only).</summary>
    public string FieldKey =>
        FormattableString.Invariant($"{Coarse:R}|{Medium:R}|{Fine:R}|{Speckle:R}|{Warp:R}|{Seed}|{Res}");

    /// <summary>Cache key for the generated mask bitmaps.</summary>
    public string MaskKey => FormattableString.Invariant(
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

/// <summary>The default (870fd20) look of each stamped pen. Looks are immutable records, so a
/// chosen variant is adopted by changing the values here.</summary>
public static class PenLooks
{
    public static readonly PencilLook PencilDefault = new();
    public static readonly CharcoalLook CharcoalDefault = new();
    public static readonly AirbrushLook AirbrushDefault = new();

    public static PenLook? Default(PenType pen) => pen switch
    {
        PenType.Pencil => PencilDefault,
        PenType.Charcoal => CharcoalDefault,
        PenType.Airbrush => AirbrushDefault,
        _ => null
    };
}
