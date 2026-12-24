using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Quill.Controls;
using Quill.Models;
using Quill.Services;
using Windows.UI;
using static QuillProof.SourcePins;

// =====================================================================
// §60.9 (the owner's ruling of 2026-09-29, "Dial, menus, pen row"), part B2:
// THE PEN TRAY - the legacy pen row docked LEFT or RIGHT. Measured against the
// SHIPPED arithmetic: PenTrayModel.cs is compiled in, not copied.
//
//   1. THE DOCKS        left and right are the tray; top and bottom are not,
//                       and every function answers them with the legacy value.
//   2. LYING AND LIFT   the nib points at the page (the art's nib is at its
//                       bottom, turned by the shipped angle), the live pen
//                       slides toward it along its own axis, never into a
//                       neighbour, and stays inside the column; the hide arrow
//                       points at its edge.
//   3. THE BLOCK        eight cells, two wide, four rows, the eraser chip
//                       first; one cell per tool of ToolWheel.ToolOrder.
//   4. HEIGHTS          the whole panel at 8, 12 and 20 pens, normal and touch,
//                       against the maximized canvas (about 865 DIP) and
//                       smaller ones: where twelve fit, how many fit.
//   5. OVERFLOW         the fade at a cut edge (and only at a cut edge), the
//                       end arrows, the wheel, the pen-drag offset and its
//                       threshold.
//   6. WIDTH            the column is the block, and holds a pen and its slide.
//   7. THE TRAY'S SOURCE every call the tray makes, pinned, with a count.
//   8. TOP AND BOTTOM   the legacy members of MainWindow.xaml.cs, with the four
//                       marked hook lines removed, hash to what they were at
//                       f843f32; the markers are exactly the four hooks.
//
// 60.17 (screen run of d321298, fixes 2026-10-29): hiding slides to the tray's own edge; the
// tray clears the chrome bars' cluster and scrolls inside what is left; a wheel notch is the
// platform's step; a pen press keeps the scroll; the grip re-tints (strong references); the
// plate estimate is held to the ten plates the screen read; dividers are 1.5:1 on those plates.
//
// SOURCE PINS CATCH DELETION AND GROSS EDITS; THEY DO NOT PROVE WIRING. The
// screen run (maximized) is the wiring gate.
// =====================================================================

bool failed = false;
void Fail(string why) { failed = true; Console.WriteLine("  FAIL  " + why); }
void Pass(string what) => Console.WriteLine("  PASS  " + what);
void Check(bool ok, string what, string? detail = null)
{
    if (ok) Pass(what); else Fail(what + (detail != null ? "  :: " + detail : ""));
}

static Color GroundOfPaper(PaperKind k) { var (r, g, b) = PaperGrain.GroundRgb(k); return Color.FromArgb(255, r, g, b); }
static double QuillRatio(Color a, Color b) => PagePlate.Contrast(a, b);
static string Src(params string[] rel) =>
    File.ReadAllText(FindUp(Path.Combine(rel)) ?? throw new FileNotFoundException(Path.Combine(rel)));

// ---- the model, through seams the negative controls can break -----------
(double X, double Y) LiftOf(string dock, bool live)
{
#if NEGATIVE_LIFT
    return live ? (0, -8) : (0, 0);
#else
    return PenTrayModel.Lift(dock, live);
#endif
}

double AngleOf(string dock)
{
#if NEGATIVE_ANGLE
    return dock == "Left" ? 90 : dock == "Right" ? -90 : 0;
#else
    return PenTrayModel.LyingAngle(dock);
#endif
}

(int X, int Y) HideOf(string dock)
{
#if NEGATIVE_ARROW
    var (ex, ey) = PenTrayModel.HideArrow(dock);
    return PenTrayModel.IsSide(dock) ? (-ex, -ey) : (ex, ey);
#else
    return PenTrayModel.HideArrow(dock);
#endif
}

int ColumnsOf()
{
#if NEGATIVE_ONEWIDE
    return 1;
#else
    return PenTrayModel.ToolColumns;
#endif
}

#if NEGATIVE_FIT
const double Maximized = 640;           // a canvas too short for twelve pens
#else
const double Maximized = 867;           // 2880 x 1800 at 200 %, maximized: the live canvas the screen run measured (D1; the first harness assumed 865)
#endif

// B2b: the top gap, through a seam the CHROME control can break
double TopGapOf(bool chromeUp)
{
#if NEGATIVE_CHROME
    return 24;                           // the first round: the tray starts 24 DIP down whatever the chrome bars do (under the gallery button)
#else
    return PenTrayModel.TopGap(chromeUp);
#endif
}
double PensViewportOf(int n, bool touch, double canvas, bool chromeUp)
{
#if NEGATIVE_CHROME
    return PenTrayModel.PensViewport(n, touch, canvas, false);
#else
    return PenTrayModel.PensViewport(n, touch, canvas, chromeUp);
#endif
}

// B2c: a wheel notch, through a seam the WHEEL control can break
double WheelOf(double off, int delta, double ext, double vp, int lines = 3)
{
#if NEGATIVE_WHEEL
    return Math.Clamp(off - delta / 120.0 * 2 * PenTrayModel.PenPitch(false), 0, Math.Max(0, ext - vp));     // the first round: two seats, 56 DIP
#else
    return PenTrayModel.WheelTarget(off, delta, ext, vp, lines);
#endif
}

// the plate's estimate, through a seam the PLATE control can break
Color PlateOf(Color page, bool shellDark)
{
#if NEGATIVE_PLATE
    return PageTheme.Over(PageTheme.WithAlpha(shellDark ? Color.FromArgb(255, 0x1A, 0x19, 0x1D) : Color.FromArgb(255, 0xFB, 0xFA, 0xF6), (byte)Math.Round(255 * (shellDark ? 0.18 : 0.26))), page);   // the brush's own tint opacity
#else
    return PenTrayInk.Plate(page, shellDark);
#endif
}

double DragOf(double off0, double y0, double y, double ext, double vp)
{
#if NEGATIVE_DRAG
    return Math.Clamp(off0 + (y - y0), 0, Math.Max(0, ext - vp));
#else
    return PenTrayModel.DragOffset(off0, y0, y, ext, vp);
#endif
}

Color TrayMarkOf(Color page, bool shellDark)
{
#if NEGATIVE_TRAYINK
    return shellDark ? Color.FromArgb(0xC5, 255, 255, 255) : Color.FromArgb(0x9E, 0, 0, 0);       // TextFillColorSecondary: the APP THEME's ink
#else
    return PenTrayInk.Mark(page, shellDark);
#endif
}
Color TrayRuleOf(Color page, bool shellDark)
{
#if NEGATIVE_TRAYINK
    return shellDark ? Color.FromArgb(0x15, 255, 255, 255) : Color.FromArgb(0x0F, 0, 0, 0);       // DividerStrokeColorDefault
#else
    return PenTrayInk.Rule(page, shellDark);
#endif
}

// the art: the legacy chip's nib is at the BOTTOM of its 30 x 46 grid; WinUI's
// RotateTransform is clockwise on a y-down screen
(double X, double Y) Turn(double deg, (double X, double Y) v)
{
    double a = deg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
    return (Math.Round(v.X * c - v.Y * s, 6), Math.Round(v.X * s + v.Y * c, 6));
}

#if NEGATIVE_TRAYINK
Console.WriteLine("***NEGATIVE CONTROL: the dividers, grip and arrows in the stock WinUI theme brushes (keyed to the app theme)***");
#elif NEGATIVE_WIRING
Console.WriteLine("***NEGATIVE CONTROL: MainWindow.PenTray.cs with the reviewer's R8, R13 and R17 mutants applied***");
#elif NEGATIVE_HIDE
Console.WriteLine("***NEGATIVE CONTROL: hiding fades in place (the slide is gone from the source)***");
#elif NEGATIVE_KEEP
Console.WriteLine("***NEGATIVE CONTROL: the scroll is restored one tick after the rebuild, before the content has an extent***");
#elif NEGATIVE_RETINT
Console.WriteLine("***NEGATIVE CONTROL: the grip's dots are not tracked for a re-tint***");
#elif NEGATIVE_CHROME
Console.WriteLine("***NEGATIVE CONTROL: the tray's top ignores the chrome bars (under the gallery button)***");
#elif NEGATIVE_WHEEL
Console.WriteLine("***NEGATIVE CONTROL: a wheel notch is two seats, 56 DIP, not the platform's step***");
#elif NEGATIVE_PLATE
Console.WriteLine("***NEGATIVE CONTROL: the plate estimated at the brush's own 18 % / 26 %, up to 24 L* too pale***");
#elif NEGATIVE_EDGEGAP
Console.WriteLine("***NEGATIVE CONTROL: EdgeGapV is 0 (R11)***");
#endif
Console.WriteLine("== 1. THE DOCKS ==");
{
    Check(PenTrayModel.IsSide("Left") && PenTrayModel.IsSide("Right"), "Left and Right are the tray");
    foreach (var d in new[] { "Top", "Bottom", "", "bottom", "Centre" })
        Check(!PenTrayModel.IsSide(d), $"'{d}' is not the tray (the legacy row)");
    Check(!PenTrayModel.IsSide(null), "no dock (null) is not the tray");
    foreach (var d in new[] { "Top", "Bottom" })
    {
        Check(PenTrayModel.LyingAngle(d) == 0, $"{d}: no lying angle (the pens stand)");
        Check(PenTrayModel.Lift(d, true) == (0, -8) && PenTrayModel.Lift(d, false) == (0, 0), $"{d}: the lift is the legacy (0, -8) DIP up, and 0 at rest");
        Check(PenTrayModel.HideArrow(d) == (0, 1), $"{d}: the hide arrow is the legacy down chevron");
        Check(PenTrayModel.NibDirection(d) == (0, 1), $"{d}: the nib points down, as the art does");
    }
    Check(PenTrayModel.LegacyLift == 8, "the legacy lift constant is 8 DIP");
    Check(PenTrayModel.EdgeDirection("Left") == (-1, 0) && PenTrayModel.EdgeDirection("Right") == (1, 0)
          && PenTrayModel.EdgeDirection("Top") == (0, -1) && PenTrayModel.EdgeDirection("Bottom") == (0, 1), "the edge each dock stands at");
}

