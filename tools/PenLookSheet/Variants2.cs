using Quill.Controls;
using Quill.Models;

namespace Quill.Tools.PenLookSheet;

internal sealed record Variant2(string Letter, string Summary, PenLook? Look);

/// <summary>
/// Six distinct looks (A to F) plus "Now" (legacy vector look, <c>Look == null</c>) for each
/// of the four pens on the second pick sheet: Crayon, Watercolor, Brush, and Marker.
/// Every variant is a real <see cref="PenLook"/> record from <c>PenLooks.cs</c> so whichever
/// letter the owner picks becomes the app's exact default.
/// </summary>
internal static class Variants2
{
    public static readonly PenType[] Pens =
    {
        PenType.Crayon,
        PenType.Watercolor,
        PenType.Brush,
        PenType.Marker,
    };

    public static List<Variant2> For(PenType pen) => pen switch
    {
        PenType.Crayon => Crayon(),
        PenType.Watercolor => Watercolor(),
        PenType.Brush => Brush(),
        PenType.Marker => Marker(),
        _ => new()
    };

    // World-locked 2048-texel grain fields (repeat only every 1000..2200 world px -> no visible tiling)
    static GrainSpec CoarseWaxGrain => new()
    {
        Res = 2048, TexelWorld = 0.82f, Coarse = 0.36f, Medium = 0.56f, Fine = 0.42f, Speckle = 0.14f,
        Warp = 3.5f, Seed = 37,
        Lo = new[] { 0.52f, 0.30f, 0.06f }, Hi = new[] { 0.94f, 0.72f, 0.44f }, Floor = 0.02f, Gain = 1f,
    };

    static GrainSpec MediumWaxGrain => new()
    {
        Res = 2048, TexelWorld = 0.62f, Coarse = 0.24f, Medium = 0.50f, Fine = 0.54f, Speckle = 0.18f,
        Warp = 3.0f, Seed = 43,
        Lo = new[] { 0.44f, 0.22f, 0.00f }, Hi = new[] { 0.90f, 0.64f, 0.34f }, Floor = 0.05f, Gain = 1f,
    };

    static GrainSpec FineWaxGrain => new()
    {
        Res = 2048, TexelWorld = 0.45f, Coarse = 0.14f, Medium = 0.36f, Fine = 0.78f, Speckle = 0.24f,
        Warp = 2.8f, Seed = 53,
        Lo = new[] { 0.48f, 0.26f, 0.02f }, Hi = new[] { 0.92f, 0.70f, 0.42f }, Floor = 0.04f, Gain = 1f,
    };

    static GrainSpec ColdPressWaterGrain => new()
    {
        Res = 2048, TexelWorld = 0.72f, Coarse = 0.24f, Medium = 0.54f, Fine = 0.50f, Speckle = 0.12f,
        Warp = 3.6f, Seed = 71,
        Lo = new[] { 0.12f, 0.12f, 0.12f }, Hi = new[] { 0.92f, 0.92f, 0.92f }, Floor = 0.62f, Gain = 1f,
    };

    static GrainSpec SoftHotPressGrain => new()
    {
        Res = 2048, TexelWorld = 0.65f, Coarse = 0.22f, Medium = 0.48f, Fine = 0.42f, Speckle = 0.08f,
        Warp = 3.2f, Seed = 79,
        Lo = new[] { 0.10f, 0.10f, 0.10f }, Hi = new[] { 0.90f, 0.90f, 0.90f }, Floor = 0.84f, Gain = 1f,
    };

    static GrainSpec DryBrushPaperGrain => new()
    {
        Res = 2048, TexelWorld = 0.70f, Coarse = 0.28f, Medium = 0.50f, Fine = 0.48f, Speckle = 0.15f,
        Warp = 3.2f, Seed = 89,
        Lo = new[] { 0.46f, 0.22f, 0.00f }, Hi = new[] { 0.90f, 0.65f, 0.35f }, Floor = 0.14f, Gain = 1f,
    };

