using System.Text.RegularExpressions;
using Quill.Controls;
using Box = Quill.Controls.PanelPlacement.Box;
using Disc = Quill.Controls.PanelPlacement.Disc;
using static QuillProof.SourcePins;

// =====================================================================
// §59.2, §59.3, §59.12 and §59.13, measured against the SHIPPED functions.
//
//   Part A  (TODO 8.21) panels open clear of the dial - PanelPlacement.Place,
//           with the dial put where ToolWheel puts it (PanelPlacement.DialDockCentre).
//   Part B  (TODO 8.24) the wheel over a Settings carousel - WheelRoute.StripTarget;
//   Part B2 and a model of how one notch is routed, which shows a plain notch
//           reaching the PANEL (round 1 left it to a ScrollViewer that, on
//           screen, turned it sideways).
//   Part B3 (§59.28, corrected in round 6, §59.43) fast plain notches add up:
//           each is measured from the target still in flight
//           (WheelRoute.PanelFrom), in a model of the animated scroll that
//           now raises what screen run 29 saw WinUI raise - the final
//           ViewChanged of an animation a new ChangeView interrupted - and is
//           held to run 29's numbers where they can be: round 3's rule loses
//           notches at EVERY fast gap tried (round 7 checks each of 10, 20, 30
//           and 40 ms, not "any one of four"), the shipped rule moves the
//           panel exactly as far as the panel's own wheel (324.0). Round 7
//           says what it is NOT: the model's loss (116 to 203 DIP for five at
//           48 a notch) is the KIND of loss run 29 saw (134 to 260), not its
//           individual trials, and InterruptEventMs (120 ms) is not measured -
//           the model only holds it between the longest interrupted-event lag
//           it assumes (80 ms, an assumption) and the age of a scrollbar
//           drag's event (140 ms).
//   Part A3 (§59.28) every pane whole, clear of the dial and of each other at
//           the MAXIMIZED canvases the screen run uses, and at the
//           small-window extras.
//   Part D  (TODO 8.21) every anchored pane's content is laid out beside the
//           scrollbar gutter, not clipped by it (screen run 27).
//   Part C  source pins - deletion and gross edits only. The wiring gate is the
//           screen run: 8.21's clip and 8.24's wheel passed every pin in round
//           1 and failed on screen.
//
// The CHECKS do not use the solver's own geometry: "is this panel under the
// dial" is answered below by an independent formula, and "could this panel
// have been kept off the dial at all" by a brute-force scan of the window.
// =====================================================================

bool failed = false;
void Fail(string why) { failed = true; Console.WriteLine("  FAIL  " + why); }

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

// ---- the dial's geometry, READ from the shipping source ------------------
// These are inputs to the scenarios, not the thing under test. They are read
// rather than retyped so that a change to the dial's size moves the scenarios
// with it; a pattern that no longer matches fails the run loudly.
static double Num(string src, string pattern, string what)
{
    var m = Regex.Match(src, pattern);
    if (!m.Success) throw new InvalidOperationException($"source pin broken: {what} ({pattern})");
    return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
}
var wheelSrc = Src("src", "Quill", "Controls", "ToolWheel.cs");
var barsSrc = Src("src", "Quill", "Controls", "ChromeBars.cs");
var menuSrc = Src("src", "Quill", "Controls", "BottomMenu.cs");
double R = Num(wheelSrc, @"const double R = ([\d.]+);", "ToolWheel.R");
double popOut = Num(wheelSrc, @"const double PopOut = ([\d.]+) \* R;", "ToolWheel.PopOut") * R;
double half = popOut + Num(wheelSrc, @"const double Half = PopOut \+ ([\d.]+);", "ToolWheel.Half");
double restingRimTop = half + 10 - R * Num(wheelSrc, @"const double RingOut = ([\d.]+) \* R;", "ToolWheel.RingOut");
double topInset = Math.Max(0, Num(barsSrc, @"const double DialRimTop = ([\d.]+);", "ChromeBars.DialRimTop") - restingRimTop);
double menuScale = Num(menuSrc, @"const double Scale = ([\d.]+);", "BottomMenu.Scale");
double cellRise = Num(menuSrc, @"const double CellRise = ([\d.]+);", "BottomMenu.CellRise");
// §59.11: read as CODE (comments stripped), so a comment quoting the formula
// cannot stand in for it.
if (Count(Code(menuSrc), "CellHeight = (30 + 2 * CellRise) * Scale") == 0)
    throw new InvalidOperationException("source pin broken: BottomMenu.CellHeight's formula changed");
if (Count(Code(wheelSrc), "BottomMenu.Metrics.BottomInset + BottomMenu.Metrics.CellHeight + 10") == 0)
    throw new InvalidOperationException("source pin broken: ToolWheel.BottomReserve's formula changed");
double bottomReserve = Num(menuSrc, @"const double BottomInset = ([\d.]+);", "BottomMenu.BottomInset")
                       + (30 + 2 * cellRise) * menuScale + 10;
Console.WriteLine($"dial: R {R}  PopOut {popOut:F1}  Half {half:F1}  topInset {topInset:F1}  bottomReserve {bottomReserve:F1}  (read from source)");
Console.WriteLine();

// ---- the independent oracle ---------------------------------------------
// Clearance the RULING asks for: the panel's rectangle must not come within
// Clearance DIP of the painted disc. Deliberately a little less than the
// solver's own DialMargin, and computed from the rectangle's CENTRE and
// half-extents rather than by clamping to its edges, which is how the solver
// does it.
const double Clearance = 10;
static bool UnderDial(Box b, Disc d)
{
    double hx = b.W / 2, hy = b.H / 2, mx = b.X + hx, my = b.Y + hy;
    double dx = Math.Max(Math.Abs(d.Cx - mx) - hx, 0), dy = Math.Max(Math.Abs(d.Cy - my) - hy, 0);
    double reach = d.R + Clearance;
    return dx * dx + dy * dy < reach * reach - 1e-6;
}
static bool Inside(Box b, double w, double h) =>
    b.X >= 13.5 && b.Y >= 13.5 && b.X + b.W <= w - 13.5 && b.Y + b.H <= h - 13.5;
// Could a panel of this size have been kept off the dial at all, ignoring every
// other obstacle? A 2-DIP scan of the whole window.
static bool Feasible(double pw, double ph, double w, double h, Disc d)
{
    for (double y = 14; y + ph <= h - 14 + 1e-9; y += 2)
        for (double x = 14; x + pw <= w - 14 + 1e-9; x += 2)
            if (!UnderDial(new Box(x, y, pw, ph), d)) return true;
    return false;
}

