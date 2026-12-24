using Quill.Controls;
using Quill.Helpers;
using Quill.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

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

    private Border? _dragStrip;
    private bool _penNear;

    /// <summary>Whether the clusters are the only bar. True wherever the floating
    /// bars belong on screen and the tool surface carries undo and redo, in a window
    /// and in full screen alike; the gallery over them changes nothing.</summary>
    private bool RowFolded =>
        _chromeBars != null && _library.RadialToolDial && (!_uiHidden || _floatPen) && SurfaceCarriesUndo;

    /// <summary>The empty part of the row moves the window, like the title bar it
    /// stands in for. It lies directly on the page, under every other control.
    ///
    /// <para>A PEN GOES THROUGH IT. A pen announces itself by hovering before it
    /// touches, so the strip steps aside until a mouse moves again, and a stroke can
    /// start at the very top of the page.</para></summary>
    private void AttachDragStrip()
    {
        _dragStrip = new Border
        {
            Height = DragStripHeight,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Visibility = Visibility.Collapsed,
        };
        CanvasArea.Children.Insert(CanvasArea.Children.IndexOf(Surface) + 1, _dragStrip);
        WireWindowDrag(_dragStrip, double.PositiveInfinity);
        WireWindowDrag(FormatBar, double.PositiveInfinity);
        WireWindowDrag(GalleryPanel, ChromeBars.Metrics.RowTop + ChromeBars.Metrics.IconPitch);
        void Near(object s, PointerRoutedEventArgs e)
        {
            var kind = e.Pointer.PointerDeviceType;
            if (kind == PointerDeviceType.Touch || (kind == PointerDeviceType.Pen) == _penNear) return;
            _penNear = kind == PointerDeviceType.Pen;
            if (_dragStrip != null) _dragStrip.IsHitTestVisible = !_penNear;
        }
        RootGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Near), true);
        RootGrid.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(Near), true);
    }

    private void WireWindowDrag(FrameworkElement el, double depth)
    {
        bool Bare(object? src, double y) => RowFolded && y <= depth && !OverInteractive(src)
            && AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;
        el.PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(el);
            if (!p.Properties.IsLeftButtonPressed || !Bare(e.OriginalSource, p.Position.Y)) return;
            try
            {
                ReleaseCapture();
                SendMessage(WinRT.Interop.WindowNative.GetWindowHandle(this), WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
            catch { }
        };
        el.DoubleTapped += (_, e) => { if (Bare(e.OriginalSource, e.GetPosition(el).Y)) ToggleMaximise(); };
    }

    /// <summary>The parts of the row that depend on its state, set together.</summary>
    private void ApplyTopRow(bool fullscreen, bool folded)
    {
        bool window = folded && !fullscreen && !_uiHidden;
        bool covers = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        // With the text bar up the buttons end that one: it is the topmost bar then.
        _fsChrome?.SetPinned(window, covers, FormatBarUp ? TextBarCentre
            : ChromeBars.Metrics.RowTop + ChromeBars.Metrics.IconPitch / 2);
        if (_dragStrip != null) _dragStrip.Visibility = window ? Visibility.Visible : Visibility.Collapsed;
        // the gallery's own buttons stand in the same corner
        GalleryHeaderRow.Margin = new Thickness(0, 0, folded ? StripReserve - 14 : 0, 0);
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