    // ---------------------------------------------------------------------------------------
    // CRAYON
    // ---------------------------------------------------------------------------------------
    static List<Variant2> Crayon()
    {
        // A: Dry coarse wax — open skipping tooth, light airy touch, fine specks (no visible circles at 3x)
        var a = new CrayonLook
        {
            Name = "A",
            SpacingFactor = 0.15f, SpacingMin = 0.55f, SpacingJitter = 0.85f,
            Chunks = new[] { 5, 8, 12 }, Crumbs = new[] { 1, 2, 4 },
            ChunkComp = new[] { 1.65f, 1.05f, 0.72f }, CrumbComp = new[] { 1.55f, 1.0f, 0.70f },
            RadMin = 0.6f, RadBase = 0.48f, RadPress = 0.54f,
            OffsetSpread = 1.58f, EdgeBell = 0.10f, EdgeWobble = 0.22f, EdgeWobbleLen = 7f,
            AlphaBase = 0.18f, AlphaPress = 0.34f, AlphaVarBase = 0.55f, AlphaVarSpan = 0.90f,
            ChunkRBase = 0.09f, ChunkRSpan = 0.16f, ChunkYScale = 0.85f, ChunkShape = 0, ChunkScaleDiv = 19f,
            CrumbSpread = 1.80f, CrumbAlphaBase = 0.10f, CrumbAlphaPress = 0.18f, CrumbRBase = 0.07f, CrumbRSpan = 0.13f, CrumbShape = 0, CrumbScaleDiv = 20f,
            Grain = CoarseWaxGrain with { Lo = new[] { 0.58f, 0.38f, 0.14f }, Hi = new[] { 0.96f, 0.78f, 0.52f }, Floor = 0.01f },
        };

        // B: Classic dense school crayon — solid waxy body, medium-coarse tooth, valleys fill on press
        var b = new CrayonLook
        {
            Name = "B",
            SpacingFactor = 0.14f, SpacingMin = 0.52f, SpacingJitter = 0.82f,
            Chunks = new[] { 5, 8, 12 }, Crumbs = new[] { 1, 2, 4 },
            ChunkComp = new[] { 1.60f, 1.02f, 0.70f }, CrumbComp = new[] { 1.50f, 1.0f, 0.68f },
            RadMin = 0.6f, RadBase = 0.55f, RadPress = 0.60f,
            OffsetSpread = 1.56f, EdgeBell = 0.15f, EdgeWobble = 0.18f, EdgeWobbleLen = 8f,
            AlphaBase = 0.24f, AlphaPress = 0.44f, AlphaVarBase = 0.65f, AlphaVarSpan = 0.70f,
            ChunkRBase = 0.15f, ChunkRSpan = 0.26f, ChunkYScale = 0.84f, ChunkShape = 0, ChunkScaleDiv = 18f,
            CrumbSpread = 1.78f, CrumbAlphaBase = 0.14f, CrumbAlphaPress = 0.22f, CrumbRBase = 0.09f, CrumbRSpan = 0.16f, CrumbShape = 0, CrumbScaleDiv = 20f,
            CoreFillAlpha = 0.08f, CoreFillRad = 0.64f,
            Grain = MediumWaxGrain,
        };

        // C: Creamy oil pastel — rich thick buttery build-up, soft wide edges, high coverage
        var c = new CrayonLook
        {
            Name = "C",
            SpacingFactor = 0.15f, SpacingMin = 0.55f, SpacingJitter = 0.75f,
            Chunks = new[] { 4, 7, 10 }, Crumbs = new[] { 1, 2, 3 },
            ChunkComp = new[] { 1.60f, 1.05f, 0.75f }, CrumbComp = new[] { 1.50f, 1.0f, 0.70f },
            RadMin = 0.7f, RadBase = 0.68f, RadPress = 0.64f,
            OffsetSpread = 1.66f, EdgeBell = 0.48f, EdgeWobble = 0.14f, EdgeWobbleLen = 11f,
            AlphaBase = 0.30f, AlphaPress = 0.50f, AlphaVarBase = 0.75f, AlphaVarSpan = 0.50f,
            ChunkRBase = 0.24f, ChunkRSpan = 0.38f, ChunkYScale = 0.90f, ChunkShape = 2, ChunkScaleDiv = 24f,
            CrumbSpread = 1.82f, CrumbAlphaBase = 0.14f, CrumbAlphaPress = 0.24f, CrumbRBase = 0.14f, CrumbRSpan = 0.22f, CrumbShape = 2, CrumbScaleDiv = 24f,
            CoreFillAlpha = 0.28f, CoreFillRad = 0.84f,
            Grain = MediumWaxGrain with { Lo = new[] { 0.24f, 0.06f, 0.00f }, Hi = new[] { 0.70f, 0.42f, 0.20f }, Floor = 0.28f },
        };

        // D: Sharp wax pencil / Conte — narrower crisp broken edge, fine tight tooth, strong pressure range
        var d = new CrayonLook
        {
            Name = "D",
            SpacingFactor = 0.12f, SpacingMin = 0.45f, SpacingJitter = 0.85f,
            Chunks = new[] { 4, 6, 9 }, Crumbs = new[] { 0, 1, 2 },
            ChunkComp = new[] { 1.50f, 1.0f, 0.72f }, CrumbComp = new[] { 1.40f, 1.0f, 0.70f },
            RadMin = 0.45f, RadBase = 0.28f, RadPress = 0.58f,
            OffsetSpread = 1.38f, EdgeBell = 0.05f, EdgeWobble = 0.18f, EdgeWobbleLen = 5.5f,
            AlphaBase = 0.18f, AlphaPress = 0.46f, AlphaVarBase = 0.60f, AlphaVarSpan = 0.80f,
            ChunkRBase = 0.14f, ChunkRSpan = 0.24f, ChunkYScale = 0.72f, ChunkShape = 3, ChunkScaleDiv = 16.5f,
            RotFollow = 0.85f, RotJitter = 0.45f,
            CrumbSpread = 1.52f, CrumbAlphaBase = 0.10f, CrumbAlphaPress = 0.18f, CrumbRBase = 0.08f, CrumbRSpan = 0.14f, CrumbShape = 1, CrumbScaleDiv = 22f,
            Grain = FineWaxGrain,
        };

        // E: Broad chunky side-stroke crayon — wider rough crumbly stick with broken wax edges on coarse ridges
        var e = new CrayonLook
        {
            Name = "E",
            SpacingFactor = 0.16f, SpacingMin = 0.60f, SpacingJitter = 0.90f,
            Chunks = new[] { 6, 10, 14 }, Crumbs = new[] { 2, 4, 6 },
            ChunkComp = new[] { 1.65f, 1.06f, 0.76f }, CrumbComp = new[] { 1.60f, 1.05f, 0.72f },
            RadMin = 0.75f, RadBase = 0.64f, RadPress = 0.56f,
            OffsetSpread = 1.72f, EdgeBell = 0.04f, EdgeWobble = 0.30f, EdgeWobbleLen = 9f,
            AlphaBase = 0.22f, AlphaPress = 0.40f, AlphaVarBase = 0.55f, AlphaVarSpan = 0.90f,
            ChunkRBase = 0.11f, ChunkRSpan = 0.18f, ChunkYScale = 0.82f, ChunkShape = 0, ChunkScaleDiv = 19f,
            CrumbSpread = 2.02f, CrumbAlphaBase = 0.16f, CrumbAlphaPress = 0.26f, CrumbRBase = 0.08f, CrumbRSpan = 0.15f, CrumbShape = 0, CrumbScaleDiv = 20f,
            Grain = CoarseWaxGrain with { TexelWorld = 0.92f, Floor = 0.02f },
        };

        // F: Burnished layered wax — airy fine tooth at light press, dense smooth glossy wax sheen at heavy press
        var f = new CrayonLook
        {
            Name = "F",
            SpacingFactor = 0.13f, SpacingMin = 0.48f, SpacingJitter = 0.85f,
            Chunks = new[] { 5, 8, 12 }, Crumbs = new[] { 1, 1, 2 },
            ChunkComp = new[] { 1.60f, 1.05f, 0.74f }, CrumbComp = new[] { 1.50f, 1.0f, 0.70f },
            RadMin = 0.50f, RadBase = 0.36f, RadPress = 0.68f,
            OffsetSpread = 1.48f, EdgeBell = 0.28f, EdgeWobble = 0.12f, EdgeWobbleLen = 8f,
            AlphaBase = 0.12f, AlphaPress = 0.56f, AlphaVarBase = 0.64f, AlphaVarSpan = 0.70f,
            ChunkRBase = 0.16f, ChunkRSpan = 0.24f, ChunkYScale = 0.86f, ChunkShape = 2, ChunkScaleDiv = 24f,
            CrumbSpread = 1.65f, CrumbAlphaBase = 0.10f, CrumbAlphaPress = 0.18f, CrumbRBase = 0.08f, CrumbRSpan = 0.14f, CrumbShape = 1, CrumbScaleDiv = 22f,
            CoreFillAlpha = 0.24f, CoreFillRad = 0.72f,
            SheenAlpha = 0.44f, SheenLift = 0.60f, SheenFrom = 0.48f,
            Grain = FineWaxGrain with { TexelWorld = 0.52f, Lo = new[] { 0.54f, 0.22f, 0.00f }, Hi = new[] { 0.94f, 0.58f, 0.22f }, Floor = 0.06f },
        };

        return new()
        {
            new("Now", "today's look: four smooth offset vector lines", null),
            new("A", "dry coarse wax: open toothy skips on rough paper, airy ragged edge", a),
            new("B", "classic dense crayon: sturdy waxy core on medium grain, fills valleys under pressure", b),
            new("C", "creamy oil pastel: thick buttery buildup, wide soft edge, rich coverage", c),
            new("D", "sharp wax pencil: narrower crisp broken edge, fine tight grain, wide pressure range", d),
            new("E", "broad chunky stick: wide rough side-stroke with crumbly wax edges and coarse ridges", e),
            new("F", "burnished layered wax: light toothy whisper that crushes into glossy sheen under heavy pressure", f),
        };
    }

