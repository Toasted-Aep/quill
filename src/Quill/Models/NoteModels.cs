using System.Text.Json;
using System.Text.Json.Serialization;

namespace Quill.Models;

/// <summary>Round 5 (OWNER RULING 2026-11-04): Quill keeps every field of library.json that it does not recognise when it saves, so a
/// field a LATER build adds survives an OLDER build opening and saving the file (the owner's Quill (Release) shortcut goes stale as
/// main moves; before this an older build silently dropped what it did not know, KeptOffTakes included).
///
/// <para>System.Text.Json collects the unknown members of an object into <see cref="ExtensionData"/> when it reads, and writes them
/// back after the known ones when it saves. The dictionary is null when there is nothing to keep (it is only created when an
/// unknown field is met), and a null extension dictionary writes nothing, so a library that has no unknown fields is BYTE-IDENTICAL
/// to one saved before this existed. The members are kept as read (<see cref="JsonElement"/>), never interpreted.</para>
///
/// <para><b>Which classes.</b> Every class serialised into library.json (and trash.json) with a handful of instances per library:
/// Library, Notebook, Section, NotePage, PenStroke, ShapeElement, TextElement, PageComment, KeptOffTake, Layer, PenPreset,
/// PressureCurve2, ColorPalette, ViewFrame, PerspectiveDef, RecentPage, KeyOverride, and the trash bin and its entries.
/// <b>NOT StrokePoint</b> (parked: a library has about 1.3 million of them and the field costs 8 bytes each, about 10 MB of the 61 MB
/// model heap, 16 percent) and not the <c>CanvasPoint</c> struct (two doubles, used by value in geometry).</para>
///
/// <para>A copy of an element carries the unknown fields too (<see cref="CopyExtensionData"/>), like every other field but the Id.
/// A dictionary adopted by <c>LibraryStore.AdoptInPlace</c> is the loaded library's own. A notebook merged in from another library
/// (<c>LibraryStore.Merge</c>) is cloned through JSON, so its unknown fields come with it; the other library's OWN root fields are
/// not merged (Merge copies notebooks and folders only).</para></summary>
public abstract class KeepsUnknownFields
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>A copy of the unknown fields for a clone, or null when there are none.</summary>
    protected Dictionary<string, JsonElement>? CopyExtensionData() =>
        ExtensionData == null ? null : new Dictionary<string, JsonElement>(ExtensionData);
}

public enum PenType
{
    Standard, Brush, Fountain, Highlighter, Pencil, Marker, Calligraphy,
    Crayon, Watercolor, Monoline, Rollerball, Gel, Ballpoint, FeltTip,
    // APPENDED, never inserted: PenType serialises as its integer, so adding a
    // member anywhere but the end silently repaints every saved stroke.
    Oil,
    Charcoal,
    Airbrush,
    // The three markers on trial (CONCEPTS-REF 73). EXPLICIT numbers, well clear of the end: a very early
    // build had more pens, and real libraries still hold strokes and a pen preset numbered 17 to 24 from it.
    // Taking 17, 18 and 19 would have turned the owner's "My Fountain" preset (18) into a marker.
    Marker1 = 101,
    Marker2 = 102,
    Marker3 = 103,
    // Pens after what Concepts, Krita and Adobe Fresco offer (CONCEPTS-REF 75). All of them are Quill's own
    // drawing; nothing is taken from those apps but the idea of each pen.
    SpeedPen = 104,        // thinner the faster it moves
    FlowPen = 105,         // wider the faster it moves
    DipPen = 106,          // hairline to bold with pressure, pointed ends
    Dotted = 107,
    Dashed = 108,
    Pencil1 = 109,         // mechanical pencil, hard lead
    Pencil2 = 110,         // the same, softer lead
    GraphiteStick = 111,
    Chalk = 112,
    OilPastel = 113,
    DryBrush = 114,
    Spatter = 115,
    Hatch = 116,
    Halftone = 117
}

/// <summary>Pen overhaul quality safety valve (CONCEPTS-REF 63; owner decision
/// 2026-11-30: smoothness first, Normal by default).</summary>
public enum PenQualityLevel
{
    Fast = 0,
    Normal = 1,
    High = 2
}

/// <summary>Pure Win2D-free rules for stamped pen render versions, preview seeding,
/// quality parsing, and maximum mark width so headless proofs (<c>DialProof</c>) and
/// <c>InkSurface</c> ask the exact same authority.</summary>
public static class PenRenderVersion
{
    public const int PreviewSeed = 0x51A7F00D;

    public static int LatestRv(PenType pen) => HasPenLook(pen) ? 1 : 0;

    /// <summary>The pens drawn from a <c>PenLook</c> record. The classic Marker is not one of them: it
    /// keeps its old look, and Marker 1 to 3 are pens of their own beside it (CONCEPTS-REF 73).</summary>
    public static bool HasPenLook(PenType pen) =>
        pen is PenType.Pencil or PenType.Charcoal or PenType.Airbrush
            or PenType.Crayon or PenType.Watercolor or PenType.Brush
            or PenType.Marker1 or PenType.Marker2 or PenType.Marker3
            or PenType.Ballpoint or (>= PenType.SpeedPen and <= PenType.Halftone);

    /// <summary>New pens drawn as clean lines and shapes, not stamps: always drawn straight onto the page, so
    /// they are as sharp as the Standard pen at any zoom (CONCEPTS-REF 75).</summary>
    public static bool IsLinePen(PenType pen) =>
        pen is PenType.SpeedPen or PenType.FlowPen or PenType.DipPen or PenType.Dotted or PenType.Dashed;

    /// <summary>Hatch and Halftone: a band that uncovers a pattern fixed to the page.</summary>
    public static bool IsPatternPen(PenType pen) => pen is PenType.Hatch or PenType.Halftone;

    /// <summary>How wide a line pen draws at a given pressure. One law for the page, the previews, the shapes
    /// and the exports.</summary>
    public readonly record struct LineLaw(float MinK, float MaxK, float Exp, float MinWidth)
    {
        public float Width(float size, float pressure) =>
            Math.Max(MinWidth, size * (MinK + (MaxK - MinK) * MathF.Pow(Math.Clamp(pressure, 0f, 1f), Exp)));
    }

    public static LineLaw? LineLawOf(PenType pen) => pen switch
    {
        PenType.SpeedPen => new LineLaw(0.10f, 1.80f, 1.2f, 0.35f),
        PenType.FlowPen => new LineLaw(0.45f, 1.70f, 1f, 0.45f),
        PenType.DipPen => new LineLaw(0.10f, 1.90f, 1.45f, 0.35f),
        PenType.Dotted => new LineLaw(1f, 1f, 1f, 0.8f),
        PenType.Dashed => new LineLaw(1f, 1f, 1f, 0.6f),
        _ => null
    };

    /// <summary>Width of a pattern pen's band, in pen sizes.</summary>
    public const float PatternBandK = 2.6f;

    /// <summary>A saved stroke with <c>Rv = 0</c> never uses the new looks, whatever its pen, so old
    /// crayon, watercolor and brush strokes keep the picture they were drawn with.</summary>
    public static bool UsesStampEngine(PenStroke s) => s.Rv >= 1 && HasPenLook(s.Pen);

