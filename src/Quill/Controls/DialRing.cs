using System;
using Quill.Services;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// §60: THE DIAL'S COLOURS - the pure half, with no WinUI and no Win2D in it, so
/// that <c>tools/DialProof</c> can link this file and measure the very colours
/// and the very pixels <see cref="ToolWheel"/> paints with.
///
/// <para><b>DIAL REVAMP, STAGE 1 (owner's test of 2026-11-01, rulings 2026-11-01 and
/// 2026-11-02, CONCEPTS-REF 60.18) SUPERSEDES THE 2026-10-29 OPAQUE DISCS (U1) AND
/// THE PEN-OUTLINE-ON-THE-DIAL RULE.</b> There is no disc, no circle, no plate under
/// any pen or tool, and no shell-keyed ring: the WHOLE dial - ring and centre - is
/// ONE face in the page's EXACT colour (<see cref="Face"/>, byte for byte, on every
/// paper: a totally black page gives a totally black dial, never a lifted grey),
/// carrying the page's fine still grain where there is one to carry. Pens and tools
/// stand BY THEMSELVES on it. Nothing here reads the app theme: the theme colours the
/// top bar only, and the dial always follows the page.</para>
///
/// <para><b>Selecting lights a slot up; it does not pop out.</b> The selected slice
/// fills with the selected PEN's own colour (<see cref="LightUp"/>), and that pen's
/// preview is drawn in black or white, whichever contrasts more with that colour
/// (<see cref="BestInk"/>). A tool with no colour of its own (eraser, lasso, text,
/// the commands) lights up in <see cref="ToolLight"/>, a step of the page's own ink
/// (owner ruling 2026-11-02).</para>
///
/// <para><b>A pen is shown as its preview, in its own exact colour.</b> A pen that
/// all but matches the page (<see cref="EdgeBelow"/>) used to vanish on purpose; since
/// 2026-12-25 it gets a faint edge in the page's ink (<see cref="PreviewEdge"/>), so
/// that the slot reads as filled while the colour still reads as black or white. Every
/// other pen has no outline. Concepts lets such a pen vanish: one switch,
/// <see cref="EdgeOn"/>, goes back to that.</para>
///
/// <para><b>The grain, and the one measure it is stated in.</b> Contrast is a
/// property of lightness, so it is stated in L*: the grain's PEAK-TO-PEAK SPREAD is
/// <see cref="GrainSpread"/> = 4.0 L* (4% of the 0..100 scale), a standard deviation
/// of 4 / sqrt(12) = 1.15 L* for the uniform noise used. It is ONE colour: a single
/// ink laid over the page colour at a per-pixel alpha from 0 to the peak
/// <see cref="GrainPeakAlpha"/>. The grain is a bitmap over the face and never
/// under it, so the face itself is always the page's exact colour; a ground darker
/// than <see cref="GrainFlatBelow"/> L* (black, and the near-blacks the eye reads as
/// black) takes NO grain at all, so that a black page is black in every pixel.</para>
///
/// <para><b>Why the grain is a bitmap, and why this bitmap.</b> XAML has no tiling
/// brush, and an <c>ImageBrush</c> would map the bitmap to the ellipse's bounding
/// box and need pre-scaling against the dial's render transform. So the grain is ONE
/// <c>Image</c>, the dial's own size, drawn above the face and below everything that
/// stands on it, whose pixels carry the dial's circle (anti-aliased, so no mask is
/// needed) and the grain's alpha. It is baked ONCE per (page colour, size) at ONE
/// TEXEL PER PHYSICAL PIXEL - and only once the display's rasterization scale is
/// known (the first bake used to run before it was, at one texel per DIP stretched
/// 2x: the soft grain the screen run found at launch, D2).</para>
/// </summary>
public static class DialRing
{
    /// <summary>The grain's peak-to-peak spread, in L*. "About 4% contrast"; L*
    /// runs 0..100, so 4% of it is 4.0.</summary>
    public const double GrainSpread = 4.0;