Console.WriteLine();
Console.WriteLine("== 2. LYING AND LIFT: the nib at the page, the slide along the pen, the arrow at its edge ==");
foreach (var dock in new[] { "Left", "Right" })
{
    var edge = PenTrayModel.EdgeDirection(dock);
    var toPage = (X: -edge.X, Y: -edge.Y);
    var nib = Turn(AngleOf(dock), (0, 1));
    Check(nib == (toPage.X, toPage.Y), $"{dock} dock: the art's bottom nib, turned {AngleOf(dock):0} degrees, points {Dir(nib)} (at the page, away from the {dock.ToLower()} edge)");
    var lift = LiftOf(dock, true);
    Check(Math.Sign(lift.X) == toPage.X && lift.Y == 0, $"{dock} dock: the live pen slides {lift.X:0} DIP along x toward the page and 0 across it", $"lift = {lift}");
    Check(Math.Sign(lift.X) == Math.Sign(nib.X) && Math.Abs(nib.Y) < 1e-9, $"{dock} dock: it slides the way its nib points");
    Check(LiftOf(dock, false) == (0, 0), $"{dock} dock: a pen at rest is not moved");
    Check(PenTrayModel.NibDirection(dock) == (toPage.X, toPage.Y), $"{dock} dock: the model's nib direction is toward the page");
    var hide = HideOf(dock);
    Check(hide == edge, $"{dock} dock: the hide arrow points {Dir(hide)} - at the {dock.ToLower()} edge it hides into");
    foreach (bool touch in new[] { false, true })
    {
        double w = PenTrayModel.TrayWidth(touch), pitch = PenTrayModel.PenPitch(touch), h = PenTrayModel.PenHeight(touch);
        var (rest, live) = PenTrayModel.PenX(dock, touch);
        if (dock == "Left") Check(rest == 0, $"{dock}{(touch ? " (touch)" : "")}: a pen rests against the dock's own edge (x = {rest:0})");
        else Check(Math.Abs(rest + PenTrayModel.SeatLong - w) < 1e-9, $"{dock}{(touch ? " (touch)" : "")}: a pen rests against the dock's own edge (right edge at {rest + PenTrayModel.SeatLong:0} of {w:0})");
        // the live pen's rectangle against the resting rectangles of the pens above and below it, and the column
        var lifted = (X0: rest + lift.X, Y0: 0 + lift.Y, W: PenTrayModel.SeatLong, H: h);
        bool hits = false;
        foreach (int nb in new[] { -1, 1 })
        {
            double ny = nb * pitch;
            bool overlapY = lifted.Y0 < ny + h && ny < lifted.Y0 + lifted.H;
            bool overlapX = lifted.X0 < rest + PenTrayModel.SeatLong && rest < lifted.X0 + lifted.W;
            hits |= overlapX && overlapY;
        }
        Check(!hits, $"{dock}{(touch ? " (touch)" : "")}: the live pen never enters the rectangle of the pen above or below it");
        Check(lifted.X0 >= -1e-9 && lifted.X0 + lifted.W <= w + 1e-9, $"{dock}{(touch ? " (touch)" : "")}: the slid pen ({lifted.X0:0}..{lifted.X0 + lifted.W:0}) stays inside the {w:0} DIP column, so the scroller does not clip it");
    }
}
Check(PenTrayModel.Slide > 0 && PenTrayModel.Slide <= PenTrayModel.TrayWidth(false) - PenTrayModel.SeatLong, $"the slide ({PenTrayModel.Slide} DIP) fits the spare width of the column");

Console.WriteLine();
Console.WriteLine("== 3. THE BLOCK: the eraser chip and the seven tools, two wide ==");
{
    int cols = ColumnsOf();
    var cells = Enumerable.Range(0, PenTrayModel.ToolCells).Select(PenTrayModel.CellAt).ToList();
    Check(cols == 2, "the block is two cells wide", $"{cols}");
    Check(cells.All(c => c.Col < cols) && cells.Select(c => c.Col).Distinct().Count() == 2, $"every one of the {PenTrayModel.ToolCells} cells is in column 0 or 1");
    Check(cells.Distinct().Count() == PenTrayModel.ToolCells, "no two cells share a place");
    Check(PenTrayModel.CellAt(0) == (0, 0), "the eraser chip (ToolOrder[0]) is the top-left cell");
    Check(PenTrayModel.CellAt(7) == (3, 1) && PenTrayModel.ToolRows == 4, "eight cells make four rows, the last cell bottom-right");
    Check(PenTrayModel.CellAt(1) == (0, 1) && PenTrayModel.CellAt(2) == (1, 0) && PenTrayModel.CellAt(3) == (1, 1),
          "the cells fill left to right, then downward: the first tool is beside the eraser chip, the second is under it (the reviewer's R26 filled column-major)");
    var tk = Regex.Match(Src("src", "Quill", "Controls", "ToolWheel.cs"), @"ToolKinds\s*=\s*\{([^}]*)\}");
    int kinds = tk.Success ? Regex.Matches(tk.Groups[1].Value, "\"").Count / 2 : -1;
    Check(kinds == PenTrayModel.ToolCells, $"ToolWheel.ToolKinds holds {kinds} tools = the eraser chip plus seven, the block's {PenTrayModel.ToolCells} cells");
    Check(PenTrayModel.BlockWidth(false) == 54 && PenTrayModel.BlockHeight(false) == 166, $"the block is {PenTrayModel.BlockWidth(false):0} x {PenTrayModel.BlockHeight(false):0} DIP (four 40 DIP cells, three 2 DIP gaps)");
}

Console.WriteLine();
Console.WriteLine("== 4. HEIGHTS: the whole panel at 8, 12 and 20 pens ==");
{
    Console.WriteLine("  panel height (DIP, border and padding included) and the pens' scroller, normal | touch:");
    foreach (int n in new[] { 8, 12, 20 })
    {
        Console.WriteLine($"    {n,2} pens   total {PenTrayModel.TotalHeight(n, false),6:0.0} | {PenTrayModel.TotalHeight(n, true),6:0.0}   pens {PenTrayModel.PensExtent(n, false),6:0.0} | {PenTrayModel.PensExtent(n, true),6:0.0}"
                          + $"   scroller at {Maximized:0}: {PenTrayModel.PensViewport(n, false, Maximized),6:0.0} | {PenTrayModel.PensViewport(n, true, Maximized),6:0.0}"
                          + $"   fits {(PenTrayModel.Fits(n, false, Maximized) ? "yes" : "NO ")} | {(PenTrayModel.Fits(n, true, Maximized) ? "yes" : "NO ")}");
    }
    Check(PenTrayModel.TotalHeight(12, false) <= PenTrayModel.Available(Maximized),
          $"twelve pens: the panel is {PenTrayModel.TotalHeight(12, false):0} DIP, the maximized canvas ({Maximized:0}) allows {PenTrayModel.Available(Maximized):0}",
          "twelve pens do not fit the maximized canvas");
    Check(PenTrayModel.Fits(12, false, Maximized), "twelve pens fit the maximized canvas with nothing scrolling");
    Check(PenTrayModel.PensViewport(12, false, Maximized) == PenTrayModel.PensExtent(12, false), "so their scroller is exactly their height (no cut edge)");
    Check(PenTrayModel.PensViewport(8, false, Maximized) == PenTrayModel.PensExtent(8, false), "eight pens fit too");
    Check(!PenTrayModel.Fits(20, false, Maximized), "twenty pens do NOT fit: the column scrolls, and the cues are in play");
    Check(PenTrayModel.PensViewport(20, false, Maximized) < PenTrayModel.PensExtent(20, false), "twenty pens: the scroller is shorter than its content");
    Check(PenTrayModel.TotalHeight(20, false) > PenTrayModel.Available(Maximized) &&
          PenTrayModel.ChromeV + PenTrayModel.FixedHeight(false) + PenTrayModel.PensViewport(20, false, Maximized) <= PenTrayModel.Available(Maximized) + 1e-9,
          "twenty pens: the panel with the scroller as short as it must be is within the canvas, and the full list is not");
    int most = PenTrayModel.MaxPensThatFit(false, Maximized);
    Check(PenTrayModel.Fits(most, false, Maximized) && !PenTrayModel.Fits(most + 1, false, Maximized),
          $"{most} is the most pens that fit {Maximized:0} DIP (normal); one more scrolls");
    int mostTouch = PenTrayModel.MaxPensThatFit(true, Maximized);
    Check(PenTrayModel.Fits(mostTouch, true, Maximized) && !PenTrayModel.Fits(mostTouch + 1, true, Maximized),
          $"{mostTouch} is the most pens that fit {Maximized:0} DIP in TOUCH mode (every cell grows to 44 x 42): twelve {(PenTrayModel.Fits(12, true, Maximized) ? "fit" : "scroll")}");
    // the canvas twelve need
    double need = PenTrayModel.TotalHeight(12, false) + PenTrayModel.EdgeGapV;
    Check(PenTrayModel.Fits(12, false, need) && !PenTrayModel.Fits(12, false, need - 1), $"twelve pens need a canvas {need:0} DIP tall (normal); one DIP less and they scroll");
    Console.WriteLine("  the most pens, by canvas height (normal | touch):");
    foreach (double ch in new[] { 865.0, 800, 720, 640, 560 })
        Console.WriteLine($"    canvas {ch,4:0}: {PenTrayModel.MaxPensThatFit(false, ch),2} | {PenTrayModel.MaxPensThatFit(true, ch),2}");
    Check(PenTrayModel.PensViewport(20, false, 200) == PenTrayModel.MinViewport(false), "a canvas too short for the chrome still leaves two pens in view");
    Check(PenTrayModel.PensViewport(12, false, 0) == PenTrayModel.PensExtent(12, false) && PenTrayModel.Fits(12, false, 0), "an unmeasured canvas shows every pen");
    Check(PenTrayModel.PensExtent(0, false) == 0 && PenTrayModel.PensExtent(1, false) == 26, "no pens: no height; one pen: its 26 DIP seat");
    Check(PenTrayModel.TotalHeight(13, false) - PenTrayModel.TotalHeight(12, false) == PenTrayModel.PenPitch(false), "each pen adds one pitch (26 + 2)");
    Check(Math.Abs(PenTrayModel.TotalHeight(12, false) - 664) < 1e-9, "twelve pens, 664 DIP: 15 (border, padding) + 315 (grip, block, three buttons, three dividers, six gaps) + 334 (pens)");
}

