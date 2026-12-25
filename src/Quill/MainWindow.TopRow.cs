using Quill.Controls;
using Quill.Helpers;
using Quill.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Quill;

/// <summary>CONCEPTS-REF 76.2: ONE ROW AT THE TOP. The page reaches the window's
/// top edge, the two clusters of <see cref="ChromeBars"/> are the only bar, and the
/// window's own buttons stand at the right end of the same row.
///
/// <para>What the old bar held and nothing else did lives in the menu this file
/// builds: the notebook panel, free space, hiding everything, the libraries. The
/// old bar itself stays for the two set-ups that have no clusters or no undo of
/// their own (<see cref="RowFolded"/>).</para></summary>
public sealed partial class MainWindow
{
    /// <summary>Height of the strip that moves the window: the title bar Concepts
    /// has there.</summary>
    private const double DragStripHeight = 32;

    /// <summary>Middle line of the text bar: 4 DIP of padding and controls 32 tall.</summary>
    private const double TextBarCentre = 21;

    private InputNonClientPointerSource? _caption;
    private bool _penNear;
    private string _captionNow = "";

    /// <summary>Whether the clusters are the only bar. True wherever the floating
    /// bars belong on screen and the tool surface carries undo and redo, in a window
    /// and in full screen alike; the gallery over them changes nothing.</summary>
    private bool RowFolded =>
        _chromeBars != null && _library.RadialToolDial && (!_uiHidden || _floatPen) && SurfaceCarriesUndo;

    /// <summary>The empty part of the row moves the window, like the title bar it
    /// stands in for. Windows does the moving: the row's bare stretches are handed to it
    /// as caption, so dragging, snapping to an edge and the double click that fills the
    /// screen are its own.
    ///
    /// <para>A PEN GOES THROUGH. A pen announces itself by hovering before it touches,
    /// so the caption is withdrawn until a mouse moves again, and a stroke can start at
    /// the very top of the page.</para></summary>
    private void AttachDragStrip()
    {
        try { _caption = InputNonClientPointerSource.GetForWindowId(AppWindow.Id); }
        catch { return; }
        void Near(PointerDeviceType kind)
        {
            if (kind == PointerDeviceType.Touch || (kind == PointerDeviceType.Pen) == _penNear) return;
            _penNear = kind == PointerDeviceType.Pen;
            SyncCaption();
        }
        var over = new PointerEventHandler((_, e) => Near(e.Pointer.PointerDeviceType));
        RootGrid.AddHandler(UIElement.PointerMovedEvent, over, true);
        RootGrid.AddHandler(UIElement.PointerEnteredEvent, over, true);
        _caption.PointerEntered += (_, e) => Near(e.PointerDeviceType);
        _caption.PointerMoved += (_, e) => Near(e.PointerDeviceType);
        // The stretches follow the row: a longer page name, a narrower window, the text
        // bar, the gallery. Cheap to ask, and nothing is sent unless the answer moved.
        RootGrid.LayoutUpdated += (_, _) => SyncCaption();
    }

    /// <summary>Which rectangles of the window are title bar right now, in DIP.</summary>
    private IEnumerable<Rect> CaptionParts()
    {
        if (_penNear || AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            || LoadingVeil.Visibility == Visibility.Visible) yield break;
        double w = RootGrid.ActualWidth;
        if (TopBar.Visibility == Visibility.Visible)
        {
            // the old bar: from its last button to the pinned ones
            double from = (TopBarScroll.Content as FrameworkElement)?.ActualWidth + 6 ?? 0;
            double to = w - TopBarPinned.ActualWidth - 6;
            if (TopBar.Opacity > 0.9 && to > from) yield return new Rect(from, 0, to - from, TopBar.ActualHeight);
            yield break;
        }
        if (_uiHidden) yield break;
        double free = Math.Max(0, w - StripReserve);
        if (GalleryPanel.Visibility == Visibility.Visible) { foreach (var g in GalleryCaption(free)) yield return g; yield break; }
        if (FormatBar.Visibility == Visibility.Visible) { yield return new Rect(0, 0, free, 4); yield break; }
        yield return new Rect(0, 0, free, ChromeBars.Metrics.RowTop);
        if (_chromeBars?.FreeStretch(RootGrid) is { } gap)
            yield return new Rect(gap.From, 0, Math.Max(0, gap.To - gap.From), DragStripHeight);
    }