    /// <summary>The nib of a chisel marker: the numbers its look, its preview width and the outline of a
    /// shape drawn with it all share, so the three cannot drift apart.</summary>
    public readonly record struct MarkerNib(float AngleDeg, float WidthMul, float ThinRatio, float PressWidth,
                                            float BaseAlpha, float MinWidth, float TipRoundness)
    {
        /// <summary>Half the long and half the short side of the nib at this size and pressure.</summary>
        public (float HalfLong, float HalfShort) Half(float size, float pressure)
        {
            float scale = Math.Max(0.25f, 1f + PressWidth * (pressure - 0.5f));
            float hw = Math.Max(MinWidth * 0.5f, size * WidthMul * 0.5f * scale);
            return (hw, Math.Max(MinWidth * 0.35f, hw * ThinRatio));
        }

        /// <summary>The width a line drawn in direction (<paramref name="dx"/>, <paramref name="dy"/>) comes out at.</summary>
        public float WidthAlong(float size, float pressure, float dx, float dy)
        {
            var (hw, ht) = Half(size, pressure);
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len < 1e-5f) return 2f * hw;
            float a = AngleDeg * (MathF.PI / 180f);
            float ux = MathF.Cos(a), uy = MathF.Sin(a);
            dx /= len; dy /= len;
            float r = MathF.Min(hw, ht) * Math.Clamp(TipRoundness, 0f, 1f);   // a rounded corner sticks out less
            return 2f * ((hw - r) * MathF.Abs(dx * uy - dy * ux) + (ht - r) * MathF.Abs(dx * ux + dy * uy) + r);
        }
    }

    /// <summary>Marker 1, 2 and 3 are the owner's picks A, D and F of pick sheet 2 (2026-12-24).</summary>
    public static MarkerNib? NibOf(PenType pen) => pen switch
    {
        PenType.Marker1 => new MarkerNib(45f, 1.65f, 0.22f, 0f, 0.72f, 1.0f, 0f),
        PenType.Marker2 => new MarkerNib(45f, 1.35f, 0.72f, 0.95f, 0.86f, 1.0f, 0.95f),
        PenType.Marker3 => new MarkerNib(40f, 1.65f, 0.30f, 0.75f, 0.80f, 1.0f, 0.40f),
        _ => null
    };

    public static PenQualityLevel ParseQuality(string? value)
    {
        if (string.Equals(value, "Fast", StringComparison.OrdinalIgnoreCase)) return PenQualityLevel.Fast;
        if (string.Equals(value, "High", StringComparison.OrdinalIgnoreCase)) return PenQualityLevel.High;
        return PenQualityLevel.Normal;
    }

    public static string FormatQuality(PenQualityLevel q) => q switch
    {
        PenQualityLevel.Fast => "Fast",
        PenQualityLevel.High => "High",
        _ => "Normal"
    };

    /// <summary>Resolves (Rv, Seed, ArcStart) for a live or committed stroke.
    /// When pen-repair resumes an existing stroke, its own render version is kept
    /// verbatim (so a resumed legacy Rv = 0 stroke never upgrades to stamped) and
    /// any fragment <see cref="PenStroke.ArcStart"/> survives.</summary>
    public static (int Rv, int Seed, float ArcStart) ResolveStrokeStampMeta(
        PenType pen, PenStroke? resumed, int wetSeed)
    {
        if (resumed != null)
        {
            int rv = resumed.Rv;
            if (rv <= 0) return (0, 0, 0f);
            int seed = resumed.Seed != 0 ? resumed.Seed : wetSeed;
            return (rv, seed, resumed.ArcStart);
        }
        int latest = LatestRv(pen);
        return latest > 0 ? (latest, wetSeed, 0f) : (0, 0, 0f);
    }

    public static float EvaluateStampedPressure(PenStroke s, float rawPr)
    {
        float pr = rawPr <= 0.01f ? 0.5f : rawPr;
        if (s.PressureCurve is { Count: >= 3 } pc)
        {
            float t = Math.Clamp(pr, 0f, 1f);
            if (pc.Count >= 6)
            {
                Span<float> xs = stackalloc float[5] { 0f, pc[0], pc[2], pc[4], 1f };
                Span<float> ys = stackalloc float[5] { 0f, pc[1], pc[3], pc[5], 1f };
                pr = ys[4];
                for (int k = 1; k < 5; k++)
                    if (t <= xs[k])
                    {
                        float dx = Math.Max(1e-4f, xs[k] - xs[k - 1]);
                        pr = ys[k - 1] + (ys[k] - ys[k - 1]) * (t - xs[k - 1]) / dx;
                        break;
                    }
            }
            else
            {
                float mid = pc[1];
                pr = 2f * (1f - t) * t * mid + t * t;
            }
        }
        return s.Sens <= 0.01f ? 0.85f : Math.Clamp(pr * s.Sens, 0.03f, 1f);
    }

    public static float MaxStampWidth(PenStroke s)
    {
        int n = s.Points.Count;
        if (n == 0) return 0f;
        if (NibOf(s.Pen) is { } nib)
        {
            float widest = 0f;
            for (int i = 0; i < n; i++)
            {
                var a = s.Points[Math.Max(0, i - 1)];
                var b = s.Points[i];
                widest = Math.Max(widest, nib.WidthAlong(s.Size, EvaluateStampedPressure(s, b.Pressure), b.X - a.X, b.Y - a.Y));
                if (n > 1 && i == 0) widest = 0f;   // the first point has no direction of its own yet
            }
            return Math.Max(0.6f, widest);
        }
        if (IsPatternPen(s.Pen)) return Math.Max(2f, s.Size * PatternBandK);
        float pMax = 0.03f;
        for (int i = 0; i < n; i++)
        {
            float p = EvaluateStampedPressure(s, s.Points[i].Pressure);
            if (p > pMax) pMax = p;
        }
        if (LineLawOf(s.Pen) is { } law) return Math.Max(0.6f, law.Width(s.Size, pMax));
        return s.Pen switch
        {
            PenType.Pencil1 or PenType.Pencil2 or PenType.Ballpoint => Math.Max(0.6f, s.Size * (0.50f + 0.30f * pMax)),
            PenType.GraphiteStick => Math.Max(1.5f, s.Size * (1.70f + 0.90f * pMax)),
            PenType.Chalk => Math.Max(1.5f, s.Size * (0.95f + 0.75f * pMax)),
            PenType.OilPastel => Math.Max(1.2f, s.Size * (1.00f + 1.05f * pMax)),
            PenType.DryBrush => Math.Max(0.8f, s.Size * (0.25f + 2.15f * MathF.Pow(pMax, 1.4f))),
            PenType.Spatter => Math.Max(2f, s.Size * (2.6f + 2.4f * pMax)),
            PenType.Pencil => Math.Max(0.6f, s.Size * (0.58f + 0.92f * pMax)),
            PenType.Charcoal => Math.Max(1.0f, s.Size * (1.15f + 1.95f * pMax)),
            PenType.Airbrush => Math.Max(1.2f, s.Size * (1.80f + 2.20f * pMax)),
            PenType.Crayon => Math.Max(0.9f, s.Size * (0.22f + 1.16f * pMax)),
            PenType.Watercolor => Math.Max(1.5f, s.Size * (1.32f + 1.80f * pMax)),
            PenType.Brush => Math.Max(0.6f, s.Size * (0.26f + 1.70f * MathF.Pow(pMax, 1.5f))),
            _ => Math.Max(0.6f, s.Size)
        };
    }
}
// APPENDED ONLY, like GridType above. Nothing serialises ToolType as an
// integer today - a dial sector and a pen-row cell both store "tool:<tag>" by
// NAME - but appending costs nothing and keeps that guarantee if one ever does.
//
// The last three are 11.4 items 28 and 29 and 10.8: the eyedropper, the ruler
// and Mix become SELECTABLE TOOLS, assignable to a dial sector or a pen-row
// cell like any other, rather than living on the top bar or in the wheel.
//
// 17.10 and 17.11 append three more. Mouse IS the old Select tool renamed and
// given a bottom menu - 17.10: "Lasso becomes part of the mouse tool rather than
// a separate selection mode" - and Select is KEPT rather than renamed because a
// dial sector or a pen-row cell in a library.json written by any earlier build
// stores the tag "Select" by name. SetTool folds Select into Mouse on the way
// in, so exactly one of the two is ever the live tool and nothing downstream has
// to test for both. Pan and Rotate are 17.11's two.
public enum ToolType { Pen, Eraser, Select, Text, FreeSpace, Eyedropper, Ruler, Mix, Mouse, Pan, Rotate }
// 17.10's first control. Which gesture the mouse tool selects WITH: a click on
// the thing itself, or a drag that encloses. Lasso is the value the reference
// capture shows, and it is what the tool did before it had a name.
public enum MousePick { Lasso, Item }
// How the mouse behaves while the Pen tool is active. Auto = "normal mouse"
// (click to select/focus, drag empty space to rubber-band select).
public enum MouseMode { Auto, Grab, Select, Move }
public enum EraserMode { Point, Object }
// How the eraser TREATS what it touches, orthogonal to EraserMode's
// pixel-vs-object choice. HardMask is first so it is the zero value and an
// old settings file (which has no such field) keeps today's behaviour.
public enum EraserStyle
{
    HardMask,   // remove everything under the cursor outright (today's eraser)
    SoftMask,   // fade coverage by distance from the cursor centre
    Slice,      // cut the stroke at the crossing point without removing width
    Nudge       // push points out of the way instead of deleting them
}
// New kinds are APPENDED only: GridType serialises as its integer, so
// inserting a member would silently repaint every existing page's grid.
// Perspective is deliberately NOT a GridType (§7.4): it is a separate
// PerspectiveDef overlay on NotePage that coexists with any grid kind.
public enum GridType { None, Dotted, Square, Lines, Isometric, Triangle }
public enum ShapeKind
{
    Line, Rect, Ellipse, Triangle, AxesXY, AxesXYZ, Image, Arrow,
    RightTriangle, Diamond, Pentagon, Hexagon, Star, Parallelogram, Trapezoid,
    Table
}

public class StrokePoint
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Pressure { get; set; } = 0.5f;

    public StrokePoint() { }
    public StrokePoint(float x, float y, float pressure) { X = x; Y = y; Pressure = pressure; }
}

public class PenStroke : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public PenType Pen { get; set; } = PenType.Standard;
    public string Color { get; set; } = "#1A1A1A";
    public float Size { get; set; } = 3f;
    public float Sens { get; set; } = 1f;
    // Ink opacity, 0-1. null == fully opaque, and null is what an opaque stroke
    // serialises to (WhenWritingNull), so switching the renderer to an
    // alpha-aware path costs an existing 53 MB library.json exactly zero bytes
    // and every stroke ever saved keeps rendering identically.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Opacity { get; set; }
    public List<StrokePoint> Points { get; set; } = new();
    /// <summary>CONCEPTS-REF 16.2's padlock. WhenWritingDefault, for exactly the
    /// reason <see cref="Opacity"/> is WhenWritingNull: false is what every
    /// stroke ever saved already means, so adding this flag costs an existing
    /// 53 MB library.json zero bytes and no stroke changes behaviour.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Locked { get; set; }
    /// <summary>Which layer this stroke belongs to (CONCEPTS-REF 18). 0 is the
    /// base layer, which is where every stroke ever saved already is, so
    /// WhenWritingDefault makes this cost an existing 53 MB library.json exactly
    /// zero bytes. See <see cref="Layer"/> for why it is an int and why it
    /// carries the tolerant converter.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(TolerantIntConverter))]
    public int LayerKey { get; set; }
    public long CreatedTicks { get; set; } = DateTime.UtcNow.Ticks;
    public List<float>? PressureCurve { get; set; }
    /// <summary>Pen overhaul render version (CONCEPTS-REF 63). 0 or absent = the
    /// frozen legacy vector renderer (<see cref="Quill.Controls.LegacyStrokeRenderer"/>),
    /// so every saved stroke in an existing library keeps its exact look and costs
    /// zero extra bytes on disk.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(TolerantIntConverter))]
    public int Rv { get; set; }
    /// <summary>Per-stroke grain seed for stamped renderers (<c>Rv &gt;= 1</c>),
    /// persisted because <see cref="CloneWithPoints"/> assigns a fresh <see cref="Id"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(TolerantIntConverter))]
    public int Seed { get; set; }
    /// <summary>Arc length already walked ahead of this stroke's first point, so
    /// an eraser fragment continues the parent stroke's stamp sequence without
    /// shifting grain at the cut.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float ArcStart { get; set; }

    [JsonIgnore]
    public float MinY
    {
        get
        {
            float m = float.MaxValue;
            foreach (var p in Points) if (p.Y < m) m = p.Y;
            return m == float.MaxValue ? 0 : m;
        }
    }

    // Cached axis-aligned bounds for viewport culling. The cache is keyed on the
    // point count and the last point so it auto-refreshes when points are added,
    // moved (selection drag / insert-space) or fragmented by erasing.
    [JsonIgnore] private int _bCount = -1;
    [JsonIgnore] private float _bx0, _by0, _bx1, _by1, _sigX, _sigY;

    public void GetBounds(out float minX, out float minY, out float maxX, out float maxY)
    {
        int n = Points.Count;
        bool valid = _bCount == n;
        if (valid && n > 0)
        {
            var last = Points[n - 1];
            if (last.X != _sigX || last.Y != _sigY) valid = false;
        }
        if (!valid)
        {
            float mnX = float.MaxValue, mnY = float.MaxValue, mxX = float.MinValue, mxY = float.MinValue;
            foreach (var p in Points)
            {
                if (p.X < mnX) mnX = p.X;
                if (p.Y < mnY) mnY = p.Y;
                if (p.X > mxX) mxX = p.X;
                if (p.Y > mxY) mxY = p.Y;
            }
            if (n == 0) { mnX = mnY = mxX = mxY = 0; }
            _bx0 = mnX; _by0 = mnY; _bx1 = mxX; _by1 = mxY;
            _bCount = n;
            if (n > 0) { _sigX = Points[n - 1].X; _sigY = Points[n - 1].Y; }
        }
        minX = _bx0; minY = _by0; maxX = _bx1; maxY = _by1;
    }

    // LayerKey is carried deliberately. This is how the ERASER fragments a
    // stroke, how duplicate works and how the selection clone works, so leaving
    // it out would silently drop every fragment of an erased stroke onto the
    // base layer - content that is intact, moved, and impossible to notice until
    // the layer it was on is hidden (CONCEPTS-REF 18.10).
    //
    // Opacity and Locked are carried for the same reason, and were not always:
    // erasing through a stroke drawn at 40% opacity used to hand back fragments
    // at 100%, so a rub across a highlight DARKENED what survived it, and every
    // fragment of a locked stroke came back unlocked. Both are the 18.10 failure
    // in miniature - a copy that looks like the original until it is looked at.
    //
    // The rule is now the same for all three element types and it is one rule:
    // a copy carries EVERY field but the Id, and Points here because the caller
    // is supplying them. tools/CloneRoundTrip walks the model by reflection and
    // fails if a field is added and forgotten.
    public PenStroke CloneWithPoints(List<StrokePoint> pts) => new()
    {
        Pen = Pen, Color = Color, Size = Size, Sens = Sens, Opacity = Opacity, Points = pts,
        Locked = Locked, LayerKey = LayerKey, CreatedTicks = CreatedTicks,
        PressureCurve = PressureCurve != null ? new List<float>(PressureCurve) : null,
        Rv = Rv, Seed = Seed, ArcStart = ArcStart,
        ExtensionData = CopyExtensionData()
    };
}