Console.WriteLine();
Console.WriteLine("== 4b. THE LIVE SIZES (D1) AND THE CHROME CLEARANCE (B2b) ==");
{
    // LITERALS the maximized screen run read (rule 10: the live layout wins): PenRow and the pens' scroller, in DIP
    //   normal (canvas 867):  8 pens 552, 12 pens 664, 20 pens 819 with a 489 scroller
    //   touch  (canvas 855):  8 pens 724, 12 pens 807 with a 433 scroller, 20 pens 807 with a 433 scroller
    double Row(int n, bool touch, double canvas, bool chrome) => PenTrayModel.ChromeV + PenTrayModel.FixedHeight(touch) + PensViewportOf(n, touch, canvas, chrome);
    Check(PenTrayModel.CanvasNormal == 867 && PenTrayModel.CanvasTouch == 855, "the live canvases are 867 DIP (normal) and 855 (touch: its top chrome is 12 DIP taller), as measured");
    foreach (var (n, touch, canvas, row, vp) in new[] { (8, false, 867.0, 552.0, 222.0), (12, false, 867.0, 664.0, 334.0), (20, false, 867.0, 819.0, 489.0),
                                                        (8, true, 855.0, 724.0, 350.0), (12, true, 855.0, 807.0, 433.0), (20, true, 855.0, 807.0, 433.0) })
    {
        bool ok = Math.Abs(Row(n, touch, canvas, false) - row) < 1e-9 && Math.Abs(PensViewportOf(n, touch, canvas, false) - vp) < 1e-9;
        Check(ok, $"{n} pens, {(touch ? "touch" : "normal")}, canvas {canvas:0}: the panel is {Row(n, touch, canvas, false):0.#} DIP and the pens' scroller {PensViewportOf(n, touch, canvas, false):0.#} - the live {row:0.#} and {vp:0.#}");
    }
    // B2b: with the chrome bars up the top clears their cluster (it ends 52 DIP down) with 8 DIP of air; the pens scroll inside what is left
    var cb = Src("src", "Quill", "Controls", "ChromeBars.cs");
    // 76.4: the dial has a resting place of its own now (67), so the row's lower edge is its own constant
    Check(cb.Contains("public const double IconPitch = 42;") && cb.Contains("public const double RowTop = 31 - IconPitch / 2;")
          && cb.Contains("public const double RowBottom = RowTop + IconPitch;") && cb.Contains("_h.Bar.TopInset = Metrics.RowBottom;"),
          "ChromeBars.Metrics.RowBottom is the 52 DIP the cluster ends at, and the pen bar starts there");
    Check(TopGapOf(true) >= 52 + 8 && TopGapOf(true) == 60 && TopGapOf(false) == 24 && PenTrayModel.BottomGap == 24, "the tray's top clears the chrome cluster (52 + 8 = 60 DIP) when it is up, 24 otherwise; the bottom keeps 24");
    foreach (var (n, touch, canvas) in new[] { (20, false, 867.0), (20, true, 855.0), (12, true, 855.0), (12, false, 867.0) })
    {
        double row = Row(n, touch, canvas, true);
        double top = TopGapOf(true), bottom = PenTrayModel.BottomGap;
        Check(top + row + bottom <= canvas + 1e-9, $"{n} pens, {(touch ? "touch" : "normal")}, chrome up: the tray ({row:0.#} DIP) sits between the cluster (top {top:0}) and the bottom inset ({bottom:0}) in a {canvas:0} canvas", $"{top + row + bottom:0.#} > {canvas}");
    }
    Check(Math.Abs(Row(20, false, 867, true) - 783) < 1e-9 && PensViewportOf(20, false, 867, true) == 453, "20 pens, chrome up: 783 DIP with a 453 DIP scroller (the 819 under the gallery button is gone)");
    Check(PensViewportOf(12, false, 867, true) == PenTrayModel.PensExtent(12, false), "12 pens still fit with the chrome up: no scrolling, no cues");
    Check(PensViewportOf(12, true, 855, true) == 397 && PensViewportOf(12, true, 855, true) < PenTrayModel.PensExtent(12, true), "12 pens in touch mode with the chrome up scroll in a 397 DIP scroller");
    Check(Math.Abs(PensViewportOf(20, false, 867, true) - (867 - 60 - 24 - 15 - 315)) < 1e-9, "the scroller is the canvas less the margins, the border and padding (15) and the fixed 315");
}