    /// <summary>A ground whose L* is under this takes no grain: the dial is then the
    /// page's exact colour in every pixel. 5 L* is where the eye stops telling a
    /// ground from black (#0F0E10 is 4.1 L*, as DialProof measures it; #000000 is
    /// 0). An orchestrator default the owner may overrule (stage 1 fix round).</summary>
    public const double GrainFlatBelow = 5.0;

    /// <summary>The least L* the ring's hover wash must lift or sink it. Main's own
    /// wash (26/255 of the ink) is the start of the search and stays wherever it
    /// already clears this.</summary>
    public const double HoverFloor = 4.5;
    public const byte HoverAlpha0 = 26;

    /// <summary>The hairline round the tool-options strip under the dial: the page's
    /// ink at the least alpha, from <see cref="EdgeAlpha0"/>, that stands
    /// <see cref="EdgeFloor"/> L* off the face.</summary>
    public const byte EdgeAlpha0 = 92;
    public const double EdgeFloor = 22.0;

    /// <summary>Text on the dial (the size labels, the centre's readouts): WCAG's
    /// body-text floor, held at BOTH ends of the grain.</summary>
    public const double TextFloor = 4.5;

    /// <summary>A glyph on the dial: WCAG's non-text floor, held at both ends of the
    /// grain.</summary>
    public const double GlyphFloor = 3.0;

    // ---------------------------------------------------------------------
    // §76 (owner, 2026-12-24: "I want the style of quill to be exactly as concepts";
    // 2026-12-25: "take all necessary steps to achieve a ui like concepts"). This
    // replaces the plain page-coloured centre and the slice that lights up in place
    // (rulings D2 and D7 of 2026-11-01). Every number is measured on Concepts 7.
    // ---------------------------------------------------------------------

    /// <summary>The centre disc: black or white ink over the page at 38/255. Concepts
    /// paints 38 on a black page and 217 on a white one. The ring's hairlines are the
    /// same tone.</summary>
    public const byte HubAlpha = 38;

    /// <summary>A ground this light or lighter puts a soft shade round the raised
    /// slice: a white slice on a white page has nothing else to show its edge.</summary>
    public const double ShadeFrom = 50.0;

    /// <summary>Concepts' dial is flat, so the page's tooth is not laid over it. The
    /// bake below is kept behind this one switch.</summary>
    public static readonly bool GrainOn = false;

    /// <summary>The colour of the centre disc, opaque: a step off the page towards
    /// whichever of black and white contrasts more with it. On a middling page that
    /// step can take the page's own ink under <see cref="TextFloor"/>; the disc then
    /// steps the other way, so the ring and the centre keep one ink.</summary>
    public static Color Hub(Color ground)
    {
        var back = Face(ground);
        var toward = BestInk(back);
        var hub = PageTheme.Over(PageTheme.WithAlpha(toward, HubAlpha), back);
        if (PagePlate.Contrast(PageInk(ground), hub) >= TextFloor) return hub;
        var other = PageTheme.Over(PageTheme.WithAlpha(toward == White ? Black : White, HubAlpha), back);
        return PagePlate.Contrast(PageInk(ground), other) >= TextFloor ? other : hub;
    }

    /// <summary>Text and glyphs on the centre disc and on the slider card: the page's
    /// ink held to <see cref="TextFloor"/> on that disc.</summary>
    public static Color HubInk(Color ground) => PageTheme.LegibleOn(PageInk(ground), TextFloor, Hub(ground));

    /// <summary>Whether the raised slice carries a soft shade on this page.</summary>
    public static bool Shaded(Color ground) => PageTheme.Lightness(Face(ground)) >= ShadeFrom;

    /// <summary>Undo / redo in the ring when that action is not available: the
    /// same icon at this opacity. Literal 0.35 (it was 30% inside the disc).</summary>
    public const double UnavailableOpacity = 0.35;

    // ---------------------------------------------------------------------
    // Ring layout: 10 equal 36-degree segments (8 tool slots + Undo + Redo)
    // Owner ruling 2026-11-25 (supersedes 2026-11-02 outer-rim satellites)
    // ---------------------------------------------------------------------

    /// <summary>Total equal segments around the ring (36 degrees each).</summary>
    public const int Segments = 10;

    /// <summary>Customisable tool slots in the ring (the other two segments are Undo and Redo).</summary>
    public const int ToolSlots = 8;

