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
            if (WheelRoute.PanelTarget(panelScrollable, panelOff, delta, WheelRoute.PanelPerNotch) != null) panel++;
            handled = true;
        }
        // 2. the strip ScrollViewer's own wheel handling (screen run 27)
        if (!handled && 600 - stripOff > 0.5) { strip++; handled = true; }
        // 3. StripScroll's handler (handledEventsToo)
        if (round2 && plainTakes)
        {
            if (!seen && WheelRoute.PanelTarget(panelScrollable, panelOff, delta, WheelRoute.PanelPerNotch) != null) panel++;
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
    double? down = WheelRoute.PanelTarget(744, 0, -120, WheelRoute.PanelPerNotch);
    double? up = WheelRoute.PanelTarget(744, 0, 120, WheelRoute.PanelPerNotch);
    double? atEnd = WheelRoute.PanelTarget(744, 744, -120, WheelRoute.PanelPerNotch);
    bool dirOk = down is { } d && d > 0 && up == null && atEnd == null;
    Console.WriteLine($"  {(dirOk ? "PASS" : "FAIL")}  PanelTarget: wheel down moves the panel toward its end ({down}), up at the top and down at the end do nothing");
    if (!dirOk) failed = true;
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
#if NEGATIVE_CLIP
Console.WriteLine("== D. PANE CONTENT BESIDE THE GUTTER  ***NEGATIVE CONTROL: round 1 (builder width, margin gutter)*** ==");
#else
Console.WriteLine("== D. PANE CONTENT BESIDE THE GUTTER, NOT CLIPPED BY IT (TODO 8.21, screen run 27) ==");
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
#if NEGATIVE_CLIP
        // round 1: the builder's own width stood (restated from ff5563d: Layers
        // 320, Precision 340, Comments 300 - Comments was narrow enough to escape)
        double measured = builderWidth ?? id switch { "Layers" => 320, "Precision" => 340, "Comments" => 300, _ => paneW };
        double arranged = paneW - gutter;                    // ... inside a margin of the gutter
#else
        double arranged = PanelPlacement.PaneContentWidth(paneW, gutter);
        double measured = arranged;                          // MakePane sets the width outright
        if (builderWidth is { } w0)
        {   // a builder width would be overwritten by MakePane, but it must not exist
            Console.WriteLine($"  FAIL  {id}: {builder} still sets Width = {w0} on its content");
            failed = true;
        }
#endif
        double clipped = Math.Max(0, measured - arranged);
        bool ok = clipped < 0.5 && arranged + gutter <= paneW + 0.01 && arranged > 0;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {id} ({paneW} DIP): content laid out at {arranged}, measured {measured}, clipped {clipped} DIP, gutter {gutter}");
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
        ("ToolWheel.Place announces the disc", PinIn(wheel, "private void Place()", "AnnounceDisc();")),
        ("ToolWheel.Shut announces the disc", PinIn(wheel, "private void Shut()", "AnnounceDisc();")),
        // §59.19 (round 2 review's green mutants B2 and B4)
        ("ToolWheel.Disc is the PAINTED dial (PopOut, not RingIn) whenever the dial is on and shown",
            PinIn(wheel, "public PanelPlacement.Disc? Disc =>",
                  "_on && _layer.Visibility == Visibility.Visible ? new PanelPlacement.Disc(_centre.X, _centre.Y, PopOut * _scale)")),
        ("ToolWheel.Disc names RingIn nowhere", AbsentIn(wheel, "public PanelPlacement.Disc? Disc =>", "RingIn")),
        ("ChromeBars.MakePane lays the content out at PaneContentWidth and lets the pane shrink",
            PinIn(bars, "private CanvasPane MakePane(string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width)",
                  "var body = build();",
                  "body.Width = PanelPlacement.PaneContentWidth(width, PaneScrollGutter);",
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
        ("StripScroll.ScrollPanel moves the nearest vertical ScrollViewer by PanelTarget",
            PinIn(strip, "private static void ScrollPanel(ScrollViewer strip, int wheelDelta)",
                  "WheelRoute.PanelTarget(panel.ScrollableHeight, panel.VerticalOffset, wheelDelta, WheelRoute.PanelPerNotch);",
                  "panel.ChangeView(null, to, null, false);")),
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