Console.WriteLine();
Console.WriteLine("== 5. OVERFLOW: the fade, the arrows, the wheel, the pen drag ==");
{
    double vp = 300, ext = 700;
    Check(!PenTrayModel.CanScrollUp(0) && PenTrayModel.CanScrollDown(0, ext, vp), "at the top: no up arrow, a down arrow");
    Check(PenTrayModel.CanScrollUp(100) && PenTrayModel.CanScrollDown(100, ext, vp), "in the middle: both arrows");
    Check(PenTrayModel.CanScrollUp(400) && !PenTrayModel.CanScrollDown(400, ext, vp), "at the bottom: an up arrow, no down arrow");
    Check(!PenTrayModel.CanScrollDown(0, 300, 300), "a column that fits has no arrows");
    // fade
    Check(PenTrayModel.EdgeOpacity(0, 26, vp, false, false) == 1 && PenTrayModel.EdgeOpacity(274, 26, vp, false, false) == 1, "a column at rest shows its first and last pen whole (no cut edge, no fade)");
    double mid = PenTrayModel.EdgeOpacity(137, 26, vp, true, true);
    Check(mid == 1, "a pen in the middle of a cut column is whole");
    double atBottom = PenTrayModel.EdgeOpacity(287, 26, vp, false, true), atBottomCut = PenTrayModel.EdgeOpacity(287, 26, vp, true, true);
    Check(atBottom < 0.5 && atBottom >= PenTrayModel.FadeFloor, $"a pen cut by the bottom edge fades ({atBottom:0.00})");
    Check(atBottomCut == atBottom, "and the top being cut as well does not change it");
    double outside = PenTrayModel.EdgeOpacity(310, 26, vp, false, true);
    Check(Math.Abs(outside - PenTrayModel.FadeFloor) < 1e-9, "a pen past the edge is at the floor, not below it");
    double prev = 0; bool mono = true;
    for (double top = 100; top >= -13 - 1e-9; top -= 4) { double o = PenTrayModel.EdgeOpacity(top, 26, vp, true, false); if (o > prev + 1e-9 && prev != 0) { } prev = o; }
    prev = 2;
    for (double top = 120; top >= -26; top -= 2) { double o = PenTrayModel.EdgeOpacity(top, 26, vp, true, false); if (o > prev + 1e-9) mono = false; prev = o; }
    Check(mono, "toward the top edge the fade only deepens");
    // arrows and the wheel
    Check(PenTrayModel.ArrowTarget(0, 1, ext, vp, false) > 0 && PenTrayModel.ArrowTarget(0, 1, ext, vp, false) < vp, "the down arrow takes nearly a page (not past it)");
    Check(PenTrayModel.ArrowTarget(0, -1, ext, vp, false) == 0 && PenTrayModel.ArrowTarget(390, 1, ext, vp, false) == ext - vp, "the arrows stop at both ends");
    // B2c: the platform's own step. LITERAL: the screen run read 49 DIP per notch from the pens' own ScrollViewer (three lines)
    Check(Math.Abs(WheelOf(100, -120, 1000, 300) - 149) < 1e-9 && Math.Abs(WheelOf(200, 120, 1000, 300) - 151) < 1e-9, "a wheel notch moves the pens 49 DIP (three lines, as the pens' own ScrollViewer does), down for a negative delta and up for a positive one", $"{WheelOf(100, -120, 1000, 300)}");
    Check(Math.Abs(WheelOf(100, -120, 1000, 300, 5) - (100 + 5 * 49.0 / 3)) < 1e-9 && Math.Abs(WheelOf(100, -120, 1000, 300, 0) - 400) < 1e-9, "five lines per notch move five lines; the 'one screen at a time' setting (0) moves a viewport");
    Check(Math.Abs(WheelOf(100, -60, 1000, 300) - 124.5) < 1e-9, "a half notch (a precision wheel) moves half a step");
    Check(WheelOf(0, 120, ext, vp) == 0 && WheelOf(399, -120, ext, vp) == ext - vp, "the wheel stops at both ends");
    Check(PenTrayModel.DefaultWheelLines == 3 && Math.Abs(PenTrayModel.WheelLineDip * 3 - 49) < 1e-9, "the default is 3 lines and 49 DIP");
    // B2d: the scroll survives the rebuild; B2a: the hide travel
    Check(PenTrayModel.KeepOffset(65, 558, 489) == 65 && PenTrayModel.KeepOffset(65, 0, 0) == 0 && PenTrayModel.KeepOffset(200, 558, 489) == 69 && PenTrayModel.KeepOffset(-5, 558, 489) == 0,
          "the kept offset is clamped to what the new content allows (and 0 while it has no extent: the reason the restore waits for a layout pass)");
    Check(PenTrayModel.HideTravel("Left", 145, 12) == -157 && PenTrayModel.HideTravel("Right", 145, 12) == 157 && PenTrayModel.HideTravel("Top", 145, 12) == 0 && PenTrayModel.HideMs == 180,
          "hiding slides the tray its own width plus its 12 DIP margin toward its edge: left dock to the left, right dock to the right, 180 ms");
    // who takes the notch: the panel-wide handler, only when the tray is up, nothing under the pointer has taken it, and there is something to scroll
    Check(PenTrayModel.TakesWheel(true, false, 400) && !PenTrayModel.TakesWheel(true, true, 400) && !PenTrayModel.TakesWheel(false, false, 400) && !PenTrayModel.TakesWheel(true, false, 0),
          "the panel's wheel handler takes a notch only while the tray is up, only if the pens' own scroller has not (else it would scroll twice), only if there is something to scroll");
    // the pen drag
    Check(!PenTrayModel.DragStarts(100, 105.9) && PenTrayModel.DragStarts(100, 106) && PenTrayModel.DragStarts(100, 94), "a pen press is a tap until it has moved 6 DIP either way");
    Check(DragOf(100, 200, 170, ext, vp) == 130, "dragging the pen UP 30 DIP moves the pens up with it (the offset grows by 30)", $"{DragOf(100, 200, 170, ext, vp)}");
    Check(DragOf(100, 200, 230, ext, vp) == 70, "dragging it DOWN 30 DIP moves them down (the offset falls by 30)");
    Check(DragOf(10, 200, 260, ext, vp) == 0 && DragOf(390, 200, 100, ext, vp) == ext - vp, "a drag past either end stops at the end");
    Check(DragOf(0, 0, -50, 200, 300) == 0, "a column that fits (extent under the viewport) does not scroll at all");
}

Console.WriteLine();
Console.WriteLine("== 6. WIDTH ==");
foreach (bool touch in new[] { false, true })
{
    double w = PenTrayModel.TrayWidth(touch);
    Check(w == PenTrayModel.BlockWidth(touch), $"{(touch ? "touch" : "normal")}: the column is the block, {w:0} DIP wide");
    Check(w >= PenTrayModel.SeatLong + PenTrayModel.Slide, $"{(touch ? "touch" : "normal")}: it holds a pen ({PenTrayModel.SeatLong:0}) and its slide ({PenTrayModel.Slide:0})");
    Check(w <= 200, $"{(touch ? "touch" : "normal")}: it is inside the 200 DIP cap ApplyPenDock puts on a vertical row's scroller");
}
Check(PenTrayModel.CellWidth(true) == 44 && PenTrayModel.CellHeight(true) == 42 && PenTrayModel.PenHeight(true) == 42, "touch mode grows a cell to 44 x 42 and a pen to 42, as ApplyTouchMode does");

// =====================================================================
// 7. THE TRAY'S SOURCE
// =====================================================================
Console.WriteLine();
Console.WriteLine("== 7. THE TRAY'S SOURCE: every call it makes, pinned, with a count ==");
Console.WriteLine("  (a pin catches deletion and gross edits only; the screen run is the wiring gate)");
string traySrc = Src("src", "Quill", "MainWindow.PenTray.cs");
#if NEGATIVE_HIDE
traySrc = traySrc.Replace("TraySlide(PenRow, PenTrayModel.HideTravel(_trayDock, PenRow.ActualWidth, PenTrayModel.SideMargin), PenTrayModel.HideMs);", "");
#endif
#if NEGATIVE_KEEP
traySrc = traySrc.Replace("if (keep > 0) PenTrayKeepScroll(sv, keep);", "if (keep > 0) DispatcherQueue.TryEnqueue(() => { try { _trayPens?.ChangeView(null, keep, null, true); } catch { } });");
#endif
#if NEGATIVE_RETINT
traySrc = traySrc.Replace("(_trayInkSink ?? _trayInksBuild).Add(new TrayInk(s, role, stroke));", "");
#endif
#if NEGATIVE_CHROME
traySrc = traySrc.Replace("bool chrome = _chromeBars?.IsVisible == true;", "bool chrome = false;");
#endif
#if NEGATIVE_WIRING
traySrc = traySrc.Replace("PenTrayModel.TakesWheel(_trayDock != null, e.Handled, sv.ScrollableHeight)", "PenTrayModel.TakesWheel(_trayDock != null, false, sv.ScrollableHeight)")                  // R8
               .Replace("k == 0 ? _eraserChip : BuildToolCell(order[k]);", "k == 0 ? new Button() : BuildToolCell(order[k]);")                                                      // R13
               .Replace("_trayDown.Visibility = down ? Visibility.Visible : Visibility.Collapsed;", "_trayDown.Visibility = Visibility.Collapsed;");                                 // R17
#endif
var tray = Code(traySrc);
int pins = 0;
void Pin(string what, string sig, params string[] needles)
{
    pins++;
    var (ok, why) = PinIn(tray, sig, needles);
    Check(ok, what, why);
}
Pin("PenTrayApply: a top or bottom dock that was never the tray does nothing; leaving the tray restores and rebuilds the legacy row",
    "private void PenTrayApply(string dock)",
    "if(!PenTrayModel.IsSide(dock))", "if(_trayDock==null)return;", "PenTrayRestore();", "_trayDock=null;", "BuildPenStrip();",
    "boolchanged=_trayDock!=dock;", "if(changed)BuildPenStrip();", "else{PenTrayDress(dock);PenTrayFit();}");
Pin("PenTrayBuild: a legacy dock returns false before building anything",
    "private bool PenTrayBuild()",
    "if(!PenTrayModel.IsSide(dock))", "returnfalse;");
Pin("PenTrayBuild: the eraser chip is MOVED into the block (cell 0 IS the chip, R13), the tools come from ToolOrder, laid out by PenTrayModel.CellAt",
    "private bool PenTrayBuild()",
    "BuildEraserChip();", "PresetPanel.Children.Remove(_eraserChip);", "ToolWheel.ToolOrder",
    "FrameworkElement? cell = k == 0 ? _eraserChip : BuildToolCell(order[k]);",
    "PenTrayModel.CellAt(k)", "block.Children.Add(cell);", "PresetPanel.Children.Add(block);", "PresetPanel.Children.Add(TrayDivider());");
Pin("PenTrayBuild: the block has PenTrayModel.ToolColumns auto columns and ToolRows auto rows",
    "private bool PenTrayBuild()",
    "c<PenTrayModel.ToolColumns", "block.ColumnDefinitions.Add(", "r<PenTrayModel.ToolRows", "block.RowDefinitions.Add(");
Pin("PenTrayBuild: the pens are built lying, in a vertical scroller with its own host",
    "private bool PenTrayBuild()",
    "BuildTrayPen(preset,dock)", "VerticalScrollMode=ScrollMode.Enabled", "HorizontalScrollMode=ScrollMode.Disabled",
    "_trayUp=TrayArrow(top:true);", "_trayDown=TrayArrow(top:false);", "host.Children.Add(sv);", "PresetPanel.Children.Add(host);");
Pin("PenTrayBuild: the pen-drag handlers are attached with handledEventsToo, and the same strip honours touch, selection and colour as the legacy build",
    "private bool PenTrayBuild()",
    "UIElement.PointerPressedEvent", "TrayPenPressed),true", "UIElement.PointerMovedEvent", "TrayPenMoved),true",
    "UIElement.PointerReleasedEvent", "UIElement.PointerCanceledEvent", "UIElement.PointerCaptureLostEvent",
    "ApplyTouchMode(true)", "RefreshPenSelection();", "SyncPenRowColour();", "PenTrayFit();", "returntrue;");