// ---- the scenario -------------------------------------------------------
// The panes as ChromeBars registers them (id, width, home corner, order) with
// natural heights, and PaneMinHeight read from ChromeBars.
//
// §59.28 (round 3): the heights are screen run 27's, not run 26's guess. Run 27
// measured the Layers pane at 964 px = 482 DIP (UIA, 200 %): a 22 DIP header
// over the 460 DIP body cap. Precision and Comments were never measured; they
// keep the model's 420 and 300. §59.27 put every pane on a PADDED plate, and
// the padding (read from CanvasPane.cs) is added on top.
var paneSrc = Src("src", "Quill", "Controls", "CanvasPane.cs");
double plateTop = Num(paneSrc, @"PlatePadTop = ([\d.]+)", "CanvasPane.PlatePadTop");
double plateBottom = Num(paneSrc, @"PlatePadBottom = ([\d.]+)", "CanvasPane.PlatePadBottom");
double plateLeft = Num(paneSrc, @"PlatePadLeft = ([\d.]+)", "CanvasPane.PlatePadLeft");
double plateRight = Num(paneSrc, @"PlatePadRight = ([\d.]+)", "CanvasPane.PlatePadRight");
if (Count(Code(paneSrc), "PlateInsetX = PlatePadLeft + PlatePadRight;") != 1)
    throw new InvalidOperationException("source pin broken: CanvasPane.PlateInsetX is no longer PlatePadLeft + PlatePadRight");
double plateInset = plateLeft + plateRight;
double plateV = plateTop + plateBottom;
double paneMin = Num(barsSrc, @"const double PaneMinHeight = ([\d.]+);", "ChromeBars.PaneMinHeight");
var paneSpecs = new (string Id, double W, double H)[]
{
    ("Layers", 320, 482 + plateV), ("Precision", 340, 420 + plateV), ("Comments", 320, 300 + plateV),
};
Console.WriteLine($"panes: plate padding {plateLeft}/{plateTop}/{plateRight}/{plateBottom} (read from CanvasPane.cs); natural heights " +
                  string.Join(", ", paneSpecs.Select(p => $"{p.Id} {p.H}")));
Console.WriteLine();
// The two chrome clusters at the measured margins: 10 DIP in from the corners,
// 42 DIP tall. Widths are the screen-run's (left ~260, right ~340).
static List<Box> Chrome(double w) => new()
{
    new Box(10, 10, 260, 42),
    new Box(w - 10 - 340, 10, 340, 42),
};

// One PanelLayout pass, the way ReflowCore runs it: obstacles, then each
// movable pane in order from its home, shrinkable down to paneMin.
List<(string Id, PanelPlacement.Result R, Box Want)> Reflow(double w, double h, Disc? dial, int count,
                                                             Dictionary<string, (double X, double Y)>? pinned = null)
{
    var chrome = Chrome(w);
    var placed = new List<Box>();
    var outp = new List<(string, PanelPlacement.Result, Box)>();
    foreach (var (id, pw, ph) in paneSpecs.Take(count))
    {
        double hx = 14, hy = Math.Max(14, h - ph - 14);         // Anchor.BottomLeft
        if (pinned != null && pinned.TryGetValue(id, out var p))
        {
            hx = Math.Clamp(p.X, 14, Math.Max(14, w - pw - 14));
            hy = Math.Clamp(p.Y, 14, Math.Max(14, h - ph - 14));
        }
        var want = new Box(hx, hy, pw, ph);
#if NEGATIVE_DIAL
        // THE PRE-FIX STATE: the dial never reaches the solver.
        var res = PanelPlacement.Place(want, w, h, chrome, placed, null, Math.Min(ph, paneMin));
#else
        var res = PanelPlacement.Place(want, w, h, chrome, placed, dial, Math.Min(ph, paneMin));
#endif
        placed.Add(res.Box);
        outp.Add((id, res, want));
    }
    return outp;
}

#if NEGATIVE_DIAL
Console.WriteLine("== A. PANELS OPEN CLEAR OF THE DIAL  ***NEGATIVE CONTROL: the dial never reaches the solver*** ==");
#else
Console.WriteLine("== A. PANELS OPEN CLEAR OF THE DIAL (TODO 8.21, the owner's ruling) ==");
#endif
// §59.28 (B3): THE HOSTS ARE CANVAS SIZES, DERIVED - not window sizes, and
// not the old fixed window alone. The owner ruled on 2026-09-28 that screen
// checks run MAXIMIZED, as Quill opens by default.
//   Run 27's UIA (200 %): outer window 1700x1180 px at (120,90); client left
//   133 px, so a 6.5 DIP side border; dial centre (418,460) px with the dial
//   at host (142.6,150) DIP, so the canvas starts 35 DIP below the window's
//   outer top (the caption-less top bar row); the Layers pane's bottom at
//   1229 px = host 534.5 = H - 14, so H = 548.5 and a 6.5 DIP bottom border.
//   A restored window's canvas is therefore (outer W - 13) x (outer H - 41.5).
//   Maximized, the borders fall outside the monitor's work area and the
//   canvas is the work area less the 35 DIP top row.
//   This PC, measured 2026-09-28 (DPI-aware GetSystemMetrics / SPI_GETWORKAREA
//   / ABM_GETSTATE): 2880x1800 px at 192 dpi = 1440x900 DIP, and the taskbar
//   AUTO-HIDES, so the work area is the whole screen: canvas 1440x865. With
//   the taskbar shown (48 DIP) it would be 1440x817.
//   1920x1080 at 100 %: 1920x1032 work -> 1920x997. At 125 %: 1536x864 DIP,
//   1536x816 work -> 1536x781.
//   The small-window extra, a 1400x960 px window: 700x480 DIP at 200 % ->
//   687x438.5; 1120x768 at 125 % -> 1107x726.5; at 100 % -> 1387x918.5.
var hosts = new (string Name, double W, double H)[]
{
    ("this PC maximized, taskbar auto-hidden (2880x1800 px, 200 %)", 1440, 865),
    ("this PC maximized, taskbar shown", 1440, 817),
    ("1920x1080 at 100 %, maximized", 1920, 997),
    ("1920x1080 at 125 %, maximized", 1536, 781),
    ("runs 26-27's fixed 1700x1180 px window (200 %)", 837, 548.5),
    ("1400x960 px window at 200 %", 687, 438.5),
    ("1400x960 px window at 125 %", 1107, 726.5),
    ("1400x960 px window at 100 %", 1387, 918.5),
    ("tiny window 460x380", 460, 380),
};
var docks = new (string Name, int Col, int Row)[]
{
    ("TopLeft (default)", -1, -1), ("TopCentre", 0, -1), ("TopRight", 1, -1), ("RightCentre", 1, 0),
    ("BottomRight", 1, 1), ("BottomCentre", 0, 1), ("BottomLeft", -1, 1), ("LeftCentre", -1, 0),
};
int cases = 0, clear = 0, infeasible = 0, shrunk = 0;
var infeasibleBy = new SortedDictionary<string, int>();
foreach (var (hname, w, h) in hosts)
{
    foreach (double scale in new[] { 1.0, 1.1 })
    {
        foreach (var (dname, col, row) in docks)
        {
            var (cx, cy) = PanelPlacement.DialDockCentre(col, row, w, h, half * scale, topInset, bottomReserve);
            var dial = new Disc(cx, cy, popOut * scale);
            for (int n = 1; n <= paneSpecs.Length; n++)
            {
                var run = Reflow(w, h, dial, n);
                foreach (var (id, res, want) in run)
                {
                    cases++;
                    var b = res.Box;
                    bool under = UnderDial(b, dial);
                    bool canClear = Feasible(b.W, Math.Min(want.H, paneMin), w, h, dial);
                    if (b.H < want.H - 0.5) shrunk++;
                    string where = $"{hname}, scale {scale}, dial {dname}, {n} pane(s): {id} at ({b.X:F0},{b.Y:F0}) {b.W:F0}x{b.H:F0} [{res.Fit}]";
                    if (!canClear)
                    {
                        infeasible++;
                        string k = $"{hname}, scale {scale}";
                        infeasibleBy[k] = infeasibleBy.GetValueOrDefault(k) + 1;
                        if (under) continue;
                    }
                    if (under && canClear) { Fail($"UNDER THE DIAL although the window could hold it clear - {where}"); continue; }
                    if (!under) clear++;
                    if (!under && !Inside(b, w, h) && b != want) Fail($"placed outside the window margins - {where}");
                    if (res.ClearOfDial == under) Fail($"the solver's own verdict disagrees with the oracle - {where}");
                }
            }
        }
    }
}
Console.WriteLine($"  {cases} pane placements ({hosts.Length} canvases x 2 dial scales x 8 docks x 1..3 panes): {clear} clear of the dial,");
Console.WriteLine($"  {infeasible} where no position in the window keeps a pane of minimum height off the dial (not gated: the window cannot),");
foreach (var (k, v) in infeasibleBy) Console.WriteLine($"      of which {v} in the {k}");
Console.WriteLine($"  {shrunk} placed shorter than natural (to stay clear of the dial, or of each other).");
Console.WriteLine();

