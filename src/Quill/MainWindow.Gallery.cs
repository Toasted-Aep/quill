using Quill.Controls;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Quill;

/// <summary>CONCEPTS-REF 76.9: THE GALLERY. Notebooks stand in a list at the left,
/// each with a small picture; the notebook in hand fills the rest with a picture of
/// every page; a new page is one press on the pill at the bottom.
///
/// <para>This file holds what the gallery LOOKS like: its colours, the list, the head
/// and the pictures' grid. What a press DOES (open, rename, move, lock, delete, export)
/// stays in MainWindow.xaml.cs, on the roads the safety checks watch.</para></summary>
public sealed partial class MainWindow
{
    /// <summary>The gallery's own colours. In Concepts the plates are DARKER than the
    /// ground and the two bars darker still.</summary>
    private readonly record struct GalleryTone(Color Ground, Color Plate, Color Box, Color Bar, Color Ink, Color Dim);

    /// <summary>Which list stands at the right: a notebook's pages, or the last pages opened.</summary>
    private bool _galleryRecents;
    /// <summary>The list at the left as the user put it; null leaves it to the window's width.</summary>
    private bool? _gallerySideOpen;
    private readonly HashSet<string> _galleryFolded = new();
    private readonly SolidColorBrush _galHover = new(Colors.Transparent), _galPress = new(Colors.Transparent),
                                     _galInk = new(Colors.White);

    private const double GalSideWidth = 270, GalSideAuto = 760, GalPictureW = 216, GalPictureH = 146;
    private const int GalSectionMenu = 12;

    // Quill's own drawings, filled outlines on the 24 grid
    private const string GalleryMenuMark = "M2 4.7H22V6.3H2Z M2 11.2H22V12.8H2Z M2 17.7H22V19.3H2Z";
    private const string GalleryFullMark = "M3 3H9V4.6H4.6V9H3Z M15 3H21V9H19.4V4.6H15Z M3 15H4.6V19.4H9V21H3Z M19.4 15H21V21H15V19.4H19.4Z";
    private const string GallerySideMark = "M3 4H21V20H3Z M4.6 5.6V18.4H9V5.6Z M10.6 5.6V18.4H19.4V5.6Z";
    private const string GalleryFolderMark = "M3 5H9.5L11.5 7H21V19H3Z M4.6 6.6V17.4H19.4V8.6H10.8L8.8 6.6Z";
    private const string GalleryGroupMark = "M3 4H7V8H3Z M10 4H14V8H10Z M17 4H21V8H17Z M3 10.2H21V11.6H3Z M3 14H7V18H3Z M10 14H14V18H10Z M17 14H21V18H17Z";
    private const string GalleryListMark = "M3 5H14V6.8H3Z M3 11.1H21V12.9H3Z M3 17.2H17V19H3Z";