public class ShapeElement : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ShapeKind Kind { get; set; } = ShapeKind.Rect;
    // X,Y = top-left of bounds (for Line: start point; W/H = signed delta)
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public string Color { get; set; } = "#141413";
    public float Size { get; set; } = 3f;
    // CONCEPTS-REF 11.20 item 16: which pen drew it. A shape already carried the
    // pen's COLOUR and SIZE but not its STYLE, so a highlighter placed a hairline
    // and a crayon placed a clean technical line. APPENDED, and Standard is the
    // zero value, so every shape in a library.json written before this loads
    // looking exactly as it did.
    public PenType Pen { get; set; } = PenType.Standard;
    // Ink opacity, 0-1, as a stroke carries it - the pen's opacity at the moment
    // the shape was placed. Defaults to 1 for the same reason.
    public float Opacity { get; set; } = 1f;
    public string? ImagePath { get; set; }
    // For equation images: the LaTeX source it was rendered from, so the
    // equation can be reopened and edited instead of retyped (#27-batch2).
    public string? EquationLatex { get; set; }
    // Axes shapes only: custom axis labels; null = the default x/y/z (#28-batch2).
    public string? AxisLabelX { get; set; }
    public string? AxisLabelY { get; set; }
    public string? AxisLabelZ { get; set; }
    // Rotation in degrees about the shape's centre (#20).
    public double Rotation { get; set; }
    // Table shapes only: grid dimensions (#40) and, Word-style, individual
    // column widths / row heights (#49). Null lists = uniform grid.
    public int TRows { get; set; }
    public int TCols { get; set; }
    public List<double>? TColW { get; set; }
    public List<double>? TRowH { get; set; }
    // Per-cell fill/border styling (#roadmap: table enhancements).
    public string? FillColor { get; set; }
    public string? BorderColor { get; set; }
    public float? BorderWidth { get; set; }
    // Cell merge spans: 1 = no merge (default).
    public int MergeColSpan { get; set; } = 1;
    public int MergeRowSpan { get; set; } = 1;
    // Whether this is a bold header row (table shapes only).
    public bool HeaderRow { get; set; }
    /// <summary>CONCEPTS-REF 16.2's padlock — see PenStroke.Locked.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Locked { get; set; }
    /// <summary>CONCEPTS-REF 18's layer membership — see PenStroke.LayerKey.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(TolerantIntConverter))]
    public int LayerKey { get; set; }
    public long CreatedTicks { get; set; } = DateTime.UtcNow.Ticks;

    // PenStroke.CloneWithPoints' rule, for shapes: a copy carries EVERY field
    // except the Id, which is the one thing that makes it a new element.
    //
    // The reason it is one method rather than an initialiser list at each copy
    // site is that a dropped field is INVISIBLE at the moment the copy is made.
    // A duplicate that lost its LayerKey sits exactly where it was drawn, on the
    // base layer, and stays intact and unnoticed until the layer it should have
    // been on is hidden (CONCEPTS-REF 18.10). Locked, Pen, Opacity, the equation
    // source and the axis labels all fail the same quiet way - the copy looks
    // right, and is wrong.
    //
    // tools/CloneRoundTrip serialises a fully-populated element against its clone
    // and demands they match but for the Id, so a field added to this class and
    // forgotten here FAILS A TEST rather than shipping.
    public ShapeElement Clone() => new()
    {
        Kind = Kind, X = X, Y = Y, W = W, H = H,
        Color = Color, Size = Size, Pen = Pen, Opacity = Opacity,
        ImagePath = ImagePath, EquationLatex = EquationLatex,
        AxisLabelX = AxisLabelX, AxisLabelY = AxisLabelY, AxisLabelZ = AxisLabelZ,
        Rotation = Rotation,
        TRows = TRows, TCols = TCols,
        TColW = TColW != null ? new List<double>(TColW) : null,
        TRowH = TRowH != null ? new List<double>(TRowH) : null,
        FillColor = FillColor, BorderColor = BorderColor, BorderWidth = BorderWidth,
        MergeColSpan = MergeColSpan, MergeRowSpan = MergeRowSpan, HeaderRow = HeaderRow,
        Locked = Locked, LayerKey = LayerKey, CreatedTicks = CreatedTicks,
        ExtensionData = CopyExtensionData()
    };
}

public class TextElement : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 280;
    // true once the user drags the width grip — opts out of auto-sizing (#15-batch4)
    public bool WidthPinned { get; set; }
    // Auto-grow ceiling in world units, snapshotted when the box is first built
    // (half the physical screen, capped at the window edge) so a later window
    // resize never changes an existing box's ceiling (#15). 0 = not yet computed.
    public double MaxWidth { get; set; }
    // Only boxes created after the auto-grow feature opt in — pre-existing
    // boxes keep their saved width so old notes never re-wrap (#15).
    public bool AutoWidth { get; set; }
    public string Rtf { get; set; } = "";
    /// <summary>CONCEPTS-REF 25: THE BOX'S TEXT COLOUR. Null means "follow the
    /// page's ink convention", which is what every box did before 25 and what
    /// every box in an existing library still does - so the field is additive
    /// and no stored note changes appearance by gaining it.
    ///
    /// <para><b>Why a field and not the RTF.</b> The RTF already carries a
    /// colour - Quill writes the page ink into the default character format, so
    /// it comes back as a colortbl plus cf1 (see InkSurface.ApplyTextVeil, which
    /// states the same fact for its own reason). Honouring THAT would mean every
    /// existing box exports in the ink of the page it was typed on rather than
    /// the page it is on now, which is a silent regression on any note whose
    /// background was changed after the words were typed. The field is the only
    /// place a colour can live that means "the user chose this".</para>
    ///
    /// <para><b>And the field wins over the RTF, always.</b> BuildTextUi stamps
    /// this colour across the whole document after SetText, so a disagreement
    /// between the two cannot survive a box being built - which is the failure
    /// mode a second source of truth would otherwise introduce. See 25.2.</para>
    ///
    /// <para>WHOLE BOX, not per run: 25.3 argues why, and the argument is that
    /// per-run colour is carried by PdfVectorTextRun.Colour since 43; this field
    /// stays the WHOLE-box answer and 25.2's rule that it wins over the RTF is
    /// what ResolveChosenColours applies on the way to the emitters.</para></summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextColor { get; set; }
    public double Rotation { get; set; }
    // Cell membership for table shapes (#40): null = a free text box.
    public Guid? TableId { get; set; }
    public int TableRow { get; set; }
    public int TableCol { get; set; }
    // Cell styling and spans (#roadmap: table enhancements)
    public string? FillColor { get; set; }
    public string? BorderColor { get; set; }
    public float? BorderWidth { get; set; }
    public int CellColSpan { get; set; } = 1;
    public int CellRowSpan { get; set; } = 1;
    /// <summary>CONCEPTS-REF 16.2's padlock — see PenStroke.Locked.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Locked { get; set; }
    /// <summary>CONCEPTS-REF 18's layer membership — see PenStroke.LayerKey.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(TolerantIntConverter))]
    public int LayerKey { get; set; }
    public long CreatedTicks { get; set; } = DateTime.UtcNow.Ticks;

    // Every field but the Id, for the reason ShapeElement.Clone spells out. The
    // padlock and the layer key are the two that go wrong silently.
    public TextElement Clone() => new()
    {
        X = X, Y = Y, Width = Width, WidthPinned = WidthPinned, MaxWidth = MaxWidth,
        AutoWidth = AutoWidth, Rtf = Rtf, TextColor = TextColor, Rotation = Rotation,
        TableId = TableId, TableRow = TableRow, TableCol = TableCol,
        FillColor = FillColor, BorderColor = BorderColor, BorderWidth = BorderWidth,
        CellColSpan = CellColSpan, CellRowSpan = CellRowSpan,
        Locked = Locked, LayerKey = LayerKey, CreatedTicks = CreatedTicks,
        ExtensionData = CopyExtensionData()
    };

    // The same copy with its CELL IDENTITY cut - and nothing else dropped: the
    // words, the angle, the padlock, the layer and the cell's own fill and border
    // all come along.
    //
    // TableId is the ONE field a copy must not carry blindly, and it is the
    // reverse of the LayerKey case: carrying it is what does the damage. A table
    // lays its cells out by walking the page's texts for a matching TableId and
    // OVERWRITING X/Y/Width from the grid (InkSurface.ReflowTableCells), so a copy
    // that kept the id would not stay where it was put - the original table's next
    // reflow would drag it back into the slot it came from, on top of the cell
    // already there. Row, column and the merge spans go with it, because a box
    // that is in no table has no row, no column and nothing to span.
    //
    // A copy that IS meant to stay a cell - the one case being a table duplicated
    // together with its cells - takes Clone() and is re-linked to the new table's
    // id by ElementClone.Duplicate. That is the only route that may set TableId.
    public TextElement CloneAsFreeBox()
    {
        var c = Clone();
        c.TableId = null;
        c.TableRow = c.TableCol = 0;
        c.CellColSpan = c.CellRowSpan = 1;
        return c;
    }
}

public class PenPreset : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Pen";
    public PenType Pen { get; set; } = PenType.Standard;
    public string Color { get; set; } = "#141413";
    public float Size { get; set; } = 3.5f;
    public float Sens { get; set; } = 1f;
    // Ink opacity, 0-1. Defaults to 1, so a preset loaded from a library.json
    // written before opacity existed is fully opaque exactly as it was.
    public float Opacity { get; set; } = 1f;
    // Wet-ink stabiliser: 0 = off, 1 = maximum smoothing.
    public float Stabiliser { get; set; }
    // Custom pressure response curve control points (0–1 range).
    // null = linear (default). 3 floats = legacy soft/hard preset,
    // 6 floats = the three-point custom curve. Kept as-is: it is what the
    // renderer and every saved stroke already speak.
    public List<float>? PressureCurve { get; set; }
    // Two-point response curve (#curve v2). null = fall back to PressureCurve
    // above, so an existing preset behaves exactly as before.
    public PressureCurve2? PressureResponse { get; set; }
}

// Two-control-point pressure response. The first control point is pinned at
// input 0 and the second at input 100, so only their OUTPUT values are
// editable; Bend supplies the curvature that two pinned ends cannot express.
// Authoring model only — it is baked down to the existing 6-float form before
// it reaches a stroke, so per-stroke JSON does not grow (library.json is 53 MB).
public class PressureCurve2 : KeepsUnknownFields
{
    // Output (fraction of full pen width) at input 0. 0 = no ink at zero pressure.
    public float Out0 { get; set; }
    // Output at input 100. 1 = full width at maximum pressure.
    public float Out100 { get; set; } = 1f;
    // Curvature between the two ends: -1 concave, 0 straight (linear, today's
    // default), +1 convex.
    public float Bend { get; set; }

    /// <summary>Output for a 0–1 input, matching the renderer's convention.</summary>
    public float Evaluate(float input)
    {
        float t = Math.Clamp(input, 0f, 1f);
        // Bend warps t before the straight Out0→Out100 blend; b == 0 is exactly linear.
        float b = Math.Clamp(Bend, -1f, 1f);
        float w = t + b * t * (1f - t);
        return Out0 + (Out100 - Out0) * Math.Clamp(w, 0f, 1f);
    }

    /// <summary>Samples this curve into the 6-float (three x,y pairs) list the
    /// ink renderer already interpolates, so v2 needs no renderer change.</summary>
    public List<float> ToLegacyPoints() => new()
    {
        0.25f, Evaluate(0.25f),
        0.5f,  Evaluate(0.5f),
        0.75f, Evaluate(0.75f)
    };

    /// <summary>Best-effort read of an old 3- or 6-float curve as a v2 curve, for
    /// the one-way “edit this preset” migration. null in, null out.</summary>
    public static PressureCurve2? FromLegacy(List<float>? pts)
    {
        if (pts == null) return null;
        if (pts.Count >= 6)
        {
            // straight line through the outer two points, bend from the middle one
            float y0 = pts[1], y2 = pts[5], mid = pts[3];
            float lin = (y0 + y2) * 0.5f;
            return new PressureCurve2 { Out0 = 0f, Out100 = 1f, Bend = Math.Clamp((mid - lin) * 4f, -1f, 1f) };
        }
        if (pts.Count >= 3)
            return new PressureCurve2 { Out0 = 0f, Out100 = 1f, Bend = Math.Clamp((pts[1] - 0.5f) * 2f, -1f, 1f) };
        return null;
    }
}

