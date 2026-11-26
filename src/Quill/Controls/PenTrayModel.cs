using System;

namespace Quill.Controls;

/// <summary>
/// §60.9 (the owner's ruling of 2026-09-29, "Dial, menus, pen row"): THE PEN
/// TRAY - the pure half, with no WinUI in it, so that <c>tools/PenTrayProof</c>
/// links this file and checks the very numbers <c>MainWindow.PenTray.cs</c> lays
/// the legacy pen row out with.
///
/// <para><b>The ruling.</b> "Side-docked pen row (legacy 'Old pen row', docked
/// Left/Right) = PEN TRAY: pens lie on their side, nib toward the page; the
/// active pen slides out toward the page; the seven tools sit in a 2-wide block
/// at the top; real horizontal dividers; the hide arrow points at its edge; if
/// it still overflows, a fade, end arrows and pen-drag scrolling. Top/bottom
/// docking stays exactly as it is."</para>
///
/// <para><b>What is pure here.</b> Which docks are the tray at all
/// (<see cref="IsSide"/>); which way a lying pen is turned
/// (<see cref="LyingAngle"/>) and which way the live one slides
/// (<see cref="Lift"/>); the sizes of everything that stands in the column
/// (the cells, the 2-wide block, the pens, the buttons, the dividers); the
/// height of the whole tray at any number of pens and how many fit a canvas
/// (<see cref="TotalHeight"/>, <see cref="PensViewport"/>,
/// <see cref="MaxPensThatFit"/>); and the arithmetic of the overflow cues (the
/// fade at the cut edge, the end arrows, the pen-drag offset, the wheel).</para>
///
/// <para><b>What is NOT measured here.</b> These are the numbers the code
/// ASKS for. Whether WinUI gives the column exactly them (a Button's template,
/// the border's 1.5 DIP edge, a hidden AppBarSeparator taking no spacing) is for
/// the maximized screen run, which reads the live <c>PenRow.ActualHeight</c>
/// against <see cref="TotalHeight"/>.</para>
/// </summary>
public static class PenTrayModel
{
    // ---- which docks -----------------------------------------------------

    /// <summary>Left and right are the tray. Top and bottom are the legacy
    /// horizontal row and are never touched by anything in this file: every
    /// function here returns the LEGACY value for them or says it does not
    /// apply.</summary>
    public static bool IsSide(string? dock) => dock is "Left" or "Right";

    /// <summary>The unit vector from the panel toward the edge it docks to.</summary>
    public static (int X, int Y) EdgeDirection(string? dock) => dock switch
    {
        "Left" => (-1, 0),
        "Right" => (1, 0),
        "Top" => (0, -1),
        _ => (0, 1),
    };

    /// <summary>The way the pen's nib points, as a unit vector: toward the page,
    /// so AWAY from the dock edge. Applies to a side dock only; the legacy row's
    /// pens stand upright with the nib down.</summary>
    public static (int X, int Y) NibDirection(string? dock)
    {
        if (!IsSide(dock)) return (0, 1);
        var (ex, ey) = EdgeDirection(dock);
        return (-ex, -ey);
    }

    /// <summary>The way the hide arrow points: at the edge the panel hides into.
    /// On a side dock that is the edge itself. The legacy row's arrow (a down
    /// chevron on top and bottom docks alike) is unchanged - on a TOP dock it
    /// points away from its edge, which is the legacy row's and out of this
    /// ruling's reach.</summary>
    public static (int X, int Y) HideArrow(string? dock) => IsSide(dock) ? EdgeDirection(dock) : (0, 1);

    /// <summary>The RotateTransform angle, in degrees clockwise (WinUI's
    /// convention: y down), that turns the legacy chip art - whose nib is at its
    /// BOTTOM - so that the nib points <see cref="NibDirection"/>: left dock
    /// -90 (the nib goes to the right), right dock +90 (to the left). Zero for
    /// the legacy row.</summary>
    public static double LyingAngle(string? dock) => dock switch { "Left" => -90, "Right" => 90, _ => 0 };

    // ---- the lift: how the live pen shows ---------------------------------

    /// <summary>The legacy lift: the live pen, tool or eraser stands 8 DIP up out
    /// of its seat. Unchanged on top and bottom docks, and the tool cells and the
    /// eraser chip keep it on a side dock too (they sit in a block, so there is
    /// no room to slide).</summary>
    public const double LegacyLift = 8;

    /// <summary>How far the live pen slides out toward the page.</summary>
    public const double Slide = 10;