// The screen-run case itself, printed.
{
    var (cx, cy) = PanelPlacement.DialDockCentre(-1, -1, 837, 548.5, half, topInset, bottomReserve);
    var dial = new Disc(cx, cy, popOut);
    var r = Reflow(837, 548.5, dial, 1)[0];
    Console.WriteLine($"  SCREEN RUN 26's CASE: canvas 837x548.5, default dial centre ({cx:F1},{cy:F1}) r {popOut:F1}");
    Console.WriteLine($"    Layers home ({r.Want.X:F0},{r.Want.Y:F0}) {r.Want.W:F0}x{r.Want.H:F0} -> placed ({r.R.Box.X:F0},{r.R.Box.Y:F0}) {r.R.Box.W:F0}x{r.R.Box.H:F0} [{r.R.Fit}], under dial: {UnderDial(r.R.Box, dial)}");
    if (UnderDial(r.R.Box, dial)) Fail("screen run 26's own case: the Layers panel is under the dial");
}
Console.WriteLine();

// ---- pinned panes: kept where the user put them unless under the dial -----
Console.WriteLine("== A2. A PANEL THE USER MOVED ==");
{
    double w = 1440, h = 865;      // §59.28: this PC's maximized canvas
    var (cx, cy) = PanelPlacement.DialDockCentre(-1, -1, w, h, half, topInset, bottomReserve);
    var dial = new Disc(cx, cy, popOut);

    var kept = Reflow(w, h, dial, 1, new() { ["Layers"] = (700, 300) })[0];
    Console.WriteLine($"  pinned clear at (700,300): placed ({kept.R.Box.X:F0},{kept.R.Box.Y:F0}) [{kept.R.Fit}]");
    if (kept.R.Box != kept.Want) Fail("a pane the user dropped somewhere clear was moved");

    var moved = Reflow(w, h, dial, 1, new() { ["Layers"] = (60, 60) })[0];
    Console.WriteLine($"  pinned under the dial at (60,60): placed ({moved.R.Box.X:F0},{moved.R.Box.Y:F0}) [{moved.R.Fit}]");
    if (UnderDial(moved.R.Box, dial)) Fail("a pane the user dropped under the dial was left there");
    if (moved.R.Box == moved.Want) Fail("a pane dropped under the dial did not move");

    var free = Reflow(w, h, null, 1)[0];
    Console.WriteLine($"  dial off screen: Layers home ({free.Want.X:F0},{free.Want.Y:F0}) -> ({free.R.Box.X:F0},{free.R.Box.Y:F0}) [{free.R.Fit}]");
    if (free.R.Box != free.Want) Fail("with no dial and nothing in the way, the pane left its home corner");

    // The dial never moves: DialDockCentre is a function of the dock and the
    // window only - no panel is an input to it.
    Console.WriteLine("  the dial's centre takes no panel as input (DialDockCentre(col,row,w,h,half,inset,reserve)): it cannot be moved by a panel.");
}
Console.WriteLine();

// ---- A3. §59.28 (B3): every pane WHOLE at the sizes the screen run uses ---
// The owner's ruling of 2026-09-28: screen checks run MAXIMIZED. At each
// maximized canvas above, with the dial at its default dock (TopLeft, scale
// 1), open Layers, then Precision, then Comments together: each must lie
// inside the canvas margins, clear of the dial and of every other pane, and
// at its natural height (nothing to scroll for). At the small-window extras a
// pane may be shortened (it scrolls inside itself) but must still be inside,
// clear of the dial, and at least PaneMinHeight tall. The expected rectangles
// are printed for the screen run - approximate, because the chrome clusters'
// widths here are run 26's (260 and 340 DIP), not read from the build.
Console.WriteLine("== A3. EVERY PANE WHOLE, AT THE MAXIMIZED SIZES AND THE SMALL-WINDOW EXTRAS (§59.28) ==");
foreach (var (hname, w, h) in hosts)
{
    if (hname.StartsWith("tiny")) continue;
    bool maximized = hname.Contains("maximized");
    var (cx, cy) = PanelPlacement.DialDockCentre(-1, -1, w, h, half, topInset, bottomReserve);
    var dial = new Disc(cx, cy, popOut);
    var run = Reflow(w, h, dial, paneSpecs.Length);
    var parts = new List<string>();
    for (int i = 0; i < run.Count; i++)
    {
        var (id, res, want) = run[i];
        var b = res.Box;
        bool inside = Inside(b, w, h);
        bool clearDial = !UnderDial(b, dial);
        bool clearPanes = true;
        for (int j = 0; j < i; j++) if (PanelPlacement.Overlaps(b, run[j].R.Box)) clearPanes = false;
        bool natural = b.H >= want.H - 0.5;
        bool tallEnough = b.H >= Math.Min(want.H, paneMin) - 0.5;
        parts.Add($"{id} ({b.X:F0},{b.Y:F0}) {b.W:F0}x{b.H:F0}{(natural ? "" : " SHORTENED")}");
        if (!inside) Fail($"{hname}: {id} is not whole inside the canvas - ({b.X:F0},{b.Y:F0}) {b.W:F0}x{b.H:F0}");
        if (!clearDial) Fail($"{hname}: {id} is under the dial");
        // Two panes overlapping is the solver's documented fallback when the
        // canvas cannot hold them side by side (PanelPlacement.Fit
        // OverMovablePanels); it is gated only where there is room.
        if (!clearPanes && maximized) Fail($"{hname}: {id} overlaps another open pane");
        if (!clearPanes && !maximized) parts.Add($"({id} overlaps a pane: the canvas cannot hold all three - documented fallback)");
        if (maximized && !natural) Fail($"{hname}: {id} was shortened although the window is maximized");
        if (!tallEnough) Fail($"{hname}: {id} is shorter than PaneMinHeight");
    }
    Console.WriteLine($"  {hname}, canvas {w}x{h}, dial ({cx:F1},{cy:F1}): " + string.Join("; ", parts));
}
Console.WriteLine();

