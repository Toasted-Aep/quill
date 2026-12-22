using System.Globalization;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Quill.Controls;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Windows.Foundation;
using Windows.UI;

namespace Quill;

// =========================================================================
// §60.9 THE PEN TRAY (the owner's ruling of 2026-09-29, "Dial, menus, pen
// row"): the LEGACY pen row ("Old pen row", PenRow in MainWindow.xaml) when it
// is docked LEFT or RIGHT.
//
//   * pens LIE ON THEIR SIDE, nib toward the page (left dock: nib right; right
//     dock: nib left);
//   * the live pen SLIDES OUT toward the page along its own axis, never into its
//     neighbour;
//   * the eraser chip and the seven tools sit in a block TWO CELLS WIDE at the
//     top;
//   * real HORIZONTAL dividers, a grip that reads as a handle for a vertical
//     panel, and a hide arrow that points at the edge it hides into;
//   * if the pens still do not fit the canvas: a fade at the cut edge, small end
//     arrows, pen-drag scrolling (a pen does not pan a ScrollViewer on its own)
//     and the mouse wheel.
//
// TOP AND BOTTOM DOCKS ARE NOT TOUCHED. Every hook this file has into the legacy
// row is ONE line in MainWindow.xaml.cs ending in the marker
// "[tray]" (tools/PenTrayProof counts those lines in MainWindow.xaml.cs), each of which
// returns "not mine" for a top or bottom dock before it does anything; the
// pin removes those lines from the legacy members and compares what is left
// with the hash of those members at f843f32 (the screen-defects tip this
// branch was cut from). The numbers are PenTrayModel's.
// =========================================================================
public sealed partial class MainWindow
{
    /// <summary>"Left" or "Right" while the tray is built; null while the row is
    /// the legacy horizontal one (and for ever, on a library that never docks
    /// the pens to a side).</summary>
    private string? _trayDock;
    private bool _trayHooked;
    private UIElement? _trayGripOriginal;
    private object? _trayHideOriginal;
    private ScrollViewer? _trayPens;
    private Grid? _trayPensHost;
    private Border? _trayUp, _trayDown;
    private readonly List<Button> _trayPenButtons = new();
    private const string TrayDividerTag = "quill-tray-divider";

    // ---- the tray's own marks, keyed to the PAGE (orchestrator default 4) ------
    // The dividers, the grip's dots and the arrows are drawn from PenTrayInk (the
    // page's ink, held to a floor against the tray's plate and the bare page) and
    // re-tinted whenever the page changes; the shapes are tracked weakly so a
    // rebuilt tray does not leak the old ones.
    private enum TrayInkRole { Rule, Mark }
    private readonly record struct TrayInk(Microsoft.UI.Xaml.Shapes.Shape Shape, TrayInkRole Role, bool Stroke);

    // B2e (screen run, d321298): the grip's dots kept the colour of the page the app launched on. The
    // shapes were tracked by WeakReference, and a managed wrapper of a XAML element that nothing in
    // managed code holds can be collected while the element lives on, so the grip's entry died and the
    // retint dropped it. The shapes are held STRONGLY, in one list per builder (PenTrayDress makes the
    // grip, the hide arrow and the stack's dividers; PenTrayBuild the rest), and a rebuild clears only
    // its own list, so nothing leaks and nothing live is dropped.
    private readonly List<TrayInk> _trayInksDress = new(), _trayInksBuild = new();
    private List<TrayInk>? _trayInkSink;

    private static Color TrayInkOf(TrayInkRole role) =>
        role == TrayInkRole.Rule ? PenTrayInk.Rule(PageTheme.PageGround, PageTheme.IsDark)
                                 : PenTrayInk.Mark(PageTheme.PageGround, PageTheme.IsDark);

    private static void TrayPaint(Microsoft.UI.Xaml.Shapes.Shape s, TrayInkRole role, bool stroke)
    {
        var brush = new SolidColorBrush(TrayInkOf(role));
        if (stroke) s.Stroke = brush; else s.Fill = brush;
    }

