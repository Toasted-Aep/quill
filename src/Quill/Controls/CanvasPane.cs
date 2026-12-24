using Quill.Helpers;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// A canvas panel on a solid plate — the Layers / Precision / Comments
/// surfaces (UI-SPEC-V3 K.19, K.20). It was BARE until §59.27; see "What it
/// looks like" below.
///
/// <para><b>Why it exists at all.</b> These three panels used to be
/// <see cref="Flyout"/>s hung off the status-bar buttons, and they never opened.
/// The <c>Opening</c> handler called the bar's own <c>Build()</c> to light the
/// active-menu underline, and <c>Build()</c> clears the bar's rows — which
/// unparents the very button the flyout was being positioned against. WinUI
/// cannot place a popup on an element that is no longer in the tree, so the
/// flyout aborted silently: the button highlighted, nothing appeared, and no
/// exception was raised. The fix is not to patch the handler but to stop using
/// a popup: the measured reference is explicit that these surfaces carry NO
/// chrome (docs/CONCEPTS-UI-REFERENCE.md §1.1 — sampling behind Layers and
/// Precision returns pure canvas), which a FlyoutPresenter can only ever
/// approximate. So they are ordinary children of the canvas layer. *(§59.27:
/// the owner has since ruled against the bare look - the reference's "no
/// chrome" no longer decides the fill.)*</para>
///
/// <para><b>What it looks like.</b> A SOLID PLATE in the pane colour
/// (<see cref="PageTheme.PaneFill"/>: the page colour nudged 4 L* away from the
/// middle, §63 owner ruling of 2026-11-29), rounded, with a 1 DIP
/// <see cref="PageTheme.PaneRule"/> outline, no blur, and a slight soft 9-slice
/// shadow on light pages only (<see cref="PaneShadow"/>). §59.27, the owner's
/// ruling of 2026-09-28: "Panes get a solid panel colour ... so nothing on the
/// page shows through". It used to be bare - ink straight on the paper, on the
/// measured reference quoted above - and the page's own drawing ran through its
/// words (screen run 27: a seeded black bar hid the Layers Z row's label). A
/// title doubles as the drag handle, a small authored cross closes it, and the
/// content sits directly beneath; every word is inked from the pane tokens,
/// resolved against the plate at 4.5:1 (tools/PanelProof sections 15 and 17).
/// Concepts' panels are drag-relocatable (docs/CONCEPTS-UI-REFERENCE.md §35)
/// and so is this one; dropping it re-homes it with
/// <see cref="PanelLayout.Pin"/>.</para>
///
/// <para>Placement is never hard-coded here: the pane registers itself with
/// <see cref="PanelLayout"/> under a home corner and the solver decides where it
/// actually lands, which is what makes K.21 apply to these panels for free.</para>
/// </summary>
public sealed class CanvasPane
{
    private readonly Grid _frame;
    private readonly Image _shadow;
    private readonly Grid _root;
    private readonly Border _outline;
    private readonly Border _slot = new();
    private readonly TextBlock _title = new();
    private readonly Func<FrameworkElement> _build;
    private readonly PanelLayout _layout;
    private readonly Panel _host;

    public string Id { get; }
    public bool IsOpen => _frame.Visibility == Visibility.Visible;

    /// <summary>§59.27: the plate's padding. The pane's outer width is
    /// unchanged, so the plate is where the content STOOD, and the content is
    /// laid out that much narrower (<see cref="PlateInsetX"/>, read by
    /// <see cref="ChromeBars"/> and by tools/PlacementProof part D) - round 1's
    /// clip was a pane whose content was not told about an inset.</summary>
    public const double PlatePadLeft = 12, PlatePadTop = 8, PlatePadRight = 6, PlatePadBottom = 12;

    /// <summary>§59.27: the width the plate's padding takes from the content.</summary>
    public const double PlateInsetX = PlatePadLeft + PlatePadRight;

    /// <summary>§59.27: the plate's corners.</summary>
    public const double PlateRadius = 12;

    // §76.4: a bare pane's mark, or null for a pane on a plate.
    private string? _mark;
    private readonly Grid _header;
    private readonly Border _name = new();
    private string _tip = "";

    /// <summary>§76.4: takes the plate away, as Concepts' Layers and Precision have none.
    /// The title gets <paramref name="mark"/> before it and a patch of the page's own colour
    /// behind it, the content gives each of its lines the same, and between them is the
    /// page, which can be drawn on. The owner's ruling of 2026-09-28 stands: nothing on the
    /// page shows through a word. The cross goes too: the button in the top row that
    /// opened the pane closes it.</summary>
    public CanvasPane Bare(string mark)
    {
        _mark = mark;
        _root.Padding = new Thickness(0);
        _outline.Visibility = Visibility.Collapsed;
        _shadow.Opacity = 0;
        _close.Visibility = Visibility.Collapsed;
        _header.HorizontalAlignment = HorizontalAlignment.Left;
        _header.Background = null;
        _header.Padding = new Thickness(0);
        _header.Children.Remove(_title);
        _header.Children.Add(_name);
        _name.Height = 32;
        _name.CornerRadius = new CornerRadius(6);
        _name.Padding = new Thickness(6, 0, 12, 0);
        Repaint();
        return this;
    }

