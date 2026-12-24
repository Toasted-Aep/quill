using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// The EXPORT TENANT of <see cref="FloatingWindow"/> (UI-SPEC-V3 J) — the second
/// tenant after <see cref="SettingsWindow"/>, and deliberately built the same
/// way: the window owns the chrome (close upper-left, info upper-right, the
/// top-centre drag bar, the category divider row and the resize grips) and this
/// class only fills the content.
///
/// <para>The pane is the reference layout, top to bottom: <b>Format</b> — a row
/// of circular buttons with sub-labels, the selected one bold inside a ring,
/// with a one-line description of it underneath; <b>Region</b> — Screenshot,
/// Entire Drawing, Selection and a DYNAMIC final chip that is the page's own
/// size ("A4" on an A4 page, "Artboard" on an infinite one); <b>Options</b> —
/// Include Background and Include Grid as #78a19c toggle sliders;
/// <b>Details</b> — the true output size and a 100/200/400% scale; and the
/// #3282aa primary action.</para>
///
/// <para><b>Nothing here fakes a file.</b> Quill can write JPG, PNG, SVG, the
/// native .quill bundle, a flattened PDF and a vector PDF, and those are wired
/// through to the real exporters. It has no DXF writer and no PSD writer, so
/// DXF and PSD are SHOWN — the reference has them — but disabled, with a
/// tooltip that says why. PSD's reason CHANGED at §49.5 and the tooltip changed
/// with it: the layer model landed at 18 and the panel that reaches it at 49.5,
/// so what is missing is now the writer alone. The same rule governs the region chips and the two
/// option toggles: a combination the pipeline cannot honour is disabled and
/// explains itself rather than silently producing the wrong file.</para>
/// </summary>
public sealed class ExportWindow
{
    public sealed class Host
    {
        public required Func<InkSurface> Surface { get; init; }
        public required Func<NotePage?> Page { get; init; }
        public required Func<Notebook?> Notebook { get; init; }
        public required Func<Section?> Section { get; init; }
        /// <summary>(extension, file-type name) -> the picked file. Lives on the
        /// host because a picker has to be initialised with the window HWND.</summary>
        public required Func<string, string, Task<StorageFile?>> PickSave { get; init; }
        public required Action<string> Status { get; init; }
        public required Action<string> StatusProblem { get; init; }
        /// <summary>Renders a run of pages into the shared vector-page model —
        /// the multi-page path the section / notebook regions need.</summary>
        public required Func<IReadOnlyList<NotePage>, Task<List<PdfVectorPage>?>> CollectVectors { get; init; }
    }

    // =====================================================================
    // Formats
    // =====================================================================
    private enum Fmt { Jpg, Png, Svg, Dxf, Psd, Quill, PdfFlat, PdfVector }

    /// <summary>How a format is produced. Raster goes through a real capture of
    /// the surface; Vector through Quill's vector page model; Native writes the
    /// page's own JSON.</summary>
    private enum Kind { Raster, Vector, Native, None }

    private sealed record Def(
        Fmt Id, string Label, string Sub, Kind Kind,
        string Ext, string TypeName, string Desc, string? Disabled = null);

    private static readonly Def[] Formats =
    {
        new(Fmt.Jpg, "JPG", "Compressed", Kind.Raster, ".jpg", "JPEG image",
            "A compressed picture of the drawing. The smallest file here; flat colour and fine ink soften a little."),
        new(Fmt.Png, "PNG", "Lossless", Kind.Raster, ".png", "PNG image",
            "A lossless picture with transparency. The safe choice for sharing a drawing as an image."),
        new(Fmt.Svg, "SVG", "Vector", Kind.Vector, ".svg", "SVG vector image",
            "True vector paths in an open format — crisp at any size and editable in any vector app."),
        new(Fmt.Dxf, "DXF", "Vector", Kind.None, ".dxf", "DXF drawing",
            "CAD interchange vector paths.",
            "Quill has no DXF writer yet. It is shown here so the row matches the design, but exporting it would produce a file that is not really DXF."),
        new(Fmt.Psd, "PSD", "Lossless", Kind.None, ".psd", "Photoshop document",
            "A layered Photoshop document.",
            "Quill has no PSD writer yet. The layers themselves are real — the page carries them and the Layers panel sets them — but nothing here can write the file."),
        new(Fmt.Quill, ".quill", "Native", Kind.Native, ".quill", "Quill page",
            "Quill's own format: every stroke, image and text box exactly as stored, and re-importable with no loss."),
        new(Fmt.PdfFlat, "PDF", "Flattened", Kind.Raster, ".pdf", "PDF document",
            "A PDF whose page is one flattened image. Prints exactly as it looks; the ink is no longer selectable."),
        new(Fmt.PdfVector, "PDF", "Vector Paths", Kind.Vector, ".pdf", "PDF document",
            "A PDF of real vector paths with selectable text — ink stays crisp at any zoom."),
    };