    private T TrayInked<T>(T s, TrayInkRole role, bool stroke = false) where T : Microsoft.UI.Xaml.Shapes.Shape
    {
        (_trayInkSink ?? _trayInksBuild).Add(new TrayInk(s, role, stroke));
        TrayPaint(s, role, stroke);
        return s;
    }

    private void PenTrayRetint()
    {
        foreach (var list in new[] { _trayInksDress, _trayInksBuild })
            foreach (var ink in list)
                TrayPaint(ink.Shape, ink.Role, ink.Stroke);
    }

    // ---- the pen-drag state (one pen at a time) ---------------------------
    private bool _trayDragArmed, _trayDragging;
    private uint _trayDragId;
    private double _trayDragY0, _trayDragOffset0;

    /// <summary>Called at the end of ApplyPenDock with the library's dock. A top
    /// or bottom dock that the tray was never on does nothing at all.</summary>
    private void PenTrayApply(string dock)
    {
        if (!PenTrayModel.IsSide(dock))
        {
            if (_trayDock == null) return;
            PenTrayRestore();
            _trayDock = null;
            BuildPenStrip();        // legacy build, now that the legacy shape is back
            _penStripSig = CurrentPenStripSignature();
            HookEraserFlyoutSync();
            return;
        }
        bool changed = _trayDock != dock;
        if (changed) BuildPenStrip();       // -> PenTrayBuild, which dresses the row and sets _trayDock
        else { PenTrayDress(dock); PenTrayFit(); }   // ApplyPenDock just reset the scroller's caps
    }

