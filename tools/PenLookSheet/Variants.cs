using Quill.Controls;
using Quill.Models;

namespace Quill.Tools.PenLookSheet;

/// <summary>
/// The seven looks per pen on the pick sheet: Now (the 870fd20 defaults) and A to F. Each variant
/// is a <see cref="PenLook"/> built with <c>with</c> expressions on the default, so variants.json
/// lists exactly the values that would become the new default if the owner picks it.
/// </summary>
internal static class Variants
{
    public static List<Variant> For(PenType pen) => pen switch
    {
        PenType.Pencil => Pencil(),
        PenType.Charcoal => Charcoal(),
        _ => Airbrush(),
    };

    /// <summary>All variants pass the ink colour straight to the sprite batch (see <see cref="PenLook.StraightTint"/>):
    /// "Now" dims white and coloured ink on a dark page by about its alpha, which is part of why it looks too faint.</summary>
    static PenLook Fix(PenLook l) => l with { StraightTint = true };

    // Shared world-locked grain recipes. Mask = the stroke is multiplied by the page's own grain,
    // so the texture lines up between stamps (no per-stamp shimmer, no tiling at the stamp pitch).
    static GrainSpec FineGraphiteGrain => new()
    {
        TexelWorld = 0.42f, Coarse = 0.15f, Medium = 0.35f, Fine = 0.70f, Speckle = 0.30f, Warp = 3f, Seed = 11,
        Lo = new[] { 0.45f, 0.25f, 0.00f }, Hi = new[] { 0.95f, 0.75f, 0.50f }, Floor = 0.04f, Gain = 1f,
    };

    static GrainSpec CoarseCharcoalGrain => new()
    {
        TexelWorld = 0.9f, Coarse = 0.35f, Medium = 0.55f, Fine = 0.45f, Speckle = 0.15f, Warp = 4f, Seed = 23,
        Lo = new[] { 0.40f, 0.18f, 0.00f }, Hi = new[] { 0.92f, 0.68f, 0.42f }, Floor = 0.20f, Gain = 1f,
    };

    // ---------------------------------------------------------------------------------------
    // PENCIL
    // ---------------------------------------------------------------------------------------
    static List<Variant> Pencil()
    {
        var now = PenLooks.PencilDefault;

        // A: lighter and finer
        var a = now with
        {
            Name = "A",
            RadBase = 0.17f, RadPress = 0.26f,
            AlphaBase = 0.06f, AlphaPress = 0.26f,
            FlakeRBase = 0.38f, FlakeRSpan = 0.5f, FlakeYScale = 0.55f,
            CoverLo0 = 0.86f, CoverLoPress = 0.70f, CoverHi0 = 0.98f,
            JitterXY = 0.5f,
        };

        // B: stronger and denser
        var b = now with
        {
            Name = "B",
            Flakes = new[] { 3, 5, 7 }, AlphaComp = new[] { 1.0f, 0.62f, 0.46f },
            RadBase = 0.27f, RadPress = 0.42f,
            AlphaBase = 0.15f, AlphaPress = 0.40f,
            CoverLo0 = 0.60f, CoverLoPress = 0.55f, CoverHi0 = 0.90f,
            FlakeRBase = 0.55f, FlakeRSpan = 0.7f,
        };

        // C: world-locked grain, organic noise, randomised stamp size, rotation and spacing
        var c = now with
        {
            Name = "C",
            Grain = FineGraphiteGrain, ToothMode = 2,
            AlphaComp = new[] { 1.5f, 1.0f, 0.75f },
            SpacingJitter = 0.9f,
            RotJitter = 2.2f, FlakeRSpan = 1.0f, FlakeRBase = 0.4f, AlphaVarBase = 0.55f, AlphaVarSpan = 0.9f,
        };

        // D: C plus crisp, slightly broken edges: many small round specks, edge cut by a ragged line
        var d = c with
        {
            Name = "D",
            ShapeKind = 1, FlakeScaleDiv = 22f,
            Flakes = new[] { 4, 6, 8 }, AlphaComp = new[] { 1.1f, 0.78f, 0.58f },
            OffsetSpread = 1.5f, EdgeBell = 0f,
            EdgeWobble = 0.22f, EdgeWobbleLen = 5f,
            FlakeRBase = 0.22f, FlakeRSpan = 0.45f,
        };

        // E: C plus soft, crumbly edges
        var e = c with
        {
            Name = "E",
            EdgeBell = 0.7f, OffsetSpread = 2.0f,
            EdgeWobble = 0.30f, EdgeWobbleLen = 12f,
            FlakeRBase = 0.55f, FlakeRSpan = 0.9f,
            AlphaComp = new[] { 1.6f, 1.1f, 0.85f },
        };

        // F: my pick: fine round graphite specks on the page grain, faint sheen under heavy pressure
        var f = d with
        {
            Name = "F",
            Grain = FineGraphiteGrain with { TexelWorld = 0.38f, Fine = 0.8f, Medium = 0.3f },
            EdgeBell = 0.2f, EdgeWobble = 0.14f, EdgeWobbleLen = 7f,
            SheenAlpha = 0.07f, SheenLift = 0.45f, SheenFrom = 0.55f,
            AlphaComp = new[] { 1.55f, 1.12f, 0.84f },
            RadBase = 0.25f, RadPress = 0.37f,
        };

        return new()
        {
            new("Now", "exactly what you drew with", now),
            new("A", "lighter and finer: paler, thinner line, needle-fine grain", Fix(a)),
            new("B", "stronger and denser: darker, wider, heavy pressure fills in", Fix(b)),
            new("C", "grain locked to the page, organic, no repeating stamp pattern", Fix(c)),
            new("D", "like C, with crisp, slightly broken edges", Fix(d)),
            new("E", "like C, with soft crumbly edges", Fix(e)),
            new("F", "my pick: C with graphite sheen and a lightly ragged edge", Fix(f)),
        };
    }

