using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// THE BRUSHES PANEL — CONCEPTS-REF-2026-08-07 §4, and the first instalment of
/// the long-standing "pen library" request (pens and brushes in the manner of
/// Krita, Fresco and above all Concepts).
///
/// <para>It is the fourth tenant of <see cref="FloatingWindow"/>, after Settings,
/// Export and the Objects library, and it takes that family's chrome whole: the
/// close X upper-left with the window's name beside it, the info (i) upper-right,
/// the drag pill top-centre, corner resize grips. §4 describes exactly that
/// header, so there is nothing to build here but the contents.</para>
///
/// <para><b>The preview strip is the point of the panel.</b> §4 puts a full-width
/// ~205 DIP band at the top, on the transparency checkerboard, carrying "a sample
/// stroke of the <i>currently selected</i> brush drawn live". That is drawn by
/// <see cref="InkSurface.RenderStrokeTo"/> — the SAME renderer the page uses, on
/// a real <see cref="PenStroke"/> with the real pen's type, colour, size,
/// opacity, sensitivity and pressure curve. It is not a picture of a stroke and
/// it is not a XAML path: change the size on the dial and the sample changes
/// with it, because it is the same code drawing the same object.</para>
///
/// <para><b>The contents are Quill's, not Concepts'.</b> The reference's cells
/// read <c>Pen · Fountain · Dynamic Pen · Fixed Width</c> and its tool row reads
/// <c>Selection · Nudge · Slice · Hard Mask</c>. Those are Concepts' brushes.
/// What §4 fixes is the LAYOUT and the TYPOGRAPHY; the content is Quill's own
/// <see cref="PenType"/> — every member but Oil — and Quill's own tools, whose
/// eraser styles happen to line up with the reference's tool row almost exactly.
/// Each cell's silhouette is likewise the real mark that brush leaves,
/// rendered at 40 DIP by the real renderer rather than hand-authored.</para>
///
/// <para><b>75: the brushes stand in groups.</b> With thirty-three of them the one
/// long strip §4 shows became a hunt, so <see cref="PenGroups"/> puts them by kind
/// in a grid that follows the window's width, and the preview strip stays in place
/// above it: choosing from the last group still shows what was chosen.</para>
///
/// <para><b>Selecting a brush actually selects it.</b> Every cell routes through
/// <c>Host.ApplyPreset</c> / <c>Host.SelectTool</c> — the very delegates
/// <see cref="ToolWheel"/> and <see cref="PenBar"/> are given, pointing at
/// MainWindow's own ApplyPreset — so the dial, the pen row and this panel cannot
/// disagree about what is selected, and MainWindow's ToolUiChanged brings the
/// panel back in step when the selection is made somewhere else.</para>
///
/// <para><b>What this is NOT.</b> It is the shell and the wiring for a pen
/// library, not a set of new brush engines. Every cell here drives a brush the
/// page's own engine draws; a new one is a look in PenLooks or AppPenLooks, and the
/// Subscribed band says on the surface that other apps' brush files cannot be
/// installed.</para>
/// </summary>
public sealed class BrushesWindow
{
    // ---- §4 geometry -----------------------------------------------------
    private const double PreviewH = 205;   // §4 item 2: "~205 DIP tall"
    private const double PreviewMinH = 72; // 75: in a very low window the strip gives way to the brushes
    private const double CheckSq = 8;      // §8's transparency checkerboard
    private const double BandH = 30;       // §4 items 3 and 6: the 30 DIP bands
    private const double CellMark = 40;    // §4 item 4: "silhouette ~40 DIP"
    private const double CellW = 74;
    private const double CellGap = 10;
    private const double Pad = 18;         // the panel's own gutter; the strip is full-bleed

    // §4's type, all of it through T() so §10.5 item 22's developer scale
    // reaches this panel as well as Settings.
    private const double BandSize = 30;    // "My Brushes" / "Subscribed"
    private const double GroupSize = 16;   // "Writing" / "Tools"
    private const double CellNameSize = 13;
    private const double PackNameSize = 17;
    private const double PackDescSize = 14;

    /// <summary>Everything the panel needs from MainWindow. Deliberately the same
    /// shape as <see cref="PenBar.Host"/> and <see cref="ToolWheel.Host"/> so the
    /// three tool surfaces are handed the same delegates and cannot drift.</summary>
    public sealed class Host
    {
        public required Func<Library> Library { get; init; }
        public required Func<Guid?> ActivePreset { get; init; }
        public required Func<string> ToolTag { get; init; }
        public required Action<PenPreset> ApplyPreset { get; init; }
        public required Action<string> SelectTool { get; init; }
        public required Action Save { get; init; }
        public required Action<string> Status { get; init; }
        public required Action<string> StatusProblem { get; init; }
        /// <summary>The eraser's behaviour, which §4's Tools row is mostly made
        /// of. Optional so an older host construction still compiles.</summary>
        public Action<EraserStyle>? SetEraserStyle { get; init; }
    }

    /// <summary>WHICH SLOT a chosen brush should land in — Reference 11.24
    /// item 1, and the thing this panel's public surface had no way to say.
    ///
    /// <para>Without it the only assignment the library could perform was to
    /// the LIVE selection, which is why 11.22 item 4 stopped half-built: the
    /// dial's <c>+</c> cells assign to a slot, and a picker that applied to the
    /// active tool instead would have silently destroyed their only assignment
    /// route. Everything here is therefore expressed as "the slot", and the two
    /// callers mean different things by it — a dial sector holds a preset id, a
    /// pen-row cell IS a preset — which is why <see cref="Pick"/> reports both
    /// the type that was chosen and a preset of that type resolved out of the
    /// library. The sector takes the preset; the row retypes its own pen.</para>
    ///
    /// <para>Nothing the dial's own assignment flyout could do is lost by
    /// pointing right-click here: <see cref="More"/> reaches that flyout, and
    /// press-and-hold on a sector still opens it directly.</para></summary>
    public sealed class Target
    {
        /// <summary>What the slot is, in words — the banner and the status line
        /// both say it, so the reader can see the library is aimed somewhere
        /// other than the pen in their hand.</summary>
        public required string Label { get; init; }

        /// <summary>A brush was chosen FOR THE SLOT. The <see cref="PenType"/>
        /// picked, and a preset of that type resolved out of the library — the
        /// slot's own pen when it already matches, else an existing pen of that
        /// type, else one just added (so this stays a library rather than a
        /// mode switch, exactly as <c>ChooseBrush</c> does for the live
        /// selection).</summary>
        public required Action<PenType, PenPreset> Pick { get; init; }

        /// <summary>What the slot holds now. The strip then previews THE SLOT
        /// rather than the active tool, and a brush cell can prefer the slot's
        /// own pen when its type already matches.</summary>
        public Func<PenPreset?>? Current { get; init; }

        /// <summary><b>11.25 item 1: brushes and tools come together.</b> The one
        /// surface has to be able to assign either, so this is REQUIRED for a
        /// slot that can hold a tool — every dial sector — rather than being an
        /// optional extra. It stays nullable for the one target that genuinely
        /// cannot take a tool: a pen-row cell IS a preset, and there is no way
        /// to store Slice in a PenPreset, so §4's Tools row is left out there
        /// rather than offered and quietly ignored.</summary>
        public Action<string, EraserStyle?>? PickTool { get; init; }

        /// <summary>Empty the slot. Null means the slot cannot be empty.</summary>
        public Action? Clear { get; init; }

        /// <summary>The caller's own fuller assignment surface — for the dial,
        /// the flyout that lists pens BY NAME, tools, commands and Empty. Null
        /// means there is nothing more to reach.</summary>
        public Action? More { get; init; }
    }

    private readonly Host _h;
    private readonly InkSurface _surface;
    private readonly FloatingWindow _win;

    /// <summary>The panel this window was attached to. Kept only so the
    /// page-press dismissal (11.25 item 2) can find the XamlRoot's content,
    /// which is null at construction time and has to be hooked on first show.</summary>
    private readonly Panel _hostPanel;

    /// <summary>The slot the library is currently aimed at, or null for the
    /// ordinary "apply to what I am drawing with" behaviour.</summary>
    private Target? _target;

    /// <summary>Whether the panel was already open in ordinary mode when a
    /// target arrived. A library opened AS a picker closes once it has picked;
    /// one that was already on screen goes back to being the library.</summary>
    private bool _wasLive;