    /// <summary>Called first in BuildPenStrip. True: the tray built the strip.
    /// False: the legacy build runs, byte for byte as it was.</summary>
    private bool PenTrayBuild()
    {
        string dock = _library.PenDock;
        if (!PenTrayModel.IsSide(dock))
        {
            if (_trayDock != null) { PenTrayRestore(); _trayDock = null; }
            return false;
        }
        bool touch = _library.TouchMode;
        double keep = _trayPens?.VerticalOffset ?? 0;
        _trayDock = dock;
        PenTrayDress(dock);
        HookTray();
        _trayInksBuild.Clear();
        _trayInkSink = _trayInksBuild;

        PresetPanel.Children.Clear();
        _toolLifts.Clear();
        _penLifts.Clear();
        _trayPenButtons.Clear();

        // ---- the block: the eraser chip, then the seven tools, 2 wide ------
        // 17.21's rule stands: the eraser is ToolOrder[0] and is built by its own
        // routine (it alone has the right-click flyout); it is only MOVED here.
        BuildEraserChip();
        if (_eraserChip != null) PresetPanel.Children.Remove(_eraserChip);
        var block = new Grid
        {
            ColumnSpacing = PenTrayModel.CellGap,
            RowSpacing = PenTrayModel.CellGap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        for (int c = 0; c < PenTrayModel.ToolColumns; c++) block.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r < PenTrayModel.ToolRows; r++) block.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var order = ToolWheel.ToolOrder;
        for (int k = 0; k < PenTrayModel.ToolCells && k < order.Count; k++)
        {
            FrameworkElement? cell = k == 0 ? _eraserChip : BuildToolCell(order[k]);
            if (cell == null) continue;
            var (row, col) = PenTrayModel.CellAt(k);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            block.Children.Add(cell);
        }
        PresetPanel.Children.Add(block);
        PresetPanel.Children.Add(TrayDivider());

        // ---- the pens, lying down, in a column that scrolls when it must ---
        var list = new StackPanel { Orientation = Orientation.Vertical, Spacing = PenTrayModel.PenGap };
        foreach (var preset in _library.Pens)
        {
            var btn = BuildTrayPen(preset, dock);
            list.Children.Add(btn);
            _trayPenButtons.Add(btn);
        }
        var sv = new ScrollViewer
        {
            Content = list,
            VerticalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled,
        };
        _trayPens = sv;
        _trayUp = TrayArrow(top: true);
        _trayDown = TrayArrow(top: false);
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        host.Children.Add(sv);
        host.Children.Add(_trayUp);
        host.Children.Add(_trayDown);
        _trayPensHost = host;
        PresetPanel.Children.Add(host);
        sv.ViewChanged += (_, _) => PenTrayEdges();
        sv.SizeChanged += (_, _) => PenTrayEdges();
        // a pen does not pan a ScrollViewer by itself; touch does, the mouse has
        // its wheel. The handlers see the press even though a pen's Button has
        // handled it (handledEventsToo), and take the pointer only once it has
        // moved PenTrayModel.DragThreshold - under that it is still a tap.
        sv.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(TrayPenPressed), true);
        sv.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(TrayPenMoved), true);
        sv.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(TrayPenEnded), true);
        sv.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(TrayPenEnded), true);
        sv.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(TrayPenEnded), true);

        // freshly built cells must honour touch mode (#36), as the legacy build does
        if (touch) DispatcherQueue.TryEnqueue(() => ApplyTouchMode(true));
        RefreshPenSelection();
        SyncPenRowColour();
        PenTrayFit();
        _trayInkSink = null;
        if (keep > 0) PenTrayKeepScroll(sv, keep);
        _penStripSig = CurrentPenStripSignature();
        HookEraserFlyoutSync();
        return true;
    }

    /// <summary>B2d (screen run, d321298): the scroll survives the rebuild every pen
    /// click causes. The restore used to be one dispatcher tick later, before the
    /// new content had been through a layout pass - its extent was 0, the clamp
    /// took the offset to 0, and a pen press after a pen-drag scroll went back to
    /// the top (65 % to 0 %). It now waits for the scroller's layout to have an
    /// extent (PenTrayModel.KeepOffset clamps to it) and asks again after each
    /// layout pass until the offset is where it was, or eight passes have gone by.</summary>
    private void PenTrayKeepScroll(ScrollViewer sv, double keep)
    {
        int tries = 0;
        void Try(object? s, object e)
        {
            tries++;
            try
            {
                if (sv.ViewportHeight > 0 && sv.ExtentHeight > 0)
                {
                    double to = PenTrayModel.KeepOffset(keep, sv.ExtentHeight, sv.ViewportHeight);
                    if (Math.Abs(sv.VerticalOffset - to) > 0.5) sv.ChangeView(null, to, null, true);
                    else tries = 99;
                }
            }
            catch { tries = 99; }
            if (tries >= 8) sv.LayoutUpdated -= Try;
        }
        sv.LayoutUpdated += Try;
    }

    /// <summary>Called first in RefreshPenSelection. The tray's cue for the live
    /// cell: a pen slides out toward the page (PenTrayModel.Lift), the eraser
    /// chip and the tools keep the legacy 8 DIP lift inside their own seat.</summary>
    private bool PenTrayRefresh()
    {
        if (_trayDock == null) return false;
        bool penMode = Surface.Tool == ToolType.Pen;
        foreach (var kv in _penLifts)
            kv.Value.X = PenTrayModel.Lift(_trayDock, penMode && kv.Key == _activePresetId).X;
        if (_eraserLift != null)
            _eraserLift.Y = Surface.Tool == ToolType.Eraser ? -PenTrayModel.LegacyLift : 0;
        foreach (var kv in _toolLifts)
            kv.Value.Y = ToolCellLive(kv.Key) ? -PenTrayModel.LegacyLift : 0;
        return true;
    }

    /// <summary>Called in ApplyPenRowVisibility: on a side dock the row comes
    /// back sliding in from the edge it hides into, not up from the bottom. True
    /// when it did that; false leaves the legacy fade-in/out to run.</summary>
    private bool PenTrayFadeIn(bool showRow)
    {
        if (_trayDock == null) return false;
        PenTrayFit();       // the chrome bars may have just come or gone: the top clearance and the pens' room follow
        if (!showRow)
        {
            // B2a (screen run, d321298): hiding slides the tray to its own edge (and fades as it goes) - it
            // used to fade out in place. Only a tray that is on screen has anywhere to go.
            if (PenRow.Visibility == Visibility.Visible)
            {
                TraySlide(PenRow, PenTrayModel.HideTravel(_trayDock, PenRow.ActualWidth, PenTrayModel.SideMargin), PenTrayModel.HideMs);
                FadeOut(PenRow, PenTrayModel.HideMs);
            }
            return true;
        }
        if (_traySlideSb != null) TraySlide(PenRow, 0, 140);      // shown again while it was still leaving: it comes back
        FadeIn(PenRow, slideX: PenTrayModel.EdgeDirection(_trayDock).X * 24);
        return true;
    }

    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _traySlideSb;

    /// <summary>Slides an element's X translation from where it is to
    /// <paramref name="toX"/>, then puts it back at rest (a hidden tray is collapsed
    /// by then; a returning one is at 0 already).</summary>
    private void TraySlide(FrameworkElement el, double toX, int ms)
    {
        if (_reduceMotion) return;
        try
        {
            _traySlideSb?.Stop();
            var ct = EnsureCT(el);
            var a = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = ct.TranslateX, To = toX,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.QuadraticEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(a, el);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(a, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)");
            var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            sb.Children.Add(a);
            sb.Completed += (_, _) =>
            {
                if (!ReferenceEquals(_traySlideSb, sb)) return;
                _traySlideSb = null;
                try { sb.Stop(); ct.TranslateX = 0; } catch { }
            };
            _traySlideSb = sb;
            sb.Begin();
        }
        catch { }
    }

    // =====================================================================
    // dressing the row: the XAML-defined parts that change on a side dock, and
    // the exact inverse
    // =====================================================================
    private void PenTrayDress(string dock)
    {
        _trayGripOriginal ??= PenGrip.Child;
        _trayHideOriginal ??= BtnPenRowCollapse.Content;
        _trayInksDress.Clear();
        _trayInkSink = _trayInksDress;

        PenGrip.Child = TrayGripArt();
        PenGrip.HorizontalAlignment = HorizontalAlignment.Stretch;
        PresetPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        BtnAddPreset.Height = PenTrayModel.ButtonH;
        BtnPenRowCollapse.Height = PenTrayModel.ButtonH;
        BtnPenRowCollapse.Content = TrayHideArrow(dock);
        // the stack's own AppBarSeparator is a vertical hairline; the tray draws
        // real horizontal ones in its place
        foreach (var c in PenStack.Children)
            if (c is AppBarSeparator && !IsTrayDivider(c)) c.Visibility = Visibility.Collapsed;
        for (int i = PenStack.Children.Count - 1; i >= 0; i--)
            if (IsTrayDivider(PenStack.Children[i])) PenStack.Children.RemoveAt(i);
        PenStack.Children.Insert(PenStack.Children.IndexOf(BtnPenRowCollapse), TrayDivider());
        PenStack.Children.Insert(PenStack.Children.IndexOf(PenRowColourBtn), TrayDivider());
        // ApplyPenDock capped a vertical row at 760 DIP; the tray's own scroller
        // takes the height the canvas has (PenTrayFit)
        PenScroll.MaxHeight = double.PositiveInfinity;
        _trayInkSink = null;
    }

    private void PenTrayRestore()
    {
        if (_trayGripOriginal != null) PenGrip.Child = _trayGripOriginal;
        PenGrip.HorizontalAlignment = HorizontalAlignment.Center;
        PresetPanel.HorizontalAlignment = HorizontalAlignment.Center;
        BtnAddPreset.ClearValue(FrameworkElement.HeightProperty);
        BtnPenRowCollapse.ClearValue(FrameworkElement.HeightProperty);
        if (_trayHideOriginal != null) BtnPenRowCollapse.Content = _trayHideOriginal;
        for (int i = PenStack.Children.Count - 1; i >= 0; i--)
            if (IsTrayDivider(PenStack.Children[i])) PenStack.Children.RemoveAt(i);
        foreach (var c in PenStack.Children)
            if (c is AppBarSeparator) c.Visibility = Visibility.Visible;
        _trayPens = null;
        _trayPensHost = null;
        _trayUp = _trayDown = null;
        _trayPenButtons.Clear();
        _trayDragArmed = _trayDragging = false;
    }

    private static bool IsTrayDivider(UIElement e) => e is FrameworkElement fe && Equals(fe.Tag, TrayDividerTag);

    private void HookTray()
    {
        if (_trayHooked) return;
        _trayHooked = true;
        PageTheme.Changed += PenTrayRetint;
        CanvasArea.SizeChanged += (_, _) => PenTrayFit();
        PenRow.SizeChanged += (_, _) => PenTrayFit();
        // a wheel notch over any part of the panel (the pens' own scroller takes
        // the ones over the pens) moves the pens two seats
        PenRow.PointerWheelChanged += (_, e) =>
        {
            if (_trayPens is not { } sv || !PenTrayModel.TakesWheel(_trayDock != null, e.Handled, sv.ScrollableHeight)) return;
            int d = e.GetCurrentPoint(PenRow).Properties.MouseWheelDelta;
            double to = PenTrayModel.WheelTarget(sv.VerticalOffset, d, sv.ExtentHeight, sv.ViewportHeight, TrayWheelLines());
            sv.ChangeView(null, to, null, false);
            e.Handled = true;
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = false)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref uint value, uint winIni);

    /// <summary>B2c: the Windows wheel-scroll setting, in lines per notch (0 = one
    /// screen at a time), 3 when it cannot be read - PenTrayModel turns it into DIP.</summary>
    private static int TrayWheelLines()
    {
        try
        {
            uint n = 0;
            if (SystemParametersInfo(0x0068 /* SPI_GETWHEELSCROLLLINES */, 0, ref n, 0))
                return n == uint.MaxValue ? 0 : (int)Math.Min(n, 100u);
        }
        catch { }
        return PenTrayModel.DefaultWheelLines;
    }

    /// <summary>The height the pens' scroller takes: every pen when they fit the
    /// space between the top chrome and the bottom inset, otherwise what is left of
    /// it (PenTrayModel.PensViewport). B2b: the top margin clears the chrome bars'
    /// cluster whenever it is up, so a tray of 20 pens no longer runs under the
    /// chrome's gallery button; the scroller takes the rest and scrolls inside it.</summary>
    private void PenTrayFit()
    {
        if (_trayDock == null || _trayPensHost == null) return;
        bool chrome = _chromeBars?.IsVisible == true;
        var m = PenRow.Margin;
        double top = PenTrayModel.TopGap(chrome);
        if (Math.Abs(m.Top - top) > 0.01 || Math.Abs(m.Bottom - PenTrayModel.BottomGap) > 0.01)
            PenRow.Margin = new Thickness(m.Left, top, m.Right, PenTrayModel.BottomGap);
        double h = PenTrayModel.PensViewport(_trayPenButtons.Count, _library.TouchMode, CanvasArea.ActualHeight, chrome);
        if (double.IsNaN(_trayPensHost.Height) || Math.Abs(_trayPensHost.Height - h) > 0.01) _trayPensHost.Height = h;
        PenTrayEdges();
    }

    /// <summary>The overflow cues: an arrow at each end that has more behind it,
    /// and the pens near a cut edge faded (an opacity ramp on the pens
    /// themselves - the tray is acrylic, so a gradient laid over it would not
    /// match what is behind).</summary>
    private void PenTrayEdges()
    {
        if (_trayPens is not { } sv || _trayUp == null || _trayDown == null) return;
        double vp = sv.ViewportHeight, ext = sv.ExtentHeight, off = sv.VerticalOffset;
        if (vp <= 0) return;
        bool up = PenTrayModel.CanScrollUp(off), down = PenTrayModel.CanScrollDown(off, ext, vp);
        _trayUp.Visibility = up ? Visibility.Visible : Visibility.Collapsed;
        _trayDown.Visibility = down ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in _trayPenButtons)
        {
            try
            {
                double top = b.TransformToVisual(sv).TransformPoint(new Point(0, 0)).Y;
                b.Opacity = PenTrayModel.EdgeOpacity(top, b.ActualHeight, vp, up, down);
            }
            catch { }
        }
    }

    // =====================================================================
    // pen-drag scrolling
    // =====================================================================
    private void TrayPenPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Pen || _trayPens is not { } sv) return;
        _trayDragArmed = true;
        _trayDragging = false;
        _trayDragId = e.Pointer.PointerId;
        _trayDragY0 = e.GetCurrentPoint(sv).Position.Y;
        _trayDragOffset0 = sv.VerticalOffset;
    }

    private void TrayPenMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_trayDragArmed || e.Pointer.PointerId != _trayDragId || _trayPens is not { } sv) return;
        double y = e.GetCurrentPoint(sv).Position.Y;
        if (!_trayDragging)
        {
            if (!PenTrayModel.DragStarts(_trayDragY0, y)) return;
            // from here it is a scroll: take the pointer from the pen's Button
            // (which drops its pressed state, so no Click follows) and measure
            // from where the drag began so the pens do not jump
            if (!sv.CapturePointer(e.Pointer)) { _trayDragArmed = false; return; }
            _trayDragging = true;
            _trayDragY0 = y;
            _trayDragOffset0 = sv.VerticalOffset;
        }
        sv.ChangeView(null, PenTrayModel.DragOffset(_trayDragOffset0, _trayDragY0, y, sv.ExtentHeight, sv.ViewportHeight), null, true);
        e.Handled = true;
    }

    private void TrayPenEnded(object sender, PointerRoutedEventArgs e)
    {
        if (!_trayDragArmed || e.Pointer.PointerId != _trayDragId) return;
        bool was = _trayDragging;
        _trayDragArmed = _trayDragging = false;
        if (was && _trayPens is { } sv) { try { sv.ReleasePointerCapture(e.Pointer); } catch { } }
    }

    // =====================================================================
    // the parts
    // =====================================================================

    /// <summary>One pen, lying on its side: the legacy chip's two-tone art turned
    /// so its nib points at the page, in a 40 x 26 seat that rests against the
    /// dock's edge. The slide is the TranslateTransform of PenTrayModel.Lift.</summary>
    private Button BuildTrayPen(PenPreset p, string dock)
    {
        var color = ColorUtil.Parse(p.Color);
        var (bodyData, colData) = PenChipData(p.Pen);
        var content = BuildLyingChip(bodyData, colData, color, dock,
            out var bodyPath, out var colPath, out var lift);
        _penLifts[p.Id] = lift;
        var btn = new Button
        {
            Content = content,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Height = PenTrayModel.SeatThick,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = dock == "Right" ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        ToolTipService.SetToolTip(btn, $"{p.Name} (right-click to edit)");
        btn.Click += (_, _) => ApplyPreset(p);
        btn.ContextFlyout = CreatePresetFlyout(p, bodyPath, colPath);
        return btn;
    }

    private FrameworkElement BuildLyingChip(string bodyData, string colData, Color color, string dock,
        out Microsoft.UI.Xaml.Shapes.Path bodyPath, out Microsoft.UI.Xaml.Shapes.Path colPath,
        out TranslateTransform lift)
    {
        bodyPath = new Microsoft.UI.Xaml.Shapes.Path { Fill = new SolidColorBrush(ChipBodyGrey()) };
        colPath = new Microsoft.UI.Xaml.Shapes.Path { Fill = new SolidColorBrush(color) };
        try { bodyPath.Data = ParseGeometry(bodyData); } catch { }
        try { colPath.Data = ParseGeometry(colData); } catch { }
        var art = new Grid { Width = 30, Height = 46 };
        art.Children.Add(bodyPath);
        art.Children.Add(colPath);
        var chip = new Viewbox { Child = art, Width = 20, Height = 31, Stretch = Stretch.Uniform };
        lift = new TranslateTransform();
        var turn = new TransformGroup();
        turn.Children.Add(new RotateTransform { Angle = PenTrayModel.LyingAngle(dock) });
        turn.Children.Add(lift);
        chip.RenderTransformOrigin = new Point(0.5, 0.5);
        chip.RenderTransform = turn;
        // A CANVAS holds the chip: it arranges a child at its own size and never
        // clips it to the slot, so the chip (31 DIP tall before it is turned)
        // is not cut by a 26 DIP seat. Turned, it fills 31 x 20 of the 40 x 26.
        var seat = new Canvas { Width = PenTrayModel.SeatLong, Height = PenTrayModel.SeatThick };
        Canvas.SetLeft(chip, (PenTrayModel.SeatLong - 20) / 2);
        Canvas.SetTop(chip, (PenTrayModel.SeatThick - 31) / 2);
        seat.Children.Add(chip);
        return seat;
    }

    private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static string Inv(double d) => d.ToString(CultureInfo.InvariantCulture);

    /// <summary>A horizontal divider: a 1 DIP line with 2 DIP of air above and
    /// below, in the page's ink at the least alpha that shows (PenTrayInk.Rule).</summary>
    private FrameworkElement TrayDivider()
    {
        var el = TrayInked(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Height = 1, Margin = new Thickness(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Stretch,
        }, TrayInkRole.Rule);
        el.Tag = TrayDividerTag;
        el.IsHitTestVisible = false;
        return el;
    }

    /// <summary>The grip of a vertical panel: two rows of six dots, a handle laid
    /// ACROSS the panel (the legacy braille glyph is a column of dots, a handle
    /// for a row). 26 x 12 DIP.</summary>
    private FrameworkElement TrayGripArt()
    {
        var dots = new GeometryGroup();
        for (int r = 0; r < 2; r++)
            for (int c = 0; c < 6; c++)
                dots.Children.Add(new EllipseGeometry { Center = new Point(2.1 + c * 4.36, 3.5 + r * 5), RadiusX = 1.2, RadiusY = 1.2 });
        var art = new Canvas { Width = 26, Height = 12, IsHitTestVisible = false };
        art.Children.Add(TrayInked(new Microsoft.UI.Xaml.Shapes.Path { Data = dots }, TrayInkRole.Mark));
        return art;
    }

    /// <summary>A chevron on Icons' 24 grid, stroked, drawn at <paramref name="size"/>.</summary>
    private FrameworkElement TrayChevron(string data, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        try
        {
            canvas.Children.Add(TrayInked(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = ParseGeometry(data), StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            }, TrayInkRole.Mark, stroke: true));
        }
        catch { }
        return new Viewbox { Width = size, Height = size, IsHitTestVisible = false, Child = canvas };
    }

    /// <summary>The hide arrow: a chevron pointing at the edge the panel hides
    /// into (PenTrayModel.HideArrow) - left on a left dock, right on a right
    /// one.</summary>
    private FrameworkElement TrayHideArrow(string dock) =>
        TrayChevron(PenTrayModel.HideArrow(dock).X < 0 ? Icons.ChevronLeft : Icons.ChevronRight, 14);

    /// <summary>An end arrow over the pens' scroller: shown only while there is
    /// more in that direction, and a click scrolls nearly a page.</summary>
    private Border TrayArrow(bool top)
    {
        var b = new Border
        {
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Colors.Transparent),
            Child = TrayChevron(top ? Icons.ChevronUp : Icons.ChevronDown, 12),
            Visibility = Visibility.Collapsed,
        };
        ToolTipService.SetToolTip(b, top ? "More pens above" : "More pens below");
        b.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (_trayPens is not { } sv) return;
            sv.ChangeView(null, PenTrayModel.ArrowTarget(sv.VerticalOffset, top ? -1 : 1, sv.ExtentHeight, sv.ViewportHeight, _library.TouchMode), null, false);
        };
        return b;
    }
}