    // ---------------------------------------------------------------------------------------
    // CHARCOAL
    // ---------------------------------------------------------------------------------------
    static List<Variant> Charcoal()
    {
        var now = PenLooks.CharcoalDefault;

        var a = now with
        {
            Name = "A",
            RadBase = 0.42f, RadPress = 0.8f,
            SmudgeAlphaBase = 0.018f, SmudgeAlphaPress = 0.025f,
            GrainAlphaBase = 0.06f, GrainAlphaPress = 0.14f,
            Specks = new[] { 0, 1, 2 }, SpeckAlphaBase = 0.14f, SpeckAlphaSpan = 0.2f,
            GrainRBase = 0.12f, GrainRSpan = 0.26f,
            CoverLo0 = 0.72f, CoverHi0 = 0.95f,
        };

        var b = now with
        {
            Name = "B",
            Grains = new[] { 3, 7, 11 }, GrainComp = new[] { 1.5f, 0.85f, 0.6f },
            SmudgeAlphaBase = 0.05f, SmudgeAlphaPress = 0.06f,
            GrainAlphaBase = 0.15f, GrainAlphaPress = 0.30f,
            RadBase = 0.62f, RadPress = 1.15f,
            CoverLo0 = 0.48f, CoverLoPress = 0.45f, CoverHi0 = 0.80f,
        };

        // C: world-locked coarse grain, round crumbs (no facets), sparse dust, ragged width
        var c = now with
        {
            Name = "C",
            Grain = CoarseCharcoalGrain with { Floor = 0.10f }, ToothMode = 2,
            SpacingJitter = 0.9f,
            SmudgeShape = 1, SmudgeAlphaBase = 0.02f, SmudgeAlphaPress = 0.03f,
            GrainShape = 1, GrainScaleDiv = 22f,
            Grains = new[] { 4, 8, 13 }, GrainComp = new[] { 1.4f, 0.95f, 0.68f },
            GrainRBase = 0.09f, GrainRSpan = 0.32f, GrainAspectBase = 0.6f, GrainAspectSpan = 0.9f,
            GrainVarBase = 0.5f, GrainVarSpan = 1.0f,
            Specks = new[] { 0, 1, 2 }, SpeckMinPressure = 0.35f,
            SpeckAlphaBase = 0.12f, SpeckAlphaSpan = 0.18f, SpeckDistBase = 0.95f, SpeckDistSpan = 0.8f,
            EdgeWobble = 0.18f, EdgeWobbleLen = 10f,
        };

        // D: C with crisper, more broken edges: tight spread, no smudge, ragged cut
        var d = c with
        {
            Name = "D",
            SmudgeAlphaBase = 0.0f, SmudgeAlphaPress = 0.0f, SmudgeSpread = 1.0f,
            GrainSpread = 1.1f, GrainRBase = 0.10f, GrainRSpan = 0.32f,
            Grains = new[] { 3, 7, 12 }, GrainComp = new[] { 1.6f, 1.1f, 0.75f },
            EdgeWobble = 0.32f, EdgeWobbleLen = 6f,
            Specks = new[] { 0, 0, 1 },
        };

        // E: C with soft crumbly dusty edges: cloud crumbs, wide smudge, more dust
        var e = c with
        {
            Name = "E",
            Grain = CoarseCharcoalGrain with { Floor = 0.22f },
            SmudgeAlphaBase = 0.06f, SmudgeAlphaPress = 0.06f,
            SmudgeRBase = 0.8f, SmudgeRSpan = 0.6f, SmudgeSpread = 1.7f,
            GrainShape = 2, GrainScaleDiv = 24f, Grains = new[] { 3, 5, 8 },
            GrainSpread = 1.9f, GrainRBase = 0.25f, GrainRSpan = 0.6f,
            EdgeWobble = 0.28f, EdgeWobbleLen = 14f,
            Specks = new[] { 1, 2, 3 }, SpeckAlphaBase = 0.10f, SpeckAlphaSpan = 0.14f, SpeckMinPressure = 0f,
            GrainComp = new[] { 2.4f, 1.9f, 1.2f },
        };

        // F: my pick: deep matte core on the coarse page grain, crumbly edge, little dust
        var f = c with
        {
            Name = "F",
            Grain = CoarseCharcoalGrain with { Seed = 29, Floor = 0.18f },
            SmudgeAlphaBase = 0.03f, SmudgeAlphaPress = 0.04f,
            GrainSpread = 1.4f, EdgeWobble = 0.26f, EdgeWobbleLen = 8f,
            GrainAlphaBase = 0.14f, GrainAlphaPress = 0.28f,
            Grains = new[] { 5, 10, 16 }, GrainComp = new[] { 1.3f, 0.9f, 0.6f },
        };

        return new()
        {
            new("Now", "exactly what you drew with", now),
            new("A", "lighter and finer: pale dusting, small grain, little dust", Fix(a)),
            new("B", "stronger and denser: deep black, more grain, wider mark", Fix(b)),
            new("C", "grain locked to the page, coarse and uneven, sparse dust", Fix(c)),
            new("D", "like C, with crisper, more broken edges", Fix(d)),
            new("E", "like C, with soft crumbly, dusty edges", Fix(e)),
            new("F", "my pick: coarse page grain, deep matte core, crumbly edge", Fix(f)),
        };
    }