/// <summary>11.3 item 25's palette: a name and up to EIGHT colours.
///
/// <para>The cap is the reference's own - <i>"Make palettes of up to 8 colors"</i>
/// - and it is enforced in <see cref="Add"/> rather than at the call sites, so a
/// ninth colour arriving from a future drag-and-drop route cannot quietly make a
/// strip that the grid has no cells to draw.</para></summary>
public class ColorPalette : KeepsUnknownFields
{
    public const int MaxColors = 8;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "My Palette";
    /// <summary>"#RRGGBB", in the order the user placed them.</summary>
    public List<string> Colors { get; set; } = new();

    /// <summary>Appends a colour, ignoring one that would overflow the strip.
    /// Returns false when it did not fit, so a caller can say so.</summary>
    public bool Add(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return false;
        if (Colors.Count >= MaxColors) return false;
        Colors.Add(hex);
        return true;
    }
}

public class NotePage : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Page";
    public long CreatedTicks { get; set; } = DateTime.UtcNow.Ticks;
    public double ViewX { get; set; }
    public double ViewY { get; set; }
    public double ViewZoom { get; set; } = 1;
    // CONCEPTS-REF 14.5: the REFERENCE FRAME the perspective presets are
    // quartered against - the viewport as it was on this page's FIRST FRAME, in
    // world coordinates. A property of the PAGE, captured once and never
    // recomputed: derived live it would be read after the user had panned and
    // zoomed, and every vanishing point would slide with the view.
    //
    // null means "not captured yet", which is every page written before 14.5 as
    // well as a page that has not yet been drawn. InkSurface fills it on the
    // first frame it paints the page on; see NotePage.RefFrame's own remarks.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ViewFrame? RefFrame { get; set; }
    public string Background { get; set; } = "#FFFFFF";
    // Paper texture id (§7.3): null = smooth (today's behaviour). v1 ids are
    // "grain"/"canvas"/"coldpress"/"laid"; drawn between Clear(bg) and the grid,
    // inside the world transform. WhenWritingDefault so old pages cost 0 bytes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? Paper { get; set; }
    public GridType Grid { get; set; } = GridType.None;
    public double GridSpacing { get; set; } = 32;
    // Custom gridline colour ("#RRGGBB"); null = automatic (contrast with background).
    public string? GridColor { get; set; }
    // Grid opacity (UI-SPEC-V3 C), 0..1, applied as a MULTIPLIER over the
    // automatic alpha InkSurface already picks - so 1 is exactly today's grid
    // and an existing page (whose JSON has no such key) keeps today's look.
    public double GridOpacity { get; set; } = 1;
    // Isometric / Triangle grids only: axis tilt in degrees off horizontal.
    // Zero means unset and resolves to GridSpec.DefaultAngle(kind) (30 for
    // isometric, 60 for triangle); any saved positive angle is kept as-is.
    public double GridAngle { get; set; }
    // ---- CONCEPTS-REF 12: the grid editor's own settings ------------------
    // Every one of these is WhenWritingDefault AND zero-means-unset (zero is not
    // a legal value for any of them), so a page written before 12 existed costs
    // exactly the bytes it did before, needs no migration, and reads back as
    // precisely the grid it has always drawn.
    //
    // 12.4's preset name. Kept rather than derived, because "Custom" is a real
    // state - it is what the row says once a slider has moved off a preset.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? GridPreset { get; set; }
    // 12.3: minor divisions between main lines. 1 (or unset) = main lines only.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int GridDivisions { get; set; }
    // 12.2's "1 pts" box: gridline stroke width. Unset = 1.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double GridWeight { get; set; }
    // 12.2's Orientation circles. false = Landscape. Read only by the kinds
    // whose page carries the control at all - a square or a dot grid is
    // unchanged by a 90 degree turn, so it never sets this.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GridPortrait { get; set; }
    // 12.2: "Only show the grid lines inside the artboard."
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GridConfine { get; set; }
    // Perspective overlay (§7.4): coexists with any GridType, so it is NOT a
    // GridType member. null = no perspective guides (default). Persisted only
    // once a perspective grid is actually placed; carried in PageMetaJson.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public PerspectiveDef? Perspective { get; set; }
    // Page size (#pagesize). Infinite is the default so existing pages keep
    // today's unbounded canvas; see PageSizes for the preset table.
    public PageSizePreset PageSize { get; set; } = PageSizePreset.Infinite;
    // Custom dimensions, used only when PageSize == Custom. 0 = unset.
    public double PageWidth { get; set; }
    public double PageHeight { get; set; }
    // Unit the custom dimensions are expressed in (presets carry their own unit).
    public PageSizeUnit PageUnit { get; set; } = PageSizeUnit.Pixels;
    // World units per inch (§7.1): 1 world unit = 1 DIP = 1/96 inch, so 96 keeps
    // physical (mm/inch) presets and print/export scale exact. Social/screen
    // presets are pixel-native and ignore it. (Named UnitsPerInch per §7.1.)
    public double UnitsPerInch { get; set; } = 96;
    // Swaps width and height of the resolved size. Presets are stored portrait.
    public bool PageLandscape { get; set; }
    public bool PenRowVisible { get; set; } = true;
    public double Width { get; set; } = 1500;
    public double Height { get; set; } = 2200;
    public List<PenStroke> Strokes { get; set; } = new();
    public List<TextElement> Texts { get; set; } = new();
    public List<ShapeElement> Shapes { get; set; } = new();
    // ---- CONCEPTS-REF 18: layers -----------------------------------------
    // The three lists above DO NOT MOVE. Layer membership is a key ON the
    // element (PenStroke.LayerKey and friends); a model where a Layer owned the
    // strokes would read as an EMPTY PAGE to anything that predates layers, and
    // would need a load-time pass over 53 MB to build.
    //
    // Bottom-first z-order. null or empty means ONE IMPLICIT BASE LAYER holding
    // everything - visible, unlocked, fully opaque - which is exactly what every
    // page written before layers already is. That is the whole of the migration:
    // nothing is rewritten on load, the list is materialised lazily by
    // PageLayers.Materialise the first time a second layer is actually wanted,
    // and until then a page costs the bytes it always did.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<Layer>? Layers { get; set; }
    // Which layer new ink lands on. 0 = the base layer. A key that names no
    // layer resolves BACK to the base layer rather than leaving the page with
    // nowhere to draw (PageLayers.Active).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(TolerantIntConverter))]
    public int ActiveLayer { get; set; }
    // Cached handwriting recognition text for search indexing (#18).
    public string OcrText { get; set; } = "";
    // Audio recording: relative path to m4a file and UTC ticks when recording started.
    public string? AudioFile { get; set; }
    public long AudioStartTicks { get; set; }
    // CONCEPTS-REF 77 (owner ruling 2026-11-25): a recording that was CONTINUED is a list of parts, in the order
    // they play. Null while there is one part or none, and null is not written, so such a page keeps the bytes and
    // the sync hash it always had. When it is set, AudioFile and AudioStartTicks still name the FIRST part, which is
    // what an older build plays; it keeps this list as an unknown field. Read and write it through PageAudio only.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AudioPart>? AudioParts { get; set; }
    // Comment pins (#roadmap: staged collaboration — comments ship standalone).
    public List<PageComment> Comments { get; set; } = new();
    // Raster paint lives in %LOCALAPPDATA%, keyed by page id (OILPAINT §4.1);
    // this is the only field it adds here. WhenWritingDefault is mandatory, not
    // decorative: without it every page writes "HasPaint":false into a 53 MB
    // library.json and changes every page's hash, forcing a sync op per page.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasPaint { get; set; }

    // ---- Per-page UTF-8 save cache (speed round 2, step F7b, Option A) ----
    // Strictly in-memory fields (never serialised; zero file-format change).
    // The active page is always re-serialised; non-active pages are invalidated
    // centrally via LibraryStore.InvalidatePage / InvalidateSaveCache.
    internal byte[]? _saveCacheBuf;
    internal int _saveCacheLen;
    internal long _saveCacheEpoch;
    internal bool _saveCacheDirty = true;

    internal void InvalidateSaveCache() => _saveCacheDirty = true;

    public override string ToString() => Name;
}

// A pinned note anchored to a spot on the page. Fully useful single-user
// (self-notes / TODO pins) and rides the future op-log sync for free.
public class PageComment : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? AnchorElementId { get; set; }   // reserved: stroke/shape/text it points at
    public double X { get; set; }
    public double Y { get; set; }
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
    public long CreatedTicks { get; set; } = DateTime.UtcNow.Ticks;
    public bool Resolved { get; set; }
}

public class Section : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Section";
    public long CreatedTicks { get; set; } = DateTime.UtcNow.Ticks;
    public List<NotePage> Pages { get; set; } = new();

    public override string ToString() => Name;
}

public class Notebook : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Notebook";
    public long CreatedTicks { get; set; } = DateTime.UtcNow.Ticks;
    // Apple-Notes-style accent colour for the notebook (used by the gallery view).
    public string Color { get; set; } = "#D97757";
    // SHA-256 hash of the lock password (null = not locked) (#23).
    public string? PasswordHash { get; set; }
    // Optional folder grouping for the gallery view (#16).
    public string? Folder { get; set; }
    // Emoji/icon for gallery card (#roadmap: cover picker).
    public string? CoverEmoji { get; set; }
    // Per-notebook default page settings (overrides library defaults).
    public string? DefaultBackground { get; set; }
    public GridType? DefaultGrid { get; set; }
    public double? DefaultGridSpacing { get; set; }
    // Per-notebook default paper texture (§7.3); null = follow the library default.
    public string? DefaultPaper { get; set; }
    // Per-notebook default text font/size (null = the library-wide default).
    public string? DefaultFont { get; set; }
    public double? DefaultFontSize { get; set; }
    public List<Section> Sections { get; set; } = new();

    public override string ToString() => Name;
}

/// <summary>One part of a page's recording (CONCEPTS-REF 77): its own file, never joined to another and never opened for
/// writing again once it is finished, and the UTC tick it started at (0: not known).</summary>
public class AudioPart : KeepsUnknownFields
{
    public string File { get; set; } = "";
    public long StartTicks { get; set; }
}

/// <summary>CONCEPTS-REF 77 (OWNER RULING 2026-11-25: "The new recording just resumes from where the old recording ends"): the
/// parts of a page's recording. The one reader and writer of <see cref="NotePage.AudioParts"/>.
///
/// <para><b>Why a list and not one joined file.</b> A press of Record never opens, copies or rewrites audio that is already
/// there, so nothing that happens to the new part (a crash, a full disk, a lost microphone, a session end with two seconds
/// left) can reach the parts before it; the parts may differ in sample rate; and a two-hour lecture costs nothing to
/// continue. One joined file is only made when the user saves the audio somewhere (M4aJoiner), as a copy.</para>
///
/// <para>A part is told apart by its file NAME and its start tick together: a path moves with the library folder, and a name
/// alone can come back in another folder.</para></summary>
public static class PageAudio
{
    private static string NameOf(string? path)
    {
        try { return System.IO.Path.GetFileName(path) ?? ""; } catch { return ""; }
    }

    private static bool Same(AudioPart a, string? file, long startTicks) =>
        a.StartTicks == startTicks && string.Equals(NameOf(a.File), NameOf(file), StringComparison.OrdinalIgnoreCase);