    /// <summary>The translation of a PEN's chip, in DIP: legacy (0, -8) on a top
    /// or bottom dock; (+Slide, 0) on a left dock and (-Slide, 0) on a right dock
    /// - along the pen's own axis, toward its nib, and never across it, so it
    /// cannot enter its neighbour.</summary>
    public static (double X, double Y) Lift(string? dock, bool live)
    {
        if (!live) return (0, 0);
        return dock switch
        {
            "Left" => (Slide, 0),
            "Right" => (-Slide, 0),
            _ => (0, -LegacyLift),
        };
    }

    // ---- sizes (DIP) -------------------------------------------------------

    /// <summary>A lying pen's seat: the legacy chip's 26 x 40 seat turned on its
    /// side.</summary>
    public const double SeatLong = 40, SeatThick = 26;
    /// <summary>The gap between lying pens (the legacy PresetPanel's Spacing).</summary>
    public const double PenGap = 2;

    /// <summary>A tool cell and the eraser chip: the legacy 26 x 40 seat,
    /// unchanged, in a block two cells wide.</summary>
    public const double CellW = 26, CellH = 40, CellGap = 2;
    public const int ToolColumns = 2;
    /// <summary>The eraser chip plus the seven tools of ToolWheel.ToolOrder.</summary>
    public const int ToolCells = 8;

    /// <summary>Touch mode (ApplyTouchMode) gives every ButtonBase in the row at
    /// least this.</summary>
    public const double TouchMinW = 44, TouchMinH = 42;

    /// <summary>The grip: two rows of six drawn dots (a handle laid across a
    /// vertical panel), 12 DIP tall inside the grip Border's 2 DIP padding.</summary>
    public const double GripH = 16;
    /// <summary>A horizontal divider and its air: 1 DIP line, 2 above, 2
    /// below.</summary>
    public const double DividerSlot = 5;
    /// <summary>The colour dot, the add button and the hide button, 30 DIP tall
    /// on a side dock (the add and hide buttons are given the colour dot's own
    /// 30).</summary>
    public const double ButtonH = 30;
    /// <summary>PenStack's Spacing, and PresetPanel's.</summary>
    public const double StackGap = 4, PresetGap = 2;

    /// <summary>The PenRow border (1.5 DIP each side) and padding (8, 6): what
    /// stands between the column and the canvas edge.</summary>
    public const double ChromeV = 15, ChromeH = 19;
    /// <summary>The side dock's margin above and below (24 + 24) - the canvas
    /// height the panel may not use.</summary>
    public const double EdgeGapV = 48;

    /// <summary>B2b (screen run, d321298): THE SPACE THE TRAY MAY USE. Its top
    /// clears the chrome bars' top-left cluster when that is up
    /// (<see cref="ChromeClear"/>: the cluster ends 52 DIP below the canvas's
    /// top - <c>ChromeBars.Metrics.DialRimTop</c> - plus 8 DIP of air), else the
    /// plain <see cref="TopGapBase"/>; its bottom keeps <see cref="BottomGap"/>.
    /// With 20 pens the tray was 819 DIP, started 24 DIP down and ran under the
    /// chrome's notebook-gallery button (it ends 52 DIP down); the pens' own
    /// scroller takes whatever is left and scrolls inside it.</summary>
    public const double TopGapBase = 24, BottomGap = 24, ChromeClear = 60;

    public static double TopGap(bool chromeUp) => chromeUp ? ChromeClear : TopGapBase;
    public static double EdgeGap(bool chromeUp) => TopGap(chromeUp) + BottomGap;

    /// <summary>D1 (screen run, d321298): THE LIVE CANVAS HEIGHTS the maximized
    /// 2880 x 1800 run measured (the layout wins, rule 10): 867 DIP in normal
    /// mode and 855 in touch mode, whose top chrome is 12 DIP taller. The model's
    /// own arithmetic was right all along - at these heights it gives the live
    /// 489 DIP pens viewport (normal, 20 pens) and 433 (touch) the run read; the
    /// earlier harness assumed a canvas of 865 for both and so differed by +2
    /// and -10.</summary>
    public const double CanvasNormal = 867, CanvasTouch = 855;

    public static double CellWidth(bool touch) => touch ? Math.Max(CellW, TouchMinW) : CellW;
    public static double CellHeight(bool touch) => touch ? Math.Max(CellH, TouchMinH) : CellH;
    public static int ToolRows => (ToolCells + ToolColumns - 1) / ToolColumns;
    public static double BlockWidth(bool touch) => ToolColumns * CellWidth(touch) + (ToolColumns - 1) * CellGap;
    public static double BlockHeight(bool touch) => ToolRows * CellHeight(touch) + (ToolRows - 1) * CellGap;