    // ---------------------------------------------------------------------------------------
    // WATERCOLOR (all use scratch-buffer CanvasBlend.Min max-accumulation + wet-fringe curve)
    // ---------------------------------------------------------------------------------------
    static List<Variant2> Watercolor()
    {
        // A: Classic crisp wet-fringe wash (smooth hot-press paper, clear pooling rim, luminous flat interior)
        var a = new WatercolorLook
        {
            Name = "A",
            SpacingFactor = 0.16f, SpacingMin = 0.6f,
            Dabs = new[] { 1, 1, 2 },
            RadMin = 1.2f, RadBase = 0.82f, RadPress = 0.82f,
            EdgeWobble = 0.12f, EdgeWobbleLen = 16f, DabJitter = 0.06f, DabAspectSpan = 0.12f,
            ShapeVariant = 0,
            InteriorAlpha = 0.36f, FringeAlpha = 0.70f, FringeCenter = 0.34f, FringeWidth = 0.24f, EdgeSoftness = 0.22f,
            PressAlphaMin = 0.76f,
            Grain = null,
        };

        // B: Cold-press granulated wash — organic mottled pigment settling into paper hollows + natural wet rim
        var b = new WatercolorLook
        {
            Name = "B",
            SpacingFactor = 0.16f, SpacingMin = 0.6f,
            Dabs = new[] { 1, 1, 2 },
            RadMin = 1.2f, RadBase = 0.86f, RadPress = 0.88f,
            EdgeWobble = 0.17f, EdgeWobbleLen = 13f, DabJitter = 0.09f, DabAspectSpan = 0.18f,
            ShapeVariant = 1,
            InteriorAlpha = 0.44f, FringeAlpha = 0.76f, FringeCenter = 0.36f, FringeWidth = 0.26f, EdgeSoftness = 0.24f,
            PressAlphaMin = 0.68f,
            Grain = ColdPressWaterGrain,
        };

        // C: Soft wet-on-wet bloom — wide feathered edge, gentle soft rim, dreamy broad translucent wash
        var c = new WatercolorLook
        {
            Name = "C",
            SpacingFactor = 0.18f, SpacingMin = 0.7f,
            Dabs = new[] { 1, 1, 2 },
            RadMin = 1.4f, RadBase = 1.05f, RadPress = 0.95f,
            EdgeWobble = 0.20f, EdgeWobbleLen = 18f, DabJitter = 0.11f, DabAspectSpan = 0.20f,
            ShapeVariant = 1,
            InteriorAlpha = 0.38f, FringeAlpha = 0.50f, FringeCenter = 0.44f, FringeWidth = 0.38f, EdgeSoftness = 0.52f,
            PressAlphaMin = 0.65f,
            Grain = SoftHotPressGrain,
        };

        // D: Rich juicy pigment — deep saturated pool with strong pressure-to-density response and bold pooling rim
        var d = new WatercolorLook
        {
            Name = "D",
            SpacingFactor = 0.15f, SpacingMin = 0.55f,
            Dabs = new[] { 1, 1, 2 },
            RadMin = 1.0f, RadBase = 0.72f, RadPress = 0.96f,
            EdgeWobble = 0.14f, EdgeWobbleLen = 14f, DabJitter = 0.07f, DabAspectSpan = 0.14f,
            ShapeVariant = 0,
            InteriorAlpha = 0.60f, FringeAlpha = 0.92f, FringeCenter = 0.30f, FringeWidth = 0.24f, EdgeSoftness = 0.18f,
            PressAlphaMin = 0.30f,
            Grain = SoftHotPressGrain with { Floor = 0.76f },
        };

        // E: Delicate sheer glaze — ultra-transparent pale wash with a fine delicate drying line for layering
        var e = new WatercolorLook
        {
            Name = "E",
            SpacingFactor = 0.16f, SpacingMin = 0.6f,
            Dabs = new[] { 1, 1, 2 },
            RadMin = 1.2f, RadBase = 0.90f, RadPress = 0.76f,
            EdgeWobble = 0.14f, EdgeWobbleLen = 15f, DabJitter = 0.07f, DabAspectSpan = 0.14f,
            ShapeVariant = 0,
            InteriorAlpha = 0.22f, FringeAlpha = 0.48f, FringeCenter = 0.28f, FringeWidth = 0.18f, EdgeSoftness = 0.18f,
            PressAlphaMin = 0.80f,
            Grain = SoftHotPressGrain with { Floor = 0.86f },
        };

        // F: Textured dry-edge wash — lively wobbly contour, strong rough cold-press texture, bold pressure swell
        var f = new WatercolorLook
        {
            Name = "F",
            SpacingFactor = 0.15f, SpacingMin = 0.55f,
            Dabs = new[] { 1, 1, 2 },
            RadMin = 0.9f, RadBase = 0.52f, RadPress = 1.22f,
            EdgeWobble = 0.26f, EdgeWobbleLen = 10f, DabJitter = 0.11f, DabAspectSpan = 0.24f,
            ShapeVariant = 1,
            InteriorAlpha = 0.48f, FringeAlpha = 0.84f, FringeCenter = 0.34f, FringeWidth = 0.24f, EdgeSoftness = 0.20f,
            PressAlphaMin = 0.48f,
            Grain = ColdPressWaterGrain with { TexelWorld = 0.68f, Floor = 0.44f },
        };

        return new()
        {
            new("Now", "today's look: two flat concentric vector ribbons", null),
            new("A", "crisp wet-fringe wash: luminous flat interior with a clear dark pooling rim", a),
            new("B", "cold-press granulated: mottled pigment settling in paper hollows with a natural wet edge", b),
            new("C", "soft wet-on-wet bloom: wide dreamy feathered edge and gentle subtle fringe", c),
            new("D", "rich juicy pigment: deep saturated wash that shifts strongly from pale to dark with pressure", d),
            new("E", "delicate sheer glaze: ultra-light transparent wash with a fine drying edge for layering", e),
            new("F", "textured dry-edge wash: lively organic contour, strong paper granulation, bold pressure swell", f),
        };
    }

