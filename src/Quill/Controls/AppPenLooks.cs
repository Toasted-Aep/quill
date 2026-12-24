using Quill.Models;

namespace Quill.Controls;

/// <summary>
/// Looks of the pens added after a study of Concepts, Krita and Adobe Fresco (CONCEPTS-REF 75). The owner picked
/// every one from pick sheet 3 on 2026-12-24, and <c>Name</c> is the letter picked. Every number was set by eye in
/// Quill's own engine: no value, texture or brush file comes from those apps.
/// </summary>
public static class AppPenLooks
{
    public static PenLook? Default(PenType pen) => pen switch
    {
        PenType.SpeedPen => SpeedPen,
        PenType.FlowPen => FlowPen,
        PenType.DipPen => DipPen,
        PenType.Dotted => Dotted,
        PenType.Dashed => Dashed,
        PenType.Pencil1 => Pencil1,
        PenType.Pencil2 => Pencil2,
        PenType.GraphiteStick => GraphiteStick,
        PenType.Chalk => Chalk,
        PenType.OilPastel => OilPastel,
        PenType.DryBrush => DryBrush,
        PenType.Spatter => Spatter,
        PenType.Hatch => Hatch,
        PenType.Halftone => Halftone,
        PenType.Ballpoint => Ballpoint,
        _ => null
    };

    private static LineLook Line(PenType pen, string name, LineKind kind = LineKind.Ribbon, float on = 0f, float off = 2f) => new()
    {
        ForPen = pen, Name = name, Kind = kind, On = on, Off = off, Law = PenRenderVersion.LineLawOf(pen)!.Value,
    };

    public static readonly LineLook SpeedPen = Line(PenType.SpeedPen, "C");
    public static readonly LineLook FlowPen = Line(PenType.FlowPen, "A");
    public static readonly LineLook DipPen = Line(PenType.DipPen, "A");
    public static readonly LineLook Dotted = Line(PenType.Dotted, "A", LineKind.Dots, off: 2.6f);
    public static readonly LineLook Dashed = Line(PenType.Dashed, "A", LineKind.Dashes, on: 3.2f, off: 3.0f);