// ---- A4. §60.21 (stage 2): free-placed dial stays in bounds and panes stay clear of it ---
Console.WriteLine("== A4. FREE-PLACED DIAL (§60.21, stage 2): clamped inside window and panes clear of its disc ==");
{
    var freeSpots = new (string Name, double Rx, double Ry)[]
    {
        ("upper-left interior (0.25, 0.30)", 0.25, 0.30),
        ("canvas middle (0.50, 0.50)", 0.50, 0.50),
        ("upper-right interior (0.75, 0.35)", 0.75, 0.35),
        ("lower-left interior (0.30, 0.75)", 0.30, 0.75),
        ("lower-right interior (0.70, 0.70)", 0.70, 0.70),
    };
    int freeCases = 0, freeClear = 0, freeInfeasible = 0, freeRimOut = 0;
    foreach (var (hname, w, h) in hosts)
    {
        foreach (double u in new[] { 0.70, 1.0, 1.60 })
        {
            double eff = DialSize.Effective(u, false, half, w, h, topInset, bottomReserve);
            foreach (var (sname, rx, ry) in freeSpots)
            {
                var (cx, cy) = DialDrag.FromRelative(rx, ry, w, h, half * eff, topInset, bottomReserve);
                double rim = popOut * eff;
                if (w >= 2 * rim && h >= 2 * rim && (cx - rim < -0.01 || cy - rim < -0.01 || cx + rim > w + 0.01 || cy + rim > h + 0.01))
                {
                    freeRimOut++;
                    Fail($"{hname}, scale {u:0.##}, free {sname}: dial rim ({cx:F1},{cy:F1} r {rim:F1}) leaves {w}x{h}");
                }
                var dial = new Disc(cx, cy, rim);
                for (int n = 1; n <= paneSpecs.Length; n++)
                {
                    var run = Reflow(w, h, dial, n);
                    foreach (var (id, res, want) in run)
                    {
                        freeCases++;
                        bool under = UnderDial(res.Box, dial);
                        bool canClear = Feasible(res.Box.W, Math.Min(want.H, paneMin), w, h, dial);
                        if (!canClear) { freeInfeasible++; if (under) continue; }
                        if (under) Fail($"{hname}, scale {u:0.##}, free {sname}: {id} is UNDER THE FREE DIAL although feasible");
                        else freeClear++;
                    }
                }
            }
        }
    }
    // Tiny window smaller than the dial (stage 2 edge case 4.3):
    var tiny = DialDrag.FromRelative(0.5, 0.5, 180, 160, half, topInset, bottomReserve);
    if (!double.IsFinite(tiny.X) || !double.IsFinite(tiny.Y)) Fail("tiny window 180x160 produced non-finite free dial centre");
    Console.WriteLine($"  {(freeRimOut == 0 ? "PASS" : "FAIL")}  {freeCases} free-dial pane placements ({hosts.Length} canvases x 3 scales x {freeSpots.Length} free spots x 1..3 panes): {freeClear} clear, {freeInfeasible} infeasible, {freeRimOut} rim overruns");
}
Console.WriteLine();

// =====================================================================
// Part B: the wheel over a horizontal strip (TODO 8.24)
// =====================================================================
#if NEGATIVE_WHEEL
Console.WriteLine("== B. THE WHEEL OVER A SETTINGS CAROUSEL  ***NEGATIVE CONTROL: Settings strips take the plain wheel*** ==");
const bool settingsMode = true;     // item 25's behaviour, the pre-fix state
#else
Console.WriteLine("== B. THE WHEEL OVER A SETTINGS CAROUSEL (TODO 8.24) ==");
const bool settingsMode = false;    // what SettingsWindow.HRow passes
#endif
{
    const double per = 88;
    // span 600, at 0: a strip with room to move.
    var plain = WheelRoute.StripTarget(600, 0, -120, false, false, settingsMode, per);
    var shift = WheelRoute.StripTarget(600, 0, -120, false, true, settingsMode, per);
    var tilt = WheelRoute.StripTarget(600, 0, 120, true, false, settingsMode, per);
    var fits = WheelRoute.StripTarget(0, 0, -120, false, true, settingsMode, per);
    var atEnd = WheelRoute.StripTarget(600, 600, -120, false, true, settingsMode, per);
    var brushes = WheelRoute.StripTarget(600, 0, -120, false, false, true, per);
    void Expect(string what, double? got, bool wantStrip)
    {
        bool ok = (got != null) == wantStrip;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}: {(got is { } g ? $"strip moves to {g:F0}" : "left for the panel")}");
        if (!ok) failed = true;
    }
    Expect("Settings, plain wheel down over a carousel", plain, wantStrip: false);
    Expect("Settings, Shift + wheel down over a carousel", shift, wantStrip: true);
    Expect("Settings, horizontal (tilt) wheel over a carousel", tilt, wantStrip: true);
    Expect("Settings, Shift + wheel over a row that fits", fits, wantStrip: false);
    Expect("Settings, Shift + wheel at the row's end", atEnd, wantStrip: false);
    Expect("Brushes/Objects strips (item 25 kept), plain wheel", brushes, wantStrip: true);
    if (shift is { } s && s <= 0) { failed = true; Console.WriteLine("  FAIL  Shift + wheel DOWN moved the strip the wrong way"); }
}
Console.WriteLine();

