using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// THE TWO FLOATING BARS (UI-SPEC-V3 I). When the radial dial is the tool
/// surface the top bar stops being the place tools live, and two liquid-glass
/// bars take over:
///
/// <para><b>Top-left</b>, sitting directly ABOVE the docked dial: the
/// notebook-gallery icon, the live page name (renamable from here — and the
/// page surface stops drawing its own name and date the moment this bar is
/// up), then a TRANSPARENT DIVIDER, then Layers, Precision and Objects.</para>
///
/// <para><b>Top-right</b>: the zoom and tilt readouts with a lock, a
/// transparent divider, then Import, Export, Settings and Help (section 5's
/// `?`, which raises the generated shortcut sheet).</para>
///
/// <para>The "transparent divider" is literal: each bar is TWO glass panels
/// with a real gap between them, so the page shows through the seam exactly as
/// it does in the reference — not a hairline drawn on one continuous panel.</para>
///
/// <para><b>Layout constants live in <see cref="Metrics"/>, in one block</b>, so
/// the measured-reference pass can true them up without hunting through the
/// build code.</para>
///
/// <para>The dial docks 15 DIPs from the top edge, so there is no "above" until
/// it moves: this class pushes its measured height into
/// <see cref="ToolWheel.TopInset"/> and the dial re-parks below it.</para>
/// </summary>
public sealed class ChromeBars
{
    /// <summary>Every number the two clusters are laid out with, in ONE block.
    /// All of it is measured — docs/CONCEPTS-UI-REFERENCE.md §1.3 / §1.7 — so a
    /// refinement pass changes numbers here and nowhere else.</summary>
    public static class Metrics
    {
        /// <summary><b>THE ONE SWITCH.</b> The reference proves Concepts' two
        /// clusters are BARE: five vertical luminance profiles across the whole
        /// status-bar band return mean 0.00, max 0, one unique value — pixel
        /// identical to the canvas behind them (§1.3 "PROOF", §1.7). Concepts'
        /// own "floating UI" wording means drawn OVER the canvas, not a floating
        /// card. Set this to true to get the liquid-glass cards back; it is the
        /// only line that has to change.</summary>
        public const bool GlassBars = false;

        /// <summary><b>THE PRO SWITCH, and it is off.</b> 15.3 originally had a
        /// `PRO` badge ride down into the fullscreen cluster with the bracket;
        /// the user has since asked for it to come out — "remove pro button for
        /// now, keep it in code for possible reuse much later" — so the
        /// fullscreen cluster is now
        /// <c>[ ] | 10% 0deg down up gear ?</c>.
        ///
        /// <para>The badge's construction path is RETAINED AND LIVE, not
        /// commented out and not deleted: <see cref="ProBadge"/> still compiles,
        /// is still referenced, and turning this to true puts it back. Commented
        /// code bit-rots silently and does not survive the next refactor of the
        /// method it sat in; code that still compiles does.</para>
        ///
        /// <para>It is read in a condition alongside a field rather than on its
        /// own, so the compiler never sees a constant-false <c>if</c> and never
        /// reports the call unreachable — the build stays at zero
        /// warnings.</para></summary>
        public const bool ProBadgeVisible = false;

        // ---- measured (docs/CONCEPTS-UI-REFERENCE.md §1.3, §1.7) ----
        /// <summary>Hit target per icon. Measured 84 physical px on both
        /// clusters, uniform.</summary>
        public const double IconPitch = 42;
        /// <summary>The glyph itself inside that target. Measured 27–32 phys.</summary>
        public const double GlyphSize = 16;
        /// <summary>Symmetric left and right margins. Measured 61.5 / 62.5 phys
        /// from the window edge to the first / last glyph centre.</summary>
        public const double EdgeMargin = 31;
        /// <summary>Row centre sits 31 DIP below the title bar, so a 42 DIP
        /// target starts 10 DIP down.</summary>
        public const double RowTop = 31 - IconPitch / 2;
        /// <summary>The divider rule: 1 x 16 DIP. Left cluster, between the
        /// gallery icon and the page name — and, in fullscreen only, right
        /// cluster too (15.3). Colour below.</summary>
        public const double DividerW = 1, DividerH = 16;
        /// <summary>Gaps around the divider: 27 phys from the glyph, 23 phys to
        /// the name — 13.5 and 11.5 DIP.</summary>
        public const double DividerGapL = 13.5, DividerGapR = 11.5;
        /// <summary>Gaps around the FULLSCREEN divider, which is a different
        /// situation from the left cluster's: that one separates a 42 DIP slot
        /// from a text run and needs the measured 13.5/11.5, while this one sits
        /// between TWO 42 DIP slots, each already carrying ~13 DIP of its own
        /// padding around a 16 DIP glyph. Reusing 13.5/11.5 here would put ~51
        /// DIP between the bracket and the lock, roughly twice the gap 15.3's
        /// `[ ]  │  10%` shows.</summary>
        public const double FsDividerGapL = 3, FsDividerGapR = 3;
        /// <summary>Active-menu indicator: TWO SEPARATE underlines, one centred
        /// under each active toggle — never one bar spanning the group.</summary>
        public const double UnderlineW = 40, UnderlineH = 2;
        /// <summary>Top of the dial's ring: Concepts' own, measured 24 Dec 2026 (§76.4).
        /// It was 52, level with the row's lower edge.</summary>
        public const double DialRimTop = 67;
        /// <summary>The row's lower edge, where the pen bar starts.</summary>
        public const double RowBottom = RowTop + IconPitch;

        public const double TitleMaxWidth = 190, TitleMinWidth = 48;
        /// <summary>The page name's size: Concepts' own, measured.</summary>
        public const double TitleSize = 14;
        /// <summary>Clear page kept between the two clusters (§76.2).</summary>
        public const double RowGap = 24;
        public const double ReadoutWidth = 52;

        // ---- §17.2, the corner buttons' ground ------------------------
        /// <summary>Size of a corner button's page-coloured plate, INSIDE its
        /// measured <see cref="IconPitch"/> hit target. A diameter when §17.2
        /// drew it as a circle; §17.18.2 makes it the SIDE of a square, and the
        /// number is unchanged so the row's spacing is too.
        ///
        /// <para>§76.2: the FULL target, so the plates of a cluster touch and the grid
        /// stops once at the cluster's edge. Measured on Concepts of 24 Dec 2026: the
        /// grid is cut out of one 42 DIP band behind the whole cluster, the name
        /// included. It was 34, with grid showing between the buttons.</para></summary>
        public const double GroundDiameter = 42;

        /// <summary>The plates' corner. §17.18.2 made them squares with 4 DIP taken off;
        /// §76.2 makes it 0, because the plates of a cluster touch now and a radius
        /// would leave specks of grid between them.</summary>
        public const double GroundCorner = 0;

        /// <summary>§17.2: the zoom and tilt readouts take "a rounded-end capsule
        /// sized to their text". Same height as the circles' diameter, so the two
        /// shapes read as one family; the width is whatever the text needs.
        ///
        /// <para>§17.18.2 leaves these alone on purpose: "they are sized to their
        /// text, and a square cannot be."</para></summary>
        public const double StadiumH = GroundDiameter, StadiumPadX = 10;

        // ---- glass mode only (ignored while GlassBars is false) ----
        public const double PanelGap = 8;
        public const double BarRadius = 17;
    }

    /// <summary>§17.2'S GROUND, AND THE ONE RULE ABOUT WHAT MAY BE DRAWN ON IT.
    ///
    /// <para>The corner buttons take "a background that mimics the page colour,
    /// so the button almost disappears into the page — but the page's grid and
    /// texture do NOT continue across it, and that discontinuity is what makes
    /// the button findable". So this is the PAGE's colour EXACTLY, not a raised
    /// or tinted variant of it: the plate is meant to be the same colour as the
    /// paper, and the only thing distinguishing it is that the grain and the grid
    /// stop at its edge. Raising it even a step would trade the effect §17.2
    /// describes for an ordinary button.</para>
    ///
    /// <para><b>§24: IT WAS READING THE WRONG SOURCE, AND THIS IS THE PARAGRAPH
    /// THAT SAID SO.</b> What stood here recorded a "known gap": that §17.18.1
    /// had observed the plate is invisible on a plain page with no grain or grid
    /// to interrupt, that §17.18.2 applied that observation to these frames, and
    /// that §17.19 then superseded §17.18.1 outright and left them with no rule
    /// to fix them. Every step of that is true and the conclusion was still
    /// wrong, because it accepted the premise that this line was reading the page
    /// at all. IT WAS NOT. It was <c>PageTheme.Ground</c>, and
    /// <c>MainWindow.ResolveGround</c> returns the paper only when
    /// <c>ThemeSource == "Page"</c> — a field that DEFAULTS to <c>"Manual"</c>.
    /// On a default install this plate was a fixed shell colour, measured
    /// byte-identical <c>#0F0E10</c> on OLED black, Darkprint, Brown Paper, a
    /// custom red, Blueprint and Plain White across three screen runs. On Plain
    /// White that is 18.77:1 and ΔL* 94.9 — the maximum contrast sRGB has, from
    /// the section that asked for a button which almost disappears. It was never
    /// a value that needed a nudge. It was the wrong source, and no adjustment to
    /// a wrong source could have been right on more than one paper at a
    /// time.</para>
    ///
    /// <para>So it reads <see cref="PagePlate"/> now — the LIVE page's ground,
    /// through the same shared formula the dial's plates use, at
    /// <see cref="PagePlate.Full"/>, the endpoint where the base grey drops out
    /// of the mix and the page's own colour is all that remains. §17.18.1's
    /// observation still stands and is still unanswered: on a plain black or
    /// plain white page there is no grain or grid for the plate to interrupt, so
    /// the frame is findable only by its mark. That is a question for the user,
    /// and the one thing to change if they want a lift is the <c>Full</c> passed
    /// below — <c>PagePlate.Tint</c> would give these frames the dial's grey
    /// instead.</para>
    ///
    /// <para>The discontinuity needs no code. The grid and the paper texture are
    /// painted by <see cref="InkSurface"/> into the Win2D canvas UNDERNEATH these
    /// WinUI elements, so an opaque patch of the ground colour interrupts them by
    /// construction. <see cref="PagePlate.Of"/> is always fully opaque, which is
    /// what makes that true.</para>
    ///
    /// <para><b>What may be drawn on it — and why the mark had to move too.</b>
    /// §17.4's fault was a mark whose contrast had been tested against a
    /// NEIGHBOURING surface's token, so it passed the test and still vanished on
    /// the ground it was actually drawn on. The mark here used to be
    /// <see cref="ChromeUi.Ink"/> = <c>PageTheme.OnSurface</c>, and the reason
    /// that was the right pairing was NOT that it read well — it was that
    /// <c>OnSurface</c> is selected by <c>IsDark</c>, i.e. keyed to
    /// <c>PageTheme.Ground</c>, the very ground this plate has just stopped
    /// using. Left alone it would have been §17.4 for a third time. So every mark
    /// these two bars draw is keyed to the PAGE now, through
    /// <see cref="BarInk"/>: not only the glyphs standing on a plate but the page
    /// name, the divider and the readouts as well, because all of them float over
    /// the page and always did — a bar that keys half its marks to the page and
    /// half to the shell is a rule nobody can hold. Measured over the nine
    /// shipped papers the mark-on-plate ratio runs 3.66:1 (Brown Paper) to
    /// 17.96:1 (Plain White), every one clear of the 3:1 floor a non-text mark
    /// needs. The table is in §24.</para></summary>
    private Color PageGround()
    {
        try { return PagePlate.Ground(_h.Surface().Page); }
        catch { return PageTheme.Ground; }
    }

    /// <summary>§17.2's plate: the page's own colour, through the shared
    /// formula's <see cref="PagePlate.Full"/> endpoint.
    ///
    /// <para>NOT static any more, and that is the whole of the change. A static
    /// factory had no live page to read, so it reached for the one global that
    /// looked like a page colour and was not one.</para></summary>
    private SolidColorBrush GroundBrush() => new(PagePlate.Of(PageGround(), PagePlate.Full));

    /// <summary>The mark for these two bars, keyed to the PAGE they float over
    /// rather than to the shell's ground. See <see cref="GroundBrush"/> for why
    /// those two part company and why reaching for the shell's token here is
    /// §17.4's defect wearing a new name.</summary>
    private Color BarInk() => PagePlate.Ink(PageGround());

    /// <summary>Secondary ink for the bars — the same relation
    /// <c>PageTheme.OnSurfaceMuted</c> has to <c>OnSurface</c>, carried onto the
    /// page-keyed mark instead of the shell-keyed one.</summary>
    private Color BarDim() => PageTheme.WithAlpha(BarInk(), 140);

    public sealed class Host
    {
        /// <summary>The page-editing delegate bundle the settings window already
        /// owns. Sharing it — instead of declaring a second copy — is what keeps
        /// MainWindow's footprint to one wiring block.</summary>
        public required Func<SettingsWindow.Host> PageOps { get; init; }
        public required Func<InkSurface> Surface { get; init; }
        public required Func<Notebook?> Notebook { get; init; }
        public required Func<Section?> Section { get; init; }
        public required ToolWheel Wheel { get; init; }
        /// <summary>The other tool surface (section 2). Gets the same headroom as
        /// the dial - the chrome bar sits above WHICHEVER of the two is up.</summary>
        public PenBar? Bar { get; init; }