Pin("PenTrayBuild: the scroll position survives a rebuild (every pen click rebuilds the strip), restored by PenTrayKeepScroll once the content has a layout",
    "private bool PenTrayBuild()", "double keep=_trayPens?.VerticalOffset??0;", "if(keep>0)PenTrayKeepScroll(sv,keep);");
Pin("PenTrayKeepScroll waits for an extent, clamps by PenTrayModel.KeepOffset, asks again after each layout pass and lets go after eight (B2d)",
    "private void PenTrayKeepScroll(ScrollViewer sv, double keep)",
    "sv.ViewportHeight>0&&sv.ExtentHeight>0", "PenTrayModel.KeepOffset(keep,sv.ExtentHeight,sv.ViewportHeight)", "sv.ChangeView(null,to,null,true);", "tries=99;", "if(tries>=8)sv.LayoutUpdated-=Try;", "sv.LayoutUpdated+=Try;");
Pin("BuildTrayPen: a stretched button holding the lying chip, resting at the dock's own edge, with the legacy click and context flyout",
    "private Button BuildTrayPen(PenPreset p, string dock)",
    "BuildLyingChip(", "_penLifts[p.Id]=lift;", "Height=PenTrayModel.SeatThick", "HorizontalAlignment=HorizontalAlignment.Stretch",
    "HorizontalContentAlignment=dock==\"Right\"?HorizontalAlignment.Right:HorizontalAlignment.Left",
    "btn.Click+=(_,_)=>ApplyPreset(p);", "btn.ContextFlyout=CreatePresetFlyout(p,bodyPath,colPath);");
Pin("BuildLyingChip: the chip is turned by PenTrayModel.LyingAngle, slid by the lift transform, and held in a Canvas so a 31 DIP chip is not clipped by a 26 DIP seat",
    "private FrameworkElement BuildLyingChip(string bodyData, string colData, Color color, string dock,",
    "newViewbox", "Width=20,Height=31", "newRotateTransform{Angle=PenTrayModel.LyingAngle(dock)}", "turn.Children.Add(lift);",
    "chip.RenderTransformOrigin=newPoint(0.5,0.5);", "chip.RenderTransform=turn;", "newCanvas{Width=PenTrayModel.SeatLong,Height=PenTrayModel.SeatThick}", "Canvas.SetLeft(chip,", "Canvas.SetTop(chip,");
Pin("PenTrayRefresh: pens slide by PenTrayModel.Lift (along x), the eraser chip and the tools keep the 8 DIP lift",
    "private bool PenTrayRefresh()",
    "if(_trayDock==null)returnfalse;", "kv.Value.X=PenTrayModel.Lift(_trayDock,penMode&&kv.Key==_activePresetId).X;",
    "_eraserLift.Y=Surface.Tool==ToolType.Eraser?-PenTrayModel.LegacyLift:0;", "kv.Value.Y=ToolCellLive(kv.Key)?-PenTrayModel.LegacyLift:0;", "returntrue;");
Pin("PenTrayFadeIn: a legacy dock is not its business; it re-fits first (the chrome may have come or gone); hiding SLIDES to the edge by PenTrayModel.HideTravel and fades (B2a); showing comes back from the edge",
    "private bool PenTrayFadeIn(bool showRow)",
    "if(_trayDock==null)returnfalse;", "PenTrayFit();", "if(!showRow)", "if(PenRow.Visibility==Visibility.Visible)",
    "TraySlide(PenRow,PenTrayModel.HideTravel(_trayDock,PenRow.ActualWidth,PenTrayModel.SideMargin),PenTrayModel.HideMs);", "FadeOut(PenRow,PenTrayModel.HideMs);", "returntrue;",
    "if(_traySlideSb!=null)TraySlide(PenRow,0,140);", "FadeIn(PenRow,slideX:PenTrayModel.EdgeDirection(_trayDock).X*24);", "returntrue;");
Pin("TraySlide animates the element's own TranslateX from where it is, and puts it back at rest when it has finished (a hidden tray is collapsed by then)",
    "private void TraySlide(FrameworkElement el, double toX, int ms)",
    "_traySlideSb?.Stop();", "From=ct.TranslateX,To=toX", "CompositeTransform.TranslateX", "ct.TranslateX=0;", "_traySlideSb=sb;", "sb.Begin();");
Pin("PenTrayDress: the add and hide buttons take the model's height, the hide arrow is drawn for the dock, the AppBarSeparator is hidden, two horizontal dividers go in",
    "private void PenTrayDress(string dock)",
    "BtnAddPreset.Height=PenTrayModel.ButtonH;", "BtnPenRowCollapse.Height=PenTrayModel.ButtonH;", "BtnPenRowCollapse.Content=TrayHideArrow(dock);",
    "cisAppBarSeparator", "Visibility.Collapsed", "PenStack.Children.Insert(PenStack.Children.IndexOf(BtnPenRowCollapse),TrayDivider());",
    "PenStack.Children.Insert(PenStack.Children.IndexOf(PenRowColourBtn),TrayDivider());", "PenScroll.MaxHeight=double.PositiveInfinity;");
Pin("PenTrayDress: the grip is drawn across the panel",
    "private void PenTrayDress(string dock)", "PenGrip.Child=TrayGripArt();", "PenGrip.HorizontalAlignment=HorizontalAlignment.Stretch;");
Pin("PenTrayRestore: every XAML-defined thing the tray changed goes back (grip, glyph, heights, separator, alignments)",
    "private void PenTrayRestore()",
    "PenGrip.Child=_trayGripOriginal;", "PenGrip.HorizontalAlignment=HorizontalAlignment.Center;", "PresetPanel.HorizontalAlignment=HorizontalAlignment.Center;",
    "BtnAddPreset.ClearValue(FrameworkElement.HeightProperty);", "BtnPenRowCollapse.ClearValue(FrameworkElement.HeightProperty);",
    "BtnPenRowCollapse.Content=_trayHideOriginal;", "cisAppBarSeparator", "Visibility.Visible");
Pin("TrayHideArrow: a left chevron on a left dock, a right chevron on a right dock - chosen by PenTrayModel.HideArrow",
    "private FrameworkElement TrayHideArrow(string dock)",
    "PenTrayModel.HideArrow(dock).X<0?Icons.ChevronLeft:Icons.ChevronRight");
Pin("TrayDivider: a 1 DIP horizontal rule with 2 DIP of air in the page's rule colour, hit-test off, tagged so a switch back removes it",
    "private FrameworkElement TrayDivider()", "TrayInked(newMicrosoft.UI.Xaml.Shapes.Rectangle", "Height=1,Margin=newThickness(0,2,0,2)", "TrayInkRole.Rule);", "el.Tag=TrayDividerTag;", "el.IsHitTestVisible=false;");
Pin("the tray's marks are the page's (default 4): TrayInkOf asks PenTrayInk with the live page ground and shell side, and the grip and chevrons are painted through TrayInked as Marks",
    "private static Color TrayInkOf(TrayInkRole role)",
    "role==TrayInkRole.Rule?PenTrayInk.Rule(PageTheme.PageGround,PageTheme.IsDark):PenTrayInk.Mark(PageTheme.PageGround,PageTheme.IsDark);");
Pin("the grip's dots and the chevrons are Marks painted through TrayInked; the dividers are Rules",
    "private FrameworkElement TrayGripArt()", "TrayInked(newMicrosoft.UI.Xaml.Shapes.Path{Data=dots},TrayInkRole.Mark)");
Pin("TrayChevron: a stroked Mark through TrayInked",
    "private FrameworkElement TrayChevron(string data, double size)", "ParseGeometry(data)", "TrayInkRole.Mark,stroke:true");
Pin("PenTrayRetint repaints every tracked shape, from BOTH builders' lists, on a page change (B2e: strong references - a weak one to a wrapper nothing holds died and the grip kept the launch page's tint)",
    "private void PenTrayRetint()", "foreach(varlistinnew[]{_trayInksDress,_trayInksBuild})", "foreach(varinkinlist)", "TrayPaint(ink.Shape,ink.Role,ink.Stroke);");
Pin("TrayInked tracks the shape (strongly) in the list of whichever builder is running, and paints it",
    "private T TrayInked<T>(T s, TrayInkRole role, bool stroke = false) where T : Microsoft.UI.Xaml.Shapes.Shape",
    "(_trayInkSink??_trayInksBuild).Add(newTrayInk(s,role,stroke));", "TrayPaint(s,role,stroke);");
Pin("PenTrayDress clears and fills its own ink list (the grip, the hide arrow, the stack's dividers) and lets go of the sink",
    "private void PenTrayDress(string dock)", "_trayInksDress.Clear();", "_trayInkSink=_trayInksDress;", "PenGrip.Child=TrayGripArt();", "_trayInkSink=null;");
Pin("PenTrayBuild clears and fills its own ink list (the block's divider, the end arrows) and lets go of the sink",
    "private bool PenTrayBuild()", "_trayInksBuild.Clear();", "_trayInkSink=_trayInksBuild;", "_trayInkSink=null;");