    /// <summary>Angular width of one ring segment, in degrees (36.0).</summary>
    public const double SegmentSpan = 360.0 / Segments;

    /// <summary>Compass bearing (0 at twelve o'clock, clockwise) of segment 0's midline (324 degrees:
    /// edges 306..342 bearing = 108..144 horizon). Every segment edge falls at bearing 270 + 36k,
    /// which is 180 +/- 36k in horizon degrees (0 at 3 o'clock, 180 at 9 o'clock).</summary>
    public const double Sector0 = 324.0;

    /// <summary>Compass bearing where segment 0 starts clockwise (306 degrees = 144 horizon).</summary>
    public const double Segment0Start = Sector0 - SegmentSpan / 2.0;

    /// <summary>What occupies one of the 10 ring segments.</summary>
    public enum SegmentKind { Tool, Undo, Redo }

    /// <summary>Resolution of a ring segment: either a tool slot (0..7) or Undo / Redo (Slot = -1).</summary>
    public readonly record struct SegmentRole(SegmentKind Kind, int Slot);

    private static double Norm360(double d) => ((d % 360.0) + 360.0) % 360.0;

    /// <summary>Converts a compass bearing (0 at twelve o'clock, clockwise) to the horizon angle
    /// (0 at 3 o'clock, counter-clockwise, 180 at 9 o'clock).</summary>
    public static double BearingToHorizon(double bearing) => Norm360(90.0 - bearing);

    /// <summary>Converts a horizon angle (0 at 3 o'clock, counter-clockwise) to a compass bearing
    /// (0 at twelve o'clock, clockwise).</summary>
    public static double HorizonToBearing(double horizon) => Norm360(90.0 - horizon);

    /// <summary>Clockwise start bearing of segment <paramref name="seg"/> (0..9).</summary>
    public static double SegmentStart(int seg) => Norm360(Segment0Start + SegmentSpan * seg);

    /// <summary>Midline compass bearing of segment <paramref name="seg"/> (0..9).</summary>
    public static double SegmentMid(int seg) => Norm360(Sector0 + SegmentSpan * seg);

    /// <summary>The dock puts Undo and Redo at 3 o'clock (0 degrees horizon) when the dial sits in
    /// the right column (<c>col</c> is -1 left, 0 centre, 1 right); every other dock keeps them at
    /// 9 o'clock (180 degrees horizon).</summary>
    public static bool PairOnRight(int col) => col > 0;

    /// <summary>Segment index (0..9) for Undo: above the 180-degree line on left/centre docks
    /// (seg 9, bearing 270..306, horizon 144..180), mirrored to above the 0-degree line on right docks
    /// (seg 3, bearing 54..90, horizon 0..36).</summary>
    public static int UndoSegment(bool onRight) => onRight ? 3 : 9;

    /// <summary>Segment index (0..9) for Redo: below the 180-degree line on left/centre docks
    /// (seg 8, bearing 234..270, horizon 180..216), mirrored to below the 0-degree line on right docks
    /// (seg 4, bearing 90..126, horizon 324..360).</summary>
    public static int RedoSegment(bool onRight) => onRight ? 4 : 8;

    /// <summary>Which ring segment (0..9) holds tool <paramref name="slot"/> (0..7). The 8 tool slots
    /// keep their clockwise order from segment 0, stepping over Undo and Redo.</summary>
    public static int SlotSegment(int slot, bool onRight)
    {
        if (slot < 0 || slot >= ToolSlots) throw new ArgumentOutOfRangeException(nameof(slot));
        if (!onRight) return slot;
        return slot < 3 ? slot : slot + 2;
    }

    /// <summary>What occupies segment <paramref name="seg"/> (0..9) for the given dock side.</summary>
    public static SegmentRole RoleOfSegment(int seg, bool onRight)
    {
        int s = ((seg % Segments) + Segments) % Segments;
        if (s == UndoSegment(onRight)) return new SegmentRole(SegmentKind.Undo, -1);
        if (s == RedoSegment(onRight)) return new SegmentRole(SegmentKind.Redo, -1);
        if (!onRight) return new SegmentRole(SegmentKind.Tool, s);
        return new SegmentRole(SegmentKind.Tool, s < 3 ? s : s - 2);
    }