// =====================================================================
// Part B2: the plain wheel over a Settings carousel reaches the PANEL
// (TODO 8.24, screen run 27)
// =====================================================================
// Screen run 27 established one fact this model rests on: a notch the
// carousel's own ScrollViewer gets unhandled is turned SIDEWAYS by it and
// never reaches the panel (5 plain notches: carousel 0 -> 56.5, panel 0 -> 0).
// Round 1 left the plain notch unhandled and so failed on screen. The model
// routes one notch the way WinUI routes it - the catcher on the strip's
// content first (only when the pointer is over the content), then the
// ScrollViewer's own handling, then StripScroll's handledEventsToo handler,
// then the panel's native scroll if still unhandled - and counts what moved.
// It shows the ROUTING the fix relies on; that WinUI respects Handled on the
// catcher is what only the screen can confirm.
#if NEGATIVE_WHEELR1
Console.WriteLine("== B2. A PLAIN WHEEL OVER A CAROUSEL SCROLLS THE PANEL  ***NEGATIVE CONTROL: round 1 (no catcher, left unhandled)*** ==");
bool round2 = false;
#else
Console.WriteLine("== B2. A PLAIN WHEEL OVER A CAROUSEL SCROLLS THE PANEL (TODO 8.24, screen run 27) ==");
bool round2 = true;
#endif
{
    int bad = 0, total = 0;
    (int StripMoves, int PanelMoves) Notch(string kind, bool overContent, double stripOff, double panelOff, double panelScrollable)
    {
        bool horiz = kind == "tilt", shift = kind == "shift";
        int delta = kind == "tilt" ? 120 : -120;
        bool handled = false, seen = false;
        int strip = 0, panel = 0;
        bool plainTakes = WheelRoute.PanelTakes(horiz, shift, settingsMode);
        // 1. the catcher on the strip's content (round 2 only)
        if (round2 && overContent && plainTakes)
        {
            seen = true;
            if (WheelRoute.PanelTarget(panelScrollable, panelOff, delta, WheelRoute.PanelStep(648)) != null) panel++;
            handled = true;
        }
        // 2. the strip ScrollViewer's own wheel handling (screen run 27)
        if (!handled && 600 - stripOff > 0.5) { strip++; handled = true; }
        // 3. StripScroll's handler (handledEventsToo)
        if (round2 && plainTakes)
        {
            if (!seen && WheelRoute.PanelTarget(panelScrollable, panelOff, delta, WheelRoute.PanelStep(648)) != null) panel++;
            handled = true;
        }
        else if (!plainTakes)
        {
            var t = WheelRoute.StripTarget(600, stripOff, delta, horiz, shift, settingsMode, 88);
            if (t != null) { if (strip == 0) strip++; handled = true; }
        }
        // 4. the panel's native scroll
        if (!handled && panelScrollable - panelOff > 0.5) panel++;
        return (strip, panel);
    }
    foreach (var kind in new[] { "plain", "shift", "tilt" })
    foreach (bool over in new[] { true, false })
    foreach (double stripOff in new[] { 0.0, 300.0 })
    foreach (double panelOff in new[] { 0.0, 200.0, 744.0 })
    {
        var (s, p) = Notch(kind, over, stripOff, panelOff, 744);
        bool panelCanMove = kind == "plain" && panelOff < 744;
        bool ok = kind == "plain"
            ? p == (panelCanMove ? 1 : 0) && (!over || s == 0)          // over the content the strip never moves
            : s == 1 && p == 0;
        total++;
        if (!ok)
        {
            bad++;
            if (bad <= 6) Console.WriteLine($"  FAIL  {kind} notch, pointer over content={over}, strip at {stripOff}, panel at {panelOff}: strip moved {s}, panel moved {p}");
        }
    }
    Console.WriteLine($"  {(bad == 0 ? "PASS" : "FAIL")}  {total} notches: a plain notch scrolls the panel once and never the carousel it is over; Shift/tilt move the carousel only");
    if (bad > 0) failed = true;
    double? down = WheelRoute.PanelTarget(744, 0, -120, WheelRoute.PanelStep(648));
    double? up = WheelRoute.PanelTarget(744, 0, 120, WheelRoute.PanelStep(648));
    double? atEnd = WheelRoute.PanelTarget(744, 744, -120, WheelRoute.PanelStep(648));
    bool dirOk = down is { } d && d > 0 && up == null && atEnd == null;
    Console.WriteLine($"  {(dirOk ? "PASS" : "FAIL")}  PanelTarget: wheel down moves the panel toward its end ({down}), up at the top and down at the end do nothing");
    if (!dirOk) failed = true;
}
Console.WriteLine();