    /// <summary>The page's recording as its parts, first to last; empty when it has none. Changes nothing. What an OLDER build did
    /// to the page is read in: a first part it re-pointed at a moved folder keeps its new path, and a take it recorded OVER the link
    /// (an older build replaces) is one more part, so the parts it no longer named are never lost.</summary>
    public static List<AudioPart> Of(NotePage page)
    {
        var parts = new List<AudioPart>();
        foreach (var p in page.AudioParts ?? new List<AudioPart>())
            if (p != null && !string.IsNullOrWhiteSpace(p.File)) parts.Add(p);
        if (string.IsNullOrWhiteSpace(page.AudioFile)) return parts;
        int at = parts.FindIndex(p => Same(p, page.AudioFile, page.AudioStartTicks));
        if (at < 0) Insert(parts, new AudioPart { File = page.AudioFile!, StartTicks = page.AudioStartTicks });
        else if (parts[at].File != page.AudioFile)
            parts[at] = new AudioPart { File = page.AudioFile!, StartTicks = page.AudioStartTicks, ExtensionData = parts[at].ExtensionData };
        return parts;
    }

    /// <summary>By start tick; a part whose tick is not known goes last.</summary>
    private static void Insert(List<AudioPart> parts, AudioPart part)
    {
        int at = part.StartTicks == 0 ? -1 : parts.FindIndex(p => p.StartTicks > part.StartTicks);
        if (at < 0) parts.Add(part); else parts.Insert(at, part);
    }

    private static void Store(NotePage page, List<AudioPart> parts)
    {
        page.AudioFile = parts[0].File;
        page.AudioStartTicks = parts[0].StartTicks;
        page.AudioParts = parts.Count > 1 ? parts : null;
    }

    /// <summary>The page's recording goes on with <paramref name="file"/>. Only the page changes, never a file.</summary>
    public static void Append(NotePage page, string file, long startTicks)
    {
        var parts = Of(page);
        parts.Add(new AudioPart { File = file, StartTicks = startTicks });
        Store(page, parts);
    }

    /// <summary>Writes back what <see cref="Of"/> reads when an older build changed the link; true when the page changed.</summary>
    public static bool Settle(NotePage page)
    {
        if (page.AudioParts == null) return false;
        var parts = Of(page);
        if (parts.Count == 0) { page.AudioParts = null; return true; }
        bool same = parts.Count > 1 && parts.Count == page.AudioParts.Count && parts.SequenceEqual(page.AudioParts)
                    && page.AudioFile == parts[0].File && page.AudioStartTicks == parts[0].StartTicks;
        if (same) return false;
        Store(page, parts);
        return true;
    }

    /// <summary>A page op from another device (SyncLog). While neither side was continued this is the assignment it always was.
    /// Otherwise the page keeps EVERY part either side knows: two devices that both went on recording, or a device with an older
    /// build that sends no list, never make the other's part disappear from the page. The peer's own parts come through as sent.</summary>
    public static void TakeFromPeer(NotePage page, NotePage peer)
    {
        if (page.AudioParts is not { Count: > 0 } && peer.AudioParts is not { Count: > 0 })
        {
            page.AudioFile = peer.AudioFile; page.AudioStartTicks = peer.AudioStartTicks;
            return;
        }
        var mine = Of(page);
        var parts = Of(peer);
        foreach (var p in mine)
            if (!parts.Any(q => Same(q, p.File, p.StartTicks))) Insert(parts, p);
        if (parts.Count > 0) Store(page, parts);
    }

    /// <summary>Where the part can be read now: its own path, or the same file name in this library's audio folder (the folder
    /// moved, or the part came from another PC). Null when it is in neither, or empty.</summary>
    public static string? Find(AudioPart part, string audioDir)
    {
        if (HasContent(part.File)) return part.File;
        var name = NameOf(part.File);
        if (name.Length == 0) return null;
        try
        {
            var here = System.IO.Path.Combine(audioDir, name);
            return HasContent(here) ? here : null;
        }
        catch { return null; }
    }

    /// <summary>True when <paramref name="file"/> is a part of the page's recording.</summary>
    public static bool Links(NotePage page, string? file) => !string.IsNullOrWhiteSpace(file) &&
        Of(page).Any(p => string.Equals(p.File, file, StringComparison.OrdinalIgnoreCase)
                          || !HasContent(p.File) && string.Equals(NameOf(p.File), NameOf(file), StringComparison.OrdinalIgnoreCase));

    private static bool HasContent(string? path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 0; }
        catch { return false; }
    }
}

/// <summary>Data-safety wave A follow-up, round 4 (OWNER RULINGS 2026-10-29): the durable record of a recording that was
/// KEPT OFF a page. A take whose finish failed or timed out never replaces a recording the page already has; it stays on
/// disk, unlinked and never deleted, and this entry is what lets the next launch say so ONCE. It is written when the take is
/// kept off (never inferred from file names), and <see cref="Announced"/> is written only when true, so a library that has
/// never kept a take off a page is byte-identical to one saved before this field existed.</summary>
public class KeptOffTake : KeepsUnknownFields
{
    /// <summary>The page the take was recorded on.</summary>
    public Guid PageId { get; set; }
    /// <summary>The take's file, as the window knew it (an absolute path into the audio folder it was recorded in).</summary>
    public string File { get; set; } = "";
    /// <summary>True once the user has been told about this take. Written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Announced { get; set; }
}

public class Library : KeepsUnknownFields
{
    public List<Notebook> Notebooks { get; set; } = new();
    public List<string> Folders { get; set; } = new();   // gallery folders (#16)
    public List<PenPreset> Pens { get; set; } = new();
    // One-time seed of the Oil preset, so EXISTING libraries (whose Pens list is
    // already non-empty and therefore skips SeedPens) still get the brush once.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OilPenSeeded { get; set; }
    // ROUND 11 (59.72, the owner's ruling of 2026-10-20): the record that THIS library has had its one-time
    // sweep of the completely empty free text boxes the old bug left behind (LeftoverBoxes.SweepOnce). Absent
    // - false - in every library an older build wrote: the first time a build with the sweep opens it, it
    // sweeps once and writes true. After that no empty box is ever removed. Not a setting (it is not
    // mirrored to settings.json) and not a format version.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EmptyBoxSweepDone { get; set; }
    public string DefaultBackground { get; set; } = "#FAF9F5";
    public GridType DefaultGrid { get; set; } = GridType.None;
    public double DefaultGridSpacing { get; set; } = 32;
    // Library-wide default paper texture (§7.3); null = smooth (today's default).
    public string? DefaultPaper { get; set; }
    public string Theme { get; set; } = "Dark";
    // WHAT DECIDES light/dark (§paper-theme). "Manual" (the default) reproduces
    // today's behaviour exactly: Theme above is the whole story. "Page" derives
    // the effective theme from the ACTIVE PAGE's effective background (its paper
    // ground, or its plain colour) so a Blueprint/Darkprint/dark page puts the
    // whole app into dark mode and a white/Lightweight/Brown page into light.
    // A NEW field defaulted to the OLD mode, so an existing library.json behaves
    // exactly as it does today until the user opts in.
    public string ThemeSource { get; set; } = "Manual";
    // UI language tag ("en-US"/"tr"/"it"); "" follows the Windows UI language.
    public string Language { get; set; } = "";
    public string DefaultFont { get; set; } = "Lora";
    public double DefaultFontSize { get; set; } = 16;
    /// <summary>CONCEPTS-REF 25.5: the colour NEW text boxes are created in.
    /// Null - the default - means "follow the page's ink convention", which is
    /// exactly what a library written before 25 does, so an existing install
    /// behaves identically until the user picks a colour. Deliberately its own
    /// setting rather than the active pen's colour: see 25.5.</summary>
    public string? DefaultTextColor { get; set; }
    public string PenDock { get; set; } = "Bottom";
    // Objects library (UI-SPEC-V3 L). Pack IDS only — never the objects
    // themselves: library.json is already ~50 MB and a pack's contents are code.
    // Starred packs float to the top under a Favorites heading; hidden ones are
    // collapsed out of the library view. Both default empty, so an existing
    // library.json behaves exactly as it does today.
    public List<string> FavoriteObjectPacks { get; set; } = new();
    public List<string> HiddenObjectPacks { get; set; } = new();
    public double NotebookPanelW { get; set; } = 300;
    public double NotebookPanelH { get; set; }
    // Last page the user worked on — restored (and offered as "Continue") at startup.
    public Guid? LastPageId { get; set; }
    // Startup behaviour: launch MAXIMISED, with the notebook picker shown.
    // Maximised and not the fullscreen presenter: 8105f60 made that choice
    // deliberately and relabelled the toggle "Start maximised" to match. Only
    // the field name lagged, and it read as a promise of a fullscreen this has
    // not done since — hence StartMaximised.
    public bool StartMaximised { get; set; } = true;
    /// <summary>The pre-rename key, so a library written before the rename keeps
    /// the user's choice.
    ///
    /// <para>NULLABLE because the default is <c>true</c>: a plain bool cannot tell
    /// "this file predates the rename and said false" from "this key is simply
    /// absent", and reading absence as false would switch the setting off for
    /// everyone at once.</para>
    ///
    /// <para>The getter is always null and null is not written, so the old key
    /// leaves library.json on the first save after the rename and this property
    /// is read-only in practice. Same shape in
    /// <see cref="Quill.Services.LibraryStore.UiHints"/>.</para></summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? StartFullscreen
    {
        get => null;
        set { if (value is bool v) StartMaximised = v; }
    }
    public bool StartOnGallery { get; set; } = true;
    // Accent colour for glows, highlights and buttons (#33).
    public string AccentColor { get; set; } = "#D97757";
    // Touch-screen mode: larger tap targets across the toolbars (#36).
    public bool TouchMode { get; set; }
    // Radial tool dial instead of the linear pen row (#radial). Off by default,
    // so an existing library.json behaves exactly as it does today.
    // Docked top-left and always visible, like Concepts. On by default.
    public bool RadialToolDial { get; set; } = true;
    // One-time migration marker. Libraries saved before the dial was docked
    // carry an explicit "RadialToolDial": false, which overrides the default
    // above - so a changed default alone can never reach an existing user.
    // Cleared once, which switches the dial on; after that the user's own
    // choice is respected forever.
    public bool RadialDialMigrated { get; set; }
    // Which tool palette is on screen: "Wheel" (the radial dial, section 1) or
    // "Bar" (the vertical pen palette, section 2). Settings > Tool Setup >
    // Interface writes it through Services.ToolSurfaceService, which is the only
    // thing that should read it - a string rather than an enum so a value this
    // build does not recognise degrades to the default instead of making the
    // whole library.json undeserializable.
    public string ToolSurface { get; set; } = "Wheel";
    // 10.3 item 10. "Bar" means the ORIGINAL horizontal pen row, which is what
    // the user asked to have back. The section 2 / 9.1 vertical palette
    // (Controls/PenBar.cs) is still in the tree and still wired to the same
    // switch - it is simply one flag further in, so it can never be what a user
    // sees by default. Turning this on with Bar selected brings it back.
    //
    // 17.17 gives the user that switch, in Settings > Tool Setup, through
    // Services.ToolSurfaceService.LegacyBar - which is the INVERSE of this
    // field. The field keeps its name and its sense so that a library.json
    // written by any earlier build still means what it meant.
    //
    // 76.6: Bar is the Concepts bar now, unless the old row is asked for. "false" above was
    // every library's default and nobody's choice, so the choice has a field of its own; the
    // one above is still written for older builds and no longer read.
    public bool ConceptsBarPalette { get; set; }
    public bool OldPenRow { get; set; }