    /// <summary>Which segment (0..9) a compass bearing <paramref name="bearing"/> falls in.</summary>
    public static int SegmentAt(double bearing) =>
        (int)Math.Floor(Norm360(bearing - Segment0Start) / SegmentSpan) % Segments;

    /// <summary>What a press in the ring at compass bearing <paramref name="bearing"/> hits.</summary>
    public static SegmentRole RingHit(double bearing, bool onRight) =>
        RoleOfSegment(SegmentAt(bearing), onRight);

    /// <summary>Loads persisted <c>Library.WheelSlots</c> into the 8 tool slots. Empty uses
    /// <paramref name="defaults"/>; a 10-slot list (or any list longer than 8) keeps slots 0..7 in
    /// order and drops anything saved in removed slots 8+ without error; a shorter non-empty list
    /// fills trailing slots from <paramref name="defaults"/>.</summary>
    public static string[] ResolveStoredSlots(System.Collections.Generic.IReadOnlyList<string?>? stored,
                                              System.Collections.Generic.IReadOnlyList<string> defaults)
    {
        var outp = new string[ToolSlots];
        if (stored == null || stored.Count == 0)
        {
            for (int i = 0; i < ToolSlots; i++) outp[i] = defaults[i];
            return outp;
        }
        for (int i = 0; i < ToolSlots; i++)
            outp[i] = i < stored.Count ? (stored[i] ?? "") : defaults[i];
        return outp;
    }

    /// <summary>A pen preview's smallest size, as a share of the mark box: the size
    /// of a 1 px pen. The 24 px pen fills the box.</summary>
    public const double PreviewScaleMin = 0.66;

    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Black = Color.FromArgb(255, 0, 0, 0);

    // ---------------------------------------------------------------------
    // The face: the page's colour, exactly, opaque
    // ---------------------------------------------------------------------

    /// <summary>What the whole dial's fill is: the page's own ground, opaque, byte
    /// for byte. No tone, no tint, no branch, no theme.</summary>
    public static Color Face(Color pageGround) =>
        Color.FromArgb(255, pageGround.R, pageGround.G, pageGround.B);

    // ---------------------------------------------------------------------
    // The grain
    // ---------------------------------------------------------------------

    /// <summary>Below this best-case contrast of pure white or black against the
    /// page the grain stops following the page's side and moves AWAY from the
    /// better of the two inks instead. Blueprint and Brown Paper sit at 4.6:1 at
    /// best, so a grain that darkened them would put a black glyph under its own
    /// floor on its darkest specks.</summary>
    public const double GrainMargin = 6.0;

    /// <summary>True when the ground carries a grain at all: its L* is at least
    /// <see cref="GrainFlatBelow"/>.</summary>
    public static bool HasGrain(Color ground) => PageTheme.Lightness(Face(ground)) >= GrainFlatBelow;

    /// <summary>True when the grain is dark specks, false when it is light ones.
    /// Normally the page's own side - dark specks on a light page, light specks
    /// on a dark one, by <see cref="PagePlate.BaseIsDark"/>'s L* split - and, on a
    /// mid-tone ground where neither ink clears <see cref="GrainMargin"/>, away
    /// from the better ink (a white glyph: darken; a black one: lighten), so the
    /// grain can only add contrast to what stands on it.</summary>
    public static bool GrainDarkens(Color ground)
    {
        var flat = Face(ground);
        double w = PagePlate.Contrast(White, flat), b = PagePlate.Contrast(Black, flat);
        if (Math.Max(w, b) < GrainMargin) return w > b;
        return !PagePlate.BaseIsDark(ground);
    }

    /// <summary>The grain's single colour.</summary>
    public static Color GrainInk(Color ground) => GrainDarkens(ground) ? Black : White;

    /// <summary>The grain's strongest pixel: ground with the ink at
    /// <paramref name="alpha"/> over it.</summary>
    public static Color GrainAt(Color ground, int alpha) =>
        PageTheme.Over(PageTheme.WithAlpha(GrainInk(ground), (byte)Math.Clamp(alpha, 0, 255)), ground);