    private static Def Find(Fmt f) => Formats.First(d => d.Id == f);

    // =====================================================================
    // Regions (V3 K.22). The six the user named, in their order:
    // Screenshot - Selection - Entire Page - Current Section - Current Notebook
    // - and the sixth, "just the page area".
    //
    // THE SIXTH IS CALLED "PAGE SIZE" and it renders as the size itself: on an
    // A4 page the chip reads "A4", on a 1920x1080 page it reads "1920x1080", and
    // on an infinite page it reads "No page size". "Page bounds" is engineering
    // vocabulary; "Artboard" is a second, different Concepts concept that this
    // pane's own Settings tab already uses for the reference frame, so reusing
    // it here would name two different rectangles the same thing. "Page size" is
    // the phrase the user already meets in Settings > Artboard Size and in the
    // page-size picker, it reads correctly beside "Entire Page" (that one is the
    // ink, this one is the sheet), and it is honest when there is no sheet at
    // all. The label stays DYNAMIC either way.
    // =====================================================================
    private enum Region { Screenshot, Selection, Drawing, CurrentSection, CurrentNotebook, PageSize }

    private readonly Host _h;
    private readonly FloatingWindow _win;

    private Fmt _fmt = Fmt.Png;
    private Region _region = Region.Drawing;
    private bool _includeBg = true;
    private bool _includeGrid = true;
    private int _scale = 1;
    private bool _busy;

    // The pane's live regions. Their CONTENTS are rebuilt in place by Sync() so
    // picking a chip never scrolls the pane back to the top; the containers
    // themselves are re-created by BuildRoot(), because a WinUI element may have
    // exactly one parent and the window rebuilds its tab content on a theme
    // change - re-adding the same instance to a fresh root throws.
    private StackPanel _formatRow = ChromeUi.Row(Gap);
    private TextBlock _formatDesc = ChromeUi.Caption("");
    private StackPanel _regionRow = ChromeUi.Row(Gap);
    private StackPanel _optionRows = new();
    private StackPanel _scaleRow = ChromeUi.Row(0);
    private TextBlock _sizeText = ChromeUi.Label("");
    private TextBlock _note = ChromeUi.Caption("");
    private Grid _actionHost = new();

    // 76.5: Concepts' numbers. The window's own margin, the space between two circles, and the
    // type, which is authored at scale here because Sync builds the rows again after every press.
    private const double Pad = 20, Gap = 12;
    private static double T(double size) => PanelFonts.Size("Export", size);

    public static ExportWindow Attach(Panel host, Host h) => new(host, h);

    private ExportWindow(Panel host, Host h)
    {
        _h = h;
        _win = FloatingWindow.Attach(host, 375, 660);
        _win.Title = "Export";
        _win.Tall = true;
        _win.ContentPadding = new Thickness(0, 0, 0, 14);
        _win.InfoRequested = () => _h.Status(
            "Pick a format, then the area to export and what to include. Anything Quill cannot write yet is switched off and says why.");
        _win.SetTabs(new (string, Func<FrameworkElement>)[] { ("Export", BuildRoot) });
    }

    public bool IsOpen => _win.IsOpen;
    public void Show() { _win.Show(); Sync(); }
    public void Hide() => _win.Hide();
    public void Toggle() { _win.Toggle(); if (_win.IsOpen) Sync(); }
    /// <summary>Rebuild after a theme change — this surface captures its colours
    /// at build time exactly like the settings window.</summary>
    public void Refresh() { if (_win.IsOpen) _win.RefreshContent(); }