    /// <summary>Pencil 1, a mechanical pencil: one thin width, light to dark with pressure, only a trace of paper.</summary>
    public static readonly PencilLook Pencil1 = new()
    {
        ForPen = PenType.Pencil1,
        Name = "A",
        SpacingFactor = 0.13f, SpacingMin = 0.28f, SpacingJitter = 0.6f,
        PadMul = 1.4f, PadAdd = 4f, PadMin = 4f,
        StraightTint = true,
        Flakes = new[] { 2, 3, 4 },
        AlphaComp = new[] { 1.45f, 1f, 0.82f },
        RadMin = 0.32f, RadBase = 0.25f, RadPress = 0.11f,
        OffsetSpread = 1.1f, JitterXY = 0.18f, EdgeBell = 0.35f,
        ToothMode = 2,
        AlphaBase = 0.16f, AlphaPress = 0.50f, AlphaVarBase = 0.75f, AlphaVarSpan = 0.5f,
        FlakeRBase = 0.50f, FlakeRSpan = 0.40f, RotJitter = 2.2f,
        ShapeKind = 1, FlakeScaleDiv = 22f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.38f, Coarse = 0.10f, Medium = 0.30f, Fine = 0.85f, Speckle = 0.25f, Warp = 2.5f, Seed = 101, Res = 2048,
            Lo = new[] { 0.30f, 0.10f, 0f }, Hi = new[] { 0.85f, 0.60f, 0.35f }, Floor = 0.30f, Gain = 1f,
        },
    };

    /// <summary>Pencil 2, the same pencil with a softer lead: darker, a little wider, more of the paper shows.</summary>
    public static readonly PencilLook Pencil2 = new()
    {
        ForPen = PenType.Pencil2,
        Name = "B",
        SpacingFactor = 0.13f, SpacingMin = 0.28f, SpacingJitter = 0.6f,
        PadMul = 1.4f, PadAdd = 4f, PadMin = 4f,
        StraightTint = true,
        Flakes = new[] { 2, 3, 4 },
        AlphaComp = new[] { 1.45f, 1f, 0.82f },
        RadMin = 0.32f, RadBase = 0.28f, RadPress = 0.16f,
        OffsetSpread = 1.1f, JitterXY = 0.18f, EdgeBell = 0.35f,
        ToothMode = 2,
        AlphaBase = 0.22f, AlphaPress = 0.70f, AlphaVarBase = 0.75f, AlphaVarSpan = 0.5f,
        FlakeRBase = 0.50f, FlakeRSpan = 0.40f, RotJitter = 2.2f,
        ShapeKind = 1, FlakeScaleDiv = 22f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.38f, Coarse = 0.10f, Medium = 0.45f, Fine = 0.85f, Speckle = 0.25f, Warp = 2.5f, Seed = 101, Res = 2048,
            Lo = new[] { 0.38f, 0.18f, 0f }, Hi = new[] { 0.80f, 0.58f, 0.35f }, Floor = 0.14f, Gain = 1f,
        },
    };

    /// <summary>The flat side of a soft stick of graphite: wide, dark and smooth, with a little of the paper.</summary>
    public static readonly PencilLook GraphiteStick = new()
    {
        ForPen = PenType.GraphiteStick,
        Name = "C",
        SpacingFactor = 0.12f, SpacingMin = 0.6f, SpacingJitter = 0.8f,
        PadMul = 2.2f, PadAdd = 6f, PadMin = 6f,
        StraightTint = true,
        Flakes = new[] { 6, 9, 13 },
        AlphaComp = new[] { 1.82f, 1.05f, 0.69f },
        RadMin = 1f, RadBase = 0.95f, RadPress = 0.35f,
        OffsetSpread = 1.62f, JitterXY = 0.4f, EdgeBell = 0f, EdgeWobble = 0.03f, EdgeWobbleLen = 14f,
        ToothMode = 2,
        AlphaBase = 0.08f, AlphaPress = 0.28f, AlphaVarBase = 0.9f, AlphaVarSpan = 0.2f,
        FlakeRBase = 0.30f, FlakeRSpan = 0.08f, RotJitter = 2.2f,
        ShapeKind = 2, FlakeScaleDiv = 24f,
        SheenAlpha = 0.05f, SheenLift = 0.5f, SheenFrom = 0.75f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.36f, Coarse = 0.04f, Medium = 0.18f, Fine = 0.80f, Speckle = 0.55f, Warp = 2f, Seed = 113, Res = 2048,
            Lo = new[] { 0.05f, -0.2f, -0.4f }, Hi = new[] { 1.05f, 0.85f, 0.60f }, Floor = 0.25f, Gain = 1f,
        },
    };

    /// <summary>Soft chalk: smooth, with a powdery edge, and it fills in as you press.</summary>
    public static readonly CrayonLook Chalk = new()
    {
        ForPen = PenType.Chalk,
        Name = "B",
        SpacingFactor = 0.12f, SpacingMin = 0.6f, SpacingJitter = 0.9f,
        PadMul = 2.4f, PadAdd = 6f, PadMin = 6f,
        StraightTint = true,
        Chunks = new[] { 5, 7, 10 }, Crumbs = new[] { 1, 2, 3 },
        ChunkComp = new[] { 1.66f, 1f, 0.64f }, CrumbComp = new[] { 1.8f, 1f, 0.75f },
        RadMin = 0.8f, RadBase = 0.72f, RadPress = 0.36f,
        OffsetSpread = 1.5f, JitterXY = 1f, EdgeBell = 0f, EdgeWobble = 0.10f, EdgeWobbleLen = 6f,
        ToothMode = 2,
        AlphaBase = 0.10f, AlphaPress = 0.26f, AlphaVarBase = 0.55f, AlphaVarSpan = 0.9f,
        ChunkRBase = 0.26f, ChunkRSpan = 0.16f, ChunkYScale = 0.9f, ChunkShape = 2, ChunkScaleDiv = 24f,
        RotFollow = 0f, RotJitter = 3f,
        CrumbSpread = 2.1f, CrumbAlphaBase = 0.10f, CrumbAlphaPress = 0.16f, CrumbRBase = 0.04f, CrumbRSpan = 0.07f,
        CrumbShape = 1, CrumbScaleDiv = 22f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.55f, Coarse = 0.08f, Medium = 0.35f, Fine = 0.75f, Speckle = 0.22f, Warp = 4f, Seed = 127, Res = 2048,
            Lo = new[] { 0.38f, 0.18f, 0.02f }, Hi = new[] { 0.90f, 0.72f, 0.42f }, Floor = 0.12f, Gain = 1f,
        },
    };

    /// <summary>Oil pastel: thick, with ridges that run along the stroke, solid when pressed.</summary>
    public static readonly CrayonLook OilPastel = new()
    {
        ForPen = PenType.OilPastel,
        Name = "B",
        SpacingFactor = 0.13f, SpacingMin = 0.6f, SpacingJitter = 0.7f,
        PadMul = 2.4f, PadAdd = 6f, PadMin = 6f,
        StraightTint = true,
        Chunks = new[] { 4, 6, 9 }, Crumbs = new[] { 1, 2, 3 },
        ChunkComp = new[] { 1.30f, 1f, 0.80f }, CrumbComp = new[] { 1.7f, 1f, 0.75f },
        RadMin = 0.7f, RadBase = 0.48f, RadPress = 0.52f,
        OffsetSpread = 1.55f, JitterXY = 0.8f, EdgeBell = 0.10f, EdgeWobble = 0.20f, EdgeWobbleLen = 7f,
        ToothMode = 2,
        AlphaBase = 0.42f, AlphaPress = 0.42f, AlphaVarBase = 0.7f, AlphaVarSpan = 0.5f,
        ChunkRBase = 0.34f, ChunkRSpan = 0.40f, ChunkYScale = 0.42f, ChunkShape = 3, ChunkScaleDiv = 15f,
        RotFollow = 1f, RotJitter = 0.18f,
        CrumbSpread = 1.75f, CrumbAlphaBase = 0.35f, CrumbAlphaPress = 0.35f, CrumbRBase = 0.06f, CrumbRSpan = 0.12f,
        CrumbShape = 0, CrumbScaleDiv = 18f,
        CoreFillAlpha = 0.10f, CoreFillRad = 0.8f,
        SheenAlpha = 0.16f, SheenLift = 0.35f, SheenFrom = 0.6f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.62f, Coarse = 0.06f, Medium = 0.55f, Fine = 0.55f, Speckle = 0.10f, Warp = 4f, Seed = 131, Res = 2048,
            Lo = new[] { 0.36f, 0.14f, 0f }, Hi = new[] { 0.54f, 0.30f, 0.08f }, Floor = 0.06f, Gain = 1f,
        },
    };

    /// <summary>A stiff brush with little ink left: separate hairs that run dry when the stroke is fast or light.</summary>
    public static readonly BrushLook DryBrush = new()
    {
        ForPen = PenType.DryBrush,
        Name = "A",
        SpacingFactor = 0.10f, SpacingMin = 0.45f,
        PadMul = 2.6f, PadAdd = 6f, PadMin = 6f,
        StraightTint = true,
        // the hairs are the look, so every quality has the same ones
        Bristles = new[] { 14, 14, 14 },
        BodyComp = new[] { 1.3f, 1f, 0.85f }, BristleComp = new[] { 1.1f, 1f, 0.95f },
        RadMin = 0.5f, RadBase = 0.22f, RadPress = 1.02f, PressExp = 1.4f,
        FlatWidth = 1f, EdgeBell = 0.10f, EdgeWobble = 0.10f, EdgeWobbleLen = 16f,
        BodyAlphaBase = 0f, BodyAlphaPress = 0.03f, BodyRadMul = 0.6f, BodyAspect = 1.4f, BodyDryFade = 0.9f,
        BristleAlphaBase = 0.42f, BristleAlphaPress = 0.50f,
        BristleThickBase = 0.055f, BristleThickSpan = 0.10f, BristleLenMul = 3.2f, BristleShape = 1,
        BristleWander = 0.05f, BristleWanderLen = 40f,
        DrySplit = 0.95f, DryStreakLen = 26f, RotJitter = 0.03f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.60f, Coarse = 0.20f, Medium = 0.50f, Fine = 0.60f, Speckle = 0.20f, Warp = 3f, Seed = 139, Res = 2048,
            Lo = new[] { 0.30f, 0.10f, 0f }, Hi = new[] { 0.60f, 0.36f, 0.14f }, Floor = 0.12f, Gain = 1f,
        },
    };

    public static readonly SpatterLook Spatter = new() { Name = "A" };

    public static readonly PatternLook Hatch = new()
    {
        ForPen = PenType.Hatch, Name = "A", Kind = PatternKind.Lines, Pitch = 6f, Weight = 0.20f, AngleDeg = -45f,
    };

    public static readonly PatternLook Halftone = new()
    {
        ForPen = PenType.Halftone, Name = "A", Kind = PatternKind.Dots, Pitch = 5f, Weight = 0.52f, AngleDeg = 45f,
    };

    /// <summary>Ballpoint: paler when it barely touches, never a gap. Strokes from before keep their old look (Rv = 0).</summary>
    public static readonly PencilLook Ballpoint = new()
    {
        ForPen = PenType.Ballpoint,
        Name = "B",
        SpacingFactor = 0.13f, SpacingMin = 0.28f, SpacingJitter = 0.4f,
        PadMul = 1.4f, PadAdd = 4f, PadMin = 4f,
        StraightTint = true,
        Flakes = new[] { 2, 2, 3 },
        AlphaComp = new[] { 1.25f, 1f, 0.72f },
        RadMin = 0.36f, RadBase = 0.27f, RadPress = 0.13f,
        OffsetSpread = 0.7f, JitterXY = 0.10f, EdgeBell = 0.3f,
        ToothMode = 2,
        AlphaBase = 0.34f, AlphaPress = 0.62f, AlphaVarBase = 0.85f, AlphaVarSpan = 0.3f,
        FlakeRBase = 0.80f, FlakeRSpan = 0.20f, RotJitter = 2.2f,
        ShapeKind = 1, FlakeScaleDiv = 22f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.55f, Coarse = 0.25f, Medium = 0.60f, Fine = 0.45f, Speckle = 0.10f, Warp = 3f, Seed = 149, Res = 2048,
            Lo = new[] { 0.10f, 0f, 0f }, Hi = new[] { 0.50f, 0.25f, 0.05f }, Floor = 0.72f, Gain = 1f,
        },
    };
}