    /// <summary>The peak alpha, 1..255, whose strongest pixel stands
    /// <see cref="GrainSpread"/> L* from the ground (the nearest whole alpha - the
    /// compositor works in bytes, so the measure is taken on bytes). 0 for a ground
    /// that takes no grain.</summary>
    public static int GrainPeakAlpha(Color ground)
    {
        if (!HasGrain(ground)) return 0;
        double l0 = PageTheme.Lightness(ground);
        int best = 1; double bestErr = double.MaxValue;
        for (int a = 1; a <= 255; a++)
        {
            double d = Math.Abs(PageTheme.Lightness(GrainAt(ground, a)) - l0);
            double err = Math.Abs(d - GrainSpread);
            if (err < bestErr) { bestErr = err; best = a; }
            if (d > GrainSpread + 1) break;
        }
        return best;
    }

    /// <summary>The noise's own seed - fixed, so the grain is the same grain on
    /// every launch and every repaint: still, not shimmering.</summary>
    public const uint GrainSeed = 0x51D1A15u;

    /// <summary>A pixel's alpha level, 0..<paramref name="peak"/>, from its
    /// coordinates alone (an integer hash, uniform over the levels).</summary>
    public static int GrainLevel(int x, int y, int peak)
    {
        uint h = (uint)x * 0x9E3779B1u ^ (uint)y * 0x85EBCA6Bu ^ GrainSeed;
        h ^= h >> 15; h *= 0x2C1B3C6Du;
        h ^= h >> 12; h *= 0x297A2D39u;
        h ^= h >> 15;
        return (int)(h % (uint)(peak + 1));
    }

    /// <summary>The overlay of the WHOLE dial, as premultiplied BGRA bytes, one texel
    /// per physical pixel: <paramref name="px"/> square, the circle filling it. A
    /// texel's alpha is its grain level times how much of that texel the circle
    /// covers (a one-pixel ramp at the rim), so the bitmap is its own mask and
    /// nothing outside the circle is painted. A ground with no grain bakes an empty
    /// bitmap: the face shows through untouched.</summary>
    public static byte[] BakeFace(Color ground, int px)
    {
        int peak = GrainPeakAlpha(ground);
        bool light = !GrainDarkens(ground);       // white ink: premultiplied colour = alpha
        double c = px / 2.0, rout = px / 2.0;
        var buf = new byte[px * px * 4];
        if (peak == 0) return buf;
        for (int y = 0; y < px; y++)
        {
            double dy = y + 0.5 - c;
            for (int x = 0; x < px; x++)
            {
                double dx = x + 0.5 - c;
                double d = Math.Sqrt(dx * dx + dy * dy);
                double cover = Math.Clamp(rout - d + 0.5, 0, 1);
                if (cover <= 0) continue;
                int a = (int)Math.Round(GrainLevel(x, y, peak) * cover);
                if (a == 0) continue;
                int i = (y * px + x) * 4;
                byte v = light ? (byte)a : (byte)0;
                buf[i] = v; buf[i + 1] = v; buf[i + 2] = v; buf[i + 3] = (byte)a;
            }
        }
        return buf;
    }

    /// <summary>What the eye sees at one texel of a baked overlay: the ground with
    /// the texel composited over it. (The compositor does this on the GPU; this is
    /// the same arithmetic on bytes, for the harness.)</summary>
    public static Color Seen(Color ground, byte b, byte g, byte r, byte a)
    {
        if (a == 0) return Face(ground);
        // premultiplied: out = src + dst * (1 - a)
        double f = 1 - a / 255.0;
        static byte C(byte s, byte d, double f) => (byte)Math.Clamp(Math.Round(s + d * f), 0, 255);
        return Color.FromArgb(255, C(r, ground.R, f), C(g, ground.G, f), C(b, ground.B, f));
    }

    /// <summary>The page's own ink: the colour a mark on this page is drawn in
    /// (<see cref="PagePlate.Ink"/>, which is <c>PageTheme.OnPage</c>).</summary>
    public static Color PageInk(Color ground) => PagePlate.Ink(ground);

