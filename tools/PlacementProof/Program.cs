using System.Text.RegularExpressions;
using Quill.Controls;
using Box = Quill.Controls.PanelPlacement.Box;
using Disc = Quill.Controls.PanelPlacement.Disc;

// =====================================================================
// §59.2 and §59.3, measured against the SHIPPED functions.
//
//   Part A  (TODO 8.21) panels open clear of the dial - PanelPlacement.Place,
//           with the dial put where ToolWheel puts it (PanelPlacement.DialDockCentre).
//   Part B  (TODO 8.24) the wheel over a Settings carousel scrolls the panel -
//           WheelRoute.StripTarget.
//   Part C  source pins: the app still calls both.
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
if (!menuSrc.Contains("CellHeight = (30 + 2 * CellRise) * Scale"))
    throw new InvalidOperationException("source pin broken: BottomMenu.CellHeight's formula changed");
if (!wheelSrc.Contains("BottomMenu.Metrics.BottomInset + BottomMenu.Metrics.CellHeight + 10"))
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
// the natural heights screen run 26 showed (header ~34 + a 460 DIP body cap)
// and PaneMinHeight read from ChromeBars.
double paneMin = Num(barsSrc, @"const double PaneMinHeight = ([\d.]+);", "ChromeBars.PaneMinHeight");
var paneSpecs = new (string Id, double W, double H)[]
{
    ("Layers", 320, 494), ("Precision", 340, 420), ("Comments", 320, 300),
};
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
var hosts = new (string Name, double W, double H)[]
{
    ("screen run 26 window 837x550", 837, 550),
    ("large window 1440x860", 1440, 860),
    ("small window 700x480", 700, 480),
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
Console.WriteLine($"  {cases} pane placements (4 windows x 2 dial scales x 8 docks x 1..3 panes): {clear} clear of the dial,");
Console.WriteLine($"  {infeasible} where no position in the window keeps a pane of minimum height off the dial (not gated: the window cannot),");
foreach (var (k, v) in infeasibleBy) Console.WriteLine($"      of which {v} in the {k}");
Console.WriteLine($"  {shrunk} placed shorter than natural (to stay clear of the dial, or of each other).");
Console.WriteLine();

// The screen-run case itself, printed.
{
    var (cx, cy) = PanelPlacement.DialDockCentre(-1, -1, 837, 550, half, topInset, bottomReserve);
    var dial = new Disc(cx, cy, popOut);
    var r = Reflow(837, 550, dial, 1)[0];
    Console.WriteLine($"  SCREEN RUN 26's CASE: 837x550, default dial centre ({cx:F1},{cy:F1}) r {popOut:F1}");
    Console.WriteLine($"    Layers home ({r.Want.X:F0},{r.Want.Y:F0}) {r.Want.W:F0}x{r.Want.H:F0} -> placed ({r.R.Box.X:F0},{r.R.Box.Y:F0}) {r.R.Box.W:F0}x{r.R.Box.H:F0} [{r.R.Fit}], under dial: {UnderDial(r.R.Box, dial)}");
    if (UnderDial(r.R.Box, dial)) Fail("screen run 26's own case: the Layers panel is under the dial");
}
Console.WriteLine();

// ---- pinned panes: kept where the user put them unless under the dial -----
Console.WriteLine("== A2. A PANEL THE USER MOVED ==");
{
    double w = 1440, h = 860;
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
// Part C: source pins - the app still calls what Parts A and B proved
// =====================================================================
Console.WriteLine("== C. SOURCE PINS ==");
{
    var layout = Src("src", "Quill", "Controls", "PanelLayout.cs");
    var main = Src("src", "Quill", "MainWindow.xaml.cs");
    var strip = Src("src", "Quill", "Controls", "StripScroll.cs");
    var settings = Src("src", "Quill", "Controls", "SettingsWindow.cs");
    double gutter = Num(barsSrc, @"const double PaneScrollGutter = ([\d.]+);", "ChromeBars.PaneScrollGutter");
    var pins = new (string What, bool Ok)[]
    {
        ("PanelLayout places through PanelPlacement.Place", layout.Contains("PanelPlacement.Place(")),
        ("PanelLayout passes the dial disc to it", layout.Contains("_dial?.Invoke()")),
        ("MainWindow registers the dial as a disc", main.Contains("Layout.RegisterDial(")),
        ("MainWindow reflows when the dial moves or shows/hides", main.Contains("DiscChanged +=")),
        ("MainWindow no longer registers the dial by automation id", !main.Contains("RegisterByAutomationId(\"dial\"")),
        ("ToolWheel docks through PanelPlacement.DialDockCentre", wheelSrc.Contains("PanelPlacement.DialDockCentre(")),
        ("ToolWheel announces its disc from Place() and Shut()", Regex.Matches(wheelSrc, @"AnnounceDisc\(\);").Count >= 2),
        ("ChromeBars lets panes shrink (AllowShrink)", barsSrc.Contains("_layout.AllowShrink(")),
        ("ChromeBars keeps a scrollbar gutter on every pane's content", barsSrc.Contains("Margin = new Thickness(0, 0, PaneScrollGutter, 0)")),
        ($"the gutter ({gutter} DIP) is at least WinUI's expanded scrollbar (12) + 4", gutter >= 16),
        ("StripScroll routes the wheel through WheelRoute.StripTarget", strip.Contains("WheelRoute.StripTarget(")),
        ("StripScroll reads Shift", strip.Contains("VirtualKeyModifiers.Shift")),
        ("SettingsWindow's carousels leave the plain wheel to the panel", settings.Contains("StripScroll.Horizontal(content, verticalWheelMovesStrip: false)")),
    };
    foreach (var (what, ok) in pins)
    {
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}");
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
Console.WriteLine("        a moved pane stays put unless it is under the dial; the Settings wheel belongs to the panel; the wiring is pinned.");
return 0;