// =====================================================================
// Part B3: fast plain notches over a Settings carousel ADD UP (§59.28,
// TODO 8.24, the round 2 review; corrected to screen run 29 in §59.43)
// =====================================================================
// SCREEN RUN 29 (2026-10-04, step 2, maximized, the injected wheel):
//   five notches that START over a carousel, panel offset after them
//     20 ms gaps  : 134.0, 134.0 (rect-checked), 177.6, 197.3, 194.2, 136.0 DIP
//     10 ms, 35 ms: 249.2, 259.6
//     400 ms gaps : 268 (rect-checked), 278.3, 307.4
//   five notches over the panel's OWN margin (no carousel)
//     20 ms gaps  : 324.0, 324.0      400 ms: 321.9
// Round 3's model forgot the pending target on every final ViewChanged. WinUI
// raises a final ViewChanged for the view a new ChangeView interrupts, with the
// offset still mid-animation, so every fast notch's own call forgot the target
// the last one had set, and the next notch was measured from the live offset:
// notches were LOST. (CORRECTED, round 7: round 6 wrote that the slow trials,
// 268 to 307, were a mixture of notches at 48 and at the panel's own 64.8.
// They are not explained by one: five notches mixed from 48 and 64.8 end at
// 240, 256.8, 273.6, 290.4, 307.2 or 324.0, and run 29's 278.3, seen three
// times, is none of them; 307.4 is within 0.2 of 307.2 and 268 is the rect
// cross-check of one of the 278.3 trials, not a trial of its own. What
// explains the slow trials is not established.)
// The model below animates the panel (30 % of the remaining distance per
// 10 ms frame, settling within half a DIP), delivers the interrupted view's
// final event a LAG after the interrupting call - one frame, the case run 29
// requires, and up to eight (80 ms), an assumption that only constrains
// WheelRoute.InterruptEventMs from below - and raises the settle event at the
// end. It checks the ARITHMETIC and the ARRIVAL ORDER; that WinUI's animation
// behaves like this model beyond that is the screen run's to establish.
// NEGATIVE CONTROLS: -p:Negative=WHEELFAST restates round 3's rule (any final
// event forgets the target); -p:Negative=WHEELSTEP restates round 2 and 3's
// 48 DIP a notch, which is not the panel's own step.
#if NEGATIVE_WHEELFAST
Console.WriteLine("== B3. FAST NOTCHES ADD UP  ***NEGATIVE CONTROL: round 3 (any final ViewChanged forgets the target)*** ==");
#elif NEGATIVE_WHEELSTEP
Console.WriteLine("== B3. FAST NOTCHES ADD UP  ***NEGATIVE CONTROL: round 3's step (48 DIP a notch)*** ==");
#else
Console.WriteLine("== B3. FAST PLAIN NOTCHES OVER A SETTINGS CAROUSEL ADD UP (§59.28, §59.43, TODO 8.24) ==");
#endif
{
    const double scrollable = 744;              // Workspace, screen run 27 (2 notches = 12.9 %)
    const double viewport = 648;                // the panel's viewport at the maximized size, run 29: 1296 px at 200 %
#if NEGATIVE_WHEELSTEP
    double per = 48;
#else
    double per = WheelRoute.PanelStep(viewport);
#endif
    double live = 0; double? anim = null, pending = null;
    long now = 0, setAt = 0, calledAt = long.MinValue / 2;
    int lagFrames = 1;                          // frames between an interrupting call and the interrupted view's final event
    var interrupted = new Queue<long>();        // when each interrupted view's final event is delivered
    void Final(double offset)
    {
#if NEGATIVE_WHEELFAST
        pending = null;                         // round 3: every final ViewChanged is "the panel settled"
#else
        if (pending is { } p && WheelRoute.ForgetPending(offset, p, now - calledAt)) pending = null;
#endif
    }
    void Frame()
    {
        now += 10;
        while (interrupted.Count > 0 && interrupted.Peek() <= now) { interrupted.Dequeue(); Final(live); }   // the interrupted view's final event
        if (pending != null && now - setAt > WheelRoute.PendingLifetimeMs) pending = null;
        if (anim is { } a)
        {
            live += (a - live) * 0.3;
            if (Math.Abs(a - live) < 0.5) { live = a; anim = null; Final(live); }   // settled
        }
    }
    void Frames(int n) { for (int i = 0; i < n; i++) Frame(); }
    void Notch(int delta)
    {
        double from = WheelRoute.PanelFrom(live, pending);
        var to = WheelRoute.PanelTarget(scrollable, from, delta, per);
        if (to is not { } tgt) return;
        if (anim != null) interrupted.Enqueue(now + lagFrames * 10L);       // ChangeView on a moving panel ends the old animation
        anim = tgt; calledAt = now;            // panel.ChangeView(null, to, null, false)
        pending = tgt; setAt = now;            // flight.Set(to), straight after the call
    }
    double Run(double start, IEnumerable<int> deltas, int gap)
    {
        live = start; anim = null; pending = null; interrupted.Clear(); now = 0; calledAt = long.MinValue / 2;
        foreach (var d in deltas) { Notch(d); Frames(gap); }
        Frames(10_000);
        return live;
    }
    void Expect(string what, double got, double want)
    {
        bool ok = Math.Abs(got - want) < 0.5;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}: panel ends at {got:F1} (want {want:F1})");
        if (!ok) failed = true;
    }
    var down5 = Enumerable.Repeat(-120, 5).ToArray();
    // 1. the panel's own step, from run 29: 324.0 for five notches at a 648 DIP viewport
    {
        bool ok = Math.Abs(per * 5 - 324.0) < 0.5 && Math.Abs(WheelRoute.PanelStep(viewport) - 64.8) < 1e-9;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  a notch is the panel's own step: {per:F1} DIP at a {viewport} DIP viewport, five notches {per * 5:F1} (run 29: the panel's own wheel moved it 324.0, 324.0 and 321.9)");
        if (!ok) failed = true;
    }
    // 2. fast == slow == the panel's own wheel, at every gap
    foreach (int gap in new[] { 1, 2, 3, 4, 10, 40 })
        Expect($"five notches down from the top, {gap * 10} ms apart", Run(0, down5, gap), 5 * per);
    Expect("twenty fast notches down stop at the end", Run(0, Enumerable.Repeat(-120, 20), 2), scrollable);
    Expect("three fast down then three fast up return to the top", Run(0, new[] { -120, -120, -120, 120, 120, 120 }, 2), 0);
    Expect("five fast notches down from 700 stop at the end", Run(700, down5, 2), scrollable);
    Expect("two notches in one frame each, from 200", Run(200, new[] { -120, -120 }, 1), 200 + 2 * per);
    {
        // 3. the panel settles and the user drags the scrollbar: the next notch
        // is measured from where the panel really is.
        live = 0; anim = null; pending = null; interrupted.Clear(); now = 0; calledAt = long.MinValue / 2;
        Notch(-120); Frames(1); Notch(-120); Frames(14);     // 150 ms after the last call, still moving
        live = 100; anim = null; Final(live);                // the drag's final ViewChanged, late and elsewhere
        Notch(-120); Frames(10_000);
        Expect("a notch after a scrollbar drag to 100", live, 100 + per);
    }
    // 4. the model against run 29's FAST trials: round 3's rule (forget on any
    // final event), at the old 48 a notch, loses notches at EVERY fast gap - each
    // of 10, 20, 30 and 40 ms is checked, not "any one of four" (the round 6
    // review's finding) - and is not lossy at 400 ms. Restated here, not the
    // shipped rule. WHAT THIS DOES NOT SHOW: run 29's own trials (134.0, 134.0,
    // 177.6, 197.3, 194.2, 136.0 at 20 ms; 249.2 at 10 ms; 259.6 at 35 ms) are
    // not reproduced one by one - the model gives one value per gap, and its
    // value at 10 ms (116) is far from run 29's 249.2. The injected wheel's
    // timing was not regular and the model's frame is. Only the KIND of loss
    // (a fast gap moves the panel two to four notches of five, far less than
    // the 240 DIP nothing-lost figure) is common to both.
    {
        double Round3(int gap, double step)
        {
            double lv = 0, tick = 0; double? an = null, pend = null; int intr = 0;
            void Fin() => pend = null;
            void Fr()
            {
                tick += 10;
                for (; intr > 0; intr--) Fin();
                if (an is { } a) { lv += (a - lv) * 0.3; if (Math.Abs(a - lv) < 0.5) { lv = a; an = null; Fin(); } }
            }
            for (int i = 0; i < 5; i++)
            {
                double from = pend ?? lv;
                var to = Math.Clamp(from + step, 0, scrollable);
                if (an != null) intr++;
                an = to; pend = to;
                for (int g = 0; g < gap; g++) Fr();
            }
            for (int g = 0; g < 10_000; g++) Fr();
            return lv;
        }
        var gaps = new[] { 1, 2, 3, 4 };
        var fastBand = gaps.Select(g => Round3(g, 48)).ToArray();
        double slowRound3 = Round3(40, 48);
        // each gap: more than one notch moved (48), at least 20 DIP short of the 240 nothing-lost figure
        var eachLossy = gaps.Select((g, i) => fastBand[i] > 48 && fastBand[i] <= 5 * 48 - 20).ToArray();
        bool lossy = eachLossy.All(x => x);
        bool slowOk = Math.Abs(slowRound3 - 240) < 0.5;
        Console.WriteLine($"  {(lossy && slowOk ? "PASS" : "FAIL")}  round 3's rule loses notches at EACH fast gap: five notches at 48, gaps 10/20/30/40 ms, end at {string.Join(", ", fastBand.Select(v => v.ToString("F0")))} DIP (every one more than 48 and at most 220 where 240 is nothing lost), slow 400 ms ends at {slowRound3:F0}; run 29's trials ranged 134 to 260 and are NOT reproduced one by one (the model's 10 ms value is far from run 29's 249.2)");
        if (!(lossy && slowOk)) failed = true;
    }
    // 4b. THE INTERRUPTED EVENT'S LAG AND InterruptEventMs. The shipped rule keeps the
    // target when the interrupted view's final event arrives within InterruptEventMs of
    // Quill's own call. The model's lag is ONE frame (what run 29 requires) and is swept
    // up to eight (80 ms) here as an ASSUMPTION - nothing measured says how late WinUI
    // delivers it. So InterruptEventMs (120) is NOT measured; the model constrains it from
    // below by the lag it assumes (a value of 20, round 6's review mutant M13a, loses
    // notches at a 40 ms lag and is red here) and from above by the age of a scrollbar
    // drag's final event in part 3 (140 ms). Anything between is untested.
    {
        int old = lagFrames;
        bool all = true; string firstBad = "";
        foreach (int lag in new[] { 1, 2, 3, 4, 6, 8 })
        foreach (int gap in new[] { 1, 2, 4 })
        {
            lagFrames = lag;
            double got = Run(0, down5, gap);
            if (Math.Abs(got - 5 * per) >= 0.5 && all) { all = false; firstBad = $"lag {lag * 10} ms, gap {gap * 10} ms: {got:F1}"; }
        }
        lagFrames = old;
        Console.WriteLine($"  {(all ? "PASS" : "FAIL")}  the interrupted view's final event may arrive up to 80 ms after the interrupting call (an assumption, not a measurement) and five notches still end at the panel's own {5 * per:F1}{(all ? "" : "  -- " + firstBad)}");
        if (!all) failed = true;
        bool window = WheelRoute.InterruptEventMs >= 80 && WheelRoute.InterruptEventMs < 140;
        Console.WriteLine($"  {(window ? "PASS" : "FAIL")}  InterruptEventMs = {WheelRoute.InterruptEventMs} ms is NOT measured: the model holds it only in [80, 140) - above the longest lag it assumes, below the age of a scrollbar drag's final event - and nothing here says where in that window WinUI's own delay lies (the screen run records the events' timing)");
        if (!window) failed = true;
    }
    // 5. the helpers
    double? fromNone = WheelRoute.PanelFrom(123, null), fromPending = WheelRoute.PanelFrom(123, 456);
    long life = WheelRoute.PendingLifetimeMs;
    bool fromOk = fromNone == 123 && fromPending == 456 && life > 0 && life <= 2000;
    Console.WriteLine($"  {(fromOk ? "PASS" : "FAIL")}  PanelFrom: the live offset with nothing in flight, the pending target otherwise; a pending target is trusted {WheelRoute.PendingLifetimeMs} ms at most");
    if (!fromOk) failed = true;
    bool forget = WheelRoute.ForgetPending(300, 300.2, 10)                 // settled at the target: forget
               && !WheelRoute.ForgetPending(150, 300, 10)                  // the interrupted animation's own end, mid-way, right after our call: keep
               && !WheelRoute.ForgetPending(150, 300, WheelRoute.InterruptEventMs)
               && WheelRoute.ForgetPending(150, 300, WheelRoute.InterruptEventMs + 1);   // a later final event elsewhere: someone else moved the panel
    Console.WriteLine($"  {(forget ? "PASS" : "FAIL")}  ForgetPending: forgets when the panel is at the target or when a final event arrives more than {WheelRoute.InterruptEventMs} ms after Quill's own call with the panel elsewhere; keeps it for the interrupted view's own final event");
    if (!forget) failed = true;
}
Console.WriteLine();