    /// <summary>The dial's palest-to-darkest pixels: the ground, and the ground
    /// under the grain's strongest alpha. Text and a glyph have to hold their
    /// contrast against both ends.</summary>
    public static (Color Flat, Color Peak) Pixels(Color ground) =>
        (Face(ground), GrainAt(ground, GrainPeakAlpha(ground)));

    private static double Worst(Color mark, Color ground)
    {
        var (flat, peak) = Pixels(ground);
        return Math.Min(PagePlate.Contrast(mark, flat), PagePlate.Contrast(mark, peak));
    }

    // ---------------------------------------------------------------------
    // Black or white, whichever contrasts more
    // ---------------------------------------------------------------------

    /// <summary>WHITE OR BLACK, WHICHEVER CONTRASTS MORE with <paramref name="c"/>
    /// (WCAG ratio, ties to black). The two curves cross at luminance 0.179, where
    /// both give 4.583:1: no colour a user can pick does worse, so a mark in this
    /// ink clears 4.5:1 on any pen colour or any tint (the owner's D6: "black or
    /// white, whichever contrasts more with that colour").</summary>
    public static Color BestInk(Color c)
    {
        var opaque = Color.FromArgb(255, c.R, c.G, c.B);
        return PagePlate.Contrast(White, opaque) > PagePlate.Contrast(Black, opaque) ? White : Black;
    }

    // ---------------------------------------------------------------------
    // What stands on the face
    // ---------------------------------------------------------------------

    /// <summary>The neutral glyphs' ink (eraser, lasso, text, the others, the + and
    /// the undo / redo arrows): the PAGE's ink, held to <see cref="GlyphFloor"/> at
    /// both ends of the grain (moved along L* only where it is not -
    /// <see cref="PageTheme.LegibleOn"/>).</summary>
    public static Color GlyphInk(Color ground)
    {
        var (flat, peak) = Pixels(ground);
        return PageTheme.LegibleOn(PageInk(ground), GlyphFloor, flat, peak);
    }

    /// <summary>The ink of TEXT on the dial (the size labels, the centre's
    /// readouts): the page's ink held to <see cref="TextFloor"/> at both ends of the
    /// grain, and where no ink of the page's hue can, pure white or black.</summary>
    public static Color Ink(Color ground)
    {
        var (flat, peak) = Pixels(ground);
        return PageTheme.LegibleOn(PageInk(ground), TextFloor, flat, peak);
    }

    /// <summary>The opacity a slot's MARK is drawn at (stage 1 fix round, review major 1).
    /// An EMPTY cell shows its + at <paramref name="plus"/> (<see cref="PlusOpacity"/>) -
    /// whether or not anything is "available" in it, which an empty id never is; a
    /// live pen or tool is fully opaque; an unavailable one is not drawn. The old line,
    /// <c>live ? (empty ? plus : 1) : 0</c>, gave an empty cell opacity 0 (an empty id
    /// is never "live"), so the + had been invisible since e123f40.</summary>
    public static double MarkOpacity(bool empty, bool live, double plus) => empty ? plus : live ? 1 : 0;

    /// <summary>Whether the hover wash lies over a slice: the pointer is on it, it is
    /// not the lit one, and it can be pressed - a live pen or tool, or an EMPTY cell (a
    /// tap on a + opens the assign list, so it answers the pointer like any other).</summary>
    public static bool HoverWash(bool hovered, bool lit, bool live, bool empty) => hovered && !lit && (live || empty);

    /// <summary>The empty cell's + (the glyph ink) as an opacity: 45% - it has
    /// always read as "not assigned yet" - wherever that already stands
    /// <see cref="GlyphFloor"/> off the face at both ends of the grain, otherwise
    /// the least in 5% steps that does (never above 1).</summary>
    public const double PlusOpacity0 = 0.45;
    public static double PlusOpacity(Color ground)
    {
        var (flat, peak) = Pixels(ground);
        var ink = GlyphInk(ground);
        for (int step = 0; step <= 11; step++)
        {
            double a = Math.Min(1.0, PlusOpacity0 + step * 0.05);
            byte al = (byte)Math.Round(255 * a);
            double worst = Math.Min(PagePlate.Contrast(PageTheme.Over(PageTheme.WithAlpha(ink, al), flat), flat),
                                    PagePlate.Contrast(PageTheme.Over(PageTheme.WithAlpha(ink, al), peak), peak));
            if (worst >= GlyphFloor || a >= 1.0) return a;
        }
        return 1.0;
    }