    // ---------------------------------------------------------------------------------------
    // AIRBRUSH
    // ---------------------------------------------------------------------------------------
    static List<Variant> Airbrush()
    {
        var now = PenLooks.AirbrushDefault;

        var a = now with
        {
            Name = "A",
            SpacingFactor = 0.30f, DabAlphaBase = 0.033f, DabAlphaPress = 0.046f,
            Dots = new[] { 1, 2, 3 }, SpeckAlphaBase = 0.14f, SpeckAlphaSpan = 0.2f,
            DwellBase = 1.15f, DwellSpeed = 0.5f,
        };

        var b = now with
        {
            Name = "B",
            SpacingFactor = 0.30f, DabAlphaBase = 0.079f, DabAlphaPress = 0.102f,
            DwellBase = 1.7f, DwellSpeed = 1.2f,
            RadBase = 0.8f, RadPress = 1.0f,
        };

        // C: smoother, longer falloff: three layers of mist, dithered alpha, wider stamp pitch with stronger dabs
        //    (fewer, stronger dabs also keep 8-bit rounding from tinting the mist teal on a black page)
        var c = now with
        {
            Name = "C",
            SpacingFactor = 0.34f,
            Dabs = new[] { 1, 1, 2 }, DabComp = new[] { 1.8f, 1.2f, 0.65f },
            ExtraRad = new[] { 0.55f, 1.35f }, ExtraAlpha = new[] { 0.5f, 0.35f },
            DabAlphaJitter = 0.25f, DabAspectJitter = 0.04f,
            SpeckMode = 1, SpeckInner = 0.7f, SpeckBand = 0.55f,
            Dots = new[] { 2, 3, 5 }, SpeckAlphaBase = 0.12f, SpeckAlphaSpan = 0.2f,
        };

        // D: C with stronger build-up where the pen lingers
        var d = c with
        {
            Name = "D",
            DwellBase = 1.9f, DwellSpeed = 1.5f,
            DabAlphaBase = 0.040f, DabAlphaPress = 0.052f,
        };

        // E: C with a visible but fine speckle fringe
        var e = c with
        {
            Name = "E",
            Dots = new[] { 4, 8, 12 }, SpeckAlphaBase = 0.20f, SpeckAlphaSpan = 0.30f,
            SpeckRBase = 0.28f, SpeckRSpan = 0.3f, SpeckInner = 0.55f, SpeckBand = 0.75f,
        };

        // F: mine: C with a gentle build-up and a tight dense core
        var f = c with
        {
            Name = "F",
            ExtraRad = new[] { 0.4f, 0.7f, 1.4f }, ExtraAlpha = new[] { 0.35f, 0.4f, 0.3f },
            DwellBase = 1.6f, DwellSpeed = 1.0f,
            Dots = new[] { 3, 5, 7 }, SpeckAlphaBase = 0.14f, SpeckAlphaSpan = 0.22f,
            SpeckInner = 0.75f, SpeckBand = 0.45f,
        };

        return new()
        {
            new("Now", "exactly what you drew with", now),
            new("A", "lighter and finer: fainter mist, less speckle", Fix(a)),
            new("B", "stronger: denser mist that builds fast where the pen lingers", Fix(b)),
            new("C", "smooth even falloff, no stamp rings, speckle only at the fringe", Fix(c)),
            new("D", "like C, with stronger build-up where the pen slows", Fix(d)),
            new("E", "like C, with a visible fine speckle spray", Fix(e)),
            new("F", "my pick: soft core, long even falloff, gentle build-up", Fix(f)),
        };
    }
}