    // Built FRESH on every rebuild, never reused. WinUI allows an element one
    // parent, so a field-level Image added to a second BuildBody's tree throws —
    // and the throw is swallowed by the window's build guard, which would leave
    // the panel showing "could not be built" the first time anything refreshed it.
    private Image _preview = NewPreviewImage();
    private Border _previewHost = new() { Height = PreviewH };
    private double _previewH = PreviewH;
    private FrameworkElement? _bannerPinned, _bannerInBody;   // the same words in two places, one of them shown
    private FrameworkElement? _currentCell;

    private static Image NewPreviewImage() => new()
    {
        Height = PreviewH,
        Stretch = Stretch.Fill,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Top,
    };

    /// <summary>Rendered 40 DIP marks, keyed by pen type and ink. Thirty-three live
    /// renders on every rebuild would be the same defect §10.5 item 20 names in
    /// Settings, so they are made once and kept until the ink moves.</summary>
    private readonly Dictionary<string, ImageSource> _marks = new();
    private PenQualityLevel _lastPenQuality = PenQualityLevel.Normal;

    /// <summary>Guards the ApplyPreset → ToolUiChanged → Refresh → rebuild loop:
    /// the tap already knows it is going to rebuild.</summary>
    private bool _building;

    private double FontScale => PanelFonts.ScaleFor(_h.Library(), "Brushes");
    private double T(double dip) => Math.Round(dip * FontScale, 1);

    // §27: the panel's tokens, not the shell's - this whole window is built
    // inside a FloatingWindow whose plate is PanelFill, and since §27 that plate
    // follows the PAGE while OnSurface/OnSurfaceMuted/Outline follow the SHELL.
    // See SettingsWindow's copy of this block for the measurement.
    private static Color Ink => PageTheme.PaneInk;
    private static Color Muted => PageTheme.PaneMuted;
    private static Color Line => PageTheme.PaneRule;
    private static Color PanelFill => PageTheme.PaneFill;
    private static Color BandFill => PageTheme.Over(PageTheme.PaneWash(0x14), PanelFill);
    private static SolidColorBrush B(Color c) => new(c);

    public static BrushesWindow Attach(Panel host, InkSurface surface, Host h) => new(host, surface, h);

    private BrushesWindow(Panel host, InkSurface surface, Host h)
    {
        _h = h;
        _surface = surface;
        _hostPanel = host;

        _win = FloatingWindow.Attach(host, 432, 690);
        _win.Title = "Brushes";
        _win.OpenOn = FloatingWindow.Side.Right;
        // §4 is full-bleed: the preview strip spans the window and the two bands
        // run edge to edge, so the window's own gutter has to come off and each
        // section supplies its own.
        _win.ContentPadding = new Thickness(0);
        _win.InfoRequested = () => _h.Status(
            "The strip at the top is the selected brush drawn live by the page's own renderer. " +
            "The groups below it pick the brush; Tools picks what a drag does instead of marking.");

        // 11.3 item 25: a Colors tab BESIDE Brushes, in this same window. The
        // tab row appears on its own now that there are two of them -
        // FloatingWindow hides a one-tab strip, because a lone label would just
        // repeat the header's title.
        _win.SetTabs(new (string, Func<FrameworkElement>)[]
        {
            ("Brushes", BuildBody),
            ("Colors", BuildColors),
        });

        _win.Resized = FitPreview;
        PageTheme.Changed += () => { if (IsOpen) { _marks.Clear(); Refresh(); } };
        // Closing the panel by any route — the header X, Hide(), a dismissal —
        // abandons the aim. A stale target would otherwise reappear the next
        // time the library opened and quietly assign to a slot nobody named.
        _win.Closed = () => _target = null;
    }

    public bool IsOpen => _win.IsOpen;
    public Windows.Foundation.Rect? Bounds => _win.Bounds;
    public void Hide() => _win.Hide();

    /// <summary>Whether the library is currently aimed at a slot.</summary>
    public bool IsTargeting => _target != null;

    /// <summary>The chrome button. A library that is aimed somewhere returns to
    /// being the ordinary library rather than closing, so the toggle cannot
    /// leave the reader looking at a panel that assigns to an invisible slot.</summary>
    public void Toggle() { if (IsOpen && _target == null) Hide(); else Show(); }

    public void Show()
    {
        _target = null;
        HookPagePress();
        _win.Show();
        Rebuild(preserveScroll: false);
        FitPreview();
        DrawPreview();
        if (_currentCell != null) _win.OpenAt(_currentCell);
    }

    /// <summary>Rebuild the body, and <b>only ever after the window is up.</b>
    ///
    /// <para>This order is not a preference. <see cref="FloatingWindow.Show"/>
    /// builds a tab only when it has no tree at all
    /// (<c>_scroller.Content == null</c>), and <c>RefreshContent</c> rebuilds
    /// only when the window is open — so refreshing a CLOSED window that has
    /// been opened once before rebuilds nothing at all: the refresh clears the
    /// built cache and returns, then Show finds a non-null Content and puts the
    /// stale tree back on screen. Measured as a reopened panel still naming the
    /// slot it had been aimed at two gestures earlier.</para></summary>
    private void Rebuild(bool preserveScroll) => _win.RefreshContent(preserveScroll);

    /// <summary>Reference 11.24 item 1 — <b>open the library aimed at a slot.</b>
    /// Every cell then assigns to <paramref name="target"/> instead of to the
    /// live selection, the strip previews what the slot holds, and a banner
    /// says so. This is what 11.22 item 4's right-click and the dial's
    /// <c>+</c> cells both call.
    ///
    /// <para><b>11.25 item 3: idempotent with respect to the window.</b>
    /// Right-clicking a second tool must RE-AIM the panel that is already open,
    /// not open another one and not close and reopen it. So the window is only
    /// shown when it is closed; when it is already up, the target is swapped in
    /// place and the content rebuilt with the reader's scroll position kept —
    /// the banner, the highlighted cell and the strip all switch to the new
    /// slot while the panel itself does not move or blink.</para></summary>
    public void ShowFor(Target target)
    {
        HookPagePress();
        bool open = IsOpen;
        // Only recomputed on the way IN to targeting. Re-aiming an already
        // aimed panel must not forget that it was the reader's own library
        // before the first right-click, or the second pick would close a panel
        // that ought to go back to the live selection.
        if (_target == null) _wasLive = open;
        _target = target;
        // Show first, THEN rebuild - see Rebuild. Scroll is kept only when the
        // panel was already up, which is 11.25 item 3's "the existing panel
        // stays where it is"; a fresh open shows the brush the slot holds.
        if (!open) _win.Show();
        Rebuild(preserveScroll: open);
        FitPreview();
        DrawPreview();
        if (!open && _currentCell != null) _win.OpenAt(_currentCell);
    }

    /// <summary>11.3 item 25: open this panel on its <c>Colors</c> tab. The
    /// colour wheel's star calls it, which is the route the reference gives -
    /// until now the tab existed but could only be reached by opening Brushes
    /// and then clicking across the tab strip.
    ///
    /// <para>Any aim is dropped first. The star means "show me my palettes", not
    /// "assign something to the slot I right-clicked a moment ago", and leaving
    /// a live target would have the next tap assign into it.</para></summary>
    public void ShowColors()
    {
        _target = null;
        HookPagePress();
        _win.Show();
        // After Show, for the reason Rebuild records: refreshing a window that
        // is not yet up clears the built cache and then Show puts the stale tree
        // straight back on screen.
        if (!_win.SelectTab("Colors")) _h.StatusProblem("The Colors tab could not be found.");
    }

    // =======================================================================
    // 11.25 item 2 — a press on the page closes the panel
    // =======================================================================
    /// <summary>Hooked once, on the XamlRoot's content, so a press anywhere in
    /// the window is seen whether or not something nearer the pointer already
    /// handled it. XamlRoot is null in the constructor, so this runs on the
    /// first show rather than at attach time.</summary>
    private UIElement? _rootHooked;