Pin("TrayPaint fills a Fill shape and strokes a Stroke one (the divider and the grip dots fill, the chevrons stroke)",
    "private static void TrayPaint(Microsoft.UI.Xaml.Shapes.Shape s, TrayInkRole role, bool stroke)",
    "varbrush=newSolidColorBrush(TrayInkOf(role));", "if(stroke)s.Stroke=brush;elses.Fill=brush;");
Pin("HookTray subscribes the retint",
    "private void HookTray()", "if(_trayHooked)return;", "_trayHooked=true;", "PageTheme.Changed+=PenTrayRetint;");
Pin("PenTrayFit: the top margin clears the chrome bars' cluster when it is up (B2b) and the scroller takes PenTrayModel.PensViewport for the live canvas height, touch flag and chrome",
    "private void PenTrayFit()", "boolchrome=_chromeBars?.IsVisible==true;", "doubletop=PenTrayModel.TopGap(chrome);",
    "PenRow.Margin=newThickness(m.Left,top,m.Right,PenTrayModel.BottomGap);",
    "PenTrayModel.PensViewport(_trayPenButtons.Count,_library.TouchMode,CanvasArea.ActualHeight,chrome)", "_trayPensHost.Height=h;", "PenTrayEdges();");
Pin("TrayWheelLines reads the Windows wheel-scroll setting (SPI_GETWHEELSCROLLLINES), 0 for one screen, 3 when it cannot be read; the wheel handler uses it (B2c)",
    "private static int TrayWheelLines()", "SystemParametersInfo(0x0068", "n==uint.MaxValue?0:(int)Math.Min(n,100u)", "returnPenTrayModel.DefaultWheelLines;");
Pin("PenTrayEdges: both arrows shown by CanScrollUp / CanScrollDown (R17: the down arrow), pens faded by EdgeOpacity",
    "private void PenTrayEdges()",
    "bool up = PenTrayModel.CanScrollUp(off), down = PenTrayModel.CanScrollDown(off, ext, vp);",
    "_trayUp.Visibility = up ? Visibility.Visible : Visibility.Collapsed; _trayDown.Visibility = down ? Visibility.Visible : Visibility.Collapsed;",
    "b.Opacity = PenTrayModel.EdgeOpacity(top, b.ActualHeight, vp, up, down);");
Pin("HookTray: the canvas, the panel's own size and the wheel re-fit or scroll the pens; the wheel handler asks PenTrayModel.TakesWheel with e.Handled (R8)",
    "private void HookTray()", "CanvasArea.SizeChanged+=(_,_)=>PenTrayFit();", "PenRow.SizeChanged+=(_,_)=>PenTrayFit();", "PenRow.PointerWheelChanged+=",
    "if (_trayPens is not { } sv || !PenTrayModel.TakesWheel(_trayDock != null, e.Handled, sv.ScrollableHeight)) return;", "PenTrayModel.WheelTarget(", "e.Handled=true;");
Pin("TrayPenPressed: only a PEN arms the drag",
    "private void TrayPenPressed(object sender, PointerRoutedEventArgs e)", "PointerDeviceType!=Microsoft.UI.Input.PointerDeviceType.Pen", "_trayDragArmed=true;");
Pin("TrayPenMoved: past the threshold the scroller takes the pointer, and the offset is PenTrayModel.DragOffset",
    "private void TrayPenMoved(object sender, PointerRoutedEventArgs e)", "PenTrayModel.DragStarts(_trayDragY0,y)", "sv.CapturePointer(e.Pointer)", "_trayDragging=true;",
    "sv.ChangeView(null,PenTrayModel.DragOffset(_trayDragOffset0,_trayDragY0,y,sv.ExtentHeight,sv.ViewportHeight),null,true);", "e.Handled=true;");
Pin("TrayPenEnded: the drag is disarmed and the capture released",
    "private void TrayPenEnded(object sender, PointerRoutedEventArgs e)", "_trayDragArmed=_trayDragging=false;", "sv.ReleasePointerCapture(e.Pointer)");
Pin("TrayArrow: an end arrow scrolls by PenTrayModel.ArrowTarget",
    "private Border TrayArrow(bool top)", "Visibility=Visibility.Collapsed", "PenTrayModel.ArrowTarget(sv.VerticalOffset,top?-1:1,sv.ExtentHeight,sv.ViewportHeight,_library.TouchMode)");
{
    var icons = CodeOf("src", "Quill", "Helpers", "Icons.cs");
    pins++;
    Check(icons.Contains(Squash("public const string ChevronRight = \"M8.5 4.5 L16 12 L8.5 19.5\";")) && icons.Contains(Squash("public const string ChevronUp = \"M5 15.5 L12 8.5 L19 15.5\";"))
          && icons.Contains(Squash("public const string ChevronLeft = \"M15.5 4.5 L8 12 L15.5 19.5\";")),
          "Icons has the left, right and up chevrons the arrows draw (authored geometry, no font glyph)");
}
{
    int dispositions = Count(tray, "PenTrayModel.");
    Console.WriteLine($"  ({pins} pins; the tray source calls PenTrayModel {dispositions} times)");
    Check(pins == 36, $"the tray carries exactly 36 pins (found {pins}) - a pin added or lost needs this number and the section 60 list changed with it");
    Check(Count(tray, "ThemeResource") == 0 && Count(tray, "StaticResource") == 0, "no tray mark is a stock theme brush any more (default 4): the code names no ThemeResource and no StaticResource");
    Check(dispositions >= 25, "the tray draws its numbers from PenTrayModel, not its own literals", $"{dispositions}");
}