        public required Action OpenGallery { get; init; }
        /// <summary>§76.2: the menu behind the three lines, built when it opens.</summary>
        public required Func<MenuFlyout> AppMenu { get; init; }
        /// <summary>Where this page lives: notebook, section, page. The row shows only
        /// the page's name, as Concepts does; the rest is in its tooltip.</summary>
        public required Func<string> PagePath { get; init; }
        /// <summary>15.3: the `[ ]` bracket that LEADS the fullscreen cluster is
        /// the ordinary way back out of fullscreen — the hover strip is only the
        /// shortcut. It calls the same toggle the caption button and F11 do, so
        /// the three can never disagree about what fullscreen means.</summary>
        public required Action ToggleFullscreen { get; init; }
        public required Action RenamePage { get; init; }
        public required Action OpenSettings { get; init; }
        /// <summary>CONCEPTS-REF 5's `?`, the last mark in the right cluster.
        ///
        /// <para>A TOGGLE, not an open, and deliberately the SAME call F1 and the
        /// app menu's "Keyboard shortcuts" item make. The sheet it raises is
        /// generated from the accelerators that were actually installed
        /// (<c>MainWindow.ApplyKeyPreset</c> -> <c>BuildShortcutsSheet</c>), so
        /// Help cannot claim a key that no longer works, and three entry points
        /// to one surface cannot disagree about what Help is.</para></summary>
        public required Action ToggleHelp { get; init; }
        /// <summary>DIPs of the right edge the docked settings panel is
        /// covering, or 0. The right cluster slides clear of it.</summary>
        public required Func<double> RightDockWidth { get; init; }

        /// <summary>The AI menu, handed over whole from the top bar. The button
        /// moves to the LEFT of Import (V3 K.18) rather than being rebuilt, so
        /// the two can never offer different commands.</summary>
        public required Func<FlyoutBase?> AiMenu { get; init; }

        /// <summary>Comment mode — the Comments pane owns the switch now that the
        /// top-bar toggle is gone (V3 K.17).</summary>
        public required Func<bool> CommentMode { get; init; }
        public required Action<bool> SetCommentMode { get; init; }

        /// <summary>Reduce-motion, so the layout solver's slide can stand down.</summary>
        public required Func<bool> ReduceMotion { get; init; }

        /// <summary>Renders a run of pages into the shared vector-page model.
        /// This is the SAME call the top bar's section and notebook PDF exports
        /// already use, so the export pane's Current Section / Current Notebook
        /// regions (V3 K.22) are the real multi-page path rather than a second
        /// implementation that could disagree with it.</summary>
        public required Func<IReadOnlyList<NotePage>, Task<List<Services.PdfVectorPage>?>> CollectVectors { get; init; }

        /// <summary>Place a shape on the page — the Objects library's way of
        /// putting something down, and the SAME call the shape menu makes
        /// (V3 L). False when §58.11 R1 refused it.</summary>
        public required Func<ShapeKind, bool, bool> InsertShape { get; init; }

        /// <summary>Open the insert-table dialog and place a table on the page
        /// — the same path ShapeBtn's Table… menu item runs.</summary>
        public required Action InsertTable { get; init; }

        /// <summary>Open the insert-equation dialog and place a typed equation on
        /// the page — the same path ShapeBtn's Equation (typed)… menu item runs.</summary>
        public required Action InsertEquation { get; init; }

        /// <summary>Import: the existing "PDF as section" path.</summary>
        public required Action ImportPdf { get; init; }
        /// <summary>Import: the existing clipboard-image paste path.</summary>
        public required Action PasteImage { get; init; }
        /// <summary>Opens a file picker filtered to the given extensions.</summary>
        public required Func<string[], Task<StorageFile?>> PickOpen { get; init; }
        /// <summary>Save picker for the export pane, initialised with the HWND.</summary>
        public required Func<string, string, Task<StorageFile?>> PickSave { get; init; }

        /// <summary>Perspective guides already exist; the combo owns the whole
        /// path (placement + the recentre button), so the panel drives it rather
        /// than re-implementing it.</summary>
        public required Func<int> PerspectiveVps { get; init; }
        public required Action<int> SetPerspective { get; init; }
    }

    /// <summary>Top-bar elements these bars supersede while they are up. Raised
    /// on show/hide so <c>ApplyToolbarVisibility</c> can fold them into the same
    /// filter the dial's own slots already use (V3 A.9 / I).</summary>
    public event Action<IReadOnlySet<string>>? OwnedKeysChanged;

    private static readonly HashSet<string> Owned = new(StringComparer.Ordinal)
    {
        "ZoomBtn",          // the right bar carries the live zoom readout
        "ExportBtn",        // the right bar opens the export pane
        "PageSettingsBtn",  // background/grid/page size live in Settings + Precision
        // ---- V3 K.14 / K.16 / K.17 / K.18: the four orphans the legacy top bar
        // was still carrying once the dial took over. Each has a new home, and
        // leaving the old button up as well is exactly the duplication the user
        // reported.
        "TouchDrawToggle",  // K.14 -> Settings > Interaction, as an on/off toggle
        "ShapeBtn",         // K.16 -> the dial's Shape slot. Its 24px mark (square
                            //         + triangle) is all but identical to the
                            //         Objects mark in the left cluster, which is
                            //         why it read as a duplicate Objects button.
        "ToolComment",      // K.17 -> the Comments pane, opened from the dial
        "BtnAi",            // K.18 -> the right cluster, immediately left of Import
    };
    private static readonly HashSet<string> None = new(StringComparer.Ordinal);

    private readonly Grid _host;
    private readonly Host _h;

    private readonly Border _left;
    private readonly Border _right;
    private readonly StackPanel _leftRow = new() { Orientation = Orientation.Horizontal, Spacing = 0 };
    private readonly StackPanel _rightRow = new() { Orientation = Orientation.Horizontal, Spacing = 0 };

    // Rebuilt by Build(), never re-parented. A WinUI element may have exactly
    // one parent: keeping one TextBlock instance and adding it to a freshly
    // built row on the SECOND Build throws, which silently emptied both bars
    // (Build clears the rows first) and skipped everything after it - the dial
    // inset and the top-bar hand-back included.
    private TextBlock _title = new();
    private FrameworkElement? _titleCell;
    private string _shownPath = "";
    private Button? _menuButton;
    // What the row gives up, in this order, when the window is too narrow for it.
    private readonly List<FrameworkElement> _spare = new();
    private TextBlock _zoomText = new();
    private TextBlock _tiltText = new();
    private float _lastSyncedZoom = float.NaN;

    private ExportWindow? _export;

    // The bare canvas panes (V3 K.19/K.20) and the one solver they all share
    // (K.21). Built lazily on first use so a session that never opens Layers
    // never pays for it.
    private readonly PanelLayout _layout;
    private CanvasPane? _layersPane, _precisionPane, _commentsPane;

    /// <summary>The solver every panel registers with. MainWindow hands it the
    /// Notebooks window and the dial so the K.21 rule covers those too.</summary>
    public PanelLayout Layout => _layout;

    private bool _on;
    private bool _fullscreen;
    /// <summary>§17.1: TWO SEPARATE LOCKS, NOT ONE. The bar used to carry a
    /// single padlock glyph that only ever governed zoom, which is precisely
    /// what UI-REFERENCE §4.7 calls out — "Concepts uses two independent locks,
    /// one per value, not a single shared lock". Neither of these is reachable
    /// through the other, and the Measurement panel gives each its own
    /// padlock.</summary>
    private bool _zoomLocked;
    private bool _tiltLocked;
    private float _lockedZoom = 1f;
    private bool _reasserting;
    private MeasurementMenu? _measure;

    public static ChromeBars Attach(Grid host, Host h) => new(host, h);