    /// <summary>A line about what the pane holds, shown by its title.</summary>
    public void SetTip(string text)
    {
        if (_tip == text) return;
        _tip = text;
        ToolTipService.SetToolTip(_header, _title.Text + " — drag to move\n" + text);
    }

    /// <summary>Raised whenever the pane opens or closes, so the bar can light
    /// (or drop) the 40 x 2 DIP underline under its toggle.</summary>
    public Action? StateChanged { get; set; }

    public CanvasPane(Panel host, PanelLayout layout, string id, string title,
                      Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width = 300)
    {
        _host = host;
        _layout = layout;
        _build = build;
        Id = id;

        _title.Text = title;
        _title.FontSize = 14;
        _title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _title.VerticalAlignment = VerticalAlignment.Center;

        var close = new Button
        {
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(close, "Close " + title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close " + title);
        close.Click += (_, _) => Hide();

        // The header IS the drag handle - there is no title bar to grab, by
        // design, so the title has to be the thing you take hold of.
        var header = _header = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            Padding = new Thickness(0, 0, 0, 4),
            ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY,
        };
        header.Children.Add(_title);
        header.Children.Add(close);
        ToolTipService.SetToolTip(header, title + " — drag to move");
        header.ManipulationDelta += (_, e) => Nudge(e.Delta.Translation.X, e.Delta.Translation.Y);
        header.ManipulationCompleted += (_, _) => Drop();

        var stack = new StackPanel { Spacing = 0 };
        stack.Children.Add(header);
        stack.Children.Add(_slot);

        _outline = new Border
        {
            Margin = new Thickness(-PlatePadLeft, -PlatePadTop, -PlatePadRight, -PlatePadBottom),
            CornerRadius = new CornerRadius(PlateRadius),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };

        _root = new Grid
        {
            Width = width,
            // §59.27/§63: a SOLID plate (its Background is painted in Repaint,
            // from PageTheme.PaneFill), padded and rounded, with a 1 DIP
            // PaneRule outline and a 9-slice soft shadow on light pages.
            Padding = new Thickness(PlatePadLeft, PlatePadTop, PlatePadRight, PlatePadBottom),
            CornerRadius = new CornerRadius(PlateRadius),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { stack, _outline },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_root, "Pane" + id);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_root, title + " panel");

        _shadow = PaneShadow.Create((int)PlateRadius);
        var shadowHost = PaneShadow.CreateHost(_shadow);
        _root.SizeChanged += (_, e) =>
        {
            PaneShadow.Place(_shadow, 0, 0, e.NewSize.Width, e.NewSize.Height);
            PaneShadow.Sync(_shadow);
        };
        _frame = new Grid
        {
            Width = width,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            Children = { shadowHost, _root },
        };
        // Between the dial (60) and the status-bar clusters (70): a pane must
        // never swallow the bar button that toggles it.
        Canvas.SetZIndex(_frame, 65);
        host.Children.Add(_frame);

        _close = close;
        Repaint();
        _layout.Register(id, _frame, home, movable: true, order: order);
    }

    private readonly Button _close;

    // =====================================================================
    // Show / hide
    // =====================================================================
    public void Toggle() { if (IsOpen) Hide(); else Show(); }

    public void Show()
    {
        Rebuild();
        _frame.Visibility = Visibility.Visible;
        _layout.Invalidate();
        StateChanged?.Invoke();
    }

    public void Hide()
    {
        if (!IsOpen) return;
        _frame.Visibility = Visibility.Collapsed;
        _layout.Invalidate();
        StateChanged?.Invoke();
    }

    /// <summary>Rebuilds the content from live state. These surfaces capture
    /// their colours at build time, exactly like the rest of Quill's code-built
    /// chrome, so a theme change rebuilds rather than repaints.</summary>
    public void Rebuild()
    {
        // §59.27: built inside the PANE scope. Everything the builder makes
        // stands on this pane's plate (PageTheme.PaneFill) and takes the pane's
        // tokens, each resolved against that plate. (2.1 built it in an
        // on-page scope, when the pane was bare and its words stood on the
        // paper; before that the Precision panel drew #F2F2F2 on a #FCFCFC page,
        // 1.091:1. Neither the shell's ink nor the page's is the right one on a
        // plate.)
        //
        // The scope wraps the CATCH's caption too: a failure message inked from
        // the shell would be the one thing in the panel nobody could read.
        using (_mark == null ? ChromeUi.PaneInk() : ChromeUi.BareInk())
        {
            try { _slot.Child = _build(); }
            catch { _slot.Child = ChromeUi.Caption("This panel could not be built."); }
        }
        Repaint();
    }

