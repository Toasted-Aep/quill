using Quill.Models;

using Quill.Controls;

namespace Quill.Tools.PenLookSheet;

/// <summary>Version A of every pen on the third pick sheet, as it was drawn on 2026-12-24. B and C start from it
/// (<see cref="Variants3"/>). What the owner picked is in <see cref="AppPenLooks"/>; <c>--check3</c> compares the two.</summary>
internal static class Sheet3Looks
{
    public static PenLook? Default(PenType pen) => pen switch
    {
        PenType.SpeedPen => SpeedPen,
        PenType.FlowPen => FlowPen,
        PenType.DipPen => DipPen,
        PenType.Dotted => Dotted,
        PenType.Dashed => Dashed,
        PenType.Pencil1 => FinePencil,
        PenType.GraphiteStick => GraphiteStick,
        PenType.Chalk => Chalk,
        PenType.OilPastel => OilPastel,
        PenType.DryBrush => DryBrush,
        PenType.Spatter => Spatter,
        PenType.Hatch => Hatch,
        PenType.Halftone => Halftone,
        PenType.Ballpoint => BallpointSkip,
        _ => null
    };

    private static LineLook Line(PenType pen, LineKind kind = LineKind.Ribbon, float on = 0f, float off = 2f) => new()
    {
        ForPen = pen, Name = "A", Kind = kind, On = on, Off = off, Law = LawA(pen),
    };

    private static PenRenderVersion.LineLaw LawA(PenType pen) => pen switch
    {
        PenType.SpeedPen => new(0.35f, 1.35f, 1f, 0.45f),
        PenType.FlowPen => new(0.45f, 1.70f, 1f, 0.45f),
        PenType.DipPen => new(0.10f, 1.90f, 1.45f, 0.35f),
        PenType.Dotted => new(1f, 1f, 1f, 0.8f),
        _ => new(1f, 1f, 1f, 0.6f),
    };

    public static readonly LineLook SpeedPen = Line(PenType.SpeedPen);
    public static readonly LineLook FlowPen = Line(PenType.FlowPen);
    public static readonly LineLook DipPen = Line(PenType.DipPen);
    public static readonly LineLook Dotted = Line(PenType.Dotted, LineKind.Dots, off: 2.6f);
    public static readonly LineLook Dashed = Line(PenType.Dashed, LineKind.Dashes, on: 3.2f, off: 3.0f);

    /// <summary>A mechanical pencil: one thin width, light to dark with pressure, only a trace of paper.</summary>
    public static readonly PencilLook FinePencil = new()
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