    /// <summary>The row and column of tool cell <paramref name="k"/> (0 is the
    /// eraser chip) in the block, filled left to right then downward.</summary>
    public static (int Row, int Col) CellAt(int k) => (k / ToolColumns, k % ToolColumns);

    public static double PenHeight(bool touch) => touch ? Math.Max(SeatThick, TouchMinH) : SeatThick;
    public static double PenPitch(bool touch) => PenHeight(touch) + PenGap;
    public static double ButtonHeight(bool touch) => touch ? Math.Max(ButtonH, TouchMinH) : ButtonH;

    /// <summary>The width of the column: the block, or a pen and its slide,
    /// whichever is wider (the block, in both modes).</summary>
    public static double TrayWidth(bool touch) => Math.Max(BlockWidth(touch), SeatLong + Slide);

    /// <summary>The x of a pen's left edge, at rest and lifted, in the column.
    /// A pen rests against the dock's own edge and slides toward the page.</summary>
    public static (double AtRest, double Live) PenX(string? dock, bool touch)
    {
        double w = TrayWidth(touch);
        double rest = dock == "Right" ? w - SeatLong : 0;
        return (rest, rest + Lift(dock, true).X);
    }

    // ---- heights -----------------------------------------------------------

    /// <summary>The height of the pens: n seats and the gaps between.</summary>
    public static double PensExtent(int n, bool touch) =>
        n <= 0 ? 0 : n * PenHeight(touch) + (n - 1) * PenGap;

    /// <summary>Everything in the column that is not a pen: the grip, the block,
    /// the three buttons, the two dividers in the stack and the one in the preset
    /// panel, and the gaps between them.</summary>
    public static double FixedHeight(bool touch) =>
        GripH
        + BlockHeight(touch) + PresetGap + DividerSlot + PresetGap        // the preset panel above the pens
        + DividerSlot + 3 * ButtonHeight(touch) + DividerSlot            // the stack below it
        + 6 * StackGap;                                                  // seven children, six gaps

    /// <summary>The whole panel, border and padding included, with every pen
    /// showing.</summary>
    public static double TotalHeight(int pens, bool touch) => ChromeV + FixedHeight(touch) + PensExtent(pens, touch);

    /// <summary>The height the panel may have on a canvas this tall
    /// (<paramref name="chromeUp"/>: the chrome bars' cluster is on screen and the
    /// top clears it).</summary>
    public static double Available(double canvasHeight, bool chromeUp = false) => canvasHeight - EdgeGap(chromeUp);

    /// <summary>What the pens may use of it.</summary>
    public static double PensRoom(double canvasHeight, bool touch, bool chromeUp = false) =>
        Available(canvasHeight, chromeUp) - ChromeV - FixedHeight(touch);

    /// <summary>The pens always keep at least two seats of the column.</summary>
    public static double MinViewport(bool touch) => PensExtent(2, touch);

    /// <summary>The height of the pens' own scroller: every pen when they fit,
    /// otherwise the room there is (never under two seats). An unmeasured canvas
    /// (zero or less) shows every pen.</summary>
    public static double PensViewport(int pens, bool touch, double canvasHeight, bool chromeUp = false)
    {
        double extent = PensExtent(pens, touch);
        if (!(canvasHeight > 0)) return extent;
        return Math.Min(extent, Math.Max(PensRoom(canvasHeight, touch, chromeUp), MinViewport(touch)));
    }

    public static bool Fits(int pens, bool touch, double canvasHeight, bool chromeUp = false) =>
        !(canvasHeight > 0) || PensExtent(pens, touch) <= PensRoom(canvasHeight, touch, chromeUp);

    /// <summary>How many pens the column shows without scrolling.</summary>
    public static int MaxPensThatFit(bool touch, double canvasHeight, bool chromeUp = false) =>
        Math.Max(0, (int)Math.Floor((PensRoom(canvasHeight, touch, chromeUp) + PenGap) / PenPitch(touch)));

    // ---- the overflow cues -------------------------------------------------

    /// <summary>The band at a cut edge, in DIP, over which pens fade out - one
    /// pen pitch - and the least a pen at the very edge shows of itself.</summary>
    public const double FadeBand = 28, FadeFloor = 0.15;

    public static bool CanScrollUp(double offset) => offset > 0.5;
    public static bool CanScrollDown(double offset, double extent, double viewport) => extent - viewport - offset > 0.5;

