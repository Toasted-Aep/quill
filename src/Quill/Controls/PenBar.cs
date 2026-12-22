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
/// The pen row — CONCEPTS-REF-2026-08-07 §2, the "Bar" palette. The alternative
/// tool surface to the radial dial, chosen in Settings ▸ Tool Setup ▸ Interface
/// and switched by <see cref="ToolSurfaceService"/>.
///
/// ── WHAT IT IS ───────────────────────────────────────────────────────────
/// A VERTICAL rounded panel, radius 16, ~86 DIP wide, one ~86 DIP cell per
/// tool. Each cell is the tool's stroke silhouette (~34 DIP) with its size
/// label beneath. The reference marks the active cell in a way that is easy to
/// get wrong and worth stating plainly: it is a FULL-CELL-WIDTH 2 DIP RULE IN
/// OnSurface, DRAWN BETWEEN THE SILHOUETTE AND THE LABEL. No fill, no tint, no
/// selection halo. A tool with no size shows the silhouette alone.
///
/// Undo floats BELOW the panel, outside it, with the same bare treatment as the
/// dial's satellites (§1.6) — it is not a cell and has no background.
///
/// ── §2.1 THE ATTACHED SETTINGS POPOVER ───────────────────────────────────
/// A second, narrower panel docked to the right of the FIRST cell, one step
/// darker than the bar, stacking size / opacity / smoothness / colour. It uses
/// the same glyphs as the dial's inner disc and the same
/// <see cref="ValuePopover"/>, so the two surfaces cannot drift: change a
/// number in one and the other reads it back identically.
///
/// ── WHY A NEW CONTROL ────────────────────────────────────────────────────
/// The old pen row was a horizontal Border in MainWindow.xaml with its own
/// colour button, its own collapse chip and its own dock logic. §2 describes a
/// different object in a different orientation with a different selection cue
/// and an attached panel the old one never had, so this is a rebuild rather
/// than a restyle. It is code-built for the same reason the dial is: the cells
/// are data-driven from the library's pens, and there is no XAML that can be
/// authored once for a list whose length the user controls.
/// </summary>
public sealed class PenBar
{
    // §2: "Width ~86 DIP", "One cell per tool, ~86 DIP tall".
    // 9.1 re-measured these off the dark-theme capture: the section 2 figures
    // were about 1.5x life size.
    private const double BarW = 56;
    private const double CellH = 62;
    private const double MarkBox = 27;          // §2 "the stroke silhouette (~34 DIP)"
    private const double LabelSize = 10;        // §2 "the size label in 13 DIP beneath"
    private const double RuleH = 2;             // §2 the active cell's rule
    private const double Radius = 12;
    /// <summary>How far the ACTIVE cell's fill is carried from Surface toward
    /// OnSurface on a dark ground - 9.1's "filled, lighter cell". Named because
    /// TWO places need it and they must not drift: the fill itself, and the
    /// contrast test that decides whether the mark on that fill keeps the pen's
    /// own colour. See <see cref="SeatFor"/>.</summary>
    private const double ActiveFill = 0.16;

    // §2.1 the attached settings popover.
    private const double SetW = 62;
    private const double SetRadius = 10;
    private const double SetGlyph = 17;   // see ToolWheel.SetBox: marks are no longer stretched
    private const double DotSize = 22;          // §2.1 "the colour dot (filled, ~34 DIP)"

    private const double SatSize = 22;          // undo, same treatment as §1.6
    private const int TapMs = 450;
    private const double TapSlop = 8;

    private enum Prop { Size = 0, Opacity = 1, Smooth = 2 }

    /// <summary>Everything the bar needs from MainWindow. Deliberately the same
    /// shape as <see cref="ToolWheel.Host"/> so MainWindow builds one object and
    /// hands it to whichever surface is up.</summary>
    public sealed class Host
    {
        public required Func<Library> Library { get; init; }
        public required Func<Guid?> ActivePreset { get; init; }
        public required Func<string> ToolTag { get; init; }
        public required Action<PenPreset> ApplyPreset { get; init; }
        public required Action<string> SelectTool { get; init; }
        public required Func<bool> ReduceMotion { get; init; }
        public required Action Save { get; init; }
    }