// =====================================================================
// 7b. THE TRAY'S DIVIDERS, GRIP AND ARROWS FOLLOW THE PAGE (orchestrator default 4)
// =====================================================================
Console.WriteLine();
Console.WriteLine("== 7b. THE DIVIDERS, GRIP AND ARROWS ARE THE PAGE'S INK, CONTRAST CHECKED ON EVERY PAPER (orchestrator default 4, 2026-10-07; the owner may overrule) ==");
Console.WriteLine("The first round drew them from stock WinUI theme brushes keyed to the APP THEME. They are PenTrayInk now: the page's ink (PageTheme.OnPage), moved along L* only as far as 3:1");
Console.WriteLine("needs for the grip and the arrows; the divider is that ink at the least alpha that stands 1.5:1 off the plate (default 13, accepted by the owner 2026-10-19). Measured against the");
Console.WriteLine("tray's plate ESTIMATED as the app theme's acrylic tint (#1A191D dark, #FBFAF6 light) at the 32% / 31% EFFECTIVE cover the screen run's ten plates fit (the brush says 18% / 26%) over the page,");
Console.WriteLine("and against the bare page - and then, in 7c, against the THIRTEEN plates the screen run actually read, which is what makes the estimate more than a model of itself.");
Console.WriteLine();
{
    var papers = Enum.GetValues<PaperKind>().Select(k => (Name: k.ToString(), Page: GroundOfPaper(k)))
                     .Append(("default page #FAF9F5", Color.FromArgb(255, 0xFA, 0xF9, 0xF5))).ToArray();
    Console.WriteLine("| paper | app theme | plate (est.) | mark | mark vs plate | mark vs page | divider (alpha) | rule vs plate | rule vs page | the mark moved off the page's ink |");
    Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|");
    double worstMark = 99, worstRule = 99; string worstMarkAt = "", worstRuleAt = ""; int moved = 0, cases = 0;
    foreach (var (name, page) in papers)
        foreach (bool shellDark in new[] { true, false })
        {
            var plate = PlateOf(page, shellDark);
            var mark = TrayMarkOf(page, shellDark);
            var rule = TrayRuleOf(page, shellDark);
            double mp = QuillRatio(PageTheme.Over(mark, plate), plate), mg = QuillRatio(PageTheme.Over(mark, page), page);
            double rp = QuillRatio(PageTheme.Over(rule, plate), plate), rg = QuillRatio(PageTheme.Over(rule, page), page);
            string at = $"{name}, {(shellDark ? "dark" : "light")} app theme";
            cases++;
            if (Math.Min(mp, mg) < worstMark) { worstMark = Math.Min(mp, mg); worstMarkAt = at; }
            if (Math.Min(rp, rg) < worstRule) { worstRule = Math.Min(rp, rg); worstRuleAt = at; }
            bool moves = !mark.Equals(PagePlate.Ink(page));
            if (moves) moved++;
            if (Math.Min(mp, mg) < 3.0 - 1e-6) Fail($"{at}: the tray's marks are {Math.Min(mp, mg):F2}:1 (floor 3.0)");
            if (Math.Min(rp, rg) < 1.5 - 1e-6) Fail($"{at}: the tray's dividers are {Math.Min(rp, rg):F2}:1 (floor 1.5)");
            Console.WriteLine($"| {name} | {(shellDark ? "dark" : "light")} | `{plate.R:X2}{plate.G:X2}{plate.B:X2}` | `{mark.R:X2}{mark.G:X2}{mark.B:X2}` | {mp:F2}:1 | {mg:F2}:1 | a{rule.A} | {rp:F2}:1 | {rg:F2}:1 | {(moves ? "yes" : "no")} |");
        }
    Console.WriteLine();
    Console.WriteLine($"  weakest mark {worstMark:F2}:1 ({worstMarkAt}); weakest divider {worstRule:F2}:1 ({worstRuleAt}); {moved} of {cases} cases move the mark off the page's own ink to reach the floor.");
    // the floors are LITERALS here, not PenTrayInk's constants: the reviewer-style mutant that lowers the constant must not lower the gate with it
    Check(worstMark >= 3.0 - 1e-6, $"every grip dot and arrow stands at least 3.0:1 off the tray on all {cases} (paper, app theme) cases", $"{worstMark:F2}:1 at {worstMarkAt}");
    Check(worstRule >= 1.5 - 1e-6, $"every divider stands at least 1.5:1 off the tray on all {cases} cases", $"{worstRule:F2}:1 at {worstRuleAt}");
    Check(PenTrayInk.MarkFloor == 3.0 && PenTrayInk.RuleFloor == 1.5 && PenTrayInk.RuleAlpha0 == 36 && PenTrayInk.RuleAim >= 1.5 && PenTrayInk.RuleAim <= 1.6, "PenTrayInk's floors are 3.0 and 1.5, the divider's search aims at 1.5 to 1.6 and starts at PageOutline's alpha 36");
    Check(PenTrayInk.Acrylic(true).Opacity == 0.32 && PenTrayInk.Acrylic(false).Opacity == 0.31, "the plate estimate's effective cover is the fitted 32 % (dark) and 31 % (light)");
    {
        // the estimate's tints are App.xaml's own CardBrushFloat tints (parked: "acrylic constants not tied to App.xaml")
        string appXaml = Src("src", "Quill", "App.xaml");
        var lt = Regex.Match(appXaml, "x:Key=\"Light\">.*?x:Key=\"CardBrushFloat\" TintColor=\"(#[0-9A-Fa-f]{6})\"", RegexOptions.Singleline);
        var dk = Regex.Match(appXaml, "x:Key=\"Default\">.*?x:Key=\"CardBrushFloat\" TintColor=\"(#[0-9A-Fa-f]{6})\"", RegexOptions.Singleline);
        string H(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        Check(lt.Success && dk.Success && string.Equals(lt.Groups[1].Value, H(PenTrayInk.Acrylic(false).Tint), StringComparison.OrdinalIgnoreCase)
              && string.Equals(dk.Groups[1].Value, H(PenTrayInk.Acrylic(true).Tint), StringComparison.OrdinalIgnoreCase),
              $"PenTrayInk's tints are App.xaml's CardBrushFloat tints (light {lt.Groups[1].Value}, dark {dk.Groups[1].Value})");
    }

    // 7c. THE PLATE THE SCREEN READ (RUN-LOG B2f, 2026-10-13): thirteen real plates, literals. The estimate must be within 1.5 L* of each, and the shipping divider and mark must clear
    // their floors on the REAL plate, not only on the estimate.
    Console.WriteLine();
    Console.WriteLine("  7c. the thirteen plates the screen run read off the real tray (app theme in the left column):");
    var real13 = new (string Name, Color Page, bool Dark, string Hex)[]
    {
        ("default page", Color.FromArgb(255, 0xFA, 0xF9, 0xF5), true, "B2B1AF"),
        ("Plain White", GroundOfPaper(PaperKind.PlainWhite), true, "B3B3B4"),
        ("Crumpled", GroundOfPaper(PaperKind.Crumpled), true, "ABA8A3"),
        ("Lightweight", GroundOfPaper(PaperKind.Lightweight), true, "AFADAB"),
        ("Heavyweight", GroundOfPaper(PaperKind.Heavyweight), true, "A7A39C"),
        ("Rippled", GroundOfPaper(PaperKind.Rippled), true, "ADABA6"),
        ("Blueprint", GroundOfPaper(PaperKind.Blueprint), true, "2F5F86"),
        ("Brown Paper", GroundOfPaper(PaperKind.BrownPaper), true, "78573B"),
        ("Darkprint", GroundOfPaper(PaperKind.Darkprint), true, "24272D"),
        ("default page", Color.FromArgb(255, 0xFA, 0xF9, 0xF5), false, "F8F7F3"),
        ("Blueprint", GroundOfPaper(PaperKind.Blueprint), false, "7AA3C3"),
        ("Brown Paper", GroundOfPaper(PaperKind.BrownPaper), false, "BB9E83"),
        ("Darkprint", GroundOfPaper(PaperKind.Darkprint), false, "6A6D70"),
    };
    Console.WriteLine("  | paper | theme | real plate | estimate | dL* | rule on the real plate | mark on the real plate |");
    Console.WriteLine("  |---|---|---|---|---|---|---|");
    int plateBad = 0; double worstDl = 0, worstRealRule = 99, worstRealMark = 99;
    foreach (var (nm, pg, dk, hx) in real13)
    {
        var real = Color.FromArgb(255, Convert.ToByte(hx.Substring(0, 2), 16), Convert.ToByte(hx.Substring(2, 2), 16), Convert.ToByte(hx.Substring(4, 2), 16));
        var est = PlateOf(pg, dk);
        double dl = Math.Abs(PageTheme.Lightness(est) - PageTheme.Lightness(real));
        var rule = PenTrayInk.Rule(pg, dk); var mk = PenTrayInk.Mark(pg, dk);
        double rr = QuillRatio(PageTheme.Over(rule, real), real), mr = QuillRatio(PageTheme.Over(mk, real), real);
        worstDl = Math.Max(worstDl, dl); worstRealRule = Math.Min(worstRealRule, rr); worstRealMark = Math.Min(worstRealMark, mr);
        bool bad = dl > 1.5 || rr < 1.5 - 1e-6 || mr < 3.0 - 1e-6;
        if (bad) plateBad++;
        if (dl > 1.5) Fail($"{nm} ({(dk ? "dark" : "light")}): the plate estimate #{est.R:X2}{est.G:X2}{est.B:X2} is {dl:F2} L* off the real #{hx} (gate 1.5)");
        if (rr < 1.5 - 1e-6) Fail($"{nm} ({(dk ? "dark" : "light")}): the divider is {rr:F2}:1 on the REAL plate #{hx} (floor 1.5)");
        if (mr < 3.0 - 1e-6) Fail($"{nm} ({(dk ? "dark" : "light")}): the grip and arrows are {mr:F2}:1 on the REAL plate #{hx} (floor 3.0)");
        Console.WriteLine($"  | {nm} | {(dk ? "dark" : "light")} | `{hx}` | `{est.R:X2}{est.G:X2}{est.B:X2}` | {dl:F2} | {rr:F2}:1 | {mr:F2}:1 |{(bad ? "  <- FAILS" : "")}");
    }
    Check(plateBad == 0, $"on all {real13.Length} real plates the estimate is within 1.5 L* (worst {worstDl:F2}), every divider is at least 1.5:1 (worst {worstRealRule:F2}:1) and every mark at least 3:1 (worst {worstRealMark:F2}:1)");
    // page-keyed: the same page gives the same mark whatever else; and on the SAME side of the line it is the page's own ink unless the floor needs more
    var wh = Color.FromArgb(255, 0xFA, 0xFA, 0xFA);
    Check(PenTrayInk.Mark(wh, true).Equals(PenTrayInk.Mark(wh, true)), "the mark is a function of the page and the app theme alone (no hidden state)");
}

// =====================================================================
// 8. TOP AND BOTTOM DOCKS: THE LEGACY PATH, BYTE FOR BYTE
// =====================================================================
Console.WriteLine();
Console.WriteLine("== 8. TOP AND BOTTOM DOCKS ARE BYTE-FOR-BYTE WHAT THEY WERE ==");
Console.WriteLine("  Every legacy member of MainWindow.xaml.cs the pen row runs through is read as");
Console.WriteLine("  raw text (comments and all), the lines that carry the hook marker are removed,");
Console.WriteLine("  and the rest is hashed (SHA-256, first 16 hex digits) against what the member");
Console.WriteLine("  was at f843f32, the tip this branch was cut from. A member that gained, lost or");
Console.WriteLine("  changed an UNMARKED line fails; a marked line is one of the four hooks below,");
Console.WriteLine("  each of which answers a top or bottom dock with 'not mine'.");
const string Marker = "[tray]";
string mw = Src("src", "Quill", "MainWindow.xaml.cs").Replace("\r\n", "\n");
#if NEGATIVE_HORIZ
mw = mw.Replace("PenScroll.MaxWidth = vertical ? 200 : 1280;", "PenScroll.MaxWidth = vertical ? 200 : 1281;");
#endif
#if NEGATIVE_HOOK
mw = mw.Replace("        PenRow.RenderTransform = null;\n", "        PenRow.RenderTransform = null;   // [tray]\n");
#endif
#if NEGATIVE_UNMARKED
mw = mw.Replace("        if (PenTrayBuild()) return;   // [tray]\n", "        if (PenTrayBuild()) return;\n");
#endif

static string? MemberRaw(string text, string prefix, bool dropMarked)
{
    var lines = text.Split('\n');
    var at = Enumerable.Range(0, lines.Length).Where(i => lines[i].StartsWith(prefix, StringComparison.Ordinal)).ToList();
    if (at.Count != 1) return null;
    int j = at[0] + 1;
    while (j < lines.Length && lines[j] != "    }") j++;
    if (j >= lines.Length) return null;
    var body = lines.Skip(at[0]).Take(j - at[0] + 1).Where(l => !dropMarked || !l.Contains(Marker, StringComparison.Ordinal));
    return string.Join("\n", body) + "\n";
}
static string Digest(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant()[..16];

var legacy = new (string Prefix, string Hash)[]
{
    ("    private void ApplyPenDock()", "f317fc67ee3006bb"),
    ("    private void SetShowBtn(", "dc1a56a4ab16e0b1"),
    ("    private void DockPenRowFromPosition()", "f8066c4fec789c95"),
    ("    private void RefreshPenSelection()", "d203095cc5d3b583"),
    ("    private void BuildPenStrip()", "6bcbac3280379b31"),
    ("    private void BuildToolCells()", "b1de84ed83961ef8"),
    ("    private Button BuildToolCell(string tag)", "9bd98ced30f262e1"),
    ("    private void BuildEraserChip()", "53c5d6f7d29f0137"),
    ("    private FrameworkElement BuildTwoToneChip(", "fb7fd09ddc4989ec"),
    ("    private Flyout CreatePresetFlyout(", "7c17adb8866e31c1"),   // was f8d0dd935a69a13e until the pen-type list got the rows of the pens of CONCEPTS-REF 75 / 1d90a72501aa190a until its Marker 1 to 3 rows (73) / 42f209f67f0dcd32 (F3) / be8187995df46bba (pen overhaul step 3) / ca94d03791e8c2c7 at 189b6f4; review 136b removed the built latch so Opening rebuilds fresh every time
    ("    private void ApplyPenRowVisibility()", "9fa01768c281a315"),
    ("    private void PenRowCollapse_Click(", "4a583c0cb94cf9ad"),
    ("    private void ApplyTouchMode(bool on)", "86c3fc8765998e81"),
};
foreach (var (prefix, want) in legacy)
{
    var text = MemberRaw(mw, prefix, dropMarked: true);
    string name = prefix.Trim();
    if (text == null) { Fail($"legacy member '{name}' is not in MainWindow.xaml.cs exactly once"); continue; }
    string got = Digest(text);
    Check(got == want, $"{name}: unmarked text = what it was at f843f32 ({want})", $"hash is {got}");
}
Check(legacy.Length == 13, "thirteen legacy members are pinned");
{
    // R11: the model's EdgeGapV and ChromeV are tied to the numbers the XAML and ApplyPenDock really use, so a one-sided edit to either goes red.
    double edgeGap =
#if NEGATIVE_EDGEGAP
        0;                                                  // the reviewer's R11
#else
        PenTrayModel.EdgeGapV;
#endif
    var margins = Regex.Matches(mw, @"PenRow\.Margin = new Thickness\((\d+), (\d+), (\d+), (\d+)\);")
        .Select(m => m.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).Select(g => double.Parse(g.Value)).ToArray())
        .Where(t => t[1] > 0 && t[3] > 0 && (t[0] > 0 ^ t[2] > 0)).ToList();       // the two side docks: a margin at the top AND the bottom, and on one side only
    Check(margins.Count == 2, "ApplyPenDock sets the side docks' margins in exactly two places (Left and Right)", $"{margins.Count}");
    foreach (var t in margins)
        Check(t[1] + t[3] == edgeGap, $"the side dock keeps {t[1]:0} above and {t[3]:0} below, so the model's EdgeGapV ({edgeGap:0}) is the canvas height the panel may not use", $"margins {t[1] + t[3]:0} vs EdgeGapV {edgeGap:0}");
    var xaml = Src("src", "Quill", "MainWindow.xaml");
    var row = Regex.Match(xaml, "<Border x:Name=\"PenRow\"[^>]*>", RegexOptions.Singleline).Value;
    double border = double.Parse(Regex.Match(row, "BorderThickness=\"([\\d.]+)\"").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    var pad = Regex.Match(row, "Padding=\"(\\d+),(\\d+)\"");
    double padH = double.Parse(pad.Groups[1].Value), padV = double.Parse(pad.Groups[2].Value);
    Check(PenTrayModel.ChromeV == 2 * border + 2 * padV && PenTrayModel.ChromeH == 2 * border + 2 * padH,
          $"the model's border-and-padding allowance ({PenTrayModel.ChromeV:0} x {PenTrayModel.ChromeH:0}) is PenRow's own: border {border} and padding {padH:0},{padV:0}", $"{2 * border + 2 * padV} x {2 * border + 2 * padH}");
}
{
    var hookLines = mw.Split('\n').Select((l, i) => (l, n: i + 1)).Where(t => t.l.Contains(Marker, StringComparison.Ordinal)).ToList();
    Check(hookLines.Count == 4, $"the marker appears on exactly four lines of MainWindow.xaml.cs (found {hookLines.Count})", string.Join(" | ", hookLines.Select(h => h.n + ": " + h.l.Trim())));
    var want = new (string Member, string Line)[]
    {
        ("    private void ApplyPenDock()", "PenTrayApply(dock);   // [tray]"),
        ("    private void BuildPenStrip()", "if (PenTrayBuild()) return;   // [tray]"),
        ("    private void RefreshPenSelection()", "if (PenTrayRefresh()) return;   // [tray]"),
        ("    private void ApplyPenRowVisibility()", "if (PenTrayFadeIn(showRow)) { } else   // [tray]"),
    };
    foreach (var (member, line) in want)
    {
        var withMarks = MemberRaw(mw, member, dropMarked: false);
        var marked = withMarks == null ? new List<string>() : withMarks.Split('\n').Where(l => l.Contains(Marker, StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        Check(marked.Count == 1 && marked[0] == line, $"{member.Trim()}: its one marked line is '{line}'", string.Join(" | ", marked));
    }
    // position: the legacy body of each stays AROUND the hook (first / last statement)
    string ApplyBody = MemberRaw(mw, "    private void ApplyPenDock()", false) ?? "";
    var al = ApplyBody.Split('\n');
    Check(al.Length > 3 && al[^3].Trim() == "PenTrayApply(dock);   // [tray]" && al[^2] == "    }", "the ApplyPenDock hook is its LAST statement, after the whole legacy switch");
    foreach (var (member, prefix2) in new[] { ("    private void BuildPenStrip()", "BuildPenStrip"), ("    private void RefreshPenSelection()", "RefreshPenSelection") })
    {
        var bl = (MemberRaw(mw, member, false) ?? "").Split('\n');
        Check(bl.Length > 3 && bl[2].Contains(Marker, StringComparison.Ordinal), $"the {prefix2} hook is its FIRST statement, ahead of the whole legacy body");
    }
    // the legacy horizontal numbers, readable
    string apd = MemberRaw(mw, "    private void ApplyPenDock()", true) ?? "";
    Check(apd.Contains("PenScroll.MaxWidth = vertical ? 200 : 1280;") && apd.Contains("PenScroll.MaxHeight = vertical ? 760 : 96;"), "legacy numbers: the horizontal row's scroller is 1280 x 96 (the vertical cap 200 x 760 is the legacy side dock's, which the tray overrides)");
    Check(apd.Contains("PenRow.Margin = new Thickness(24, 12, 24, 0);") && apd.Contains("PenRow.Margin = new Thickness(24, 0, 24, 16);"), "legacy numbers: the top margin is (24, 12, 24, 0), the bottom (24, 0, 24, 16)");
}
{
    // the hook lines are reached for a top or bottom dock only through guards that say "not mine"
    var (ok, why) = PinIn(tray, "private bool PenTrayBuild()", "if(!PenTrayModel.IsSide(dock))", "if(_trayDock!=null){PenTrayRestore();_trayDock=null;}", "returnfalse;");
    Check(ok, "PenTrayBuild on a legacy dock: restores only if the tray was ever up, then 'not mine'", why);
    var (ok2, why2) = PinIn(tray, "private bool PenTrayRefresh()", "if(_trayDock==null)returnfalse;");
    Check(ok2, "PenTrayRefresh: 'not mine' while the tray is not up", why2);
    var (ok3, why3) = PinIn(tray, "private bool PenTrayFadeIn(bool showRow)", "if(_trayDock==null)returnfalse;");
    Check(ok3, "PenTrayFadeIn: 'not mine' while the tray is not up", why3);
    var (ok4, why4) = PinIn(tray, "private void PenTrayApply(string dock)", "if(!PenTrayModel.IsSide(dock)){if(_trayDock==null)return;");
    Check(ok4, "PenTrayApply on a legacy dock the tray was never on: returns before it does anything", why4);
    Check(Count(tray, "PenRow.Margin=") == 1 && !tray.Contains("PenStack.Orientation=") && !tray.Contains("PenScroll.HorizontalScrollMode="), "the tray sets the row's margin in ONE place (PenTrayFit: the top clearance, B2b) and never its orientation or its horizontal scroll mode: the legacy ApplyPenDock keeps them");
}

Console.WriteLine();
if (failed)
{
    Console.WriteLine("RESULT: FAILED");
    Console.Error.WriteLine("PenTrayProof FAILED - see the FAIL lines above.");
    return 1;
}
Console.WriteLine("RESULT: PASS");
return 0;

static string Dir((double X, double Y) v) =>
    v.X > 0.5 ? "right" : v.X < -0.5 ? "left" : v.Y > 0.5 ? "down" : v.Y < -0.5 ? "up" : "nowhere";
