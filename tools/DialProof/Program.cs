using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Quill.Controls;
using Quill.Models;
using Quill.Services;
using Windows.UI;
using Box = Quill.Controls.PanelPlacement.Box;
using Disc = Quill.Controls.PanelPlacement.Disc;
using static QuillProof.SourcePins;

// =====================================================================
// §60 (the owner's rulings of 2026-09-29 and 2026-10-29, "Dial, menus, pen
// row"), part A: THE RADIAL DIAL. Measured against the SHIPPED arithmetic:
// DialRing.cs and DialSize.cs are compiled in, not copied.
//
//   1. THE DISCS  (OWNER RULING 2026-10-29, U1) every pen and tool - and the
//                 empty cell's + - sits on an opaque disc in the page's EXACT
//                 colour, carrying a fine still single-colour grain of 4.0 L*
//                 peak-to-peak, on the nine papers and the default page. Measured
//                 on the BAKED BITMAP laid over each disc, at 200 % and at
//                 160 % x 200 %.
//   2. THE RING   keeps main's look (the shell's); what stands on it - the hover
//                 step, the separators, the outer hairline, the size labels - is
//                 held to literal floors on what the ring really is, on every paper
//                 x both app themes x ThemeSource Page.
//   3. GLYPHS, THE POPPED SECTOR AND THE + the neutral glyphs in the page's ink
//                 >= 3:1 on the disc; the pen glyphs in their own colour, outlined
//                 exactly where that is under 3:1; the popped sector >= 3:1 off the
//                 ring AND off the disc riding on it; the colour arcs (U2).
//   4. THE SIZE   70 % .. 160 %, the clamp, the pinch, how touch mode's 1.1
//                 combines, the stored default, and that the DRAWN transform
//                 follows the stored size (A5).
//   5. PLACEMENT at 70 / 100 / 160 % at the maximized canvases (2880x1800 at
//                 200 % and 1920x1080 at 100 %): docking, the dial inside the
//                 window, panes clear of the disc.
//   6. PERSISTENCE the new Library field loads from every older library.json.
//   7. SOURCE PINS  deletion and gross edits to what the app calls. THEY DO NOT
//                PROVE WIRING; the SCREEN RUN (maximized) is the wiring gate.
// =====================================================================

bool failed = false;
void Fail(string why) { failed = true; Console.WriteLine("  FAIL  " + why); }
void Pass(string what) => Console.WriteLine("  PASS  " + what);
void Check(bool ok, string what, string? detail = null)
{
    if (ok) Pass(what); else Fail(what + (detail != null ? "  :: " + detail : ""));
}

static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
static double L(Color c) => PageTheme.Lightness(c);
static double Ratio(Color a, Color b) => PagePlate.Contrast(a, b);
static Color Over(Color mark, Color ground) => PageTheme.Over(mark, ground);
static Color GroundOf(PaperKind k) { var (r, g, b) = PaperGrain.GroundRgb(k); return Color.FromArgb(255, r, g, b); }
static string? FindUp(string rel)
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
    {
        var p = Path.Combine(d.FullName, rel);
        if (File.Exists(p)) return p;
    }
    return null;
}
static string Src(params string[] rel) =>
    File.ReadAllText(FindUp(Path.Combine(rel)) ?? throw new FileNotFoundException(Path.Combine(rel)));
static double Num(string src, string pattern, string what)
{
    var m = Regex.Match(src, pattern);
    if (!m.Success) throw new InvalidOperationException($"source pin broken: {what} ({pattern})");
    return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
}

// ---- the dial's geometry, READ from the shipping source ------------------
var wheelSrc = Src("src", "Quill", "Controls", "ToolWheel.cs");
var barsSrc = Src("src", "Quill", "Controls", "ChromeBars.cs");
var menuSrc = Src("src", "Quill", "Controls", "BottomMenu.cs");
double R = Num(wheelSrc, @"const double R = ([\d.]+);", "ToolWheel.R");
double ringIn = Num(wheelSrc, @"const double RingIn = ([\d.]+) \* R;", "ToolWheel.RingIn") * R;
double ringOut = Num(wheelSrc, @"const double RingOut = ([\d.]+) \* R;", "ToolWheel.RingOut") * R;
double popOut = Num(wheelSrc, @"const double PopOut = ([\d.]+) \* R;", "ToolWheel.PopOut") * R;
double half = popOut + Num(wheelSrc, @"const double Half = PopOut \+ ([\d.]+);", "ToolWheel.Half");
double footprint = half * 2;
double restingRimTop = half + 10 - ringOut;
double topInset = Math.Max(0, Num(barsSrc, @"const double DialRimTop = ([\d.]+);", "ChromeBars.DialRimTop") - restingRimTop);
double menuScale = Num(menuSrc, @"const double Scale = ([\d.]+);", "BottomMenu.Scale");
double cellRise = Num(menuSrc, @"const double CellRise = ([\d.]+);", "BottomMenu.CellRise");
double bottomReserve = Num(menuSrc, @"const double BottomInset = ([\d.]+);", "BottomMenu.BottomInset")
                       + (30 + 2 * cellRise) * menuScale + 10;
double arcStroke = Num(wheelSrc, @"const double ArcStroke = ([\d.]+);", "ToolWheel.ArcStroke");
double markBox = Num(wheelSrc, @"const double MarkBox = ([\d.]+);", "ToolWheel.MarkBox");
double markR = ringIn + arcStroke + 1.2 + markBox / 2;          // pinned in section 7: MarkR = RingIn + ArcStroke + 1.2 + MarkBox / 2
double sector0 = Num(wheelSrc, @"const double Sector0 = ([\d.]+);", "ToolWheel.Sector0");
int slotCount = (int)Num(wheelSrc, @"public const int Slots = ([\d]+);", "ToolWheel.Slots");
double previewBox = Num(wheelSrc, @"const double PreviewBox = ([\d.]+);", "ToolWheel.PreviewBox");
Console.WriteLine($"dial: R {R}  RingIn {ringIn:F1}  RingOut {ringOut:F1}  PopOut {popOut:F1}  Half {half:F1}  footprint {footprint:F1}  topInset {topInset:F1}  bottomReserve {bottomReserve:F1}  (read from source)");
Console.WriteLine();

var papers = Enum.GetValues<PaperKind>().Select(k => (Name: k.ToString(), Ground: GroundOf(k)))
                 .Append(("default page #FAF9F5", Color.FromArgb(255, 0xFA, 0xF9, 0xF5)))
                 .ToArray();
var themeSources = new (string Name, Color? Shell)[]
{
    ("dark app theme (pinned #0F0E10)",  Color.FromArgb(255, 0x0F, 0x0E, 0x10)),
    ("light app theme (pinned #F7F6F1)", Color.FromArgb(255, 0xF7, 0xF6, 0xF1)),
    ("ThemeSource Page (shell = page)",  null),
};

// =====================================================================
// THE RING AND THE DISCS as ToolWheel.Refresh asks DialRing for them. Each wrapper
// is where a negative control swaps in the WRONG thing, so the gates below see it.
// =====================================================================
DialRing.Shell ShellFor(Color page, Color? shellOpt)
{
    PageTheme.SetGrounds(shellOpt ?? page, page);
    return DialRing.ShellNow();
}

DialRing.RingLook RingOf(Color page, Color? shellOpt)
{
    var s = ShellFor(page, shellOpt);
    var r = DialRing.Ring(page, s);
#if NEGATIVE_RING
    // THE 2026-09-29 RING (the design 2026-10-29 reverses): the PAGE's colour, opaque, on every paper
    return r with { Fill = DialRing.Fill(page) };
#elif NEGATIVE_HOVER
    // the shell's ink at main's own alpha, whatever the ring is: 1.1 L* over a white page under the dark shell
    var wash = PageTheme.WithAlpha(s.OnSurface, s.Dark ? DialRing.HoverAlphaDark0 : DialRing.HoverAlphaLight0);
    return r with { Hover = s.Dark ? wash : Over(wash, r.Backdrop) };
#elif NEGATIVE_INK
    // the shell's ink on the ring whatever the ring is (main's size digits: near-white on a white page)
    return r with { Ink = s.OnSurface };
#elif NEGATIVE_SEP
    // main's separator, unfloored: the shell's ink at alpha 36
    return r with { Separator = PageTheme.WithAlpha(s.OnSurface, 36) };
#elif NEGATIVE_POP
    // main's popped sector, whatever it stands on: the shell's ink
    return r with { PopFill = s.OnSurface };
#else
    return r;
#endif
}

Color DiscFillOf(Color page)
{
#if NEGATIVE_DISC
    return PagePlate.Seat(page);                                // the first rounds' disc: a different page TONE
#else
    return DialRing.Fill(page);
#endif
}

int PeakOf(Color page)
{
#if NEGATIVE_GRAIN
    return 0;                     // a flat disc: no tooth at all
#else
    return DialRing.Discs(page).PeakAlpha;
#endif
}

Color GlyphInkOf(Color page)
{
#if NEGATIVE_GLYPH
    return Color.FromArgb(255, 0xF2, 0xF2, 0xF2);               // the dark shell's ink on every paper
#else
    return DialRing.Discs(page).Ink;
#endif
}

(Color Fill, Color? Outline) PenGlyphOf(Color page, Color pen)
{
#if NEGATIVE_OUTLINE
    return (pen, null);                                         // the pen's colour with no outline, on any disc
#else
    return DialRing.PenGlyph(page, pen);
#endif
}

PinchTake DownOf(DialPinch p, uint id, uint? first, bool resting, double scale)
{
    var take = p.Down(id, 0, 0, first, resting, scale);
#if NEGATIVE_PINCH
    return PinchTake.Ordinary;          // the old state: any second press is just another press
#else
    return take;
#endif
}

double PreviewSideOf(double scale)
{
#if NEGATIVE_PREVIEW
    return previewBox;                                          // the first round: a fixed 420 DIP box
#else
    return DialReach.PreviewBox(previewBox, scale);
#endif
}
Color CaptionInkOf()
{
#if NEGATIVE_CAPTION
    return PageTheme.OnPanelMuted;                              // the first round's Caption() helper
#else
    return PageTheme.OnPanelCaption;
#endif
}
Color OffInkOf()
{
#if NEGATIVE_OFFINK
    return PageTheme.OnPanelMuted;                              // the field tags and off states as they were (3.03:1 on Blueprint)
#else
    return PageTheme.OnPanelCaption;                            // = SettingsWindow.OffInk
#endif
}
double PlusOf(Color pg)
{
#if NEGATIVE_PLUS
    return 0.45;                                                // the + at its old opacity
#else
    return DialRing.PlusOpacity(pg);
#endif
}

// What a lifted pinch writes, and whether the first finger was still resting: the decisions ToolWheel.EndPinch / TryPinch take.
(double Value, bool Changed) CommitOf(double stored, double scale)
{
#if NEGATIVE_COMMIT
    return (DialSize.ForStore(scale), false);                   // the reviewer's P7: the size stays on screen and is never saved
#else
    return DialSize.Commit(stored, scale);
#endif
}
bool RestingOf(bool firstIsFinger, bool dragMoved, bool scrubbing)
{
#if NEGATIVE_RESTING
    return true;                                                // the reviewer's Q1: a pinch may start while the first finger scrubs or drags
#else
    return DialPinch.FirstResting(firstIsFinger, dragMoved, scrubbing);
#endif
}

// Where a flyout aimed at the dial's middle, and one aimed at a sector's mark, open IN THE SHIELD'S OWN COORDINATES.
(double X, double Y) ShieldAnchor(double scale)
{
#if NEGATIVE_ANCHOR
    return (popOut, popOut);                                    // ShieldAt() as the first round shipped it: the centre only at 100 %
#else
    return DialReach.ShieldCentre(popOut, scale);
#endif
}
(double X, double Y) SlotAnchor(double scale, double wx, double wy)
{
#if NEGATIVE_ANCHOR
    return (wx - (half - popOut), wy - (half - popOut));        // the assignment flyout as the first round shipped it
#else
    return DialReach.ShieldPoint(popOut, half, scale, wx, wy);
#endif
}

double Clamp(double v)
{
#if NEGATIVE_CLAMP
    return v;                     // no range
#else
    return DialSize.Clamp(v);
#endif
}
double PinchOf(double start, double d0, double d1)
{
#if NEGATIVE_CLAMP
    return start * d1 / d0;
#else
    return DialSize.FromPinch(start, d0, d1);
#endif
}