    /// <summary>The opacity of a pen whose top is <paramref name="top"/> from the
    /// viewport's top (it may be negative) and that is <paramref name="height"/>
    /// tall: 1 in the middle, falling to <see cref="FadeFloor"/> over
    /// <see cref="FadeBand"/> at an edge - but ONLY at an edge that cuts the pens
    /// (<paramref name="cutTop"/> / <paramref name="cutBottom"/>), so a column at
    /// rest shows its first and last pen whole.</summary>
    public static double EdgeOpacity(double top, double height, double viewport, bool cutTop, bool cutBottom)
    {
        double c = top + height / 2, o = 1;
        if (cutTop) o = Math.Min(o, Ramp(c / FadeBand));
        if (cutBottom) o = Math.Min(o, Ramp((viewport - c) / FadeBand));
        return o;
    }

    private static double Ramp(double t) => FadeFloor + (1 - FadeFloor) * Math.Clamp(t, 0, 1);

    /// <summary>Where an end arrow takes the pens: nearly a page, keeping one
    /// pen in view, clamped to the ends. <paramref name="dir"/> is -1 up, +1
    /// down.</summary>
    public static double ArrowTarget(double offset, int dir, double extent, double viewport, bool touch) =>
        Math.Clamp(offset + dir * Math.Max(PenPitch(touch), viewport - PenPitch(touch)), 0, Math.Max(0, extent - viewport));

    /// <summary>Does the panel-wide wheel handler take this notch? Only while the
    /// tray is up, only when nothing under the pointer has handled it already (the
    /// pens' own scroller takes the notches over the pens: without this guard a
    /// notch scrolled TWICE, the reviewer's R8) and only when there is something
    /// to scroll.</summary>
    public static bool TakesWheel(bool trayUp, bool alreadyHandled, double scrollableHeight) =>
        trayUp && !alreadyHandled && scrollableHeight > 0;

    /// <summary>B2c (screen run, d321298): A WHEEL NOTCH IS THE PLATFORM'S OWN STEP.
    /// The pens' ScrollViewer moved 49 DIP per notch where the panel's own handler
    /// moved two seats (56): two different steps on one panel. The panel's handler
    /// now takes the platform's: the Windows wheel-scroll setting
    /// (SPI_GETWHEELSCROLLLINES, 3 by default) times the line the ScrollViewer's
    /// own notch is made of, 49 / 3 DIP as measured; a setting of "one screen at a
    /// time" (0 here) moves a viewport.</summary>
    public const int DefaultWheelLines = 3;
    public const double WheelLineDip = 49.0 / 3;
    public static double NotchStep(int lines, double viewport) => lines <= 0 ? viewport : lines * WheelLineDip;

    /// <summary>A wheel notch (120 units) over any part of the panel moves the
    /// pens <see cref="NotchStep"/>.</summary>
    public static double WheelTarget(double offset, int wheelDelta, double extent, double viewport, int lines = DefaultWheelLines) =>
        Math.Clamp(offset - wheelDelta / 120.0 * NotchStep(lines, viewport), 0, Math.Max(0, extent - viewport));

    // ---- keeping the scroll, and hiding -------------------------------------

    /// <summary>B2d (screen run, d321298): where the pens go back to after the
    /// strip is rebuilt (every pen click rebuilds it): the offset they had,
    /// clamped to what the new content allows. The rebuild used to ask a tick
    /// early, before the new content had an extent, and a clamp to zero lost the
    /// scroll (65 % to 0 % on a pen click).</summary>
    public static double KeepOffset(double keep, double extent, double viewport) =>
        Math.Clamp(keep, 0, Math.Max(0, extent - viewport));

    /// <summary>B2a (screen run, d321298): hiding SLIDES THE TRAY TO ITS OWN EDGE
    /// (the builders' own earlier choice, 60.14, orchestrator default 14) instead of
    /// fading in place: how far it travels, signed (left dock: negative), the
    /// panel's width plus its margin to that edge, and for how long.</summary>
    public const double SideMargin = 12;
    public const int HideMs = 180;
    public static double HideTravel(string? dock, double width, double edgeMargin = SideMargin) =>
        EdgeDirection(dock).X * (width + edgeMargin);

    // ---- pen-drag scrolling ------------------------------------------------

    /// <summary>A pen press that moves this far (DIP, along the column) is a
    /// scroll and not a tap. Under it the press stays a click on the pen.</summary>
    public const double DragThreshold = 6;

    public static bool DragStarts(double y0, double y) => Math.Abs(y - y0) >= DragThreshold;

    /// <summary>The offset of a column dragged from (<paramref name="y0"/>,
    /// <paramref name="offset0"/>) to <paramref name="y"/>: the pens follow the
    /// pen tip, clamped to the ends.</summary>
    public static double DragOffset(double offset0, double y0, double y, double extent, double viewport) =>
        Math.Clamp(offset0 - (y - y0), 0, Math.Max(0, extent - viewport));
}