// =====================================================================
// Part D: an anchored pane's content is laid out beside the gutter, not
// clipped by it (TODO 8.21, screen run 27)
// =====================================================================
// Screen run 27: every Layers row and the caption were hard-clipped 16 DIP
// short - round 1 put the gutter on as a Border margin round content whose
// builder set the FULL pane width, so the content measured at 320 and was
// arranged at 304. Every pane made by ChromeBars.MakePane is read from the
// source (id and width), with the width its builder sets, if any.
// §59.27 (round 3): every pane now stands on a PADDED plate that keeps the
// pane's outer width, so the content's room is the pane width less the plate's
// left and right padding (read from CanvasPane.cs) less the gutter.
// -p:Negative=PLATECLIP is round 2's width (the pane less the gutter only)
// inside the new plate: the content would be clipped by the padding.
#if NEGATIVE_CLIP
Console.WriteLine("== D. PANE CONTENT BESIDE THE GUTTER  ***NEGATIVE CONTROL: round 1 (builder width, margin gutter)*** ==");
#elif NEGATIVE_PLATECLIP
Console.WriteLine("== D. PANE CONTENT BESIDE THE GUTTER  ***NEGATIVE CONTROL: round 2's width inside round 3's plate*** ==");
#else
Console.WriteLine("== D. PANE CONTENT BESIDE THE GUTTER AND INSIDE THE PLATE, NOT CLIPPED (TODO 8.21, screen run 27, §59.27) ==");
#endif
{
    var barsCode = CodeOf("src", "Quill", "Controls", "ChromeBars.cs");
    double gutter = Num(barsSrc, @"const double PaneScrollGutter = ([\d.]+);", "ChromeBars.PaneScrollGutter");
    var panes = Regex.Matches(barsSrc, @"MakePane\(\s*""(\w+)"",\s*""[^""]*"",\s*(\w+),[^;]*?width:\s*([\d.]+)\)");
    if (panes.Count < 3) { failed = true; Console.WriteLine($"  FAIL  expected the three anchored panes, found {panes.Count}"); }
    foreach (Match m in panes)
    {
        string id = m.Groups[1].Value, builder = m.Groups[2].Value;
        double paneW = double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
        // The width the builder itself sets on its top element, if any.
        string? body = Member(barsCode, "private FrameworkElement " + builder + "()");
        var bw = body == null ? null : Regex.Match(body, @"varpanel=newStackPanel\{[^}]*Width=([\d.]+)");
        double? builderWidth = bw is { Success: true } ? double.Parse(bw.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
        // The room the content has: inside the plate's padding, beside the gutter.
        double arranged = paneW - plateInset - gutter;
#if NEGATIVE_CLIP
        // round 1: the builder's own width stood (restated from ff5563d: Layers
        // 320, Precision 340, Comments 300 - Comments was narrow enough to escape)
        double measured = builderWidth ?? id switch { "Layers" => 320, "Precision" => 340, "Comments" => 300, _ => paneW };
#elif NEGATIVE_PLATECLIP
        // round 2: the pane less the gutter, as if there were no plate.
        double measured = PanelPlacement.PaneContentWidth(paneW, gutter, 0);
#else
        double measured = PanelPlacement.PaneContentWidth(paneW, gutter, plateInset);   // MakePane sets it outright
        if (builderWidth is { } w0)
        {   // a builder width would be overwritten by MakePane, but it must not exist
            Console.WriteLine($"  FAIL  {id}: {builder} still sets Width = {w0} on its content");
            failed = true;
        }
#endif
        double clipped = Math.Max(0, measured - arranged);
        bool ok = clipped < 0.5 && measured + gutter + plateInset <= paneW + 0.01 && measured > 0;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {id} ({paneW} DIP): room {arranged} (plate padding {plateInset}, gutter {gutter}), content laid out at {measured}, clipped {clipped} DIP");
        if (!ok) failed = true;
    }
}
Console.WriteLine();

// =====================================================================
// Part C: source pins (tools/Shared/SourcePins.cs)
// =====================================================================
// They catch the DELETION of a wired call and gross edits to it (removed,
// commented out, under #if false, moved out of its member, reordered or
// reworded). They do NOT prove the wiring works: screen run 27 failed 8.21's
// clipping and 8.24's wheel, and both passed every pin here. The screen run
// is the wiring gate.
Console.WriteLine("== C. SOURCE PINS (deletion and gross edits only) ==");
{
    var layout = CodeOf("src", "Quill", "Controls", "PanelLayout.cs");
    var main = CodeOf("src", "Quill", "MainWindow.xaml.cs");
    var strip = CodeOf("src", "Quill", "Controls", "StripScroll.cs");
    var settings = CodeOf("src", "Quill", "Controls", "SettingsWindow.cs");
    var wheel = CodeOf("src", "Quill", "Controls", "ToolWheel.cs");
    var bars = CodeOf("src", "Quill", "Controls", "ChromeBars.cs");
    double gutter = Num(barsSrc, @"const double PaneScrollGutter = ([\d.]+);", "ChromeBars.PaneScrollGutter");
    var pins = new (string What, (bool Ok, string Why) R)[]
    {
        ("PanelLayout.ReflowCore reads the dial disc and places through PanelPlacement.Place",
            PinIn(layout, "private void ReflowCore()", "try { dial = _dial?.Invoke(); } catch { }",
                  "var placed = PanelPlacement.Place(want, hostW, hostH, chrome, panels, dial, min).Box;")),
        ("MainWindow.AttachChrome registers the dial as a disc and reflows when it moves",
            PinIn(main, "private void AttachChrome()", "_chromeBars.Layout.RegisterDial(() => wheel.Disc);",
                  "wheel.DiscChanged += () => _chromeBars?.Layout.Invalidate();")),
        ("MainWindow no longer registers the dial by automation id", (Count(main, "RegisterByAutomationId(\"dial\"") == 0, "")),
        ("ToolWheel.AnchorPoint docks through PanelPlacement.DialDockCentre",
            PinIn(wheel, "private Point AnchorPoint(DialAnchor a)", "PanelPlacement.DialDockCentre(col, row, w, h, Half * _scale, _topInset, BottomReserve);")),
        ("ToolWheel.Place places free vs docked and announces the disc",
            PinIn(wheel, "private void Place()", "if (IsFreePlacement()) PlaceAt(FreePoint());", "else PlaceAt(AnchorPoint(CurrentAnchor));", "AnnounceDisc();")),
        ("ToolWheel.FreePoint clamps through DialDrag.FromRelative",
            PinIn(wheel, "private Point FreePoint()", "DialDrag.FromRelative(lib.DialRelX, lib.DialRelY,")),
        ("ToolWheel.Shut announces the disc", PinIn(wheel, "private void Shut()", "AnnounceDisc();")),
        // §59.19 (round 2 review's green mutants B2 and B4)
        ("ToolWheel.Disc is the PAINTED dial (PopOut, not RingIn) whenever the dial is on and shown",
            PinIn(wheel, "public PanelPlacement.Disc? Disc =>",
                  "_on && _layer.Visibility == Visibility.Visible ? new PanelPlacement.Disc(_centre.X, _centre.Y, DialReach.Rim(PopOut, _scale))")),
        ("ToolWheel.Disc names RingIn nowhere", AbsentIn(wheel, "public PanelPlacement.Disc? Disc =>", "RingIn")),
        ("ChromeBars.MakePane lays the content out at PaneContentWidth (less the plate's padding) and lets the pane shrink",
            PinIn(bars, "private CanvasPane MakePane(string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width)",
                  "var body = build();",
                  "body.Width = PanelPlacement.PaneContentWidth(width, PaneScrollGutter, CanvasPane.PlateInsetX);",
                  "body.HorizontalAlignment = HorizontalAlignment.Left;",
                  "Content = body,",
                  "_layout.AllowShrink(id, pane.NaturalHeight, pane.FitHeight, PaneMinHeight);")),
        ("ChromeBars.MakePane has no margin gutter left (round 1's clip)",
            AbsentIn(bars, "private CanvasPane MakePane(string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width)",
                     "Margin = new Thickness(0, 0, PaneScrollGutter, 0)")),
        ($"the gutter ({gutter} DIP) is at least WinUI's expanded scrollbar (12) + 4", (gutter >= 16, "")),
        ("StripScroll.Horizontal puts a catcher on the content and routes its notches to OnPlainWheel",
            PinIn(strip, "public static ScrollViewer Horizontal(UIElement content, bool verticalWheelMovesStrip = true)",
                  "if (!verticalWheelMovesStrip) {", "catcher = new Border", "Child = content,", "inner = catcher;",
                  "Content = inner,",
                  "Attach(sv, verticalWheelMovesStrip, seen);",   // §59.19: round 2 review's B8b
                  "catcher?.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnPlainWheel(sv, e, seen)), handledEventsToo: true);")),
        ("StripScroll.OnPlainWheel scrolls the panel and marks the notch handled",
            PinIn(strip, "private static void OnPlainWheel(ScrollViewer strip, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e, PlainWheelSeen seen)",
                  "if (!WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip: false)) return;",
                  "seen.Stamp = pt.Timestamp;", "ScrollPanel(strip, p.MouseWheelDelta);", "e.Handled = true;")),
        ("StripScroll.ScrollPanel moves the nearest vertical ScrollViewer by PanelTarget, from the target in flight (§59.28)",
            PinIn(strip, "private static void ScrollPanel(ScrollViewer strip, int wheelDelta)",
                  "var flight = InFlight(panel);",
                  "double from = WheelRoute.PanelFrom(panel.VerticalOffset, flight.Live());",
                  "WheelRoute.PanelTarget(panel.ScrollableHeight, from, wheelDelta, WheelRoute.PanelStep(panel.ViewportHeight));",
                  "if (y is { } to && panel.ChangeView(null, to, null, false)) flight.Set(to);")),
        ("StripScroll.ScrollPanel no longer measures a notch from the live offset alone",
            AbsentIn(strip, "private static void ScrollPanel(ScrollViewer strip, int wheelDelta)",
                     "WheelRoute.PanelTarget(panel.ScrollableHeight, panel.VerticalOffset,")),
        ("StripScroll.InFlight forgets the target only when the panel settles AT it or someone else moved it (§59.43), not on every final ViewChanged",
            PinIn(strip, "private static PanelFlight InFlight(ScrollViewer panel)",
                  "panel.ViewChanged += (_, e) => {",
                  "if (e.IsIntermediate || f.Target is not { } target) return;",
                  "if (WheelRoute.ForgetPending(panel.VerticalOffset, target, f.AgeMs)) f.Clear();")),
        ("StripScroll.InFlight no longer clears the target on every final ViewChanged (round 3's rule, the one that lost notches on screen)",
            AbsentIn(strip, "private static PanelFlight InFlight(ScrollViewer panel)",
                     "{ if (!e.IsIntermediate) f.Clear(); }")),
        ("CanvasPane pads its plate by the constants PlacementProof reads",
            PinIn(CodeOf("src", "Quill", "Controls", "CanvasPane.cs"),
                  "public CanvasPane(Panel host, PanelLayout layout, string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width = 300)",
                  "Width = width,",
                  "Padding = new Thickness(PlatePadLeft, PlatePadTop, PlatePadRight, PlatePadBottom),")),
        ("StripScroll.OnWheel: a plain notch the catcher missed still scrolls the panel; others go through StripTarget",
            PinIn(strip, "private static void OnWheel(ScrollViewer sv, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e, bool verticalWheelMovesStrip, PlainWheelSeen seen)",
                  "if (WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip)) {",
                  "if (pt.Timestamp != seen.Stamp) ScrollPanel(sv, p.MouseWheelDelta);",
                  "WheelRoute.StripTarget(")),
        ("SettingsWindow.HRow's carousels leave the plain wheel to the panel",
            PinIn(settings, "private FrameworkElement HRow(UIElement content, string? key = null)",
                  "var sv = StripScroll.Horizontal(content, verticalWheelMovesStrip: false);")),
    };
    foreach (var (what, (ok, why)) in pins)
    {
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}{(ok || why.Length == 0 ? "" : "  :: " + why)}");
        if (!ok) failed = true;
    }
}
Console.WriteLine();

Console.WriteLine("== GATE ==");
if (failed)
{
    Console.WriteLine("  FAIL: see the FAIL lines above.");
    Console.Error.WriteLine("PlacementProof FAILED");
    return 1;
}
Console.WriteLine("  PASS: every pane that the window can hold clear of the dial is placed clear of it, at every dock and scale;");
Console.WriteLine("        a moved pane stays put unless it is under the dial; pane content is laid out beside the gutter;");
Console.WriteLine("        a plain wheel over a Settings carousel is routed to the panel in the model. Pins catch deletion and");
Console.WriteLine("        gross edits only - whether WinUI routes the wheel and lays out the panes as modelled is the screen run's.");
return 0;