    /// <summary>CONCEPTS-REF 76.9: how the gallery lays a notebook's pages out. An
    /// empty word is the default: by section, in the notebook's own order.</summary>
    public string GalleryGroup { get; set; } = "";
    public string GallerySort { get; set; } = "";
    // 17.17: which of eight docks the radial dial sits at - the four corners and
    // the midpoint of each side. Persisted like the surface choice itself.
    //
    // EMPTY MEANS "the pre-17.17 dock", which is the top-left corner mirrored to
    // the top-right when PenDock is Right. Written only once the user actually
    // drags the dial, so an untouched library keeps the exact placement it had
    // and a user who has never moved the dial still gets it on their pen hand's
    // side. Tolerant of an unrecognised value the same way ToolSurface is: an
    // enum name Quill does not know degrades to that default rather than making
    // the whole library.json undeserializable.
    public string DialAnchor { get; set; } = "";
    // §60: the radial dial's own size, 0.70 to 1.60 of today's (a pinch with two
    // fingers that both start on the dial, or Settings > Tool Setup's slider).
    // ABSENT MEANS 1.0 - the property's initialiser is what an older library.json
    // (which carries no such key) deserialises to, so the dial is exactly the size
    // it was. Services/LibraryStore lists it with the other settings so it also
    // rides settings.json; Controls/DialSize.FromStored reads it back through a
    // clamp, so a hand-edited 0, a negative or 400 can never size the dial.
    public double DialScale { get; set; } = 1.0;
    // §60.21 (dial revamp stage 2, owner decisions 2026-11-02): hold-to-drag
    // switch (on by default), hold duration in milliseconds (default 500, range
    // 200..1200 in 50 ms steps), and normalised [0..1] free coordinates when
    // DialAnchor == "Free" (-1 when docked to one of the eight anchors).
    public bool DialDragEnabled { get; set; } = true;
    public int DialHoldTime { get; set; } = 500;
    public double DialRelX { get; set; } = -1;
    public double DialRelY { get; set; } = -1;
    // Which eight tools occupy the dial's tool slots, as "pen:<guid>",
    // "tool:<tag>", "cmd:<name>" or "" for an empty slot. EMPTY means "use the
    // defaults": the list is only written once the user actually customises the
    // dial, so an untouched library gains nothing at all.
    public List<string> WheelSlots { get; set; } = new();
    // Calculator history, kept across restarts (#47).
    public List<string> CalcHistory { get; set; } = new();
    // User-defined calculator constants, "name=value" (#18-batch3).
    public List<string> CalcConstants { get; set; } = new();
    // Calculator session variables ("name=value"), restored across restarts (#A7).
    public List<string> CalcVars { get; set; } = new();
    // Liquid-glass panel transparency, 0 (solid) … 1 (fully liquid) (#48).
    public double Liquidness { get; set; } = 0.35;
    // Recently used pen/highlight colours (newest first, max 16).
    public List<string> RecentColors { get; set; } = new();
    // Face the system colour picker reopens in: 0 = Copic ring, 1 = HSL, 2 = RGB.
    // Tolerant of the enum NAME as well as the index: a shipped build wrote
    // "Copic" here, and a plain int property makes that file undeserializable -
    // which cost the whole library, because a failed load then fell through to
    // the pre-rename data folder. Never let one field's type change lock a user
    // out of their notes.
    [System.Text.Json.Serialization.JsonConverter(typeof(TolerantIntConverter))]
    public int ColorPickerMode { get; set; }
    // User-curated custom accent colours shown as an extra swatch row in Settings.
    public List<string> CustomColors { get; set; } = new();
    // 11.3 item 25's My Palettes: named strips of up to EIGHT colours each.
    // Empty by default - the reference's "Concepts bright" and "Calm Pastel"
    // are that user's own saved palettes, not stock content, so shipping them
    // would be putting words in a new user's mouth.
    public List<ColorPalette> Palettes { get; set; } = new();
    // How many times each colour has been APPLIED, keyed by "#RRGGBB". Feeds
    // 11.3 item 25's "Most Used Colors" dynamic palette, which RecentColors
    // cannot answer: recency is an order, frequency is a count, and a colour
    // used forty times last week is not recent and is certainly most used.
    public Dictionary<string, int> ColorUses { get; set; } = new();
    // Last-selected eraser mode ("Point"/"Object"), restored on launch.
    public string LastEraserMode { get; set; } = "Object";
    // Last-selected eraser style, restored on launch. HardMask = today's eraser.
    public EraserStyle LastEraserStyle { get; set; } = EraserStyle.HardMask;
    // Eraser radius in canvas units. 0 = derive it from the active pen size,
    // which is exactly what the surface does today. Lives here rather than on a
    // pen preset because there is no eraser preset list: the eraser is one
    // global tool, and its size must survive switching pens and restarting.
    public double EraserSize { get; set; }
    // Glow animation on the glass rims: Off | Breathe | Circulate.
    public string GlowMode { get; set; } = "Breathe";
    // What drives the accent colour: Manual | Pen | Notebook.
    public string AccentFollow { get; set; } = "Manual";
    // Keyboard shortcut preset: Quill | OneNote | Photoshop. Unknown values fall
    // back to Quill so a hand-edited settings file cannot leave the app keyless.
    public string KeyPreset { get; set; } = "Quill";
    // Pure-black dark theme for OLED displays.
    public bool OledBlack { get; set; }
    // Autosave debounce in seconds.
    public double AutosaveSeconds { get; set; } = 1.5;
    // Pen repair, split into its two behaviours (#6-batch4). PenRepair is the
    // legacy combined switch, kept only so old settings migrate on first run.
    public bool PenRepair { get; set; }
    public bool PenRepairDots { get; set; }
    public bool PenRepairBridge { get; set; }
    // Motion blur (#A5): soften the page while it pans/zooms, sharpening as it stops.
    public bool MotionBlur { get; set; }
    // Pen overhaul quality safety valve (CONCEPTS-REF 63; owner decision 2026-11-30):
    // Fast | Normal | High. Stored as a string so an unrecognised value degrades to
    // Normal rather than making library.json undeserializable. Null / "Normal" is
    // omitted on disk so pre-overhaul libraries round-trip byte-for-byte.
    private string? _penQuality;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? PenQuality
    {
        get => _penQuality;
        set => _penQuality = string.IsNullOrWhiteSpace(value) ||
                             string.Equals(value, "Normal", StringComparison.OrdinalIgnoreCase)
            ? null
            : value;
    }
    // One-time seed record for Charcoal and Airbrush presets (CONCEPTS-REF 63),
    // written only when true so untouched pre-overhaul fixtures gain zero bytes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OverhaulPensSeeded { get; set; }
    // One-time seed record for the Marker 1, 2 and 3 presets (CONCEPTS-REF 73), written only when true.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TrialMarkersSeeded { get; set; }
    // show comment pins even when the Comment tool is not active (#A3)
    public bool ShowCommentPins { get; set; }
    // Hold-still shape recognition (the Precision panel's "Recognition" switch,
    // UI-SPEC-V3 I). It has always run unconditionally; defaulting to true keeps
    // an existing library behaving exactly as it does today.
    public bool ShapeRecognition { get; set; } = true;
    // toolbar buttons the user has switched off (#topbar)
    public List<string> HiddenTools { get; set; } = new();
    // Per-command rebinds layered OVER KeyPreset. Empty = pure preset, i.e.
    // exactly today's bindings. See KeyOverride for the resolution rule.
    public List<KeyOverride> KeyOverrides { get; set; } = new();
    // Recently opened pages for the gallery, newest first, capped at
    // RecentPage.MaxRecents. Empty on an existing library, which simply means
    // the Recents row starts empty until the user opens something.
    public List<RecentPage> Recents { get; set; } = new();
    // AI assistant (#25): provider + model + local endpoint. API keys are kept
    // in the Windows Credential Locker, never in this file.
    public string AiProvider { get; set; } = "None";
    public string AiModel { get; set; } = "";
    public string AiEndpoint { get; set; } = "";
    // Last non-maximised window placement, so leaving fullscreen/maximise
    // returns to the size the user actually had. 0 width = never saved.
    public double WinX { get; set; }
    public double WinY { get; set; }
    public double WinW { get; set; }
    public double WinH { get; set; }
    public bool WinMaximized { get; set; } = true;

    // ---- Settings > Workspace > Measurements (CONCEPTS-REF 3.1, V3 C) ------
    // The measurement SYSTEM the panel's Units row is showing, and the unit
    // picked inside it. MeasureUnit is the unit's abbreviation ("mm", "ft", ...)
    // or "" for the COMBINED option (the first circle: "m/cm/mm"), which is why
    // it is a string and not the PageSizeUnit enum - the combined option is not
    // one of the enum's members and never can be.
    // The page background colour behind the Custom Color swatch. Section 9.5:
    // the first press APPLIES this, a second press (while it is already the
    // selected colour) opens the wheel to edit it. Empty = never set, which
    // is the one case where the first press opens the wheel.
    public string CustomPageColor { get; set; } = "";
    public string MeasureSystem { get; set; } = "Digital";      // Digital|Metric|Imperial
    public string MeasureUnit { get; set; } = "";               // "" = the combined option
    public string MeasureFormat { get; set; } = "Abbreviated";  // Full|Abbreviated
    public string MeasurePrecision { get; set; } = "Rounded";   // Rounded|Tenths

    // ---- panel type scale (CONCEPTS-REF 10.5 item 22) ---------------------
    // "Panel font is too big. Reduce it, and add a developer setting that allows
    // changing the font of specific pages." One multiplier over the whole of
    // section 3.1's type scale, so the reference's RATIOS between a heading, a
    // sub-heading and a caption survive the shrink; plus a per-page override
    // list, "Workspace=0.8", for the developer setting proper.
    public double PanelFontScale { get; set; } = 0.85;
    public List<string> PanelFontOverrides { get; set; } = new();
    public bool ShowStrokeLength { get; set; }
    public bool ShowSelectionScale { get; set; }

    // ---- Settings > Interaction (CONCEPTS-REF 3.3, V3 C) -------------------
    // The whole keyboard layout, on or off. Defaulted TRUE so an existing
    // library.json keeps every shortcut it has today.
    public bool KeyboardShortcuts { get; set; } = true;
    // What a finger does: DoNothing | UseActiveTool | PenCanvas | Select |
    // Nudge | Slice | Zoom | Rotate. A string rather than an enum for the same
    // reason ToolSurface is: an unrecognised value must degrade to the default
    // rather than make the whole library undeserializable.
    public string FingerAction { get; set; } = "UseActiveTool";
    // Gesture bindings as "gesture=command" (the CalcConstants idiom), e.g.
    // "TwoFingerTap=Undo". Empty = every gesture unassigned.
    public List<string> GestureBindings { get; set; } = new();
    /// <summary>Round 4 (owner rulings 2026-10-29): recordings kept off a page whose finish failed (see <see cref="KeptOffTake"/>).
    /// NULL until the first one, and null is not written, so an untouched library gains nothing at all.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<KeptOffTake>? KeptOffTakes { get; set; }
}

// ===========================================================================
// PAGE SIZE (#pagesize)
// The preset TABLE lives in code, never in library.json: a page stores only
// its preset key (plus custom dimensions when the key is Custom), so adding or
// correcting a preset later fixes every page at once and costs no file size.
// ===========================================================================
/// <summary>Measurement units (UI-SPEC-V3 C / K.23). APPENDED ONLY, exactly like
/// <see cref="GridType"/> and <see cref="PageSizePreset"/>: these serialise as
/// integers, so Pixels/Millimeters/Inches must keep indices 0/1/2 forever and
/// everything new goes on the end. Grouped Digital / Metric / Imperial, which is
/// how the picker rows them up.</summary>
public enum PageSizeUnit
{
    Pixels, Millimeters, Inches,      // 0,1,2 — the original three, never move
    Points,                           // digital: 1 pt = 1/72 in
    Centimeters, Meters, Kilometers,  // metric
    Feet, Yards, Miles,               // imperial
}