    // ---------------------------------------------------------------------
    // Light-up: the selected slot
    // ---------------------------------------------------------------------

    /// <summary>§76: the raised slice of a tool with NO colour of its own (eraser,
    /// lasso, text, a command) is WHITE on every page, with a black glyph, as in
    /// Concepts. On a light page the soft shade round it shows where it ends
    /// (<see cref="Shaded"/>). It was a 15 L* step of the page's ink.</summary>
    public static Color ToolLight(Color ground) => White;

    /// <summary>What the SELECTED slice fills with: the selected pen's own colour,
    /// opaque, exactly - and for a tool with no colour (<paramref name="pen"/> null)
    /// <see cref="ToolLight"/>.</summary>
    public static Color LightUp(Color ground, Color? pen) =>
        pen is { } p ? Color.FromArgb(255, p.R, p.G, p.B) : ToolLight(ground);

    /// <summary>The ink of everything standing on a lit slice (the selected pen's
    /// preview, a tool's glyph, the size label): black or white, whichever contrasts
    /// more with the slice.</summary>
    public static Color OnLit(Color lit) => BestInk(lit);

    /// <summary>A pen's preview colour. UNSELECTED: the pen's own colour, exactly.
    /// SELECTED: black or white, whichever contrasts more with the pen's colour (the
    /// slice is that colour).</summary>
    public static Color PreviewInk(Color pen, bool selected) =>
        selected ? BestInk(pen) : Color.FromArgb(255, pen.R, pen.G, pen.B);

    /// <summary>The faint edge round a pen that all but matches the page. Off, such a
    /// pen vanishes, as it does in Concepts.</summary>
    public static readonly bool EdgeOn = true;

    /// <summary>A pen closer to the page than this, in L*, takes the edge. 20 keeps
    /// every colour the eye picks out by itself, light blue and pink on white
    /// included, without one.</summary>
    public const double EdgeBelow = 20.0;

    /// <summary>On a light page a pen whose channels differ by this much stands off by
    /// its colour alone, however light it is: yellow needs no edge. On a dark page a
    /// dark colour does not.</summary>
    public const int EdgeColourful = 90;

    /// <summary>Whether <paramref name="pen"/> all but matches the page.</summary>
    public static bool Vanishes(Color ground, Color pen)
    {
        var solid = Color.FromArgb(255, pen.R, pen.G, pen.B);
        double page = PageTheme.Lightness(Face(ground));
        if (Math.Abs(PageTheme.Lightness(solid) - page) >= EdgeBelow) return false;
        int colour = Math.Max(pen.R, Math.Max(pen.G, pen.B)) - Math.Min(pen.R, Math.Min(pen.G, pen.B));
        return page < 50 || colour < EdgeColourful;
    }

    /// <summary>The edge's strength: the page's ink at this alpha.</summary>
    public const byte PreviewEdgeAlpha = 150;

    /// <summary>The edge of an unselected pen's preview and of its colour band, and of
    /// the raised slice in that colour: transparent for every pen that stands off the
    /// page by itself.</summary>
    public static Color PreviewEdge(Color ground, Color pen)
        => EdgeOn && Vanishes(ground, pen) ? PageTheme.WithAlpha(BestInk(Face(ground)), PreviewEdgeAlpha) : Color.FromArgb(0, 0, 0, 0);

    /// <summary>The size feel of a pen's SILHOUETTE preview - the fallback drawn only when the pen's own
    /// engine cannot render the mark offscreen (<see cref="DialPenPreview"/> is the real preview): its mark's
    /// share of the mark box,
    /// <see cref="PreviewScaleMin"/> for a 1 px pen up to 1 for a 24 px one, by the
    /// square root of the size so that the small pens still read as different sizes.</summary>
    public static double PreviewScale(double penSize) =>
        PreviewScaleMin + (1 - PreviewScaleMin) * Math.Sqrt(Math.Clamp((penSize - 1) / 23.0, 0, 1));