    // =====================================================================
    // Layout
    // =====================================================================
    private FrameworkElement BuildRoot()
    {
        _formatRow = Strip();
        _formatDesc = Words("");
        _regionRow = Strip();
        _optionRows = new StackPanel { Margin = new Thickness(Pad, 2, Pad, 0) };
        _scaleRow = ChromeUi.Row(0);
        _sizeText = Words("");
        _note = Words("");
        _actionHost = new Grid { Margin = new Thickness(Pad, 12, Pad, 22) };

        var root = new StackPanel();

        root.Children.Add(Head("Format", 22));
        root.Children.Add(ChromeUi.HScroll(_formatRow));
        _formatDesc.Margin = new Thickness(Pad, 14, Pad, 0);
        root.Children.Add(_formatDesc);

        root.Children.Add(Head("Region", 24));
        root.Children.Add(Words("Select the area you'd like to export."));
        root.Children.Add(ChromeUi.HScroll(_regionRow));

        root.Children.Add(Head("Options", 26));
        root.Children.Add(Words("Select anything you'd like to include in the file."));
        root.Children.Add(_optionRows);

        root.Children.Add(Head("Details", 20));
        root.Children.Add(Fact("Output Size:", _sizeText));
        root.Children.Add(Fact("Scale:", _scaleRow));
        root.Children.Add(_note);

        Sync();
        // the button stays in the corner whatever the rest does (76.5)
        return new FloatingWindow.PinnedTab { Body = root, Foot = _actionHost };
    }

    private static StackPanel Strip() =>
        new() { Orientation = Orientation.Horizontal, Spacing = Gap, Padding = new Thickness(Pad, 0, Pad, 0) };

    private static TextBlock Head(string text, double above)
    {
        var t = ChromeUi.Heading(text);
        t.FontSize = T(PanelFonts.Text);
        t.Margin = new Thickness(Pad, above, Pad, 8);
        return t;
    }

    private static TextBlock Words(string text)
    {
        var t = ChromeUi.Caption(text);
        t.FontSize = T(PanelFonts.Text);
        t.Margin = new Thickness(Pad, 0, Pad, 10);
        return t;
    }