// Appended-only, like GridType: these serialise as integers. Infinite stays 0
// (the default), Custom is the escape hatch; new presets are only ever appended.
public enum PageSizePreset
{
    Infinite,                                            // default: today's unbounded canvas
    A0, A1, A2, A3, A4, A5, A6, A7,                      // ISO 216 A series (§7.2)
    HalfLetter, Letter, Legal, Tabloid, Executive,       // US / office
    AnsiC, AnsiD, AnsiE, ArchC, ArchD, ArchE,            // large format (ANSI / ARCH)
    BusinessCardUS, BusinessCardEU,                      // cards …
    IndexCard3x5, IndexCard4x6, IndexCard5x8, PostcardA6, PlayingCard,
    InstagramSquare, InstagramPortrait, InstagramStory,  // social media (pixel-native)
    FacebookPost, FacebookCover, TwitterPost, LinkedInPost, YouTubeThumbnail, PinterestPin,
    Screen720p, Screen1080p, Screen1440p, Screen4K,      // screen resolutions (pixel-native)
    Custom                                               // use PageWidth/PageHeight/PageUnit
}

/// <summary>One row of the static preset table. Portrait orientation by
/// convention; NotePage.PageLandscape swaps the two at resolve time.</summary>
public sealed record PageSizeDef(PageSizePreset Preset, string Name, double Width, double Height, PageSizeUnit Unit);

public static class PageSizes
{
    // Order here is the order the picker shows. Infinite and Custom are in the
    // table so the picker can be built from one list, but both resolve specially.
    public static readonly PageSizeDef[] Table =
    {
        new(PageSizePreset.Infinite,          "Infinite",            0,     0,     PageSizeUnit.Pixels),
        // ISO 216 A series — stored portrait, millimetres.
        new(PageSizePreset.A0,                "A0",                  841,   1189,  PageSizeUnit.Millimeters),
        new(PageSizePreset.A1,                "A1",                  594,   841,   PageSizeUnit.Millimeters),
        new(PageSizePreset.A2,                "A2",                  420,   594,   PageSizeUnit.Millimeters),
        new(PageSizePreset.A3,                "A3",                  297,   420,   PageSizeUnit.Millimeters),
        new(PageSizePreset.A4,                "A4",                  210,   297,   PageSizeUnit.Millimeters),
        new(PageSizePreset.A5,                "A5",                  148,   210,   PageSizeUnit.Millimeters),
        new(PageSizePreset.A6,                "A6",                  105,   148,   PageSizeUnit.Millimeters),
        new(PageSizePreset.A7,                "A7",                  74,    105,   PageSizeUnit.Millimeters),
        // US / office — inches.
        new(PageSizePreset.HalfLetter,        "Half Letter",         5.5,   8.5,   PageSizeUnit.Inches),
        new(PageSizePreset.Letter,            "US Letter",           8.5,   11,    PageSizeUnit.Inches),
        new(PageSizePreset.Legal,             "US Legal",            8.5,   14,    PageSizeUnit.Inches),
        new(PageSizePreset.Tabloid,           "Tabloid / Ledger",    11,    17,    PageSizeUnit.Inches),
        new(PageSizePreset.Executive,         "Executive",           7.25,  10.5,  PageSizeUnit.Inches),
        // Large format — inches.
        new(PageSizePreset.AnsiC,             "ANSI C",              17,    22,    PageSizeUnit.Inches),
        new(PageSizePreset.AnsiD,             "ANSI D",              22,    34,    PageSizeUnit.Inches),
        new(PageSizePreset.AnsiE,             "ANSI E",              34,    44,    PageSizeUnit.Inches),
        new(PageSizePreset.ArchC,             "Arch C",              18,    24,    PageSizeUnit.Inches),
        new(PageSizePreset.ArchD,             "Arch D",              24,    36,    PageSizeUnit.Inches),
        new(PageSizePreset.ArchE,             "Arch E",              36,    48,    PageSizeUnit.Inches),
        // Cards — as authored (orientation per §7.2, PageLandscape can still swap).
        new(PageSizePreset.BusinessCardUS,    "Business card (US)",  3.5,   2,     PageSizeUnit.Inches),
        new(PageSizePreset.BusinessCardEU,    "Business card (EU)",  85,    55,    PageSizeUnit.Millimeters),
        new(PageSizePreset.IndexCard3x5,      "Index card 3x5",      3,     5,     PageSizeUnit.Inches),
        new(PageSizePreset.IndexCard4x6,      "Index card 4x6",      4,     6,     PageSizeUnit.Inches),
        new(PageSizePreset.IndexCard5x8,      "Index card 5x8",      5,     8,     PageSizeUnit.Inches),
        new(PageSizePreset.PostcardA6,        "Postcard (A6)",       148,   105,   PageSizeUnit.Millimeters),
        new(PageSizePreset.PlayingCard,       "Playing card",        2.5,   3.5,   PageSizeUnit.Inches),
        // Social media — pixel-native (UnitsPerInch ignored).
        new(PageSizePreset.InstagramSquare,   "Instagram square",    1080,  1080,  PageSizeUnit.Pixels),
        new(PageSizePreset.InstagramPortrait, "Instagram portrait",  1080,  1350,  PageSizeUnit.Pixels),
        new(PageSizePreset.InstagramStory,    "Instagram story",     1080,  1920,  PageSizeUnit.Pixels),
        new(PageSizePreset.FacebookPost,      "Facebook post",       1200,  630,   PageSizeUnit.Pixels),
        new(PageSizePreset.FacebookCover,     "Facebook cover",      1640,  624,   PageSizeUnit.Pixels),
        new(PageSizePreset.TwitterPost,       "X (Twitter) post",    1600,  900,   PageSizeUnit.Pixels),
        new(PageSizePreset.LinkedInPost,      "LinkedIn post",       1200,  627,   PageSizeUnit.Pixels),
        new(PageSizePreset.YouTubeThumbnail,  "YouTube thumbnail",   1280,  720,   PageSizeUnit.Pixels),
        new(PageSizePreset.PinterestPin,      "Pinterest pin",       1000,  1500,  PageSizeUnit.Pixels),
        // Screen resolutions — pixel-native.
        new(PageSizePreset.Screen720p,        "Screen 720p",         1280,  720,   PageSizeUnit.Pixels),
        new(PageSizePreset.Screen1080p,       "Screen 1080p",        1920,  1080,  PageSizeUnit.Pixels),
        new(PageSizePreset.Screen1440p,       "Screen 1440p",        2560,  1440,  PageSizeUnit.Pixels),
        new(PageSizePreset.Screen4K,          "Screen 4K",           3840,  2160,  PageSizeUnit.Pixels),
        new(PageSizePreset.Custom,            "Custom",              0,     0,     PageSizeUnit.Pixels),
    };

    public static PageSizeDef? Find(PageSizePreset p)
    {
        foreach (var d in Table) if (d.Preset == p) return d;
        return null;
    }

    // Converts a unit-tagged value to WORLD units (1 world unit = 1 DIP = 1/96
    // inch at zoom 1). Pixels pass through; mm/inch scale by units-per-inch.
    public static double ToWorld(double value, PageSizeUnit unit, double upi) => unit switch
    {
        PageSizeUnit.Inches => value * upi,
        PageSizeUnit.Millimeters => value / 25.4 * upi,
        // ---- appended units (K.23). All of them route through inches, so the
        // drawing scale (units-per-inch) stays the single source of truth for
        // "how big is this really".
        PageSizeUnit.Points => value / 72.0 * upi,
        PageSizeUnit.Centimeters => value / 2.54 * upi,
        PageSizeUnit.Meters => value * 100 / 2.54 * upi,
        PageSizeUnit.Kilometers => value * 100_000 / 2.54 * upi,
        PageSizeUnit.Feet => value * 12 * upi,
        PageSizeUnit.Yards => value * 36 * upi,
        PageSizeUnit.Miles => value * 63_360 * upi,
        _ => value
    };

    /// <summary>The short form the circular unit swatches show. Kept beside the
    /// conversion so a new unit cannot be added without a label.</summary>
    public static string Abbrev(PageSizeUnit u) => u switch
    {
        PageSizeUnit.Pixels => "px",
        PageSizeUnit.Points => "pt",
        PageSizeUnit.Millimeters => "mm",
        PageSizeUnit.Centimeters => "cm",
        PageSizeUnit.Meters => "m",
        PageSizeUnit.Kilometers => "km",
        PageSizeUnit.Inches => "in",
        PageSizeUnit.Feet => "ft",
        PageSizeUnit.Yards => "yd",
        PageSizeUnit.Miles => "mi",
        _ => u.ToString(),
    };

    /// <summary>Long name, for the swatch caption and its tooltip.</summary>
    public static string UnitName(PageSizeUnit u) => u switch
    {
        PageSizeUnit.Pixels => "Pixels",
        PageSizeUnit.Points => "Points",
        PageSizeUnit.Millimeters => "Millimetres",
        PageSizeUnit.Centimeters => "Centimetres",
        PageSizeUnit.Meters => "Metres",
        PageSizeUnit.Kilometers => "Kilometres",
        PageSizeUnit.Inches => "Inches",
        PageSizeUnit.Feet => "Feet",
        PageSizeUnit.Yards => "Yards",
        PageSizeUnit.Miles => "Miles",
        _ => u.ToString(),
    };

    /// <summary>The picker's three groups, in the spec's order.</summary>
    public static readonly (string Group, PageSizeUnit[] Units)[] UnitGroups =
    {
        ("Digital",  new[] { PageSizeUnit.Pixels, PageSizeUnit.Points }),
        ("Metric",   new[] { PageSizeUnit.Millimeters, PageSizeUnit.Centimeters, PageSizeUnit.Meters, PageSizeUnit.Kilometers }),
        ("Imperial", new[] { PageSizeUnit.Inches, PageSizeUnit.Feet, PageSizeUnit.Yards, PageSizeUnit.Miles }),
    };

    /// <summary>Resolves a page's size to WORLD units. Returns false for
    /// Infinite (and for a Custom page with no dimensions yet), which is the
    /// signal to keep drawing the unbounded canvas exactly as today.</summary>
    public static bool TryResolve(NotePage page, out double w, out double h)
    {
        w = h = 0;
        double upi = page.UnitsPerInch > 0 ? page.UnitsPerInch : 96;
        if (page.PageSize == PageSizePreset.Infinite) return false;
        if (page.PageSize == PageSizePreset.Custom)
        {
            if (page.PageWidth <= 0 || page.PageHeight <= 0) return false;
            w = ToWorld(page.PageWidth, page.PageUnit, upi);
            h = ToWorld(page.PageHeight, page.PageUnit, upi);
        }
        else
        {
            var d = Find(page.PageSize);
            if (d == null || d.Width <= 0 || d.Height <= 0) return false;
            w = ToWorld(d.Width, d.Unit, upi);
            h = ToWorld(d.Height, d.Unit, upi);
        }
        if (page.PageLandscape) (w, h) = (h, w);
        return true;
    }

    /// <summary>The page's artboard (§7.1), or null for an Infinite page. This is
    /// the world-unit rectangle the preset resolves to; it is computed, never
    /// stored separately, so the persisted state stays "preset key + custom dims".</summary>
    public static Artboard? ResolveArtboard(NotePage page)
        => TryResolve(page, out double w, out double h) ? new Artboard(w, h) : null;

    // ---- the gate every typed or stored page dimension passes through --------
    // Hotfix (cloud data-safety audit, finding 1): the Artboard boxes show "∞"
    // on an infinite page, and double.TryParse("∞") is TRUE under ICU (it is the
    // culture's PositiveInfinitySymbol), so one click into a box and out again
    // stored +Infinity in PageWidth. System.Text.Json refuses to write Infinity,
    // and the save that caught the exception said nothing - every later save
    // failed the same way. The rule is therefore stated once, here, and every
    // door (the box parse, SetPageSize, the legacy NumberBoxes, the store's
    // repair of an already-poisoned library) uses it.

    /// <summary>The largest custom page width or height the app will store, in the
    /// page's OWN unit (so 1,000,000 px, or 1,000,000 mm = 1 km). Far past anything
    /// drawable, close enough to keep every conversion to world units finite.</summary>
    public const double MaxDimension = 1_000_000;