    /// <summary>Commands that occupy a cell alongside the pens and the tool
    /// kinds. Reference 9.7 makes dictation and recording selectable tools, and
    /// they have to be reachable from BOTH surfaces - so the bar renders the same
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

    /// <summary>Reference 11.22 item 4: right-clicking a pen cell opens the
    /// Brushes library aimed at THAT pen, so a brush can be chosen for it. The
    /// bar is a LIST rather than a ring of slots, so its "slot" is the preset
    /// itself and the library retypes it in place.
    ///
    /// <para>Returning false falls back to the press-hold behaviour - the pen's
    /// own colour - which is also what press-and-hold still does, so the colour
    /// route the bar has always had is not taken away by this.</para></summary>
    public Func<PenPreset, bool>? BrushPickerHook { get; set; }

    /// <summary>The top-bar element keys the bar has taken over, so a tool that
    /// lives here is not also offered on the bar above.</summary>
    public event Action<IReadOnlySet<string>>? OwnedKeysChanged;

    private readonly Grid _hostGrid;
    private readonly InkSurface _surface;
    private readonly Host _h;

    private readonly Grid _layer;
    private readonly StackPanel _cells = new();
    // The bar is a LIST of the user's own pens plus the tool cells, so its
    // natural height is however many pens they have - twelve of them is 1032 DIP
    // and runs off the bottom of any window, taking undo with it. The cells
    // scroll inside a panel capped to the viewport instead.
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
    private readonly StackPanel _satellites = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 2,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly ValuePopover _popover = new();
    private readonly DialPenPreview.Cache<WriteableBitmap> _penPreviewCache = new();
    private PenQualityLevel _lastPenQuality = PenQualityLevel.Normal;