#if NEGATIVE_RING
Console.WriteLine("***NEGATIVE CONTROL: the ring in the page's colour (the 2026-09-29 design the 2026-10-29 ruling reverses)***");
#elif NEGATIVE_DISC
Console.WriteLine("***NEGATIVE CONTROL: the discs in a tone of the page, not its exact colour***");
#elif NEGATIVE_GRAIN
Console.WriteLine("***NEGATIVE CONTROL: discs with no grain***");
#elif NEGATIVE_HOVER
Console.WriteLine("***NEGATIVE CONTROL: the hover wash in the shell's ink at main's own alpha***");
#elif NEGATIVE_INK
Console.WriteLine("***NEGATIVE CONTROL: the size digits in the shell's ink whatever the ring is***");
#elif NEGATIVE_SEP
Console.WriteLine("***NEGATIVE CONTROL: main's separator, not held to a floor***");
#elif NEGATIVE_GLYPH
Console.WriteLine("***NEGATIVE CONTROL: neutral glyphs in one fixed light ink***");
#elif NEGATIVE_OUTLINE
Console.WriteLine("***NEGATIVE CONTROL: pen glyphs never outlined***");
#elif NEGATIVE_ARC
Console.WriteLine("***NEGATIVE CONTROL: the colour arc at 58 % of its slice with round caps (11.2 item 9)***");
#elif NEGATIVE_CLAMP
Console.WriteLine("***NEGATIVE CONTROL: the size is not held to 70%..160%***");
#elif NEGATIVE_PANE
Console.WriteLine("***NEGATIVE CONTROL: a pane keeps clear of the dial's 100% radius at every size***");
#elif NEGATIVE_PINCH
Console.WriteLine("***NEGATIVE CONTROL: a second finger re-arms the one-pointer machine***");
#elif NEGATIVE_SETTINGS
Console.WriteLine("***NEGATIVE CONTROL: Settings' slider uses the stock WinUI track***");
#elif NEGATIVE_ANCHOR
Console.WriteLine("***NEGATIVE CONTROL: the dial's flyouts are anchored with the unscaled numbers (right only at 100 %)***");
#elif NEGATIVE_PREVIEW
Console.WriteLine("***NEGATIVE CONTROL: the scrub preview's box is a fixed 420 DIP***");
#elif NEGATIVE_OFFINK
Console.WriteLine("***NEGATIVE CONTROL: Settings' field tags and off states are OnPanelMuted (owner ruling 2026-10-19)***");
#elif NEGATIVE_CAPTION
Console.WriteLine("***NEGATIVE CONTROL: Settings' captions are OnPanelMuted***");
#elif NEGATIVE_PLUS
Console.WriteLine("***NEGATIVE CONTROL: the empty cell's + at its old 45 % opacity***");
#elif NEGATIVE_COMMIT
Console.WriteLine("***NEGATIVE CONTROL: a lifted pinch is never remembered (P7)***");
#elif NEGATIVE_RESTING
Console.WriteLine("***NEGATIVE CONTROL: a pinch may start while the first finger scrubs or drags (Q1)***");
#elif NEGATIVE_MENU
Console.WriteLine("***NEGATIVE CONTROL: a MenuFlyout stays where ShowAt left it, top-left on the dot (A7)***");
#elif NEGATIVE_DOT
Console.WriteLine("***NEGATIVE CONTROL: the colour wheel is anchored on the layout maths even where the drawn dot is elsewhere (A7)***");
#elif NEGATIVE_BAKE
Console.WriteLine("***NEGATIVE CONTROL: the grain is baked at the first Refresh, before the rasterization scale is known (D2)***");
#elif NEGATIVE_DRAWN
Console.WriteLine("***NEGATIVE CONTROL: the dial's transform is only written when the size CHANGES (A5)***");
#endif