    /// <summary>A dimension the user may TYPE: finite, above zero, and within
    /// <see cref="MaxDimension"/>. NaN and both infinities fail every comparison
    /// or the finite test, so none of them can pass.</summary>
    public static bool IsValidDimension(double v) => double.IsFinite(v) && v > 0 && v <= MaxDimension;

    /// <summary>A dimension the MODEL may hold: a valid one, or 0 (the model's own
    /// "unset", which is what an Infinite or untouched Custom page stores).</summary>
    public static bool IsStorableDimension(double v) => double.IsFinite(v) && v >= 0 && v <= MaxDimension;

    /// <summary>Reads one Artboard box. Returns false - meaning "no change" - for
    /// empty text, the infinite sign the boxes show on an infinite page, "NaN",
    /// anything non-numeric, zero, negatives and values over
    /// <see cref="MaxDimension"/>. Parsed explicitly: <see cref="System.Globalization.NumberStyles.Float"/>
    /// (sign, decimal point, exponent; no thousands separators, no currency) in
    /// the CURRENT culture, because that is the culture the box's own text was
    /// formatted in (DimBox uses ToString), so a "12,5" shown is a "12,5" read.</summary>
    public static bool TryParseDimension(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float,
                             System.Globalization.CultureInfo.CurrentCulture, out double v)) return false;
        if (!IsValidDimension(v)) return false;
        value = v;
        return true;
    }

    /// <summary>Applies a page-size choice to a page, or refuses it whole. A
    /// Custom size whose width or height is not storable changes NOTHING (not the
    /// preset, not the unit), so a bad value can never be half-applied. Presets
    /// other than Custom ignore <paramref name="w"/>/<paramref name="h"/>, as
    /// before. Returns whether it was applied.</summary>
    public static bool TryApply(NotePage page, PageSizePreset preset, double w, double h, PageSizeUnit unit)
    {
        if (preset == PageSizePreset.Custom)
        {
            if (!IsStorableDimension(w) || !IsStorableDimension(h)) return false;
            page.PageWidth = w;
            page.PageHeight = h;
        }
        page.PageSize = preset;
        page.PageUnit = unit;
        page.InvalidateSaveCache();
        return true;
    }

    // ASCII on purpose: under ICU, double.ToString spells infinity with the
    // infinity sign (and NaN with a localised word), which is what a log line
    // reader would have to grep for.
    private static string Ascii(double v) =>
        double.IsNaN(v) ? "NaN" :
        double.IsPositiveInfinity(v) ? "Infinity" :
        double.IsNegativeInfinity(v) ? "-Infinity" :
        v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Puts an unusable page size back to something the page can keep:
    /// a NON-FINITE width/height (or a Custom one that overflows to a non-finite
    /// size when converted to world units) is zeroed, and a CUSTOM page that
    /// carried it goes back to Infinite - a preset page keeps its preset, its
    /// custom dimensions were never read. A non-finite UnitsPerInch goes back to 96.
    /// A FINITE size is never touched, however large: the old build accepted any
    /// width above zero and saved it, and it serialises fine, so a page the owner
    /// already has must load and save unchanged. <see cref="MaxDimension"/> is a limit
    /// on NEW input only (<see cref="TryParseDimension"/>, <see cref="TryApply"/>).
    /// Returns what was changed, or null when the page was fine.</summary>
    public static string? Repair(NotePage page)
    {
        string? what = null;
        if (!double.IsFinite(page.UnitsPerInch))
        {
            what = $"UnitsPerInch {Ascii(page.UnitsPerInch)} -> 96";
            page.UnitsPerInch = 96;
        }
        bool bad = !double.IsFinite(page.PageWidth) || !double.IsFinite(page.PageHeight);
        if (!bad && page.PageSize == PageSizePreset.Custom && page.PageWidth > 0 && page.PageHeight > 0)
        {
            double upi = page.UnitsPerInch > 0 ? page.UnitsPerInch : 96;
            bad = !double.IsFinite(ToWorld(page.PageWidth, page.PageUnit, upi)) ||
                  !double.IsFinite(ToWorld(page.PageHeight, page.PageUnit, upi));
        }
        if (bad)
        {
            string d = $"PageWidth {Ascii(page.PageWidth)} / PageHeight {Ascii(page.PageHeight)} -> 0 / 0" +
                       (page.PageSize == PageSizePreset.Custom ? ", page set back to Infinite" : "");
            what = what == null ? d : what + "; " + d;
            page.PageWidth = 0;
            page.PageHeight = 0;
            if (page.PageSize == PageSizePreset.Custom) page.PageSize = PageSizePreset.Infinite;
        }
        return what;
    }
}

/// <summary>The optional drawn rectangle a non-Infinite page carries (§7.1): the
/// export clip and the "fit" anchor. Dimensions are WORLD units (1 unit = 1 DIP).
/// Resolved from the preset table by PageSizes.ResolveArtboard; a page persists
/// only its preset key + custom dimensions, never this resolved size.</summary>
public sealed record Artboard(double W, double H);

// ===========================================================================
// PERSPECTIVE GRIDS (§7.4)
// A per-page overlay, NOT a GridType, so it coexists with any grid kind.
// Persisted only once a perspective grid is actually placed. Coordinates are
// CANVAS coordinates (the space strokes live in), so the guides stay glued to
// the drawing when the view pans or zooms. The vanishing-point count encodes
// the kind: 1 VP = 1-point, 2 = 2-point (both on the horizon), 3 = 3-point
// (the third, VPZ, sits off the horizon).
// ===========================================================================

// A canvas-space point. A plain serializable {X,Y} pair rather than the WinRT
// Windows.Foundation.Point, so this model file stays free of UI types.
public struct CanvasPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public CanvasPoint() { }
    public CanvasPoint(double x, double y) { X = x; Y = y; }
}

/// <summary>
/// CONCEPTS-REF 14.5's reference frame: a rectangle of WORLD space, the viewport
/// as it stood the first time a page was drawn.
///
/// <para>Deliberately screen-dependent. 14.5 is explicit that "the same preset on
/// a laptop and on a large monitor produces points at different canvas
/// coordinates, because a quarter of one frame is not a quarter of the other" -
/// so this is captured once per page, on the machine the page was created on,
/// and then travels with the page.</para>
/// </summary>
public class ViewFrame : KeepsUnknownFields
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }

    public ViewFrame() { }
    public ViewFrame(double x, double y, double w, double h) { X = x; Y = y; W = w; H = h; }

    /// <summary>A frame is only usable if it has area; a zero one is a capture
    /// that happened before the surface had been laid out.</summary>
    public bool IsUsable => W > 1 && H > 1;
}

public class PerspectiveDef : KeepsUnknownFields
{
    // Canvas Y of the horizon line; the 1- and 2-point vanishing points sit on it.
    public double HorizonY { get; set; }
    // Vanishing points, 1–3. Order is [VP] / [VPL, VPR] / [VPL, VPR, VPZ].
    public List<CanvasPoint> Vps { get; set; } = new();
    // Rays cast per vanishing point for the guide fan. Higher = denser.
    public int RayCount { get; set; } = 24;
    // CONCEPTS-REF 12.9: the horizon's tilt in degrees. Stored rather than
    // derived from the points, because the relationship runs the other way -
    // the points are CONSTRAINED to this line and slide along it, and only the
    // rotation grip on the cone circle's rim changes the angle. 0 = level, so
    // every page written before 12.9 reads back exactly as it drew.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double HorizonAngle { get; set; }
}

// ===========================================================================
// TRASH BIN (#trash)
// Deliberately NOT part of Library: a deleted notebook carries all of its
// strokes, and library.json is already 53 MB — folding deleted content back
// into it would grow the file that is rewritten on every 1.5 s autosave.
// The bin is its own document (trash.json, alongside library.json) so it is
// written only when something is actually deleted or restored.
// ===========================================================================
public enum TrashItemKind { Notebook, Section, Page }

public class TrashEntry : KeepsUnknownFields
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TrashItemKind Kind { get; set; } = TrashItemKind.Page;
    // Cached display name, so the bin lists without deserialising the payload.
    public string Name { get; set; } = "";
    public long DeletedTicks { get; set; } = DateTime.UtcNow.Ticks;
    // Original location. Notebook: both null. Section: ParentNotebookId set.
    // Page: both set. Restore falls back to the end of the list if the parent
    // is gone or the index no longer fits.
    public Guid? ParentNotebookId { get; set; }
    public Guid? ParentSectionId { get; set; }
    public int OriginalIndex { get; set; }
    // Exactly one of these is non-null, matching Kind.
    public Notebook? Notebook { get; set; }
    public Section? Section { get; set; }
    public NotePage? Page { get; set; }
}

public class TrashBin : KeepsUnknownFields
{
    // Newest first.
    public List<TrashEntry> Items { get; set; } = new();
    // Entries older than this are purged on load. 0 = keep until MaxItems evicts.
    public int RetentionDays { get; set; } = 30;
    // Hard cap so a bin left alone cannot grow without bound.
    public const int MaxItems = 200;
}

// ===========================================================================
// RECENTLY OPENED (#recents)
// Small enough to live in Library: at MaxRecents entries this is a few KB.
// Names are cached so the gallery can render the row without walking the tree.
// ===========================================================================
public class RecentPage : KeepsUnknownFields
{
    public Guid PageId { get; set; }
    public Guid SectionId { get; set; }
    public Guid NotebookId { get; set; }
    public string PageName { get; set; } = "";
    public string NotebookName { get; set; } = "";
    public long OpenedTicks { get; set; } = DateTime.UtcNow.Ticks;

    public const int MaxRecents = 20;
}

// ===========================================================================
// CUSTOM SHORTCUTS (#keys)
// Library.KeyPreset stays the BASE layout; these are layered over it by
// command id. An empty override list therefore reproduces today's bindings
// exactly. Key and Mods are strings, not WinUI enums, both to keep this file
// free of UI types and so a hand-edited settings file with a typo degrades to
// "unrecognised, fall back to the preset" instead of failing to deserialise.
// ===========================================================================
public class KeyOverride : KeepsUnknownFields
{
    // Command id from the preset table ("Undo", "ToolPen", ...).
    public string CommandId { get; set; } = "";
    // VirtualKey name, e.g. "F", "F11", "Delete". Ignored when Disabled.
    public string Key { get; set; } = "";
    // "+"-separated modifiers, e.g. "Control", "Control+Shift". "" = none.
    public string Mods { get; set; } = "";
    // true = the command is explicitly unbound (distinct from "no override").
    public bool Disabled { get; set; }
}

/// <summary>Reads an int that may have been written as a number OR as an enum
/// name (or any string). Unrecognised text reads as 0 rather than throwing, so
/// a single renamed value can never make the library fail to load.</summary>
public sealed class TolerantIntConverter : System.Text.Json.Serialization.JsonConverter<int>
{
    public override int Read(ref System.Text.Json.Utf8JsonReader reader, System.Type t,
                             System.Text.Json.JsonSerializerOptions o)
    {
        if (reader.TokenType == System.Text.Json.JsonTokenType.Number)
            return reader.TryGetInt32(out int n) ? n : 0;
        if (reader.TokenType == System.Text.Json.JsonTokenType.String)
        {
            string? v = reader.GetString();
            if (string.IsNullOrEmpty(v)) return 0;
            if (int.TryParse(v, out int parsed)) return parsed;
            // enum names, matched case-insensitively against the picker faces
            return v.ToLowerInvariant() switch
            {
                "copic" => 0,
                "hsl" => 1,
                "rgb" => 2,
                _ => 0
            };
        }
        reader.Skip();
        return 0;
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, int value,
                               System.Text.Json.JsonSerializerOptions o)
        => writer.WriteNumberValue(value);
}