    private bool _on;
    private double _scale = 1;
    private HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly List<string> _ids = new();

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
            CornerRadius = new CornerRadius(Radius),   // §2 radius 16
            BorderThickness = new Thickness(1),        // §2 hairline Outline
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_bar, "Tool bar");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_bar, "PenBar");

        _settings = new Border
        {
            Child = _setRows,
            Width = SetW,
            CornerRadius = new CornerRadius(SetRadius),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_settings, "PenBarSettings");

        // §2: undo floats BELOW the panel, outside it — a bare mark, no cell.
        _undoHit = Satellite(_undoArt, () => _surface.Undo());
        _redoHit = Satellite(_redoArt, () => _surface.Redo());
        _satellites.Children.Add(_undoHit);
        _satellites.Children.Add(_redoHit);

        _layer = new Grid { Visibility = Visibility.Collapsed };
        Canvas.SetZIndex(_layer, 60);
        _layer.Children.Add(_bar);
        _layer.Children.Add(_settings);
        _layer.Children.Add(_satellites);
        _popover.ValueChanged += Refresh;
        _layer.Children.Add(_popover.Element);
        _hostGrid.Children.Add(_layer);

        _hostGrid.SizeChanged += (_, _) => { if (_on) Place(); };
        PageTheme.Changed += () => { if (_on) Refresh(); };
        _surface.UndoManager.Changed += Refresh;
        ToolSurfaceService.Changed += _ => Apply();
        // 16.3: the pen row greys with the dial, so it listens to the same state.
        SelectionState.Changed += Refresh;

        _hostGrid.Loaded += (_, _) => Place();
        if (_hostGrid.IsLoaded) Place();
    }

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
        _scale = _h.Library().TouchMode ? 1.1 : 1.0;

        bool right = string.Equals(_h.Library().PenDock, "Right", StringComparison.OrdinalIgnoreCase);
        const double pad = 14;
        double top = pad + _topInset;
        // Room for undo below the panel, and never taller than what is left.
        double room = Math.Max(CellH, h - top - pad - (SatSize + 20));
        _cells.Measure(new Size(BarW, double.PositiveInfinity));
        double barH = Math.Clamp(_cells.DesiredSize.Height, CellH, room);
        _bar.Height = barH;

        double x = right ? Math.Max(pad, w - BarW - pad) : pad;
        double y = Math.Clamp(top + (h - top - barH) / 2, top, Math.Max(top, h - barH - pad - (SatSize + 20)));
        _bar.Margin = new Thickness(x, y, 0, 0);

        // §2.1: docked to the RIGHT of the first cell. On a right-hand dock that
        // would run off the window, so it goes to the left instead.
        double sx = right ? x - SetW - 8 : x + BarW + 8;
        _settings.Margin = new Thickness(Math.Clamp(sx, 4, Math.Max(4, w - SetW - 4)), y, 0, 0);

        // Undo and redo, below the panel and outside it, centred as a pair on
        // the bar's own axis.
        double pairW = (SatSize + 8) * 2 + 2;
        _satellites.Margin = new Thickness(x + (BarW - pairW) / 2, y + barH + 6, 0, 0);

        PlacePopover();
    }

    /// <summary>The value popover opens beside the settings panel, clear of both
    /// panels, so it never covers the row it is describing.</summary>
    private void PlacePopover()
    {
        if (!_popover.IsOpen) return;
        bool right = string.Equals(_h.Library().PenDock, "Right", StringComparison.OrdinalIgnoreCase);
        double bx = _bar.Margin.Left, by = _bar.Margin.Top;
        double x = right ? bx - SetW - 12 - ValuePopover.W : bx + BarW + SetW + 16;
        _popover.Place(new Point(x, by + 8), _hostGrid.ActualWidth, _hostGrid.ActualHeight);
    }

    // ===================================================================
    // Paint
    // ===================================================================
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
        _scale = lib.TouchMode ? 1.1 : 1.0;

        var onSurface = PageTheme.OnSurface;
        var muted = PageTheme.OnSurfaceMuted;

        _bar.Background = new SolidColorBrush(PageTheme.Surface);
        _bar.BorderBrush = new SolidColorBrush(PageTheme.Outline);
        // §2.1: "shaded one step darker than the bar" - which is exactly what
        // SurfaceAlt is for, and it stays right on a blue or a kraft page where
        // a hard-coded darker grey would not.
        _settings.Background = new SolidColorBrush(PageTheme.SurfaceAlt);

        // ---- the cells -------------------------------------------------
        _ids.Clear();
        _ids.AddRange(ResolveTools());
        _cells.Children.Clear();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < _ids.Count; i++)
        {
            string id = _ids[i];
            _cells.Children.Add(BuildCell(id, IsActive(id), onSurface, muted));
            if (TopBarKey(id) is { } key) taken.Add(key);
        }
        if (!taken.SetEquals(_taken)) { _taken = taken; OwnedKeysChanged?.Invoke(_taken); }

        // ---- §2.1 the attached settings popover ------------------------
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
            _setRows.Children.Add(SettingRow(p, glyph, stroked, en ? live() : "",
                                             en, onSurface, muted));
        }
        SetRow(Prop.Size, Icons.Size, false, () => SubjectRead(Prop.Size)
            ?? (eraser ? (lib.EraserSize <= 0 ? Loc.T("Wheel.Auto") : $"{lib.EraserSize:0} px") : $"{ap!.Size:0.#} px"));
        SetRow(Prop.Opacity, Icons.Opacity, false,
               () => SubjectRead(Prop.Opacity) ?? $"{ap!.Opacity * 100:0}%");
        SetRow(Prop.Smooth, Icons.Smoothness, true,
               () => SubjectRead(Prop.Smooth) ?? $"{ap!.Stabiliser * 100:0}%");
        _setRows.Children.Add(ColourRow());

        // ---- undo and redo ---------------------------------------------
        PaintSatellite(_undoArt, false, _surface.UndoManager.CanUndo, onSurface);
        PaintSatellite(_redoArt, true, _surface.UndoManager.CanRedo, onSurface);

        _popover.Sync();
        Place();
    }

    private static void PaintSatellite(Canvas host, bool mirror, bool live, Color fg)
    {
        host.Children.Clear();
        // Available at full strength, unavailable at 30% - never hidden, so the
        // pair keeps its place (1.6).
        host.Children.Add(Icons.Mark(Icons.UndoRound,
            live ? fg : PageTheme.WithAlpha(fg, 77), SatSize, mirror: mirror));
    }

    /// <summary>One cell: silhouette, the active rule, then the size label.
    /// §2's selection cue in full — the rule is between the two, full cell
    /// width, 2 DIP, OnSurface, and the cell has no fill of its own at all.</summary>
    private FrameworkElement BuildCell(string id, bool active, Color onSurface, Color muted)
    {
        var pen = PenOf(id);
        // 9.1: the reference marks the active cell TWO different ways, and which
        // one it uses depends on the ground. On a light page it is the section 2
        // rule - full cell width, 2 DIP, OnSurface, between the silhouette and
        // the label, with no fill anywhere. On a dark page the dark capture shows
        // a FILLED, LIGHTER CELL with a short accent rule down its leading edge
        // instead: a hairline rule on a near-black panel has almost nothing to
        // separate itself from, so the fill does the work there. Both are
        // supported and the ground picks.
        bool filled = active && PageTheme.IsDark;
        bool ruled = active && !PageTheme.IsDark;

        var stack = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };

        var art = Art(id, pen, onSurface, SeatFor(filled));
        if (art != null)
        {
            art.HorizontalAlignment = HorizontalAlignment.Center;
            art.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(art);
        }

        // The rule occupies its height whether or not it is drawn, so selecting a
        // tool does not shuffle every cell below it by 2 DIP.
        stack.Children.Add(new Rectangle
        {
            Height = RuleH,
            Width = BarW - 10,
            Fill = new SolidColorBrush(ruled ? onSurface : Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 3),
        });

        // Section 2: "Tools without a size show the silhouette alone."
        if (pen != null)
            stack.Children.Add(new TextBlock
            {
                Text = pen.Size.ToString("0.#"),
                FontSize = LabelSize,
                FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = new SolidColorBrush(active ? onSurface : muted),
                HorizontalAlignment = HorizontalAlignment.Center,
            });

        var body = new Grid { Height = CellH };
        body.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(Radius - 4),
            Margin = new Thickness(3, 2, 3, 2),
            Background = new SolidColorBrush(filled ? SeatFor(true) : Colors.Transparent),
        });
        body.Children.Add(stack);
        if (filled)
            body.Children.Add(new Rectangle
            {
                Width = 3,
                Height = CellH * 0.46,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = new SolidColorBrush(PageTheme.Accent),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0),
            });

        var cell = new Border
        {
            Child = body,
            Height = CellH,
            Background = new SolidColorBrush(Colors.Transparent),   // hit-testable
            IsTapEnabled = true,
        };
        Tap(cell, () => Commit(id), () => ShowAssign(cell, id), () => PickBrushFor(cell, id));
        return cell;
    }

    private static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(255,
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    /// <summary>§2.1 row: the dial's own glyph, its value, and a tap that opens
    /// the §1.7 popover — the same control the dial opens.</summary>
    private FrameworkElement SettingRow(Prop p, string glyph, bool stroked, string value,
                                        bool enabled, Color onSurface, Color muted)
    {
        var col = enabled ? onSurface : muted;
        var stack = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        // A stroked mark scales its pen with the box, so the wave needs a heavier
        // authored weight now that the box is 17 rather than 24.
        var mark = Icons.Mark(glyph, col, SetGlyph, stroked: stroked, thickness: 2.7);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(mark);
        // 17.14: "centre the glyph in its button". An EMPTY TextBlock is not
        // nothing - it still takes a full 9 DIP line and the stack's 2 DIP of
        // spacing, and the mark would sit that much high in a row it is supposed
        // to be centred in. No value, no line.
        if (value.Length > 0)
            stack.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 9,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(col),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        var row = new Border
        {
            Child = stack,
            Padding = new Thickness(4, 6, 4, 6),
            Background = new SolidColorBrush(Colors.Transparent),
            IsTapEnabled = true,
            Opacity = enabled ? 1 : 0.55,
        };
        if (enabled) Tap(row, () => OpenPopover(p), null);
        return row;
    }

    private FrameworkElement ColourRow()
    {
        // 16.3, the pen row's half: WHITE and unusable when the subject cannot be
        // recoloured. Not muted, not dimmed - white is the one fill that cannot
        // be read as a colour the subject carries.
        bool dead = ColourInert;
        var sel = SelectionState.Current;
        var fill = dead ? Colors.White
                 : sel is { Any: true, CanRecolour: true, Ink: { } c } ? c
                 : ActiveColour();
        var dot = new Ellipse
        {
            Width = DotSize, Height = DotSize,
            Fill = new SolidColorBrush(fill),
            Stroke = new SolidColorBrush(PageTheme.Outline),
            StrokeThickness = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var row = new Border
        {
            Child = dot,
            Padding = new Thickness(4, 6, 4, 8),
            Background = new SolidColorBrush(Colors.Transparent),
            IsTapEnabled = true,
        };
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
        long down = 0;
        Point at = default;
        bool armed = false;
        // Set when THIS gesture has already run the secondary action, so the
        // RightTapped below cannot run it a second time for the same press.
        bool secondaryFired = false;
        el.PointerPressed += (s, e) =>
        {
            var pt = e.GetCurrentPoint((UIElement)s);
            down = Environment.TickCount64;
            at = pt.Position;
            armed = true;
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
                secondaryFired = true;
                rightTap();
            }
        };
        el.PointerReleased += (s, e) =>
        {
            e.Handled = true;
            bool fired = secondaryFired;
            secondaryFired = false;
            if (fired) return;
            if (!armed) return;
            armed = false;
            var p = e.GetCurrentPoint((UIElement)s).Position;
            double dx = p.X - at.X, dy = p.Y - at.Y;
            if (Math.Sqrt(dx * dx + dy * dy) > TapSlop) return;
            if (hold != null && Environment.TickCount64 - down >= TapMs) { hold(); return; }
            tap();
        };
        el.PointerCanceled += (_, _) => armed = false;
        el.PointerCaptureLost += (_, _) => armed = false;
        // 11.22 item 4 splits the two gestures that used to share one handler:
        // right-click goes to the Brushes library, press-and-hold keeps what it
        // always did. A cell that passes no rightTap behaves exactly as before.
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

    /// <summary>The bar's tools: every pen in the library, then the three
    /// tool-kind cells the reference shows without a size (eraser, selection,
    /// text). The dial's eight-slot assignment does not apply — the bar is a
    /// LIST and scrolls with the library rather than being a fixed ring.</summary>
    private IEnumerable<string> ResolveTools()
    {
        foreach (var p in _h.Library().Pens) yield return "pen:" + p.Id;
        yield return "tool:Eraser";
        yield return "tool:Select";
        yield return "tool:Text";
        // 11.4 items 28 and 29, and 10.8. The ruler in particular LEAVES the bar
        // it used to sit on as a switch and arrives here as a tool, so it is
        // picked and dropped the same way every other instrument is.
        yield return "tool:Eyedropper";
        yield return "tool:Ruler";
        yield return "tool:Mix";
        foreach (var x in _extras) yield return "cmd:" + x.Id;
    }

    private PenPreset? PenOf(string id)
    {
        if (!id.StartsWith("pen:", StringComparison.Ordinal)) return null;
        return Guid.TryParse(id.AsSpan(4), out var g)
            ? _h.Library().Pens.FirstOrDefault(x => x.Id == g) : null;
    }

    private bool IsActive(string id)
    {
        if (PenOf(id) is { } pen) return _h.ToolTag() == "Pen" && _h.ActivePreset() == pen.Id;
        if (Extra(id) is { } cmd) return cmd.IsActive?.Invoke() ?? false;
        if (id.StartsWith("tool:", StringComparison.Ordinal)) return _h.ToolTag() == id[5..];
        return false;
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

    /// <summary>What a cell's mark is actually standing on.
    ///
    /// <para>Almost always the bar's own fill: a cell has no background of its
    /// own. The exception is 9.1's active cell on a DARK ground, which is filled
    /// <see cref="ActiveFill"/> of the way from Surface to OnSurface because a
    /// hairline rule has nothing to separate itself from there.</para>
    ///
    /// <para>This exists because <see cref="Art"/> used to measure every mark
    /// against <c>PageTheme.Surface</c> flat, including the one mark that is not
    /// on it - section 0's fault in the form where the neighbouring surface is
    /// the one every OTHER cell does sit on. The filled cell has no token of its
    /// own on the light side, because it is not filled there at all, and that is
    /// exactly the shape of hole the contract warns about.</para></summary>
    private static Color SeatFor(bool filled) =>
        filled ? Mix(PageTheme.Surface, PageTheme.OnSurface, ActiveFill) : PageTheme.Surface;

    private FrameworkElement? Art(string id, PenPreset? pen, Color fg, Color seat)
    {
        try
        {
            if (pen != null)
            {
                // The same stroke silhouette the dial draws, in the pen's own
                // colour, falling back only when the contrast genuinely collapses
                // against THE CELL'S OWN SEAT - which is the bar's Surface fill
                // for every cell but the filled one.
                //
                // Measured (scratchpad/seat_mismatch.py): tested against Surface
                // flat, the filled cell let an ink through with as little as 11%
                // of the 0.14 separation this very line demands - on OLED black a
                // #505050 pen cleared the test against Surface at 1.73:1 and then
                // sat on its actual seat at 1.07:1. Darkprint measured 1.16:1, a
                // pinned dark ground 1.10:1. Passing the seat in closes the hole
                // rather than widening the threshold, so no mark that reads today
                // stops reading.
                var ink = ColorUtil.Parse(pen.Color);
                bool contrastFallback = Math.Abs(Lum(ink) - Lum(seat)) < 0.14;
                var paint = contrastFallback ? fg : ink;
                double rs = _hostGrid.XamlRoot?.RasterizationScale ?? 1.0;
                int px = Math.Clamp((int)Math.Round(MarkBox * rs), 16, 128);
                var key = DialPenPreview.KeyOf(pen, paint, contrastFallback, px);
                var bmp = _penPreviewCache.Get(key, () => BakePenMark(pen, paint, contrastFallback, px));
                if (bmp != null)
                {
                    return new Image
                    {
                        Width = MarkBox,
                        Height = MarkBox,
                        Source = bmp,
                        Stretch = Stretch.Uniform,
                    };
                }
                paint.A = (byte)Math.Clamp(255 * Math.Clamp(pen.Opacity, 0.2f, 1f), 60, 255);
                return Icons.Mark(Icons.PenStroke(pen.Pen), paint, MarkBox);
            }
            if (Extra(id) is { } cmd)
                return Icons.Mark(cmd.Icon, fg, MarkBox, stroked: cmd.Stroked, thickness: 2.2);
            return Icons.Mark(Icons.Tool(id[5..]), fg, MarkBox);
        }
        catch { return null; }
    }

    private WriteableBitmap? BakePenMark(PenPreset pen, Color ink, bool full, int px)
    {
        try
        {
            var stroke = DialPenPreview.Build(pen, ink, full, _surface.MaxStrokeWidth);
            var dev = CanvasDevice.GetSharedDevice();
            using var rt = new CanvasRenderTarget(dev, px, px, 96f);
            using (var ds = rt.CreateDrawingSession())
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale((float)(px / DialPenPreview.Box));
                _surface.RenderStrokeTo(ds, rt, stroke, default, veil: false);
            }
            var bytes = rt.GetPixelBytes();
            var bmp = new WriteableBitmap(px, px);
            using (var st = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bmp.PixelBuffer))
                st.Write(bytes, 0, bytes.Length);
            bmp.Invalidate();
            return bmp;
        }
        catch { return null; }
    }

    private static double Lum(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    private void Commit(string id)
    {
        if (PenOf(id) is { } pen) { _h.ApplyPreset(pen); return; }
        if (Extra(id) is { } cmd)
        {
            if (cmd.IsAvailable?.Invoke() == false) return;
            cmd.Run?.Invoke();
            Refresh();
            return;
        }
        if (id.StartsWith("tool:", StringComparison.Ordinal)) _h.SelectTool(id[5..]);
    }

    /// <summary>Press-hold or right-click a pen cell to edit the pen it holds —
    /// the bar's equivalent of the dial's slot-assignment flyout. A LIST cannot
    /// be re-ordered by assignment, so this offers the pen's own colour instead,
    /// which is what the reference's long-press does.</summary>
    /// <summary>11.22 item 4: the Brushes library, aimed at this cell's pen.
    /// Falls back to the colour picker when the host has no library, so a
    /// right-click is never a dead gesture.</summary>
    private void PickBrushFor(FrameworkElement at, string id)
    {
        if (PenOf(id) is { } pen)
        {
            bool taken = false;
            try { taken = BrushPickerHook?.Invoke(pen) == true; } catch { taken = false; }
            if (taken) return;
        }
        ShowAssign(at, id);
    }

    private void ShowAssign(FrameworkElement at, string id)
    {
        if (PenOf(id) is not { } pen) return;
        var start = ColorUtil.Parse(pen.Color);
        void ApplyColour(Color c)
        {
            pen.Color = ColorUtil.ToHex(c);
            _h.ApplyPreset(pen);
            _h.Save();
        }
        if (ColourPickerHook != null)
        {
            ColourPickerHook(RootPointOf(at), start, ApplyColour, Refresh);
            return;
        }
        var picker = new ColorPicker { Color = start, IsAlphaEnabled = false, Width = 288 };
        picker.ColorChanged += (_, e) => ApplyColour(e.NewColor);
        new Flyout { Content = picker }.ShowAt(at);
    }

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
                ToolName = ToolName(),
                Get = () => Value(Prop.Size),
                Set = t => ApplySetting(Prop.Size, t),
                Format = t => eraser ? $"{t * 80:0}" : $"{1 + t * 23:0.#}",
                Presets = eraser
                    ? new[] { 0.10, 0.25, 0.50, 1.00 }
                    : new[] { Norm01(1, 1, 24), Norm01(3, 1, 24), Norm01(8, 1, 24), Norm01(16, 1, 24) },
                Step = 1.0 / 46,
            },
            Prop.Opacity => Percent(Loc.T("Wheel.Set.Opacity"), Prop.Opacity),
            _ => Percent(Loc.T("Wheel.Set.Smoothness"), Prop.Smooth),
        };
        _popover.Open(spec, p.ToString(), new Point(0, 0), _hostGrid.ActualWidth, _hostGrid.ActualHeight);
        PlacePopover();

        ValuePopover.Spec Percent(string name, Prop pr) => new()
        {
            Name = name,
            ToolName = ToolName(),
            Get = () => Value(pr),
            Set = t => ApplySetting(pr, t),
            Format = t => $"{t * 100:0}%",
            Presets = new[] { 0.0, 0.5, 0.7, 1.0 },
            Step = 0.05,
        };
    }

    private string ToolName()
    {
        if (_h.ToolTag() == "Pen" && ActivePen() is { } p && !string.IsNullOrWhiteSpace(p.Name)) return p.Name;
        return Loc.T("Wheel.Tool." + _h.ToolTag());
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
    /// overlap solver — panel and settings together, since they move as one.</summary>
    public Rect Bounds
    {
        get
        {
            if (!_on) return new Rect(0, 0, 0, 0);
            double x = Math.Min(_bar.Margin.Left, _settings.Margin.Left);
            double r = Math.Max(_bar.Margin.Left + BarW, _settings.Margin.Left + SetW);
            double h = Math.Max(_bar.ActualHeight, _settings.ActualHeight);
            return new Rect(x, _bar.Margin.Top, r - x, h);
        }
    }
}