    // ---------------------------------------------------------------------------------------
    // BRUSH (stroke-locked persistent bristle tracks via BrushHairAtlas)
    // ---------------------------------------------------------------------------------------
    static List<Variant2> Brush()
    {
        // A: Fine pointed sable round — silky smooth wet ink, tight velvety taper, zero stray hairs
        var a = new BrushLook
        {
            Name = "A",
            SpacingFactor = 0.12f, SpacingMin = 0.40f,
            Bristles = new[] { 4, 6, 9 },
            BodyComp = new[] { 1.32f, 1.0f, 0.85f }, BristleComp = new[] { 1.50f, 1.0f, 0.72f },
            RadMin = 0.35f, RadBase = 0.12f, RadPress = 1.35f, PressExp = 1.50f,
            FlatWidth = 0.68f, EdgeBell = 1.0f, EdgeWobble = 0.03f, EdgeWobbleLen = 20f,
            BodyAlphaBase = 0.55f, BodyAlphaPress = 0.45f, BodyRadMul = 0.90f, BodyAspect = 1.55f, BodyShape = 0, BodyDryFade = 0.05f,
            BristleAlphaBase = 0.30f, BristleAlphaPress = 0.46f, BristleThickBase = 0.16f, BristleThickSpan = 0.14f, BristleLenMul = 2.4f,
            BristleShape = 0, BristleWander = 0.03f, BristleWanderLen = 36f, DrySplit = 0.0f, DryStreakLen = 30f, RotJitter = 0.02f,
            StrokeOpacity = 1.0f,
        };

        // B: Expressive sumi ink-wash brush — dramatic swell with bold dry-brush bristle splits on fast strokes
        var b = new BrushLook
        {
            Name = "B",
            SpacingFactor = 0.12f, SpacingMin = 0.42f,
            Bristles = new[] { 5, 9, 13 },
            BodyComp = new[] { 1.35f, 1.0f, 0.84f }, BristleComp = new[] { 1.58f, 1.0f, 0.70f },
            RadMin = 0.35f, RadBase = 0.10f, RadPress = 1.75f, PressExp = 1.80f,
            FlatWidth = 0.98f, EdgeBell = 0.55f, EdgeWobble = 0.09f, EdgeWobbleLen = 12f,
            BodyAlphaBase = 0.38f, BodyAlphaPress = 0.54f, BodyRadMul = 0.72f, BodyAspect = 1.75f, BodyShape = 0, BodyDryFade = 0.72f,
            BristleAlphaBase = 0.28f, BristleAlphaPress = 0.46f, BristleThickBase = 0.13f, BristleThickSpan = 0.15f, BristleLenMul = 2.6f,
            BristleShape = 1, BristleWander = 0.10f, BristleWanderLen = 22f, DrySplit = 0.68f, DryStreakLen = 18f, RotJitter = 0.03f,
            StrokeOpacity = 1.0f,
        };

        // C: Flat hog-bristle painter's brush — broad flat bristle rake with smooth continuous hair grooves edge to edge
        var c = new BrushLook
        {
            Name = "C",
            SpacingFactor = 0.10f, SpacingMin = 0.36f,
            Bristles = new[] { 6, 10, 15 },
            BodyComp = new[] { 1.32f, 1.0f, 0.85f }, BristleComp = new[] { 1.60f, 1.0f, 0.68f },
            RadMin = 0.60f, RadBase = 0.50f, RadPress = 0.98f, PressExp = 1.15f,
            FlatWidth = 1.35f, EdgeBell = 0.0f, EdgeWobble = 0.06f, EdgeWobbleLen = 15f,
            BodyAlphaBase = 0.12f, BodyAlphaPress = 0.22f, BodyRadMul = 0.52f, BodyAspect = 1.65f, BodyShape = 1, BodyDryFade = 0.52f,
            BristleAlphaBase = 0.28f, BristleAlphaPress = 0.44f, BristleThickBase = 0.14f, BristleThickSpan = 0.12f, BristleLenMul = 3.0f,
            BristleShape = 2, BristleWander = 0.07f, BristleWanderLen = 30f, DrySplit = 0.34f, DryStreakLen = 24f, RotJitter = 0.02f,
            StrokeOpacity = 1.0f,
        };

        // D: Dry rough bristle on paper tooth — scratchy separated hair tracks catching world-locked paper grain
        var d = new BrushLook
        {
            Name = "D",
            SpacingFactor = 0.14f, SpacingMin = 0.45f,
            Bristles = new[] { 5, 9, 14 },
            BodyComp = new[] { 1.35f, 1.0f, 0.85f }, BristleComp = new[] { 1.65f, 1.05f, 0.70f },
            RadMin = 0.45f, RadBase = 0.34f, RadPress = 1.22f, PressExp = 1.35f,
            FlatWidth = 1.20f, EdgeBell = 0.18f, EdgeWobble = 0.14f, EdgeWobbleLen = 10f,
            BodyAlphaBase = 0.08f, BodyAlphaPress = 0.22f, BodyRadMul = 0.50f, BodyAspect = 1.65f, BodyShape = 1, BodyDryFade = 0.85f,
            BristleAlphaBase = 0.28f, BristleAlphaPress = 0.46f, BristleThickBase = 0.12f, BristleThickSpan = 0.15f, BristleLenMul = 2.6f,
            BristleShape = 3, BristleWander = 0.14f, BristleWanderLen = 18f, DrySplit = 0.82f, DryStreakLen = 16f, RotJitter = 0.04f,
            StrokeOpacity = 1.0f,
            Grain = DryBrushPaperGrain,
        };

        // E: Soft translucent wash filbert — lush glazed strokes (0.62 opacity so overlapping strokes deepen cleanly)
        var e = new BrushLook
        {
            Name = "E",
            SpacingFactor = 0.13f, SpacingMin = 0.45f,
            Bristles = new[] { 5, 8, 12 },
            BodyComp = new[] { 1.32f, 1.0f, 0.85f }, BristleComp = new[] { 1.52f, 1.0f, 0.72f },
            RadMin = 0.55f, RadBase = 0.42f, RadPress = 1.15f, PressExp = 1.25f,
            FlatWidth = 1.05f, EdgeBell = 0.48f, EdgeWobble = 0.07f, EdgeWobbleLen = 16f,
            BodyAlphaBase = 0.36f, BodyAlphaPress = 0.44f, BodyRadMul = 0.84f, BodyAspect = 1.70f, BodyShape = 0, BodyDryFade = 0.20f,
            BristleAlphaBase = 0.22f, BristleAlphaPress = 0.36f, BristleThickBase = 0.16f, BristleThickSpan = 0.14f, BristleLenMul = 2.6f,
            BristleShape = 0, BristleWander = 0.08f, BristleWanderLen = 28f, DrySplit = 0.18f, DryStreakLen = 26f, RotJitter = 0.02f,
            StrokeOpacity = 0.62f,
        };

        // F: Ultra-responsive calligraphy brush pen (fude) — needle hairline at light press -> bold rich swell at heavy press
        var f = new BrushLook
        {
            Name = "F",
            SpacingFactor = 0.11f, SpacingMin = 0.36f,
            Bristles = new[] { 5, 8, 12 },
            BodyComp = new[] { 1.32f, 1.0f, 0.85f }, BristleComp = new[] { 1.52f, 1.0f, 0.72f },
            RadMin = 0.30f, RadBase = 0.09f, RadPress = 1.95f, PressExp = 2.10f,
            FlatWidth = 0.72f, EdgeBell = 0.85f, EdgeWobble = 0.04f, EdgeWobbleLen = 14f,
            BodyAlphaBase = 0.52f, BodyAlphaPress = 0.48f, BodyRadMul = 0.88f, BodyAspect = 1.60f, BodyShape = 1, BodyDryFade = 0.18f,
            BristleAlphaBase = 0.36f, BristleAlphaPress = 0.48f, BristleThickBase = 0.11f, BristleThickSpan = 0.10f, BristleLenMul = 2.5f,
            BristleShape = 1, BristleWander = 0.03f, BristleWanderLen = 28f, DrySplit = 0.0f, DryStreakLen = 22f, RotJitter = 0.02f,
            StrokeOpacity = 1.0f,
        };

        return new()
        {
            new("Now", "today's look: smooth round vector line expanding with pressure", null),
            new("A", "fine pointed sable: silky smooth wet taper, velvety edges, no dry split", a),
            new("B", "expressive sumi ink: dramatic swell that splits into dry-brush streaks on fast strokes", b),
            new("C", "flat hog-bristle: broad painter's rake with clear parallel bristle grooves edge to edge", c),
            new("D", "dry rough bristle: scratchy separated hairs catching paper grain on fast and light strokes", d),
            new("E", "soft wash filbert: translucent glazed paint that deepens cleanly where strokes cross", e),
            new("F", "calligraphy brush pen: needle-fine hairline at light press swelling dramatically at heavy press", f),
        };
    }