    private void HookPagePress()
    {
        try
        {
            if (_hostPanel.XamlRoot?.Content is not UIElement root) return;
            if (ReferenceEquals(root, _rootHooked)) return;
            _rootHooked = root;
            root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnAnyPress), true);
        }
        catch { _rootHooked = null; }
    }

    /// <summary>11.25 item 2: "the panel should close when the page is clicked
    /// unlike the other floating panels."
    ///
    /// <para><b>It never sets Handled</b>, so the press that dismisses the panel
    /// still reaches the page and lays ink — and there is <b>no scrim</b>, which
    /// is the page-covering pattern §11.19 removed and the user does not want
    /// back. That is the same shape as the §11.22 item 3 settings card.</para>
    ///
    /// <para><b>Only a press on the PAGE dismisses, not any press.</b> A
    /// right-click on a dial sector or a pen-row cell is what OPENS this panel,
    /// and the shield's handler runs BEFORE this one — so treating every press
    /// as a dismissal would close the panel in the very gesture that aimed it,
    /// which is exactly the trap the settings card's own comment records. The
    /// test is therefore whether the press originated inside the ink surface:
    /// the dial floats OVER the canvas area, so its bounds cannot be used, but
    /// its shield is a different element and fails an ancestor walk.</para></summary>
    private void OnAnyPress(object sender, PointerRoutedEventArgs e)
    {
        if (!IsOpen) return;
        if (e.OriginalSource is not DependencyObject src) return;
        if (!OnThePage(src)) return;
        Hide();     // deliberately NOT Handled
    }

    /// <summary>True when <paramref name="src"/> is the ink surface or lives
    /// inside it. Walks the visual tree rather than testing a rectangle,
    /// because every floating surface in this app overlaps the page's.</summary>
    private bool OnThePage(DependencyObject src)
    {
        try
        {
            for (var d = src; d != null; d = VisualTreeHelper.GetParent(d))
                if (ReferenceEquals(d, _surface)) return true;
        }
        catch { }
        return false;
    }

    /// <summary>The aim is spent. A library that was opened as a picker closes;
    /// one that was already on screen drops back to the live selection.</summary>
    private void EndTarget()
    {
        _target = null;
        if (_wasLive) { Rebuild(preserveScroll: true); DrawPreview(); }
        else _win.Hide();
        _wasLive = false;
    }

    /// <summary>Re-reads the selection. Called from MainWindow's ToolUiChanged, so
    /// picking a pen on the dial or the pen row moves this panel's highlight and
    /// redraws its sample.</summary>
    public void Refresh()
    {
        if (!IsOpen || _building) return;
        _win.RefreshContent(preserveScroll: true);
        DrawPreview();
    }

    // =======================================================================
    // Body — §4, top to bottom
    // =======================================================================
    private FrameworkElement BuildBody()
    {
        // 75: the strip, and what the library is aimed at, stay in place; the rest scrolls under them.
        var head = new StackPanel { Background = B(PanelFill) };
        var root = new StackPanel { Background = B(PanelFill) };

        // 2. the live preview strip
        _preview = NewPreviewImage();
        _preview.Height = _previewH;
        _previewHost = new Border
        {
            Height = _previewH,
            Child = _preview,
            // A Border with a radius clips its child, which keeps the sample off
            // the window's own rounded top corners.
            CornerRadius = new CornerRadius(FloatingWindow.TopRadius, FloatingWindow.TopRadius, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_previewHost, "Brush preview");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_previewHost, "BrushPreview");
        // The strip is full-width, so its render has to follow the window's width
        // as the reader drags a corner grip.
        _previewHost.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1) DrawPreview();
        };
        head.Children.Add(_previewHost);
        head.Children.Add(Hairline());

        // 11.24 item 1: when the library is aimed at a slot it has to SAY so,
        // directly under the strip it is changing the meaning of. In a window
        // too low for that it is the first thing of the scrolling part instead.
        _bannerPinned = _bannerInBody = null;
        if (_target is { } tgt)
        {
            head.Children.Add(_bannerPinned = TargetBanner(tgt));
            root.Children.Add(_bannerInBody = TargetBanner(tgt));
        }

        // 3. My Brushes
        root.Children.Add(Band("My Brushes"));

        // 5. Tools. 11.25 item 1: brushes and TOOLS travel together, so that
        // one right-click reaches either - every dial sector supplies PickTool
        // and therefore always shows this row. It is left out only for the pen
        // row, whose cells ARE presets and cannot store Slice; offering it
        // there would be a control that does nothing. 75: aimed at a slot it
        // comes first, or it would be five groups of brushes away.
        void AddTools()
        {
            root.Children.Add(Group("Tools"));
            var tools = Strip();
            foreach (var t in ToolCells) tools.Children.Add(ToolCell(t));
            root.Children.Add(Inset(StripScroll.Horizontal(tools)));
        }
        if (_target?.PickTool != null) AddTools();

        // 4. The brushes, by kind
        _currentCell = null;
        foreach (var g in PenGroups.All)
        {
            root.Children.Add(Group(Loc.T(g.Key)));
            var grid = new CellGrid { Margin = new Thickness(Pad, 0, Pad, 0) };
            foreach (var t in g.Pens) grid.Children.Add(BrushCell(t));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(grid, g.Key);
            root.Children.Add(grid);
        }
        if (_target == null) AddTools();

        root.Children.Add(Spacer(14));
        root.Children.Add(Hairline());

        // 6. Subscribed
        root.Children.Add(Band("Subscribed"));
        foreach (var p in Packs) root.Children.Add(PackRow(p));
        root.Children.Add(Spacer(18));

        FitPreview();
        return new FloatingWindow.PinnedTab { Head = head, Body = root };
    }

    /// <summary>75: the strip is §4's 205 DIP wherever there is room for it, and never takes more than about a
    /// third of a low window, so that at the smallest size a row of brushes is still in reach.</summary>
    private void FitPreview()
    {
        double room = _win.ContentRoom;
        double h = Math.Clamp(Math.Round(room * 0.36), PreviewMinH, PreviewH);
        bool pin = room >= 480;
        if (_bannerPinned != null) _bannerPinned.Visibility = pin ? Visibility.Visible : Visibility.Collapsed;
        if (_bannerInBody != null) _bannerInBody.Visibility = pin ? Visibility.Collapsed : Visibility.Visible;
        if (Math.Abs(h - _previewH) < 0.5 && Math.Abs(_previewHost.Height - h) < 0.5) return;
        _previewH = h;
        _previewHost.Height = h;
        _preview.Height = h;
        if (IsOpen) DrawPreview();
    }

    /// <summary>Cells of one width in as many columns as the window has room for, spread over all of it.</summary>
    private sealed class CellGrid : Panel
    {
        private int _cols = 1;
        private double _cell, _row;

        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size room)
        {
            double w = double.IsFinite(room.Width) ? room.Width : CellW * 4 + CellGap * 3;
            _cols = Math.Max(1, (int)((w + CellGap) / (CellW + CellGap)));
            _cell = Math.Max(1, (w - CellGap * (_cols - 1)) / _cols);
            _row = 0;
            foreach (var c in Children)
            {
                c.Measure(new Windows.Foundation.Size(_cell, double.PositiveInfinity));
                _row = Math.Max(_row, c.DesiredSize.Height);
            }
            int rows = (Children.Count + _cols - 1) / _cols;
            return new Windows.Foundation.Size(w, Math.Max(0, rows * (_row + CellGap) - CellGap));
        }

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size size)
        {
            for (int i = 0; i < Children.Count; i++)
                Children[i].Arrange(new Windows.Foundation.Rect(
                    i % _cols * (_cell + CellGap), i / _cols * (_row + CellGap), _cell, _row));
            return size;
        }
    }

    /// <summary>The targeting banner (11.24 item 1). It carries the slot's name
    /// and the ways out: back to the caller's fuller list, empty the slot, or
    /// abandon the aim. On SurfaceAlt, the same tinted plate §4 gives its bands,
    /// so it reads as part of the panel rather than as a dialog dropped on it.</summary>
    private FrameworkElement TargetBanner(Target t)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new TextBlock
        {
            Text = $"Choosing for {t.Label}",
            FontSize = T(15),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = B(Ink),
            TextWrapping = TextWrapping.Wrap,
        });
        stack.Children.Add(new TextBlock
        {
            Text = t.PickTool != null
                ? "Pick a brush or a tool below and it goes there, not to the pen you are drawing with."
                : "Pick a brush below and it goes there, not to the pen you are drawing with.",
            FontSize = T(13),
            Foreground = B(Muted),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = T(13) * 1.4,
        });

        var acts = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
        };
        if (t.More != null)
            acts.Children.Add(Link("More\u2026", "BrushTargetMore",
                "Tools, commands and named pens — the caller's own full list.",
                () => { var m = t.More; EndTarget(); m(); }));
        if (t.Clear != null)
            acts.Children.Add(Link("Leave empty", "BrushTargetClear",
                "Empty the slot.",
                () => { var c = t.Clear; _h.Status($"{t.Label} emptied."); c(); EndTarget(); }));
        acts.Children.Add(Link("Cancel", "BrushTargetCancel",
            "Stop choosing for it and go back to the pen you are drawing with.",
            EndTarget));
        stack.Children.Add(acts);

        var border = new Border
        {
            Background = B(BandFill),
            Padding = new Thickness(Pad, 12, Pad, 12),
            Child = stack,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(border, "BrushTarget");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(border, $"Choosing for {t.Label}");
        return border;
    }

    /// <summary>A text action in the banner. A bare Button so it carries focus
    /// and an invoke pattern; Outline for the edge and OnSurface for the word,
    /// because §0 forbids a hardcoded grey.</summary>
    private FrameworkElement Link(string text, string id, string tip, Action run)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, FontSize = T(13), Foreground = B(Ink) },
            Background = B(Colors.Transparent),
            BorderBrush = B(Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 3, 10, 4),
        };
        b.Click += (_, _) => run();
        ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(b, id);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, text);
        return b;
    }

    // =======================================================================
    // The live preview strip (§4 item 2)
    // =======================================================================
    /// <summary>Draws the checkerboard and one sample stroke of the selected
    /// brush, through <see cref="InkSurface.RenderStrokeTo"/>.
    ///
    /// <para>A <see cref="CanvasImageSource"/> rather than a CanvasControl,
    /// because this panel is a WinUI <c>Popup</c>: an image source is composited
    /// through the XAML tree that owns it and is what the settings swatches
    /// already prove works in this window family.</para></summary>
    private void DrawPreview()
    {
        try
        {
            float w = (float)Math.Max(64, _previewHost.ActualWidth > 1 ? _previewHost.ActualWidth : 432);
            float hgt = (float)_previewH;
            var dev = CanvasDevice.GetSharedDevice();
            float dpi = MarkDpi();

            var src = new CanvasImageSource(dev, w, hgt, dpi);
            using (var ds = src.CreateDrawingSession(Colors.Transparent))
            {
                DrawCheckerboard(ds, w, hgt);
                var stroke = SampleStroke(w, hgt);
                if (stroke != null) _surface.RenderStrokeTo(ds, dev, stroke);
            }
            _preview.Source = src;
        }
        catch
        {
            // A device-lost or a zero-sized arrange is not worth a broken panel;
            // the strip simply stays as it was until the next redraw.
        }
    }

    /// <summary>§4's transparency checkerboard, in two steps off the panel's own
    /// fill so it reads on a near-white plate and on a near-black one alike —
    /// a fixed pair of greys would vanish into one of the two.</summary>
    private static void DrawCheckerboard(CanvasDrawingSession ds, float w, float h)
    {
        var a = Mix(PanelFill, Ink, 0.05);
        var b = Mix(PanelFill, Ink, 0.13);
        ds.Clear(a);
        for (int row = 0; row * CheckSq < h; row++)
            for (int col = row % 2; col * CheckSq < w; col += 2)
                ds.FillRectangle((float)(col * CheckSq), (float)(row * CheckSq),
                                 (float)CheckSq, (float)CheckSq, b);
    }

    /// <summary>The sample: one sweep across the strip with a pressure swell.
    ///
    /// <para><b>Reference 11.24 item 2 — the sweep adapts to the pen.</b> This
    /// used to lay out a FIXED sweep: <c>pad = 34</c> and an amplitude of
    /// <c>0.22 × 205 = 45.1</c>, while the stroke's width was the pen's real one
    /// and pressure peaked at 1.0 mid-sweep, so the widest point WAS
    /// <see cref="InkSurface.MaxStrokeWidth"/>. The band the sample occupies is
    /// <c>2 × amp + width</c>, and a Brush takes a factor of
    /// <c>0.12 + 3.2 × sens × pr²</c> — 3.32× at sens 1 — so past about size 35
    /// the band exceeded the 205 DIP strip, the "stroke" became a slab from edge
    /// to edge, and on a pale or low-opacity pen that is indistinguishable from
    /// an empty strip. That is what the user reported as blank previews.</para>
    ///
    /// <para>So the geometry is computed FROM the width rather than from
    /// constants, in the dial's order (11.1 item 2): lay a probe out, ask the
    /// renderer how wide it will really be drawn, and only then choose the
    /// amplitude, the padding and — when even a hairline sweep would not fit —
    /// the drawn size. The pen itself is never touched; only this one throwaway
    /// sample is scaled, exactly as <c>OnPreviewDraw</c> scales the dial's hoop.
    /// The accepted cost, stated in 11.23, is that the strip no longer conveys
    /// ABSOLUTE size: a 5 DIP and a 50 DIP pen read similarly. There is no
    /// caption and no scale label; what the strip conveys is the pen's SHAPE —
    /// its taper, its nib contrast, its grain, its colour and its opacity.</para></summary>
    private PenStroke? SampleStroke(float w, float h)
    {
        var pen = ActivePen();
        if (pen == null) return null;

        PenStroke Lay(float size, float pad, float amp)
        {
            int rv = PenRenderVersion.LatestRv(pen.Pen);
            var st = new PenStroke
            {
                Pen = pen.Pen,
                Color = pen.Color,
                Size = size,
                Sens = pen.Sens,
                Opacity = pen.Opacity >= 0.999f ? (float?)null : pen.Opacity,
                PressureCurve = pen.PressureCurve,
                Rv = rv,
                Seed = rv > 0 ? PenRenderVersion.PreviewSeed : 0,
            };
            // An S-sweep: two gentle lobes, which is enough for a chisel nib to
            // show its angle and for a tapering nib to show both ends of its taper.
            float cy = h / 2;
            const int N = 160;
            for (int i = 0; i <= N; i++)
            {
                float t = i / (float)N;
                float x = pad + t * (w - pad * 2);
                float y = cy + (float)Math.Sin(t * Math.PI * 2) * amp;
                // 0.06 at both ends, full in the middle: a taper the eye can read.
                float p = 0.06f + 0.94f * (float)Math.Sin(t * Math.PI);
                st.Points.Add(new StrokePoint(x, y, p));
            }
            return st;
        }

        // Edge: the clear strip the mark must never touch, so a fat pen still
        // reads as a stroke ON a checkerboard rather than as a fill OF one.
        const float Edge = 5f;
        // The widest the mark may be DRAWN. The rest of the band is the sweep,
        // and a sweep with no room left is a straight bar - the very thing the
        // fixed layout produced - so the mark keeps under half the band.
        float band = Math.Max(24f, h - Edge * 2);
        float capW = band * 0.42f;

        // Pass 1: the probe exists only to be measured. Its own geometry barely
        // matters - SegmentWidth reads pressure and DIRECTION, and both are the
        // same shape in the final lay-out.
        float size = pen.Size;
        var probe = Lay(size, 34f, h * 0.22f);
        float width = Math.Max(0.5f, _surface.MaxStrokeWidth(probe));
        if (width > capW) { size *= capW / width; width = capW; }

        // Pass 2: amplitude and padding are what is LEFT once the width is
        // known. Amplitude never exceeds the old 0.22 h lobe, so a fine pen
        // draws exactly the sweep it always did; padding opens up for a fat one
        // so the taper at each end is not clipped by the strip's own edges.
        float amp = Math.Min(h * 0.22f, Math.Max(0f, (band - width) / 2f));
        float pad = Math.Clamp(width / 2f + Edge, 18f, w * 0.30f);
        var stroke = Lay(size, pad, amp);

        // A chisel or broad-edge nib takes its width from DIRECTION, so moving
        // the amplitude moves the width too. One correction pass settles it -
        // measuring the thing that will actually be drawn rather than the probe.
        float real = Math.Max(0.5f, _surface.MaxStrokeWidth(stroke));
        if (real > capW)
        {
            stroke.Size = size * (capW / real);
            width = capW;
            amp = Math.Min(h * 0.22f, Math.Max(0f, (band - width) / 2f));
            pad = Math.Clamp(width / 2f + Edge, 18f, w * 0.30f);
            var relaid = Lay(stroke.Size, pad, amp);
            stroke = relaid;
            real = Math.Max(0.5f, _surface.MaxStrokeWidth(stroke));
        }

        if (GeometryProbe.On)
            GeometryProbe.Write("BRUSHPREVIEW",
                $"pen={pen.Pen} penSize={pen.Size:F2} drawnSize={stroke.Size:F2} " +
                $"width={real:F2} cap={capW:F2} amp={amp:F2} pad={pad:F2} " +
                $"band={2 * amp + real:F2} strip={h:F0}x{w:F0}");

        return stroke;
    }

    // =======================================================================
    // The brushes (§4 item 4; grouped by PenGroups, 75)
    // =======================================================================
    /// <summary>Display names, using localized strings for the new pens and
    /// established labels for the classic brushes.</summary>
    private static string NameOf(PenType t) => t switch
    {
        PenType.Standard => "Pen",
        PenType.FeltTip => "Felt Tip",
        PenType.Watercolor => "Watercolour",
        PenType.Charcoal => Helpers.Loc.T("Pen.Charcoal"),
        PenType.Airbrush => Helpers.Loc.T("Pen.Airbrush"),
        PenType.Marker1 => Helpers.Loc.T("Pen.Marker1"),
        PenType.Marker2 => Helpers.Loc.T("Pen.Marker2"),
        PenType.Marker3 => Helpers.Loc.T("Pen.Marker3"),
        >= PenType.SpeedPen and <= PenType.Halftone => Helpers.Loc.T("Pen." + t),
        _ => t.ToString(),
    };

    /// <summary>What sets a pen apart, for those whose name does not say it.</summary>
    private static string? HintOf(PenType t) => t switch
    {
        PenType.SpeedPen => "Wide when you go slowly, thin when you go fast.",
        PenType.FlowPen => "Thin when you go slowly, wide when you go fast.",
        PenType.DipPen => "Ends in a point and swells when you press.",
        PenType.Dotted => "A line of round dots.",
        PenType.Dashed => "A line of dashes.",
        PenType.Hatch => "Uncovers slanted lines that stay in step across strokes.",
        PenType.Halftone => "Uncovers a dot pattern that stays in step across strokes.",
        PenType.Pencil1 => "A mechanical pencil: one thin width, darker when you press.",
        PenType.Pencil2 => "A softer mechanical pencil with more of the paper in it.",
        PenType.GraphiteStick => "The side of a graphite stick, for broad shading.",
        PenType.Spatter => "Drops of very different sizes.",
        _ => null
    };

    private FrameworkElement BrushCell(PenType type)
    {
        var pen = ActivePen();
        // Aimed at a slot, the rule under a cell means "this is what the SLOT
        // holds" — the live tool is beside the point and testing ToolTag here
        // would light the wrong cell.
        bool on = _target != null ? pen?.Pen == type : _h.ToolTag() == "Pen" && pen?.Pen == type;
        var mark = MarkFor(type, on ? Ink : PageTheme.WithAlpha(Ink, 0xC8));
        var cell = Cell(mark, NameOf(type), on, () => ChooseBrush(type), fill: true);
        if (pen?.Pen == type) _currentCell = cell;
        ToolTipService.SetToolTip(cell, _target is { } t
            ? (on ? $"{NameOf(type)} — what {t.Label} holds now."
                  : HintOf(type) is { } what ? $"{what} Put it in {t.Label}."
                  : $"Put the {NameOf(type).ToLowerInvariant()} in {t.Label}.")
            : on ? $"{NameOf(type)} — the brush the sample above is drawn with."
                 : HintOf(type) ?? $"Draw with the {NameOf(type).ToLowerInvariant()}.");
        return cell;
    }

    /// <summary>The 40 DIP silhouette §4 asks for — and it is the REAL mark, a
    /// short stroke of that brush rendered by the page's own renderer, not an
    /// authored path that could describe a brush the engine does not draw. Falls
    /// back to <see cref="Icons.PenStroke"/> if the device is unavailable.</summary>
    private FrameworkElement MarkFor(PenType type, Color ink)
    {
        var penQuality = PenRenderVersion.ParseQuality(_h.Library().PenQuality);
        if (penQuality != _lastPenQuality)
        {
            _lastPenQuality = penQuality;
            _marks.Clear();
        }
        float dpi = MarkDpi();
        string key = $"{type}:{ColorUtil.ToHex(ink)}:{dpi:0}";
        if (!_marks.TryGetValue(key, out var img))
        {
            img = RenderMark(type, ink, dpi)!;
            if (img != null) _marks[key] = img;
        }
        if (img == null) return Icons.Mark(Icons.PenStroke(type), ink, CellMark);
        return new Image
        {
            Source = img,
            Width = CellMark,
            Height = CellMark,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
        };
    }

    /// <summary>The first cells are built before this window is attached to the screen, when it has no scale of its
    /// own to give. The page's is asked then: a mark made at 100% and stretched to 200% has steps in it, and a thin
    /// Ballpoint looks broken into pieces.</summary>
    private float MarkDpi()
    {
        try { return (float)(96 * ((_previewHost.XamlRoot ?? _surface.XamlRoot)?.RasterizationScale ?? 1.0)); }
        catch { return 96f; }
    }

    private ImageSource? RenderMark(PenType type, Color ink, float dpi)
    {
        try
        {
            const float box = (float)CellMark;
            var dev = CanvasDevice.GetSharedDevice();
            var src = new CanvasImageSource(dev, box, box, dpi);
            using (var ds = src.CreateDrawingSession(Colors.Transparent))
            {
                // Lower-left to upper-right, the same diagonal Icons' authored
                // silhouettes use, so a cell that falls back looks the same.
                int rv = PenRenderVersion.LatestRv(type);
                var s = new PenStroke
                {
                    Pen = type,
                    Color = ColorUtil.ToHex(ink),
                    // the broad ones a little larger, or their texture would not show in 40 DIP
                    Size = type switch
                    {
                        PenType.Hatch or PenType.Halftone or PenType.DryBrush => 6f,
                        PenType.GraphiteStick => 5.5f,
                        PenType.Chalk or PenType.OilPastel => 4.6f,
                        PenType.Spatter => 4.4f,
                        PenType.Dashed => 2.2f,
                        PenType.Dotted => 3f,
                        _ => 3.4f
                    },
                    Sens = 1f,
                    Rv = rv,
                    Seed = rv > 0 ? PenRenderVersion.PreviewSeed : 0,
                };
                const int N = 48;
                for (int i = 0; i <= N; i++)
                {
                    float t = i / (float)N;
                    s.Points.Add(new StrokePoint(
                        5 + t * (box - 10),
                        box - 6 - t * (box - 12),
                        0.15f + 0.85f * (float)Math.Sin(t * Math.PI)));
                }
                _surface.RenderStrokeTo(ds, dev, s);
            }
            return src;
        }
        catch { return null; }
    }

    /// <summary>§4: "Selecting a brush must actually select it."
    ///
    /// <para>Preferring a pen the reader already keeps of that type matters:
    /// tapping Fountain should land on THEIR fountain pen — its colour, its size,
    /// its pressure curve — and not on a fresh default that throws all three
    /// away. Only when the library has no pen of that type at all is one added,
    /// inheriting the current pen's colour and size, which is what makes this
    /// panel a LIBRARY rather than a mode switch. It is added once: the next tap
    /// finds it.</para></summary>
    private void ChooseBrush(PenType type)
    {
        var lib = _h.Library();
        var active = ActivePen();
        var pen = (active?.Pen == type ? active : null)
                  ?? lib.Pens.FirstOrDefault(p => p.Pen == type);

        if (pen == null)
        {
            pen = new PenPreset
            {
                Name = NameOf(type),
                Pen = type,
                Color = active?.Color ?? "#141413",
                Size = PenGroups.FirstSize(type, active?.Size ?? 3.5f),
                Opacity = active?.Opacity ?? 1f,
                Sens = active?.Sens ?? 1f,
            };
            lib.Pens.Add(pen);
            _h.Status($"{NameOf(type)} added to your pens.");
        }

        // 11.24 item 1: aimed at a slot, the pick goes to THE SLOT. Both the
        // type and the resolved preset go out, because a dial sector stores a
        // preset id while a pen-row cell IS a preset and only wants retyping.
        if (_target is { } t)
        {
            _building = true;
            try { t.Pick(type, pen); _h.Save(); }
            finally { _building = false; }
            _h.Status($"{NameOf(type)} \u2192 {t.Label}.");
            EndTarget();
            return;
        }

        _building = true;
        try { _h.ApplyPreset(pen); _h.Save(); }
        finally { _building = false; }
        _win.RefreshContent(preserveScroll: true);
        DrawPreview();
    }

    // =======================================================================
    // Tools (§4 item 5)
    // =======================================================================
    /// <summary>The reference's tool row is <c>Selection · Nudge · Slice · Hard
    /// Mask</c>, three of which are Concepts' eraser behaviours. Quill has those
    /// same behaviours as <see cref="EraserStyle"/> plus a fourth (Soft Mask),
    /// so the row is a near-exact match on Quill's own terms rather than a
    /// transcription of Concepts'.</summary>
    private sealed record ToolDef(string Label, string Tag, EraserStyle? Style, string Glyph, bool Stroked, string Tip);

    private static readonly ToolDef[] ToolCells =
    {
        // 17.10. The old Selection tool, renamed: the lasso is now one of the
        // mouse tool's two ways of selecting rather than a mode beside it, and
        // the screen-bottom menu is where the rest of its options live. The tag
        // moves to "Mouse" with it - a slot in an older library.json still says
        // "Select", and InkSurface.SetTool folds that spelling into this one.
        new("Mouse", "Mouse", null, Icons.Mouse, false,
            "Click a stroke to select it, or draw a lasso around several."),
        new("Text", "Text", null, Icons.Text, false,
            "Place a text box and type into it."),
        new("Add space", "FreeSpace", null, Icons.FreeSpace, false,
            "Drag to push everything below apart and open room on the page."),
        new("Hard Mask", "Eraser", EraserStyle.HardMask, Icons.Eraser, false,
            "The eraser, removing everything under it outright."),
        new("Soft Mask", "Eraser", EraserStyle.SoftMask, SoftMaskGeometry, true,
            "The eraser, fading coverage by distance from the centre."),
        new("Slice", "Eraser", EraserStyle.Slice, SliceGeometry, true,
            "Cuts a stroke in two where you cross it, without thinning it."),
        new("Nudge", "Eraser", EraserStyle.Nudge, NudgeGeometry, true,
            "Pushes ink out of the way instead of deleting it."),
        // 11.4 item 28, 11.4 item 29 and 10.8. These three are why this row is
        // reachable from a right-click at all: a dial sector or a pen-row cell
        // can now hold them, which is what "becomes a selectable tool" means.
        new("Eyedropper", "Eyedropper", null, Icons.Eyedropper, false,
            "Tap the page to take the colour under the pointer as your ink."),
        new("Ruler", "Ruler", null, Icons.Ruler, false,
            "A straightedge to draw along. Twist with two fingers to tilt it, or click the angle bubble to type an exact one."),
        new("Mix", "Mix", null, Icons.Mix, false,
            "Tap a colour on the page to mix it into your ink. Tap bare paper and the ink thins instead, like adding water."),
        // 17.11's two, added here for the same reason as those three: this row is
        // what makes a tool assignable to a dial sector or a pen-row cell, so it
        // is where "alongside the others" actually happens.
        new("Pan", "Pan", null, Icons.Pan, false,
            "Drag anywhere to move the page under the view."),
        new("Rotate", "Rotate", null, Icons.Rotate, false,
            "Drag around the selection to turn it, or tap it to turn a quarter."),
    };

    private FrameworkElement ToolCell(ToolDef t)
    {
        var lib = _h.Library();
        // Aimed at a slot there is no "current" tool cell to light: a slot holds
        // one id and the panel is not told which of the seven it is.
        bool on = _target == null && _h.ToolTag() == t.Tag &&
                  (t.Style == null || lib.LastEraserStyle == t.Style.Value);
        var mark = Icons.Mark(t.Glyph, on ? Ink : PageTheme.WithAlpha(Ink, 0xC8),
                              CellMark, stroked: t.Stroked, thickness: 1.9);
        var cell = Cell(mark, t.Label, on, () =>
        {
            if (_target is { PickTool: { } put } tgt)
            {
                _building = true;
                try { put(t.Tag, t.Style); _h.Save(); }
                finally { _building = false; }
                _h.Status($"{t.Label} \u2192 {tgt.Label}.");
                EndTarget();
                return;
            }
            if (t.Style is EraserStyle st)
            {
                lib.LastEraserStyle = st;
                _h.SetEraserStyle?.Invoke(st);
            }
            _building = true;
            try { _h.SelectTool(t.Tag); _h.Save(); }
            finally { _building = false; }
            _win.RefreshContent(preserveScroll: true);
            DrawPreview();
        });
        ToolTipService.SetToolTip(cell, _target is { } g ? $"Put {t.Label} in {g.Label}." : t.Tip);
        return cell;
    }

    // =======================================================================
    // Subscribed (§4 item 6)
    // =======================================================================
    /// <summary>§4's pack rows. Concepts sells brush packs here; Quill has no
    /// pack format, no store account and no network client, so rather than a
    /// grid of packs that could never be installed the band states what IS
    /// installed and what a real pen library would still need. The one row that
    /// carries a check is the one that is genuinely there.</summary>
    private sealed record PackDef(string Name, string Desc, bool Installed);

    private static readonly PackDef[] Packs =
    {
        new("Quill Basics",
            "The brush engines above, built into the app and always available.", true),
        new("Pressure & Tilt",
            "Per-pen pressure curves and stabiliser, edited from the dial or the pen editor.", true),
        new("After Concepts, Krita and Fresco",
            "Speed Pen, Dip Pen, Chalk, Hatch and ten more, made in Quill's own engine after a study of those apps. They are in the groups above. The apps' own brush files cannot be installed.", true),
    };

    private FrameworkElement PackRow(PackDef p)
    {
        var row = new Grid { Padding = new Thickness(Pad, 12, Pad, 12), Background = B(Colors.Transparent) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = p.Name,
            FontSize = T(PackNameSize),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = B(Ink),
            TextWrapping = TextWrapping.Wrap,
        });
        text.Children.Add(new TextBlock
        {
            Text = p.Desc,
            FontSize = T(PackDescSize),
            Foreground = B(Muted),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = T(PackDescSize) * 1.4,
            Margin = new Thickness(0, 3, 12, 0),
        });
        row.Children.Add(text);

        if (p.Installed)
        {
            var check = Icons.Mark(CheckGeometry, Ink, 20, stroked: true, thickness: 2.2);
            check.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(check, 1);
            row.Children.Add(check);
            ToolTipService.SetToolTip(row, "Installed.");
        }
        else ToolTipService.SetToolTip(row, "Not installed.");

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, p.Name);
        return row;
    }

    // =======================================================================
    // Building blocks
    // =======================================================================
    /// <summary>The pen the panel is ABOUT: the slot's own pen while the library
    /// is aimed at one, otherwise the live selection. Every cell's highlight and
    /// the whole preview strip read this, so aiming the library re-points the
    /// panel wholesale rather than in a handful of places that could drift.</summary>
    private PenPreset? ActivePen()
    {
        if (_target?.Current?.Invoke() is { } slot) return slot;
        var id = _h.ActivePreset();
        var lib = _h.Library();
        if (_target != null) return id == null ? null : lib.Pens.FirstOrDefault(p => p.Id == id);
        return (id == null ? null : lib.Pens.FirstOrDefault(p => p.Id == id)) ?? lib.Pens.FirstOrDefault();
    }

    /// <summary>§4 items 3 and 6: a 30 DIP bold band on SurfaceAlt. SurfaceAlt
    /// carries the PAGE's hue, which is right here — the band is the one place §4
    /// asks for a tinted plate rather than the panel's neutral fill.</summary>
    private FrameworkElement Band(string title) => new Border
    {
        Background = B(BandFill),
        Padding = new Thickness(Pad, 10, Pad, 10),
        MinHeight = BandH,
        Child = new TextBlock
        {
            Text = title,
            FontSize = T(BandSize),
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = B(Ink),
        },
    };

    /// <summary>§4 item 4's group heading: 16 DIP semibold.</summary>
    private FrameworkElement Group(string title) => new TextBlock
    {
        Text = title,
        FontSize = T(GroupSize),
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = B(Ink),
        Margin = new Thickness(Pad, 18, Pad, 8),
    };

    private static StackPanel Strip() => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = CellGap,
        Padding = new Thickness(Pad, 0, Pad, 0),
    };

    private static FrameworkElement Inset(UIElement content) => new Border { Child = content };

    /// <summary>One cell: the silhouette over its name. §4 gives no selected
    /// state for a cell, so it takes the pen row's (§2): a 2 DIP OnSurface rule
    /// under the mark, which reads without tinting the mark itself.</summary>
    /// <param name="fill">True in the grid, which gives every cell its width; a strip's cells are all 74 DIP.</param>
    private FrameworkElement Cell(FrameworkElement mark, string name, bool selected, Action tap, bool fill = false)
    {
        mark.HorizontalAlignment = HorizontalAlignment.Center;

        var stack = new StackPanel
        {
            Width = fill ? double.NaN : CellW,
            Background = B(Colors.Transparent),
        };
        stack.Children.Add(mark);
        stack.Children.Add(new Border
        {
            Height = 2,
            Width = CellW - 16,
            CornerRadius = new CornerRadius(1),
            // The rule occupies its height either way, so selecting a cell does
            // not shuffle every name in the row down by 2 DIP.
            Background = B(selected ? Ink : Colors.Transparent),
            Margin = new Thickness(0, 6, 0, 5),
        });
        stack.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = T(CellNameSize),
            FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = B(selected ? Ink : Muted),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        // A bare Button: keyboard focus, an invoke pattern and an accessible name,
        // and it cannot be fired by a sideways drag because the strip's scroller
        // takes the pointer capture before any Click is raised.
        var cell = StripScroll.Bare(stack, name, tap);
        if (fill) cell.HorizontalAlignment = HorizontalAlignment.Stretch;
        return cell;
    }

    private static FrameworkElement Hairline() => new Border { Height = 1, Background = B(Line) };

    private static FrameworkElement Spacer(double h) => new Border { Height = h };

    // =======================================================================
    // 11.3 item 25 - the COLORS tab
    //
    // Current Color and its swatch, the read-only COPIC / HEX / R,G,B / H,S,B
    // fields each under a gradient underline, My Palettes, and the seven
    // Dynamic Palettes.
    // =======================================================================

    private const double SwatchD = 64;      // the Current Color swatch
    private const double ChipD = 30;        // one cell of a palette strip
    private const double ChipGap = 6;
    private const double FieldGap = 14;

    /// <summary>The colour the tab is ABOUT: the active pen's ink. Read live
    /// rather than cached, so the dial, the pen row and this tab cannot disagree
    /// about what is selected - the same rule the Brushes tab already follows.</summary>
    private Color CurrentColor()
    {
        try
        {
            var pen = ActivePen();
            if (pen != null) return ColorUtil.Parse(pen.Color);
        }
        catch { }
        return PageTheme.OnSurface;
    }

    /// <summary>Apply a colour to what the user is drawing with, and record it.
    /// Routed through the host's own ApplyPreset - the SAME call the dial and the
    /// pen row use - so nothing here is a second way of setting a colour.</summary>
    private void ApplyColor(Color c)
    {
        var pen = ActivePen();
        if (pen == null) { _h.Status("Pick a pen first - there is nothing to colour."); return; }
        string hex = ColorUtil.ToHex(c);
        pen.Color = hex;
        var lib = _h.Library();
        // Recency is an ORDER and frequency is a COUNT: "Most Used" cannot be
        // read off RecentColors, so the tally is kept alongside it.
        lib.RecentColors.Remove(hex);
        lib.RecentColors.Insert(0, hex);
        if (lib.RecentColors.Count > 16) lib.RecentColors.RemoveAt(16);
        lib.ColorUses.TryGetValue(hex, out int n);
        lib.ColorUses[hex] = n + 1;
        try { _h.ApplyPreset(pen); } catch { }
        _h.Save();
        Rebuild(preserveScroll: true);
    }

    private FrameworkElement BuildColors()
    {
        var root = new StackPanel { Background = B(PanelFill) };
        var c = CurrentColor();

        root.Children.Add(Spacer(14));
        root.Children.Add(Group("Current Color"));
        root.Children.Add(BuildCurrentRow(c));
        root.Children.Add(BuildReadouts(c));
        root.Children.Add(Hint("You can drag the color preview to any of your custom palettes below."));

        root.Children.Add(Band("My Palettes"));
        root.Children.Add(BuildMyPalettes());
        root.Children.Add(Hint("Make palettes of up to 8 colors by dragging colors from anywhere - " +
                               "even other apps. To mix between colors, just tap-hold-drag the " +
                               "palette on canvas."));

        root.Children.Add(Band("Dynamic Palettes"));
        root.Children.Add(BuildDynamicPalettes(c));
        root.Children.Add(Spacer(24));
        return root;
    }

    /// <summary>The swatch. A ring in Outline rather than a shadow, so it reads
    /// on a panel whose fill now carries the ground's hue (13-13.2) and can sit
    /// anywhere from cream to dark navy.</summary>
    private FrameworkElement BuildCurrentRow(Color c)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Margin = new Thickness(Pad, 0, Pad, 4),
        };

        var swatch = new Border
        {
            Width = SwatchD,
            Height = SwatchD,
            CornerRadius = new CornerRadius(SwatchD / 2),
            Background = B(c),
            BorderBrush = B(Line),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatch, "Current color");
        row.Children.Add(swatch);

        var name = CopicPalette.Nearest(c.R, c.G, c.B);
        row.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(name.Family) ? ColorUtil.ToHex(c) : name.Family,
            FontSize = T(GroupSize),
            Foreground = B(Ink),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        return row;
    }

    /// <summary>The four read-only fields. Each is a label, its value, and a
    /// GRADIENT UNDERLINE running from black to the colour to white through the
    /// axis that field names - so the underline says what the number means
    /// rather than being decoration.</summary>
    private FrameworkElement BuildReadouts(Color c)
    {
        var (h, sat, l) = ColorWheel.ToHsl(c);
        var copic = CopicPalette.Nearest(c.R, c.G, c.B);

        var grid = new Grid { Margin = new Thickness(Pad, 16, Pad, 4) };
        for (int i = 0; i < 4; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cells = new (string Label, string Value, Color From, Color To)[]
        {
            ("COPIC", copic.Code, Color.FromArgb(255, copic.R, copic.G, copic.B), c),
            ("HEX", ColorUtil.ToHex(c), Colors.Black, c),
            ("R/G/B", $"{c.R} {c.G} {c.B}", Color.FromArgb(255, c.R, 0, 0), Color.FromArgb(255, 0, 0, c.B)),
            ("H/S/B", $"{Math.Round(h)} {Math.Round(sat * 100)} {Math.Round(l * 100)}",
                      ColorWheel.FromHsl(h, 1, 0.5), c),
        };

        for (int i = 0; i < cells.Length; i++)
        {
            var (label, value, from, to) = cells[i];
            var box = new StackPanel { Margin = new Thickness(i == 0 ? 0 : FieldGap / 2, 0, FieldGap / 2, 0) };
            box.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = T(11),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = B(Muted),
            });
            box.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = T(13),
                Foreground = B(Ink),
                Margin = new Thickness(0, 2, 0, 5),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            box.Children.Add(new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                // A FRESH brush every build. WinUI caches GradientStop mutations
                // and will not repaint a brush whose stops were edited in place,
                // so the underline is replaced rather than adjusted - which is
                // also why nothing here is held on a field.
                Background = Underline(from, to),
            });
            Grid.SetColumn(box, i);
            grid.Children.Add(box);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, label + " " + value);
        }
        return grid;
    }

    /// <summary>A left-to-right gradient. Built fresh on every call - see the
    /// note at its only caller.</summary>
    private static Brush Underline(Color from, Color to)
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0.5),
            EndPoint = new Windows.Foundation.Point(1, 0.5),
        };
        g.GradientStops.Add(new GradientStop { Color = from, Offset = 0 });
        g.GradientStops.Add(new GradientStop { Color = to, Offset = 1 });
        return g;
    }

    private FrameworkElement Hint(string text) => new TextBlock
    {
        Text = text,
        FontSize = T(12),
        Foreground = B(Muted),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(Pad, 10, Pad, 16),
    };

    // ---- My Palettes ------------------------------------------------------
    private FrameworkElement BuildMyPalettes()
    {
        var lib = _h.Library();
        var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };

        var head = new Grid { Margin = new Thickness(Pad, 0, Pad, 8) };
        head.Children.Add(new TextBlock
        {
            Text = lib.Palettes.Count == 0 ? "No palettes yet." : $"{lib.Palettes.Count} palette(s)",
            FontSize = T(12),
            Foreground = B(Muted),
            VerticalAlignment = VerticalAlignment.Center,
        });
        head.Children.Add(Link("Add", "PaletteAdd",
            "Start a new palette from the current colour.", AddPalette));
        box.Children.Add(head);

        foreach (var p in lib.Palettes)
            box.Children.Add(PaletteRow(p));

        return box;
    }

    private void AddPalette()
    {
        var lib = _h.Library();
        var p = new ColorPalette { Name = $"My Palette {lib.Palettes.Count + 1}" };
        p.Add(ColorUtil.ToHex(CurrentColor()));
        lib.Palettes.Add(p);
        _h.Save();
        Rebuild(preserveScroll: true);
        _h.Status($"\u201c{p.Name}\u201d started with the current colour. Tap a + to add more.");
    }

    /// <summary>One named strip: eight cells, the filled ones showing a colour
    /// and the empty ones a <c>+</c> that takes the CURRENT colour. That is the
    /// keyboard- and pointer-reachable half of the reference's drag-and-drop -
    /// dragging from another application is a separate transfer-manager problem
    /// and is deliberately not faked here.</summary>
    private FrameworkElement PaletteRow(ColorPalette p)
    {
        var box = new StackPanel { Margin = new Thickness(Pad, 0, Pad, 16) };

        var head = new Grid();
        head.Children.Add(new TextBlock
        {
            Text = p.Name,
            FontSize = T(13),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = B(Ink),
            VerticalAlignment = VerticalAlignment.Center,
        });
        head.Children.Add(Link("Remove", "PaletteRemove:" + p.Id, $"Delete \u201c{p.Name}\u201d.", () =>
        {
            _h.Library().Palettes.Remove(p);
            _h.Save();
            Rebuild(preserveScroll: true);
        }));
        box.Children.Add(head);

        var strip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = ChipGap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        for (int i = 0; i < ColorPalette.MaxColors; i++)
        {
            if (i < p.Colors.Count)
            {
                var col = ColorUtil.Parse(p.Colors[i]);
                strip.Children.Add(Chip(col, p.Colors[i], () => ApplyColor(col)));
            }
            else
            {
                strip.Children.Add(PlusChip(() =>
                {
                    if (!p.Add(ColorUtil.ToHex(CurrentColor())))
                    {
                        _h.Status("That palette already holds eight colours.");
                        return;
                    }
                    _h.Save();
                    Rebuild(preserveScroll: true);
                }));
            }
        }
        box.Children.Add(strip);
        return box;
    }

    private FrameworkElement Chip(Color c, string name, Action tap)
    {
        var dot = new Border
        {
            Width = ChipD,
            Height = ChipD,
            CornerRadius = new CornerRadius(7),
            Background = B(c),
            BorderBrush = B(Line),
            BorderThickness = new Thickness(1),
        };
        return StripScroll.Bare(dot, name, tap);
    }

    /// <summary>An empty cell. The border is DASHED in the reference; a dashed
    /// Border is not a thing in WinUI, so the placeholder is a Rectangle with a
    /// StrokeDashArray inside a Grid with the mark over it.</summary>
    private FrameworkElement PlusChip(Action tap)
    {
        var host = new Grid { Width = ChipD, Height = ChipD };
        host.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            RadiusX = 7,
            RadiusY = 7,
            Stroke = B(Line),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 3, 3 },
            // Transparent, never null: a null fill is invisible to hit testing
            // and the cell would be a hole in the middle of its own button.
            Fill = B(Colors.Transparent),
        });
        var plus = Icons.Mark("M12 6 V18 M6 12 H18", Muted, 14, stroked: true, thickness: 1.6);
        plus.HorizontalAlignment = HorizontalAlignment.Center;
        plus.VerticalAlignment = VerticalAlignment.Center;
        plus.IsHitTestVisible = false;
        host.Children.Add(plus);
        return StripScroll.Bare(host, "Add the current colour", tap);
    }

    // ---- Dynamic Palettes -------------------------------------------------
    /// <summary>The seven of 11.3 item 25. Five are DERIVED from the current
    /// colour by rotating or ramping it in HSL; two are read out of the library's
    /// own history. All seven are computed on every build, because every one of
    /// them changes the moment the current colour does.</summary>
    private FrameworkElement BuildDynamicPalettes(Color c)
    {
        var lib = _h.Library();
        var (h, s0, l) = ColorWheel.ToHsl(c);

        Color Rot(double deg) => ColorWheel.FromHsl((h + deg) % 360.0, s0, l);

        var rows = new (string Name, IReadOnlyList<Color> Colors)[]
        {
            ("Analogous", new[] { Rot(-60), Rot(-30), c, Rot(30), Rot(60) }),
            ("Monochromatic", Ramp(h, s0, new[] { 0.15, 0.3, 0.45, 0.6, 0.75, 0.9 })),
            ("Complementary", new[] { c, Rot(180) }),
            ("Shades", Ramp(h, s0, new[] { 0.1, 0.22, 0.34, 0.46, 0.58, 0.7 })),
            ("Triads", new[] { c, Rot(120), Rot(240) }),
            ("Most Used Colors", MostUsed(lib)),
            ("Recently Used Colors", lib.RecentColors.Take(8).Select(ColorUtil.Parse).ToList()),
        };

        var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (name, cols) in rows)
        {
            var cell = new StackPanel { Margin = new Thickness(Pad, 0, Pad, 16) };
            cell.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = T(13),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = B(Ink),
            });
            if (cols.Count == 0)
            {
                cell.Children.Add(new TextBlock
                {
                    Text = "Nothing here yet.",
                    FontSize = T(12),
                    Foreground = B(Muted),
                    Margin = new Thickness(0, 4, 0, 0),
                });
            }
            else
            {
                var strip = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = ChipGap,
                    Margin = new Thickness(0, 6, 0, 0),
                };
                foreach (var col in cols)
                {
                    var cc = col;
                    strip.Children.Add(Chip(cc, ColorUtil.ToHex(cc), () => ApplyColor(cc)));
                }
                cell.Children.Add(strip);
            }
            box.Children.Add(cell);
        }
        return box;
    }

    private static IReadOnlyList<Color> Ramp(double h, double s, double[] ls)
    {
        var list = new List<Color>();
        foreach (double l in ls) list.Add(ColorWheel.FromHsl(h, s, l));
        return list;
    }

    private static IReadOnlyList<Color> MostUsed(Library lib)
    {
        var list = new List<Color>();
        foreach (var kv in lib.ColorUses.OrderByDescending(k => k.Value).Take(8))
        {
            try { list.Add(ColorUtil.Parse(kv.Key)); } catch { }
        }
        return list;
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    // =======================================================================
    // Authored vector marks — never a glyph font, never an emoji. 24 grid.
    // =======================================================================
    /// Soft mask: the eraser's disc with a feathered rim, drawn as the disc plus
    /// two widening arcs rather than as a blur the mark cannot carry.
    private const string SoftMaskGeometry =
        "M12 7.6 A4.4 4.4 0 1 1 11.99 7.6 Z " +
        "M12 3.9 A8.1 8.1 0 1 1 11.99 3.9 Z " +
        "M3.1 12 A8.9 8.9 0 0 1 12 3.1 M20.9 12 A8.9 8.9 0 0 1 12 20.9";

    /// Slice: the cut stroke with its crossing blade.
    private const string SliceGeometry = "M3.4 20.6 L20.6 3.4 M8.2 8.6 L15.4 15.8";

    /// Nudge: the four-way move cross.
    private const string NudgeGeometry =
        "M12 3 V21 M3 12 H21 M12 3 L9.3 5.7 M12 3 L14.7 5.7 M12 21 L9.3 18.3 M12 21 L14.7 18.3 " +
        "M3 12 L5.7 9.3 M3 12 L5.7 14.7 M21 12 L18.3 9.3 M21 12 L18.3 14.7";

    /// The installed check (§4 item 6), stroked because the mark IS two lines.
    private const string CheckGeometry = "M4 12.6 L9.4 18 L20 6.4";
}