    /// <summary>Repaints the plate and re-inks the pane's own title and cross
    /// after a theme or page change (<see cref="ChromeBars.Refresh"/> calls it
    /// on <see cref="PageTheme.Changed"/>).</summary>
    public void Repaint()
    {
        using var _ = _mark == null ? ChromeUi.PaneInk() : ChromeUi.BareInk();
        // §59.27/§63: the plate, its outline, and the light-page shadow.
        _root.Background = _mark == null ? new SolidColorBrush(PageTheme.PaneFill) : null;
        _outline.BorderBrush = new SolidColorBrush(PageTheme.PaneRule);
        PaneShadow.Place(_shadow, 0, 0, _root.ActualWidth, _root.ActualHeight);
        PaneShadow.Sync(_shadow);
        _title.Foreground = new SolidColorBrush(ChromeUi.Ink);
        var mark = Icons.Stroked(Icons.Close, PageTheme.PaneMuted, 12, 1.6);
        if (mark != null) _close.Content = mark;
        if (_mark != null)
        {
            if (_name.Child is Panel was) was.Children.Clear();
            var both = ChromeUi.Row(7);
            both.Children.Add(Icons.Mark(_mark, ChromeUi.Ink, 17));
            both.Children.Add(_title);
            _name.Child = both;
            _name.Background = new SolidColorBrush(ChromeUi.Ground);
        }
        // The stock WinUI controls a pane hosts - the Sliders in Layers and
        // Precision - resolve their own brushes (the "Opacity" header, the
        // track) from ElementTheme, not from PageTheme, so the element theme has
        // to be told which ground they are on as well: the plate's, exactly as
        // §27 does for a floating panel with PanelIsDark.
        _root.RequestedTheme = ChromeUi.IsDark ? ElementTheme.Dark : ElementTheme.Light;
    }

    // =====================================================================
    // §59.2 (TODO 8.21): a pane may be placed SHORTER than it wants, so that
    // it can open clear of the dial in a window too short to hold it beside
    // the dial at full height. The body is a ScrollViewer (ChromeBars wraps
    // every pane's content in one), so a shorter pane scrolls rather than
    // clips.
    // =====================================================================

    /// <summary>The height the pane WANTS, however it is currently fitted: the
    /// header plus the scroller's full content, capped at the scroller's own
    /// MaxHeight.</summary>
    public double NaturalHeight()
    {
        double header = Math.Max(0, _root.ActualHeight - _slot.ActualHeight);
        if (double.IsPositiveInfinity(_slot.MaxHeight)) return _root.ActualHeight;
        double body = _slot.Child is ScrollViewer sv
            ? Math.Min(sv.ExtentHeight, double.IsPositiveInfinity(sv.MaxHeight) ? sv.ExtentHeight : sv.MaxHeight)
            : _slot.ActualHeight;
        return header + body;
    }

    /// <summary>Applies a height the solver chose, or the natural height for
    /// null. Only the BODY is limited; the header - the drag handle and the
    /// close button - always keeps its size.</summary>
    public void FitHeight(double? height)
    {
        double want = double.PositiveInfinity;
        if (height is { } h)
        {
            double header = Math.Max(0, _root.ActualHeight - _slot.ActualHeight);
            want = Math.Max(0, h - header);
        }
        if (double.IsPositiveInfinity(want) && double.IsPositiveInfinity(_slot.MaxHeight)) return;
        if (Math.Abs(want - _slot.MaxHeight) < 0.5) return;
        _slot.MaxHeight = want;
    }

    /// <summary>Only rebuilds if it is actually on screen — a closed pane costs
    /// nothing until the next time it opens.</summary>
    public void RefreshIfOpen() { if (IsOpen) Rebuild(); }

    // =====================================================================
    // Dragging
    // =====================================================================
    private double _dragX, _dragY;
    private bool _dragging;

    private void Nudge(double dx, double dy)
    {
        if (!_dragging)
        {
            _dragging = true;
            _dragX = _frame.Margin.Left;
            _dragY = _frame.Margin.Top;
        }
        _dragX += dx;
        _dragY += dy;
        _frame.Margin = new Thickness(_dragX, _dragY, 0, 0);
    }

    private void Drop()
    {
        if (!_dragging) return;
        _dragging = false;
        // The drop point becomes the pane's new home, so the solver defends it
        // instead of yanking the pane back to its corner.
        _layout.Pin(Id, new Point(_dragX, _dragY));
    }
}