    private ChromeBars(Grid host, Host h)
    {
        _host = host;
        _h = h;
        _layout = new PanelLayout(host, h.ReduceMotion);

        // The hosts carry NO background and NO border: in bare mode there is
        // no surface at all, and in glass mode each CLUSTER supplies its own.
        // The left margin is measured to the first GLYPH centre, so the host
        // backs off by half the hit target to put the glyph on 31 DIP.
        double inset = Metrics.EdgeMargin - Metrics.IconPitch / 2;
        _left = new Border
        {
            Child = _leftRow,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(inset, Metrics.RowTop, 0, 0),
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        _right = new Border
        {
            Child = _rightRow,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, Metrics.RowTop, inset, 0),
            Visibility = Visibility.Collapsed,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        // Above the dial layer (ZIndex 60) so a bar is never swallowed by it.
        Canvas.SetZIndex(_left, 70);
        Canvas.SetZIndex(_right, 70);
        _host.Children.Add(_left);
        _host.Children.Add(_right);

        // Both clusters are OBSTACLES, never movable: their positions are the
        // measured reference (31 DIP margins, 31 DIP row centre) and the whole
        // point of the panels moving is that these stay put (K.21).
        _layout.BeforeReflow = SeatDial;
        if (h.Bar is { } bar)
        {
            _layout.RegisterRect("penbar", () => bar.Bounds);
            _layout.TopLeftFloor = () => bar.Bounds is { } b && !bar.OnRight ? b.Bottom + PanelPlacement.Gap : null;
            bar.BoundsChanged += _layout.Invalidate;
        }
        _layout.Register("chrome-left", _left);
        _layout.Register("chrome-right", _right);

        Build();

        // The bar's own height is the dial's headroom; measure it rather than
        // hard-coding, because touch mode and a long page name both change it.
        _left.SizeChanged += (_, _) => PushInset();
        _host.SizeChanged += (_, _) => FitRow();

        var surface = _h.Surface();
        surface.ViewChanged += OnViewChanged;
        // The Layers pane counts what is on the page and the Comments pane lists
        // its pins: both are reports, so they have to follow the page rather than
        // freeze at the moment they were opened. Coalesced onto the dispatcher so
        // a stroke in progress does not rebuild a panel per sample.
        surface.ContentChanged += ScheduleContentRefresh;
        surface.PageLoaded += () => { EndLayerEdits(pageGone: true); ScheduleContentRefresh(); };
        // The bars are custom-drawn and capture their colours at build time, so
        // they repaint on the PAGE's ground moving - not on ActualTheme, which is
        // only the two-state shadow of it and never fires for blue -> brown.
        PageTheme.Changed += Refresh;
    }

    // =====================================================================
    // Show / hide
    // =====================================================================

    /// <summary>True while these bars are the app's top bar. MainWindow reads it
    /// to decide whether hiding the caption bar in fullscreen would leave the
    /// user with no chrome at all.</summary>
    public bool IsVisible => _on;

    /// <summary>Fullscreen changes the SHAPE of the right cluster (15.3): the
    /// bracket and its divider lead it, and the PRO slot joins the readouts.
    /// Cheap and idempotent; a rebuild only happens while the bars are up,
    /// because <see cref="SetVisible"/> rebuilds on the way in anyway.</summary>
    public void SetFullscreen(bool on)
    {
        if (_fullscreen == on) return;
        _fullscreen = on;
        if (!_on) return;
        try { Build(); } catch { }
        PushInset();
    }

    /// <summary>Shown exactly when the radial dial is the tool surface.</summary>
    public void SetVisible(bool on)
    {
        if (_on == on) { if (on) SyncReadouts(); return; }
        _on = on;
        _left.Visibility = _right.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

        // The bar replaces the page's own name-and-date header (V3 B / I).
        try { _h.Surface().ShowPageHeader = !on; _h.Surface().Refresh(); } catch { }

        if (!on)
        {
            try { _h.Wheel.TopInset = 0; } catch { }
            _export?.Hide();
            // The panes belong to the bars: leaving Layers on canvas after the
            // dial is switched off would strand a panel with no way to close it.
            // The Measurement panel is opened from a readout in this very
            // cluster, so it is stranded by exactly the same argument.
            _measure?.Hide();
            _layersPane?.Hide();
            _precisionPane?.Hide();
            _commentsPane?.Hide();
            _objects?.Hide();
            SeatDial();
            OwnedKeysChanged?.Invoke(None);
            return;
        }
        // Guarded: this runs from ApplyPenRowVisibility, which runs from
        // SwitchToPage, which runs from FinishStartup - a throw here used to
        // take the whole of startup with it.
        try { Refresh(); } catch { }
        PushInset();
        ApplyDockInset();
        OwnedKeysChanged?.Invoke(Owned);
    }

    /// <summary>Rebuild after a theme or page change — this surface captures its
    /// colours at build time exactly like the settings window and the dial.</summary>
    public void Refresh()
    {
        Build();
        SyncReadouts();
        PushInset();
        _export?.Refresh();
        _measure?.Rebuild();
        // The panes capture their ink at build time too.
        EndLayerEdits();
        _paneWindow?.Hide();
        foreach (var p in new[] { _layersPane, _precisionPane, _commentsPane })
        {
            p?.Repaint();
            p?.RefreshIfOpen();
        }
        _objects?.Refresh();
        _layout.Invalidate();
    }

    /// <summary>CONCEPTS-REF 17.15 / 23 - how far the right cluster is held
    /// clear of the fullscreen reveal strip. Zero unless this cluster is the
    /// topmost bar on screen; MainWindow owns that question, because being
    /// topmost needs both the caption row folded AND no format bar up, and
    /// MainWindow is the only place that knows the second.</summary>
    public double StripReserve { get; private set; }

    /// <summary>Set by ApplyFullscreenChrome. Guarded on a real change because
    /// ApplyFullscreenChrome is self-correcting and runs on SizeChanged and
    /// after every surface switch, so this is called far more often than it
    /// changes.
    ///
    /// <para><b>The guard makes this a PUSH, and anything built later has to
    /// PULL.</b> 23 row 4: the Measurement panel is constructed lazily on first
    /// use, so a panel that did not exist when the value last moved never
    /// receives it and hangs <see cref="StripReserve"/> clear of its own
    /// cluster. The panel therefore calls <see cref="ApplyDockInset"/> once at
    /// construction; see the note there. Any future child whose position is
    /// derived from this value owes the same call.</para></summary>
    public void SetStripReserve(double px)
    {
        if (Math.Abs(StripReserve - px) < 0.5) return;
        StripReserve = px;
        ApplyDockInset();
    }

    /// <summary>Slides the right cluster clear of the docked settings panel, so
    /// the glyph that opened it can still close it. A docked panel has no title
    /// bar and therefore no close button of its own - by design - so the toggle
    /// that opened it must stay reachable.</summary>
    public void ApplyDockInset()
    {
        try
        {
            double inset = Metrics.EdgeMargin - Metrics.IconPitch / 2;
            _right.Margin = new Thickness(
                0, Metrics.RowTop, inset + _h.RightDockWidth() + StripReserve, 0);
            FitRow();
            // The Measurement panel hangs off this cluster, so it slides with it
            // rather than being left behind under a docked settings panel.
            if (_measure != null)
            {
                // The strip reserve rides along: this panel hangs off the
                // cluster, so a cluster held clear of the strip that left its
                // panel behind would just move the misalignment one control on.
                _measure.RightDockWidth = _h.RightDockWidth() + StripReserve;
                _measure.Reposition();
            }
        }
        catch { }
    }

    /// <summary>Cheap update for the things that change constantly.</summary>
    public void SyncReadouts()
    {
        try
        {
            var page = _h.PageOps().Page();
            string name = string.IsNullOrWhiteSpace(page?.Name) ? "Untitled page" : page!.Name;
            if (_title.Text != name) { _title.Text = name; FitRow(); }
            string path = _h.PagePath();
            if (_titleCell != null && path != _shownPath)
                ToolTipService.SetToolTip(_titleCell, (_shownPath = path) + "\nClick to rename the page");
            // One formatter for the bar, the panel and the hover pill, so the
            // three can never disagree about rounding.
            float zoom = _h.Surface().ViewZoom;
            _lastSyncedZoom = zoom;
            _zoomText.Text = MeasurementMenu.Percent(zoom);
            // Quill has no canvas rotation yet, so this is an honest constant
            // rather than a number invented to fill the slot.
            _tiltText.Text = MeasurementMenu.Degrees(0);
            _measure?.Sync();
        }
        catch { }
    }

    private void PushInset()
    {
        if (!_on) return;
        // Measured: where Concepts' ring starts (§76.4).
        // Expressed as an inset off the wheel's own resting dock so this class
        // never hard-codes the wheel's padding.
        try { _h.Wheel.TopInset = Math.Max(0, Metrics.DialRimTop - ToolWheel.RestingRimTop); } catch { }
        // The bar docks from its own top edge rather than from a rim, so it takes
        // the measured offset directly.
        try { if (_h.Bar != null) _h.Bar.TopInset = Metrics.RowBottom; } catch { }
    }

    // =====================================================================
    // Build
    // =====================================================================
    private void Build()
    {
        _lastSyncedZoom = float.NaN;
        _leftRow.Children.Clear();
        _rightRow.Children.Clear();

        _spare.Clear();
        _shownPath = "";

        // ---- LEFT CLUSTER: menu gallery | divider | page name | layers precision objects
        var left = ChromeUi.Row(0);
        left.VerticalAlignment = VerticalAlignment.Center;
        // Concepts keeps its three lines in the title bar. Quill has no title bar
        // (§76.2), so they lead the row. No menu triangle: the mark says it already.
        var menuButton = _menuButton = BarButton(Icons.AppMenu, "Menu", () => { }, stroked: true);
        menuButton.Click += (_, _) => Dress(_h.AppMenu()).ShowAt(menuButton,
            new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        left.Children.Add(menuButton);
        left.Children.Add(BarButton(Icons.Notebook, "Notebook gallery", _h.OpenGallery));
        left.Children.Add(Divider());

        _title = new TextBlock
        {
            FontSize = Metrics.TitleSize,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Metrics.TitleMaxWidth,
            Foreground = new SolidColorBrush(BarInk()),
        };

        // The page title is renamable FROM THE BAR (V3 B) - the whole cell is
        // the target. §76.2: no pencil beside it, as in Concepts.
        var titleCell = ChromeUi.Row(0);
        titleCell.Padding = new Thickness(0, 0, Metrics.IconPitch / 2, 0);
        titleCell.Height = Metrics.IconPitch;
        titleCell.Background = new SolidColorBrush(Colors.Transparent);
        titleCell.Children.Add(_title);
        _titleCell = titleCell;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(titleCell, "Page name - tap to rename");
        titleCell.Tapped += (_, _) => _h.RenamePage();
        left.Children.Add(titleCell);

        left.Children.Add(PanelButton(Icons.Layers, "Layers", () => Layers));
        left.Children.Add(PanelButton(Icons.Precision, "Precision", () => Precision));
        // Objects is NOT a bare canvas pane: V3 L gives it the old resizable
        // "iPad-like" floating window instead, on the left.
        left.Children.Add(ObjectsButton());

        _leftRow.Children.Add(Cluster(left));

        // ---- RIGHT CLUSTER: lock zoom tilt | AI import export settings
        //
        // 15.3, in FULLSCREEN, this cluster changes shape. The caption bar is
        // gone, and the fullscreen glyph migrates down into it:
        //
        //     [ ]  |  10%   0deg   down   up   gear   ?
        //
        // The bracket LEADS, and a thin vertical rule separates it from the zoom
        // readout. Neither exists windowed - the divider is there BECAUSE the
        // bracket moved in, so both are built behind the same flag rather than
        // being left up and hidden. `PRO` used to sit after the tilt readout and
        // was taken back out at the user's request; the divider is unaffected,
        // because it belongs to the bracket rather than to the badge.
        var right = ChromeUi.Row(0);
        right.VerticalAlignment = VerticalAlignment.Center;
        // §76.2: in a window too. Concepts has the bracket in its title bar there,
        // beside the window's own buttons.
        var bracket = BarButton(Icons.Fullscreen, _fullscreen ? "Leave full screen (F11)" : "Full screen (F11)", _h.ToggleFullscreen);
        var rule = Divider(Metrics.FsDividerGapL, Metrics.FsDividerGapR);
        right.Children.Add(bracket);
        right.Children.Add(rule);
        foreach (var el in BuildViewReadout()) { right.Children.Add(el); _spare.Insert(0, el); }
        if (!_fullscreen) { _spare.Add(rule); _spare.Add(bracket); }
        if (_fullscreen && Metrics.ProBadgeVisible) right.Children.Add(ProBadge());
        // K.18: the AI button sits immediately to the LEFT of Import. It carries
        // the top bar's own flyout rather than a second copy of the menu.
        var ai = BarButton(Icons.Ai, "AI assistant — summarise, tag, ask, improve", () => { }, menu: true);
        try { ai.Flyout = _h.AiMenu(); if (ai.Flyout is MenuFlyout aiMenu) Dress(aiMenu); } catch { }
        right.Children.Add(ai);
        right.Children.Add(BarMenuButton(Icons.Import, "Import", Dress(BuildImportMenu())));
        right.Children.Add(BarButton(Icons.Export, "Export", OpenExport));
        right.Children.Add(BarButton(Icons.Settings, "Settings", _h.OpenSettings));
        // Section 5 closes the right cluster with Help, and 15.3 transcribes the
        // same `?` at the end of the fullscreen cluster. It was missing from both
        // - 15.3 was transcribing the REFERENCE, and the mark it listed had never
        // been built here. One button serves both states, because this cluster IS
        // both states; only the bracket and the divider are conditional.
        right.Children.Add(BarButton(Icons.Help, "Help - keyboard shortcuts and gestures (F1)", _h.ToggleHelp));

        _rightRow.Children.Add(Cluster(right));

        SyncReadouts();
        FitRow();
    }

    /// <summary>Bare by default: one band of the page's own colour behind the cluster,
    /// where the grid stops (§76.2). In glass mode the cluster gets the card back -
    /// one switch, per <see cref="Metrics.GlassBars"/>.</summary>
    private FrameworkElement Cluster(UIElement content) =>
        Metrics.GlassBars
            ? ChromeUi.GlassPanel(content, Metrics.BarRadius)
            : new Border { Child = content, Background = GroundBrush() };

    /// <summary>§76.2: the two clusters share one row with the window's buttons, so a
    /// narrow window has to give something up. The page name shortens first, then the
    /// tilt and zoom readouts go, then the full screen bracket (F11 still works). They
    /// come back as the window widens.</summary>
    private void FitRow()
    {
        try
        {
            if (!_on || _host.ActualWidth <= 0) return;
            foreach (var el in _spare) el.Visibility = Visibility.Visible;
            _title.MaxWidth = Metrics.TitleMaxWidth;
            double Over()
            {
                var any = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
                _leftRow.Measure(any);
                _rightRow.Measure(any);
                return _left.Margin.Left + _leftRow.DesiredSize.Width + Metrics.RowGap
                     + _rightRow.DesiredSize.Width + _right.Margin.Right - _host.ActualWidth;
            }
            double over = Over();
            if (over <= 0) return;
            _title.MaxWidth = Math.Max(Metrics.TitleMinWidth,
                Math.Min(Metrics.TitleMaxWidth, _title.DesiredSize.Width) - over);
            foreach (var el in _spare)
            {
                if ((over = Over()) <= 0) break;
                el.Visibility = Visibility.Collapsed;
            }
            // whatever a hidden control freed beyond the need goes back to the name
            if ((over = Over()) < 0)
                _title.MaxWidth = Math.Min(Metrics.TitleMaxWidth, _title.MaxWidth - over);
        }
        catch { }
    }

    /// <summary>§76.2: a menu of the row, the way Concepts draws one: a square pane in
    /// the page's own colour with no edge, 250 DIP wide, 40 DIP to a line.</summary>
    private MenuFlyout Dress(MenuFlyout menu)
    {
        var ground = PagePlate.Of(PageGround(), PagePlate.Full);
        var pane = new Style(typeof(MenuFlyoutPresenter));
        pane.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(PageTheme.WithAlpha(ground, 0xF5))));
        pane.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        pane.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(0)));
        pane.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        pane.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 250.0));
        pane.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 1000.0));
        pane.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty,
            BarInk().R > 127 ? ElementTheme.Dark : ElementTheme.Light));
        menu.MenuFlyoutPresenterStyle = pane;
        foreach (var it in menu.Items)
        {
            if (it is MenuFlyoutSeparator) { it.Padding = new Thickness(0); continue; }
            it.MinHeight = 40;
            it.Padding = new Thickness(13, 0, 14, 0);
            it.FontSize = 14;
        }
        return menu;
    }

    /// <summary>§76.2: the clear stretch of the row between the two clusters, in
    /// <paramref name="root"/>'s coordinates, or null when there is none.</summary>
    public (double From, double To)? FreeStretch(UIElement root)
    {
        if (!_on || _left.ActualWidth <= 0 || _right.ActualWidth <= 0) return null;
        try
        {
            double from = _left.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(_left.ActualWidth, 0)).X;
            double to = _right.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
            return to > from ? (from, to) : null;
        }
        catch { return null; }
    }

    /// <summary>Where a flyout with no button of its own can hang.</summary>
    public FrameworkElement? MenuAnchor => _on ? _menuButton : null;

    public bool LayersOpen => _layersPane?.IsOpen == true;
    public bool PrecisionOpen => _precisionPane?.IsOpen == true;
    public void ToggleLayers() => Layers.Toggle();
    public void TogglePrecision() => Precision.Toggle();
    public void ShowExport() => OpenExport();

    /// <summary>The mark a control over the page may take: MainWindow's window buttons
    /// stand in this row and follow the same page.</summary>
    public Color Ink => BarInk();

    /// <summary>One status-bar glyph on its measured 42 DIP hit target, with the
    /// 40 x 2 DIP underline slot beneath it. Bare: no background, no border.</summary>
    private Grid Slot(FrameworkElement? art, string tip, bool underline, bool menu = false)
    {
        var cell = new Grid
        {
            Width = Metrics.IconPitch,
            Height = Metrics.IconPitch,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        // §17.2's plate, added FIRST so it sits behind the mark and the
        // underline. §17.18.2 makes it a SQUARE - "the circles become squares" -
        // at Metrics.GroundCorner, which is where that decision is written down.
        // The zoom and tilt readouts are not built here and keep their stadium.
        cell.Children.Add(new Border
        {
            Width = Metrics.GroundDiameter,
            Height = Metrics.GroundDiameter,
            CornerRadius = new CornerRadius(Metrics.GroundCorner),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = GroundBrush(),
            IsHitTestVisible = false,
        });
        if (art != null)
        {
            art.HorizontalAlignment = HorizontalAlignment.Center;
            art.VerticalAlignment = VerticalAlignment.Center;
            cell.Children.Add(art);
        }
        // §60.8: a square button that opens a dropdown carries the menu triangle
        // in its PLATE's bottom-right corner (not the 42 DIP target's), after the
        // glyph so it is drawn over the plate and never in the way of a click.
        if (menu)
            cell.Children.Add(MenuMark.OnPlate(Metrics.IconPitch, Metrics.GroundDiameter,
                PageTheme.MenuMark(PagePlate.Of(PageGround(), PagePlate.Full), BarInk())));
        if (underline)
            cell.Children.Add(new Border
            {
                Width = Metrics.UnderlineW,
                Height = Metrics.UnderlineH,
                CornerRadius = new CornerRadius(Metrics.UnderlineH / 2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(BarInk()),
            });
        ToolTipService.SetToolTip(cell, tip);
        return cell;
    }

    /// <summary>The 42 DIP hit target the plate sits inside. Its own background
    /// is transparent, but WinUI's default template still paints a pointer-over
    /// and pressed wash CLIPPED TO THIS RADIUS — so it was drawing a 42 DIP
    /// circle behind §17.2's plate. §17.18.2 squares the plate, and leaving this
    /// at a circle would put a round highlight around a square frame, which is
    /// the shape mismatch the section is removing. Same
    /// <see cref="Metrics.GroundCorner"/>, for the same reason.</summary>
    private static Button Bare(FrameworkElement content, string tip)
    {
        var b = new Button
        {
            Content = content,
            Width = Metrics.IconPitch,
            Height = Metrics.IconPitch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(Metrics.GroundCorner),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }

    private Button BarButton(string geometry, string tip, Action click, bool stroked = false, bool menu = false)
    {
        var ink = BarInk();
        var art = stroked
            ? Icons.Stroked(geometry, ink, Metrics.GlyphSize, 1.6)
            : Icons.Filled(geometry, ink, Metrics.GlyphSize);
        var b = Bare(Slot(art, tip, underline: false, menu: menu), tip);
        b.Click += (_, _) => click();
        return b;
    }

    private Button BarMenuButton(string geometry, string tip, FlyoutBase flyout)
    {
        var b = BarButton(geometry, tip, () => { }, menu: true);
        b.Flyout = flyout;
        return b;
    }

    /// <summary>The measured 1 x 16 DIP rule, sampled #262829. Left cluster
    /// always; right cluster only in fullscreen, where 15.3 puts one between the
    /// migrated bracket and the zoom readout. The gaps are a parameter because
    /// the two situations are not the same measurement — see
    /// <see cref="Metrics.FsDividerGapL"/>.</summary>
    private FrameworkElement Divider(double gapL = Metrics.DividerGapL,
                                     double gapR = Metrics.DividerGapR) => new Border
    {
        Width = Metrics.DividerW,
        Height = Metrics.DividerH,
        Margin = new Thickness(gapL, 0, gapR, 0),
        VerticalAlignment = VerticalAlignment.Center,
        // §24: ChromeUi.BarDivider is the same alpha off the SHELL's ink. These
        // bars are keyed to the page now, and a rule between two page-keyed
        // glyphs cannot be the one element still keyed to the shell.
        Background = new SolidColorBrush(PageTheme.WithAlpha(BarInk(), 0x66)),
    };

    /// <summary>15.3's `PRO`, which in Concepts is the Pro Store button — it
    /// reads `PRO` once bought and `Go PRO` before, and rode down into this
    /// cluster in fullscreen exactly as the bracket does.
    ///
    /// <para><b>PARKED, NOT DEAD.</b> The user asked for the badge to come out
    /// of the cluster "for now" and for the code to stay "for possible reuse
    /// much later", so this method is still compiled and still called — behind
    /// <see cref="Metrics.ProBadgeVisible"/>, which is false. Flip that constant
    /// and the badge is back in its measured place after the tilt readout.
    /// Nothing here is commented out, because commented-out code does not
    /// survive the next refactor of the method it used to live in.</para>
    ///
    /// <para><b>Quill has no store, no account and no paid tier</b>, so if it is
    /// ever switched back on it stays deliberately INERT and deliberately quiet:
    /// muted ink, an outline rather than a fill, and a tooltip that says plainly
    /// there is nothing behind it — the same treatment the import menu's "Take a
    /// photo" gets, which is present, disabled and honest about why rather than
    /// absent or fake. It must not become a button that implies something can be
    /// purchased.</para></summary>
    private static FrameworkElement ProBadge()
    {
        var text = new TextBlock
        {
            Text = "PRO",
            FontSize = 10.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = 90,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(ChromeUi.Dim),
        };
        var pill = new Border
        {
            Child = text,
            Padding = new Thickness(6, 1, 5, 2),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(ChromeUi.Wash(0x55)),
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var cell = new Grid
        {
            Height = Metrics.IconPitch,
            Margin = new Thickness(6, 0, 6, 0),
            Background = new SolidColorBrush(Colors.Transparent),
            Children = { pill },
        };
        ToolTipService.SetToolTip(cell,
            "Concepts carries a Pro Store badge here, and reference 15.3 has it move into this cluster in " +
            "full screen. Quill has no store, no account and no paid tier, so the badge is inert: there is " +
            "nothing to buy and nothing it unlocks.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, "PRO badge (inert - Quill has no paid tier)");
        return cell;
    }

    /// <summary>A menu toggle. Its underline lights while its pane is on canvas -
    /// TWO SEPARATE underlines, one per active toggle, never one bar spanning the
    /// group (measured, reference 1.3).
    ///
    /// <para>It toggles a <see cref="CanvasPane"/>, NOT a flyout. The flyout
    /// version never opened: its <c>Opening</c> handler called <see cref="Build"/>
    /// to light this very underline, and Build clears the rows - unparenting the
    /// button WinUI was about to position the popup against, which aborts the
    /// popup silently. See CanvasPane's remarks.</para></summary>
    private Button PanelButton(string geometry, string label, Func<CanvasPane> pane)
    {
        var art = Icons.Filled(geometry, BarInk(), Metrics.GlyphSize);
        bool open = false;
        try { open = PaneIfBuilt(label)?.IsOpen == true; } catch { }
        var b = Bare(Slot(art, label, underline: open), label);
        // Deferred to the click: building the pane inside Build() would create
        // all four panes on every repaint.
        b.Click += (_, _) => pane().Toggle();
        return b;
    }

    /// <summary>The pane behind a toggle, but only if it has been built - the
    /// underline must not be the thing that constructs it.</summary>
    private CanvasPane? PaneIfBuilt(string label) => label switch
    {
        "Layers" => _layersPane,
        "Precision" => _precisionPane,
        _ => null,
    };

    /// <summary>The Objects toggle. Same 42 DIP slot and same underline as its
    /// two neighbours, but it opens the floating Objects library (V3 L) rather
    /// than a bare canvas pane.</summary>
    private Button ObjectsButton()
    {
        var art = Icons.Filled(Icons.Objects, BarInk(), Metrics.GlyphSize);
        var b = Bare(Slot(art, "Objects", underline: _objects?.IsOpen == true), "Objects");
        b.Click += (_, _) =>
        {
            ObjectsLibrary.Toggle();
            // The window has no state event of its own, so the underline and the
            // panel reflow both happen on the next tick, once IsOpen has settled.
            try
            {
                _host.DispatcherQueue.TryEnqueue(() =>
                {
                    try { Build(); } catch { }
                    _layout.Invalidate();
                });
            }
            catch { }
        };
        return b;
    }

    private ObjectsWindow? _objects;

    /// <summary>CONCEPTS-REF 11.20 item 16. The Objects library's tiles are drawn
    /// with the LIVE pen, so they have to be rebuilt when the pen changes - a
    /// preview showing the pen the user put down two gestures ago is the "fixed
    /// preview style" the item is about. Costs nothing while the library is
    /// closed, and nothing at all in a session that never opens it.</summary>
    public void RefreshObjects() => _objects?.Refresh();

    private ObjectsWindow ObjectsLibrary
    {
        get
        {
            if (_objects != null) return _objects;
            _objects = ObjectsWindow.Attach(_host, new ObjectsWindow.Host
            {
                Library = () => _h.PageOps().Library(),
                Save = () => _h.PageOps().Save(),
                InsertShape = _h.InsertShape,
                InsertTable = _h.InsertTable,
                InsertEquation = _h.InsertEquation,
                Status = s => _h.PageOps().Status(s),
                // 11.20 item 16: the library's preview tiles are drawn with the
                // live pen. PageOps already carries it for the Stylus tab, so the
                // two surfaces read one answer rather than two.
                ActivePen = () => _h.PageOps().ActivePen?.Invoke(),
            });
            _objects.Closed = () =>
            {
                if (_on) { try { Build(); } catch { } _layout.Invalidate(); }
            };
            // K.21 covers the Objects library too. It lives in the popup layer
            // rather than the canvas Grid, so it joins as a VIRTUAL obstacle that
            // reports its own rectangle: the bare panes move out from under it,
            // and it is never moved itself because the user drags it.
            _layout.RegisterRect("objects", () => _objects?.Bounds);
            return _objects;
        }
    }

    // =====================================================================
    // The canvas panes (V3 K.19 / K.20). §76.4: Layers and Precision are bare
    // columns under the row, top left, as in Concepts: no plate round them, each
    // line on its own patch of the page's colour. Comments, which Concepts does
    // not have, keeps its plate and its corner.
    // =====================================================================
    private CanvasPane Layers => _layersPane ??= MakePane(
        "Layers", "Layers", BuildLayersPanel, PanelLayout.Anchor.TopLeft, order: 20, width: 266).Bare(Icons.Layers);

    private CanvasPane Precision => _precisionPane ??= MakePane(
        "Precision", "Precision", BuildPrecisionPanel, PanelLayout.Anchor.TopLeft, order: 21, width: 300).Bare(Icons.Precision);

    private CanvasPane Comments => _commentsPane ??= MakePane(
        "Comments", "Comments", BuildCommentsPanel, PanelLayout.Anchor.BottomLeft, order: 23, width: 320);

    /// <summary>§59.2: the strip at a pane's right edge its content keeps clear
    /// for the overlay scrollbar - wider than WinUI's expanded bar (12 DIP plus
    /// its inset), so no control's thumb or text is under it.</summary>
    private const double PaneScrollGutter = 16;

    /// <summary>§59.2: the shortest a pane may be made to keep it off the dial -
    /// the header and about five rows of body.</summary>
    private const double PaneMinHeight = 200;

    private CanvasPane MakePane(string id, string title, Func<FrameworkElement> build,
                                PanelLayout.Anchor home, int order, double width)
    {
        // A long panel scrolls inside itself rather than growing past the canvas;
        // the scroller is chrome-free too, so the pane stays bare.
        //
        // §59.2 (TODO 8.21): the content stands in from the scroller's right edge
        // by PaneScrollGutter. WinUI's scrollbar is an OVERLAY that widens under
        // the pointer, and over the Layers panel it lay across the opacity
        // sliders' thumbs (a slider at 100% has its thumb at the right end), so
        // the thumb could not be dragged - screen run 26 had to set the value by
        // clicking the track. The gutter is where the scrollbar lives now.
        //
        // §59.12 (screen run 27): the gutter is made by LAYING THE CONTENT OUT
        // narrower, not by a margin. Round 1 wrapped content that the builders
        // sized to the full pane width in a Border with a 16 DIP right margin;
        // the content measured at the full width and was arranged 16 DIP
        // narrower, so every row was clipped at the gutter. No builder sets a
        // width of its own now: this is the one place a pane's content width is
        // decided, for every anchored pane (Layers, Precision, Comments).
        //
        // §59.27: the pane now stands on a padded plate (CanvasPane), so the
        // content is narrower by the plate's padding too.
        ScrollViewer? shown = null;
        FrameworkElement Wrapped()
        {
            double y = shown?.VerticalOffset ?? 0;   // 74.2: a rebuild keeps the reader's place
            var body = build();
            body.Width = PanelPlacement.PaneContentWidth(width, PaneScrollGutter, CanvasPane.PlateInsetX);
            body.HorizontalAlignment = HorizontalAlignment.Left;
            var scroller = new ScrollViewer
            {
                MaxHeight = 460,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(Colors.Transparent),
                Content = body,
            };
            if (y > 0) scroller.Loaded += (_, _) => scroller.ChangeView(null, y, null, true);
            shown = scroller;
            return scroller;
        }
        var pane = new CanvasPane(_host, _layout, id, title, Wrapped, home, order, width);
        // §59.2: a pane scrolls inside itself, so it may open shorter rather than
        // under the dial.
        _layout.AllowShrink(id, pane.NaturalHeight, pane.FitHeight, PaneMinHeight);
        if (id == "Precision") _layout.Stack(id, "Layers");
        // The underline under the toggle is the only feedback the bar gives, so
        // it has to follow the pane rather than the click.
        pane.StateChanged = () => { EndLayerEdits(); _paneWindow?.Hide(); try { Build(); } catch { } };
        return pane;
    }

    /// <summary>§76.4: a dial docked top left stands under the open columns, as in
    /// Concepts, when the window is tall enough for both. Asked before every reflow, so
    /// it follows a column that grows, closes or is dragged away; anywhere else the dial
    /// stays where it is and the columns keep clear of it (59.2).</summary>
    private void SeatDial()
    {
        double drop = 0;
        if (_on && _h.Wheel.TopLeftSeat is { } seat && !_layout.IsUp("notebooks"))
        {
            var columns = new List<double>();
            foreach (var id in new[] { "Layers", "Precision" })
                if (_layout.HeightAtHome(id) is { } h) columns.Add(h);
            double top = _left.Margin.Top + _left.ActualHeight + PanelPlacement.Gap;
            drop = PanelPlacement.DialDrop(columns, top, seat.RestY, seat.Rim, seat.LowestY);
        }
        _h.Wheel.ColumnDrop = drop;
    }

    /// <summary>Opens (or closes) the Comments pane. This is what the radial
    /// dial's Comment slot runs now that the top-bar toggle is gone (K.17).</summary>
    public void ToggleComments() => Comments.Toggle();

    /// <summary>True while the Comments pane is up — the dial lights its slot
    /// from this.</summary>
    public bool CommentsOpen => _commentsPane?.IsOpen == true;

    // ---- zoom / tilt readout, lockable -----------------------------------
    /// <summary>The right cluster's left half: the live zoom readout and the tilt
    /// readout, each carrying its OWN padlock and each opening the Measurement
    /// panel (§17.1). Returned as a SEQUENCE so each keeps its own slot rather
    /// than being packed into a card.
    ///
    /// <para><b>The shared lock button is gone.</b> It was one glyph in its own
    /// 42 DIP slot that governed zoom only, and §17.1 replaces it with two
    /// independent locks living in the Measurement panel. What appears in the bar
    /// is a padlock BESIDE a value, and only while that value is locked.</para>
    ///
    /// <para><b>THE ROW RE-LAYS OUT; IT DOES NOT OVERLAP.</b> §17.1: "Locking
    /// tilt shifts the zoom readout sideways to make room for the lock glyph
    /// appearing beside the tilt value." That falls out of the construction
    /// rather than being arranged for — the padlock is a real child of the
    /// readout's StackPanel, so it takes real width, and the whole cluster is
    /// <see cref="HorizontalAlignment.Right"/>: widening the TILT cell therefore
    /// pushes everything to its left, and the zoom readout is what is to its
    /// left. Nothing is positioned absolutely and nothing can land on top of
    /// anything else.</para></summary>
    private IEnumerable<FrameworkElement> BuildViewReadout()
    {
        _zoomText = new TextBlock
        {
            FontSize = 12.5,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(BarInk()),
        };
        yield return ReadoutCell(_zoomText, _zoomLocked, Metrics.ReadoutWidth,
                                 "Zoom", "Zoom — tap for the Measurement menu", 0);

        _tiltText = new TextBlock
        {
            FontSize = 12.5,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(BarDim()),
        };
        // DEFERRED, AND SAID SO (V3 K.26). Tilt is not a readout that needs
        // filling in - it needs canvas rotation, which Quill does not have. The
        // view transform is a scale and a translate: InkSurface converts between
        // screen and world in 62 separate inline expressions rather than through
        // its two helpers, and 51 more places build or test axis-aligned
        // rectangles that stop being valid the moment the canvas is turned. A
        // number here that moved while the eraser, the lasso and the text-box
        // hit-tests still assumed square would be worse than no number at all,
        // so it stays at zero and the panel's Rotation section says why.
        yield return ReadoutCell(_tiltText, _tiltLocked, 34,
                                 "Canvas tilt (not implemented)",
                                 "Canvas tilt — tap for the Measurement menu", Metrics.IconPitch / 2);
    }

    /// <summary>One readout: an optional padlock, then the value, in a cell that
    /// opens the Measurement panel and hovers the §17.1 pill.</summary>
    private FrameworkElement ReadoutCell(TextBlock value, bool locked, double minWidth,
                                         string automationName, string tip, double rightMargin)
    {
        value.MinWidth = minWidth;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        // Padlock BEFORE the value, matching the order §17.1 draws the hover
        // pill in: `[lock] 10%  [lock] 0°`.
        if (locked) row.Children.Add(Icons.Mark(Icons.LockClosed, BarInk(), 12));
        row.Children.Add(value);

        // §17.2: "The zoom and tilt readouts take a stadium shape — a rounded-end
        // capsule sized to their text." Sized to the text because the Border
        // wraps `row` rather than being given a width: the capsule grows when the
        // padlock joins the row, which is the same re-layout §17.1 asks for seen
        // from the other side.
        var stadium = new Border
        {
            Child = row,
            Height = Metrics.StadiumH,
            Padding = new Thickness(Metrics.StadiumPadX, 0, Metrics.StadiumPadX, 0),
            CornerRadius = new CornerRadius(Metrics.StadiumH / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = GroundBrush(),
        };

        var cell = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Height = Metrics.IconPitch,
            Margin = new Thickness(0, 0, rightMargin, 0),
            Children = { stadium },
        };
        ToolTipService.SetToolTip(cell, HoverPill(tip));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, automationName);
        cell.Tapped += (_, e) => { Measurement.Toggle(); e.Handled = true; };
        return cell;
    }

    /// <summary>§17.1's hover treatment: "Hover shows the two readouts as a dark
    /// pill carrying a padlock beside each value — <c>[lock] 10%  [lock] 0°</c>".
    ///
    /// <para>A real <see cref="ToolTip"/> with its chrome stripped, rather than a
    /// hand-managed hover element: the framework already owns the open delay, the
    /// placement against the pointer and the dismissal, and re-implementing those
    /// on a bar that rebuilds itself is how a hover element gets stranded up.
    /// The pill is DARK on every page for the same reason ValuePopover's tool
    /// chip is — it reads as a system label rather than as another panel — which
    /// is also what §17.1's own word "dark" asks for.</para>
    ///
    /// <para><b>Filled on Opened, not at Build.</b> The zoom value moves on every
    /// pinch and Ctrl+wheel, and those run <see cref="SyncReadouts"/> only — they
    /// do NOT rebuild the bar, because rebuilding a cluster per wheel notch is
    /// what <c>SyncReadouts</c> exists to avoid. A pill whose text was captured
    /// at Build time would therefore show the zoom the user had when the bar was
    /// last built, which on a bar that rebuilds rarely is any number at all. The
    /// content is built each time the tip opens instead, which is the only moment
    /// it can be read.</para></summary>
    private ToolTip HoverPill(string caption)
    {
        var pill = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            // A stadium, like the readout grounds §17.2 gives these cells.
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1A, 0x1A, 0x1A)),
        };
        var tip = new ToolTip
        {
            Content = pill,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };
        tip.Opened += (_, _) =>
        {
            try
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
                row.Children.Add(PillPair(_zoomLocked, MeasurementMenu.Percent(SafeZoom())));
                row.Children.Add(PillPair(_tiltLocked, MeasurementMenu.Degrees(0)));

                var stack = new StackPanel { Spacing = 3 };
                stack.Children.Add(row);
                stack.Children.Add(new TextBlock
                {
                    Text = caption,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0xF2, 0xF2, 0xF2)),
                });
                pill.Child = stack;
            }
            catch { }
        };
        return tip;
    }

    private static FrameworkElement PillPair(bool locked, string value)
    {
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var ink = Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2);
        pair.Children.Add(Icons.Mark(locked ? Icons.LockClosed : Icons.LockOpen,
                                     locked ? ink : Color.FromArgb(0x8C, 0xF2, 0xF2, 0xF2), 13));
        pair.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(ink),
        });
        return pair;
    }

    private float SafeZoom()
    {
        try { return _h.Surface().ViewZoom; } catch { return 1f; }
    }

    /// <summary>The Measurement panel (§17.1), built on first use. A session that
    /// never taps a readout never pays for it.</summary>
    private MeasurementMenu Measurement
    {
        get
        {
            if (_measure != null) return _measure;
            _measure = new MeasurementMenu(_host, new MeasurementMenu.Host
            {
                Zoom = SafeZoom,
                SetZoom = z =>
                {
                    _h.Surface().SetViewZoom(z);
                    _lockedZoom = z;
                    SyncReadouts();
                },
                ZoomLocked = () => _zoomLocked,
                SetZoomLocked = on =>
                {
                    _zoomLocked = on;
                    _lockedZoom = SafeZoom();
                    // The BAR is what re-lays out, so the bar is what rebuilds.
                    Build();
                },
                // Always 0: there is no canvas rotation to read. The panel says
                // so rather than inventing a number.
                Tilt = () => 0,
                TiltLocked = () => _tiltLocked,
                SetTiltLocked = on =>
                {
                    _tiltLocked = on;
                    // §17.1's observable behaviour: the tilt padlock appearing in
                    // the row is what shifts the zoom readout sideways.
                    Build();
                },
                Status = s => { try { _h.PageOps().Status(s); } catch { } },
                KeepOpenOver = () =>
                {
                    try
                    {
                        var o = _right.TransformToVisual(_host).TransformPoint(new Windows.Foundation.Point(0, 0));
                        return new Windows.Foundation.Rect(o.X, o.Y, _right.ActualWidth, _right.ActualHeight);
                    }
                    catch { return null; }
                },
            });
            // An OBSTACLE, exactly as the two clusters are (K.21) and registered
            // exactly as they are: it is chrome the user did not place, so the
            // movable panes route around it and the solver never moves IT — which
            // matters, because its own position is derived from the bar's metrics
            // and a solver that re-homed it would fight that.
            _layout.Register("measurement", _measure.Root);
            // 23 ROW 4 - A PANEL BUILT AFTER THE RESERVE SETTLED HAS TO READ IT.
            //
            // ApplyDockInset is the only writer of _measure.RightDockWidth, and
            // it runs from SetStripReserve, which early-returns unless the value
            // MOVED. That guard is right and stays: ApplyFullscreenChrome is
            // self-correcting and calls it far more often than it changes. But it
            // means the reserve is pushed, never pulled - so a panel that did not
            // exist at the moment the value last moved never hears about it, and
            // this one is built lazily on first use.
            //
            // Measured before the change: in fullscreen with the reserve settled
            // at 144, the panel's first open put its info glyph at
            // 1410.0..1423.5 DIP while the cluster's help button ended at 1269.0
            // - exactly StripReserve adrift. F11 out and back in, which forces
            // 144 -> 0 -> 144, snapped it home, which is what named the guard.
            //
            // So the fix is here rather than in the guard: the panel reads the
            // current value once, at construction, through the one writer.
            ApplyDockInset();
            return _measure;
        }
    }

    private bool _contentRefreshPending;

    /// <summary>One rebuild per idle turn, however many edits landed. A pane that
    /// is closed costs nothing at all.</summary>
    private void ScheduleContentRefresh()
    {
        if (_contentRefreshPending) return;
        if (_layersPane?.IsOpen != true && _commentsPane?.IsOpen != true) return;
        _contentRefreshPending = true;
        try
        {
            if (!_host.DispatcherQueue.TryEnqueue(
                    Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => { _contentRefreshPending = false; RebuildOpenPanel(); }))
                _contentRefreshPending = false;
        }
        catch { _contentRefreshPending = false; }
    }

    private void OnViewChanged()
    {
        var s = _h.Surface();
        float zoom = s.ViewZoom;
        // Speed round 2, step 1: a pure pan leaves ViewZoom unchanged, so skip
        // formatting readouts and rebuilding MeasurementMenu locks/chips on every pan delta.
        if (_on && zoom != _lastSyncedZoom)
            SyncReadouts();
        if (!_zoomLocked || _reasserting) return;
        if (Math.Abs(zoom - _lockedZoom) < 0.001f) return;
        _reasserting = true;
        try { s.SetView(s.GetView().Offset, _lockedZoom); }
        finally { _reasserting = false; }
    }

    // =====================================================================
    // Import — a simple dropdown (V3 I / E)
    // =====================================================================
    private MenuFlyout BuildImportMenu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(ChromeUi.MenuItem("From file…", Icons.File, () => _ = ImportFileAsync(),
            tip: "An image lands on the page; a PDF comes in as a section."));
        menu.Items.Add(ChromeUi.MenuItem("Paste from clipboard", Icons.Clipboard, _h.PasteImage));
        // No capture path exists in the app, so this is present and honest
        // rather than a button that opens nothing.
        menu.Items.Add(ChromeUi.MenuItem("Take a photo", Icons.Camera,
            () => _h.PageOps().Status("Camera capture is not available — Quill has no capture path yet."),
            enabled: false,
            tip: "Not available: Quill has no camera capture path yet."));
        return menu;
    }

    private async Task ImportFileAsync()
    {
        try
        {
            var file = await _h.PickOpen(new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".pdf" });
            if (file == null) return;
            if (file.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) { _h.ImportPdf(); return; }
            // §58.11 R1: the image lands on the active layer. Refused before it
            // is copied into the library's assets; the surface raises the
            // message (MainWindow puts it on the status line with "Show it").
            if (!_h.Surface().CanCreateOnActiveLayer()) return;

            // Copy into the library's own assets folder first, exactly as the
            // clipboard path does, so the page never points at a file the user
            // may move or delete.
            var dir = System.IO.Path.Combine(Services.LibraryStore.Dir, "assets");
            System.IO.Directory.CreateDirectory(dir);
            string ext = System.IO.Path.GetExtension(file.Path);
            string path = System.IO.Path.Combine(dir, $"{Guid.NewGuid():N}{ext}");
            System.IO.File.Copy(file.Path, path, overwrite: true);

            using var stream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            if (!_h.Surface().InsertImage(path, decoder.PixelWidth, decoder.PixelHeight)) return;   // §58.11 R1
            _h.PageOps().Status("Image placed — drag it to move, drag a corner to resize.");
        }
        catch (Exception ex)
        {
            _h.PageOps().StatusProblem("Could not import that file: " + ex.Message);
        }
    }

    // =====================================================================
    // Export pane
    // =====================================================================
    private void OpenExport()
    {
        _export ??= ExportWindow.Attach(_host, new ExportWindow.Host
        {
            Surface = _h.Surface,
            Page = () => _h.PageOps().Page(),
            Notebook = _h.Notebook,
            Section = _h.Section,
            PickSave = _h.PickSave,
            Status = s => _h.PageOps().Status(s),
            StatusProblem = s => _h.PageOps().StatusProblem(s),
            CollectVectors = _h.CollectVectors,
        });
        _export.Toggle();
    }

    // =====================================================================
    // LAYERS (§49.5, CONCEPTS-REF 74): choose, add, rename, reorder, delete,
    // hide and fade, one row per layer, top layer first.
    //
    // What each button does is LayerEdits (Services, no UI types, run by
    // tools/LayerRoundTrip); this is its hands. Every control holds the page
    // its row was drawn for and hands it back with the edit, because layer
    // keys start again on every page (74.2).
    // =====================================================================

    /// <summary>The name being typed, or null. The box is only its keyboard.</summary>
    private LayerRename? _layerRename;
    private LayerRowDrag? _layerDrag;
    /// <summary>The panel as last built, and the chosen row's name button in it.</summary>
    private FrameworkElement? _layersBody;
    private Control? _layerFocus;
    /// <summary>A pointer is down inside the panel. A rebuild then would take away the
    /// button under it before its click, or the slider being dragged.</summary>
    private bool _layersPressed;
    private bool _layersStale;
    /// <summary>§76.4: the chosen layer whose opacity, rename and delete are showing.</summary>
    private (Guid Page, int Key)? _layerOpen;
    private readonly LayerPictures _layerPictures = new();

    /// <summary>Rebuilds the open Layers pane, or notes that it has to be once the
    /// hand is off it.</summary>
    private void RefreshLayersPane()
    {
        if (_layersPane?.IsOpen != true) return;
        if (_paneWindow != null) { _layersStale = true; return; }   // its button is in here
        if (_layerRename != null || _layerDrag != null || _layersPressed) { _layersStale = true; return; }
        bool focused = HasFocusWithin(_layersBody);
        _layersPane.RefreshIfOpen();
        // Rebuilding throws the focused button away, and focus would land wherever
        // XAML finds next, which can be a text field.
        if (focused && _layerFocus is { } f) f.Loaded += (_, _) => f.Focus(FocusState.Programmatic);
    }

    private bool HasFocusWithin(FrameworkElement? root)
    {
        if (root == null || _host.XamlRoot == null) return false;
        var at = FocusManager.GetFocusedElement(_host.XamlRoot) as DependencyObject;
        for (; at != null; at = VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, root)) return true;
        return false;
    }

    /// <summary>Ends whatever the hand was in the middle of: a dragged row goes back,
    /// a name being typed is kept. Called when the pane closes, the page changes or the
    /// colours do.</summary>
    private void EndLayerEdits(bool pageGone = false)
    {
        _layerDrag?.Cancel();
        EndLayerRename(keep: true, pageGone);
    }

    private void EndLayerRename(bool keep, bool pageGone = false)
    {
        if (_layerRename is not { } r) return;
        _layerRename = null;   // first: the box's own events come back here
        if (!keep) r.Cancel();
        else r.Finish(pageGone ? null : action => _h.Surface().ApplyLayerAction(r.Page, action));
        _h.PageOps().Save();
        ScheduleContentRefresh();
    }

    /// <summary>Runs one of <see cref="LayerEdits"/>'s answers on the page the control was
    /// drawn for. <paramref name="said"/> answers the status line, or null when the edit
    /// did not happen.</summary>
    private void RunLayerEdit(NotePage page, IPageAction? action, Func<string?>? said = null)
    {
        EndLayerRename(keep: true);
        if (action == null) return;
        _h.Surface().ApplyLayerAction(page, action);
        ScheduleContentRefresh();
        if (said?.Invoke() is { } text) _h.PageOps().Status(text);
    }

    private FrameworkElement BuildLayersPanel()
    {
        var page = _h.PageOps().Page();
        // No Heading("Layers") here: CanvasPane already draws the pane's title.
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };  // width: ChromeBars.MakePane (§59.12)
        _layersBody = panel;
        _layerFocus = null;
        _layersPressed = _layersStale = false;

        if (page == null)
        {
            panel.Children.Add(ChromeUi.Caption("No page is open."));
            return panel;
        }

        void Up(object _, PointerRoutedEventArgs __)
        {
            if (!ReferenceEquals(_layersBody, panel)) return;
            _layersPressed = false;
            if (_layersStale) ScheduleContentRefresh();
        }
        var up = new PointerEventHandler(Up);
        panel.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => { if (ReferenceEquals(_layersBody, panel)) _layersPressed = true; }), true);
        panel.AddHandler(UIElement.PointerReleasedEvent, up, true);
        panel.AddHandler(UIElement.PointerCanceledEvent, up, true);
        panel.AddHandler(UIElement.PointerCaptureLostEvent, up, true);
        panel.PointerExited += (s, e) =>
        {
            // A press on the bare plate is captured by nobody, so its release can happen
            // outside and never be heard. Leaving a child for its neighbour is not leaving.
            var at = e.GetCurrentPoint(panel).Position;
            if (at.X < 0 || at.Y < 0 || at.X >= panel.ActualWidth || at.Y >= panel.ActualHeight) Up(s, e);
        };

        // The tooltip says what the caption under this button used to.
        var newLayer = LayerButton(Icons.LayerAdd, 2.5, Loc.T("Layers.Add"), () =>
        {
            var add = (AddLayerAction)LayerEdits.Add(page);
            RunLayerEdit(page, add, () => page.Layers?.Find(l => l.Key == add.Key) is { } made
                ? Loc.T("Layers.Added", PageLayers.DisplayName(page, made)) : null);
        });
        newLayer.Margin = new Thickness(PaneIndent, 0, 0, 5);
        ToolTipService.SetToolTip(newLayer, Loc.T("Layers.Caption"));
        panel.Children.Add(newLayer);

        // ONE source for what is on which layer: the SAME buckets the renderer
        // paints (18.5). InOrder yields BOTTOM first, because that is paint order;
        // a layers list reads the other way up.
        var buckets = PageLayers.InOrder(page).ToList();
        int active = PageLayers.Active(page).Key;
        var rows = new StackPanel { Spacing = LayerRowGap };
        for (int i = buckets.Count - 1; i >= 0; i--)
            rows.Children.Add(BuildLayerRow(page, buckets[i], buckets[i].Layer.Key == active, buckets.Count > 1 ? rows : null));
        panel.Children.Add(rows);
        if (GridShown(page) is { } grid) panel.Children.Add(BuildGridRow(page, grid));
        _layersPane?.SetTip(PageCounts(page));
        return panel;
    }

    /// <summary>What Concepts' columns stand in from the header by.</summary>
    private const double PaneIndent = 11;

    /// <summary>None: the rows touch, so the line between two eyes is unbroken. The air
    /// is inside them (<see cref="LayerRowAir"/>).</summary>
    private const double LayerRowGap = 0;
    private const double LayerRowAir = 3, LayerFaceW = 88, LayerFaceH = 55, LayerEyeW = 31;

    /// <summary>One layer, as Concepts draws it: its eye, its picture, its name and its
    /// opacity, on a patch of the page's own colour. The picture is also the handle that
    /// moves it. The layer being drawn on stands on a card with a ring round its picture;
    /// a tap on that one opens its opacity, rename and delete.
    ///
    /// <para><b>The derived name is SHOWN and never written back</b> (18): the rename box
    /// offers it as a placeholder, not as text.</para>
    ///
    /// <para>The eye and the slider update their own row and rebuild nothing.</para></summary>
    private FrameworkElement BuildLayerRow(NotePage page, LayerContent content, bool active, StackPanel? dragIn)
    {
        var ops = _h.PageOps();
        var layer = content.Layer;
        int key = layer.Key;
        string name = PageLayers.DisplayName(page, layer);
        bool open = active && _layerOpen == (page.Id, key);
        var order = PageLayers.All(page);

        var row = PaneLine();
        row.HorizontalAlignment = open ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        row.Padding = new Thickness(6, LayerRowAir, 3, LayerRowAir);
        var stack = new StackPanel();
        row.Child = stack;

        var caption = ChromeUi.Caption("");
        caption.FontSize = 13;
        caption.Margin = new Thickness(0);
        caption.TextWrapping = TextWrapping.NoWrap;
        void Say()
        {
            var l = PageLayers.Of(page, key);
            var parts = new List<string> { Math.Round(Math.Clamp(l.Opacity, 0f, 1f) * 100) + "%" };
            if (l.Hidden) parts.Add(Loc.T("Layers.HiddenMark"));
            if (l.Locked) parts.Add("locked");
            caption.Text = string.Join(" · ", parts);
        }
        Say();

        void Choose()
        {
            EndLayerRename(keep: true);
            _layerOpen = active && !open ? (page.Id, key) : null;
            if (!active)
            {
                _h.Surface().SetActiveLayer(page, key);
                ops.Save();
            }
            ScheduleContentRefresh();
        }

        FrameworkElement title;
        if (_layerRename is { } renaming && ReferenceEquals(renaming.Page, page) && renaming.Key == key)
        {
            title = LayerNameBox(renaming, new Layer { Key = key }, page);
            title.Margin = new Thickness(6, 0, 4, 0);
        }
        else
        {
            var words = new StackPanel { Spacing = 1 };
            var label = ChromeUi.Label(name, strong: active);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(label);
            words.Children.Add(caption);
            var choose = new Button
            {
                Content = words,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Height = LayerFaceH,
                Padding = new Thickness(7, 0, 12, 0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(choose, name);
            ToolTipService.SetToolTip(choose, (active ? name + ": " + Loc.T("Layers.Options.Tip") : Loc.T("Layers.Choose.Tip", name))
                + " (" + (content.Count == 1 ? Loc.T("Layers.One") : Loc.T("Layers.Many", content.Count)) + ")");
            choose.Click += (_, _) => Choose();
            if (active) _layerFocus = choose;
            title = choose;
        }

        var face = LayerFace(active);
        face.Opacity = layer.Hidden ? 0.45 : 1;
        _layerPictures.Show(face, page, key, _host.XamlRoot?.RasterizationScale ?? 1);

        var line = LayerLine(face, title, active);
        line.Children.Add(LayerEye(!layer.Hidden, on =>
        {
            PageWrites.SetLayerHidden(page, key, !on);
            // §49: the ink cache holds RENDERED PIXELS of settled strokes, and a
            // layer toggle changes what should be in them without touching a
            // single stroke.
            if (ReferenceEquals(page, ops.Page())) _h.Surface().LayersChanged();
            ops.Save();
            Say();
            face.Opacity = on ? 1 : 0.45;
            ops.Status(on
                ? name + " is showing again."
                : name + " is hidden — its ink is off the page and cannot be selected.");
        }, Loc.T("Layers.Visible", name),
            above: order[^1].Key != key, below: order[0].Key != key || GridShown(page) != null));
        if (dragIn != null) LayerHandle(page, key, row, dragIn, face, Choose);
        else face.Tapped += (_, _) => Choose();
        stack.Children.Add(line);
        if (!open) return row;

        // A stock Slider, exactly as the Precision panel's two are. CanvasPane
        // pushes RequestedTheme onto the pane root for these, because a stock
        // control resolves its own brushes from ElementTheme and not from
        // PageTheme - so putting one here costs nothing extra to theme.
        var opacity = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            Header = Loc.T("Layers.Opacity"),
            Value = Math.Round(Math.Clamp(layer.Opacity, 0f, 1f) * 100.0),
            Margin = new Thickness(LayerEyeW, 6, 8, 0),
        };
        // Subscribed AFTER Value is set, so BUILDING a row can never write.
        opacity.ValueChanged += (_, e) =>
        {
            PageWrites.SetLayerOpacity(page, key, (float)(e.NewValue / 100.0));
            // false: nothing appears or disappears when only the multiplier
            // moves, and a full text-layer rebuild at slider tick rate would
            // take the caret out of a box the user was typing in.
            if (ReferenceEquals(page, ops.Page())) _h.Surface().LayersChanged(visibilityChanged: false);
            ops.Save();
            Say();
        };
        ChromeUi.PaneSlider(opacity);   // §59.44: a track that reaches 3:1 on its ground
        stack.Children.Add(opacity);
        if (order[0].Key != key || GridShown(page) != null)
        {
            // the line between the eyes runs on past the open part
            var on = new Grid();
            row.Child = null;
            on.Children.Add(stack);
            on.Children.Add(new Border
            {
                Width = 1.5,
                Margin = new Thickness((LayerEyeW - 1.5) / 2, LayerFaceH, 0, -LayerRowAir),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(ChromeUi.Wash(0x60)),
            });
            row.Child = on;
        }

        var buttons = ChromeUi.Row(6);
        buttons.Margin = new Thickness(LayerEyeW, 2, 0, 6);
        buttons.Children.Add(LayerButton(null, 0, Loc.T("Layers.Rename"), () => StartLayerRename(page, key), filled: true));
        if (LayerEdits.CanDelete(page, key))
            buttons.Children.Add(LayerButton(Icons.LayerDelete, 2.0, Loc.T("Layers.Delete"), () =>
                RunLayerEdit(page, LayerEdits.Delete(page, key), () => page.Layers?.Exists(l => l.Key == key) == true
                    ? null : Loc.T("Layers.Deleted", PageLayers.DisplayName(page, layer))), filled: true));
        stack.Children.Add(buttons);
        if (dragIn != null && key == PageLayers.BaseKey)
        {
            var stays = ChromeUi.Caption(Loc.T("Layers.BaseStays"));
            stays.Margin = new Thickness(LayerEyeW, 0, 4, 4);
            stack.Children.Add(stays);
        }
        return row;
    }

    /// <summary>One line of a bare column: a patch of the page's own colour, so the
    /// drawing never runs through the words and nothing else is seen of it.</summary>
    private static Border PaneLine() => new()
    {
        Background = new SolidColorBrush(ChromeUi.Ground),
        CornerRadius = new CornerRadius(6),
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// <summary>A layer's picture frame.</summary>
    private static Border LayerFace(bool active) => new()
    {
        Width = LayerFaceW,
        Height = LayerFaceH,
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(active ? 1.5 : 1),
        BorderBrush = new SolidColorBrush(active ? ChromeUi.Muted : ChromeUi.Hairline),
        Background = new SolidColorBrush(ChromeUi.Ground),
    };

    /// <summary>The eye's place, then the card: picture and words.</summary>
    private static Grid LayerLine(FrameworkElement face, FrameworkElement words, bool active)
    {
        var card = new Grid();
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        card.CornerRadius = new CornerRadius(4);
        if (active) card.Background = new SolidColorBrush(ChromeUi.Wash(0x1C));
        words.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(words, 1);
        card.Children.Add(words);
        card.Children.Add(face);
        // the same mark every button that opens something has
        if (active) { var more = MenuMark.OnPlate(LayerFaceH, LayerFaceH, PageTheme.PaneMenuMark(ChromeUi.Ground, ChromeUi.Ink)); Grid.SetColumn(more, 1); card.Children.Add(more); }

        var line = new Grid { Height = LayerFaceH };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LayerEyeW) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(card, 1);
        line.Children.Add(card);
        return line;
    }

    /// <summary>The eye that shows or hides a layer, and the line that runs from one eye
    /// to the next.</summary>
    private static FrameworkElement LayerEye(bool on, Action<bool> changed, string name, bool above, bool below)
    {
        var cell = new Grid { Margin = new Thickness(0, -LayerRowAir, 0, -LayerRowAir) };
        void Link(VerticalAlignment to) => cell.Children.Add(new Border
        {
            Width = 1.5,
            Height = (LayerFaceH + 2 * LayerRowAir - 20) / 2,
            VerticalAlignment = to,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(ChromeUi.Wash(0x60)),
        });
        if (above) Link(VerticalAlignment.Top);
        if (below) Link(VerticalAlignment.Bottom);
        var eye = ChromeUi.MarkToggle(Icons.Eye, on, changed, name, LayerEyeW, LayerFaceH);
        ToolTipService.SetToolTip(eye, name);
        cell.Children.Add(eye);
        return cell;
    }

    /// <summary>A button of the bare columns: a mark and a word on the page's colour, or
    /// on a light fill for the ones that belong to an open row.</summary>
    private static Button LayerButton(string? mark, double weight, string label, Action onTap, bool filled = false)
    {
        var both = ChromeUi.Row(8);
        if (mark != null) both.Children.Add(Icons.Mark(mark, ChromeUi.Ink, 14, stroked: true, thickness: weight));
        var words = ChromeUi.Label(label, strong: !filled);
        words.FontSize = 14;
        both.Children.Add(words);
        var b = new Button
        {
            Content = both,
            Height = 32,
            Padding = new Thickness(filled ? 12 : 7, 0, 12, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(filled ? PageTheme.Over(ChromeUi.Wash(0x24), ChromeUi.Ground) : ChromeUi.Ground),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label);
        b.Click += (_, _) => onTap();
        return b;
    }

    // ---- the grid, under the layers (76.4) ----------------------------------

    /// <summary>The grid each page had when it was switched off here, so the eye and the
    /// checkbox can bring it back. For this run only.</summary>
    private readonly Dictionary<Guid, GridType> _gridWas = new();

    private GridType? GridShown(NotePage page) =>
        page.Grid != GridType.None ? page.Grid : _gridWas.TryGetValue(page.Id, out var was) ? was : null;

    private void ShowGrid(NotePage? page, bool on)
    {
        if (page == null || !ReferenceEquals(page, _h.PageOps().Page())) return;
        if (on == (page.Grid != GridType.None)) return;
        if (on) _h.PageOps().SetGrid(_gridWas.TryGetValue(page.Id, out var was) ? was : GridType.Dotted);
        else { _gridWas[page.Id] = page.Grid; _h.PageOps().SetGrid(GridType.None); }
        try { _host.DispatcherQueue.TryEnqueue(RebuildOpenPanel); } catch { }
    }

    private static GridKind KindOf(GridType type) =>
        GridSpec.KindOf(new NotePage { Grid = type }) ?? GridKind.Dot;

    /// <summary>The page's grid closes the list as its lowest layer, as in Concepts. Its
    /// eye switches it off, a tap opens its window.</summary>
    private FrameworkElement BuildGridRow(NotePage page, GridType type)
    {
        bool on = page.Grid != GridType.None;
        var spec = GridSpec.FromPage(page, KindOf(type));
        string name = GridPresets.RowLabel(spec.Kind);
        var row = PaneLine();
        row.Padding = new Thickness(6, LayerRowAir, 3, LayerRowAir);

        var face = LayerFace(false);
        face.Opacity = on ? 1 : 0.45;
        if (GridArt.Strip(spec, ChromeUi.Ground, (float)LayerFaceW, (float)LayerFaceH, (float)(96 * (_host.XamlRoot?.RasterizationScale ?? 1))) is { } art)
            face.Background = new ImageBrush { ImageSource = art, Stretch = Stretch.Fill };

        var words = new StackPanel { Spacing = 1 };
        words.Children.Add(ChromeUi.Label(name));
        var caption = ChromeUi.Caption(Math.Round(spec.Opacity * 100) + "%" + (on ? "" : " · " + Loc.T("Layers.HiddenMark")));
        caption.FontSize = 13;
        caption.Margin = new Thickness(0);
        words.Children.Add(caption);
        var open = new Button
        {
            Content = words,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = LayerFaceH,
            Padding = new Thickness(7, 0, 12, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, name + " grid");
        open.Click += (_, _) => OpenGridWindow(open);
        face.Tapped += (_, _) => OpenGridWindow(open);

        var line = LayerLine(face, open, false);
        line.Children.Add(LayerEye(on, v => ShowGrid(page, v), name + " grid visible", above: true, below: false));
        row.Child = line;
        return row;
    }

    // ---- rename, in place (74.4) ------------------------------------------

    private void StartLayerRename(NotePage page, int key)
    {
        EndLayerEdits();
        if (!ReferenceEquals(page, _h.PageOps().Page())) return;
        _layerRename = new LayerRename(page, key);
        _layersPane?.RefreshIfOpen();
    }

    private TextBox LayerNameBox(LayerRename rename, Layer unnamed, NotePage page)
    {
        var box = new TextBox
        {
            Text = rename.Text,
            PlaceholderText = PageLayers.DisplayName(page, unnamed),
            FontSize = 13,
            MaxLength = 80,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Loc.T("Layers.NameBox"));
        bool Mine() => ReferenceEquals(_layerRename, rename);
        box.Loaded += (_, _) => { if (Mine()) { box.Focus(FocusState.Programmatic); box.SelectAll(); } };
        box.TextChanged += (_, _) =>
        {
            if (!Mine() || rename.Text == box.Text) return;
            rename.Type(box.Text);
            _h.PageOps().Save();
        };
        box.KeyDown += (_, e) =>
        {
            if (!Mine() || e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)) return;
            e.Handled = true;
            EndLayerRename(keep: e.Key == Windows.System.VirtualKey.Enter);
        };
        box.LostFocus += (_, _) =>
        {
            // The box's own cut/copy/paste menu takes the focus and gives it back.
            if (Mine() && box.ContextFlyout?.IsOpen != true && box.SelectionFlyout?.IsOpen != true)
                EndLayerRename(keep: true);
        };
        return box;
    }

    // ---- reorder, by the handle (74.3) ------------------------------------

    /// <summary>§76.4: the layer's picture is what it is moved by. A press that does not
    /// travel is a tap on the row.</summary>
    private void LayerHandle(NotePage page, int key, Border row, StackPanel rows, FrameworkElement handle, Action tap)
    {
        // Without this the pane's scroller takes a touch or pen drag as a scroll.
        handle.ManipulationMode = ManipulationModes.None;
        ToolTipService.SetToolTip(handle, Loc.T("Layers.Drag.Tip"));

        handle.PointerPressed += (_, e) =>
        {
            if (_layerDrag != null || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            EndLayerRename(keep: true);
            if (LayerRowDrag.Start(row, rows, e, () => { _layerDrag = null; if (_layersStale) ScheduleContentRefresh(); })?.Over(LayerKeys(page)) is not { } drag) return;
            if (!handle.CapturePointer(e.Pointer)) { drag.Cancel(); return; }
            _layerDrag = drag;
            e.Handled = true;
        };
        handle.PointerMoved += (_, e) => { if (_layerDrag is { } d && d.Owns(row, e)) { d.Move(e); e.Handled = true; } };
        handle.PointerReleased += (_, e) =>
        {
            if (_layerDrag is not { } d || !d.Owns(row, e)) return;
            e.Handled = true;
            d.Move(e);
            int target = d.Target;
            // The stack can have changed under the hand (an undo on the dial, a sync). The
            // rows then describe an order that is gone, so the drop does nothing.
            bool same = page.Layers is { } ls && ls.Count == rows.Children.Count
                        && ls[LayerDrag.IndexOfRow(ls.Count, d.From)].Key == key && !d.Changed(LayerKeys(page));
            d.Cancel();   // puts the rows back; the rebuild draws the new order
            handle.ReleasePointerCapture(e.Pointer);
            if (!d.Travelled) { tap(); return; }
            if (same) RunLayerEdit(page, LayerEdits.Move(page, key, LayerDrag.IndexOfRow(rows.Children.Count, target)));
        };
        void Lost(object _, PointerRoutedEventArgs e) { if (_layerDrag is { } d && d.Owns(row, e)) d.Cancel(); }
        handle.PointerCanceled += Lost;
        handle.PointerCaptureLost += Lost;
    }

    private static int[] LayerKeys(NotePage page) => PageLayers.All(page).Select(l => l.Key).ToArray();

    /// <summary>The moving picture of a reorder: the row under the hand follows it, the
    /// others step aside, and near the pane's edge the pane scrolls. It changes nothing
    /// on the page. <see cref="LayerDrag"/> decides where the row would land.</summary>
    private sealed class LayerRowDrag
    {
        private readonly Border _row;
        private readonly StackPanel _rows;
        private readonly Action _ended;
        private readonly Brush _ground;
        private readonly double[] _tops, _heights;
        private readonly uint _pointer;
        private readonly TranslateTransform _follow = new();
        private readonly ScrollViewer? _scroller;
        private readonly double _listTop, _startY;
        private readonly DispatcherTimer _edge = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private double _pointerY;
        private bool _over;

        public int From { get; }
        public int Target { get; private set; }

        private LayerRowDrag(Border row, StackPanel rows, PointerRoutedEventArgs e, Action ended)
        {
            _row = row;
            _rows = rows;
            _ended = ended;
            _pointer = e.Pointer.PointerId;
            From = Target = rows.Children.IndexOf(row);
            var all = rows.Children.Cast<FrameworkElement>().ToList();
            _tops = all.Select(r => (double)r.ActualOffset.Y).ToArray();
            _heights = all.Select(r => r.ActualHeight).ToArray();

            DependencyObject? up = rows;
            while (up != null && up is not ScrollViewer) up = VisualTreeHelper.GetParent(up);
            _scroller = up as ScrollViewer;
            if (_scroller != null)
                _listTop = rows.TransformToVisual(_scroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y + _scroller.VerticalOffset;
            Read(e);
            _startY = ListY;

            foreach (var r in all)
                if (!ReferenceEquals(r, row)) r.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(120) };
            _ground = row.Background;
            row.Background = new SolidColorBrush(PageTheme.BareFill);   // the rows it passes must not show through
            row.RenderTransform = _follow;
            Canvas.SetZIndex(row, 1);
            _edge.Tick += (_, _) => ScrollAtEdge();
            _edge.Start();
        }

        public static LayerRowDrag? Start(Border row, StackPanel rows, PointerRoutedEventArgs e, Action ended) =>
            rows.Children.Count > 1 && rows.Children.Contains(row) ? new LayerRowDrag(row, rows, e, ended) : null;

        private int[]? _keys;
        /// <summary>Whether the layers are no longer the ones the rows were drawn from.</summary>
        public bool Changed(int[] keysNow) => _keys != null && !_keys.AsSpan().SequenceEqual(keysNow);
        public LayerRowDrag Over(int[] keys) { _keys = keys; return this; }

        public bool Owns(Border row, PointerRoutedEventArgs e) => ReferenceEquals(row, _row) && e.Pointer.PointerId == _pointer;

        private void Read(PointerRoutedEventArgs e) =>
            _pointerY = e.GetCurrentPoint(_scroller ?? (UIElement)_rows).Position.Y;

        /// <summary>The pointer's height in the list itself, whatever the pane has scrolled to.</summary>
        private double ListY => _scroller == null ? _pointerY : _pointerY + _scroller.VerticalOffset - _listTop;

        public void Move(PointerRoutedEventArgs e) { Read(e); Follow(); }

        /// <summary>Whether the hand has moved enough to mean it: under 4 DIP it was a tap.</summary>
        public bool Travelled { get; private set; }

        private void Follow()
        {
            if (_over) return;
            Travelled |= Math.Abs(ListY - _startY) >= 4;
            if (!Travelled) return;
            int last = _tops.Length - 1;
            double dy = Math.Clamp(ListY - _startY, -_tops[From], _tops[last] + _heights[last] - _heights[From] - _tops[From]);
            _follow.Y = dy;
            Target = LayerDrag.TargetRow(_tops, _heights, From, dy);
            for (int i = 0; i < _tops.Length; i++)
                if (i != From)
                    _rows.Children[i].Translation =
                        new System.Numerics.Vector3(0, (float)LayerDrag.Shift(i, From, Target, _heights[From] + LayerRowGap), 0);
        }

        private void ScrollAtEdge()
        {
            if (_scroller == null) return;
            const double near = 32, step = 7;
            double by = _pointerY < near ? -step : _pointerY > _scroller.ActualHeight - near ? step : 0;
            double to = Math.Clamp(_scroller.VerticalOffset + by, 0, _scroller.ScrollableHeight);
            if (Math.Abs(to - _scroller.VerticalOffset) > 0.5) _scroller.ChangeView(null, to, null, true);
            Follow();
        }

        /// <summary>Lets go: every row back where it was. Safe to call twice.</summary>
        public void Cancel()
        {
            if (_over) return;
            _over = true;
            _edge.Stop();
            // The moved row follows the hand with a RenderTransform, and WinUI refuses to touch
            // Translation on such an element: it threw here, so a dragged layer never landed.
            _row.RenderTransform = null;
            foreach (var r in _rows.Children)
                if (!ReferenceEquals(r, _row)) { r.TranslationTransition = null; r.Translation = default; }
            _row.Background = _ground;
            Canvas.SetZIndex(_row, 0);
            _ended();
        }
    }

    /// <summary>What is actually on this page, counted live: the column's tooltip (it was
    /// a list under the layers, which Concepts does not have).</summary>
    private static string PageCounts(NotePage page)
    {
        int images = page.Shapes.Count(x => x.Kind == ShapeKind.Image);
        int tables = page.Shapes.Count(x => x.Kind == ShapeKind.Table);
        return $"On this page: {page.Strokes.Count} strokes, {page.Shapes.Count - images - tables} shapes, " +
               $"{page.Texts.Count} text boxes, {images} images, {tables} tables, {page.Comments.Count} comments";
    }

    // =====================================================================
    // PRECISION (76.4) - Concepts' five lines: a checkbox, a name, and a value that
    // opens a small window of its own. Real where the feature exists, dimmed and
    // explained where it does not.
    // =====================================================================
    private FrameworkElement BuildPrecisionPanel()
    {
        var ops = _h.PageOps();
        bool page = ops.Page() != null;
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };  // width: ChromeBars.MakePane (§59.12)
        _precisionSync.Clear();

        panel.Children.Add(PrecisionLine("Grid", () => ops.Page()?.Grid is { } g && g != GridType.None,
            page ? on => ShowGrid(ops.Page(), on) : null,
            "Show or hide the page's grid",
            () => GridPresets.Title(KindOf(ops.Page() is { } p && GridShown(p) is { } g ? g : GridType.Dotted)), page ? OpenGridWindow : null));
        panel.Children.Add(PrecisionLine("Snap", () => false, null,
            "Not available yet: Quill does not snap strokes to the grid or to other shapes.", null, null));
        panel.Children.Add(PrecisionLine("Measure", () => null, null,
            "The drawing scale: how many units of the page make one inch",
            () => $"{Math.Round(UnitsPerInch(ops.Page()))} units to an inch", page ? OpenMeasureWindow : null));
        panel.Children.Add(PrecisionLine("Guide", () => _h.PerspectiveVps() > 0, page ? ShowGuide : null,
            "Show or hide the perspective guide", () => PerspectiveName(GuidePoints()), page ? OpenGuideWindow : null));
        panel.Children.Add(PrecisionLine("Recognition", () => ops.Library().ShapeRecognition, v =>
        {
            if (ops.Library().ShapeRecognition == v) return;
            ops.Library().ShapeRecognition = v;
            _h.Surface().ShapeRecognition = v;
            ops.Save();
        }, "Hold the pen still at the end of a stroke and Quill snaps the squiggle to a perfect shape.", null, null));
        return panel;
    }

    /// <summary>Puts each line's box and value right without rebuilding it: a rebuild takes
    /// the focus from the line just used, and XAML hands it to the menu button.</summary>
    private readonly List<Action> _precisionSync = new();
    private void SyncPrecision()
    {
        if (_precisionPane?.IsOpen == true) foreach (var line in _precisionSync) line();
    }

    /// <summary>The guide that is on, or the one that was.</summary>
    private int _guideWas = 1;
    private int GuidePoints() => _h.PerspectiveVps() is > 0 and var n ? _guideWas = n : _guideWas;
    private void ShowGuide(bool on)
    {
        // setting it again would put points the user has moved back at their start
        if (on != _h.PerspectiveVps() > 0) _h.SetPerspective(on ? _guideWas : 0);
    }
    private static string PerspectiveName(int points) => $"{points}-point";
    private static double UnitsPerInch(NotePage? page) => Math.Clamp(page?.UnitsPerInch > 0 ? page.UnitsPerInch : 96, 48, 300);

    /// <summary><paramref name="on"/> answers null: the line has nothing to switch, so no
    /// box. <paramref name="changed"/> null: there is a box and it cannot be used.</summary>
    private FrameworkElement PrecisionLine(string name, Func<bool?> on, Action<bool>? changed, string tip,
                                           Func<string>? value, Action<FrameworkElement>? open)
    {
        var line = PaneLine();
        line.Height = 32;
        line.Margin = new Thickness(PaneIndent, 0, 0, 0);
        var both = ChromeUi.Row(0);
        line.Child = both;
        var check = ChromeUi.CheckLine(name, on(), changed, tip);
        both.Children.Add(check);
        if (check is ToggleButton box) _precisionSync.Add(() => { if (on() is { } now && box.IsChecked != now) box.IsChecked = now; });
        if (value == null) return line;

        both.Children.Add(new Border { Width = 1, Height = 14, Background = new SolidColorBrush(ChromeUi.Muted), VerticalAlignment = VerticalAlignment.Center });
        var words = ChromeUi.Label(value());
        words.FontSize = 14;
        var b = new Button
        {
            Content = words,
            Height = 32,
            Padding = new Thickness(8, 0, 12, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            IsEnabled = open != null,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        void Say() { words.Text = value(); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name + ": " + words.Text); }
        Say();
        _precisionSync.Add(Say);
        ToolTipService.SetToolTip(b, tip);
        if (open != null) b.Click += (_, _) => open(b);
        both.Children.Add(b);
        return line;
    }

    // ---- the small windows (76.4) -------------------------------------------

    /// <summary>The window a value has opened, or null. While it is up neither column is
    /// rebuilt: the button it hangs from is in one of them.</summary>
    private Flyout? _paneWindow;

    private void OpenPaneWindow(FrameworkElement from, string title, Func<FrameworkElement> body)
    {
        EndLayerEdits();
        _paneWindow?.Hide();
        var box = new StackPanel { Spacing = 14 };
        using (ChromeUi.PaneInk())
        {
            box.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(ChromeUi.Ink),
            });
            box.Children.Add(body());
        }
        var window = new Flyout
        {
            Content = box,
            Placement = FlyoutPlacementMode.RightEdgeAlignedTop,
            FlyoutPresenterStyle = ChromeUi.WindowPresenter(),
        };
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_paneWindow, window)) return;
            _paneWindow = null;
            RebuildOpenPanel();
        };
        _paneWindow = window;
        window.ShowAt(from);
    }

    /// <summary>Round pictures of grids with their names under them, the chosen one ringed.</summary>
    private FrameworkElement GridPictures<T>(IEnumerable<(T Value, GridKind Kind, string Label)> of, Func<T?> chosen, Action<T> choose) where T : struct
    {
        const double d = 70;
        var row = ChromeUi.Row(10);
        var marks = new List<Action>();
        foreach (var (value, kind, label) in of)
        {
            var spec = new GridSpec { Kind = kind };
            GridPresets.Apply(spec, GridPresets.Names(kind).FirstOrDefault() ?? "Custom");
            var art = GridArt.Thumb(spec, ChromeUi.Ground, (float)d, (float)(96 * (_host.XamlRoot?.RasterizationScale ?? 1)));
            row.Children.Add(ChromeUi.PictureOption(art, label, value.Equals(chosen()), () =>
            {
                choose(value);
                foreach (var m in marks) m();
                SyncPrecision();
            }, d, out var mark));
            marks.Add(() => mark(value.Equals(chosen())));
        }
        return row;
    }

    private void OpenGridWindow(FrameworkElement from) => OpenPaneWindow(from, "Grid", () =>
    {
        var ops = _h.PageOps();
        var page = ops.Page();
        var box = new StackPanel { Spacing = 14 };
        box.Children.Add(GridPictures(
            new[] { GridType.Dotted, GridType.Lines, GridType.Square, GridType.Isometric, GridType.Triangle }
                .Select(t => (t, KindOf(t), GridPresets.RowLabel(KindOf(t)))),
            () => ops.Page()?.Grid, ops.SetGrid));
        var spacing = new Slider
        {
            Minimum = 16,
            Maximum = 96,
            StepFrequency = 4,
            Header = "Grid spacing",
            IsEnabled = page != null,
            Value = Math.Clamp(page?.GridSpacing ?? 32, 16, 96),
        };
        spacing.ValueChanged += (_, e) => ops.SetGridSpacing(e.NewValue);
        ChromeUi.PaneSlider(spacing);   // §59.44
        box.Children.Add(spacing);
        box.Children.Add(ChromeUi.Caption("Its colour, weight and angle are in Settings, under Workspace."));
        return box;
    });

    private void OpenMeasureWindow(FrameworkElement from) => OpenPaneWindow(from, "Measure", () =>
    {
        var ops = _h.PageOps();
        var page = ops.Page();
        var box = new StackPanel { Spacing = 10, Width = 380 };
        var upi = new Slider
        {
            Minimum = 48,
            Maximum = 300,
            StepFrequency = 6,
            Header = "Units per inch",
            IsEnabled = page != null,
            Value = UnitsPerInch(page),
        };
        upi.ValueChanged += (_, e) => { ops.SetUnitsPerInch(e.NewValue); SyncPrecision(); };
        ChromeUi.PaneSlider(upi);   // §59.44
        box.Children.Add(upi);
        box.Children.Add(ChromeUi.Caption(
            "The drawing scale keeps millimetre and inch pages, printing and PDF export at their true size. " +
            "This page: " + (page != null && PageSizes.TryResolve(page, out double w, out double h)
                ? $"{Math.Round(w)} x {Math.Round(h)} units." : "an infinite canvas.")));
        return box;
    });

    private void OpenGuideWindow(FrameworkElement from) => OpenPaneWindow(from, "Perspective guide", () => GridPictures<int>(
        new[] { (1, GridKind.OnePoint, PerspectiveName(1)), (2, GridKind.TwoPoint, PerspectiveName(2)), (3, GridKind.ThreePoint, PerspectiveName(3)) },
        () => _h.PerspectiveVps(), n => { if (_h.PerspectiveVps() != n) _h.SetPerspective(n); }));

    /// <summary>A pane's own control changed something the pane displays, so it
    /// rebuilds itself in place. It stays open — the flyout version had to close
    /// to re-render, which made every chip tap dismiss the panel.</summary>
    private void RebuildOpenPanel()
    {
        try
        {
            RefreshLayersPane();
            SyncPrecision();
            _commentsPane?.RefreshIfOpen();
        }
        catch { }
    }

    /// <summary>The small picture on each layer: that layer's own marks, drawn by the
    /// gallery's renderer on a worker. A copy of the page's LISTS is handed over, never
    /// the page, and it is thrown away after.</summary>
    private sealed class LayerPictures
    {
        private readonly Dictionary<(Guid, int), (string Stamp, ImageSource? Art)> _made = new();

        public void Show(Border face, NotePage page, int key, double scale)
        {
            int w = (int)Math.Round(LayerFaceW * scale), h = (int)Math.Round(LayerFaceH * scale);
            var plan = DrawPlan.For(page);
            int bucket = plan.BucketOf(key);
            var only = new NotePage
            {
                Background = page.Background,
                Paper = page.Paper,
                Strokes = page.Strokes.Where(s => plan.BucketOf(s.LayerKey) == bucket).ToList(),
                Shapes = page.Shapes.Where(s => plan.BucketOf(s.LayerKey) == bucket).ToList(),
                Texts = page.Texts.Where(t => plan.BucketOf(t.LayerKey) == bucket).ToList(),
            };
            string stamp = $"{ThumbnailStamp.Of(only)}-{page.Paper}-{w}";
            var at = (page.Id, key);
            if (_made.TryGetValue(at, out var had))
            {
                Put(face, had.Art);   // the last one stands until the new one is drawn
                if (had.Stamp == stamp) return;
            }
            var queue = face.DispatcherQueue;
            _ = Task.Run(() =>
            {
                byte[]? png = null;
                try { png = InkSurface.RenderPageThumbnail(only, w, h, cropToContent: true); } catch { }
                queue.TryEnqueue(async () =>
                {
                    try
                    {
                        Microsoft.UI.Xaml.Media.Imaging.BitmapImage? art = null;
                        if (png != null)
                        {
                            art = new();
                            using var ms = new MemoryStream(png);
                            await art.SetSourceAsync(ms.AsRandomAccessStream());
                        }
                        if (_made.Count > 200) _made.Clear();
                        _made[at] = (stamp, art);
                        Put(face, art);
                    }
                    catch { }
                });
            });
        }

        private static void Put(Border face, ImageSource? art)
        {
            if (art != null) face.Background = new ImageBrush { ImageSource = art, Stretch = Stretch.UniformToFill };
        }
    }

    // =====================================================================
    // COMMENTS — the page's own pins, and the switch that drops new ones
    // (V3 K.17: comments move to the tool window the dial can select)
    // =====================================================================
    private FrameworkElement BuildCommentsPanel()
    {
        var ops = _h.PageOps();
        var page = ops.Page();
        var s = _h.Surface();
        var panel = new StackPanel { Spacing = 2 };  // width: ChromeBars.MakePane (§59.12)

        panel.Children.Add(ChromeUi.ToggleRow("Comment mode", _h.CommentMode(), v =>
        {
            _h.SetCommentMode(v);
            RebuildOpenPanel();
        }, tip: "Tap the page to drop a note pin, or tap a pin to read, resolve or delete it."));

        var lib = ops.Library();
        panel.Children.Add(ChromeUi.ToggleRow("Always show pins", lib.ShowCommentPins, v =>
        {
            lib.ShowCommentPins = v;
            s.ShowCommentsAlways = v;
            s.Refresh();
            ops.Save();
        }, tip: "Keep the pins visible even when comment mode is off."));

        panel.Children.Add(ChromeUi.Rule());

        if (page == null || page.Comments.Count == 0)
        {
            panel.Children.Add(ChromeUi.Caption(page == null
                ? "No page is open."
                : "No comments on this page yet. Switch comment mode on and tap the page to leave one."));
            return panel;
        }

        foreach (var c in page.Comments.OrderBy(x => x.CreatedTicks))
        {
            var comment = c;
            var row = new StackPanel { Spacing = 0, Padding = new Thickness(0, 6, 0, 6) };

            var head = new Grid();
            var when = new DateTime(comment.CreatedTicks, DateTimeKind.Utc).ToLocalTime();
            head.Children.Add(ChromeUi.Label(when.ToString("d MMM HH:mm"), strong: true));
            // §59.27 (TODO 8.27): no Opacity on words. The state mark was the
            // caption ink at 0.6 and a comment's text the caption ink at 0.78
            // (open) or 0.4 (resolved) - a caption already sits near 4.5:1, so
            // every one of them was under it, a resolved comment far under.
            // Open and resolved now differ by INK, both on the plate's floor:
            // an open comment reads in the row ink, a resolved one in the
            // caption ink, and the mark says which.
            var mark = ChromeUi.Caption(comment.Resolved ? "Resolved" : "Open");
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            mark.VerticalAlignment = VerticalAlignment.Center;
            mark.Margin = new Thickness(0);
            head.Children.Add(mark);
            row.Children.Add(head);

            var text = ChromeUi.Caption(string.IsNullOrWhiteSpace(comment.Text) ? "(empty)" : comment.Text);
            if (!comment.Resolved) text.Foreground = new SolidColorBrush(ChromeUi.Ink);
            row.Children.Add(text);

            var actions = ChromeUi.Row(6);
            actions.Children.Add(ChromeUi.Chip("Show", false, () => Centre(comment)));
            actions.Children.Add(ChromeUi.Chip(comment.Resolved ? "Reopen" : "Resolve", false, () =>
            {
                s.ResolveComment(page, comment, !comment.Resolved);
                ops.Save();
                RebuildOpenPanel();
            }));
            actions.Children.Add(ChromeUi.Chip("Delete", false, () =>
            {
                s.DeleteComment(page, comment);
                ops.Save();
                RebuildOpenPanel();
            }));
            row.Children.Add(actions);
            panel.Children.Add(row);
            panel.Children.Add(ChromeUi.Rule());
        }
        return panel;
    }

    /// <summary>Brings a pin into view without changing the zoom — the user is
    /// reading a comment, not reframing the drawing.</summary>
    private void Centre(Models.PageComment c)
    {
        try
        {
            var s = _h.Surface();
            var v = s.GetView();
            var offset = new System.Numerics.Vector2(
                (float)(s.ActualWidth / 2 - c.X * v.Zoom),
                (float)(s.ActualHeight / 2 - c.Y * v.Zoom));
            s.SetView(offset, v.Zoom);
            s.Refresh();
        }
        catch { }
    }
}