    // ---------------------------------------------------------------------------------------
    // MARKER (one-pass vector chisel ribbon — zero self-overlap darkening within one stroke)
    // ---------------------------------------------------------------------------------------
    static List<Variant2> Marker()
    {
        // A: Classic 45 deg alcohol chisel (Copic-style: crisp flat ends, even translucent single pass, clean 2-stroke buildup)
        var a = new MarkerLook
        {
            Name = "A",
            NibAngleDeg = 45f, WidthMul = 1.65f, ThinRatio = 0.22f, PressWidth = 0f,
            BaseAlpha = 0.72f, TipRoundness = 0f, EdgeSoftness = 0f, MinWidth = 1.0f,
        };

        // B: Bold broad 18 deg poster chisel — flat low nib angle makes horizontals sleek and verticals/diagonals huge
        var b = new MarkerLook
        {
            Name = "B",
            NibAngleDeg = 18f, WidthMul = 2.20f, ThinRatio = 0.20f, PressWidth = 0f,
            BaseAlpha = 0.92f, TipRoundness = 0.18f, EdgeSoftness = 0f, MinWidth = 1.2f,
        };

        // C: Steep 74 deg calligraphy chisel — steep nib makes horizontals bold and verticals razor-thin
        var c = new MarkerLook
        {
            Name = "C",
            NibAngleDeg = 74f, WidthMul = 1.50f, ThinRatio = 0.14f, PressWidth = 0.20f,
            BaseAlpha = 0.86f, TipRoundness = 0f, EdgeSoftness = 0f, MinWidth = 0.9f,
        };

        // D: Pressure-responsive bullet felt-tip — rounded plump tip that responds clearly to pressure
        var d = new MarkerLook
        {
            Name = "D",
            NibAngleDeg = 45f, WidthMul = 1.35f, ThinRatio = 0.72f, PressWidth = 0.95f,
            BaseAlpha = 0.86f, TipRoundness = 0.95f, EdgeSoftness = 0f, MinWidth = 1.0f,
        };

        // E: Sheer architectural glazing chisel — wide 45 deg nib at 45% opacity so layering two strokes shows clear tint buildup
        var e = new MarkerLook
        {
            Name = "E",
            NibAngleDeg = 45f, WidthMul = 1.85f, ThinRatio = 0.24f, PressWidth = 0f,
            BaseAlpha = 0.45f, TipRoundness = 0.12f, EdgeSoftness = 0f, MinWidth = 1.0f,
        };

        // F: Soft-bleed pressure chisel — responsive 40 deg nib with genuinely feathered felt bleed edge (still one pass)
        var f = new MarkerLook
        {
            Name = "F",
            NibAngleDeg = 40f, WidthMul = 1.65f, ThinRatio = 0.30f, PressWidth = 0.75f,
            BaseAlpha = 0.80f, TipRoundness = 0.40f, EdgeSoftness = 1.6f, MinWidth = 1.0f,
        };

        return new()
        {
            new("Now", "today's look: segmented round-cap line (scalloped edges, overlaps darken inside one stroke)", null),
            new("A", "classic 45° alcohol chisel: crisp flat nib, even single-pass tint, clean two-stroke layering", a),
            new("B", "bold 18° poster chisel: extra-wide opaque ribbon, sleek horizontals and thick vertical strokes", b),
            new("C", "steep 74° calligraphy chisel: sharp narrow blade, thick horizontals and razor-thin verticals", c),
            new("D", "bullet felt-tip: rounded plump tip with clear pressure width response and even single-pass fill", d),
            new("E", "sheer 45° glazing chisel: wide 45% translucent wash built for clean multi-pass shading", e),
            new("F", "soft-bleed pressure chisel: responsive 40° nib with softly feathered felt edge and even fill", f),
        };
    }
}