    /// <summary>The flat side of a stick of graphite: wide, even and see-through, with the tooth of the paper.</summary>
    public static readonly PencilLook GraphiteStick = new()
    {
        ForPen = PenType.GraphiteStick,
        Name = "A",
        SpacingFactor = 0.12f, SpacingMin = 0.6f, SpacingJitter = 0.8f,
        PadMul = 2.2f, PadAdd = 6f, PadMin = 6f,
        StraightTint = true,
        Flakes = new[] { 6, 9, 13 },
        AlphaComp = new[] { 1.60f, 1.05f, 0.75f },
        RadMin = 1f, RadBase = 0.95f, RadPress = 0.35f,
        OffsetSpread = 1.62f, JitterXY = 0.4f, EdgeBell = 0f, EdgeWobble = 0.03f, EdgeWobbleLen = 14f,
        ToothMode = 2,
        AlphaBase = 0.05f, AlphaPress = 0.13f, AlphaVarBase = 0.9f, AlphaVarSpan = 0.2f,
        FlakeRBase = 0.30f, FlakeRSpan = 0.08f, RotJitter = 2.2f,
        ShapeKind = 2, FlakeScaleDiv = 24f,
        SheenAlpha = 0.05f, SheenLift = 0.5f, SheenFrom = 0.75f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.36f, Coarse = 0.04f, Medium = 0.18f, Fine = 0.80f, Speckle = 0.55f, Warp = 2f, Seed = 113, Res = 2048,
            Lo = new[] { 0.18f, 0f, -0.2f }, Hi = new[] { 1.15f, 1.0f, 0.80f }, Floor = 0.14f, Gain = 1f,
        },
    };

    /// <summary>Blackboard chalk: a broad dusty bar that only catches the raised paper until you press.</summary>
    public static readonly CrayonLook Chalk = new()
    {
        ForPen = PenType.Chalk,
        Name = "A",
        SpacingFactor = 0.12f, SpacingMin = 0.6f, SpacingJitter = 0.9f,
        PadMul = 2.4f, PadAdd = 6f, PadMin = 6f,
        StraightTint = true,
        Chunks = new[] { 5, 7, 10 }, Crumbs = new[] { 1, 2, 3 },
        ChunkComp = new[] { 1.45f, 1f, 0.70f }, CrumbComp = new[] { 1.8f, 1f, 0.75f },
        RadMin = 0.8f, RadBase = 0.72f, RadPress = 0.36f,
        OffsetSpread = 1.7f, JitterXY = 1f, EdgeBell = 0f, EdgeWobble = 0.10f, EdgeWobbleLen = 6f,
        ToothMode = 2,
        AlphaBase = 0.20f, AlphaPress = 0.34f, AlphaVarBase = 0.55f, AlphaVarSpan = 0.9f,
        ChunkRBase = 0.13f, ChunkRSpan = 0.22f, ChunkYScale = 0.9f, ChunkShape = 0, ChunkScaleDiv = 18f,
        RotFollow = 0f, RotJitter = 3f,
        CrumbSpread = 2.1f, CrumbAlphaBase = 0.10f, CrumbAlphaPress = 0.16f, CrumbRBase = 0.04f, CrumbRSpan = 0.07f,
        CrumbShape = 1, CrumbScaleDiv = 22f,
        Grain = new GrainSpec
        {
            TexelWorld = 0.80f, Coarse = 0.22f, Medium = 0.60f, Fine = 0.55f, Speckle = 0.22f, Warp = 4f, Seed = 127, Res = 2048,
            Lo = new[] { 0.52f, 0.34f, 0.12f }, Hi = new[] { 0.80f, 0.60f, 0.38f }, Floor = 0.05f, Gain = 1f,
        },
    };

    /// <summary>Oil pastel: thick and creamy, solid when pressed, with bare specks where the stick jumped.</summary>
    public static readonly CrayonLook OilPastel = new()
    {
        ForPen = PenType.OilPastel,
        Name = "A",
        SpacingFactor = 0.13f, SpacingMin = 0.6f, SpacingJitter = 0.7f,
        PadMul = 2.4f, PadAdd = 6f, PadMin = 6f,
        StraightTint = true,
        Chunks = new[] { 4, 6, 9 }, Crumbs = new[] { 1, 2, 3 },
        ChunkComp = new[] { 1.30f, 1f, 0.80f }, CrumbComp = new[] { 1.7f, 1f, 0.75f },
        RadMin = 0.7f, RadBase = 0.48f, RadPress = 0.52f,
        OffsetSpread = 1.55f, JitterXY = 0.8f, EdgeBell = 0.10f, EdgeWobble = 0.20f, EdgeWobbleLen = 7f,
        ToothMode = 2,
        AlphaBase = 0.42f, AlphaPress = 0.42f, AlphaVarBase = 0.7f, AlphaVarSpan = 0.5f,
        ChunkRBase = 0.20f, ChunkRSpan = 0.26f, ChunkYScale = 0.8f, ChunkShape = 0, ChunkScaleDiv = 18f,
        RotFollow = 0.6f, RotJitter = 1f,
        CrumbSpread = 1.75f, CrumbAlphaBase = 0.35f, CrumbAlphaPress = 0.35f, CrumbRBase = 0.06f, CrumbRSpan = 0.12f,
        CrumbShape = 0, CrumbScaleDiv = 18f,
        CoreFillAlpha = 0.20f, CoreFillRad = 0.8f,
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
        Bristles = new[] { 9, 14, 20 },
        BodyComp = new[] { 1.3f, 1f, 0.85f }, BristleComp = new[] { 1.35f, 1f, 0.80f },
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

    /// <summary>A ballpoint with a real ball: pale when it barely touches, and it misses the paper now and then.</summary>
    public static readonly PencilLook BallpointSkip = new()
    {
        ForPen = PenType.Ballpoint,
        Name = "A",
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
            Lo = new[] { 0.24f, 0.05f, 0f }, Hi = new[] { 0.40f, 0.16f, 0.03f }, Floor = 0.30f, Gain = 1f,
        },
    };
}
