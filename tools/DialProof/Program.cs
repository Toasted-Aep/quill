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
// §60 (the owner's rulings of 2026-09-29, "Dial, menus, pen row"), part A:
// THE RADIAL DIAL. Measured against the SHIPPED arithmetic: DialRing.cs and
// DialSize.cs are compiled in, not copied.
//
//   1. THE RING  every tool sector is the page's own colour, opaque, plus a
//                fine still single-colour grain of 4.0 L* peak-to-peak, on
//                the nine papers and the default page. Measured on the BAKED
//                BITMAP the app lays over the ring, at 200 % and at 160 % x
//                200 %.
//   2. THE CUES  the ring still reads as ten buttons: the hover step, the
//                separators, the outer hairline, the size labels, and the
//                + of an empty cell - on every paper x both app themes x
//                ThemeSource Page.
//   3. SEATS AND THE POPPED SECTOR  not changed by the ruling; what they now
//                stand on / against is REPORTED (not gated) - see section 3.
//   4. THE SIZE  70 % .. 160 %, the clamp, the pinch, how touch mode's 1.1
//                combines, the stored default.
//   5. PLACEMENT at 70 / 100 / 160 % at the maximized canvases (2880x1800 at
//                200 % and 1920x1080 at 100 %): docking, the dial inside the
//                window, panes clear of the disc.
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
// THE PRE-RULING RING, restated for the negative controls (and as the "before"
// column). §7 / §1.1: transparent on a dark ground, a light grey mixed from the
// SHELL's tokens on a light one; the hover wash the old comments measured, keyed
// to the shell's ink.
// =====================================================================
(Color Fill, bool Opaque) RingFillOf(Color page, Color shell)
{
#if NEGATIVE_RING
    // THE PRE-RULING RING (§7): transparent on a dark ground, the shell's grey on a light one.
    PageTheme.SetGrounds(shell, page);
    if (PageTheme.IsDark) return (Color.FromArgb(0, 0, 0, 0), false);
    return (PagePlate.RingFill(PageTheme.Surface, PageTheme.Ground), true);
#else
    var f = DialRing.Fill(page);
    return (f, f.A == 255);
#endif
}

int PeakOf(Color page)
{
#if NEGATIVE_GRAIN
    return 0;                     // a flat ring: no tooth at all
#else
    return DialRing.For(page).PeakAlpha;
#endif
}