    /// <summary>Once, at start: what never changes again about the gallery's fixed parts.</summary>
    private void AttachGallery()
    {
        foreach (var (key, brush) in new (string, Brush)[]
                 {
                     ("ButtonBackgroundPointerOver", _galHover), ("ButtonBackgroundPressed", _galPress),
                     ("ButtonForegroundPointerOver", _galInk), ("ButtonForegroundPressed", _galInk),
                 })
            GalleryPanel.Resources[key] = brush;
        foreach (var (icon, data) in new[]
                 {
                     (IconGalleryMenu, GalleryMenuMark), (IconGalleryFull, GalleryFullMark), (IconGallerySide, GallerySideMark),
                     (IconGalleryAdd, Icons.Add), (IconGallerySettings, Icons.Settings), (IconGalleryNew, Icons.Add),
                 })
            try { icon.Data = ParseGeometry(data); } catch { }
        foreach (var b in new[] { GalleryAddBtn, GallerySideBtn, GalleryNewMoreBtn, GalleryFullBtn, GallerySearchBtn, GallerySettingsBtn, GalleryAppMenuBtn })
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, ToolTipService.GetToolTip(b) as string ?? "");
        GalleryPanel.SizeChanged += (_, _) => SyncGallerySide();
    }

    private GalleryTone GalleryTones()
    {
        // Neutral whatever the page's colour is: only light or dark follows the shell, so a
        // picture of a black page still shows its edges. The true-black setting is honoured.
        static Color Grey(byte v) => Color.FromArgb(255, v, v, v);
        if (!ResolvedDark()) return new(Grey(0xF2), Grey(0xFF), Grey(0xF9), Grey(0xFF), Grey(0x12), Grey(0x63));
        if (_library.OledBlack) return new(Grey(0), Grey(0x14), Grey(0x0E), Grey(0x1C), Grey(0xFF), Grey(0xA3));
        return new(Grey(0x16), Grey(0x0F), Grey(0x13), Grey(0x08), Grey(0xFF), Grey(0xA3));
    }

    /// <summary>The notebook the gallery shows: the one asked for, else the one last worked in, else the
    /// first. Looked up by id every time, because a sync or a delete can swap or drop the object.</summary>
    private Notebook? GalleryShown(Notebook? wanted)
    {
        Notebook? Live(Notebook? nb) => nb == null ? null : _library.Notebooks.FirstOrDefault(n => n.Id == nb.Id);
        return Live(wanted) ?? Live(_curNb) ?? Live(FindPageById(_library.LastPageId).Item1) ?? _library.Notebooks.FirstOrDefault();
    }

    private bool GalleryLocked(Notebook nb) => nb.PasswordHash != null && !_unlockedNotebooks.Contains(nb.Id);

    private void SyncGallerySide()
    {
        bool open = _gallerySideOpen ?? GalleryPanel.ActualWidth >= GalSideAuto;
        GallerySide.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        GallerySideCol.Width = new GridLength(open ? GalSideWidth : 31);
    }

    private void GallerySide_Click(object sender, RoutedEventArgs e)
    {
        _gallerySideOpen = GallerySide.Visibility != Visibility.Visible;
        SyncGallerySide();
    }

    // ---- the head and the fixed parts ------------------------------------

    private void BuildGalleryHead(GalleryTone t)
    {
        var ink = new SolidColorBrush(t.Ink);
        var dim = new SolidColorBrush(t.Dim);
        _galInk.Color = t.Ink;
        _galHover.Color = PageTheme.WithAlpha(t.Ink, 0x14);
        _galPress.Color = PageTheme.WithAlpha(t.Ink, 0x24);
        GalleryPanel.Background = new SolidColorBrush(t.Ground);
        foreach (var bar in new[] { GalleryLeft, GalleryRight, GalleryPill }) bar.Background = new SolidColorBrush(t.Bar);
        foreach (var b in new[] { GalleryAddBtn, GallerySideBtn, GalleryAppMenuBtn, GallerySearchBtn, GallerySaveBtn,
                                  GalleryFullBtn, GallerySettingsBtn, GalleryNewBtn, GalleryNewMoreBtn }) b.Foreground = ink;
        GalleryPillRule.Fill = new SolidColorBrush(PageTheme.WithAlpha(t.Ink, 0x66));
        GalleryNewMoreBtn.Content = Icons.Mark(Icons.ChevronDown, t.Ink, 14, stroked: true);

        var nb = _galleryRecents ? null : _galleryNb;
        bool open = nb != null && !GalleryLocked(nb);
        string title = _galleryRecents ? "Recently opened" : nb?.Name ?? "Notebooks";
        GalleryTitle.Text = GallerySideName.Text = title;
        GalleryTitle.Foreground = ink;
        GallerySubtitle.Foreground = ink;
        GalleryDate.Foreground = dim;
        int pages = nb?.Sections.Sum(s => s.Pages.Count) ?? 0;
        GallerySubtitle.Text = _galleryRecents ? "The last pages you worked on."
            : nb == null ? "No notebooks yet. Start one with the button below."
            : $"{Several(nb.Sections.Count, "section")}, {Several(pages, "page")}";
        GalleryDate.Text = nb == null ? "" : "Created " + GalleryDay(nb.CreatedTicks);
        GalleryDate.Visibility = nb == null ? Visibility.Collapsed : Visibility.Visible;
        GallerySaveBtn.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        GalleryNewWord.Text = nb == null && !_galleryRecents ? "New notebook"
            : _galleryNb is { } into && !GalleryLocked(into) && into.Sections.Count == 0 ? "New section" : "New page";

        // the way back stands where Concepts has the folder above
        var (lnb, lsec, lpg) = FindPageById(_library.LastPageId);
        GalleryContinueBtn.Visibility = lpg != null ? Visibility.Visible : Visibility.Collapsed;
        GalleryDoneBtn.Visibility = lpg == null && _curPage != null ? Visibility.Visible : Visibility.Collapsed;
        if (lpg != null)
        {
            GalleryContinueBtn.Content = GalleryBack(_galleryLauncher ? "Continue: " + lpg.Name : lpg.Name, t);
            ToolTipService.SetToolTip(GalleryContinueBtn, $"Back to {lnb!.Name}, {lsec!.Name}, {lpg.Name} (Esc)");
        }
        GalleryDoneBtn.Content = GalleryBack("Close", t);
        foreach (var b in new[] { GalleryContinueBtn, GalleryDoneBtn }) b.Background = new SolidColorBrush(t.Plate);

        GalleryChips.Children.Clear();
        GalleryChips.Visibility = open && pages > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (GalleryChips.Visibility != Visibility.Visible) return;
        GalleryChip(GalleryGroupMark, "Group the pages", _library.GalleryGroup, new[] { ("", "Sections"), ("None", "None") },
            v => _library.GalleryGroup = v, t);
        GalleryChip(Icons.Order, "Sort the pages", _library.GallerySort, new[] { ("", "Own order"), ("Date", "Newest first"), ("Name", "Name") },
            v => _library.GallerySort = v, t);
    }

    private static string Several(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
    private static string GalleryDay(long ticks) => new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("d MMM yyyy");

    private static FrameworkElement GalleryBack(string word, GalleryTone t)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Icons.Mark(Icons.ChevronLeft, t.Dim, 14, stroked: true));
        row.Children.Add(new TextBlock { Text = word, FontSize = 14, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis,
                                         Foreground = new SolidColorBrush(t.Dim), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>A mark, and beside it a plate with the choice in force; a press lists the others.</summary>
    private void GalleryChip(string mark, string tip, string now, (string Value, string Word)[] choices, Action<string> set, GalleryTone t)
    {
        string word = choices.FirstOrDefault(c => c.Value == now).Word ?? choices[0].Word;
        var art = Icons.Mark(mark, t.Dim, 16);
        art.VerticalAlignment = VerticalAlignment.Center;
        art.Margin = new Thickness(GalleryChips.Children.Count == 0 ? 0 : 16, 0, 6, 0);
        GalleryChips.Children.Add(art);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        row.Children.Add(new TextBlock { Text = word, FontSize = 14, Foreground = new SolidColorBrush(t.Dim), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Icons.Mark(GalleryListMark, t.Dim, 13));
        var chip = new Button
        {
            Content = row, Height = 32, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0), Background = new SolidColorBrush(t.Plate),
        };
        ToolTipService.SetToolTip(chip, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, $"{tip}: {word}");
        chip.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            foreach (var (value, label) in choices)
            {
                var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = label == word };
                item.Click += (_, _) => { set(value); ScheduleSave(); BuildGallery(); };
                menu.Items.Add(item);
            }
            menu.ShowAt(chip);
        };
        GalleryChips.Children.Add(chip);
    }

    // ---- the list at the left ---------------------------------------------

    private void BuildGallerySide(GalleryTone t)
    {
        GallerySideHost.Children.Clear();
        void Rows(IEnumerable<Notebook> books) { foreach (var nb in books) GallerySideHost.Children.Add(GalleryBookRow(nb, t)); }

        if (GalleryFold("", "Notebooks", Icons.Notebook, t))
        {
            Rows(_library.Notebooks.Where(n => string.IsNullOrEmpty(n.Folder)));
            GallerySideHost.Children.Add(GalleryRow(GalleryBox(Icons.Add, t), "New notebook", false, true,
                () => GalleryNewNotebook_Click(this, new RoutedEventArgs()), t));
        }
        // each folder (union of declared folders and folders in use)
        foreach (var folder in _library.Folders.Concat(_library.Notebooks.Select(n => n.Folder ?? "").Where(f => f != "")).Distinct().OrderBy(f => f))
        {
            if (!GalleryFold(folder, folder, GalleryFolderMark, t)) continue;
            var inside = _library.Notebooks.Where(n => n.Folder == folder).ToList();
            Rows(inside);
            if (inside.Count == 0)
                GallerySideHost.Children.Add(new TextBlock { Text = "Empty. Right-click a notebook to move it here.", FontSize = 12,
                    TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(t.Dim), Margin = new Thickness(48, 0, 12, 8) });
        }
        if (!GalleryFold("\n", "Extras", null, t)) return;
        GallerySideHost.Children.Add(GalleryRow(GalleryBox(GalleryFolderMark, t), "New folder", false, true,
            () => GalleryNewFolder_Click(this, new RoutedEventArgs()), t));
        GallerySideHost.Children.Add(GalleryRow(GalleryBox(Icons.History, t), "Recently opened", _galleryRecents, true,
            () => { _galleryRecents = true; BuildGallery(); }, t));
        int bin = LibraryStore.Trash.Items.Count;
        GallerySideHost.Children.Add(GalleryRow(GalleryBox(Icons.WasteBin, t), bin == 0 ? "Trash" : $"Trash ({bin})", false, true,
            async () => await ShowTrashDialogAsync(), t));
    }

    /// <summary>A heading that folds what stands under it. Answers whether that is open.</summary>
    private bool GalleryFold(string key, string word, string? mark, GalleryTone t)
    {
        bool open = !_galleryFolded.Contains(key);
        var row = new Grid();
        FrameworkElement art = mark != null ? Icons.Mark(mark, t.Ink, 18)
            : new TextBlock { Text = "\u2022\u2022\u2022", FontSize = 11, Foreground = new SolidColorBrush(t.Ink) };
        art.HorizontalAlignment = HorizontalAlignment.Left;
        art.VerticalAlignment = VerticalAlignment.Center;
        art.Margin = new Thickness(mark != null ? 19 : 20, 0, 0, 0);
        row.Children.Add(art);
        row.Children.Add(new TextBlock { Text = word, FontSize = 14, Foreground = new SolidColorBrush(t.Ink), Margin = new Thickness(48, 0, 34, 0),
                                         TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var arrow = Icons.Mark(open ? Icons.ChevronDown : Icons.ChevronRight, t.Ink, 14, stroked: true);
        arrow.HorizontalAlignment = HorizontalAlignment.Right;
        arrow.VerticalAlignment = VerticalAlignment.Center;
        arrow.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(arrow);
        var head = GalleryPlain(row, word + (open ? ", open" : ", folded"));
        head.Height = 35;
        head.Margin = new Thickness(0, 4, 0, 6);
        head.Click += (_, _) => { if (!_galleryFolded.Remove(key)) _galleryFolded.Add(key); BuildGallerySide(GalleryTones()); };
        GallerySideHost.Children.Add(head);
        return open;
    }

    private Button GalleryBookRow(Notebook nb, GalleryTone t)
    {
        // The notebook's own colour is a strip at the picture's left edge: the picture itself is
        // the first page as it looks, and a locked, empty or unrenderable notebook keeps the plate.
        var face = GalleryFace(48, 48, t.Box);
        var art = (Grid)face.Child;
        var cover = nb.PasswordHash == null ? nb.Sections.SelectMany(s => s.Pages).FirstOrDefault() : null;
        if (cover != null)
        {
            face.Background = new SolidColorBrush(PagePlate.Ground(cover));
            var img = new Image { Stretch = Stretch.UniformToFill };
            art.Children.Add(img);
            LoadThumbAsync(img, cover, 96, 96, true, 1.0);
        }
        art.Children.Add(new Border { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(ColorUtil.Parse(nb.Color)) });
        if (nb.CoverEmoji != null)
            art.Children.Add(new TextBlock { Text = nb.CoverEmoji, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (nb.PasswordHash != null)
        {
            var key = Icons.Mark(Icons.LockClosed, cover != null ? PagePlate.Ink(PagePlate.Ground(cover)) : t.Ink, 18);
            key.HorizontalAlignment = HorizontalAlignment.Center;
            key.VerticalAlignment = nb.CoverEmoji == null ? VerticalAlignment.Center : VerticalAlignment.Bottom;
            art.Children.Add(key);
        }

        bool on = !_galleryRecents && nb.Id == _galleryNb?.Id;
        Button row = null!;
        row = GalleryRow(face, nb.Name, on, false, async () =>
        {
            if (!await EnsureUnlockedAsync(nb)) return;
            _galleryRecents = false;
            _galleryNb = nb;
            BuildGallery();
        }, t);
        row.ContextFlyout = BuildCardFlyout(nb, row);
        ToolTipService.SetToolTip(row, $"{nb.Name}: {Several(nb.Sections.Count, "section")}, {Several(nb.Sections.Sum(s => s.Pages.Count), "page")}. " +
                                       "Right-click for colour, folder, rename, cover, lock and delete");
        return row;
    }

    private static Button GalleryRow(FrameworkElement picture, string word, bool on, bool leaning, Action click, GalleryTone t)
    {
        var grid = new Grid();
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Children.Add(picture);
        grid.Children.Add(new TextBlock
        {
            Text = word, FontSize = 14, Margin = new Thickness(56, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(t.Ink), TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            FontStyle = leaning ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
        });
        var row = GalleryPlain(grid, word);
        row.Height = 48;
        row.Margin = new Thickness(0, 0, 0, 8);
        if (on) row.Background = new SolidColorBrush(t.Plate);
        row.Click += (_, _) => click();
        return row;
    }

    private static Button GalleryPlain(FrameworkElement content, string name)
    {
        var b = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Colors.Transparent),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>A picture's frame: corners of 3 that its content is cut to.</summary>
    private static Border GalleryFace(double w, double h, Color ground) => new()
    {
        Width = w, Height = h, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(ground), Child = new Grid(),
    };

    private static Border GalleryBox(string mark, GalleryTone t)
    {
        var face = GalleryFace(48, 48, t.Box);
        var art = Icons.Mark(mark, t.Ink, 18);
        art.HorizontalAlignment = HorizontalAlignment.Center;
        art.VerticalAlignment = VerticalAlignment.Center;
        ((Grid)face.Child).Children.Add(art);
        return face;
    }

    // ---- the pictures ------------------------------------------------------

    /// <summary>Rows of page cards that wrap with the window: one card every 234 by 200.</summary>
    private static GridView GalleryCards(IEnumerable<FrameworkElement> cards)
    {
        var box = new Style(typeof(GridViewItem));
        foreach (var (p, v) in new (DependencyProperty, object)[]
                 {
                     (FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 12)), (Control.PaddingProperty, new Thickness(0)),
                     (FrameworkElement.MinWidthProperty, 0.0), (FrameworkElement.MinHeightProperty, 0.0),
                 })
            box.Setters.Add(new Setter(p, v));
        var gv = new GridView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false, IsTabStop = false,
                                Padding = new Thickness(0), ItemContainerStyle = box, Margin = new Thickness(-4, 0, 0, 0) };
        foreach (var c in cards) gv.Items.Add(c);
        return gv;
    }

    private IEnumerable<NotePage> GalleryOrder(IEnumerable<NotePage> pages) => _library.GallerySort switch
    {
        "Date" => pages.OrderByDescending(p => p.CreatedTicks),
        "Name" => pages.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
        _ => pages,
    };

    /// <summary>The last pages opened (U3), straight back into a page without its notebook. Pages of a
    /// locked notebook, and pages that are gone, are left out.</summary>
    private void BuildGalleryRecents(GalleryTone t)
    {
        var cards = new List<FrameworkElement>();
        foreach (var r in _library.Recents ?? new())
        {
            var (nb, sec, pg) = FindPageById(r.PageId);
            if (pg == null || nb!.PasswordHash != null) continue;
            cards.Add(MakePageChip(nb, sec!, pg, new SolidColorBrush(t.Dim), new SolidColorBrush(t.Ink), $"{nb.Name}, {sec!.Name}"));
        }
        if (cards.Count > 0) GalleryHost.Children.Add(GalleryCards(cards));
        else GalleryHost.Children.Add(GalleryNote("Nothing yet. A page you open shows up here.", t));
    }

    private static TextBlock GalleryNote(string text, GalleryTone t) =>
        new() { Text = text, FontSize = 14, Foreground = new SolidColorBrush(t.Dim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) };

    /// <summary>A locked notebook shows its name and nothing of its pages until it is opened.</summary>
    private void BuildGalleryLocked(Notebook nb, GalleryTone t)
    {
        GalleryHost.Children.Add(GalleryNote("This notebook is locked.", t));
        var open = new Button { Content = new TextBlock { Text = "Unlock", FontSize = 14, Foreground = new SolidColorBrush(t.Ink) }, Height = 32,
                                Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(0),
                                Background = new SolidColorBrush(t.Plate) };
        open.Click += async (_, _) => { if (await EnsureUnlockedAsync(nb)) BuildGallery(); };
        GalleryHost.Children.Add(open);
    }

    // ---- new things ---------------------------------------------------------

    /// <summary>The pill: a page in the section last worked in, or in the notebook's first.</summary>
    private async void GalleryNew_Click(object sender, RoutedEventArgs e)
    {
        if (_galleryNb is not { } nb) { GalleryNewNotebook_Click(sender, e); return; }
        if (!await EnsureUnlockedAsync(nb)) return;
        if (nb.Sections.Count == 0) { GalleryNewSection_Click(sender, e); return; }
        await GalleryNewPageAsync(nb, nb.Sections.FirstOrDefault(s => s.Id == _curSec?.Id) ?? nb.Sections[0], GalleryPill);
    }

    private void GalleryNewMore_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        if (_galleryNb is { } nb && !GalleryLocked(nb))
        {
            foreach (var s in nb.Sections.Take(GalSectionMenu))
                menu.Items.Add(ChromeUi.MenuItem($"New page in \u201C{s.Name}\u201D", Icons.Add, async () => await GalleryNewPageAsync(nb, s, GalleryPill)));
            if (nb.Sections.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(ChromeUi.MenuItem($"New section in \u201C{nb.Name}\u201D", Icons.PageSettings, () => GalleryNewSection_Click(this, new RoutedEventArgs())));
        }
        menu.Items.Add(ChromeUi.MenuItem("New notebook", Icons.Notebook, () => GalleryNewNotebook_Click(this, new RoutedEventArgs())));
        menu.Items.Add(ChromeUi.MenuItem("New folder", GalleryFolderMark, () => GalleryNewFolder_Click(this, new RoutedEventArgs())));
        menu.ShowAt((FrameworkElement)sender);
    }

    /// <summary>The empty part of the gallery's top line moves the window (76.2).</summary>
    private IEnumerable<Rect> GalleryCaption(double free)
    {
        yield return new Rect(0, 0, free, ChromeBars.Metrics.RowTop);
        double from = GalleryLeft.ActualOffset.X + GalleryLeft.ActualWidth + 6, to = GalleryRight.ActualOffset.X - 6;
        if (GalleryLeft.ActualWidth > 0 && to > from) yield return new Rect(from, 0, to - from, DragStripHeight);
    }
}