    /// <summary>One line of Details: its name in italics, then the fact, as Concepts writes it.</summary>
    private static FrameworkElement Fact(string name, FrameworkElement fact)
    {
        var tag = Words(name);
        tag.FontStyle = Windows.UI.Text.FontStyle.Italic;
        tag.Margin = fact.Margin = new Thickness(0);
        tag.VerticalAlignment = fact.VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, MinHeight = 30, Margin = new Thickness(Pad, 0, Pad, 0) };
        row.Children.Add(tag);
        row.Children.Add(fact);
        return row;
    }

    /// <summary>One scale as a word, the one in use underlined.</summary>
    private Button ScaleWord(int scale, bool enabled, string? why)
    {
        bool on = _scale == scale;
        var t = Words($"{scale * 100}%");
        t.Margin = new Thickness(0);
        if (on) { t.TextDecorations = Windows.UI.Text.TextDecorations.Underline; t.Foreground = new SolidColorBrush(ChromeUi.Ink); }
        if (!enabled) t.Opacity = 0.5;
        var b = StripScroll.Bare(t, on ? $"{scale * 100}%, chosen" : $"{scale * 100}%", () => { if (enabled) { _scale = scale; Sync(); } });
        b.Padding = new Thickness(8, 5, 8, 5);
        ToolTipService.SetToolTip(b, why ?? $"{scale * 100}%");
        return b;
    }

    // The areas' pictures, on the 24 grid: Quill's own drawings (76.5).
    private static string RegionMark(Region r) => r switch
    {
        Region.Screenshot => "M3.5 5.5 H20.5 V16.5 H3.5 Z M8.5 19.5 H15.5",
        Region.Selection => "M4 8 V5 H7.5 M10.5 5 H13.5 M16.5 5 H20 V8 M20 10.5 V13.5 M20 16 V19 H16.5 M13.5 19 H10.5 M7.5 19 H4 V16 M4 13.5 V10.5",
        Region.Drawing => "M4 5 H20 V19 H4 Z M7.2 14.6 C8.6 9 10.4 8.6 11.2 11.6 S13.8 15.6 16.8 9.4",
        Region.CurrentSection => "M8.5 4 H19.5 V17 H8.5 Z M5 7 V20 H16",
        Region.CurrentNotebook => "M6 4 H18.5 V20 H6 Z M9.3 4 V20 M12.4 8.4 H15.6",
        _ => "M6 4 H14.2 L18 7.8 V20 H6 Z M14.2 4 V7.8 H18",
    };

    // =====================================================================
    // State -> UI. Every chip that the chosen format cannot honour is
    // DISABLED and carries the reason; nothing is quietly dropped.
    // =====================================================================
    private void Sync()
    {
        using var scope = ChromeUi.PaneInk();
        var def = Find(_fmt);

        // ---- format row -------------------------------------------------
        _formatRow.Children.Clear();
        foreach (var d in Formats)
        {
            var f = d;
            bool enabled = f.Disabled == null;
            var face = ChromeUi.Label(f.Label, strong: true);
            face.FontSize = T(PanelFonts.Text);
            _formatRow.Children.Add(ChromeUi.CircleOption(
                face, f.Label + " " + f.Sub, f.Sub, T(PanelFonts.Small), _fmt == f.Id, enabled,
                enabled ? f.Desc : f.Desc + "  —  " + f.Disabled,
                () => { _fmt = f.Id; ClampRegion(); Sync(); }));
        }
        _formatDesc.Text = def.Disabled == null ? def.Desc : def.Desc + "  " + def.Disabled;

        // ---- region row ---------------------------------------------------
        _regionRow.Children.Clear();
        foreach (var (r, label, tip, on) in RegionOptions())
        {
            var rr = r;
            _regionRow.Children.Add(ChromeUi.CircleOption(
                Icons.Mark(RegionMark(rr), ChromeUi.Ink, 32, stroked: true, thickness: 1.1), label, label, T(PanelFonts.Small),
                _region == rr, on, tip ?? label, () => { _region = rr; Sync(); }));
        }

        // ---- options ------------------------------------------------------
        _optionRows.Children.Clear();
        var (bgOn, bgWhy) = BackgroundOption(def);
        var (gridOn, gridWhy) = GridOption(def);
        _optionRows.Children.Add(ChromeUi.ToggleRow("Include Background",
            bgOn && _includeBg || !bgOn && ForcedBackground(def),
            v => _includeBg = v, bgOn, bgWhy, T(PanelFonts.Text)));
        _optionRows.Children.Add(ChromeUi.ToggleRow("Include Grid",
            gridOn && _includeGrid, v => _includeGrid = v, gridOn, gridWhy, T(PanelFonts.Text)));

        // ---- details ------------------------------------------------------
        _scaleRow.Children.Clear();
        bool scalable = def.Kind == Kind.Raster;
        foreach (int s in new[] { 1, 2, 4 })
        {
            _scaleRow.Children.Add(ScaleWord(s, scalable,
                scalable ? null : "Scale applies to the pixel formats. " + def.Label + " is not rendered to pixels."));
        }

        var size = OutputSize(def);
        _sizeText.Text = size == null ? "—" : $"{size.Value.W} x {size.Value.H}px @96ppi";
        _note.Text = DetailNote(def);
        _note.Margin = new Thickness(Pad, _note.Text.Length > 0 ? 8 : 0, Pad, 0);

        // ---- action -------------------------------------------------------
        _actionHost.Children.Clear();
        if (def.Disabled != null)
        {
            var blocked = ChromeUi.PrimaryButton("Export " + def.Label, () => { });
            blocked.IsEnabled = false;
            ToolTipService.SetToolTip(blocked, def.Disabled);
            _actionHost.Children.Add(blocked);
        }
        else
        {
            var go = ChromeUi.PrimaryButton(_busy ? "Exporting…" : "Export " + def.Label, () => _ = RunAsync());
            go.IsEnabled = !_busy && _h.Page() != null;
            _actionHost.Children.Add(go);
        }
    }

    /// <summary>A format change can strand the region on a chip it cannot use.</summary>
    private void ClampRegion()
    {
        foreach (var (r, _, _, on) in RegionOptions())
            if (r == _region && on) return;
        _region = Region.Drawing;
    }

    private IEnumerable<(Region R, string Label, string? Tip, bool Enabled)> RegionOptions()
    {
        var def = Find(_fmt);
        var s = _h.Surface();
        bool raster = def.Kind == Kind.Raster;
        string vectorWhy = "Quill's vector page always carries the whole drawing, so " + def.Label + " ignores the other regions.";
        string nativeWhy = "The native format always carries the whole page.";
        string? why = def.Kind switch
        {
            Kind.Vector => vectorWhy,
            Kind.Native => nativeWhy,
            Kind.None => def.Disabled,
            _ => null,
        };

        yield return (Region.Screenshot, "Screenshot",
            why ?? "Exactly what is on screen right now, at its on-screen size.", raster);

        bool hasSel = s.HasSelection && !s.SelectionBoundsWorld.IsEmpty;
        yield return (Region.Selection, "Selection",
            !hasSel ? "Nothing is selected. Lasso some ink first." : why ?? "Just the selected ink.",
            raster && hasSel);

        yield return (Region.Drawing, "Entire Page",
            def.Kind == Kind.None ? def.Disabled : "Every stroke, shape, image and text box on this page, framed tightly.",
            def.Kind != Kind.None);

        // ---- the two multi-page regions -----------------------------------
        // Only the formats that can actually HOLD more than one page are
        // offered them. A PNG of "the current notebook" would have to be either
        // one giant sheet or a silent pick of one page, and neither is what the
        // chip says, so it is switched off and says so.
        int secPages = _h.Section()?.Pages.Count ?? 0;
        int nbPages = _h.Notebook()?.Sections.Sum(x => x.Pages.Count) ?? 0;
        string multiWhy = def.Label + " holds exactly one page. Export to PDF or .quill for a whole section or notebook.";

        yield return (Region.CurrentSection,
            secPages > 1 ? $"Current Section ({secPages})" : "Current Section",
            !Multi(def) ? multiWhy
                        : secPages == 0 ? "This section has no pages."
                        : $"All {secPages} page(s) of “{_h.Section()?.Name}”, in order.",
            Multi(def) && secPages > 0);

        yield return (Region.CurrentNotebook,
            nbPages > 1 ? $"Current Notebook ({nbPages})" : "Current Notebook",
            !Multi(def) ? multiWhy
                        : nbPages == 0 ? "This notebook has no pages."
                        : $"All {nbPages} page(s) of “{_h.Notebook()?.Name}”, every section in order.",
            Multi(def) && nbPages > 0);

        // The DYNAMIC sixth chip: the page's own sheet, named after its size.
        yield return (Region.PageSize, PageSizeLabel(),
            why ?? (ArtboardRect() == null
                ? "This page has no size set — it is the infinite canvas — so there is no sheet to cut to. Set one in Settings ▸ Artboard Size."
                : "Just the page area: the sheet itself, whatever is or is not drawn on it."),
            raster && ArtboardRect() != null);
    }

    /// <summary>Can this format carry more than one page?</summary>
    private static bool Multi(Def d) => d.Id is Fmt.PdfFlat or Fmt.PdfVector or Fmt.Quill;

    /// <summary>The sixth region's DYNAMIC label: "A4" on an A4 page, the real
    /// preset name for every other preset, the literal dimensions for a custom
    /// page, and an honest "No page size" on the infinite canvas — never a
    /// static word like "Page" that tells the user nothing.</summary>
    private string PageSizeLabel()
    {
        var p = _h.Page();
        if (p == null || p.PageSize == PageSizePreset.Infinite) return "No page size";
        if (p.PageSize == PageSizePreset.Custom)
            return PageSizes.TryResolve(p, out double w, out double h)
                ? $"{Math.Round(w)} x {Math.Round(h)}"
                : "No page size";
        return PageSizes.Find(p.PageSize)?.Name ?? "Page size";
    }

    private Rect? ArtboardRect()
    {
        var p = _h.Page();
        if (p == null || !PageSizes.TryResolve(p, out double w, out double h)) return null;
        return new Rect(0, 0, w, h);
    }

    // ---- option availability -------------------------------------------
    private static bool ForcedBackground(Def d) => d.Id == Fmt.Jpg;

    private static (bool On, string? Why) BackgroundOption(Def d) => d.Kind switch
    {
        Kind.Raster when d.Id == Fmt.Jpg =>
            (false, "JPEG has no transparency, so the background is always written."),
        Kind.Raster => (true, null),
        Kind.Vector when d.Id == Fmt.Svg => (true, null),
        Kind.Vector => (false, "Quill's PDF writer always paints the page colour behind the paths."),
        Kind.Native => (false, "The native format stores the page's background as data; it is never dropped."),
        _ => (false, d.Disabled),
    };

    private static (bool On, string? Why) GridOption(Def d) => d.Kind switch
    {
        Kind.Raster => (true, null),
        Kind.Vector => (false, "Quill's vector page carries ink, images and text. The grid is drawn by the canvas and has no vector geometry to export."),
        Kind.Native => (false, "The native format stores the grid setting itself, so it is always kept."),
        _ => (false, d.Disabled),
    };

    // =====================================================================
    // Output size — computed from the SAME numbers the export uses, so the
    // Details block is a promise rather than a decoration.
    // =====================================================================
    private (int W, int H)? OutputSize(Def def)
    {
        var s = _h.Surface();
        if (_h.Page() == null) return null;
        if (def.Kind == Kind.Native) return null;
        // A run of pages has no single pixel size; the note below reports the
        // page count instead of inventing one.
        if (IsMultiPage) return null;

        if (def.Kind == Kind.Vector)
        {
            var c = s.ContentBoundsWorld();
            if (c == null) return null;
            return ((int)Math.Round(c.Value.Width + 56), (int)Math.Round(c.Value.Height + 56));
        }

        if (_region == Region.Screenshot)
            return ((int)Math.Round(s.ActualWidth * _scale), (int)Math.Round(s.ActualHeight * _scale));

        var r = RegionRect();
        if (r == null) return null;
        return ((int)Math.Round(r.Value.Width * _scale), (int)Math.Round(r.Value.Height * _scale));
    }

    private Rect? RegionRect()
    {
        var s = _h.Surface();
        switch (_region)
        {
            case Region.Drawing: return s.ContentBoundsWorld();
            case Region.Selection:
                var sel = s.SelectionBoundsWorld;
                return s.HasSelection && !sel.IsEmpty ? sel : null;
            case Region.PageSize: return ArtboardRect() ?? s.ContentBoundsWorld();
            default: return null;
        }
    }

    /// <summary>The pages the chosen region covers. One for the single-page
    /// regions, the section's or the notebook's run for the two multi-page
    /// ones.</summary>
    private IReadOnlyList<NotePage> RegionPages()
    {
        switch (_region)
        {
            case Region.CurrentSection:
                return _h.Section()?.Pages.ToList() ?? new List<NotePage>();
            case Region.CurrentNotebook:
                return _h.Notebook()?.Sections.SelectMany(x => x.Pages).ToList() ?? new List<NotePage>();
            default:
                var p = _h.Page();
                return p == null ? new List<NotePage>() : new List<NotePage> { p };
        }
    }

    private bool IsMultiPage => _region is Region.CurrentSection or Region.CurrentNotebook;

    private string DetailNote(Def def)
    {
        if (IsMultiPage)
        {
            int n = RegionPages().Count;
            return def.Kind == Kind.Native
                ? $"{n} page(s) written into one .quill bundle, structure and all."
                : $"{n} page(s), one PDF page each, in order. A run of pages has no single pixel size.";
        }
        return def.Kind switch
        {
            Kind.Native => "The native bundle keeps the page verbatim — size, scale and region do not apply.",
            Kind.Vector => "Vector output has no pixel size of its own; the figure above is the page's own units.",
            Kind.None => def.Disabled ?? "",
            _ => "",
        };
    }

    // =====================================================================
    // Doing it
    // =====================================================================
    private async Task RunAsync()
    {
        if (_busy) return;
        var def = Find(_fmt);
        var page = _h.Page();
        if (page == null || def.Disabled != null) return;

        _busy = true;
        Sync();
        try
        {
            var file = await _h.PickSave(def.Ext, def.TypeName);
            if (file == null) return;
            switch (def.Kind)
            {
                case Kind.Raster: await WriteRasterAsync(def, file); break;
                case Kind.Vector: await WriteVectorAsync(def, file); break;
                case Kind.Native: await WriteNativeAsync(file); break;
            }
        }
        catch (Exception ex)
        {
            _h.StatusProblem("Export failed: " + ex.Message);
        }
        finally
        {
            _busy = false;
            Sync();
        }
    }

    // ---- raster ---------------------------------------------------------
    private async Task WriteRasterAsync(Def def, StorageFile file)
    {
        // A flattened PDF is the one raster format that can hold a run of pages.
        if (IsMultiPage && def.Id == Fmt.PdfFlat)
        {
            var vps = await _h.CollectVectors(RegionPages());
            if (vps == null) return;
            if (vps.Count == 0) { _h.Status("Nothing to export."); return; }
            await FileIO.WriteBytesAsync(file, PdfExporter.CreateVector(vps));
            _h.Status($"Exported {file.Name} — {vps.Count} page(s).");
            return;
        }

        var s = _h.Surface();
        if (s.ActualWidth >= 10 && s.ActualHeight >= 10 &&
            !TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, s.TryFlushForExport()))
            return;
        var cap = await CaptureAsync();
        if (cap == null) { _h.StatusProblem("Could not capture the page. Try again."); return; }
        var (px, w, h) = cap.Value;

        if (def.Id == Fmt.PdfFlat)
        {
            await FileIO.WriteBytesAsync(file, PdfExporter.Create(new[] { new PdfPageImage(w, h, px) }));
            _h.Status($"Exported {file.Name} — {w} x {h} px, flattened.");
            return;
        }

        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(
            def.Id == Fmt.Jpg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8,
            def.Id == Fmt.Jpg ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Premultiplied,
            (uint)w, (uint)h, 96, 96, px);
        await encoder.FlushAsync();
        _h.Status($"Exported {file.Name} — {w} x {h} px.");
    }

    /// <summary>Renders the surface at the resolution the Details block promised
    /// and crops it to the chosen region. Every switch it flips — the chromeless
    /// flag, the two Omit flags and the view itself — is restored in the finally,
    /// so an export can never leave the editor in export state.</summary>
    private async Task<(byte[] Px, int W, int H)?> CaptureAsync()
    {
        var s = _h.Surface();
        if (s.ActualWidth < 10 || s.ActualHeight < 10) return null;

        var saved = s.GetView();
        s.ExportChromeless = true;
        s.ExportOmitBackground = !_includeBg && !ForcedBackground(Find(_fmt));
        s.ExportOmitGrid = !_includeGrid;
        try
        {
            Rect? world = _region == Region.Screenshot ? null : RegionRect();
            if (world is { } r && r.Width > 0 && r.Height > 0) s.FitToRect(r, 0);

            var view = s.GetView();
            // The crop box in SCREEN units, and the render scale that makes the
            // cropped result exactly the promised pixel size.
            Rect crop;
            double renderScale;
            if (world is { } wr)
            {
                double x = wr.X * view.Zoom + view.Offset.X;
                double y = wr.Y * view.Zoom + view.Offset.Y;
                crop = new Rect(x, y, wr.Width * view.Zoom, wr.Height * view.Zoom);
                renderScale = view.Zoom <= 0 ? _scale : _scale / view.Zoom;
            }
            else
            {
                crop = new Rect(0, 0, s.ActualWidth, s.ActualHeight);
                renderScale = _scale;
            }

            // A render target has a hard texture ceiling; clamp rather than fail,
            // and let the status line report what was actually written.
            double maxDim = Math.Max(s.ActualWidth, s.ActualHeight) * renderScale;
            if (maxDim > 8192) renderScale *= 8192 / maxDim;

            s.Refresh();
            await Task.Delay(140);   // let Win2D and the text layer land

            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(s, (int)Math.Round(s.ActualWidth * renderScale),
                                     (int)Math.Round(s.ActualHeight * renderScale));
            var buffer = (await rtb.GetPixelsAsync()).ToArray();
            int fw = rtb.PixelWidth, fh = rtb.PixelHeight;

            double sx = fw / s.ActualWidth, sy = fh / s.ActualHeight;
            int cx = (int)Math.Clamp(Math.Round(crop.X * sx), 0, fw - 1);
            int cy = (int)Math.Clamp(Math.Round(crop.Y * sy), 0, fh - 1);
            int cw = (int)Math.Clamp(Math.Round(crop.Width * sx), 1, fw - cx);
            int ch = (int)Math.Clamp(Math.Round(crop.Height * sy), 1, fh - cy);
            if (cx == 0 && cy == 0 && cw == fw && ch == fh) return (buffer, fw, fh);
            return (Crop(buffer, fw, cx, cy, cw, ch), cw, ch);
        }
        finally
        {
            s.ExportChromeless = false;
            s.ExportOmitBackground = false;
            s.ExportOmitGrid = false;
            s.SetView(saved.Offset, saved.Zoom);
            s.Refresh();
        }
    }

    private static byte[] Crop(byte[] src, int srcW, int x, int y, int w, int h)
    {
        var dst = new byte[w * h * 4];
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(src, ((y + row) * srcW + x) * 4, dst, row * w * 4, w * 4);
        return dst;
    }

    // ---- vector ---------------------------------------------------------
    private async Task WriteVectorAsync(Def def, StorageFile file)
    {
        var s = _h.Surface();

        // A section or a notebook goes through the SAME collector the top bar's
        // section / notebook PDF commands use, so the two can never disagree
        // about what "the whole notebook" means.
        if (IsMultiPage)
        {
            var pages = RegionPages();
            var vps = await _h.CollectVectors(pages);
            if (vps == null) return;
            if (vps.Count == 0) { _h.Status("Nothing to export."); return; }
            await FileIO.WriteBytesAsync(file, PdfExporter.CreateVector(vps));
            _h.Status($"Exported {file.Name} — {vps.Count} vector page(s), ink crisp and text selectable.");
            return;
        }

        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, s.TryFlushForExport())) return;
        var vp = await s.BuildVectorPageAsync(28);
        if (vp == null) { _h.Status("Nothing to export."); return; }

        // SVG paints pg.Background as a full-bleed rect, so "none" is a real
        // transparent background rather than a white one pretending to be one.
        if (def.Id == Fmt.Svg && !_includeBg) vp = vp with { Background = "none" };

        if (def.Id == Fmt.Svg)
        {
            await FileIO.WriteTextAsync(file, HtmlSvgExporter.PageToSvg(vp));
            _h.Status($"Exported {file.Name} — a true vector image, crisp at any zoom.");
            return;
        }
        await FileIO.WriteBytesAsync(file, PdfExporter.CreateVector(new[] { vp }));
        _h.Status($"Exported {file.Name} — vector paths, selectable text.");
    }

    // ---- native ---------------------------------------------------------
    /// <summary>The page inside a one-notebook library, which is exactly what
    /// Quill's own importer reads back (LibraryStore.Merge), so a .quill file
    /// round-trips instead of being a private snapshot.</summary>
    private async Task WriteNativeAsync(StorageFile file)
    {
        var page = _h.Page();
        if (page == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, _h.Surface().TryFlushForExport())) return;

        var bundle = new Library();
        var nb = new Notebook
        {
            Name = _h.Notebook()?.Name ?? page.Name,
            Color = _h.Notebook()?.Color ?? "#D97757",
        };
        bundle.Notebooks.Add(nb);

        if (_region == Region.CurrentNotebook && _h.Notebook() is { } wholeNb)
        {
            // The real structure, not a flattening: sections stay sections.
            foreach (var src in wholeNb.Sections)
            {
                var copy = new Section { Name = src.Name };
                copy.Pages.AddRange(src.Pages);
                nb.Sections.Add(copy);
            }
        }
        else if (_region == Region.CurrentSection && _h.Section() is { } wholeSec)
        {
            var copy = new Section { Name = wholeSec.Name };
            copy.Pages.AddRange(wholeSec.Pages);
            nb.Sections.Add(copy);
        }
        else
        {
            var sec = new Section { Name = _h.Section()?.Name ?? "Section" };
            sec.Pages.Add(page);
            nb.Sections.Add(sec);
        }

        var json = JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
        await FileIO.WriteTextAsync(file, json);
        int n = nb.Sections.Sum(x => x.Pages.Count);
        _h.Status($"Exported {file.Name} — {n} page(s) in Quill's own format; open it with Settings ▸ Import.");
    }
}