    // ---------------------------------------------------------------------
    // The ring: everything keyed to the page and to nothing in the shell
    // ---------------------------------------------------------------------

    /// <summary>A hairline in <paramref name="ink"/> at the least alpha, from
    /// <paramref name="from"/>, that stands <paramref name="floor"/> L* off the
    /// face.</summary>
    private static Color Hairline(Color back, Color ink, byte from, double floor)
    {
        double l0 = PageTheme.Lightness(back);
        for (int a = from; a <= 255; a++)
        {
            var line = PageTheme.WithAlpha(ink, (byte)a);
            if (Math.Abs(PageTheme.Lightness(PageTheme.Over(line, back)) - l0) >= floor) return line;
        }
        return PageTheme.WithAlpha(ink, 255);
    }

    /// <summary>The wash over a slice under the pointer: translucent, in the dial's
    /// ink, from <see cref="HoverAlpha0"/> up only as far as <see cref="HoverFloor"/>
    /// needs, in L*, against the face.</summary>
    private static Color HoverOf(Color back, Color ink)
    {
        double l0 = PageTheme.Lightness(back);
        for (int a = HoverAlpha0; a <= 160; a++)
        {
            var wash = PageTheme.WithAlpha(ink, (byte)a);
            if (Math.Abs(PageTheme.Lightness(PageTheme.Over(wash, back)) - l0) >= HoverFloor) return wash;
        }
        return PageTheme.WithAlpha(ink, 160);
    }

    /// <summary>Everything the dial needs for ONE page colour.</summary>
    /// <remarks>Stage 1 fix round (review minor 4, owner ruling "the dial follows the page
    /// exactly"): the last four colours were the app theme's - PageTheme.SurfaceAlt for
    /// the centre dot of a colourless tool, PageTheme.Accent for its hover ring, the
    /// tool-options strip's OnSurface / Surface / Outline and the scrub hoop's OnSurface.
    /// They are now fields of the PAGE'S look: <see cref="ToolDot"/> is the colourless
    /// tool's light-up (the same white its slice is raised in),
    /// <see cref="DotHover"/> the dial's text ink, and the strip and the hoop are the
    /// face, the ink and the outer hairline, each already held to its floor.</remarks>
    public readonly record struct RingLook(Color Face, bool Grain, int PeakAlpha, Color Ink, Color GlyphInk,
                                           double PlusOpacity, Color Hover, Color Separator, Color Edge,
                                           Color ToolDot, Color DotHover, Color OptionsPlate, Color OptionsInk,
                                           Color OptionsEdge, Color HoopInk,
                                           Color Hub, Color HubInk, Color HubHover, bool Shaded);

    private static readonly System.Collections.Generic.Dictionary<uint, RingLook> RingCache = new();

    private static uint Key(Color c) => ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    public static RingLook Ring(Color ground)
    {
        uint key = Key(ground);
        lock (RingCache)
        {
            if (RingCache.TryGetValue(key, out var hit)) return hit;
            var look = RingUncached(ground);
            if (RingCache.Count > 256) RingCache.Clear();     // a colour picker drags through thousands
            RingCache[key] = look;
            return look;
        }
    }

    /// <summary>The look for a page colour, computed afresh (no cache). It reads the PAGE
    /// and nothing else - not the app theme - which DialProof proves by asking for it
    /// again after every change of the shell's grounds.</summary>
    public static RingLook RingUncached(Color ground)
    {
        var back = Face(ground);
        var ink = Ink(ground);
        var edge = Hairline(back, ink, EdgeAlpha0, EdgeFloor);
        var hub = Hub(ground);
        var hubInk = HubInk(ground);
        // §76: the lines between the slices and round the ring are the hub's own tone.
        return new RingLook(back, GrainOn && HasGrain(ground), GrainPeakAlpha(ground), ink, GlyphInk(ground),
                            PlusOpacity(ground), HoverOf(back, ink),
                            hub, hub,
                            ToolLight(ground), ink, back, ink, edge, ink,
                            hub, hubInk, HoverOf(hub, hubInk), Shaded(ground));
    }
}