// =====================================================================
// 1. THE DISCS: the page's exact colour, opaque, plus the grain
// =====================================================================
double seatSize = Num(wheelSrc, @"const double SeatSize = ([\d.]+);", "ToolWheel.SeatSize");
Console.WriteLine("== 1. EVERY PEN AND TOOL SITS ON A DISC IN THE PAGE'S EXACT COLOUR PLUS A 4 L* GRAIN, ON EVERY PAPER (owner ruling 2026-10-29, U1) ==");
Console.WriteLine("measure: L* of each texel of the baked overlay composited over the page colour; the SPREAD is max - min over the disc's");
Console.WriteLine("interior texels (target 4.0, gated 3.5..4.5 - the compositor works in bytes), sigma its standard deviation, shift the mean's");
Console.WriteLine($"distance from the page's own L*. The bitmap is baked at one texel per physical pixel: {(int)Math.Round(seatSize * 1.0 * 2.0)} px at 100 % x 200 %, {(int)Math.Round(seatSize * 1.6 * 2.0)} at 160 % x 200 %.");
Console.WriteLine();
Console.WriteLine("| paper | page | disc fill | ink | peak alpha | spread @200% | sigma | mean shift | spread @160% | single colour | still | outside disc clear |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
var bakeMs = new List<double>();
foreach (var (name, pg) in papers)
{
    var fill = DiscFillOf(pg);
    bool same = fill.A == 255 && fill.R == pg.R && fill.G == pg.G && fill.B == pg.B;
    if (!same) Fail($"{name}: the disc's fill is {Hex(fill)} (alpha {fill.A}), not the page's own {Hex(pg)} exactly");

    double rs = 2.0;
    double[] spreads = new double[2];
    bool single = true, still = true, clearOutside = true;
    double sigma = 0, shift = 0;
    double scale = 1;
    for (int k = 0; k < 2; k++, scale = 1.6)
    {
        int px = (int)Math.Round(seatSize * scale * rs);
        byte[] tile;
        var sw = Stopwatch.StartNew();
#if NEGATIVE_GRAIN
        tile = new byte[px * px * 4];                    // no overlay at all
#else
        tile = DialRing.BakeDisc(pg, px);
#endif
        sw.Stop(); bakeMs.Add(sw.Elapsed.TotalMilliseconds);
#if !NEGATIVE_GRAIN
        if (!tile.AsSpan().SequenceEqual(DialRing.BakeDisc(pg, px))) still = false;
#endif
        double c = px / 2.0, rout = px / 2.0;
        double lo = double.MaxValue, hi = double.MinValue, sum = 0, sum2 = 0; long n = 0;
        double l0 = L(pg);
        bool ink = DialRing.GrainDarkens(pg);                 // true: black specks
        for (int y = 0; y < px; y++)
            for (int x = 0; x < px; x++)
            {
                int i = (y * px + x) * 4;
                byte b = tile[i], g = tile[i + 1], r = tile[i + 2], a = tile[i + 3];
                double d = Math.Sqrt((x + 0.5 - c) * (x + 0.5 - c) + (y + 0.5 - c) * (y + 0.5 - c));
                bool interior = d <= rout - 1.5;
                if (d > rout + 1) { if (a != 0) clearOutside = false; continue; }
                if (!(b == g && g == r)) single = false;
                if (a > 0 && (ink ? r != 0 : r != a)) single = false;     // one ink: all black, or all white
                if (!interior) continue;
                double v = L(DialRing.Seen(pg, b, g, r, a));
                lo = Math.Min(lo, v); hi = Math.Max(hi, v); sum += v; sum2 += v * v; n++;
            }
        double mean = sum / n;
        spreads[k] = hi - lo;
        if (k == 0) { sigma = Math.Sqrt(Math.Max(0, sum2 / n - mean * mean)); shift = Math.Abs(mean - l0); }
    }
    bool okSpread = spreads[0] >= 3.5 && spreads[0] <= 4.5 && spreads[1] >= 3.5 && spreads[1] <= 4.5;
    if (!okSpread) Fail($"{name}: the grain's spread is {spreads[0]:F2} L* at 200 % and {spreads[1]:F2} L* at 160 % x 200 %, not 4.0 +- 0.5");
    if (!single) Fail($"{name}: the grain is not ONE colour (a texel is not the one ink)");
    if (!still) Fail($"{name}: two bakes differ - the grain is not still");
    if (!clearOutside) Fail($"{name}: the overlay paints outside the disc");
    string inkName = DialRing.GrainDarkens(pg) ? "black" : "white";
    Console.WriteLine($"| {name} | `{Hex(pg)}` L* {L(pg):F1} | `{Hex(fill)}` {(same ? "(exact)" : "**NOT THE PAGE**")} | {inkName} | {PeakOf(pg)} | {spreads[0]:F2} L* | {sigma:F2} | {shift:F2} L* | {spreads[1]:F2} L* | {(single ? "yes" : "NO")} | {(still ? "yes" : "NO")} | {(clearOutside ? "yes" : "NO")} |{(same && okSpread && single && still && clearOutside ? "" : "  <- FAILS")}");
}
Console.WriteLine();
Console.WriteLine($"  bake cost (once per colour and size, then cached; one bitmap shared by the ten discs): {bakeMs.Min():F2} to {bakeMs.Max():F2} ms over {bakeMs.Count} bakes (this PC, Release)");
Console.WriteLine("  A disc is the page's colour on every paper in the table above - Plain White included - and never a tone of it: the fill takes the PAGE ground and no theme source.");
Console.WriteLine();

// =====================================================================
// 2. THE RING keeps main's look; what stands on it is held to literal floors
// =====================================================================
Console.WriteLine("== 2. THE RING KEEPS MAIN'S LOOK (THE SHELL'S): hover, separators, outer hairline, labels ==");
// the gates are LITERALS: a mutant that lowers DialRing's constant must not lower the gate with it
const double HoverGate = 4.5, SepGate = 12.0, EdgeGate = 22.0, TextGate = 4.5, GlyphGate = 3.0, PopGate = 2.8;
Check(DialRing.HoverFloor == HoverGate && DialRing.SeparatorFloor == SepGate && DialRing.EdgeFloor == EdgeGate && DialRing.TextFloor == TextGate
      && DialRing.GlyphFloor == GlyphGate && DialRing.PopFloor == PopGate,
      "DialRing's floors are the literals gated here: hover 4.5 L*, separator 12 L*, outer hairline 22 L*, label 4.5:1, glyph 3:1, popped sector 2.8:1 (3:1 but for one case, see section 3)");
Check(PageTheme.TextFloor == TextGate, "PageTheme.TextFloor is the literal 4.5 (the status line, links, captions and Settings words are held to it)");
Console.WriteLine($"floors: hover step >= {HoverGate} L*; a separator {SepGate} L* (the screen measured 9.0 to 10.6 against a model of 10 on Blueprint and Brown Paper: A2) and the outer hairline");
Console.WriteLine($"{EdgeGate} L* off what the ring REALLY is (the page under the dial's shadow under a dark shell, the shell's grey under a light one); a size label >= {TextGate}:1.");
Console.WriteLine();
Console.WriteLine("| paper | app theme | ring | hover step | separator dL* | edge dL* | ink | label | ink is the shell's (= main) |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
double minHover = 99, minSep = 99, minEdge = 99, minLabel = 99;
string minHoverAt = "", minSepAt = "", minEdgeAt = "", minLabelAt = "";
int sameAsMain = 0, ringCases = 0;
var pinnedFills = new Dictionary<string, string>();
foreach (var (name, pg) in papers)
{
    foreach (var (sname, shellOpt) in themeSources)
    {
        var r = RingOf(pg, shellOpt);
        var s = DialRing.ShellNow();
        var back = r.Backdrop;
        var hover = r.Hover;
        double step = Math.Abs(L(Over(hover, back)) - L(back));
        double sepStep = Math.Abs(L(Over(r.Separator, back)) - L(back));
        double edgeStep = Math.Abs(L(Over(r.Edge, back)) - L(back));
        double labelWorst = Ratio(r.Ink, back);
        bool mine = r.Ink.Equals(s.OnSurface);
        ringCases++; if (mine) sameAsMain++;
        string at = $"{name}, {sname}";
        if (step < minHover) { minHover = step; minHoverAt = at; }
        if (sepStep < minSep) { minSep = sepStep; minSepAt = at; }
        if (edgeStep < minEdge) { minEdge = edgeStep; minEdgeAt = at; }
        if (labelWorst < minLabel) { minLabel = labelWorst; minLabelAt = at; }
        bool bad = step < HoverGate || sepStep < SepGate - 0.05 || edgeStep < EdgeGate - 0.05 || labelWorst < TextGate;
        if (step < HoverGate) Fail($"{at}: the hover wash moves a sector only {step:F2} L* (floor {HoverGate})");
        if (sepStep < SepGate - 0.05) Fail($"{at}: a separator stands only {sepStep:F2} L* off the ring (floor {SepGate})");
        if (edgeStep < EdgeGate - 0.05) Fail($"{at}: the outer hairline stands only {edgeStep:F2} L* off the ring (floor {EdgeGate})");
        if (labelWorst < TextGate) Fail($"{at}: a size label is {labelWorst:F2}:1 on the ring (floor {TextGate})");
        // THE RING IS NOT THE PAGE'S COLOUR (the reversal): never an opaque fill that is the page's own colour, and under a pinned shell the same
        // fill on every paper (it follows the shell, not the paper); a dark shell has no fill at all (main).
        bool pageColoured = r.Fill.A == 255 && r.Fill.R == pg.R && r.Fill.G == pg.G && r.Fill.B == pg.B;
        if (pageColoured) Fail($"{at}: the ring's fill is the page's own colour {Hex(pg)} - the 2026-09-29 design the 2026-10-29 ruling reverses");
        if (shellOpt != null)
        {
            string key = sname, val = r.Fill.A == 0 ? "transparent" : Hex(r.Fill);
            if (pinnedFills.TryGetValue(key, out var was)) { if (was != val) Fail($"{at}: the ring's fill {val} differs from {was} on another paper under the same pinned shell - it should follow the shell"); }
            else pinnedFills[key] = val;
            if (s.Dark && r.Fill.A != 0) Fail($"{at}: a dark shell has a ring fill {Hex(r.Fill)} - main leaves it transparent");
            if (!s.Dark && r.Fill.A != 255) Fail($"{at}: a light shell has a transparent ring - main gives it the shell's grey");
        }
        Console.WriteLine($"| {name} | {sname} | {(r.Fill.A == 0 ? "transparent over the page and the shadow `" + Hex(back) + "`" : "`" + Hex(r.Fill) + "`")} | {step:F2} L* | {sepStep:F1} | {edgeStep:F1} | `{Hex(r.Ink)}` | {labelWorst:F2}:1 | {(mine ? "yes" : "no")} |{(bad || pageColoured ? "  <- FAILS" : "")}");
    }
}
Console.WriteLine();
Console.WriteLine($"  weakest hover step {minHover:F2} L* ({minHoverAt}); weakest separator {minSep:F2} L* ({minSepAt}); weakest outer hairline {minEdge:F2} L* ({minEdgeAt}); weakest label {minLabel:F2}:1 ({minLabelAt})");
Console.WriteLine($"  the ring's ink is the shell's own OnSurface (main's, unchanged) in {sameAsMain} of {ringCases} (paper, app theme) cases; in the rest the shell's ink does not hold 4.5:1 on what the ring really is");
Console.WriteLine("  (the default dark shell over WHITE paper: near-white digits on a near-white ring, which main shipped) and the page's ink stands in.");
Check(sameAsMain > 0 && sameAsMain < ringCases, "the shell's ink is kept wherever it is legible and replaced only where it is not");
Console.WriteLine();

// =====================================================================
// 3. GLYPHS, THE POPPED SECTOR, THE + AND THE COLOUR ARCS
// =====================================================================
Console.WriteLine("== 3. GLYPHS ON THE DISC, THE POPPED SECTOR, THE EMPTY + AND THE COLOUR ARCS ==");
Console.WriteLine($"Neutral glyphs (eraser, lasso, text, the others) are the PAGE's ink, >= {GlyphGate}:1 on the disc at BOTH ends of the grain. A pen glyph keeps the pen's own colour and gets the");
Console.WriteLine($"white-or-black outline (branch penicon-outline-contrast 9267a9e) EXACTLY where that colour is under {GlyphGate}:1 on the disc: the silhouette then reads off the outline (>= {GlyphGate}:1).");
Console.WriteLine($"The empty cell's + is the glyph ink at its opacity, >= {GlyphGate}:1. The popped sector is >= {PopGate}:1 off the ring it is pulled out of AND off the disc riding on it.");
Console.WriteLine();
var penColours = new List<string>();
{
    var qm = Regex.Match(Src("src", "Quill", "MainWindow.xaml.cs"), @"QuickColors\s*=\s*\{([^}]*)\}");
    if (!qm.Success) throw new InvalidOperationException("source pin broken: MainWindow.QuickColors");
    foreach (Match m in Regex.Matches(qm.Groups[1].Value, "#[0-9A-Fa-f]{6}")) penColours.Add(m.Value.ToUpperInvariant());
    foreach (var extra in new[] { "#3A3A38", "#2E7D6B" }) if (!penColours.Contains(extra)) penColours.Add(extra);     // Graphite and Teal: the pen-colour sheet's others
}
static Color Parse6(string hex) => Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
Console.WriteLine($"({penColours.Count} pen colours: the dial's QuickColors plus Graphite and Teal)");
Console.WriteLine();
Console.WriteLine("| paper | glyph ink | on flat | on grain peak | + opacity | + worst | pens outlined | outline ink | worst UNOUTLINED pen | worst outlined silhouette |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
int totalPairs = 0, totalOutlined = 0;
double worstGlyph = 99, worstPlus = 99, worstPenFree = 99, worstPenOut = 99;
string worstGlyphAt = "", worstPlusAt = "", worstPenFreeAt = "", worstPenOutAt = "";
foreach (var (name, pg) in papers)
{
    var flat = DiscFillOf(pg);
    var peak = DialRing.GrainAt(pg, PeakOf(pg));
    var ink = GlyphInkOf(pg);
    double gf = Ratio(ink, flat), gp = Ratio(ink, peak), gw = Math.Min(gf, gp);
    if (gw < worstGlyph) { worstGlyph = gw; worstGlyphAt = name; }
    if (gw < GlyphGate - 1e-9) Fail($"{name}: a neutral glyph {Hex(ink)} is {gw:F2}:1 on its disc (floor {GlyphGate}) - flat {gf:F2}, grain peak {gp:F2}");

    double po = PlusOf(pg);
    var plusInk = PageTheme.WithAlpha(DialRing.Discs(pg).Ink, (byte)Math.Round(255 * po));
    double pw = Math.Min(Ratio(Over(plusInk, flat), flat), Ratio(Over(plusInk, peak), peak));
    if (pw < worstPlus) { worstPlus = pw; worstPlusAt = name; }
    if (pw < GlyphGate - 0.005) Fail($"{name}: the empty cell's + is {pw:F2}:1 on its disc (floor {GlyphGate}) at {po * 100:0} % opacity");

    int outlined = 0; double freeWorst = 99, outWorst = 99; Color? oc = null;
    foreach (var hex in penColours)
    {
        var pen = Parse6(hex);
        var (fill, outline) = PenGlyphOf(pg, pen);
        totalPairs++;
        if (!(fill.R == pen.R && fill.G == pen.G && fill.B == pen.B)) Fail($"{name}: the pen {hex} is drawn in {Hex(fill)} - a pen glyph keeps the pen's own colour");
        double pf = Math.Min(Ratio(fill, flat), Ratio(fill, peak));
        if (outline is { } o)
        {
            outlined++; totalOutlined++; oc = o;
            double ow = Math.Min(Ratio(o, flat), Ratio(o, peak));
            outWorst = Math.Min(outWorst, ow);
            if (pf >= GlyphGate) Fail($"{name}: the pen {hex} already stands {pf:F2}:1 on the disc but was outlined - only a pen under {GlyphGate}:1 gets one");
            if (ow < GlyphGate) Fail($"{name}: the pen {hex} ({pf:F2}:1 on the disc) has an outline {Hex(o)} that is only {ow:F2}:1 on it");
        }
        else
        {
            freeWorst = Math.Min(freeWorst, pf);
            if (pf < GlyphGate) Fail($"{name}: the pen {hex} is {pf:F2}:1 on its disc with NO outline (floor {GlyphGate})");
        }
    }
    if (freeWorst < worstPenFree) { worstPenFree = freeWorst; worstPenFreeAt = name; }
    if (outWorst < worstPenOut) { worstPenOut = outWorst; worstPenOutAt = name; }
    Console.WriteLine($"| {name} | `{Hex(ink)}` | {gf:F2}:1 | {gp:F2}:1 | {po * 100:0} % | {pw:F2}:1 | {outlined} of {penColours.Count} | {(oc is { } c2 ? "`" + Hex(c2) + "`" : "-")} | {(freeWorst > 90 ? "-" : freeWorst.ToString("F2") + ":1")} | {(outWorst > 90 ? "-" : outWorst.ToString("F2") + ":1")} |");
}
Console.WriteLine();
Console.WriteLine($"  weakest neutral glyph {worstGlyph:F2}:1 ({worstGlyphAt}); weakest + {worstPlus:F2}:1 ({worstPlusAt}); weakest un-outlined pen {worstPenFree:F2}:1 ({worstPenFreeAt}); weakest outline {worstPenOut:F2}:1 ({worstPenOutAt})");
Console.WriteLine($"  {totalOutlined} of {totalPairs} (pen, paper) pairs need the outline; every one of the {totalPairs} reads at >= {GlyphGate}:1 either as its own colour or off its outline.");
Check(totalOutlined > 0 && totalOutlined < totalPairs, "some pens need the outline and some do not (it is conditional, not blanket)");
Console.WriteLine();

Console.WriteLine($"| paper | app theme | popped sector | vs the ring | vs the disc (flat / peak) | its label | label vs sector | the shell's own ink kept |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
double minPopRing = 99, minPopDisc = 99, minPopLabel = 99; string minPopRingAt = "", minPopDiscAt = "", minPopLabelAt = "";
int popKept = 0, popCases = 0;
foreach (var (name, pg) in papers)
{
    var flat = DiscFillOf(pg);
    var peak = DialRing.GrainAt(pg, PeakOf(pg));
    foreach (var (sname, shellOpt) in themeSources)
    {
        var r = RingOf(pg, shellOpt);
        var s = DialRing.ShellNow();
        var pop = r.PopFill;
        double vr = Ratio(pop, r.Backdrop), vd = Math.Min(Ratio(pop, flat), Ratio(pop, peak));
        double lw = Ratio(r.PopLabel, pop);
        bool kept = pop.Equals(s.OnSurface);
        popCases++; if (kept) popKept++;
        string at = $"{name}, {sname}";
        if (vr < minPopRing) { minPopRing = vr; minPopRingAt = at; }
        if (vd < minPopDisc) { minPopDisc = vd; minPopDiscAt = at; }
        if (lw < minPopLabel) { minPopLabel = lw; minPopLabelAt = at; }
        if (vr < PopGate - 1e-6) Fail($"{at}: the popped sector {Hex(pop)} stands only {vr:F2}:1 off the ring (floor {PopGate})");
        if (vd < PopGate - 1e-6) Fail($"{at}: the disc on the popped sector stands only {vd:F2}:1 off it (floor {PopGate}); this was 1.63:1 on Blueprint and 1.59:1 on Brown Paper in the screen run");
        if (lw < TextGate - 0.005) Fail($"{at}: the popped sector's label {Hex(r.PopLabel)} is {lw:F2}:1 on its fill (floor {TextGate})");
        Console.WriteLine($"| {name} | {sname} | `{Hex(pop)}` | {vr:F2}:1 | {vd:F2}:1 | `{Hex(r.PopLabel)}` | {lw:F2}:1 | {(kept ? "yes" : "no")} |{(vr < PopGate || vd < PopGate || lw < TextGate ? "  <- FAILS" : "")}");
    }
}
Console.WriteLine();
Console.WriteLine($"  weakest popped sector vs the ring {minPopRing:F2}:1 ({minPopRingAt}); vs the disc on it {minPopDisc:F2}:1 ({minPopDiscAt}); its label {minPopLabel:F2}:1 ({minPopLabelAt})");
Console.WriteLine($"  the shell's own ink (main's popped sector) is kept in {popKept} of {popCases} cases and replaced by the page's where it stands under {PopGate}:1 off the ring or the disc");
Console.WriteLine();

// ---- the colour arcs (U2) ---------------------------------------------------
double arcSpanFrac = Num(wheelSrc, @"const double ArcSpanFrac = ([\d.]+);", "ToolWheel.ArcSpanFrac");
double arcOverlap = Num(wheelSrc, @"const double ArcOverlapDeg = ([\d.]+);", "ToolWheel.ArcOverlapDeg");
double labelLine = Num(wheelSrc, @"const double LabelLine = ([\d.]+);", "ToolWheel.LabelLine");
var wheelArcs = CodeOf("src", "Quill", "Controls", "ToolWheel.cs");
#if NEGATIVE_ARC
arcSpanFrac = 0.58;                                             // 11.2 item 9: the middle 58 % of the slice
wheelArcs = wheelArcs.Replace("PenLineCap.Flat", "PenLineCap.Round");     // ... with round caps
#endif
double slice = 360.0 / slotCount;
double arcCover = slice * arcSpanFrac + arcOverlap;             // the angular extent one arc paints, in degrees
double labelR = ringIn + arcStroke + 1.2 + markBox + 1.4 + labelLine / 2;       // pinned in section 7
double bandOut = ringIn + arcStroke, labelInner = labelR - labelLine / 2;
Console.WriteLine("The colour arcs (owner ruling 2026-10-29, U2): each pen's arc fills its WHOLE slice edge to edge with FLAT caps; neighbours meet in one band.");
Console.WriteLine($"  slice {slice:0.##} deg; one arc paints {arcCover:F2} deg (span fraction {arcSpanFrac:0.##} + {arcOverlap:0.##} deg of overlap); the band is r {ringIn:F1}..{bandOut:F1}; the size digits' line box starts at r {labelInner:F1} (clear by {labelInner - bandOut:F1} DIP).");
Check(arcSpanFrac == 1.0, "the colour arc spans the whole slice: ArcSpanFrac is the literal 1.0 (it was 0.58)", $"{arcSpanFrac}");
Check(arcCover >= slice - 1e-9 && arcCover <= slice + 1.0, "so one arc covers the slice and a hair more: neighbouring arcs meet with no gap and overlap by under a degree", $"{arcCover:F2} deg for a {slice} deg slice");
Check(labelInner - bandOut >= 20.0, "the colour band stays at least 20 DIP clear of the size digits' line box (the reason the arc was ever shortened - a digit is centred on its slice's midline at r ~91, the band is at r 57..59)", $"{labelInner - bandOut:F1}");
Check(PinIn(wheelArcs, "private void BuildWheel()", "double half = Span * ArcSpanFrac / 2 + ArcOverlapDeg / 2;", "StrokeStartLineCap = PenLineCap.Flat,", "StrokeEndLineCap = PenLineCap.Flat,", "_rimArc[i] = p;").Ok
      && AbsentIn(wheelArcs, "private void BuildWheel()", "PenLineCap.Round").Ok, "the arcs have FLAT caps (square ends) and no round cap is left in BuildWheel");
Check(PinIn(wheelArcs, "private void BuildWheel()", "_seat[i] = s;", "_seatGrain[i] = gi;", "StrokeEndLineCap = PenLineCap.Flat,", "_rimArc[i] = p;", "_mark[i] = g;").Ok,
      "the colour arcs are built AFTER the discs and their grain and BEFORE the marks, so the band is painted over the discs (one stripe, popped slice included)");
Check(PinIn(wheelArcs, "private void BuildWheel()", "StartPoint = Pt(edge, RingIn + ArcStroke)").Ok,
      "each separator starts OUTSIDE the band (RingIn + ArcStroke): a separator never cuts the colour band");
Check(PinIn(wheelArcs, "public void Refresh()", "var arc = SlotColour(id);", "if (live && arc is { } c)", "_rimArc[i].Opacity = 1;", "else _rimArc[i].Opacity = 0;").Ok,
      "a slice with no colour (eraser, lasso, text, an empty cell, an unavailable one) leaves its arc invisible - nothing is painted for it");
Console.WriteLine();

// =====================================================================
// 4. THE SIZE
// =====================================================================
Console.WriteLine("== 4. THE SIZE: 70 % .. 160 %, the clamp, the pinch, touch mode, the stored default ==");
foreach (var (v, want) in new[] { (0.1, 0.70), (0.69, 0.70), (0.70, 0.70), (1.0, 1.0), (1.6, 1.6), (1.61, 1.6), (9.0, 1.6) })
    Check(Math.Abs(Clamp(v) - want) < 1e-9, $"clamp {v:0.##} -> {want:0.##}", $"got {Clamp(v)}");
// A pinch is proportional and parked at the ends.
Check(Math.Abs(PinchOf(1.0, 100, 150) - 1.5) < 1e-9, "a pinch from 100 % that opens the fingers by half asks for 150 %");
Check(Math.Abs(PinchOf(1.0, 100, 50) - 0.70) < 1e-9, "a pinch that halves the gap from 100 % is held at 70 % (half is 50 %)");
Check(Math.Abs(PinchOf(1.0, 100, 400) - 1.60) < 1e-9, "a pinch four times as wide from 100 % is held at 160 %", $"got {PinchOf(1.0, 100, 400)}");
Check(Math.Abs(PinchOf(0.7, 100, 1) - 0.70) < 1e-9, "fingers pinched together to a point park at 70 %", $"got {PinchOf(0.7, 100, 1)}");
Check(Math.Abs(PinchOf(1.3, 100, 100) - 1.3) < 1e-9, "fingers that have not moved leave the size alone");
Check(DialSize.FromPinch(1.2, 0, 50) == 1.2 && DialSize.FromPinch(1.2, 0.5, double.NaN) == 1.2, "two fingers on one point (no distance to scale from) ask for nothing");
{
    double a = 1.0; var seen = new List<double>();
    for (int step = 0; step <= 40; step++) { a = PinchOf(1.0, 100, 100 + step * 10); seen.Add(a); }
    bool monotone = true, within = true;
    for (int i = 1; i < seen.Count; i++) if (seen[i] < seen[i - 1] - 1e-12) monotone = false;
    foreach (var v in seen) if (v < 0.70 - 1e-9 || v > 1.60 + 1e-9) within = false;
    Check(monotone, "opening the fingers 40 steps never shrinks the dial (smooth, proportional)");
    Check(within, "every size on the way stays inside 70 %..160 %", $"max {seen.Max():F3}");
}
// Stored values.
Check(DialSize.FromStored(1.0) == 1.0, "a stored 1.0 is 100 %");
Check(DialSize.FromStored(0) == 1.0 && DialSize.FromStored(-2) == 1.0 && DialSize.FromStored(double.NaN) == 1.0 && DialSize.FromStored(double.PositiveInfinity) == 1.0,
      "a stored 0, a negative, NaN or infinity (a hand-edited file) is 100 %");
Check(DialSize.FromStored(4) == 1.60 && DialSize.FromStored(0.2) == 0.70, "a stored 4.0 or 0.2 is clamped to 160 % / 70 %");
{
    // What a lifted pinch writes (ToolWheel.EndPinch) and what the slider writes (SetUserScale): a whole percent, once, only on a change.
    var grow = CommitOf(1.0, 1.349);
    Check(grow.Changed && grow.Value == 1.35, "a pinch that ends at 134.9 % from 100 % is remembered as 135 %", $"{grow}");
    var shrink = CommitOf(1.35, 0.4);
    Check(shrink.Changed && shrink.Value == 0.70, "a pinch parked at the bottom is remembered as 70 %", $"{shrink}");
    var top = CommitOf(1.0, 9);
    Check(top.Changed && top.Value == 1.60, "a pinch parked at the top is remembered as 160 %", $"{top}");
    Check(!CommitOf(1.35, 1.3500000001).Changed && !CommitOf(1.0, 1.0).Changed && !CommitOf(1.6, 2.5).Changed,
          "a pinch that ends where the library already is writes nothing (float noise, no move, a clamp that lands on the stored size)");
    Check(CommitOf(1.0, 1.004).Changed == false && CommitOf(1.0, 1.006).Changed, "the stored size moves by whole percents: 100.4 % is still 100, 100.6 % is 101");
}
Check(DialSize.ForStore(1.2349999) == 1.23 && DialSize.ToPercent(1.234) == 123 && Math.Abs(DialSize.FromPercent(160) - 1.6) < 1e-12, "the slider's whole percents round-trip");

// How touch mode's 1.1 combines: it MULTIPLIES, on a window that fits it.
Console.WriteLine();
Console.WriteLine("  The size DRAWN (user x touch 1.1, held to the window; DialSize.Effective):");
Console.WriteLine("  | canvas | user size | touch off | touch on | window fits at most |");
Console.WriteLine("  |---|---|---|---|---|");
var hosts = new (string Name, double W, double H)[]
{
    ("2880x1800 px at 200 %, maximized, taskbar auto-hidden", 1440, 865),
    ("1920x1080 at 100 %, maximized", 1920, 997),
};
foreach (var (hn, w, h) in hosts)
    foreach (double u in new[] { 0.70, 1.0, 1.60 })
    {
        double off = DialSize.Effective(u, false, half, w, h, topInset, bottomReserve);
        double on = DialSize.Effective(u, true, half, w, h, topInset, bottomReserve);
        double fit = DialSize.FitScale(half, w, h, topInset, bottomReserve);
        Console.WriteLine($"  | {hn} | {u * 100:0} % | {off * 100:0.#} % | {on * 100:0.#} % | {fit * 100:0} % |");
        Check(Math.Abs(off - u) < 1e-9, $"{hn}: {u * 100:0} % is drawn at {u * 100:0} % with touch mode off", $"{off}");
        Check(Math.Abs(on - u * 1.1) < 1e-9, $"{hn}: {u * 100:0} % is drawn at {u * 110:0.#} % with touch mode on (x 1.1)", $"{on}");
    }
{
    // A window too small for the dial: never SMALLER than today's size (unless the user asked for smaller), never larger than fits.
    double w = 560, h = 420;
    double fit = DialSize.FitScale(half, w, h, topInset, bottomReserve);
    foreach (double u in new[] { 1.0, 1.6 })
    {
        double off = DialSize.Effective(u, false, half, w, h, topInset, bottomReserve);
        double on = DialSize.Effective(u, true, half, w, h, topInset, bottomReserve);
        Check(off >= 1.0 - 1e-9 && on >= 1.1 - 1e-9, $"a {w}x{h} window (fits {fit * 100:0} %): {u * 100:0} % is drawn {off * 100:0.#} % / {on * 100:0.#} % - never under today's 100 % / 110 %");
        Check(off <= Math.Max(1.0, fit) + 1e-9 && on <= Math.Max(1.1, fit) + 1e-9, $"a {w}x{h} window: not past what it fits");
    }
    double small = DialSize.Effective(0.7, true, half, w, h, topInset, bottomReserve);
    Check(Math.Abs(small - 0.77) < 1e-9, "the user's 70 % with touch mode is 77 % on a small window too (asked for smaller)", $"{small}");
}
Console.WriteLine();

// =====================================================================
// 4b. THE PINCH: which fingers count, and what the rest do
// =====================================================================
Console.WriteLine("== 4b. THE PINCH (DialPinch, the decisions ToolWheel takes about each finger) ==");
{
    // ToolWheel's shield only ever sees a press that starts ON the dial. A pinch
    // that starts on the page never reaches DialPinch, so InkSurface's zoom is
    // not in this model at all - that is the point, and section 7 pins that only
    // touch pointers are routed here.
    var q = new DialPinch();
    Check(DownOf(q, 5, null, false, 1.0) == PinchTake.Ordinary, "a finger with no first finger down is an ordinary press (tap, scrub, drag all unchanged)");
    q.Register(5, 100, 100);
    Check(!q.Active, "one finger down on the dial is no pinch");
    Check(q.Down(5, 100, 100, 5, true, 1.0) == PinchTake.Ordinary, "the same finger pressing again is an ordinary press");

    var a = new DialPinch(); a.Register(1, 100, 100);
    var take = DownOf(a, 2, 1, true, 1.0);
    Check(take == PinchTake.Started && a.Active, "a second finger on a resting first finger starts a pinch", take.ToString());
    // DownOf measures from (0,0); restart the pair at known points so the numbers below mean something.
    var m = new DialPinch(); m.Register(1, 100, 100);
    Check(m.Down(2, 200, 100, 1, true, 1.0) == PinchTake.Started, "(setup) a pair 100 apart");
    double up150 = m.Move(2, 250, 100) ?? double.NaN;
    Check(Math.Abs(up150 - 1.5) < 1e-9, "opening the fingers from 100 to 150 apart asks for 150 %", up150.ToString());
    double wide = m.Move(1, 50, 100) ?? double.NaN;
    Check(Math.Abs(wide - 1.6) < 1e-9, "moving the FIRST finger moves the size too: 200 apart is twice, held at 160 %", wide.ToString());
    Check(m.Move(9, 0, 0) == null, "a finger that is not one of the pair does not move the size");
    Check(m.Down(3, 0, 0, 1, true, 1.0) == PinchTake.Swallowed && m.Active, "a third finger is swallowed and the pinch goes on");

    // Which first fingers count as resting (ToolWheel.TryPinch asks DialPinch.FirstResting with its three flags).
    foreach (bool finger in new[] { true, false })
        foreach (bool dragMoved in new[] { true, false })
            foreach (bool scrub in new[] { true, false })
            {
                bool want = finger && !dragMoved && !scrub;
                var w = new DialPinch(); w.Register(1, 100, 100);
                var t = w.Down(2, 200, 100, 1, RestingOf(finger, dragMoved, scrub), 1.0);
                Check((t == PinchTake.Started) == want && (want || t == PinchTake.Swallowed),
                      $"a second finger while the first {(finger ? "is a finger" : "is a pen or mouse")}{(dragMoved ? ", is dragging the dial" : "")}{(scrub ? ", is scrubbing a value" : "")}: {(want ? "starts a pinch" : "is swallowed, no pinch")}", t.ToString());
            }
    var b = new DialPinch(); b.Register(1, 100, 100);
    var scrubbing = b.Down(2, 200, 100, 1, false, 1.0);
    Check(scrubbing == PinchTake.Swallowed && !b.Active, "a second finger while the first is scrubbing or dragging the dial is swallowed: no pinch, and it does not re-arm", scrubbing.ToString());

    // either finger lifting ends it; the other is ignored until it lifts
    var c = new DialPinch(); c.Register(1, 100, 100); c.Down(2, 200, 100, 1, true, 1.0); c.Move(2, 300, 100);
    var up1 = c.Up(1);
    Check(up1 == PinchLift.Ended && !c.Active, "lifting the first finger ends the pinch", up1.ToString());
    Check(c.IsRest(2) && c.Move(2, 400, 100) == null, "the finger still down is ignored (it can neither tap nor scrub nor resize)");
    Check(c.Down(3, 0, 0, null, false, 1.0) == PinchTake.Swallowed, "a new finger while the leftover finger is down is swallowed");
    Check(c.Up(2) == PinchLift.RestLifted && c.Fingers == 0, "when the leftover finger lifts, everything is forgotten");
    Check(c.Down(4, 0, 0, null, false, 1.0) == PinchTake.Ordinary, "and the dial takes ordinary presses again");

    var d = new DialPinch(); d.Register(1, 100, 100); d.Down(2, 200, 100, 1, true, 1.0);
    Check(d.Up(2) == PinchLift.Ended && d.IsRest(1), "lifting the SECOND finger ends it too, and the first becomes the leftover");
    var f = new DialPinch(); f.Register(1, 100, 100);
    Check(f.Down(2, 200, 100, 1, true, 1.0) == PinchTake.Started, "(setup) started");
    f.Cancel(2);
    Check(!f.Active && f.Fingers == 1, "a second finger that could not be captured is forgotten and the first goes on");
    var g = new DialPinch(); g.Register(1, 100, 100); g.Down(2, 200, 100, 1, true, 0.7);
    Check(Math.Abs((g.Move(2, 110, 100) ?? 99) - 0.70) < 1e-9, "from 70 %, pinching the fingers together stays at 70 %");
    var h2 = new DialPinch(); h2.Register(1, 100, 100); h2.Down(2, 200, 100, 1, true, 1.6);
    Check(Math.Abs((h2.Move(2, 1000, 100) ?? 99) - 1.60) < 1e-9, "from 160 %, spreading the fingers stays at 160 %");
}
Console.WriteLine();

// =====================================================================
// 4c. SETTINGS: the slider's words and contrast follow the Settings rules
// =====================================================================
Console.WriteLine("== 4c. SETTINGS' DIAL-SIZE SLIDER ON THE PANEL PLATE: its track, thumb and words ==");
{
    double worstRail = 99, worstFill = 99, worstInk = 99, worstCap = 99, worstOff = 99;
    string atRail = "", atFill = "", atInk = "", atCap = "", atOff = "";
    var accentWas = PageTheme.Accent;
    foreach (var (name, pg) in papers)
        foreach (var (sname, shellOpt) in themeSources)
        {
            PageTheme.Accent = Color.FromArgb(255, 0xD9, 0x77, 0x57);
            PageTheme.SetGrounds(shellOpt ?? pg, pg);
            var plate = Over(PageTheme.WithAlpha(PageTheme.Panel, 255), pg);
#if NEGATIVE_SETTINGS
            // the stock WinUI Slider on a light/dark plate: a mid grey rail, the system accent filled
            var rail = Over(Color.FromArgb(255, 0x8A, 0x8A, 0x8A), plate);
            var fill = Color.FromArgb(255, 0xBE, 0x68, 0x4C);
#else
            var rail = Over(PageTheme.PaneSliderRail, plate);
            var fill = Over(PageTheme.PaneSliderFill, plate);
#endif
            double rr = Ratio(rail, plate), rf = Ratio(fill, plate);
            double ri = Ratio(Over(PageTheme.OnPanel, plate), plate);
            double rc = Ratio(Over(CaptionInkOf(), plate), plate);
            double ro = Ratio(Over(OffInkOf(), plate), plate);
            if (ro < worstOff) { worstOff = ro; atOff = $"{name}, {sname}"; }
            string at = $"{name}, {sname}";
            if (rr < worstRail) { worstRail = rr; atRail = at; }
            if (rf < worstFill) { worstFill = rf; atFill = at; }
            if (ri < worstInk) { worstInk = ri; atInk = at; }
            if (rc < worstCap) { worstCap = rc; atCap = at; }
        }
    PageTheme.Accent = accentWas;
    Check(worstRail >= PageTheme.TrackTarget - 1e-9, $"the empty track is at least {PageTheme.TrackTarget}:1 on the plate on every paper and app theme", $"{worstRail:F3}:1 at {atRail}");
    Check(worstFill >= PageTheme.TrackTarget - 1e-9, $"the filled track and thumb are at least {PageTheme.TrackTarget}:1 on the plate", $"{worstFill:F3}:1 at {atFill}");
    Check(worstInk >= PageTheme.TextFloor, $"the label (the percentage) and the section words are at least {PageTheme.TextFloor}:1", $"{worstInk:F3}:1 at {atInk}");
    Check(worstCap >= TextGate, $"every caption in Settings (the Caption() helper and Adopt's caption role: PageTheme.OnPanelCaption, §59.3's rule; orchestrator default 7, accepted by the owner 2026-10-19) is at least {TextGate}:1 (a literal) on the panel on every paper and app theme", $"{worstCap:F3}:1 at {atCap}");
    Check(worstOff >= TextGate, $"OWNER RULING 2026-10-19: the field tags and every off state in Settings (OffInk = OnPanelCaption: a chip, an icon, a sub-tab, a circle's label) are at least {TextGate}:1 on the panel on every paper and app theme (worst {worstOff:F2}:1, {atOff}); they were OnPanelMuted, 3.03:1 on Blueprint", $"{worstOff:F3}:1 at {atOff}");
    double mutedWorst = 99; string mutedAt = "";
    foreach (var (name, pg) in papers)
        foreach (var (sname, shellOpt) in themeSources)
        {
            PageTheme.SetGrounds(shellOpt ?? pg, pg);
            var plate = Over(PageTheme.WithAlpha(PageTheme.Panel, 255), pg);
            double r = Ratio(Over(PageTheme.OnPanelMuted, plate), plate);
            if (r < mutedWorst) { mutedWorst = r; mutedAt = $"{name}, {sname}"; }
        }
    Console.WriteLine($"  weakest track {worstRail:F3}:1 ({atRail}); weakest filled part {worstFill:F3}:1 ({atFill}); Label ink {worstInk:F2}:1; this caption {worstCap:F2}:1 ({atCap})");
    Console.WriteLine($"  the helper every other caption in Settings uses WAS OnPanelMuted, {mutedWorst:F2}:1 at worst ({mutedAt}), under 4.5:1; it is OnPanelCaption now (orchestrator default 7, owner may overrule). Still OnPanelMuted, deliberately: a field tag beside an input and the off state of a chip or icon, which are not captions.");
}
Console.WriteLine();

// =====================================================================
// 4d. THE DIAL'S FLYOUT ANCHORS follow the live size
// =====================================================================
Console.WriteLine("== 4d. FLYOUT ANCHORS AT 70 / 100 / 160 % AND IN TOUCH MODE (DialReach: what ToolWheel anchors its flyouts, shield, bounds and clearance with) ==");
Console.WriteLine("The dial is DRAWN by a scale about its centre at the live scale; its shield is an ellipse laid out at 2 x PopOut x scale and NOT transformed, and a");
Console.WriteLine("flyout's Position is in the shield's own coordinates. Oracle: the on-screen point is centre + (wheel point - Half) x scale; the shield's corner is");
Console.WriteLine("centre - PopOut x scale (ToolWheel.PlaceAt, pinned in section 7). The Mouse-mode menu, the Shape and extra-command flyouts and the colour-picker");
Console.WriteLine("fallback open at the shield's centre; the assignment list opens on the pressed sector's mark.");
Console.WriteLine();
{
    var centres = new (double X, double Y)[] { (700.5, 410.25), (166.3, 301.7), (1273.9, 702.2) };
    var scalesUnderTest = new List<(string Name, double S)>
    {
        ("70 %", 0.70), ("100 %", 1.0), ("160 %", 1.60),
        ("100 % + touch (110 %)", 1.1), ("160 % + touch (176 %)", 1.76), ("70 % + touch (77 %)", 0.77),
    };
    foreach (var (hn, w, h) in hosts)
        foreach (double u in new[] { 0.70, 1.0, 1.60 })
            foreach (bool touch in new[] { false, true })
            {
                double eff = DialSize.Effective(u, touch, half, w, h, topInset, bottomReserve);
                string nm = $"{u * 100:0} %{(touch ? " + touch" : "")} on {w:0}x{h:0} (drawn {eff * 100:0.#} %)";
                scalesUnderTest.Add((nm, eff));
            }
    scalesUnderTest = scalesUnderTest.GroupBy(t => Math.Round(t.S, 6)).Select(g => g.First()).ToList();      // the two maximized canvases draw the same sizes
    Console.WriteLine("  | scale | shield side | mid-dial flyout lands this far from the dial's centre | sector flyouts, worst of 10 | the unscaled anchor was this far out (mid-dial / sector 0) |");
    Console.WriteLine("  |---|---|---|---|---|");
    int bad = 0;
    foreach (var (name, s) in scalesUnderTest)
    {
        double worstMid = 0, worstSlot = 0;
        foreach (var (cx, cy) in centres)
        {
            double rim = DialReach.Rim(popOut, s);
            double ox = cx - rim, oy = cy - rim;                             // _shield.Margin (ToolWheel.PlaceAt)
            var m = ShieldAnchor(s);
            worstMid = Math.Max(worstMid, Math.Sqrt((ox + m.X - cx) * (ox + m.X - cx) + (oy + m.Y - cy) * (oy + m.Y - cy)));
            for (int k = 0; k < slotCount; k++)
            {
                double bearing = ((sector0 + 360.0 / slotCount * k) % 360 + 360) % 360;
                double t = (bearing - 90) * Math.PI / 180;
                double wx = half + markR * Math.Cos(t), wy = half + markR * Math.Sin(t);
                var a = SlotAnchor(s, wx, wy);
                double tx = cx + (wx - half) * s, ty = cy + (wy - half) * s;       // the oracle: the render transform
                double e = Math.Sqrt((ox + a.X - tx) * (ox + a.X - tx) + (oy + a.Y - ty) * (oy + a.Y - ty));
                worstSlot = Math.Max(worstSlot, e);
                var hp = DialReach.HostPoint(cx, cy, half, s, wx, wy);
                if (Math.Abs(hp.X - tx) > 1e-9 || Math.Abs(hp.Y - ty) > 1e-9) { Fail($"{name}: DialReach.HostPoint disagrees with the render transform at sector {k}"); bad++; }
                // the sector's mark is inside the shield (the flyout opens on the dial)
                if (Math.Sqrt((a.X - rim) * (a.X - rim) + (a.Y - rim) * (a.Y - rim)) > rim + 1e-9) { Fail($"{name}: sector {k}'s anchor is outside the shield"); bad++; }
            }
        }
        double oldMid = Math.Sqrt(2) * popOut * Math.Abs(1 - s);
        double oldSlot0 = 0;
        {
            double t0 = (sector0 - 90) * Math.PI / 180;
            double wx = half + markR * Math.Cos(t0), wy = half + markR * Math.Sin(t0);
            double ux = wx - (half - popOut), uy = wy - (half - popOut);      // the first round's assignment anchor
            double cxx = popOut * s + (wx - half) * s, cyy = popOut * s + (wy - half) * s;       // where the mark is, in the shield's coordinates
            oldSlot0 = Math.Sqrt((ux - cxx) * (ux - cxx) + (uy - cyy) * (uy - cyy));
        }
        Console.WriteLine($"  | {name} | {2 * DialReach.Rim(popOut, s):F1} | {worstMid:F6} DIP | {worstSlot:F6} DIP | {oldMid:F1} / {oldSlot0:F1} DIP |");
        if (worstMid > 1e-6) { Fail($"{name}: the mid-dial flyout opens {worstMid:F2} DIP from the dial's centre"); bad++; }
        if (worstSlot > 1e-6) { Fail($"{name}: an assignment flyout opens {worstSlot:F2} DIP from its sector's mark"); bad++; }
    }
    Check(bad == 0, $"every dial flyout anchor lands on the dial at {scalesUnderTest.Count} sizes (70, 100, 160 %, touch mode, and what each maximized canvas draws), at 3 dial centres, for the middle and all {slotCount} sectors");

    // A7 (screen run, d321298): a MenuFlyout opens with its TOP-LEFT on the anchor, so its centre hangs half its width to the right (81 DIP for the 162-wide
    // Mouse-mode menu, 86 for the 172-wide Shape menu, at every size; spec <= 12). ToolWheel.CentreMenu measures the open menu and moves it by DialReach.MenuShift.
    // The model: a menu of each measured width whose left edge starts at the dot, at every size and dock, ends centred on the dot (<= 12 DIP; exact unless the
    // window holds it against an edge).
    static double MenuShiftOf(double left, double w, double cx, double winW)
    {
#if NEGATIVE_MENU
        return 0;                                               // the first round: the menu stays where ShowAt left it, top-left on the dot
#else
        return DialReach.MenuShift(left, w, cx, winW);
#endif
    }
    {
        int menuBad = 0, menuCases = 0; double worstMenu = 0;
        foreach (var (_, s) in scalesUnderTest)
            foreach (var (hn, cx, ww) in new[] { ("top-left dock", 10 + half * s, 1440.0), ("top-right dock", 1440 - 10 - half * s, 1440.0), ("top-centre dock", 720.0, 1440.0) })
                foreach (double mw in new[] { 81.0, 162.0, 172.0 })        // 162 and 172 are the widths the screen run measured (UIA px / 2: 81 and 86 DIP half-widths)
                {
                    double left = cx;                                       // ShowAt's top-left corner is on the dot
                    double dx = MenuShiftOf(left, mw, cx, ww);
                    double centre = left + dx + mw / 2;
                    bool held = left + dx <= 1e-9 || left + dx + mw >= ww - 1e-9;       // held against a window edge: cannot be centred
                    double err = Math.Abs(centre - cx);
                    menuCases++;
                    if (!held) worstMenu = Math.Max(worstMenu, err);
                    if (!held && err > 12) { menuBad++; Fail($"{hn} at {s * 100:0.#} %: a {mw}-wide menu is centred {err:F1} DIP from the dot (spec 12)"); }
                    if (left + dx < -1e-9 || left + dx + mw > ww + 1e-9) { menuBad++; Fail($"{hn} at {s * 100:0.#} %: the menu leaves the window"); }
                }
        Check(menuBad == 0, $"a menu opened on the dial is centred on the dot to within 12 DIP (worst {worstMenu:F6} DIP) and never leaves the window, at every size and dock ({menuCases} cases)");
        Check(Math.Abs(DialReach.MenuShift(300, 162, 300, 1440) + 81) < 1e-9 && Math.Abs(DialReach.MenuShift(300, 172, 300, 1440) + 86) < 1e-9,
              "the two measured menus move left by exactly the 81 and 86 DIP the screen run found them right of the dot");
        // The window holds a menu: a dot 20 DIP from the left edge would centre a 172-wide menu at -66, so it stops at 0 (shift -20); a dot 10 DIP from
        // the right edge stops it at 1440 - 172 (shift -162); a window narrower than the menu is not clamped (-86). Literals, so a mutant that drops the clamp goes red.
        Check(DialReach.MenuShift(20, 172, 20, 1440) == -20 && DialReach.MenuShift(1430, 172, 1430, 1440) == -162 && DialReach.MenuShift(100, 172, 100, 150) == -86,
              "a menu opened by a dot near a window edge is held inside the window (shift -20 at the left edge, -162 at the right), and a window narrower than the menu is not clamped");
    }
// A7, the colour wheel: its ring stood 5.5 to 6.1 DIP off the dot at 70 % and 110 % (within 0.3 at 100 % and 160 %). The anchor is the dot AS DRAWN:
// DialReach.DotAnchor takes the drawn dot over the layout maths when they differ by a hair and are still within one layout pass of each other.
{
    static (double X, double Y) AnchorOf(double mx, double my, double ex, double ey)
    {
#if NEGATIVE_DOT
        return (mx, my);                                          // the maths always: the first round
#else
        return DialReach.DotAnchor(mx, my, ex, ey);
#endif
    }
    int dotBad = 0; double worstDot = 0;
    // the screen run's offsets (DIP): 70 % (-5.2, -3.2), 110 % (-4.9, -2.4), 100 % (0.3, -0.1), 160 % (-0.3, 0.3): the maths point is wrong by that much from the dot as drawn
    foreach (var (sz, ox, oy) in new[] { (0.7, -5.2, -3.2), (1.1, -4.9, -2.4), (1.0, 0.3, -0.1), (1.6, -0.3, 0.3) })
    {
        double cx = 10 + 116.6 * sz, cy = 40 + 116.6 * sz;       // the dot as drawn
        var (ax, ay) = AnchorOf(cx + ox, cy + oy, cx, cy);        // the maths point is off by the measured amount
        double off = Math.Sqrt((ax - cx) * (ax - cx) + (ay - cy) * (ay - cy));
        // at 100 % and 160 % the two agree within a third of a DIP (0.3): the maths stays or the drawn dot is taken, either is within 1
        worstDot = Math.Max(worstDot, off);
        if (off > 1.0) { dotBad++; Fail($"at {sz * 100:0} %: the colour wheel is anchored {off:F2} DIP from the dot as drawn (spec 1)"); }
    }
    Check(dotBad == 0, $"the colour wheel's anchor is within 1 DIP of the dot as drawn at 70, 100, 110 and 160 % when the maths point is off by the screen run's offsets (worst {worstDot:F2} DIP)");
    var (sx, sy) = DialReach.DotAnchor(100, 100, 100.1, 100);
    Check(sx == 100 && sy == 100, "a drawn dot within a quarter DIP of the maths leaves the anchor where it is (a dial that already agrees is not touched)");
    var (tx, ty) = DialReach.DotAnchor(100, 100, 300, 100);
    Check(tx == 100 && ty == 100, "a drawn dot 200 DIP away is a layout pass that has not run yet, not the dot: the maths stays");
    Check(DialReach.DotAgree == 0.25 && DialReach.DotStale == 40, "DotAgree is 0.25 and DotStale 40 DIP");
}
    // default 9: the scrub preview's box follows the dial (the hoop drawn in it keeps its place around the ring)
    Console.WriteLine();
    Console.WriteLine($"  The scrub preview (a {previewBox:0} DIP box centred on the dial; the hoop is drawn 8 DIP inside its edge): how far the hoop's outer edge stands clear of the popped rim");
    Console.WriteLine("  | scale | rim | box | hoop clear of the rim | was (fixed 420 DIP box) |");
    Console.WriteLine("  |---|---|---|---|---|");
    foreach (double s in new[] { 0.70, 0.77, 1.0, 1.1, 1.6, 1.76 })
    {
        double rim = DialReach.Rim(popOut, s), side = PreviewSideOf(s);
        double hoopClear = side / 2 - 8 - rim, was = previewBox / 2 - 8 - rim;
        Console.WriteLine($"  | {s * 100:0.#} % | {rim:F1} | {side:F0} | {hoopClear:F1} DIP | {was:F1} DIP |");
        Check(Math.Abs(side / 2 / rim - previewBox / 2 / popOut) < 1e-9, $"at {s * 100:0.#} % the preview box keeps its proportion to the rim ({side:F0} DIP for a {rim:F1} DIP rim)");
        Check(hoopClear >= 40, $"at {s * 100:0.#} % the hoop's outer edge stands at least 40 DIP clear of the popped rim", $"{hoopClear:F1} DIP");
    }
    // the same single rule serves the shield, Bounds, Disc and the colour wheel's clearance
    foreach (double s in new[] { 0.70, 1.0, 1.1, 1.6, 1.76 })
        Check(Math.Abs(DialReach.Rim(popOut, s) - popOut * s) < 1e-12 && DialReach.ShieldCentre(popOut, s).X == DialReach.Rim(popOut, s),
              $"the rim at {s * 100:0.#} % is PopOut x scale ({popOut * s:F1} DIP) and the shield's centre is one rim in");
}
Console.WriteLine();

// ---- A5 (screen run, d321298): the size is DRAWN, not only remembered and placed ----------------------------------------------
// After a relaunch the stored 135 % moved the slider and the dial's PLACEMENT but the dial was drawn at 100 %: SyncScale wrote the transform
// only when the size it computed CHANGED, and the size can already be the stored one while the transform is still 1.0. ToolWheel.SyncScale
// asks DialSize.NeedsDraw of the TRANSFORM on every call. The model below is that decision, run from a transform at its fresh value (1.0).
static bool NeedsDrawOf(double drawn, double want, double lastComputed)
{
#if NEGATIVE_DRAWN
    return Math.Abs(lastComputed - want) > 0.0005;              // the first round: compare with the last size computed, not with what is drawn
#else
    return DialSize.NeedsDraw(drawn, want);
#endif
}
Console.WriteLine("  A5: a relaunch draws the stored size (the transform starts at 1.0, the size is already the stored one):");
{
    int a5wrong = 0, a5cases = 0; string a5wrongAt = "";
    foreach (var (hn, w, h) in hosts)
        foreach (bool touch in new[] { false, true })
            for (int pct = 70; pct <= 160; pct++)
            {
                double want = DialSize.Effective(DialSize.FromStored(pct / 100.0), touch, half, w, h, topInset, bottomReserve);
                double drawn = 1.0;                                // a fresh ScaleTransform
                if (NeedsDrawOf(drawn, want, want)) drawn = want;      // _scale is ALREADY want when the transform is first reconciled
                a5cases++;
                if (Math.Abs(drawn - want) > 0.0005) { a5wrong++; if (a5wrongAt == "") a5wrongAt = $"{hn}, stored {pct} %, touch {touch}: drawn {drawn:F3} for {want:F3}"; }
            }
    Check(a5wrong == 0, $"the drawn scale equals the stored size (x touch 1.1, held to the window) for every whole percent 70..160 on both canvases, touch off and on ({a5cases} cases)", a5wrongAt);
    Check(!DialSize.NeedsDraw(1.35, 1.35) && !DialSize.NeedsDraw(1.35, 1.35004) && DialSize.NeedsDraw(1.35, 1.36) && DialSize.NeedsDraw(1.0, 1.35),
          "NeedsDraw is a half-thousandth tolerance on the transform itself");
}
Console.WriteLine();

// =====================================================================
// 5. PLACEMENT at 70 / 100 / 160 % at the maximized canvases
// =====================================================================
Console.WriteLine("== 5. PLACEMENT AT 70 / 100 / 160 %: docking, the dial inside the window, panes clear of the disc ==");
var docks = new (string Name, int Col, int Row)[]
{
    ("TopLeft", -1, -1), ("TopCentre", 0, -1), ("TopRight", 1, -1), ("RightCentre", 1, 0),
    ("BottomRight", 1, 1), ("BottomCentre", 0, 1), ("BottomLeft", -1, 1), ("LeftCentre", -1, 0),
};
// panes as ChromeBars registers them (id, width, natural height incl. plate padding), PlacementProof's.
var paneSrc = Src("src", "Quill", "Controls", "CanvasPane.cs");
double plateV = Num(paneSrc, @"PlatePadTop = ([\d.]+)", "CanvasPane.PlatePadTop") + Num(paneSrc, @"PlatePadBottom = ([\d.]+)", "CanvasPane.PlatePadBottom");
double paneMin = Num(barsSrc, @"const double PaneMinHeight = ([\d.]+);", "ChromeBars.PaneMinHeight");
var paneSpecs = new (string Id, double W, double H)[] { ("Layers", 320, 482 + plateV), ("Precision", 340, 420 + plateV), ("Comments", 320, 300 + plateV) };
static List<Box> Chrome(double w) => new() { new Box(10, 10, 260, 42), new Box(w - 10 - 340, 10, 340, 42) };
// An independent oracle, as PlacementProof's: the pane may not come within 10 DIP of the painted disc.
static bool UnderDial(Box b, Disc d)
{
    double hx = b.W / 2, hy = b.H / 2, mx = b.X + hx, my = b.Y + hy;
    double dx = Math.Max(Math.Abs(d.Cx - mx) - hx, 0), dy = Math.Max(Math.Abs(d.Cy - my) - hy, 0);
    double reach = d.R + 10;
    return dx * dx + dy * dy < reach * reach - 1e-6;
}
static bool Feasible(double pw, double ph, double w, double h, Disc d)
{
    for (double y = 14; y + ph <= h - 14 + 1e-9; y += 2)
        for (double x = 14; x + pw <= w - 14 + 1e-9; x += 2)
            if (!UnderDial(new Box(x, y, pw, ph), d)) return true;
    return false;
}

int cases = 0, clear = 0, infeasible = 0, offWindow = 0, shrunk = 0;
foreach (var (hn, w, h) in hosts)
{
    foreach (double user in new[] { 0.70, 1.00, 1.60 })
    {
        foreach (bool touch in new[] { false, true })
        {
            double eff = DialSize.Effective(user, touch, half, w, h, topInset, bottomReserve);
            foreach (var (dname, col, row) in docks)
            {
                var (cx, cy) = PanelPlacement.DialDockCentre(col, row, w, h, half * eff, topInset, bottomReserve);
                // the painted rim (the popped sector) must lie inside the window
                double rim = popOut * eff;
                bool inside = cx - rim >= -0.01 && cy - rim >= -0.01 && cx + rim <= w + 0.01 && cy + rim <= h + 0.01;
                if (!inside) { offWindow++; Fail($"{hn}, {user * 100:0} %{(touch ? " + touch" : "")}, dock {dname}: the dial's rim runs off the window - centre ({cx:F1},{cy:F1}) rim {rim:F1} in {w}x{h}"); }
                // the dock keeps the dial clear of the chrome above and the mode bar below too
                if (row < 0 && cy - half * eff < topInset + DialSize.DockPad - 0.01) Fail($"{hn}, {user * 100:0} %, dock {dname}: the footprint runs under the chrome");
                if (row > 0 && cy + half * eff > h - bottomReserve - DialSize.DockPad + 0.01) Fail($"{hn}, {user * 100:0} %, dock {dname}: the footprint runs under the mode bar");
#if NEGATIVE_PANE
                var dial = new Disc(cx, cy, popOut);                // a pane that still clears the 100 % disc
#else
                var dial = new Disc(cx, cy, popOut * eff);          // ToolWheel.Disc: PopOut * _scale
#endif
                var chrome = Chrome(w);
                var placed = new List<Box>();
                foreach (var (id, pw, ph) in paneSpecs)
                {
                    var want = new Box(14, Math.Max(14, h - ph - 14), pw, ph);
                    var res = PanelPlacement.Place(want, w, h, chrome, placed, dial, Math.Min(ph, paneMin));
                    placed.Add(res.Box);
                    cases++;
                    // the oracle always judges against the REAL painted disc
                    var real = new Disc(cx, cy, popOut * eff);
                    bool under = UnderDial(res.Box, real);
                    bool can = Feasible(res.Box.W, Math.Min(ph, paneMin), w, h, real);
                    if (res.Box.H < ph - 0.5) shrunk++;
                    if (!can) { infeasible++; if (under) continue; }
                    if (under) Fail($"{hn}, {user * 100:0} %{(touch ? " + touch" : "")}, dock {dname}: {id} at ({res.Box.X:F0},{res.Box.Y:F0}) {res.Box.W:F0}x{res.Box.H:F0} is UNDER THE DIAL although the window could hold it clear");
                    else clear++;
                }
            }
        }
    }
}
Console.WriteLine($"  {cases} pane placements ({hosts.Length} maximized canvases x 3 sizes x touch off/on x 8 docks x 3 panes): {clear} clear of the dial,");
Console.WriteLine($"  {infeasible} where no position in the window keeps a pane of minimum height off the dial (not gated: the window cannot), {shrunk} placed shorter than natural.");
Check(offWindow == 0, $"the dial's rim stays inside the window at every size, dock and canvas (160 % x touch 1.1 included)");
foreach (var (hn, w, h) in hosts)
{
    var (cx, cy) = PanelPlacement.DialDockCentre(-1, -1, w, h, half * 1.6, topInset, bottomReserve);
    Console.WriteLine($"  {hn}: dial at 160 %, TopLeft: centre ({cx:F1},{cy:F1}), rim {popOut * 1.6:F1}; at 70 %: centre {PanelPlacement.DialDockCentre(-1, -1, w, h, half * 0.7, topInset, bottomReserve)}");
}
Console.WriteLine();

// =====================================================================
// 6. PERSISTENCE: the new Library field
// =====================================================================
Console.WriteLine("== 6. THE NEW LIBRARY FIELD: absent = today's size, and it round-trips ==");
{
    var opts = new JsonSerializerOptions { WriteIndented = false };      // LibraryStore.Opts
    const string older = "{\"Notebooks\":[],\"TouchMode\":true,\"DialAnchor\":\"TopRight\",\"PenDock\":\"Right\",\"Theme\":\"Dark\"}";
    var lib = JsonSerializer.Deserialize<Library>(older, opts)!;
    Check(lib.DialScale == 1.0 && DialSize.FromStored(lib.DialScale) == 1.0, "a library.json written before the field loads at 100 %");
    Check(lib.TouchMode && lib.DialAnchor == "TopRight" && lib.PenDock == "Right" && lib.Theme == "Dark", "and its other fields are what they were");
    lib.DialScale = DialSize.ForStore(1.349);
    string json = JsonSerializer.Serialize(lib, opts);
    var back = JsonSerializer.Deserialize<Library>(json, opts)!;
    Check(json.Contains("\"DialScale\":1.35") && back.DialScale == 1.35, "a size of 135 % is written and read back exactly", json.Length > 0 ? Regex.Match(json, "\"DialScale\":[^,}]*").Value : "");
    var fresh = new Library();
    Check(fresh.DialScale == 1.0, "a fresh Library is 100 %");
    foreach (var (txt, want) in new[] { ("0", 1.0), ("-1", 1.0), ("400", 1.6), ("0.1", 0.7), ("1.25", 1.25) })
    {
        var l = JsonSerializer.Deserialize<Library>("{\"DialScale\":" + txt + "}", opts)!;
        Check(Math.Abs(DialSize.FromStored(l.DialScale) - want) < 1e-9, $"a hand-edited DialScale of {txt} is read as {want:0.##}");
    }
    var store = Src("src", "Quill", "Services", "LibraryStore.cs");
    var fields = Regex.Match(store, @"SettingFields\s*=\s*\{(.*?)\};", RegexOptions.Singleline).Groups[1].Value;
    Check(fields.Contains("\"DialScale\""), "LibraryStore.SettingFields lists DialScale (it rides settings.json beside the other settings)");
    Check(!Regex.IsMatch(Src("src", "Quill", "Services", "LibraryStore.cs"), "RenamedSettings[^;]*DialScale"), "no key was renamed: an older settings.json simply lacks it, and ApplySettings skips a missing key");
}
Console.WriteLine();

// =====================================================================
// 7. SOURCE PINS - deletion and gross edits only
// =====================================================================
// Every occurrence of PopOut in ToolWheel's code, accounted for. A new bare PopOut (an unscaled radius, the first round's defect and the
// reviewer's P11 / P12 / P13 / P18 mutants) leaves the sum short or long and this goes red. Pins catch deletion and gross edits only.
static (bool Ok, string Why) PopOutAllowlist(string code)
{
    var known = new (string Frag, int Uses)[]
    {
        ("private const double PopOut = 1.19 * R;", 1),
        ("private const double Half = PopOut + 16;", 1),
        ("_shield = HitCircle(PopOut * 2);", 1),                                   // the construction-time size; PlaceAt resizes it
        ("DialReach.Rim(PopOut, _scale)", 1),
        ("DialReach.ShieldCentre(PopOut, _scale)", 1),
        ("DialReach.ShieldPoint(PopOut, Half, _scale, at.X, at.Y)", 1),
        ("double push = act ? (PopOut - RingOut) / 2 : 0;", 1),                    // wheel-canvas geometry, scaled by the transform
        ("double from = RingOut / PopOut;", 1),
        ("double dB = k / PopOut * 180 / Math.PI;", 1),
        ("Pt(b0, PopOut - k)", 1), ("Pt(b0 + dB, PopOut)", 1), ("Pt(b1 - dB, PopOut)", 1), ("Size(PopOut, PopOut)", 2), ("Pt(b1, PopOut - k)", 1),
        ("if (r <= PopOut + 2)", 1),                                               // Aim: r is already divided by the scale
    };
    int total = Count(code, "PopOut"), seen = 0;
    foreach (var (frag, uses) in known) seen += Count(code, frag) * uses;
    int rim = Count(code, "DialReach.Rim(PopOut, _scale)");
    if (rim != 7) return (false, $"expected 7 scaled rims (Disc, PlaceAt, three colour-wheel clearances, Bounds, the probe string), found {rim}");
    return seen == total ? (true, "") : (false, $"{total} PopOut occurrences in the code, {seen} accounted for - a size on screen written with a bare PopOut?");
}

Console.WriteLine("== 7. SOURCE PINS (deletion and gross edits only; they prove NO wiring - the maximized SCREEN RUN is the wiring gate) ==");
{
    var wheel = CodeOf("src", "Quill", "Controls", "ToolWheel.cs");
#if NEGATIVE_BAKE
    wheel = wheel.Replace("if(root==null)return;", "");        // D2: bake at the first Refresh, before the scale is known
#endif
    var settings = CodeOf("src", "Quill", "Controls", "SettingsWindow.cs");
    var main = CodeOf("src", "Quill", "MainWindow.xaml.cs");
    var pins = new List<(string What, (bool Ok, string Why) R)>
    {
        ("SettingsWindow.BuildToolSetup has a 70..160 dial-size slider on the pane slider's track, enabled only with Wheel, live through SetDialScale, with a reset",
            PinIn(settings, "private UIElement BuildToolSetup()",
                  "if (_h.DialScale != null && _h.SetDialScale != null)",
                  "SubHead(\"Dial size\")",
                  "ChromeUi.PaneSlider(new Slider",
                  "Minimum = 70, Maximum = 160, StepFrequency = 1",
                  "IsEnabled = dialActive",
                  "_h.SetDialScale!(DialSize.FromPercent(pct));",
                  "box.Children.Add(slider);",
                  "Chip(\"Reset to 100%\", false, () => slider.Value = 100);",
                  "reset.IsEnabled = dialActive;",
                  "box.Children.Add(reset);")),
        ("SettingsWindow's words on that slider: the heading and percentage are Settings' own (OnPanel), the caption is PageTheme.OnPanelCaption (§59.3)",
            PinIn(settings, "private UIElement BuildToolSetup()", "var note = Caption(dialActive", "note.Foreground = B(PageTheme.OnPanelCaption);", "var readout = Label(percent + \"%\");")),
        ("SettingsWindow answers a pinch by rebuilding Tool Setup, and never writes DialScale itself",
            (Count(settings, "_h.DialScaleChanged?.Invoke(_ => { if (IsOpen) Touch(\"Tool Setup\"); });") == 1
             && Count(settings, ".DialScale =") == 0, "")),
        ("MainWindow hands Settings the dial's own size, setter and pinch event",
            (Count(main, "DialScale = () => _toolWheel?.UserScale ?? DialSize.Default,") == 1
             && Count(main, "SetDialScale = v => _toolWheel?.SetUserScale(v),") == 1
             && Count(main, "DialScaleChanged = cb => { if (_toolWheel != null) _toolWheel.ScaleChanged += cb; },") == 1, "")),
        ("ToolWheel.Refresh reads the RING from DialRing.Ring (the shell, main's look) and the DISCS from DialRing.Discs (the page), then paints fill, hover, edge, separators and labels from the ring",
            PinIn(wheel, "public void Refresh()",
                  "var pg = PageGround;",
                  "var ring = DialRing.Ring(pg, DialRing.ShellNow());",
                  "var disc = DialRing.Discs(pg);",
                  "var ringFill = ring.Fill;",
                  "var hoverFill = ring.Hover;",
                  "_ringEdge.Stroke = new SolidColorBrush(ring.Edge);",
                  "_sep[i].Stroke = new SolidColorBrush(ring.Separator);",
                  "_label[i].Foreground = new SolidColorBrush(act ? ring.PopLabel : ring.Ink);",
                  "SyncGrain(PageGround);")),
        ("ToolWheel.Refresh puts every live cell on a disc in DialRing's exact page colour, the neutral glyph in the page's ink, a pen glyph through DialRing.PenGlyph with its outline, the + at its opacity, the popped sector in the ring's PopFill",
            (PinIn(wheel, "public void Refresh()", "bool seated = live;", "_seat[i].Fill = new SolidColorBrush(disc.Fill);", "_seat[i].Opacity = seated ? 1 : 0;").Ok
             && PinIn(wheel, "public void Refresh()", "Color fg = disc.Ink;", "Color? iconOutline = null;", "(fg, iconOutline) = DialRing.PenGlyph(pg, SafeInk(iconPen.Color));", "var art = SlotArt(id, fg, iconOutline);").Ok
             && PinIn(wheel, "public void Refresh()", "double a = live ? (empty ? disc.PlusOpacity : 1) : 0;").Ok
             && PinIn(wheel, "public void Refresh()", "_pop.Fill = new SolidColorBrush(ring.PopFill);").Ok
             && AbsentIn(wheel, "public void Refresh()", "PagePlate.Seat(", "SeatFor()", "PagePlate.RingFill", "seatPlate", "seatInk", "PenColourInIcon", "look.").Ok
             && Count(wheel, "SeatFor") == 0 && Count(wheel, "PenColourInIcon") == 0, "a disc is not the page's exact colour, or a glyph is keyed to a seat tone / the shell again, or the old pen-colour switch is back")),
        ("ToolWheel.SlotArt and PenStrokeMark hand the outline to Icons.Mark (a second stroked copy behind the silhouette), 1.2 grid units thick",
            (PinIn(wheel, "private FrameworkElement? SlotArt(string id, Color fg, Color? outline = null)", "if (PenOf(id) is { } pen) return PenStrokeMark(pen, fg, outline);").Ok
             && PinIn(wheel, "private static FrameworkElement? PenStrokeMark(PenPreset p, Color fg, Color? outline = null)", "Icons.Mark(Icons.PenStroke(p.Pen), fg, MarkBox, outline: outline, outlineThickness: OutlineThickness)").Ok
             && Count(wheel, "private const double OutlineThickness = 1.2;") == 1, "")),
        ("ToolWheel.BuildWheel gives every disc a grain image of its own size on the disc's own transform, and no ring-sized grain image is left",
            (PinIn(wheel, "private void BuildWheel()", "_seat[i] = s;", "Width = SeatSize, Height = SeatSize, Stretch = Stretch.Fill,", "RenderTransform = _seatT[i]", "_seatGrain[i] = gi;").Ok
             && Count(wheel, "_grain.") == 0 && Count(wheel, "private readonly Image _grain ") == 0, "")),
        ("ToolWheel.SyncGrain bakes at the display's rasterization scale, ONLY once the XamlRoot (and so the scale) is known (D2), once per colour and size, not mid-pinch, and re-bakes when the root's scale changes",
            PinIn(wheel, "private void SyncGrain(Color ground)",
                  "if (_pinchUser != null) return;",
                  "var root = _host.XamlRoot;",
                  "if (root == null) return;",
                  "root.Changed +=",
                  "rs = root.RasterizationScale;",
                  "int px = (int)Math.Round(SeatSize * _scale * rs);",
                  "foreach (var g in _grains) if (g.Colour == colour && g.Px == px)",
                  "DialRing.BakeDisc(ground, px)",
                  "foreach (var im in _seatGrain) im.Source = bmp;")),
        ("ToolWheel.Refresh paints a sector at full opacity (the ring is never a hole) and washes only a live one",
            PinIn(wheel, "public void Refresh()", "bool hover = _hoverSlot == i && !act && live;", "_sector[i].Opacity = 1;")),
        ("ToolWheel.SyncScale writes the transform whenever it is not at the size (A5), asking DialSize.NeedsDraw of the transform itself, and Drop's animation holds nothing over later writes",
            (PinIn(wheel, "private bool SyncScale()", "var st = (ScaleTransform)_wheel.RenderTransform;",
                   "if (DialSize.NeedsDraw(st.ScaleX, _scale) || DialSize.NeedsDraw(st.ScaleY, _scale))", "st.ScaleX = st.ScaleY = _scale;", "return DialSize.NeedsDraw(was, _scale);").Ok
             && PinIn(wheel, "private void Drop()", "FillBehavior = FillBehavior.Stop").Ok, "")),
        ("ToolWheel.SyncScale sizes the dial through DialSize: the user's size (or a pinch in flight), touch mode, the window",
            PinIn(wheel, "private bool SyncScale()",
                  "double user = _pinchUser ?? DialSize.FromStored(lib.DialScale);",
                  "_scale = DialSize.Effective(user, lib.TouchMode, Half,",
                  "_host.ActualWidth, _host.ActualHeight, _topInset, BottomReserve);")),
        ("ToolWheel names no literal 1.1 for the dial's size any more (touch mode's factor is DialSize.TouchFactor)",
            (Count(wheel, "TouchMode ? 1.1") == 0, "")),
        ("ToolWheel.Refresh re-places the dial when the size moves", PinIn(wheel, "public void Refresh()", "if (SyncScale()) Place();")),
        ("ToolWheel.Place takes the size first, so a window resize re-fits it", PinIn(wheel, "private void Place()", "SyncScale();", "PlaceAt(AnchorPoint(CurrentAnchor));", "AnnounceDisc();")),
        ("ToolWheel.Disc is still the painted rim at the LIVE scale (panes keep clear of what is drawn)",
            PinIn(wheel, "public PanelPlacement.Disc? Disc =>", "new PanelPlacement.Disc(_centre.X, _centre.Y, DialReach.Rim(PopOut, _scale))")),
        ("ToolWheel.PlaceAt lays the shield out at the rim (PopOut x scale) around the dial's centre",
            PinIn(wheel, "private void PlaceAt(Point centre)", "double rim = DialReach.Rim(PopOut, _scale);", "_shield.Width = _shield.Height = rim * 2;",
                  "_shield.Margin = new Thickness(cx - rim, cy - rim, 0, 0);")),
        ("ToolWheel.Bounds is the rim around the centre (the panels and the colour wheel's hub chrome read it)",
            PinIn(wheel, "public Rect Bounds", "double rim = DialReach.Rim(PopOut, _scale);", "return new Rect(_centre.X - rim, _centre.Y - rim, rim * 2, rim * 2);")),
        ("ToolWheel.ShieldAt opens at the shield's centre at the LIVE scale, not at PopOut",
            (PinIn(wheel, "private FlyoutShowOptions ShieldAt()", "var (x, y) = DialReach.ShieldCentre(PopOut, _scale);", "Position = new Point(x, y)").Ok
             && AbsentIn(wheel, "private FlyoutShowOptions ShieldAt()", "new Point(PopOut", "Position = new Point(PopOut").Ok, "ShieldAt is not exactly the scaled centre")),
        ("ToolWheel.ShowAssign opens on the pressed sector's mark at the LIVE scale (no raw Half - PopOut)",
            (PinIn(wheel, "private void ShowAssign(int slot)", "var at = Pt(SlotMid(slot), MarkR);", "DialReach.ShieldPoint(PopOut, Half, _scale, at.X, at.Y);",
                   "Position = new Point(ax, ay)").Ok
             && AbsentIn(wheel, "private void ShowAssign(int slot)", "Half - PopOut", "new Point(at.X").Ok, "ShowAssign anchors with an unscaled offset")),
        ("ToolWheel.DotRootPoint anchors on the dot as drawn: its own element's centre through the root transform, handed to DialReach.DotAnchor with the maths point (A7)",
            (PinIn(wheel, "public Point DotRootPoint()", "var p = t.TransformPoint(_centre);", "if (_dot.IsLoaded && _dot.ActualWidth > 0)",
                   "_dot.TransformToVisual(", "TransformPoint(new Point(_dot.ActualWidth / 2, _dot.ActualHeight / 2));",
                   "DialReach.DotAnchor(p.X, p.Y, q.X, q.Y);", "p = new Point(ax, ay);").Ok, "")),
        ("every ShowAt on the dial is a reviewed one: three open at ShieldAt() (ShowOnDial's menu and non-menu, the colour-picker fallback), one at the sector's mark",
            (Count(wheel, ".ShowAt(") == 4 && Count(wheel, ".ShowAt(_shield, ShieldAt())") == 3 && Count(wheel, "fly.ShowAt(_shield, new FlyoutShowOptions") == 1, "")),
        ("ToolWheel.ShowMouseModes and the extra-command flyouts (Shape) open through ShowOnDial, which has a MenuFlyout measured once open and centred on the dial by DialReach.MenuShift, and undoes the move on close (A7)",
            (PinIn(wheel, "private void ShowMouseModes()", "ShowOnDial(menu);").Ok
             && PinIn(wheel, "private void ShowOnDial(FlyoutBase fly)", "if (fly is MenuFlyout menu)", "menu.Opened += Opened;", "menu.ShowAt(_shield, ShieldAt());", "return;", "fly.ShowAt(_shield, ShieldAt());").Ok
             && PinIn(wheel, "private void CentreMenu(MenuFlyout menu)", "while (n != null && n is not MenuFlyoutPresenter)", "TransformToVisual(root)",
                      "DialReach.MenuShift(left, p.ActualWidth, DotRootPoint().X,", "p.RenderTransform = new TranslateTransform { X = was + dx };", "menu.Closed += Closed;").Ok
             && PinIn(wheel, "private void CentreMenu(MenuFlyout menu)", "p.RenderTransform = null;").Ok
             && Count(wheel, "ShowOnDial(xf)") == 1, "a menu is opened without being centred")),
        ("ToolWheel.PlaceAt sizes and centres the scrub preview's box from the live scale (default 9), and DrawPreview draws in that box",
            (PinIn(wheel, "private void PlaceAt(Point centre)", "double box = PreviewSide; _preview.Width = _preview.Height = box; _preview.Margin = new Thickness(cx - box / 2, cy - box / 2, 0, 0);").Ok
             && PinIn(wheel, "private double PreviewSide", "=> DialReach.PreviewBox(PreviewBox, _scale);").Ok
             && PinIn(wheel, "private void DrawPreview(CanvasControl sender, CanvasDrawEventArgs args)", "double side = PreviewSide;", "var centre = new Vector2((float)side / 2, (float)side / 2);",
                      "Math.Clamp(er, 8, side / 2 - 12)", "float outer = (float)side / 2 - Edge;").Ok
             && Count(wheel, "PreviewBox") == 5, "the preview's box is the constant again somewhere (PreviewBox appears in the declaration, the construction (x2) and PreviewSide (x2) only)")),
        ("every Settings caption is OnPanelCaption: the Caption() helper and Adopt's caption role; OnPanelMuted is left on exactly one text (a field tag)",
            (PinIn(settings, "private static Color CaptionInk", "=> PageTheme.OnPanelCaption;").Ok
             && PinIn(settings, "private TextBlock Caption(string t) => new()", "FontSize = T(CaptionSize), Foreground = B(CaptionInk),").Ok
             && PinIn(settings, "private void Adopt(DependencyObject? node)", "t.Foreground = B(caption ? CaptionInk : Ink);").Ok
             && Count(settings, "Foreground = B(Muted)") == 0 && PinIn(settings, "private TextBlock FieldTag(string t) => new()", "Foreground = B(OffInk),").Ok,
             "a caption or field tag is OnPanelMuted again")),
        ("OWNER RULING 2026-10-19: OffInk is OnPanelCaption, and every off state in Settings (sub-tab, surface icons, eraser/mouse/finger cells, circle labels) is `on ? Ink : OffInk`; OnPanelMuted is left on the disabled things only (a disabled label, the disabled tap-and-hold marks, the toggle's off track)",
            (PinIn(settings, "private static Color OffInk", "=> PageTheme.OnPanelCaption;").Ok
             && Count(settings, "? Ink : OffInk") == 8 && Count(settings, "? Ink : Muted") == 1
             && Count(settings, "Icons.Mark(glyph, Muted, 30") == 1 && Count(settings, "PageTheme.WithAlpha(Muted, 115)") == 1
             && PinIn(settings, "private static Color Muted", "=> PageTheme.OnPanelMuted;").Ok,
             "an off state went back to Muted, or a disabled one to OffInk")),
        ("MarkR is the expression the harness measures with", (Count(wheel, "private const double MarkR = RingIn + ArcStroke + 1.2 + MarkBox / 2;") == 1, "")),
        ("every PopOut in ToolWheel's code is a known use: the geometry constants, the pop, the initial shield, and ONLY the scaled DialReach calls for anything that is a size on screen",
            PopOutAllowlist(wheel)),
        ("ToolWheel.AnchorPoint docks at the live half-footprint", PinIn(wheel, "private Point AnchorPoint(DialAnchor a)", "PanelPlacement.DialDockCentre(col, row, w, h, Half * _scale, _topInset, BottomReserve);")),
        ("ToolWheel.PlacePopover leans on the live scale", PinIn(wheel, "private void PlacePopover()", "_centre.X - DiscR * 0.8 * _scale - ValuePopover.W", ": _centre.X + DiscR * 0.8 * _scale;")),
        ("ToolWheel.OnPressed routes only FINGERS to the pinch, before it arms (a mouse or pen never pinches)",
            PinIn(wheel, "private void OnPressed(object sender, PointerRoutedEventArgs e)",
                  "bool finger = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch;",
                  "if (finger && TryPinch(e, pt.Position)) return;",
                  "bool got;",
                  "_firstTouch = finger;",
                  "if (finger) _pinch.Register(")),
        ("ToolWheel.TryPinch asks DialPinch, captures the second finger and ends the first finger's gesture",
            PinIn(wheel, "private bool TryPinch(PointerRoutedEventArgs e, Point at)",
                  "_pinch.Down(", "_shield.CapturePointer(e.Pointer)", "_assign.Stop();", "_dragProp = null;", "_popover.Close();", "_pinchUser = _pinch.Scale;")),
        ("ToolWheel.OnMoved lets a pinch resize before anything else and ignores the leftover finger",
            PinIn(wheel, "private void OnMoved(object sender, PointerRoutedEventArgs e)",
                  "_pinch.Move(", "if (_pinch.Active)", "UpdatePinch(scale);", "if (_pinch.IsRest(movedId)) return;")),
        ("ToolWheel.UpdatePinch resizes live without announcing (panes move once, on release)",
            AbsentIn(wheel, "private void UpdatePinch(double scale)", "Place();", "AnnounceDisc", "Refresh();", "_h.Save")),
        ("ToolWheel.OnReleased and OnLost end a pinch through EndPinch",
            (PinIn(wheel, "private void OnReleased(object sender, PointerRoutedEventArgs e)", "switch (_pinch.Up(e.Pointer.PointerId))", "case PinchLift.Ended: EndPinch(pinchScale, e); return;").Ok
             && PinIn(wheel, "private void OnLost(object sender, PointerRoutedEventArgs e)", "switch (_pinch.Up(e.Pointer.PointerId))", "case PinchLift.Ended: EndPinch(lostScale, null); return;").Ok, "")),
        ("ToolWheel.EndPinch remembers a whole percent once, then places, repaints (bakes the grain) and announces once",
            PinIn(wheel, "private void EndPinch(double scale, PointerRoutedEventArgs? e)",
                  // one contiguous run: nothing can be slipped between the decision and the write (the reviewer's P7 was a line in between)
                  "var (v, changed) = DialSize.Commit(lib.DialScale, scale); _pinchUser = null; if (changed) { lib.DialScale = v; try { _h.Save(); } catch { } }",
                  "SyncScale(); Place(); Refresh();", "if (changed) ScaleChanged?.Invoke(v);")),
        ("ToolWheel.Shut forgets every finger and drops an unsaved pinch", PinIn(wheel, "private void Shut()", "_pinch.Reset(); _pinchUser = null;")),
        ("ToolWheel.SetUserScale writes the library only on a change, then re-lays the dial out live",
            PinIn(wheel, "public void SetUserScale(double scale)",
                  "var (v, changed) = DialSize.Commit(lib.DialScale, scale); if (changed) { lib.DialScale = v; try { _h.Save(); } catch { } } if (_on) { Place(); Refresh(); }")),
        ("ToolWheel.TryPinch asks DialPinch.FirstResting with the three flags, in one statement, before it asks DialPinch.Down",
            PinIn(wheel, "private bool TryPinch(PointerRoutedEventArgs e, Point at)",
                  "bool resting = DialPinch.FirstResting(_firstTouch, _dragMoved, _scrubbing);",
                  "var take = _pinch.Down(id, at.X, at.Y, _pressed ? _pointer : null, resting,")),
        ("ToolWheel.Aim divides by the live scale", PinIn(wheel, "private (Zone Z, int Index) Aim(Point p)", "double dx = (p.X - _centre.X) / _scale, dy = (p.Y - _centre.Y) / _scale;")),
    };
    foreach (var (what, (ok, why)) in pins)
    {
        Console.WriteLine($"    {(ok ? "PASS" : "FAIL")}  {what}{(ok || why.Length == 0 ? "" : "  :: " + why)}");
        if (!ok) failed = true;
    }
}
Console.WriteLine();

if (failed)
{
    Console.WriteLine("RESULT: FAILED");
    Console.Error.WriteLine("DialProof FAILED - see the FAIL lines above.");
    return 1;
}
Console.WriteLine("RESULT: PASS");
return 0;