Color HoverOf(Color page, Color shell)
{
#if NEGATIVE_HOVER
    // the old wash: the SHELL's ink at 10 % over whatever the ring is
    PageTheme.SetGrounds(shell, page);
    return Over(PageTheme.WithAlpha(PageTheme.OnSurface, 26), DialRing.Fill(page));
#else
    return DialRing.For(page).Hover;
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
Console.WriteLine("***NEGATIVE CONTROL: the pre-ruling ring (transparent on a dark ground, the shell's grey on a light one)***");
#elif NEGATIVE_GRAIN
Console.WriteLine("***NEGATIVE CONTROL: a ring with no grain***");
#elif NEGATIVE_HOVER
Console.WriteLine("***NEGATIVE CONTROL: the hover wash keyed to the shell's ink***");
#elif NEGATIVE_CLAMP
Console.WriteLine("***NEGATIVE CONTROL: the size is not held to 70%..160%***");
#elif NEGATIVE_PANE
Console.WriteLine("***NEGATIVE CONTROL: a pane keeps clear of the dial's 100% radius at every size***");
#elif NEGATIVE_PINCH
Console.WriteLine("***NEGATIVE CONTROL: a second finger re-arms the one-pointer machine***");
#elif NEGATIVE_SETTINGS
Console.WriteLine("***NEGATIVE CONTROL: Settings' slider uses the stock WinUI track***");
#endif

// =====================================================================
// 1. THE RING: the page's colour, opaque, plus the grain
// =====================================================================
Console.WriteLine("== 1. THE RING IS THE PAGE'S COLOUR PLUS A 4 L* GRAIN, ON EVERY PAPER ==");
Console.WriteLine("measure: L* of each texel of the baked overlay composited over the page colour; the SPREAD is max - min over the ring's");
Console.WriteLine("interior texels (target 4.0, gated 3.5..4.5 - the compositor works in bytes), sigma its standard deviation, shift the mean's");
Console.WriteLine("distance from the page's own L*. The bitmap is baked at one texel per physical pixel: 530 px at 100 % x 200 %, 848 at 160 % x 200 %.");
Console.WriteLine();
Console.WriteLine("| paper | page | ink | peak alpha | spread @200% | sigma | mean shift | spread @160% | single colour | still | outside ring clear |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|");
var bakeMs = new List<double>();
foreach (var (name, pg) in papers)
{
    var (fill, opaque) = RingFillOf(pg, themeSources[0].Shell!.Value);
    bool same = fill.R == pg.R && fill.G == pg.G && fill.B == pg.B;
    if (!opaque || !same) Fail($"{name}: the ring's fill is {(opaque ? "opaque" : "TRANSPARENT")} {Hex(fill)}, not the page's own {Hex(pg)}");

    double rs = 2.0;
    string[] cells = new string[2];
    double[] spreads = new double[2];
    bool single = true, still = true, clearOutside = true;
    double sigma = 0, shift = 0;
    double scale = 1;
    for (int k = 0; k < 2; k++, scale = 1.6)
    {
        int px = (int)Math.Round(footprint * scale * rs);
        double ppd = px / footprint;
        byte[] tile;
        var sw = Stopwatch.StartNew();
#if NEGATIVE_GRAIN
        tile = new byte[px * px * 4];                    // no overlay at all
#else
        tile = DialRing.Bake(pg, px, ppd, ringIn, ringOut);
#endif
        sw.Stop(); bakeMs.Add(sw.Elapsed.TotalMilliseconds);
        var again = DialRing.Bake(pg, px, ppd, ringIn, ringOut);
#if !NEGATIVE_GRAIN
        if (!tile.AsSpan().SequenceEqual(again)) still = false;
#endif
        double c = px / 2.0, rin = ringIn * ppd, rout = ringOut * ppd;
        double lo = double.MaxValue, hi = double.MinValue, sum = 0, sum2 = 0; long n = 0;
        double l0 = L(pg);
        bool ink = DialRing.GrainDarkens(pg);                 // true: black specks
        for (int y = 0; y < px; y++)
            for (int x = 0; x < px; x++)
            {
                int i = (y * px + x) * 4;
                byte b = tile[i], g = tile[i + 1], r = tile[i + 2], a = tile[i + 3];
                double d = Math.Sqrt((x + 0.5 - c) * (x + 0.5 - c) + (y + 0.5 - c) * (y + 0.5 - c));
                bool interior = d >= rin + 1.5 && d <= rout - 1.5;
                if (d < rin - 1 || d > rout + 1) { if (a != 0) clearOutside = false; continue; }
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
    if (!clearOutside) Fail($"{name}: the overlay paints outside the ring");
    string inkName = DialRing.GrainDarkens(pg) ? "black" : "white";
    Console.WriteLine($"| {name} | `{Hex(pg)}` L* {L(pg):F1} | {inkName} | {PeakOf(pg)} | {spreads[0]:F2} L* | {sigma:F2} | {shift:F2} L* | {spreads[1]:F2} L* | {(single ? "yes" : "NO")} | {(still ? "yes" : "NO")} | {(clearOutside ? "yes" : "NO")} |{(okSpread && single && still && clearOutside ? "" : "  <- FAILS")}");
}
Console.WriteLine();
Console.WriteLine($"  bake cost (once per colour and size, then cached): {bakeMs.Min():F1} to {bakeMs.Max():F1} ms over {bakeMs.Count} bakes (this PC, Release)");
Console.WriteLine("  The ring is the page's colour on every paper in the table above - Plain White included, whose old light-grey ring is gone - and");
Console.WriteLine("  never the shell's: the fill takes the PAGE ground and no theme source, which the next section re-checks against all three.");
Console.WriteLine();

// =====================================================================
// 2. THE CUES: ten distinct buttons still
// =====================================================================
Console.WriteLine("== 2. THE RING STILL READS AS TEN BUTTONS: hover, separators, outer hairline, labels ==");
Console.WriteLine($"floors: hover step >= {DialRing.HoverFloor} L* (the old comments measured 4.75 to 5.28 on the light grounds); a separator {DialRing.SeparatorFloor} L*");
Console.WriteLine($"and the outer hairline {DialRing.EdgeFloor} L* off the ring's WORST (strongest-grain) pixel; a size label >= {DialRing.TextFloor}:1 on both ends of the grain.");
Console.WriteLine();
Console.WriteLine("| paper | app theme | hover wash | hover step | separator | sep dL* | edge | edge dL* | label ink | label worst | + at 45 % worst |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|");
double minHover = 99, minSep = 99, minEdge = 99, minLabel = 99, minPlus = 99;
string minHoverAt = "", minSepAt = "", minEdgeAt = "", minLabelAt = "", minPlusAt = "";
foreach (var (name, pg) in papers)
{
    foreach (var (sname, shellOpt) in themeSources)
    {
        var shell = shellOpt ?? pg;
        PageTheme.SetGrounds(shell, pg);
        var look = DialRing.For(pg);
        var flat = DialRing.Fill(pg);
        var (_, peak) = DialRing.Pixels(pg);

        var hover = HoverOf(pg, shell);
        PageTheme.SetGrounds(shell, pg);
        double step = Math.Abs(L(hover) - L(flat));
        double sepStep = Math.Min(Math.Abs(L(Over(look.Separator, flat)) - L(flat)), Math.Abs(L(Over(look.Separator, peak)) - L(peak)));
        double edgeStep = Math.Min(Math.Abs(L(Over(look.Edge, flat)) - L(flat)), Math.Abs(L(Over(look.Edge, peak)) - L(peak)));
        double labelWorst = Math.Min(Ratio(look.LabelInk, flat), Ratio(look.LabelInk, peak));
        // the + of an empty cell: the label ink at its 45 % opacity, over the ring (3:1 is the non-text floor)
        var plusOn = (Color bg) => Ratio(Over(PageTheme.WithAlpha(look.LabelInk, (byte)Math.Round(255 * 0.45)), bg), bg);
        double plusWorst = Math.Min(plusOn(flat), plusOn(peak));

        bool bad = step < DialRing.HoverFloor || sepStep < DialRing.SeparatorFloor - 0.05 || edgeStep < DialRing.EdgeFloor - 0.05 || labelWorst < DialRing.TextFloor;
        string at = $"{name}, {sname}";
        if (step < minHover) { minHover = step; minHoverAt = at; }
        if (sepStep < minSep) { minSep = sepStep; minSepAt = at; }
        if (edgeStep < minEdge) { minEdge = edgeStep; minEdgeAt = at; }
        if (labelWorst < minLabel) { minLabel = labelWorst; minLabelAt = at; }
        if (plusWorst < minPlus) { minPlus = plusWorst; minPlusAt = at; }
        if (step < DialRing.HoverFloor) Fail($"{at}: the hover wash moves a sector only {step:F2} L* (floor {DialRing.HoverFloor})");
        if (sepStep < DialRing.SeparatorFloor - 0.05) Fail($"{at}: a separator stands only {sepStep:F2} L* off the ring");
        if (edgeStep < DialRing.EdgeFloor - 0.05) Fail($"{at}: the outer hairline stands only {edgeStep:F2} L* off the ring");
        if (labelWorst < DialRing.TextFloor) Fail($"{at}: a size label is {labelWorst:F2}:1 on the ring's worst pixel (floor {DialRing.TextFloor})");
        // Everything above must be independent of the shell.
        var again = DialRing.For(pg);
        if (!again.Equals(look)) Fail($"{at}: the ring's look changed with the shell");
        Console.WriteLine($"| {name} | {sname} | `{Hex(hover)}` | {step:F2} L* | `{Hex(Over(look.Separator, flat))}` a{look.Separator.A} | {sepStep:F1} | a{look.Edge.A} | {edgeStep:F1} | `{Hex(look.LabelInk)}` | {labelWorst:F2}:1 | {plusWorst:F2}:1 |{(bad ? "  <- FAILS" : "")}");
    }
}
Console.WriteLine();
Console.WriteLine($"  weakest hover step {minHover:F2} L* ({minHoverAt}); weakest separator {minSep:F2} L* ({minSepAt}); weakest outer hairline {minEdge:F2} L* ({minEdgeAt})");
Console.WriteLine($"  weakest label {minLabel:F2}:1 ({minLabelAt}); the empty cell's + at 45 % opacity {minPlus:F2}:1 ({minPlusAt}) - reported, not gated (a placeholder)");
Console.WriteLine();

// =====================================================================
// 3. WHAT THE RULING LEAVES ALONE - reported, not gated
// =====================================================================
Console.WriteLine("== 3. SEATS AND THE POPPED SECTOR (unchanged by the ruling; what they now stand on, reported) ==");
Console.WriteLine("The seat is PagePlate.Seat(page), floored at 2:1 against the SHADOW over the page (§34) because, with a transparent ring, that is what it stood on.");
Console.WriteLine("It now stands on the ring: the page's colour. The popped sector is the SHELL's ink (§1.2), unchanged. Neither is changed here; the numbers are for the owner.");
Console.WriteLine();
Console.WriteLine("| paper | seat | seat vs ring (flat) | vs ring (grain peak) | was: vs shadow | popped sector vs ring, dark shell | light shell | ThemeSource Page |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
foreach (var (name, pg) in papers)
{
    var (flat, peak) = DialRing.Pixels(pg);
    var seat = PagePlate.Seat(pg);
    string PopVs(Color? shellOpt)
    {
        PageTheme.SetGrounds(shellOpt ?? pg, pg);
        return $"{Ratio(PageTheme.OnSurface, flat):F2}:1";
    }
    string a = PopVs(themeSources[0].Shell), b = PopVs(themeSources[1].Shell), c = PopVs(null);
    Console.WriteLine($"| {name} | `{Hex(seat)}` | {Ratio(seat, flat):F2}:1 | {Ratio(seat, peak):F2}:1 | {Ratio(seat, PagePlate.SeatBackdrop(pg)):F2}:1 | {a} | {b} | {c} |");
}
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
    double worstRail = 99, worstFill = 99, worstInk = 99, worstCap = 99;
    string atRail = "", atFill = "", atInk = "", atCap = "";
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
            double rc = Ratio(Over(PageTheme.OnPanelCaption, plate), plate);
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
    Check(worstCap >= PageTheme.TextFloor, $"the caption under the heading (PageTheme.OnPanelCaption, §59.3's rule) is at least {PageTheme.TextFloor}:1", $"{worstCap:F3}:1 at {atCap}");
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
    Console.WriteLine($"  reported, not gated and not this section's: Settings' own Caption() helper is OnPanelMuted, {mutedWorst:F2}:1 at worst ({mutedAt}), under 4.5:1 - every other caption in Settings");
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
Console.WriteLine("== 7. SOURCE PINS (deletion and gross edits only; they prove NO wiring - the maximized SCREEN RUN is the wiring gate) ==");
{
    var wheel = CodeOf("src", "Quill", "Controls", "ToolWheel.cs");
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
        ("ToolWheel.Refresh reads the ring from DialRing (the page ground), then paints fill, hover, edge, separators and labels from it",
            PinIn(wheel, "public void Refresh()",
                  "var look = DialRing.For(PageGround);",
                  "var ringFill = look.Fill;",
                  "var hoverFill = look.Hover;",
                  "_ringEdge.Stroke = new SolidColorBrush(look.Edge);",
                  "_sep[i].Stroke = new SolidColorBrush(look.Separator);",
                  "_label[i].Foreground = new SolidColorBrush(act ? surface : look.LabelInk);",
                  "SyncGrain(PageGround);")),
        ("ToolWheel.Refresh no longer has the dark branch or the shell's ring grey",
            AbsentIn(wheel, "public void Refresh()", "PagePlate.RingFill", "Colors.Transparent : PagePlate", "PageTheme.WithAlpha(onSurface, 92)", "dark ?")),
        ("ToolWheel.Refresh paints a sector at full opacity (never transparent) and washes only a live one",
            PinIn(wheel, "public void Refresh()", "bool hover = _hoverSlot == i && !act && live;", "_sector[i].Opacity = 1;")),
        ("ToolWheel.BuildWheel lays the grain over the sector fills and under the disc",
            PinIn(wheel, "private void BuildWheel()", "_sector[i] = p;", "_wheel.Children.Add(_grain);", "_wheel.Children.Add(_disc);")),
        ("ToolWheel.SyncGrain bakes at the display's rasterization scale, once per colour and size, and not mid-pinch",
            PinIn(wheel, "private void SyncGrain(Color ground)",
                  "if (_pinchUser != null) return;",
                  "_host.XamlRoot?.RasterizationScale",
                  "int px = (int)Math.Round(Footprint * _scale * rs);",
                  "foreach (var g in _grains) if (g.Colour == colour && g.Px == px)",
                  "DialRing.Bake(ground, px, px / Footprint, RingIn, RingOut)")),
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
            PinIn(wheel, "public PanelPlacement.Disc? Disc =>", "new PanelPlacement.Disc(_centre.X, _centre.Y, PopOut * _scale)")),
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
                  "double v = DialSize.ForStore(scale);", "lib.DialScale = v;", "_h.Save();", "SyncScale();", "Place();", "Refresh();", "ScaleChanged?.Invoke(v);")),
        ("ToolWheel.Shut forgets every finger and drops an unsaved pinch", PinIn(wheel, "private void Shut()", "_pinch.Reset(); _pinchUser = null;")),
        ("ToolWheel.SetUserScale writes the library only on a change, then re-lays the dial out live",
            PinIn(wheel, "public void SetUserScale(double scale)", "DialSize.ForStore(scale)", "lib.DialScale = v;", "_h.Save();", "Place(); Refresh();")),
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