    private void SyncCaption()
    {
        if (_caption == null) return;
        try
        {
            double k = RootGrid.XamlRoot?.RasterizationScale ?? 1;
            var parts = CaptionParts().Where(r => r.Width >= 1 && r.Height >= 1).Select(r => new Windows.Graphics.RectInt32(
                (int)Math.Round(r.X * k), (int)Math.Round(r.Y * k), (int)Math.Round(r.Width * k), (int)Math.Round(r.Height * k))).ToArray();
            string now = string.Join(";", parts.Select(r => $"{r.X},{r.Y},{r.Width},{r.Height}"));
            if (now == _captionNow) return;
            _captionNow = now;
            if (parts.Length == 0) _caption.ClearRegionRects(NonClientRegionKind.Caption);
            else _caption.SetRegionRects(NonClientRegionKind.Caption, parts);
        }
        catch { }
    }

    /// <summary>The parts of the row that depend on its state, set together.</summary>
    private void ApplyTopRow(bool fullscreen, bool folded)
    {
        bool window = folded && !fullscreen && !_uiHidden;
        bool covers = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        // With the text bar up the buttons end that one: it is the topmost bar then.
        _fsChrome?.SetPinned(window, covers, FormatBarUp ? TextBarCentre
            : ChromeBars.Metrics.RowTop + ChromeBars.Metrics.IconPitch / 2);
        // the gallery's own buttons stand in the same corner
        GalleryRight.Margin = new Thickness(0, ChromeBars.Metrics.RowTop, folded ? StripReserve : 15, 0);
    }

    /// <summary>Where Search opens when neither the gallery nor the notebook panel is up.</summary>
    private FrameworkElement SearchAnchor() =>
        TopBar.Visibility == Visibility.Visible ? TopBar : _chromeBars?.MenuAnchor ?? RootGrid;

    /// <summary>The menu behind the three lines, in Concepts' order: the page and its
    /// files, what can be shown, Quill's own tools, the app. Built on every opening,
    /// so each "Show" says what it will do.</summary>
    private MenuFlyout BuildAppMenu()
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Add(string text, string mark, Action run, string? keys = null)
        {
            var item = ChromeUi.MenuItem(text, mark, run);
            if (keys != null) item.KeyboardAcceleratorTextOverride = keys;
            menu.Items.Add(item);
            return item;
        }
        void Rule() => menu.Items.Add(new MenuFlyoutSeparator());
        var none = new RoutedEventArgs();
        string Show(bool shown, string what) => (shown ? "Hide " : "Show ") + what;

        Add("Gallery", Icons.Notebook, () => OpenGallery_Click(this, none));
        Add("New page", Icons.PlusSolid, () => AddPage_Click(this, none));
        Add("Import PDF", Icons.Import, () => ImportPdf_Click(this, none));
        Add("Export", Icons.Export, () => _chromeBars?.ShowExport());
        Rule();
        bool books = NotebookPanel.Visibility == Visibility.Visible;
        Add(Show(books, "notebooks"), Icons.Notebook, () => ShowNotebookPanel(!books));
        Add(Show(_chromeBars?.LayersOpen == true, "layers"), Icons.Layers, () => _chromeBars?.ToggleLayers());
        Add(Show(_chromeBars?.PrecisionOpen == true, "precision"), Icons.Precision, () => _chromeBars?.TogglePrecision());
        Rule();
        Add("Brushes", Icons.Pen, OpenBrushesWindow);
        Add("History", Icons.History, OpenHistoryWindow);
        Add("Insert free space", Icons.FreeSpace, () => SelectTool("FreeSpace"));
        Add(Show(RecordMenuItem.IsChecked, "audio recording"), Icons.Record, () =>
        {
            RecordMenuItem.IsChecked = !RecordMenuItem.IsChecked;
            RecordMenu_Toggle(this, none);
        });
        Add(Show(_calcOpen, "calculator"), Icons.Calculator, () => SetCalcOpen(!_calcOpen));
        Rule();
        Add("Settings", Icons.Settings, OpenSettingsWindow);
        Add("Hide everything", Icons.Eye, () => HideUi_Click(this, none));
        Add("About", Icons.Info, () => About_Click(this, none));
        Add("Help", Icons.Help, ToggleShortcutsPanel, "F1");
        Rule();
        Add("Quit", Icons.CloseSolid, () => WinClose_Click(this, none), "Alt+F4");
        return menu;
    }

    private void ShowNotebookPanel(bool on)
    {
        BtnSidebar.IsChecked = on;
        Sidebar_Toggle(BtnSidebar, new RoutedEventArgs());
    }
}
