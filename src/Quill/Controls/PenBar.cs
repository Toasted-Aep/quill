using System.Numerics;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// The pen row — CONCEPTS-REF-2026-08-07 §2 and §76.6, the "Bar" palette. The alternative
/// tool surface to the radial dial, chosen in Settings ▸ Tool Setup ▸ Interface
/// and switched by <see cref="ToolSurfaceService"/>.
///
/// ── WHAT IT IS ───────────────────────────────────────────────────────────
/// A column of EIGHT cells, 51 DIP wide and 50 each, square-cornered, in the
/// page's own colour: the same eight slots the dial has (P3, 1 Nov: "only 8 tools
/// or pens"), so what is put in one is in the other. Each cell is the mark the pen
/// makes with its size beneath; a tool with no size stands alone in the middle.
/// The cell in use is a shade off the page, with a rule in the pen's colour down
/// its outer edge, as tall as the cell (P4).
///
/// Undo and redo stand BELOW the column, outside it, and are not there at all when
/// there is nothing to undo or redo (P3).
///
/// ── THE ATTACHED SETTINGS COLUMN ─────────────────────────────────────────
/// Size, opacity, smoothness and colour, in a column that touches the row on its
/// page side (P2, corrected 2 Nov): from the middle of the first cell to the
/// middle of the fifth. It has the same marks and the same colours as the dial's
/// centre disc and opens the same <see cref="ValuePopover"/>, so the two surfaces
/// cannot drift: change a number in one and the other reads it back identically.
///
/// ── WHY A CONTROL OF ITS OWN ─────────────────────────────────────────────
/// The old pen row was a horizontal Border in MainWindow.xaml with its own
/// colour button, its own collapse chip and its own dock logic. §2 describes a
/// different object in a different orientation with a different selection cue
/// and an attached panel the old one never had, so this is a rebuild rather
/// than a restyle.
/// </summary>
public sealed class PenBar
{
    // 76.6: measured on Concepts of 24 Dec 2026 at 200%, in DIP.
    private const double BarW = 51;
    private const double CellH = 50;
    private const double MarkMid = 17;          // the middle of a mark, from the top of its cell
    private const double LabelMid = 41;         // the middle of its size
    private const double LabelSize = 11;
    private const double MarkBox = 24;          // a tool's icon
    private const double RuleW = 2;             // P4: the rule of the cell in use
    private const double Corner = 4;            // P5: all but square
    private const double EdgeX = 11;            // from the edge of the window
    private const byte ActiveFill = 23;         // the cell in use: the ink over the page, out of 255

    // The attached column: four rows of a cell's height.
    private const double SetW = 44;
    private const double SetGlyph = 17;
    private const double SetGlyphMid = 14.5, SetValueMid = 35;
    private const double DotSize = 20;
    private const double CardGap = 12;          // from the column to the value card

    private const double SatSize = 24;          // undo and redo
    private const double SatMid = 17;           // their middle, from the foot of the row
    private const int TapMs = 450;
    private const double TapSlop = 8;

    private enum Prop { Size = 0, Opacity = 1, Smooth = 2 }

    /// <summary>Everything the bar needs from MainWindow, and from the dial, whose
    /// slots it shows.</summary>
    public sealed class Host
    {
        public required Func<Library> Library { get; init; }
        public required Func<Guid?> ActivePreset { get; init; }
        public required Func<string> ToolTag { get; init; }
        public required Action<PenPreset> ApplyPreset { get; init; }
        public required Func<bool> ReduceMotion { get; init; }
        public required Action Save { get; init; }
        /// <summary>The dial's eight slots, and what it knows of each.</summary>
        public required Func<string[]> Slots { get; init; }
        public required Func<string, bool> IsActive { get; init; }
        public required Func<string, bool> IsLive { get; init; }
        public required Func<string, string> NameOf { get; init; }
        /// <summary>Use a slot, and choose what is in it.</summary>
        public required Action<int> Press { get; init; }
        public required Action<int> Assign { get; init; }
    }

    /// <summary>Commands that occupy a cell alongside the pens and the tool
    /// kinds. Reference 9.7 makes dictation and recording selectable tools, and
    /// they have to be reachable from BOTH surfaces - so the bar draws them from the same
    /// list the dial does rather than declaring a second one.</summary>
    public IReadOnlyList<ToolWheel.ExtraCommand> ExtraCommands
    {
        get => _extras;
        set { _extras = value ?? Array.Empty<ToolWheel.ExtraCommand>(); if (_on) Refresh(); }
    }
    private IReadOnlyList<ToolWheel.ExtraCommand> _extras = Array.Empty<ToolWheel.ExtraCommand>();

    private ToolWheel.ExtraCommand? Extra(string id)
    {
        if (!id.StartsWith("cmd:", StringComparison.Ordinal)) return null;
        var key = id[4..];
        foreach (var x in _extras) if (string.Equals(x.Id, key, StringComparison.Ordinal)) return x;
        return null;
    }

    /// <summary>The COPIC wheel, wired exactly as the dial's is.</summary>
    public Action<Point, Color, Action<Color>, Action?>? ColourPickerHook { get; set; }

    /// <summary>The top-bar element keys the bar has taken over, so a tool that
    /// lives here is not also offered on the bar above.</summary>
    public event Action<IReadOnlySet<string>>? OwnedKeysChanged;

