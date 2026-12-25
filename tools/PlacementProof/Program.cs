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
//   Part B2 (ROUND 8, 59.59, screen run 30 step 4) a model of how one notch is
//           routed, which shows a plain notch reaching the PANEL'S OWN
//           ScrollViewer unhandled with no scroll of Quill's own. Rounds 2 to 7
//           scrolled the panel FOR the notch (a Quill-made animated ChangeView,
//           with the target in flight remembered between notches; parts B3's
//           animation models of rounds 3, 6 and 7 are DELETED with it) and run
//           30 still lost 40 to 45 per cent of five fast notches (178.6 to 267
//           DIP of the panel's own 324.0). The strip now stands aside for a
//           plain notch (StripScroll.StandAside). WHETHER WinUI then leaves the
//           notch unhandled and the panel scrolls 324.0 is the screen's.
//   Part A3 (§59.28) every pane whole, clear of the dial and of each other at
//           the MAXIMIZED canvases the screen run uses, and at the
//           small-window extras.
//   Part D  (TODO 8.21) every anchored pane's content is laid out beside the
//           scrollbar gutter, not clipped by it (screen run 27).
//   Part C  source pins - deletion and gross edits only. The wiring gate is the
//           screen run: 8.21's clip and 8.24's wheel passed every pin in round
//           1 and failed on screen - and 8.24's wheel failed on screen again in
//           rounds 2, 3, 6 and 7 (run 30).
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
double restingRimTop = half + DialSize.DockPad - R * Num(wheelSrc, @"const double RingOut = ([\d.]+) \* R;", "ToolWheel.RingOut");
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
// 76.4: Layers and Precision are bare columns now, home top left, Precision under Layers. Their widths are read
// from ChromeBars; Layers is taken at its tallest (a 32 DIP header over the 460 DIP body cap), Precision at its
// five lines (32 + 8 + 5 x 32 + 4 x 8). Comments keeps its plate and its corner.
double WidthOf(string id) => Num(barsSrc, "MakePane\\(\\s*\"" + id + "\"[^;]*?width:\\s*([\\d.]+)\\)", id + "'s width");
var paneSpecs = new (string Id, double W, double H)[]
{
    ("Layers", WidthOf("Layers"), 492), ("Precision", WidthOf("Precision"), 232), ("Comments", WidthOf("Comments"), 300 + plateV),
};
// ChromeBars.SeatDial, for the first n panes: where a dial docked top left stands.
double SeatY(double restY, double rim, double h, int n) =>
    restY + PanelPlacement.DialDrop(paneSpecs.Take(Math.Min(n, 2)).Select(p => p.H).ToList(), 52 + PanelPlacement.Gap, restY, rim, h - rim - PanelPlacement.DialMargin);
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
        double hx = 14, hy = id == "Comments" ? Math.Max(14, h - ph - 14) : 14;         // Anchor.BottomLeft / TopLeft
        if (id == "Precision" && (pinned == null || !pinned.ContainsKey("Layers"))) (hx, hy) = PanelPlacement.HomeUnder(placed[0], pw, ph, w, h, dial);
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
            for (int n = 1; n <= paneSpecs.Length; n++)
            {
                var dial = new Disc(cx, col < 0 && row < 0 ? SeatY(cy, popOut * scale, h, n) : cy, popOut * scale);
                if (dial.Cy + dial.R > h + 0.01) Fail($"{hname}, scale {scale}: the dial under {n} pane(s) runs off the window");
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

    var free = Reflow(w, h, null, 2);
    Console.WriteLine($"  dial off screen: Layers ({free[0].R.Box.X:F0},{free[0].R.Box.Y:F0}), Precision ({free[1].R.Box.X:F0},{free[1].R.Box.Y:F0})");
    if (free[0].R.Box.X != 14 || free[0].R.Box.Y != 62 || free[0].R.Box.H != free[0].Want.H) Fail("with no dial, Layers does not stand right under the row");
    if (free[1].R.Box != free[1].Want) Fail("with no dial, Precision does not stand under Layers");

    // 76.4: one thing moves the dial: the columns over a dial docked top left (part E). The dock itself takes no panel.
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
    var dial = new Disc(cx, SeatY(cy, popOut, h, paneSpecs.Length), popOut);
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
// Part B2: a plain wheel over a Settings carousel is left to the PANEL'S OWN
// ScrollViewer (ROUND 8, 59.59, screen run 30 step 4)
// =====================================================================
// HISTORY. Screen run 27 established that a notch the carousel's own
// ScrollViewer gets unhandled is turned SIDEWAYS by it and never reaches the
// panel (5 plain notches: carousel 0 -> 56.5, panel 0 -> 0). Rounds 2 to 7
// answered by taking the notch on the strip's content and scrolling the panel
// FOR it, with a Quill-made animated ChangeView; rounds 3 and 6 modelled how
// WinUI animates that to make fast notches add up, and were wrong twice. Run 30
// (the round 7 build) still lost 40 to 45 per cent of five fast notches over a
// carousel (178.6 to 179.7 DIP at 10 ms, 219 to 225 at 20 ms, 267 at 35 ms)
// where the panel's own wheel gave 324.0 at every gap (321.9 at 400 ms).
//
// ROUND 8 deletes the forwarding. The catcher stands the strip's ScrollViewer
// aside for a plain notch (its horizontal scroll mode is off for that notch -
// StripScroll.StandAside), so the strip has nothing to scroll and leaves the
// notch UNHANDLED, and it reaches the panel's own ScrollViewer: the code that
// gave 324.0. The model below routes one notch the way WinUI is assumed to and
// counts three things - what the strip did, what the panel's NATIVE scroll got,
// and how many scrolls QUILL made of the panel (the number that has to be zero).
//
// WHAT THIS DOES NOT SHOW (the screen's to establish, 59.62): that a
// ScrollViewer whose horizontal scroll mode is Disabled really leaves a vertical
// notch unhandled (the model ASSUMES it - run 27 measured only the mode-on
// case); that the dispatcher-turn restore of the mode does not race a notch;
// and that the panel then scrolls the 324.0 DIP the panel's own wheel gave. It
// has no clock because nothing Quill does is timed any more.
#if NEGATIVE_WHEELR1
Console.WriteLine("== B2. A PLAIN WHEEL OVER A CAROUSEL IS THE PANEL'S  ***NEGATIVE CONTROL: round 1 (nothing stands the strip aside, the notch is left unhandled)*** ==");
bool standsAside = false;
#else
Console.WriteLine("== B2. A PLAIN WHEEL OVER A CAROUSEL IS LEFT TO THE PANEL'S OWN SCROLLVIEWER (ROUND 8, 59.59, screen run 30 step 4) ==");
bool standsAside = true;
#endif
{
    int bad = 0, total = 0;
    (int StripMoves, int PanelNative, int QuillPanelScrolls) Notch(string kind, bool overContent, double stripOff, double panelOff, double panelScrollable)
    {
        bool horiz = kind == "tilt", shift = kind == "shift";
        int delta = kind == "tilt" ? 120 : -120;
        bool handled = false, stripScrollOn = true;
        int strip = 0, panel = 0;
        bool plainTakes = WheelRoute.PanelTakes(horiz, shift, settingsMode);
        // 1. the catcher on the strip's content: a plain notch stands the strip aside (it handles nothing)
        if (standsAside && overContent && plainTakes) stripScrollOn = false;
        // 2. the strip ScrollViewer's own wheel handling (run 27): with its scroll mode on and room to move,
        //    it takes ANY notch sideways; with its mode off it leaves the notch alone (an assumption, see above)
        if (stripScrollOn && 600 - stripOff > 0.5) { strip++; handled = true; }
        // 3. StripScroll's handler (handledEventsToo): a plain notch is not its business; the others are StripTarget's
        if (!plainTakes && WheelRoute.StripTarget(600, stripOff, delta, horiz, shift, settingsMode, 88) != null)
        {
            if (strip == 0) strip++;
            handled = true;
        }
        // 4. the panel's own native scroll, for a notch nobody handled
        if (!handled && panelScrollable - panelOff > 0.5) panel++;
        return (strip, panel, 0);   // Quill makes no scroll of the panel: there is no code path that could
    }
    foreach (var kind in new[] { "plain", "shift", "tilt" })
    foreach (double stripOff in new[] { 0.0, 300.0, 600.0 })
    foreach (double panelOff in new[] { 0.0, 200.0, 744.0 })
    {
        var (s, p, q) = Notch(kind, true, stripOff, panelOff, 744);
        bool panelCanMove = kind == "plain" && panelOff < 744;
        bool ok = q == 0 && (kind == "plain"
            ? s == 0 && p == (panelCanMove ? 1 : 0)                       // the carousel never moves; the panel's own scroll gets the notch
            : stripOff >= 600 ? s == 0 : s == 1 && p == 0);                // Shift / tilt move the carousel (unless it is at its end)
        total++;
        if (!ok)
        {
            bad++;
            if (bad <= 6) Console.WriteLine($"  FAIL  {kind} notch over the carousel's content, strip at {stripOff}, panel at {panelOff}: strip moved {s}, panel's own scroll {p}, Quill scrolls {q}");
        }
    }
    Console.WriteLine($"  {(bad == 0 ? "PASS" : "FAIL")}  {total} notches: a plain notch over the content leaves the carousel where it is and reaches the panel's own scroll, unhandled, with no Quill-made scroll of the panel; Shift+wheel and tilt move the carousel");
    if (bad > 0) failed = true;
    // repeated notches: the model has NO CLOCK (Notch() takes no time and keeps no state between notches), so this
    // repeats one notch 1 to 5 times - it does not and cannot test fast notches. Run 30's 10/20/35/400 ms gaps and
    // the 324.0 DIP of the panel's own wheel were measured by the SCREEN (run 31 step 3: 324.0 / 321.9 at every gap), nothing here.
    int fastBad = 0;
    for (int count = 1; count <= 5; count++)
    {
        int reached = 0, quill = 0, strip = 0;
        for (int i = 0; i < count; i++) { var (s, p, q) = Notch("plain", true, 0, 0, 744); reached += p; quill += q; strip += s; }
        if (reached != count || quill != 0 || strip != 0) fastBad++;
    }
    Console.WriteLine($"  {(fastBad == 0 ? "PASS" : "FAIL")}  one to five plain notches over a carousel, in the model (no clock: the gap between notches does not enter it): each reaches the panel's own scroll and Quill scrolls nothing of its own, so there is nothing of Quill's to lose a notch (MODEL: how fast notches add up, and that the panel then moves the 324.0 DIP of run 30's control, is the screen's)");
    if (fastBad > 0) failed = true;
    // PanelTakes, as a table
    bool table = true;
    foreach (bool horiz in new[] { false, true })
    foreach (bool shift in new[] { false, true })
    foreach (bool strips in new[] { false, true })
        table &= WheelRoute.PanelTakes(horiz, shift, strips) == (!strips && !horiz && !shift);
    Console.WriteLine($"  {(table ? "PASS" : "FAIL")}  PanelTakes is true for a plain vertical notch over a strip that does not take it, and for nothing else (Shift, tilt, a strip that takes the wheel)");
    if (!table) failed = true;
    // the removed forwarding stays removed
    var wheelCode = CodeOf("src", "Quill", "Controls", "WheelRoute.cs");
    var stripCode0 = CodeOf("src", "Quill", "Controls", "StripScroll.cs");
    int leftovers = 0;
    foreach (var name in new[] { "PanelStep", "PanelTarget", "PanelFrom", "ForgetPending", "PendingLifetimeMs", "InterruptEventMs", "PanelNotchFraction" })
        leftovers += Count(wheelCode, name) + Count(stripCode0, name);
    foreach (var name in new[] { "ScrollPanel", "InFlight", "PanelFlight", "PlainWheelSeen" })
        leftovers += Count(stripCode0, name);
    Console.WriteLine($"  {(leftovers == 0 ? "PASS" : "FAIL")}  the Quill-made panel scroll is gone from the source: no PanelStep, PanelTarget, PanelFrom, ForgetPending, PendingLifetimeMs, InterruptEventMs, PanelNotchFraction, ScrollPanel, InFlight, PanelFlight or PlainWheelSeen in WheelRoute.cs or StripScroll.cs ({leftovers} left)");
    if (leftovers > 0) failed = true;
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
// Part E: 76.4, the dial under the columns that open above it
// =====================================================================
Console.WriteLine("== E. THE DIAL UNDER THE COLUMNS (76.4) ==");
{
    double w = 1440, h = 900;      // this PC maximized, one row at the top (76.2)
    var (cx, rest) = PanelPlacement.DialDockCentre(-1, -1, w, h, half, topInset, bottomReserve);
    double low = h - popOut - PanelPlacement.DialMargin, top = 52 + PanelPlacement.Gap;
    void Is(bool ok, string what) { Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) failed = true; }
    double ring = half + DialSize.DockPad - restingRimTop;
    Is(Math.Abs(rest - ring - 67) < 0.01 && Math.Abs(cx - ring - 24.6) < 0.05, $"at rest the ring starts 67 DIP down and 24.6 in (centre {cx:F1},{rest:F1})");
    Is(PanelPlacement.DialDrop(Array.Empty<double>(), top, rest, popOut, low) == 0, "nothing open: it stays there");
    double Layers(int n) => 32 + 8 + 37 + 61 * n;
    foreach (var (name, hs) in new[] { ("Precision alone", new[] { 232.0 }), ("two layers and the grid", new[] { Layers(3) }), ("those and Precision", new[] { Layers(3), 232 }) })
    {
        double y = rest + PanelPlacement.DialDrop(hs, top, rest, popOut, low), bottom = top + hs.Sum() + PanelPlacement.Gap * (hs.Length - 1);
        Is(y > rest && Math.Abs(y - popOut - PanelPlacement.DialMargin - bottom) < 0.01 && y <= low, $"{name}: the raised slot clears the column by {PanelPlacement.DialMargin} DIP (centre {y:F1}, column ends {bottom:F1})");
        var dial = new Disc(cx, y, popOut); var placed = new List<Box>(); double yy = top; bool still = true;
        foreach (double ph in hs) { var want = new Box(14, yy, 266, ph); var r = PanelPlacement.Place(want, w, h, Chrome(w), placed, dial, Math.Min(ph, paneMin)); still &= r.Box == want; placed.Add(r.Box); yy += ph + PanelPlacement.Gap; }
        Is(still, $"{name}: and the solver leaves every column where it stands");
    }
    double one = PanelPlacement.DialDrop(new[] { Layers(5), 232.0 }, top, rest, popOut, low);
    Is(Math.Abs(one - PanelPlacement.DialDrop(new[] { Layers(5) }, top, rest, popOut, low)) < 1e-9 && one > 0, "no room for both: it goes under the first, the second finds its own place");
    Is(PanelPlacement.DialDrop(new[] { Layers(5) }, top, rest, popOut, 548.5 - popOut - 12) == 0, "a short window: it stays, and the column keeps clear of it");
    Is(PanelPlacement.DialDrop(new[] { 40.0 }, top, 600, popOut, low) == 0, "a column that ends above it moves nothing");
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
#if NEGATIVE_CATCHERBG
    {
        // the round 8 review's mutant R7: the catcher loses its Transparent background, so the empty parts of a
        // carousel are not hit-testable and a notch over them never stands the strip aside. ONE anchor, exactly
        // once in the file's first match (the Bare button's own Transparent background comes later).
        Console.WriteLine("  NEGATIVE CONTROL CATCHERBG: the catcher has no Transparent background (the review's mutant R7)");
        string bg = Squash("Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),");
        string anchor = Squash("catcher = new Border {") ;
        int at = strip.IndexOf(anchor, StringComparison.Ordinal);
        if (at < 0 || strip.IndexOf(anchor, at + 1, StringComparison.Ordinal) >= 0 || !strip.Substring(at + anchor.Length).StartsWith(bg, StringComparison.Ordinal))
        {
            Console.WriteLine("  CONTROL ANCHOR NOT UNIQUE - this is NOT a check result");
            Environment.Exit(2);
        }
        strip = strip.Remove(at + anchor.Length, bg.Length);
    }
#endif
    var settings = CodeOf("src", "Quill", "Controls", "SettingsWindow.cs");
    var wheel = CodeOf("src", "Quill", "Controls", "ToolWheel.cs");
    var bars = CodeOf("src", "Quill", "Controls", "ChromeBars.cs");
    double gutter = Num(barsSrc, @"const double PaneScrollGutter = ([\d.]+);", "ChromeBars.PaneScrollGutter");
    // Round 8 controls: the pins on OnPlainWheel and StandAside are run against the member a
    // regression would leave behind.
#if NEGATIVE_WHEELFWD || NEGATIVE_NOSTANDASIDE || NEGATIVE_WRONGAXIS
    const string standAsideOk = "private static void StandAside(ScrollViewer strip) { strip.HorizontalScrollMode = ScrollMode.Disabled; strip.DispatcherQueue.TryEnqueue(() => strip.HorizontalScrollMode = ScrollMode.Auto); } ";
    const string plainHead = "private static void OnPlainWheel(ScrollViewer strip, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) { try { var p = e.GetCurrentPoint(strip).Properties; bool shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0; "
        + "if (!WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip: false)) return; ";
#endif
#if NEGATIVE_WHEELFWD
    Console.WriteLine("  NEGATIVE CONTROL WHEELFWD: rounds 2 to 7 - OnPlainWheel scrolls the panel itself and marks the notch handled");
    var stripPinCode = Code(plainHead + "ScrollPanel(strip, p.MouseWheelDelta); e.Handled = true; } catch { } } " + standAsideOk);
#elif NEGATIVE_NOSTANDASIDE
    Console.WriteLine("  NEGATIVE CONTROL NOSTANDASIDE: OnPlainWheel recognises the notch and leaves it unhandled without standing the strip aside (round 1)");
    var stripPinCode = Code(plainHead + "} catch { } } " + standAsideOk);
#elif NEGATIVE_WRONGAXIS
    Console.WriteLine("  NEGATIVE CONTROL WRONGAXIS: StandAside switches the VERTICAL mode off (it is already off - the strip would still turn the notch sideways)");
    var stripPinCode = Code(plainHead + "StandAside(strip); } catch { } } private static void StandAside(ScrollViewer strip) { strip.VerticalScrollMode = ScrollMode.Disabled; strip.DispatcherQueue.TryEnqueue(() => strip.VerticalScrollMode = ScrollMode.Auto); } ");
#else
    var stripPinCode = strip;
#endif
    int CountIn(string code, string member, string needle) => Member(code, member) is { } body ? Count(body, needle) : -1;
    var pins = new (string What, (bool Ok, string Why) R)[]
    {
        ("PanelLayout.ReflowCore reads the dial disc and places through PanelPlacement.Place",
            PinIn(layout, "private void ReflowCore()", "try { dial = _dial?.Invoke(); } catch { }",
                  "var placed = PanelPlacement.Place(want, hostW, hostH, chrome, panels, dial, min).Box;")),
        ("MainWindow.AttachChrome registers the dial as a disc and reflows when it moves",
            PinIn(main, "private void AttachChrome()", "_chromeBars.Layout.RegisterDial(() => wheel.Disc);",
                  "wheel.DiscChanged += () => _chromeBars?.Layout.Invalidate();")),
        ("(76.4) every reflow seats the dial before it reads the dial's disc",
            PinIn(layout, "private void ReflowCore()", "try { BeforeReflow?.Invoke(); } catch { }", "try { dial = _dial?.Invoke(); } catch { }")),
        ("(76.4) ChromeBars seats the dial under the open columns through PanelPlacement.DialDrop",
            PinIn(bars, "private void SeatDial()", "_h.Wheel.TopLeftSeat is { } seat", "_layout.HeightAtHome(id)",
                  "drop = PanelPlacement.DialDrop(columns, top, seat.RestY, seat.Rim, seat.LowestY);", "_h.Wheel.ColumnDrop = drop;")),
        ("(76.4) and only while they are up and the dial is docked top left",
            PinIn(wheel, "public (double RestY, double Rim, double LowestY)? TopLeftSeat",
                  "if (!_on || IsFreePlacement() || CurrentAnchor != DialAnchor.TopLeft) return null;", "AnchorPoint(DialAnchor.TopLeft).Y - _drop")),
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
                  "if (!verticalWheelMovesStrip) {", "catcher = new Border",
                  "Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),",
                  "Child = content,", "inner = catcher;",
                  "Content = inner,",
                  "Attach(sv, verticalWheelMovesStrip);",
                  "catcher?.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnPlainWheel(sv, e)), handledEventsToo: true);")),
        ("(round 8, 59.59) StripScroll.OnPlainWheel stands the strip aside for a plain notch",
            PinIn(stripPinCode, "private static void OnPlainWheel(ScrollViewer strip, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)",
                  "if (!WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip: false)) return;",
                  "StandAside(strip);")),
        ("(round 8, 59.59) StripScroll.OnPlainWheel does nothing else: no panel scroll of Quill's, no Handled (the notch must reach the panel's own ScrollViewer)",
            AbsentIn(stripPinCode, "private static void OnPlainWheel(ScrollViewer strip, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)",
                     "e.Handled", "ChangeView", "ScrollPanel", "VerticalOffset", "ScrollableHeight")),
        ("(round 8, 59.59) StripScroll.StandAside switches the strip's HORIZONTAL scroll mode off for the notch and restores it on the next dispatcher turn",
            PinIn(stripPinCode, "private static void StandAside(ScrollViewer strip)",
                  "strip.HorizontalScrollMode = ScrollMode.Disabled;",
                  "strip.DispatcherQueue.TryEnqueue(() => strip.HorizontalScrollMode = ScrollMode.Auto);")),
        ("(round 8, 59.59) StripScroll.StandAside touches no other axis and handles nothing",
            AbsentIn(stripPinCode, "private static void StandAside(ScrollViewer strip)", "VerticalScrollMode", "Handled", "ChangeView")),
        ("(round 8, 59.59) the only ChangeView in StripScroll is the strip's own move for Shift+wheel and tilt, in OnWheel",
            (Count(strip, ".ChangeView(") == 1 && CountIn(strip, "private static void OnWheel(ScrollViewer sv, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e, bool verticalWheelMovesStrip)", "sv.ChangeView(x, null, null, false);") == 1,
             $"{Count(strip, ".ChangeView(")} ChangeView calls")),
        ("CanvasPane pads its plate by the constants PlacementProof reads",
            PinIn(CodeOf("src", "Quill", "Controls", "CanvasPane.cs"),
                  "public CanvasPane(Panel host, PanelLayout layout, string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width = 300)",
                  "Width = width,",
                  "Padding = new Thickness(PlatePadLeft, PlatePadTop, PlatePadRight, PlatePadBottom),")),
        ("CanvasPane hosts _shadow in a 0x0 Canvas and sizes it from _root.SizeChanged so _frame measures to _root's height with shadow on and off",
            (PinIn(CodeOf("src", "Quill", "Controls", "CanvasPane.cs"),
                   "public CanvasPane(Panel host, PanelLayout layout, string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width = 300)",
                   "_shadow = PaneShadow.Create((int)PlateRadius);",
                   "var shadowHost = PaneShadow.CreateHost(_shadow);",
                   "_root.SizeChanged +=",
                   "PaneShadow.Place(_shadow, 0, 0, e.NewSize.Width, e.NewSize.Height);",
                   "_frame = new Grid { Width = width, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Children = { shadowHost, _root }, };").Ok
             && PinIn(CodeOf("src", "Quill", "Controls", "PaneShadow.cs"),
                      "public static Canvas CreateHost(Image shadow)",
                      "Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Children = { shadow },").Ok
             && PinIn(CodeOf("src", "Quill", "Controls", "PaneShadow.cs"),
                      "public static Image Create(int cornerRadius, bool hollow = false)",
                      "Width = 0, Height = 0, NineGrid = new Thickness(slice), Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,").Ok
             && Count(CodeOf("src", "Quill", "Controls", "PaneShadow.cs"), "HorizontalAlignment.Stretch") == 0
             && Count(CodeOf("src", "Quill", "Controls", "PaneShadow.cs"), "VerticalAlignment.Stretch") == 0, "")),
        ("(round 8, 59.59) StripScroll.OnWheel leaves a plain notch over a Settings strip alone (the panel's); the others go through StripTarget",
            PinIn(strip, "private static void OnWheel(ScrollViewer sv, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e, bool verticalWheelMovesStrip)",
                  "if (WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip)) return;",
                  "WheelRoute.StripTarget(",
                  "sv.ChangeView(x, null, null, false);")),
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