    private readonly Grid _hostGrid;
    private readonly InkSurface _surface;
    private readonly Host _h;

    private readonly Grid _layer;
    private readonly StackPanel _cells = new();
    // Eight cells are 400 DIP; in a window too low for them they scroll.
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollMode = ScrollMode.Auto,
    };
    private readonly Border _bar;
    private readonly StackPanel _setRows = new() { Spacing = 0 };
    private readonly Border _settings;
    // 9.1: undo AND redo, side by side below the panel. The dark capture shows
    // the pair; only undo was here.
    private readonly Canvas _undoArt = new(), _redoArt = new();
    private readonly Border _undoHit, _redoHit;
    private readonly ValuePopover _popover = new();
    private readonly DialPenPreview.Cache<WriteableBitmap> _penPreviewCache = new();
    private PenQualityLevel _lastPenQuality = PenQualityLevel.Normal;

    private bool _on;
    private HashSet<string> _taken = new(StringComparer.Ordinal);
    private string[] _ids = Array.Empty<string>();
    private Color _paintedPage;                 // the page the card was last painted for

    private bool _want;
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal);

    /// <summary>Headroom the dock leaves at the top, in DIPs. The floating
    /// chrome bar sits above the tool surface, and without this the bar's first
    /// cell and its attached settings panel are drawn UNDER it - the chrome has
    /// the higher z-index, so it wins. ChromeBars pushes its measured height
    /// here exactly as it does for the dial.</summary>
    public double TopInset
    {
        get => _topInset;
        set
        {
            if (Math.Abs(_topInset - value) < 0.5) return;
            _topInset = value;
            if (_on) Place();
        }
    }
    private double _topInset;

    /// <summary>A host predicate that vetoes the bar. Same contract as
    /// <see cref="ToolWheel.IsBlocked"/> — the notebook gallery and the floating
    /// Notebooks window (V3 K.1, K.6) apply to BOTH surfaces, and a fix that
    /// only covered the dial would simply move the defect.</summary>
    public Func<bool>? IsBlocked { get; set; }

    public static PenBar Attach(Grid host, InkSurface surface, Host h) => new(host, surface, h);

    private PenBar(Grid host, InkSurface surface, Host h)
    {
        _hostGrid = host; _surface = surface; _h = h;

        _cells.Orientation = Orientation.Vertical;
        _scroll.Content = _cells;
        _bar = new Border
        {
            Child = _scroll,
            Width = BarW,
            CornerRadius = new CornerRadius(Corner),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_bar, "Tool bar");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_bar, "PenBar");

        _settings = new Border
        {
            Child = _setRows,
            Width = SetW,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_settings, "PenBarSettings");

        // §2: undo floats BELOW the panel, outside it — a bare mark, no cell.
        _undoHit = Satellite(_undoArt, () => _surface.Undo());
        _redoHit = Satellite(_redoArt, () => _surface.Redo());

        _layer = new Grid { Visibility = Visibility.Collapsed };
        Canvas.SetZIndex(_layer, 60);
        _layer.Children.Add(_bar);
        _layer.Children.Add(_settings);
        _layer.Children.Add(_undoHit);
        _layer.Children.Add(_redoHit);
        _popover.ValueChanged += Refresh;
        _popover.Closed += Refresh;
        _popover.Ground = () => Page;
        _layer.Children.Add(_popover.Element);
        _hostGrid.Children.Add(_layer);

        _hostGrid.SizeChanged += (_, _) => { if (_on) Place(); };
        PageTheme.Changed += () => { if (_on) Refresh(); };
        _surface.UndoManager.Changed += Refresh;
        ToolSurfaceService.Changed += _ => Apply();
        // 16.3: the pen row greys with the dial, so it listens to the same state.
        SelectionState.Changed += Refresh;

        _hostGrid.Loaded += (_, _) => { HookRootPress(); Place(); };
        if (_hostGrid.IsLoaded) { HookRootPress(); Place(); }
    }

    /// <summary>A press anywhere outside the value card and the row it belongs to closes the
    /// card, as on the dial (11.22 item 3).</summary>
    private void HookRootPress()
    {
        if (_hostGrid.XamlRoot?.Content is not UIElement root || ReferenceEquals(root, _rootHooked)) return;
        _rootHooked = root;
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!_popover.IsOpen) return;
            bool Inside(FrameworkElement el)
            {
                var p = e.GetCurrentPoint(el).Position;
                return p.X >= 0 && p.Y >= 0 && p.X <= el.ActualWidth && p.Y <= el.ActualHeight;
            }
            try { if (Inside((FrameworkElement)_popover.Element) || Inside(_settings)) return; } catch { }
            _popover.Close();       // deliberately not Handled
        }), true);
    }
    private UIElement? _rootHooked;

    /// <summary>One bare satellite - no cell, no background, same treatment as
    /// the dial's (1.6). Pointer events rather than a Button so a press cannot
    /// reach InkSurface and start a stroke behind the bar.</summary>
    private Border Satellite(Canvas art, Action run)
    {
        art.Width = art.Height = SatSize;
        art.IsHitTestVisible = false;
        var hit = new Border
        {
            Child = art,
            Background = new SolidColorBrush(Colors.Transparent),
            Padding = new Thickness(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        hit.PointerPressed += (_, e) => e.Handled = true;
        hit.PointerReleased += (_, e) => { e.Handled = true; if (_on) { run(); Refresh(); } };
        return hit;
    }

    // ===================================================================
    // Visibility - identical contract to the dial's, and for the same reason
    // ===================================================================
    public void SetVisible(bool on) { _want = on; Apply(); }

    public void Block(string reason, bool on)
    {
        if (on ? !_blocks.Add(reason) : !_blocks.Remove(reason)) return;
        Apply();
    }

    /// <summary>17.17: this bar is one of TWO implementations of the Bar surface,
    /// and <see cref="ToolSurfaceService.LegacyBar"/> says which one is current.
    /// Consulted here rather than only at MainWindow's call site for the same
    /// reason the surface itself is: <see cref="Apply"/> runs from four vetoes
    /// and two events that MainWindow does not see, and a bar that only learned
    /// the answer through <c>_want</c> would come back up behind the old row the
    /// next time one of them fired.</summary>
    private bool Wanted =>
        _want
        && ToolSurfaceService.Current == ToolSurface.Bar
        && !ToolSurfaceService.LegacyBar
        && _blocks.Count == 0
        && !(IsBlocked?.Invoke() ?? false);

    public void Apply()
    {
        bool on = Wanted;
        if (_on == on) { if (on) { Place(); Refresh(); } return; }
        _on = on;
        if (!on) { Shut(); return; }
        _layer.Visibility = Visibility.Visible;
        _taken = new HashSet<string>(StringComparer.Ordinal) { " " };
        Place();
        Refresh();
        Slide();
    }

    private void Shut()
    {
        _popover.Close();
        _taken = new HashSet<string>(StringComparer.Ordinal);
        OwnedKeysChanged?.Invoke(_taken);
        _layer.Visibility = Visibility.Collapsed;
        Announce();
    }

    /// <summary>The same last line of defence the dial has: every painting entry
    /// point re-consults the vetoes, so no future caller can put the bar over
    /// the gallery by adding one more SetVisible(true).</summary>
    private bool Enforce()
    {
        if (!_on) return false;
        if (Wanted) return true;
        _on = false;
        Shut();
        return false;
    }

    private void Slide()
    {
        _bar.Opacity = 1;
        if (_h.ReduceMotion()) return;
        try
        {
            var sb = new Storyboard();
            var anim = new DoubleAnimation
            {
                From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(140)),
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(anim, _layer);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);
            sb.Begin();
        }
        catch { }
    }

    // ===================================================================
    // Placement
    // ===================================================================
    private void Place()
    {
        if (!Enforce()) return;
        double w = _hostGrid.ActualWidth, h = _hostGrid.ActualHeight;
        if (w <= 0 || h <= 0) return;

        bool right = OnRight;
        double top = _topInset + EdgeX;
        // Room for undo below the row, and never taller than what is left.
        double room = Math.Max(CellH, h - top - EdgeX - SatMid * 2);
        double barH = Math.Min(CellH * ToolWheel.Slots + 2, room);
        _bar.Height = barH;

        double x = right ? Math.Max(EdgeX, w - BarW - EdgeX) : EdgeX;
        _bar.Margin = new Thickness(x, top, 0, 0);

        // P2: it touches the row, on the side of the page, from the middle of the first
        // cell to the middle of the fifth.
        double sx = right ? x - SetW : x + BarW;
        _settings.Margin = new Thickness(sx, top + CellH / 2, 0, 0);
        _settings.Height = Math.Min(CellH * 4, Math.Max(CellH, barH - CellH / 2));
        _settings.CornerRadius = right ? new CornerRadius(Corner, 0, 0, Corner) : new CornerRadius(0, Corner, Corner, 0);

        // Undo under the row, redo beside it under the column.
        double y = top + barH + SatMid - SatSize / 2 - 4;
        double under = x + BarW / 2, beside = sx + SetW / 2;
        _undoHit.Margin = new Thickness((right ? beside : under) - SatSize / 2 - 4, y, 0, 0);
        _redoHit.Margin = new Thickness((right ? under : beside) - SatSize / 2 - 4, y, 0, 0);

        PlacePopover();
        Announce();
    }

    /// <summary>Raised when the row has come, gone, moved or changed its height.</summary>
    public event Action? BoundsChanged;
    private Rect? _announced;
    private void Announce()
    {
        var now = Bounds;
        if (now == _announced) return;
        _announced = now;
        BoundsChanged?.Invoke();
    }

    public bool OnRight => string.Equals(_h.Library().PenDock, "Right", StringComparison.OrdinalIgnoreCase);

    /// <summary>The value card opens beside the attached column, level with its top, clear
    /// of both, so it never covers the row it is describing.</summary>
    private void PlacePopover()
    {
        if (!_popover.IsOpen) return;
        double sx = _settings.Margin.Left;
        double x = OnRight ? sx - CardGap - ValuePopover.W : sx + SetW + CardGap;
        _popover.Place(new Point(x, _settings.Margin.Top), _hostGrid.ActualWidth, _hostGrid.ActualHeight);
    }

    // ===================================================================
    // Paint
    // ===================================================================
    /// <summary>The page the row stands on. Its colours come from there and from nothing in the
    /// shell, as the dial's do (60.18).</summary>
    private Color Page
    {
        get { try { return PagePlate.Ground(_surface.Page); } catch { return PageTheme.PageGround; } }
    }

    public void Refresh()
    {
        if (!Enforce()) return;
        var lib = _h.Library();
        var penQuality = PenRenderVersion.ParseQuality(lib.PenQuality);
        if (penQuality != _lastPenQuality)
        {
            _lastPenQuality = penQuality;
            _penPreviewCache.Clear();
        }

        var look = DialRing.Ring(Page);
        _bar.Background = new SolidColorBrush(look.Face);
        _bar.BorderBrush = new SolidColorBrush(look.Edge);
        _settings.Background = new SolidColorBrush(look.Hub);

        // ---- the eight cells -------------------------------------------
        _ids = _h.Slots();
        _cells.Children.Clear();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < _ids.Length; i++)
        {
            _cells.Children.Add(BuildCell(i, _ids[i], _h.IsActive(_ids[i]), look));
            if (TopBarKey(_ids[i]) is { } key) taken.Add(key);
        }
        if (!taken.SetEquals(_taken)) { _taken = taken; OwnedKeysChanged?.Invoke(_taken); }

        // ---- the attached column ---------------------------------------
        var ap = ToolPen();
        bool eraser = _h.ToolTag() == "Eraser";
        _setRows.Children.Clear();
        // 16.9: with a stroke selected these report THAT STROKE's values. The
        // `ap!` derefs below are only reached when there is no subject, and
        // Enabled() already guarantees a pen in that case.
        //
        // 17.14: A DISABLED READOUT SHOWS NOTHING, NOT A DASH - here as well as
        // in the dial, because this row and that disc are the same three controls
        // on two surfaces and a dash surviving on one of them is the disagreement
        // 16.3 spent a whole section removing. The predicate is asked ONCE per
        // property and the answer carries both the text and the row's own state,
        // so there is still exactly one of it; the live reading sits behind that
        // answer rather than beside it, which is also what keeps the `ap!` derefs
        // from being evaluated when there is no pen to read.
        void SetRow(Prop p, string glyph, bool stroked, Func<string> live)
        {
            bool en = Enabled(p);
            _setRows.Children.Add(SettingRow(p, glyph, stroked, en ? live() : "", en, look));
        }
        SetRow(Prop.Size, Icons.Size, false, () => SubjectRead(Prop.Size)
            ?? (eraser ? (lib.EraserSize <= 0 ? Loc.T("Wheel.Auto") : $"{lib.EraserSize:0} px") : $"{ap!.Size:0.#} px"));
        SetRow(Prop.Opacity, Icons.Opacity, false,
               () => SubjectRead(Prop.Opacity) ?? $"{ap!.Opacity * 100:0}%");
        SetRow(Prop.Smooth, Icons.Smoothness, true,
               () => SubjectRead(Prop.Smooth) ?? $"{ap!.Stabiliser * 100:0}%");
        _setRows.Children.Add(ColourRow(look));

        // ---- undo and redo ---------------------------------------------
        PaintSatellite(_undoHit, _undoArt, false, _surface.UndoManager.CanUndo, look.GlyphInk);
        PaintSatellite(_redoHit, _redoArt, true, _surface.UndoManager.CanRedo, look.GlyphInk);

        if (_paintedPage != look.Face) { _paintedPage = look.Face; _popover.Repaint(); }
        _popover.Sync();
        Place();
    }

    /// <summary>P3, 1 Nov: undo or redo is completely invisible when there is nothing to undo or redo.</summary>
    private static void PaintSatellite(Border hit, Canvas host, bool mirror, bool live, Color ink)
    {
        host.Children.Clear();
        hit.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        if (live) host.Children.Add(Icons.Mark(Icons.UndoBent, ink, SatSize, stroked: true, mirror: mirror));
    }

    /// <summary>One cell: the mark, its size beneath, and when it is the one in use a shade
    /// off the page with the pen's colour down the outer edge.</summary>
    private FrameworkElement BuildCell(int slot, string id, bool active, DialRing.RingLook look)
    {
        var pen = PenOf(id);
        bool empty = id.Length == 0, live = _h.IsLive(id);
        var seat = active ? PageTheme.Over(PageTheme.WithAlpha(look.Ink, ActiveFill), look.Face) : look.Face;
        const double inner = BarW - 2;

        var body = new Canvas { Width = inner, Height = CellH };
        void Put(FrameworkElement? el, double size, double mid)
        {
            if (el == null) return;
            Canvas.SetLeft(el, (inner - size) / 2);
            Canvas.SetTop(el, mid - size / 2);
            body.Children.Add(el);
        }

        if (pen != null)
        {
            Put(PenMark(pen, seat), DialPenPreview.Box, MarkMid);
            var size = new TextBlock
            {
                Text = ToolWheel.SizeLabel(pen.Size),
                Width = inner,
                TextAlignment = TextAlignment.Center,
                FontSize = LabelSize,
                LineHeight = 16,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(look.Ink),
            };
            Canvas.SetTop(size, LabelMid - 8);
            body.Children.Add(size);
        }
        else if (empty)
            Put(Icons.Mark(Icons.Plus, look.GlyphInk, MarkBox * 0.62, stroked: true, thickness: 2.2), MarkBox * 0.62, CellH / 2);
        else if (Extra(id) is { } cmd)
            Put(Icons.Mark(cmd.Icon, look.GlyphInk, MarkBox, stroked: cmd.Stroked, thickness: 2), MarkBox, CellH / 2);
        else if (id.StartsWith("tool:", StringComparison.Ordinal))
            Put(Icons.Mark(Icons.Tool(id[5..]), look.GlyphInk, MarkBox), MarkBox, CellH / 2);
        else
            Put(Icons.Mark(Icons.Mouse, look.GlyphInk, MarkBox), MarkBox, CellH / 2);
        body.Opacity = DialRing.MarkOpacity(empty, live, look.PlusOpacity);

        var stack = new Grid { Height = CellH, Background = new SolidColorBrush(seat) };   // hit-testable
        stack.Children.Add(body);
        // P4: only the pen in use shows its colour, from the cell above to the cell below.
        if (active && pen != null)
            stack.Children.Add(new Rectangle
            {
                Width = RuleW,
                Fill = new SolidColorBrush(InkOf(pen)),
                HorizontalAlignment = OnRight ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            });
        ToolTipService.SetToolTip(stack, _h.NameOf(id));
        Tap(stack, () => Commit(slot), () => _h.Assign(slot), () => _h.Assign(slot));
        return stack;
    }

    /// <summary>One row of the attached column: the dial's own mark and value, and a tap that
    /// opens the same card the dial opens. The row whose card is open is a shade darker.</summary>
    private FrameworkElement SettingRow(Prop p, string glyph, bool stroked, string value,
                                        bool enabled, DialRing.RingLook look)
    {
        var body = new Canvas { Width = SetW, Height = CellH };
        var mark = Icons.Mark(glyph, look.HubInk, SetGlyph, stroked: stroked, thickness: 2.4);
        Canvas.SetLeft(mark, (SetW - SetGlyph) / 2);
        // 17.14: "centre the glyph in its button" when there is no value under it.
        Canvas.SetTop(mark, (value.Length > 0 ? SetGlyphMid : CellH / 2) - SetGlyph / 2);
        body.Children.Add(mark);
        if (value.Length > 0)
        {
            var text = new TextBlock
            {
                Text = value,
                Width = SetW,
                TextAlignment = TextAlignment.Center,
                FontSize = LabelSize,
                LineHeight = 16,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(look.HubInk),
            };
            Canvas.SetTop(text, SetValueMid - 8);
            body.Children.Add(text);
        }
        body.Opacity = enabled ? 1 : 0.35;
        bool open = enabled && _popover.IsOpen && _popover.OpenProperty == p.ToString();
        var row = new Grid { Height = CellH, Background = new SolidColorBrush(open ? look.HubHover : Colors.Transparent) };
        row.Children.Add(body);
        ToolTipService.SetToolTip(row, Loc.T(p switch
        {
            Prop.Size => "Wheel.Set.Size",
            Prop.Opacity => "Wheel.Set.Opacity",
            _ => "Wheel.Set.Smoothness",
        }));
        if (enabled) Tap(row, () => OpenPopover(p), null);
        return row;
    }

    private FrameworkElement ColourRow(DialRing.RingLook look)
    {
        // 16.3, the pen row's half: WHITE and unusable when the subject cannot be
        // recoloured. Not muted, not dimmed - white is the one fill that cannot
        // be read as a colour the subject carries.
        bool dead = ColourInert;
        var sel = SelectionState.Current;
        var fill = dead ? Colors.White
                 : sel is { Any: true, CanRecolour: true, Ink: { } c } ? c
                 : ActiveColour();
        bool lost = DialRing.Vanishes(look.Hub, fill);
        var dot = new Ellipse
        {
            Width = DotSize, Height = DotSize,
            Fill = new SolidColorBrush(fill),
            Stroke = new SolidColorBrush(PageTheme.WithAlpha(look.HubInk, 90)),
            StrokeThickness = lost ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new Grid { Height = CellH, Background = new SolidColorBrush(Colors.Transparent) };
        row.Children.Add(dot);
        // Not merely dimmed: the tap is never wired at all, so there is no path
        // by which the picker opens on a subject that cannot take a colour.
        if (!dead) Tap(row, ShowColourPicker, null);
        return row;
    }

    /// <summary>Tap and press-hold on one element. Pointer events rather than a
    /// Button so a press cannot reach InkSurface and start a stroke behind the
    /// bar — the same reason the dial routes everything through its shield.</summary>
    private static void Tap(UIElement el, Action tap, Action? hold, Action? rightTap = null)
    {
        Point at = default;
        bool armed = false;
        // Press and hold answers while the pointer is still down, as it does on the dial.
        var wait = hold == null ? null : new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TapMs) };
        if (wait != null) wait.Tick += (_, _) =>
        {
            wait.Stop();
            if (!armed) return;
            armed = false;
            hold!();
        };
        el.PointerMoved += (s, e) =>
        {
            if (!armed || wait == null) return;
            var p = e.GetCurrentPoint((UIElement)s).Position;
            if (Math.Abs(p.X - at.X) + Math.Abs(p.Y - at.Y) > TapSlop) wait.Stop();
        };
        // Set when THIS gesture has already run the secondary action, so the
        // RightTapped below cannot run it a second time for the same press.
        bool secondaryFired = false;
        el.PointerPressed += (s, e) =>
        {
            var pt = e.GetCurrentPoint((UIElement)s);
            at = pt.Position;
            armed = true;
            wait?.Stop();
            wait?.Start();
            e.Handled = true;

            // 11.25: THE RIGHT BUTTON IS READ OFF THE PRESS, not left to
            // RightTapped. Marking PointerPressed handled - which this must do,
            // or the press reaches InkSurface and starts a stroke behind the
            // bar - suppresses the RightTapped WinUI would otherwise derive
            // from the same sequence, so the handler at the bottom of this
            // method has never once run for a mouse. Measured: press-and-hold
            // opened the colour picker, right-click did nothing at all.
            if (pt.Properties.IsRightButtonPressed && rightTap != null)
            {
                armed = false;
                wait?.Stop();
                secondaryFired = true;
                rightTap();
            }
        };
        el.PointerReleased += (s, e) =>
        {
            e.Handled = true;
            wait?.Stop();
            bool fired = secondaryFired;
            secondaryFired = false;
            if (fired) return;
            if (!armed) return;
            armed = false;
            var p = e.GetCurrentPoint((UIElement)s).Position;
            double dx = p.X - at.X, dy = p.Y - at.Y;
            if (Math.Sqrt(dx * dx + dy * dy) > TapSlop) return;
            tap();
        };
        el.PointerCanceled += (_, _) => { armed = false; wait?.Stop(); };
        el.PointerCaptureLost += (_, _) => { armed = false; wait?.Stop(); };
        el.PointerExited += (_, _) => wait?.Stop();
        // Holding a cell and right-clicking it both open the Brushes library aimed at that
        // slot, as on the dial (1 Nov: holding a slot opens the tools panel).
        //
        // This path survives for the input that DOES deliver RightTapped - a pen
        // barrel button, a touch press-and-hold - which the PointerPressed read
        // above cannot see. The latch stops both firing for one gesture.
        var secondary = rightTap ?? hold;
        if (secondary != null && el is FrameworkElement fe)
            fe.RightTapped += (_, e) =>
            {
                e.Handled = true;
                if (secondaryFired) { secondaryFired = false; return; }
                secondary();
            };
    }

    // ===================================================================
    // Contents
    // ===================================================================

    private PenPreset? PenOf(string id)
    {
        if (!id.StartsWith("pen:", StringComparison.Ordinal)) return null;
        return Guid.TryParse(id.AsSpan(4), out var g)
            ? _h.Library().Pens.FirstOrDefault(x => x.Id == g) : null;
    }

    private string? TopBarKey(string id)
    {
        if (id.StartsWith("pen:", StringComparison.Ordinal)) return "ToolPen";
        if (Extra(id) is { } cmd) return cmd.TopBarKey;
        if (!id.StartsWith("tool:", StringComparison.Ordinal)) return null;
        return id[5..] switch
        {
            "Text" => "ToolText",
            // 17.10 renamed the Select tool to Mouse. Both spellings map here:
            // a cell stored by an older build still says "tool:Select", and
            // InkSurface.SetTool folds the one into the other.
            "Select" or "Mouse" => "ToolSelect",
            "FreeSpace" => "ToolSpace",
            _ => null,
        };
    }

    private static Color InkOf(PenPreset pen)
    {
        try { var c = ColorUtil.Parse(pen.Color); c.A = 255; return c; }
        catch { return Colors.Gray; }
    }

    /// <summary>The mark the pen makes, in its own colour, with the dial's faint edge when that
    /// colour all but matches what it stands on (60.18). The hand-drawn silhouette stands in for a
    /// pen that cannot be drawn offscreen.</summary>
    private FrameworkElement? PenMark(PenPreset pen, Color seat)
    {
        try
        {
            var ink = InkOf(pen);
            var edge = DialRing.PreviewEdge(seat, ink);
            double rs = _hostGrid.XamlRoot?.RasterizationScale ?? 1.0;
            int px = Math.Clamp((int)Math.Round(DialPenPreview.Box * rs), 16, 128);
            var bmp = _penPreviewCache.Get(DialPenPreview.KeyOf(pen, ink, false, px, edge), () => BakePenMark(pen, ink, px, edge));
            if (bmp != null)
                return new Image { Width = DialPenPreview.Box, Height = DialPenPreview.Box, Source = bmp, Stretch = Stretch.Fill };
            return Icons.Mark(Icons.PenStroke(pen.Pen), ink, DialPenPreview.Box);
        }
        catch { return null; }
    }

    private WriteableBitmap? BakePenMark(PenPreset pen, Color ink, int px, Color edge)
    {
        try
        {
            var stroke = DialPenPreview.Build(pen, ink, _surface.MaxStrokeWidth);
            var dev = CanvasDevice.GetSharedDevice();
            using var rt = new CanvasRenderTarget(dev, px, px, 96f);
            using (var ds = rt.CreateDrawingSession())
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale((float)(px / DialPenPreview.Box));
                _surface.RenderStrokeTo(ds, rt, stroke, default, veil: false);
            }
            var bytes = rt.GetPixelBytes();
            DialPenPreview.Finish(bytes, px, pen.Opacity, edge);
            var bmp = new WriteableBitmap(px, px);
            using (var st = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bmp.PixelBuffer))
                st.Write(bytes, 0, bytes.Length);
            bmp.Invalidate();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>Use a slot. A value card belongs to the tool that was live when it opened, so it
    /// closes rather than point at another.</summary>
    private void Commit(int slot)
    {
        _popover.Close();
        _h.Press(slot);
        Refresh();
    }

    /// <summary>The cell of a slot, for a menu to open beside.</summary>
    public FrameworkElement? Cell(int slot) =>
        _on && slot >= 0 && slot < _cells.Children.Count ? _cells.Children[slot] as FrameworkElement : null;

    // ===================================================================
    // The three properties - identical maths to the dial's, so the two
    // surfaces read the same numbers back
    // ===================================================================
    private PenPreset? ActivePen()
    {
        var id = _h.ActivePreset();
        return id == null ? null : _h.Library().Pens.FirstOrDefault(x => x.Id == id);
    }

    private PenPreset? ToolPen() => _h.ToolTag() == "Pen" ? ActivePen() : null;

    private Color ActiveColour() =>
        _h.ToolTag() == "Pen" && ActivePen() is { } p ? ColorUtil.Parse(p.Color)
        // 25.5, the same answer the dial gives - the two surfaces ask one object.
        : _h.ToolTag() == "Text" ? _surface.TextColourNow
        : PageTheme.Surface;

    /// <summary>CONCEPTS-REF 16.3, the same sentence the dial answers: a subject
    /// that LACKS a property greys that property's control - never "something is
    /// selected". With nothing selected the question falls back to the active
    /// tool, which is the same rule about a different subject.</summary>
    private bool Enabled(Prop p)
    {
        if (SelectionState.Current is { Any: true } sel)
            return p switch
            {
                Prop.Size => sel.HasPenSize,
                Prop.Opacity => sel.HasOpacity,
                _ => sel.HasStability,
            };
        var ap = ToolPen();
        return p == Prop.Size ? ap != null || _h.ToolTag() == "Eraser" : ap != null;
    }

    /// <summary>16.3: the colour circle goes WHITE and unusable "in the dial AND
    /// IN THE PEN ROW" for a subject that cannot be recoloured. Both surfaces ask
    /// the same question of the same object, so they cannot disagree.</summary>
    private static bool ColourInert => SelectionState.Current is { Any: true, CanRecolour: false };

    /// <summary>A selection's own value for a property, or null. Mirrors the
    /// dial's SubjectValue so the two readouts cannot drift.</summary>
    private static string? SubjectRead(Prop p)
    {
        var s = SelectionState.Current;
        if (!s.Any) return null;
        return p switch
        {
            Prop.Size => s.Size is { } v ? $"{v:0.#} px" : "—",
            Prop.Opacity => s.Opacity is { } v ? $"{v * 100:0}%" : "—",
            _ => s.Stability is { } v ? $"{v * 100:0}%" : "—",
        };
    }

    private static double Norm01(double v, double lo, double hi) => Math.Clamp((v - lo) / (hi - lo), 0, 1);

    private double Value(Prop p)
    {
        // 16.9: a scrub on a selection starts from the SELECTION's value, or the
        // first nudge jumps it to the active pen's.
        var sub = SelectionState.Current;
        if (sub.Any)
            switch (p)
            {
                case Prop.Size when sub.Size is { } v: return Norm01(v, 1, 24);
                case Prop.Opacity when sub.Opacity is { } v: return Math.Clamp(v, 0, 1);
                case Prop.Smooth when sub.Stability is { } v: return Math.Clamp(v, 0, 1);
            }
        var lib = _h.Library();
        var ap = ToolPen();
        bool eraser = _h.ToolTag() == "Eraser";
        return p switch
        {
            Prop.Size => eraser ? Norm01(lib.EraserSize, 0, 80) : ap == null ? 0 : Norm01(ap.Size, 1, 24),
            Prop.Opacity => ap == null ? 0 : Math.Clamp(ap.Opacity, 0, 1),
            _ => ap?.Stabiliser ?? 0,
        };
    }

    private void ApplySetting(Prop p, double t)
    {
        if (!Enabled(p)) return;
        // 16.9: "editing them edits the selection." Same redirection the dial
        // makes, from the same object, so the two surfaces cannot disagree about
        // where a scrub lands.
        if (SelectionState.Current is { Any: true } sel)
        {
            switch (p)
            {
                case Prop.Size when sel.SetSize != null:
                    sel.SetSize((float)Math.Round(1 + t * 23, 1)); Refresh(); return;
                case Prop.Opacity when sel.SetOpacity != null:
                    sel.SetOpacity((float)Math.Round(Math.Max(0.05, t), 2)); Refresh(); return;
                case Prop.Smooth when sel.SetStability != null:
                    sel.SetStability((float)Math.Round(t, 2)); Refresh(); return;
            }
            return;     // never silently redirect the edit to the active pen
        }
        var lib = _h.Library();
        var ap = ToolPen();
        switch (p)
        {
            case Prop.Size when _h.ToolTag() == "Eraser":
                lib.EraserSize = Math.Round(t * 80);
                _surface.EraserSize = lib.EraserSize;
                break;
            case Prop.Size when ap != null:
                ap.Size = (float)Math.Round(1 + t * 23, 1);
                _surface.PenSize = ap.Size;
                break;
            case Prop.Opacity when ap != null:
                ap.Opacity = (float)Math.Round(Math.Max(0.05, t), 2);
                _surface.PenOpacity = ap.Opacity;
                break;
            case Prop.Smooth when ap != null:
                ap.Stabiliser = (float)Math.Round(t, 2);
                _surface.PenStabiliser = ap.Stabiliser;
                break;
            default: return;
        }
        _h.Save();
        Refresh();
    }

    private void OpenPopover(Prop p)
    {
        bool eraser = _h.ToolTag() == "Eraser";
        var spec = p switch
        {
            Prop.Size => new ValuePopover.Spec
            {
                Name = Loc.T("Wheel.Set.Size"),
                Glyph = Icons.Size,
                Get = () => Value(Prop.Size),
                Set = t => ApplySetting(Prop.Size, t),
                Format = t => eraser ? $"{t * 80:0} px" : $"{1 + t * 23:0.#} px",
                Presets = eraser
                    ? new[] { 0.10, 0.25, 0.50, 1.00 }
                    : new[] { Norm01(1, 1, 24), Norm01(3, 1, 24), Norm01(8, 1, 24), Norm01(16, 1, 24) },
                Step = 1.0 / 46,
            },
            Prop.Opacity => Percent(Loc.T("Wheel.Set.Opacity"), Prop.Opacity),
            _ => Percent(Loc.T("Wheel.Set.Smoothness"), Prop.Smooth),
        };
        if (_popover.IsOpen && _popover.OpenProperty == p.ToString()) { _popover.Close(); return; }   // a second tap puts it away
        _popover.Open(spec, p.ToString(), new Point(0, 0), _hostGrid.ActualWidth, _hostGrid.ActualHeight);
        Refresh();

        ValuePopover.Spec Percent(string name, Prop pr) => new()
        {
            Name = name,
            Glyph = pr == Prop.Opacity ? Icons.Opacity : Icons.Smoothness,
            GlyphStroked = pr == Prop.Smooth,
            Get = () => Value(pr),
            Set = t => ApplySetting(pr, t),
            Format = t => $"{t * 100:0}%",
            Presets = new[] { 0.0, 0.5, 0.7, 1.0 },
            Step = 0.05,
        };
    }

    private void ShowColourPicker()
    {
        if (ColourInert) return;                    // 16.3, the same belt and braces the dial has
        var ap = ActivePen() ?? _h.Library().Pens.FirstOrDefault();

        // 16.9, FINISHED HERE. The dial has routed the wheel at a recolourable
        // SELECTION since 16.9; this row never did, so the identical gesture on
        // the identical dot retyped the pen instead. 25 needs both entry points
        // to recolour text, and a text selection would have gone to the pen.
        var subject = SelectionState.Current;
        if (subject is { Any: true, CanRecolour: true, SetInk: not null })
        {
            var from = subject.Ink ?? (ap != null ? ColorUtil.Parse(ap.Color) : PageTheme.OnSurface);
            void ApplyToSelection(Color c) => subject.SetInk!(c);
            if (ColourPickerHook != null)
            {
                ColourPickerHook(SettingsCentre(), from, ApplyToSelection, Refresh);
                return;
            }
        }

        // 25.5: Text tool, nothing selected - the wheel is about the next box.
        if (_h.ToolTag() == "Text")
        {
            void ApplyToText(Color c) { _surface.SetTextColour(c); Refresh(); }
            if (ColourPickerHook != null)
            {
                ColourPickerHook(SettingsCentre(), _surface.TextColourNow, ApplyToText, Refresh);
                return;
            }
        }

        if (ap == null) return;
        var start = ColorUtil.Parse(ap.Color);
        void ApplyColour(Color c)
        {
            ap.Color = ColorUtil.ToHex(c);
            _h.ApplyPreset(ap);
            _h.Save();
        }
        if (ColourPickerHook != null) { ColourPickerHook(SettingsCentre(), start, ApplyColour, Refresh); return; }
        var picker = new ColorPicker { Color = start, IsAlphaEnabled = false, Width = 288 };
        picker.ColorChanged += (_, e) => ApplyColour(e.NewColor);
        new Flyout { Content = picker }.ShowAt(_settings);
    }

    /// <summary>V3 K.9: with the dial off, the COPIC ring is centred on the
    /// control that opened it — here, the settings panel's colour dot.</summary>
    private Point SettingsCentre() => RootPointOf(_settings);

    private Point RootPointOf(FrameworkElement el)
    {
        try
        {
            var t = el.TransformToVisual((UIElement?)_hostGrid.XamlRoot?.Content ?? _hostGrid);
            return t.TransformPoint(new Point(el.ActualWidth / 2, el.ActualHeight / 2));
        }
        catch { return new Point(_bar.Margin.Left + BarW / 2, _bar.Margin.Top + CellH / 2); }
    }

    /// <summary>The bar's bounds in host coordinates, for the shared panel
    /// overlap solver — row, attached column and undo together, since they move as one. Null
    /// while it is not up.</summary>
    public Rect? Bounds
    {
        get
        {
            if (!_on || double.IsNaN(_bar.Height)) return null;
            double x = Math.Min(_bar.Margin.Left, _settings.Margin.Left);
            double r = Math.Max(_bar.Margin.Left + BarW, _settings.Margin.Left + SetW);
            return new Rect(x, _bar.Margin.Top, r - x, _bar.Height + SatMid * 2);
        }
    }
}
