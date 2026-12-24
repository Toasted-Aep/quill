using System.Runtime.InteropServices.WindowsRuntime;
using Quill.Controls;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using VKey = Windows.System.VirtualKey;
using VMod = Windows.System.VirtualKeyModifiers;

namespace Quill;

public sealed partial class MainWindow : Window
{
    // Async library load, phase 2 (#roadmap): the window is built around this
    // instance BEFORE library.json has been parsed, and the loaded state is
    // adopted INTO it (LibraryStore.AdoptInPlace) so no handler has to re-bind.
    // Until then it only carries the cheap startup hints from settings.json.
    private readonly Library _library = new();
    // false until a real, successfully loaded library has been adopted. Every
    // path that can write checks it, so a failed load can never reach the file.
    private bool _libraryReady;
    private Notebook? _curNb;
    private Section? _curSec;
    private NotePage? _curPage;
    private TreeViewNode? _selNode;
    private Guid? _activePresetId;
    // The radial tool dial (#radial). Everything about it lives in
    // Controls/ToolWheel.cs; this declaration plus the attach block, the two
    // funnel calls, the visibility gate and the Settings toggle are its whole
    // footprint in this file.
    private ToolWheel? _toolWheel;
    // The section 2 "Bar" palette - the OTHER tool surface. Exactly one of the
    // two is ever on screen; ToolSurfaceService decides which, and each control
    // filters its own visibility on it.
    private PenBar? _penBar;

    /// <summary>The radial dial, exposed for the shared panel-overlap system
    /// (V3 K.6 / K.21) - null until startup wiring has run. The dial is a
    /// PARTICIPANT in that system, not a special case: ask it for
    /// <see cref="ToolWheel.Bounds"/> (empty while it is down) and push it out of
    /// the way with <see cref="ToolWheel.Block"/>, which stacks named vetoes so
    /// two panels can hold it down at once without either clearing the other.
    /// Nothing here should call SetVisible for an overlap - that is the host's
    /// own request and a panel overwriting it is how V3 K.1 regressed.</summary>
    public ToolWheel? Dial => _toolWheel;

    // Top-bar element keys the dial currently owns: a tool that lives in the
    // dial is removed from the bar rather than offered twice (V3 A.9).
    private HashSet<string> _dialTools = new(StringComparer.Ordinal);
    // The two floating bars (Controls/ChromeBars.cs) and the keys THEY own, on
    // the same rule: zoom, export and page settings live on the bars while the
    // bars are up, so the top bar stops offering them (V3 I).
    private ChromeBars? _chromeBars;
    private HashSet<string> _barTools = new(StringComparer.Ordinal);
    // 15.3: the hover-revealed window controls, which only exist in fullscreen.
    private FullscreenChrome? _fsChrome;
    // 16.2 / 16.9: the one selection presentation - floating bar, corner circles,
    // full-canvas guides, Rotate/Scale/Filter row - over whatever SelectionState
    // reports. It reads that state itself, so nothing here has to tell it what
    // is selected; this reference exists only so the window can own its lifetime
    // alongside the other two chromes.
    private SelectionChrome? _selChrome;
    // 17.9 / 17.10. The one screen-bottom surface, and the two pages this window
    // owns on it - the mouse tool's menu and the colour picker's. The mode bar's
    // page belongs to the selection presentation and is published from there.
    private BottomMenu? _bottomMenu;
    private readonly StackPanel _toolMenuItems = BottomMenu.Items();
    private readonly StackPanel _pickerMenuItems = BottomMenu.Items();
    private readonly StackPanel _rotateMenuItems = BottomMenu.Items();
    private Border? _toolMenuPlate, _pickerMenuPlate, _rotateMenuPlate;
    // Which tool's menu is currently on BottomPage.Tool. Only a CHANGE of tool
    // reopens that page, so backing out of one tool's menu does not swallow the
    // next tool's - and a mere selection change, which re-syncs the surface for
    // its own reasons, does not undo the back press either.
    private ToolType? _bottomMenuTool;
    /// <summary>The angle the rotate menu is currently SHOWING. 17.11a's value
    /// moves on every pointer move, and the cell reports whole degrees, so the
    /// menu is rebuilt when the printed string changes and not before - a
    /// rebuild per pointer event would tear down twenty live elements a
    /// frame.</summary>
    private string? _rotateMenuShown;
    /// <summary>17.9 item 3's second half. On, a colour Filter applies keeps the
    /// alpha it was picked with; off, it lands fully opaque.</summary>
    private bool _filterAlpha = true;
    // Both tool surfaces subscribe to this and are dumb renderers over the same
    // state, so the linear row and the dial can never diverge (§2.2).
    private event Action? ToolUiChanged;
    // Notebooks unlocked for this session (#23).
    private readonly HashSet<Guid> _unlockedNotebooks = new();

    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    // Finding 10 (orchestrator default 1): when the OLDEST unsaved change was made
    // (a Stopwatch timestamp, immune to clock changes), or null when nothing is
    // waiting. ScheduleSave caps the debounce against it; SaveNow clears it.
    private long? _pendingSinceTs;
    private long? _lastChangeTs;
    // Speed round 2, step 2 (F6): true when any non-navigation change is waiting
    // to be saved. Set by every ordinary ScheduleSave() call (never cleared by a
    // navigation-only ScheduleSave); cleared in SaveNow only after LibraryStore.Save.
    private bool _hasContentChange;
    private SessionEndHook? _sessionEnd;
    private readonly TextFlushNoticePolicy _textFlushNotice = new();
    private readonly StatusLineQueue _statusQueue = new();
    private volatile bool _closingOrSessionEnd;
    private volatile bool _sessionEnding;
    private bool _leaveOrCloseDialogOpen;
    private bool _allowCloseWithoutPrompt;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _zoomTimer = new() { Interval = TimeSpan.FromSeconds(1.2) };
    private Button? _eraserChip;
    private int _lastZoomPctNum = 100;
    private bool _calcReady;
    private long _progValue;
    private bool _progHasValue;
    private double _gxMin = -10, _gxMax = 10;
    private readonly Microsoft.Graphics.Canvas.Text.CanvasTextFormat _graphLabelFormat = new() { FontSize = 10 };

    private bool _backdropActive;
    private bool _syncingUi;
    private bool _syncingSize;
    private bool _uiHidden;
    private bool _floatPen;
    // true right after a drag on the minimal-UI cluster/tab, so the Button.Click
    // that a WinUI manipulation gesture leaves behind on release doesn't also fire.
    private bool _minimalButtonsDragged;
    // true while the minimal-UI cluster is tucked away as a small edge tab.
    private bool _minimalDocked;
    private bool _minimalDockedLeft;
    private bool _minimalDockedTop = true;
    // true only when the hide-all button is what entered full screen, so restore
    // won't pull the user out of a full screen they set up themselves.
    private bool _hideEnteredFullscreen;
    // Gallery / start-screen state: which notebook is being browsed (null = the
    // notebook grid) and whether the gallery is acting as the startup picker (#31).
    private Notebook? _galleryNb;
    private bool _galleryLauncher;
    private readonly Quill.Services.AudioRecorder _audioRecorder = new Quill.Services.AudioRecorder();
    private TakeMachine _rec = null!;   // round 8: the ONE owner of a take's state (created in the constructor, CreateTakeMachine)
    private readonly Quill.Services.DictationService _dictation = new();
    private readonly Quill.Services.AudioPlayer _audioPlayer = new Quill.Services.AudioPlayer();
    private bool _updatingAudioSlider = false;

    private static readonly string[] QuickColors =
        { "#141413", "#FAF9F5", "#D97757", "#D32F2F", "#FBC02D", "#788C5D", "#6A9BCC", "#7B1FA2" };

    private static readonly string[] Fonts =
    {
        "Lora", "Poppins", "Segoe UI", "Segoe Print", "Segoe Script", "Ink Free",
        "Calibri", "Cambria", "Cambria Math", "Georgia", "Times New Roman", "Garamond",
        "Arial", "Verdana", "Tahoma", "Trebuchet MS", "Comic Sans MS",
        "Consolas", "Cascadia Code", "Cascadia Mono", "Courier New", "JetBrains Mono",
        "Space Mono", "Google Sans Mono", "Maple Mono", "Maple Mono NF CN", "Amsterdam Handwriting"
    };

    private static readonly string[] FontSizes =
        { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "32", "40", "48", "64", "72" };

    private static readonly string[] MathSymbols =
    {
        "×","÷","±","∓","≤","≥","≠","≈","≡","∝","∞","√","∛","∑","∏","∫","∬","∮","∂","∇",
        "Δ","π","θ","α","β","γ","δ","ε","ζ","η","λ","μ","ν","ξ","ρ","σ","τ","φ","χ","ψ",
        "ω","Γ","Θ","Λ","Ξ","Π","Σ","Φ","Ψ","Ω","∈","∉","⊂","⊆","⊄","∪","∩","∅","∧","∨",
        "¬","⊕","⊗","⇒","⇐","⇔","→","←","↔","↦","∀","∃","∄","∴","∵","ℝ","ℕ","ℤ","ℚ","ℂ",
        "°","′","″","‰","⋅","∘","ℏ","ℓ","Å","µ"
    };

    public MainWindow()
    {
        InitializeComponent();
        Title = "Quill";
        // round 10 (59.68): the clipboard probe opens the clipboard with THIS window, never NULL
        try { _clipboardOwner = WinRT.Interop.WindowNative.GetWindowHandle(this); } catch { }
        try
        {
            var icon = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (System.IO.File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch { /* icon is best-effort */ }

        // real window-level glass on Windows 11 (Mica preferred, acrylic next);
        // Windows 10 silently keeps the opaque surface (#glass-roadmap)
        try
        {
            if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            { SystemBackdrop = new MicaBackdrop(); _backdropActive = true; }
            else if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            { SystemBackdrop = new DesktopAcrylicBackdrop(); _backdropActive = true; }
        }
        catch { }

        // The library is still parsing on a worker thread. settings.json carries
        // a mirror of its theme, accent and window placement, so the window can
        // open in the right skin at the right size instead of snapping when the
        // real library lands; FinishStartup does everything else (#roadmap).
        ApplyStartupHints();

        BuildFontItems();
        SizeCombo.ItemsSource = FontSizes;
        SymbolGrid.ItemsSource = MathSymbols;
        BuildStyleItems();
        CalcModeBox.ItemsSource = new[] { "Standard", "Scientific", "Graphing", "Programmer", "Converter" };
        ProgBase.ItemsSource = new[] { "HEX", "DEC", "OCT", "BIN" };
        ConvCat.ItemsSource = ConvCategories;
        CalcModeBox.SelectedIndex = 1;
        ProgBase.SelectedIndex = 1;
        ConvCat.SelectedIndex = 0;
        _calcReady = true;
        ApplyCalcMode();
        BuildCalcButtons();
        FillConvUnits();
        // calc history and variables live in the library — restored in FinishStartup

        Surface.TitleClicked += async () => await RenamePageFromTitleAsync();
        Surface.DateClicked += async () => await EditPageDateAsync();

        // notebooks panel: resize grip (the saved size is restored in FinishStartup)
        NbGrip.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        NbGrip.ManipulationDelta += (_, e) =>
        {
            double w = double.IsNaN(NotebookPanel.Width) ? NotebookPanel.ActualWidth : NotebookPanel.Width;
            double h = double.IsNaN(NotebookPanel.Height) ? NotebookPanel.ActualHeight : NotebookPanel.Height;
            NotebookPanel.Width = Math.Clamp(w + e.Delta.Translation.X, 220, 560);
            NotebookPanel.Height = Math.Clamp(h + e.Delta.Translation.Y, 240, 940);
        };
        NbGrip.ManipulationCompleted += (_, _) =>
        {
            // Height is NaN (auto) until a drag has set it, so a tap on the grip
            // used to store NaN here - which the serialiser refuses, silently
            // stopping every save. Fall back to the measured size, and store
            // nothing that is not finite.
            double w = double.IsFinite(NotebookPanel.Width) ? NotebookPanel.Width : NotebookPanel.ActualWidth;
            double h = double.IsFinite(NotebookPanel.Height) ? NotebookPanel.Height : NotebookPanel.ActualHeight;
            if (double.IsFinite(w) && w > 0) _library.NotebookPanelW = w;
            if (double.IsFinite(h) && h > 0) _library.NotebookPanelH = h;
            ScheduleSave();
        };

        HookAccessibilitySettings();
        // Equip panels with the comet rim runner (PenRow is the user's focus;
        // TopBar + NotebookPanel are cheap to include). ApplyGlowMode below
        // switches them on only when GlowMode == "Comet".
        AttachCometRim(PenRow);
        AttachCometRim(NotebookPanel);   // floating panels only — never the docked top bar
        AttachMenuMarks();
        // the rims stay idle until FinishStartup reads the saved GlowMode

        // nothing that escapes the canvas row (unclipped text-box overlays) may
        // paint over or steal clicks from the top bar (#3-batch2)
        CanvasArea.SizeChanged += (_, _) =>
        {
            CanvasArea.Clip = new RectangleGeometry { Rect = new Rect(0, 0, CanvasArea.ActualWidth, CanvasArea.ActualHeight) };
        };

        Surface.ContentChanged += ScheduleSave;
        // one-shot blank space (#7-batch2): after the free-space drag commits,
        // hand the pen straight back.
        Surface.ContentChanged += () =>
        {
            if (_blankSpaceOnce)
            {
                _blankSpaceOnce = false;
                DispatcherQueue.TryEnqueue(() => SelectTool("Pen"));
            }
        };
        Surface.ActiveTextChanged += box => { UpdateFormatBarVisibility(); SyncSizeComboFromSelection(box); };
        Surface.ContextMenuRequested += ShowCanvasContextMenu;
        Surface.CommentActivated += ShowCommentFlyout;
        // Replay's toggle moved into the History panel with the rest of the
        // history UI, so the end of a replay refreshes that panel rather than
        // unchecking a top-bar button that no longer exists.
        Surface.ReplayEnded += () => _historyWin?.Refresh();
        Surface.UndoManager.Changed += UpdateUndoButtons;
        // The History panel is a live REPORT of this stack, not a snapshot taken
        // when a flyout opened - which is what the top-bar version was. It only
        // costs anything while the panel is up.
        Surface.UndoManager.Changed += () => _historyWin?.Refresh();
        Surface.ViewChanged += OnViewChanged;
        // 14.5: the reference frame is captured once, on the page's first frame,
        // and has to REACH THE FILE. Derived again next session it would be taken
        // from a different view and every vanishing point would have moved.
        Surface.RefFrameCaptured += ScheduleSave;
        // 11.4 items 28/29 and 10.8: the three tools that answer on the page.
        Surface.Sampled += OnToolSampled;
        Surface.RulerDialRequested += ShowRulerAngleEntry;
        Surface.StrokeTapped += stroke => SeekAudioToStroke(stroke);
        // §58.11 R1: a creation refused because its layer draws nothing says so
        // on the status line, with a one-tap action that shows the layer
        // ("Show them" when the message names several, §58.12).
        Surface.CreationRefused += (page, message, keys) =>
            ShowProblem(message, LayerGate.ShowActionFor(keys.Length), () =>
            {
                var shown = Surface.ShowLayers(page, keys);
                if (shown != null) ShowStatus(shown);
            });
        Surface.TextFlushOutcome += (pageId, ok) => NotifyTextFlushOutcome(pageId, ok, allowNotice: true);
        Surface.TextFlushStopped += pageId => NotifyTextFlushStopped(pageId);
        // §59.4 (TODO 8.20): a focused box's own Paste event is the ONE owner of
        // a paste into it - Ctrl+V, Shift+Insert and the box's context menu.
        Surface.TextBoxPasting += OnTextBoxPaste;
        _rec = CreateTakeMachine();
        // round 8: the timer only asks the machine to render; the elapsed time shown is the take's, never a queued tick's (audit, Argon F8)
        _audioRecorder.ElapsedChanged += _ => { DispatcherQueue.TryEnqueue(() => _rec.OnTick()); };
        // when playback finishes, restore the play icon and un-hide the ink (#55)
        _audioPlayer.PlaybackEnded += () => DispatcherQueue.TryEnqueue(() =>
        {
            AudioPlayIcon.Glyph = "";   // back to the play icon
            ResetAudioSlider();
            Surface.AudioPlayheadPosition = null;
            Surface.Refresh();
            AudioTimeText.Text = "0:00";
        });
        _audioPlayer.PositionChanged += pos => { DispatcherQueue.TryEnqueue(() => UpdateAudioPlayerPosition(pos)); };

        // dictation (#26-batch2): finalised speech segments type into the focused
        // text box, or a fresh text box is created at the view centre
        _dictation.TextRecognized += text => DispatcherQueue.TryEnqueue(() =>
        {
            // pressing the mic button steals focus, so also accept the last
            // focused box; a tapped-but-empty Text caret becomes the target
            // instead of a bubble in the middle of the screen (#5-batch4)
            var box = Surface.ActiveTextBox ?? Surface.LastTextBox;
            // §58.11 R1: with no box to type into, this segment would CREATE
            // one on the active layer (the caret's, or a fresh one at the view
            // centre). Asked once here, so a refusal shows one message rather
            // than one from each of the two creation calls below.
            if (box == null && !Surface.CanCreateOnActiveLayer()) return;
            if (box == null && Surface.HasPendingText) box = Surface.MaterializePendingText();
            if (box != null)
            {
                try { box.Document.Selection.TypeText(text + " "); } catch { }
            }
            else
            {
                var centre = Surface.ScreenToWorld(new Point(Surface.ActualWidth / 2, Surface.ActualHeight / 2));
                var (df, ds2) = EffectiveTextDefaults();
                Surface.AddTextElement(centre.X - 160, centre.Y - 20, 360,
                    PlainToRtf(text, df, ds2, ContrastHexForPage()));
            }
        });
        _dictation.Stopped += () => DispatcherQueue.TryEnqueue(() =>
        {
            BtnDictate.IsChecked = false;
            ShowStatus("Dictation stopped.");
        });

        _saveTimer.Tick += (_, _) => OnSaveTimerTick();
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            var next = _statusQueue.OnTimerElapsed(DateTime.UtcNow, _closingOrSessionEnd);
            if (next != null && DisplayQueuedStatusEntry(next)) return;
            // §59.1: the PLATE fades, not just the words - a plate left behind
            // with nothing on it would be an empty grey pill on the page.
            FadeOut(StatusPlate, 220);
            // §58.11: an action belongs to the message it came with and goes
            // with it.
            _statusAction = null;
            StatusAction.Visibility = Visibility.Collapsed;
        };
        // §59.1: a page turn under a message that is still up re-resolves the
        // line against the new page's plate. Marshalled because Changed is
        // raised from whichever thread moved the ground.
        PageTheme.Changed += () => DispatcherQueue.TryEnqueue(PaintStatusLine);
        _zoomTimer.Tick += (_, _) => { _zoomTimer.Stop(); FadeOut(ZoomBorder, 180); };
        // §56: closing releases every live text box, so the last SaveNow's flush
        // is a releasing one (trim on next edit only).
        //
        // Finding 11 (orchestrator default 2): a recording that is still running is
        // stopped and committed to its page BEFORE the save, so the take is in what
        // the save writes. Bounded, and wrapped: it can delay the close by a few
        // seconds but can never stop the save that follows it.
        Closed += (_, _) =>
        {
            SingleInstanceClosingBegins();   // audit finding 9: a second launch now waits for the flush
            _windowClosing = true;
            _closingOrSessionEnd = true;
            _statusQueue.Clear();
            _statusTimer.Stop();
            CaptureWindowPlacement();
            CommitRecordingForShutdown(StopReason.WindowClose, 4000);
            SaveNow(releasing: true, allowNotice: false);
            Surface.FlushPaint();
            LibraryStore.Flush();
            try { LibraryStore.WriteInFlightChanged -= OnLibraryWriteInFlight; _sessionEnd?.Dispose(); } catch { }
            SingleInstanceClosingEnds();     // only now may another Quill claim this library
        };
        // Audit 20.10 round 4b (L3): ask before any save, recording stop or teardown
        // when closing via Alt+F4, taskbar close, system menu or WM_CLOSE.
        try { AppWindow.Closing += OnAppWindowClosing; } catch { }
        // Finding 10 (orchestrator default 1): Windows logoff / shutdown sends
        // WM_QUERYENDSESSION and WM_ENDSESSION and no WM_CLOSE, so Closed above
        // never ran there. The HWND exists once the root has loaded.
        RootGrid.Loaded += (_, _) =>
        {
            if (_sessionEnd != null) return;
            try
            {
                _sessionEnd = new SessionEndHook(WinRT.Interop.WindowNative.GetWindowHandle(this), OnSessionEndMessage);
                LibraryStore.WriteInFlightChanged += OnLibraryWriteInFlight;
                OnLibraryWriteInFlight(LibraryStore.WriteInFlight);
            }
            catch { }
        };

        // pen panel dragging -> dock to an edge
        PenGrip.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        PenGrip.ManipulationStarted += (_, _) => BeginCheapDrag(PenRow);
        PenGrip.ManipulationDelta += (_, e) => JellyDrag(PenRow, e);
        PenGrip.ManipulationCompleted += (_, _) => { EndCheapDrag(PenRow); JellyRelease(PenRow); DockPenRowFromPosition(); };

        // minimal-UI floating buttons: drag the cluster itself; snap to nearest corner,
        // or dock to a side edge as a small pull-out tab (#30, #dock). A manipulation
        // and the inner Button's own Click are separate WinUI gesture pipelines, so
        // dragging over a button still let its Click fire on release; guard it with a
        // flag that's only cleared at the START of the next press (handledEventsToo:
        // true so it still resets even though Button marks PointerPressed handled).
        MinimalButtons.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => _minimalButtonsDragged = false), true);
        MinimalButtons.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        MinimalButtons.ManipulationStarted += (_, _) => { _minimalButtonsDragged = true; BeginCheapDrag(MinimalButtons); };
        MinimalButtons.ManipulationDelta += (_, e) => JellyDrag(MinimalButtons, e);
        MinimalButtons.ManipulationCompleted += (_, _) => { EndCheapDrag(MinimalButtons); SnapMinimalButtons(); };

        MinimalButtonsTab.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        MinimalButtonsTab.ManipulationStarted += (_, _) => BeginCheapDrag(MinimalButtonsTab);
        MinimalButtonsTab.ManipulationDelta += (_, e) => JellyDrag(MinimalButtonsTab, e);
        MinimalButtonsTab.ManipulationCompleted += (_, _) => { EndCheapDrag(MinimalButtonsTab); TryUndockFromDrag(); };

        // calculator window dragging (with liquid jelly physics, #48)
        CalcHeader.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        CalcHeader.ManipulationStarted += (_, _) => BeginCheapDrag(CalcPanel);
        CalcHeader.ManipulationDelta += (_, e) => JellyDrag(CalcPanel, e);
        CalcHeader.ManipulationCompleted += (_, _) => { EndCheapDrag(CalcPanel); JellyRelease(CalcPanel); };

        // AI chat panel dragging
        AiHeader.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        AiHeader.ManipulationStarted += (_, _) => BeginCheapDrag(AiPanel);
        AiHeader.ManipulationDelta += (_, e) => JellyDrag(AiPanel, e);
        AiHeader.ManipulationCompleted += (_, _) => { EndCheapDrag(AiPanel); JellyRelease(AiPanel); };

        // audio recording panel dragging (with liquid jelly physics)
        AudioFloatingPanel.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        AudioFloatingPanel.ManipulationStarted += (_, _) => BeginCheapDrag(AudioFloatingPanel);
        AudioFloatingPanel.ManipulationDelta += (_, e) => JellyDrag(AudioFloatingPanel, e);
        AudioFloatingPanel.ManipulationCompleted += (_, _) => { EndCheapDrag(AudioFloatingPanel); JellyRelease(AudioFloatingPanel); };

        AudioGrip.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        AudioGrip.ManipulationStarted += (_, _) => BeginCheapDrag(AudioFloatingPanel);
        AudioGrip.ManipulationDelta += (_, e) => JellyDrag(AudioFloatingPanel, e);
        AudioGrip.ManipulationCompleted += (_, _) => { EndCheapDrag(AudioFloatingPanel); JellyRelease(AudioFloatingPanel); };

        // hint-driven, so the very first frame is already the right theme and
        // accent; FinishStartup re-applies both from the library it loads.
        ApplyTheme();
        try { ApplyAccent(ColorUtil.Parse(_library.AccentColor), refreshTheme: true); } catch { }

        ConfigureCustomTitleBar();

        // Restore the last window placement BEFORE any fullscreen presenter, so
        // leaving fullscreen/maximise lands on the size the user actually had
        // last session instead of the small first-run default (#14-batch2).
        try
        {
            if (_library.WinW >= 400 && _library.WinH >= 300)
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                    (int)_library.WinX, (int)_library.WinY, (int)_library.WinW, (int)_library.WinH));
            if (_library.WinMaximized && AppWindow.Presenter is OverlappedPresenter op)
                op.Maximize();
        }
        catch { }

        // Startup experience: MAXIMISED + the notebook/section/page picker, with
        // the last-used page already loaded behind it (#31). Maximised, not the
        // fullscreen presenter — 8105f60 chose that and relabelled the toggle to
        // say so; the field is named for what it does as of the StartMaximised
        // rename, so this line and its setting no longer disagree.
        if (_library.StartMaximised) TryStartupMaximise("constructor");
        // §48: this constructor call is the one that does the work. §38 proposed
        // an ordering mechanism - App.OnLaunched runs the whole constructor and
        // calls Activate() only afterwards, so every startup maximise is asserted
        // on a window that has never been shown, and the show that follows carries
        // its own show-command that could reset it. MEASURED, and it does not:
        // with the re-assert below suppressed, and again with the literal
        // pre-8202615 one-liner, the window still came up maximised. Activate()
        // does not undo a maximise asserted before it. Nor does the launcher's
        // show-command: bare CreateProcess, an explicit SW_SHOWNORMAL, a .lnk
        // carrying windowstyle=1 and one carrying windowstyle=3 all maximised.
        //
        // The re-assert stays anyway. It is a one-shot correction that unhooks
        // itself and costs nothing when the constructor attempt held (which, on
        // this machine, is always) - cheap insurance against a launch path this
        // machine cannot produce. What it is NOT is the fix for 5.2, and the
        // comment said it was.
        if (_library.StartMaximised || _library.WinMaximized)
            Activated += OnFirstActivationMaximise;
        UpdateFullscreenIcon();
        // the startup picker needs notebooks, and touch mode needs the saved
        // flag — both happen in FinishStartup (#31, #36)
        RootGrid.Loaded += (_, _) => UpdateScreenMetrics();

        // Stage 1 collaboration (#collab): every 20s, apply ops other devices
        // appended to their oplog files in the (synced) library folder.
        _syncTimer.Interval = TimeSpan.FromSeconds(20);
        _syncTimer.Tick += (_, _) => { RunForeignMerge(); ReportStorageProblems(); };
        // keep the real monitor width current so a NEW text box caps at half the
        // physical screen; existing boxes snapshot their own cap at creation and
        // are left untouched by a later resize (#15)
        this.SizeChanged += (_, _) => UpdateScreenMetrics();

        // liquid pop for every flyout pane — history, search, page settings… (#50)
        // HistoryFlyout and MouseModeBtn.Flyout are gone: history is a floating
        // panel now and mouse modes are circles in Settings > Interaction.
        foreach (var fb in new FlyoutBase?[]
                 { SearchBtn.Flyout, PageSettingsBtn.Flyout, ZoomBtn.Flyout })
        {
            if (fb is Flyout fl)
                fl.Opened += (_, _) => { if (fl.Content is FrameworkElement root) PopIn(root, 0.9, 280); };
        }
        // 17.3: the custom-colour button offers APPLY or EDIT depending on where
        // the page stands, and the page can move while the flyout is shut. Asked
        // as it opens, so it can never be showing last time's answer.
        if (PageSettingsBtn.Flyout is Flyout pageFly)
            pageFly.Opening += (_, _) => SyncBgCustomButton();

        // The veil is opaque, so pointer input cannot reach the half-built UI,
        // and no accelerators exist yet (ApplyKeyPreset runs in FinishStartup) —
        // but Tab can still walk into the toolbars underneath. Refuse focus
        // outright until the library has landed.
        // The veil's own buttons are the one exception: the error state has to
        // stay reachable from the keyboard.
        RootGrid.GettingFocus += (_, e) =>
        {
            if (_libraryReady || _loadDialogOpen || e.NewFocusedElement == null) return;
            var f = e.NewFocusedElement;
            if (ReferenceEquals(f, LoadRetryBtn) || ReferenceEquals(f, LoadFolderBtn) ||
                ReferenceEquals(f, LoadQuitBtn) || ReferenceEquals(f, LoadChooseBtn) ||
                ReferenceEquals(f, LoadAdoptBtn) || ReferenceEquals(f, LoadKeepBtn)) return;
            e.TryCancel();
        };

        // The window is ready to show. Everything that needs the library runs as
        // a continuation of the load App.OnLaunched started (#roadmap).
        _ = BeginLibraryLoadAsync();
    }

    // =======================================================================
    // Async library load, phase 2 (#roadmap)
    // =======================================================================

    // Cheap synchronous skin: settings.json mirrors the handful of library
    // fields that decide what the first frame looks like, so the window never
    // opens light-then-dark or small-then-restored.
    private void ApplyStartupHints()
    {
        var h = LibraryStore.Settings.Ui ?? new LibraryStore.UiHints();
        _library.Theme = h.Theme;
        _library.OledBlack = h.OledBlack;
        _library.AccentColor = h.Accent;
        _library.WinX = h.WinX;
        _library.WinY = h.WinY;
        _library.WinW = h.WinW;
        _library.WinH = h.WinH;
        _library.WinMaximized = h.WinMaximized;
        _library.StartMaximised = h.StartMaximised;
    }

    /// <summary>§38: the startup maximise, and the only place that says out
    /// loud when it does not happen.
    ///
    /// <para>What this replaced was a bare <c>if (AppWindow.Presenter is
    /// OverlappedPresenter sop)</c> with an empty <c>catch</c> behind it, so
    /// BOTH of its failure modes - a presenter of some other kind, and a
    /// throwing Maximize - were invisible. That is what kept item 5.2
    /// unexplained: a setting that is true in both stored copies and a call
    /// that silently no-ops read identically from outside the process.</para>
    ///
    /// <para>It still cannot THROW - a window that opens the wrong size is not
    /// worth failing a launch over - but it can no longer fail in silence.</para>
    /// </summary>
    private void TryStartupMaximise(string when)
    {
        try
        {
            var presenter = AppWindow.Presenter;
            if (presenter is OverlappedPresenter op) { op.Maximize(); return; }
            LogStartupMaximiseMiss($"{when}: presenter is {presenter.GetType().Name} " +
                                   $"(kind {presenter.Kind}), not OverlappedPresenter");
        }
        catch (Exception ex)
        {
            LogStartupMaximiseMiss($"{when}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>§38: hooked only when the window is SUPPOSED to open
    /// maximised, and unhooked on the first fire - this is a startup
    /// correction, not a policy that fights the user every time the window
    /// takes focus.</summary>
    private void OnFirstActivationMaximise(object sender, WindowActivatedEventArgs e)
    {
        Activated -= OnFirstActivationMaximise;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized })
            return;   // the constructor's attempt held; nothing to correct
        TryStartupMaximise("first activation");
        UpdateFullscreenIcon();
    }

    private void LogStartupMaximiseMiss(string detail)
    {
        try
        {
            System.IO.File.AppendAllText(System.IO.Path.Combine(LibraryStore.Dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] startup maximise did not apply, {detail}" +
                Environment.NewLine);
        }
        catch { }
    }

    private async Task BeginLibraryLoadAsync()
    {
        Library loaded;
        try { loaded = await LibraryStore.LoadAsync(); }
        catch (Exception ex) { ShowLibraryError(ex.Message, LibraryStore.LoadIssueKind.Other); return; }

        // A library that exists but will not parse must NOT become an empty one:
        // the save gate stays shut and the veil turns into an error state, so no
        // autosave, page switch or close handler can write over the real file.
        if (LibraryStore.LoadFailed)
        {
            ShowLibraryError(LibraryStore.LoadError ?? "The library file could not be read.", LibraryStore.LoadIssue);
            return;
        }

        LibraryStore.AdoptInPlace(_library, loaded);
        // library.json carries the settings block of whichever instance wrote it
        // last, which may be a stale snapshot that reverts a setting changed
        // elsewhere. settings.json is rewritten the moment a setting changes, so
        // it is the fresher of the two and wins for settings (#settings-persistence).
        LibraryStore.ApplySettings(_library);
        // round 11 (59.72, the owner's ruling of 2026-10-20): the ONE-TIME sweep of the empty text boxes the old
        // bug left behind runs here, once per library, BEFORE the op-log shadow is primed: the removals are this
        // PC's own housekeeping (each PC sweeps its copy when it first opens it), not edits announced to the
        // owner's other PCs as deletes. Nothing else ever removes an empty box.
        bool swept = RunEmptyBoxSweep();
        SyncLog.Initialize(_library);   // op-log shadow: only post-launch edits log (#collab)
        LibraryStore.EnableSaving();    // the single point where writing becomes legal
        if (swept) LibraryStore.Save(_library);   // the record that the sweep is done must reach the disk
        FinishStartup();

        if (SingleInstance.TakeStartupWarning() is { } siWarning)
            LibraryStore.LogNote(siWarning);

        // Data-safety wave A: say so when a recording was re-attached (finding 11)
        // or a backup was opened (finding 17). The status line is the quick word;
        // the dialog is the one that cannot be missed.
        try
        {
            var rec = LibraryStore.RecoveredTakes;
            if (rec != null)
            {
                foreach (var u in rec.Unattached)
                    LibraryStore.LogNote($"audio: {System.IO.Path.GetFileName(u.FilePath)} is newer than the recording page \"{u.PageName}\" already has; left unattached, not deleted");
                foreach (var r in rec.Repointed)
                    LibraryStore.LogNote($"audio: page \"{r.PageName}\" named a recording whose path no longer exists; re-pointed at the same file name in this library's audio folder ({r.FilePath}), start tick kept");
                foreach (var l in rec.LeftAlone)
                    LibraryStore.LogNote($"audio: page \"{l.PageName}\" names {l.AudioFile}, which is not on disk ({l.Reason}); left exactly as it is");
                // what REALLY happened: "Recovered" for a take attached to a page that
                // had none, "Re-linked" for a path that moved with the folder
                // round 3: whether to show it is AudioTakeAdoption.Announce (driven by the harness), not an inline test
                AudioTakeAdoption.Announce(rec, said => ShowProblem(said));
            }
            _ = ShowLoadNoticesAsync(LibraryStore.LoadNotice);
        }
        catch { }
    }

    /// <summary>The dialogs of a launch, one after the other (two ContentDialogs cannot be open at once): the backup notice, if a
    /// backup was opened (finding 17), then, <b>round 4 (OWNER RULINGS 2026-10-29)</b>, the notice for a recording that was kept off a
    /// page, which is said ONCE, at the next launch only (<see cref="KeptOffNotice.AnnounceAsync"/> marks it said in the library and
    /// schedules the save). <b>ORCHESTRATOR DEFAULT</b> (the owner may overrule it): it is a dialog the user dismisses, the way the
    /// backup notice is, because it is said only once and a status line fades after about three seconds. <b>OWNER RULING 2026-11-04
    /// (round 5):</b> it counts as said ONLY once the dialog has actually appeared. If it cannot open (another ContentDialog is
    /// open: About, Insert Table, a rename), Quill tries again every second and shows it as soon as that dialog closes, in this
    /// session; if the window closes first the take stays unsaid and the next launch shows it. <b>OWNER ANSWERS 2026-11-08 (round
    /// 6):</b> "said" means DISMISSED (closing Quill while the notice is up leaves it unsaid, shown again at the next launch), and the
    /// notice lists only the takes recorded before this launch: a take kept off later in the session is told at the NEXT launch only.</summary>
    private async Task ShowLoadNoticesAsync(string? backupNotice)
    {
        try
        {
            // round 6 (OWNER ANSWER 2026-11-08): the takes of THIS launch, taken before the first await, so nothing recorded later joins it
            var atLaunch = KeptOffNotice.TakesAtLaunch(_library);
            if (backupNotice != null) await ShowLoadNoticeAsync(backupNotice);
            await Task.Delay(900);   // let the startup veil finish fading
            await KeptOffNotice.AnnounceAsync(_library, System.IO.Path.Combine(LibraryStore.Dir, "audio"),
                text => TryShowNoticeDialogAsync(KeptOffNotice.Title, text), () => { ScheduleSave(); SaveNow(); }, WaitBeforeNoticeRetryAsync, atLaunch,
                () => LibraryStore.Trash.Items.ToList());
        }
        catch { }
    }

    /// <summary>True when the window is closing; the kept-off notice then stops trying and stays unsaid for the next launch.</summary>
    private bool _windowClosing;

    /// <summary>The wait between two tries of the kept-off notice: a second, then true while the window lives.</summary>
    private async Task<bool> WaitBeforeNoticeRetryAsync()
    {
        if (_windowClosing) return false;
        await Task.Delay(1000);
        return !_windowClosing;
    }

    /// <summary>Finding 17: the user is told, in words, whenever a backup was
    /// opened instead of the file they expected. A dialog rather than the status
    /// line, which fades after three seconds.</summary>
    private async Task ShowLoadNoticeAsync(string notice) => await ShowNoticeDialogAsync("Quill opened a backup copy", notice);

    /// <summary>A notice the user dismisses; never throws (the status line carries the first line if the dialog cannot open). Used by
    /// the backup notice; the kept-off notice does NOT fall back to the status line (a fading line is not "said"), it retries.</summary>
    private async Task ShowNoticeDialogAsync(string title, string notice)
    {
        await Task.Delay(900);   // let the startup veil finish fading
        if (!await TryShowNoticeDialogAsync(title, notice)) { try { ShowProblem(notice.Split('\n')[0]); } catch { } }
    }

    /// <summary>Opens the notice dialog and returns true once it has appeared and been dismissed; false (never an exception) when it
    /// could not open, for instance because another ContentDialog is open. Round 5: the caller decides what "could not open" means.
    /// <b>Round 7 (review minor m2):</b> a dialog that ShowAsync ended because the WINDOW CLOSED was not dismissed by the user: it returns
    /// false then (<c>_windowClosing</c>, set first thing in the Closed handler), so the notice is not marked said and is shown again at
    /// the next launch.</summary>
    private async Task<bool> TryShowNoticeDialogAsync(string title, string notice)
    {
        try
        {
            var dlg = new ContentDialog
            {
                Title = title,
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
                },
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = RootGrid.XamlRoot,
            };
            await dlg.ShowAsync();
            return !_windowClosing;
        }
        catch { return false; }
    }

    /// <summary>ROUND 11 (59.72): runs <see cref="LeftoverBoxes.SweepOnce"/> over the library just loaded,
    /// logging each removal to <c>removed-empty-boxes.log</c> beside the library (not crash.log: it is not a
    /// fault). True when the sweep ran and the library changed (it must be saved). A failure never stops the
    /// library from opening: the record stays unset and the next open tries again.</summary>
    private bool RunEmptyBoxSweep()
    {
        try
        {
            var r = LeftoverBoxes.SweepOnce(_library, DateTime.Now,
                lines => System.IO.File.AppendAllLines(System.IO.Path.Combine(LibraryStore.Dir, "removed-empty-boxes.log"), lines));
            return r.Ran;
        }
        catch { return false; }
    }

    // The half of the constructor that needs a real library.
    private void FinishStartup()
    {
        // age out old trash entries (30-day retention); the service refuses to
        // run this until a real library load has succeeded
        try { LibraryStore.AutoPurgeExpired(); } catch { }
        _libraryReady = true;

        Loc.SetLanguage(_library.Language);   // before anything captures a string (#C7)

        // One-time: switch the docked dial on for libraries saved before it
        // existed (they carry an explicit false that beats the model default).
        if (!_library.RadialDialMigrated)
        {
            _library.RadialDialMigrated = true;
            _library.RadialToolDial = true;
            ScheduleSave();
        }
        SeedPens();
        Surface.PendingFontFamily = _library.DefaultFont;
        Surface.PendingFontSize = (float)_library.DefaultFontSize;
        // 25.5: the colour NEW text boxes are created in, remembered across
        // launches beside the font and the size. Null - a library written before
        // 25, or a user who has never picked one - leaves every new box following
        // the page's ink exactly as before.
        Surface.PendingTextColor = _library.DefaultTextColor;
        Surface.TextColourChosen -= OnTextColourChosen;
        Surface.TextColourChosen += OnTextColourChosen;
        RefreshCalcHistory();   // history persists with the library (#47)
        RestoreCalcVars();      // user variables persist too (#A7)

        NotebookPanel.Width = Math.Clamp(_library.NotebookPanelW, 220, 560);
        if (_library.NotebookPanelH > 0)
            NotebookPanel.Height = Math.Clamp(_library.NotebookPanelH, 240, 940);

        ApplyGlowMode();
        ApplyKeyPreset();   // installs the saved shortcut layout and its F1 sheet (C5)

        // restore the last-selected eraser mode (#13-batch2)
        Surface.EraserMode = _library.LastEraserMode == "Point" ? EraserMode.Point : EraserMode.Object;
        Surface.EraserStyle = _library.LastEraserStyle;
        Surface.EraserSize = _library.EraserSize;
        // the eyedropper shortcut samples wherever the pointer last was
        Surface.PointerMoved += (_, pe) => _lastCanvasPt = pe.GetCurrentPoint(Surface).Position;
        ConfigureColorPicker();
        // the legacy combined pen-repair switch migrates to the split toggles (#6-batch4)
        if (_library.PenRepair) { _library.PenRepairDots = true; _library.PenRepairBridge = true; _library.PenRepair = false; }
        Surface.PenRepairDots = _library.PenRepairDots;
        Surface.ShapeRecognition = _library.ShapeRecognition;
        Surface.PenRepairBridge = _library.PenRepairBridge;
        Surface.MotionBlur = _library.MotionBlur;
        Surface.PenQuality = _library.PenQuality ?? "Normal";
        Surface.ShowCommentsAlways = _library.ShowCommentPins;
        // §3.3 / K.14: HandDrawMode had exactly one writer - TouchDraw_Click -
        // and ChromeBars lifts TouchDrawToggle off the top bar, so on a fresh
        // start nothing ever set it and the mouse could not mark the page.
        // Settings meanwhile built its Finger Action row from the PERSISTED
        // FingerAction and drew "Use Active Tool" as selected, so the app
        // contradicted itself: the intent was written on every change and
        // applied on no load. Apply it here. The toggle and the surface are set
        // together so _h.TouchDraw() (the "Touch draw" row) and the Finger
        // Action strip agree from the first frame. Assigned directly rather
        // than through TouchDraw_Click because that path also raises a status
        // toast, which does not belong in a restore.
        bool handDrawOnLoad = (_library.FingerAction ?? "UseActiveTool") == "UseActiveTool";
        TouchDrawToggle.IsChecked = handDrawOnLoad;
        Surface.HandDrawMode = handDrawOnLoad;
        // the font list used to say "Amsterdam"; the installed family is
        // "Amsterdam Handwriting" — migrate saved settings (#9-batch2)
        if (_library.DefaultFont == "Amsterdam") _library.DefaultFont = "Amsterdam Handwriting";
        // configurable autosave debounce
        _saveTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_library.AutosaveSeconds, 0.5, 10));

        // the hints were only a mirror; re-apply from the library itself so a
        // stale settings.json cannot leave the window in the wrong skin
        ApplyTheme();
        try { ApplyAccent(ColorUtil.Parse(_library.AccentColor), refreshTheme: true); } catch { }
        ApplyLiquidness(_library.Liquidness);
        ApplyPenDock();
        BuildTree();
        SyncPenStrip(force: true);
        Icons.BindTopBar(IconToolPen, IconToolText, IconToolSelect, IconToolSpace, IconUndo, IconRedo);
        // §11.6 item 40: the panel type scale is a library setting, and the
        // floating windows have no host delegate of their own to read it with.
        PanelFonts.Source = () => _library;
        // The Brushes item in the app menu takes the app's own pen mark rather
        // than a Segoe glyph, like everything else Icons owns.
        try { BrushesMenuIcon.Data = Icons.Geo(Icons.Pen); } catch { }
        // The two entries the app menu gained when history and recording came off
        // the top bar (11.4 item 26, 11.5 item 34). Both marks are authored vector
        // geometry from Icons - PathIcon FILLS its Data and cannot stroke, and both
        // of these are filled outlines, so they survive it.
        try { HistoryMenuIcon.Data = Icons.Geo(Icons.History); } catch { }
        try { RecordMenuIcon.Data = Icons.Geo(Icons.Record); } catch { }
        // Dictation's mark on the writing bar, from the same source as the dial's
        // Dictate command so the two can never drift.
        try { IconDictate.Data = Icons.Geo(Icons.Microphone); } catch { }
        // Which tool palette is on screen. Configured BEFORE either surface is
        // attached, so the first Apply() on each already knows the answer and
        // neither one flashes up before being told it is not the current one.
        ToolSurfaceService.Configure(
            () => _library.ToolSurface,
            v => { _library.ToolSurface = v; ScheduleSave(); });
        // 17.17: and WHICH pen row "Bar" means. The stored field is the inverse -
        // ConceptsBarPalette is what shipped libraries already carry - and this
        // is the only place in the app that knows that, so nothing downstream has
        // to remember which way round it reads.
        ToolSurfaceService.ConfigureBarStyle(
            () => !_library.ConceptsBarPalette,
            v => { _library.ConceptsBarPalette = !v; ScheduleSave(); });
        // Both Concepts surfaces watch the service themselves; the legacy row
        // cannot, so the window recomputes all three from one place.
        // 16.8 item 4, "the switch is live": the top bar's undo/redo pair now
        // depends on the surface too, and a setting that needed a relaunch to
        // take effect would read as a bug. ApplyToolbarVisibility is idempotent
        // and cheap, so it simply runs on the same signal.
        ToolSurfaceService.Changed += _ => { SyncPenStrip(); ApplyPenRowVisibility(); ApplyToolbarVisibility(); };
        _toolWheel = ToolWheel.Attach(CanvasArea, Surface, new ToolWheel.Host
        {
            Library = () => _library,
            ActivePreset = () => _activePresetId,
            ToolTag = () => _toolTag,
            ApplyPreset = ApplyPreset,
            SelectTool = SelectTool,
            ChipData = PenChipData,
            TwoTone = (b, c, col) => BuildTwoToneChip(b, c, col, out _, out _, out _),
            SetMouseMode = t => SetMouseMode(Enum.Parse<MouseMode>(t)),
            ReduceMotion = () => _reduceMotion,
            Save = ScheduleSave,
            SyncPenStrip = () => SyncPenStrip(),
        });
        ToolUiChanged += _toolWheel.Refresh;
        // Point the dial's colour disc at the system COPIC picker (the seam the
        // radial + colour branches were built to meet at). V3 K.2: opened from
        // the disc, the ring is CENTRED ON THE DIAL, so the point is a mount
        // point here and not the usual hint.
        // Reference section 9.3: the wheel opens on the dial's COLOUR DOT and the
        // dial does not move. The last argument is how much of the wheel's hole
        // the dial itself fills, so the wheel can hold its hub chrome outside it.
        _toolWheel.ColourPickerHook =
            (pt, current, changed, closed, clearance) =>
                ColorPickerService.Open(pt, current, changed, closed,
                                        centreOnPoint: true, hubClearance: clearance,
                                        scale: _toolWheel.UserScale);
        // V3 K.1 and K.6. The dial belongs over a PAGE: never over the notebook
        // gallery, and never underneath the floating Notebooks window it shares
        // the top-left dock with. ApplyPenRowVisibility recomputes the dial from
        // the SETTING alone and runs from a dozen places, so gating it there
        // could only ever be undone by the next caller - the dial now refuses
        // the request itself. Bounds stays queryable so the shared panel-overlap
        // system can take over the general case without this being re-litigated.
        _toolWheel.IsBlocked = () =>
            GalleryPanel.Visibility == Visibility.Visible ||
            NotebookPanel.Visibility == Visibility.Visible;
        // Those two are toggled through a dozen FadeIn/FadeOut sites, so the
        // dial watches the property rather than trusting every one of them.
        foreach (var veto in new FrameworkElement[] { GalleryPanel, NotebookPanel })
            veto.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => _toolWheel?.Apply());
        _toolWheel.SlotsChanged += t => { _dialTools = new HashSet<string>(t, StringComparer.Ordinal); ApplyToolbarVisibility(); };
        // Reference 11.22 item 4: right-clicking a sector - and tapping a + cell -
        // opens the Brushes library AIMED AT THAT SLOT. The dial's own flyout is
        // untouched behind it (press-and-hold, and the library's "More...").
        _toolWheel.BrushPickerHook = BrushPickerForSlot;

        // ---- the section 2 pen bar, the dial's alternative -----------------
        _penBar = PenBar.Attach(CanvasArea, Surface, new PenBar.Host
        {
            Library = () => _library,
            ActivePreset = () => _activePresetId,
            ToolTag = () => _toolTag,
            ApplyPreset = ApplyPreset,
            SelectTool = SelectTool,
            ReduceMotion = () => _reduceMotion,
            Save = ScheduleSave,
        });
        ToolUiChanged += _penBar.Refresh;
        // V3 K.9: with the dial off, the ring is centred in the VIEWPORT rather
        // than on the bar. The bar is docked against an edge, and a ring mounted
        // on an edge-docked control is three quarters off screen - the dial can
        // step into the middle to host it (section 1.8) because it is one round
        // object, but a full-height bar cannot.
        _penBar.ColourPickerHook =
            (pt, current, changed, closed) => ColorPickerService.Open(pt, current, changed, closed);
        // K.1 and K.6 apply to BOTH surfaces: a veto that only covered the dial
        // would simply move the defect to the other palette.
        _penBar.IsBlocked = () =>
            GalleryPanel.Visibility == Visibility.Visible ||
            NotebookPanel.Visibility == Visibility.Visible;
        foreach (var veto in new FrameworkElement[] { GalleryPanel, NotebookPanel })
            veto.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => _penBar?.Apply());
        _penBar.OwnedKeysChanged += t => { _dialTools = new HashSet<string>(t, StringComparer.Ordinal); ApplyToolbarVisibility(); };
        // 11.22 item 4 on the other surface. The bar is a LIST, so its slot is
        // the preset itself and a chosen brush retypes that pen in place.
        _penBar.BrushPickerHook = BrushPickerForPen;
        // The rest of the top bar's marking commands become assignable slots.
        // What moved and what deliberately did not is argued in DialCommands.cs.
        // Wrapped: startup is the ONE place an exception costs the whole app -
        // it would leave the loading veil up forever, which reads as a hang.
        try { AttachChrome(); } catch (Exception ex) { LogStartupFault("chrome", ex); }
        OpenStartupPage();
        SelectTool("Pen");
        ApplyToolbarVisibility();
        if (_library.Pens.Count > 0) ApplyPreset(_library.Pens[0]);
        UpdateUndoButtons();

        // touch mode needs the visual tree; the load can land either side of it (#36)
        if (_library.TouchMode)
        {
            if (RootGrid.IsLoaded) ApplyTouchMode(true);
            else RootGrid.Loaded += (_, _) => ApplyTouchMode(true);
        }
        UpdateScreenMetrics();

        _syncTimer.Start();
        _uiReady = true;

        // the legacy import ran while the save gate was shut; persist it now
        if (LibraryStore.PendingImportSave) ScheduleSave();
        if (_library.StartOnGallery) ShowGallery(launcher: true);

        HideVeil();
        ShowStatus("Right-click a pen to edit its type, colour, size and pressure response. F11 toggles full screen.");
    }

    /// <summary>The dial's donated commands and the two floating bars
    /// (UI-SPEC-V3 I). Split out of FinishStartup so a fault in the chrome
    /// cannot strand the loading veil over a perfectly good library.</summary>
    private void AttachChrome()
    {
        if (_toolWheel == null) return;
        _toolWheel.ExtraCommands = DialCommands.Build(new DialCommands.Host
        {
            OpenComments = () => _chromeBars?.ToggleComments(),
            CommentsActive = () => _chromeBars?.CommentsOpen == true || Surface.CommentMode,
            ShapeMenu = () => ShapeBtn.Flyout,
            // 11.5 item 34: the dial's History cell opens the RIGHT-DOCKED
            // floating panel, because the flyout it used to borrow from the top
            // bar no longer exists. One command, one surface.
            OpenHistory = OpenHistoryWindow,
            HistoryActive = () => _historyWin?.IsOpen == true,
            // Reference 9.7: dictation and recording become selectable tools.
            // Both drive the EXISTING toggle buttons and their existing handlers
            // rather than a second copy of the logic, so the dial, the pen bar
            // and the Voice dropdown can never disagree about what is running.
            ToggleDictation = () =>
            {
                BtnDictate.IsChecked = !(BtnDictate.IsChecked == true);
                Dictate_Click(this, new RoutedEventArgs());
            },
            DictationActive = () => BtnDictate.IsChecked == true,
            ToggleRecording = () =>
            {
                // Recording needs its panel up to be operable at all, so the dial's
                // cell brings it up with the same call the Quill dropdown makes
                // rather than starting a recording behind a hidden panel.
                if (!RecordMenuItem.IsChecked)
                {
                    RecordMenuItem.IsChecked = true;
                    RecordMenu_Toggle(this, new RoutedEventArgs());
                }
                AudioRecord_Click(this, new RoutedEventArgs());
            },
            RecordingActive = () => _rec.View.ButtonOn,
        });
        // One list, both surfaces (9.7).
        if (_penBar != null) _penBar.ExtraCommands = _toolWheel.ExtraCommands;
        // The two floating bars. They share PageOps with the settings window, so
        // the page-editing delegates exist exactly once (Controls/ChromeBars.cs).
        _chromeBars = ChromeBars.Attach(CanvasArea, new ChromeBars.Host
        {
            PageOps = () => PageOps,
            Surface = () => Surface,
            Notebook = () => _curNb,
            Section = () => _curSec,
            Wheel = _toolWheel,
            Bar = _penBar,
            OpenGallery = () => OpenGallery_Click(this, new RoutedEventArgs()),
            AppMenu = BuildAppMenu,
            PagePath = () => CrumbText.Text,
            ToggleFullscreen = () => Fullscreen_Click(this, new RoutedEventArgs()),
            RenamePage = () => _ = RenamePageFromTitleAsync(),
            OpenSettings = OpenSettingsWindow,
            // Section 5's `?`. The same toggle F1 and the app menu already call,
            // so Help is one surface with three doors rather than three surfaces.
            ToggleHelp = ToggleShortcutsPanel,
            ImportPdf = () => ImportPdf_Click(this, new RoutedEventArgs()),
            PasteImage = PasteImageFromCommand,
            PickOpen = PickOpenFileAsync,
            PickSave = (ext, name) => PickSaveFileAsync(ext, name),
            RightDockWidth = () => _settingsWin?.OccupiedRightWidth ?? 0,
            PerspectiveVps = () => Math.Max(0, PerspectiveCombo.SelectedIndex),
            SetPerspective = v => PerspectiveCombo.SelectedIndex = v,
            AiMenu = () => BtnAi.Flyout,
            // §58.12: Select only once the shape is placed; a refused insert keeps the tool.
            InsertShape = (kind, regular) => LayerGate.CreateThen(() => Surface.InsertShape(kind, regular),
                                                                  () => SelectTool("Select")),
            InsertTable = () => _ = InsertTableAsync(),
            InsertEquation = () => _ = InsertEquationAsync(),
            CommentMode = () => Surface.CommentMode,
            SetCommentMode = v => { ToolComment.IsChecked = v; ToggleComment_Click(this, new RoutedEventArgs()); },
            ReduceMotion = () => _reduceMotion,
            CollectVectors = pages => CollectVectorPagesAsync(pages.ToList()),
        });
        _chromeBars.OwnedKeysChanged += t => { _barTools = new HashSet<string>(t, StringComparer.Ordinal); ApplyToolbarVisibility(); };
        // 15.3: the three window controls that hide and reveal at the screen's
        // top edge. Attached to RootGrid, not to CanvasArea, because the strip
        // has to sit at the TOP EDGE OF THE SCREEN and be drawn OVER the app's
        // own top bar - and those are two different rows of this grid.
        _fsChrome = FullscreenChrome.Attach(RootGrid, new FullscreenChrome.Host
        {
            Minimise = () => WinMin_Click(this, new RoutedEventArgs()),
            ExitFullscreen = LeaveFullscreen,
            Close = Close,
            CloseWindow = () => WinClose_Click(this, new RoutedEventArgs()),
            Fill = ToggleMaximise,
            Ink = () => GalleryPanel.Visibility == Visibility.Visible || FormatBarUp
                ? PageTheme.ShellInk(PageTheme.IsDark) : _chromeBars.Ink,
            ReduceMotion = () => _reduceMotion,
        });
        AttachDragStrip();
        // Under the loading veil, so the old bar goes without a fade.
        if (RowFolded) TopBar.Visibility = Visibility.Collapsed;
        ApplyFullscreenChrome();
        // 16.2 / 16.9: THE SELECTION PRESENTATION, made reachable.
        //
        // On CanvasArea, not RootGrid: every number this surface places itself
        // with comes out of InkSurface.WorldToScreen, whose screen origin is the
        // canvas area's own top-left. Hosting it a row higher would offset the
        // guides from the thing they are framing by the height of the top bar.
        //
        // It subscribes to SelectionState itself, so there is deliberately no
        // 'tell the chrome what is selected' call anywhere in this window - the
        // dial and the pen row take the same state from the same place (16.3 /
        // 16.9), and a second route would be a second thing to keep in step.
        _selChrome = SelectionChrome.Attach(CanvasArea, Surface, new SelectionChrome.Host
        {
            Duplicate = () => Surface.DuplicateSelection(),
            Delete = () => { if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem("The selection is locked"); return; } },
            ToggleLock = () => Surface.ToggleSelectionLock(),
            Flip = horizontal => Surface.FlipSelection(horizontal),
            Rotate = () => Surface.RotateSelectionQuarter(),
            ReplaceAttachment = () => _ = ReplaceAttachmentAsync(),
            // 11.9's four, on the box being EDITED rather than on the selection.
            // Separate calls on purpose - the selection ones read _selected /
            // _selShapes / _selTexts, all empty while a bubble is merely being
            // typed in, so pointing the editing bar at them would give it four
            // marks that quietly did nothing.
            CancelEditing = () => Surface.CancelTextEditing(),
            DuplicateEditingText = () => Surface.DuplicateEditingText(),
            ToggleEditingTextLock = () => Surface.ToggleEditingTextLock(),
            DeleteEditingText = () => Surface.DeleteEditingText(),
            // 17.9's mode bar. Rotate IS 17.11's rotate tool aimed at this
            // selection - not a second implementation of turning something - so
            // switching the mode switches the tool, and the tool is what the
            // getter reads back. One state, so the bar and the canvas cannot
            // disagree about whether rotation is armed.
            RotateMode = () => Surface.Tool == ToolType.Rotate,
            SetRotateMode = on =>
            {
                SelectTool(on ? "Rotate" : "Mouse");
                _selChrome?.Repaint();
            },
            ScaleMode = () => Surface.ScaleMode,
            SetScaleMode = on => { Surface.ScaleMode = on; _selChrome?.Repaint(); },
            Stretch = () => Surface.ScaleStretch,
            SetStretch = on => { Surface.ScaleStretch = on; _selChrome?.Repaint(); },
            OpenFilter = OpenFilterMenu,
            // The two states in which the selection's own controls must not be on
            // screen. The COPIC wheel reports itself as covering the whole canvas
            // (9.3) and the panel solver already pushes every other cluster out of
            // its way; a floating bar left sitting on top of it would be the one
            // thing that did not. And an export moves the view under the canvas
            // before capturing it, so a bar placed from the pre-export transform
            // would be both wrong and, for the fraction of a second it is up, on
            // screen - the same promise 16.7's fade makes about ExportChromeless,
            // one surface further out.
            IsBlocked = () => ColorPickerService.Obstructing || Surface.ExportChromeless,
        });
        // 16.7's fade is Quill motion, so it answers to Quill's reduce-motion
        // setting exactly as the dial, the menus and the fullscreen strip do:
        // with animations off the page arrives grey in one frame rather than not
        // arriving grey at all.
        Surface.ReduceMotion = () => _reduceMotion;
        // The chrome cannot see the COPIC wheel go up: IsBlocked is the WINDOW's
        // policy, so the window is what tells it that policy's answer has changed.
        // Without this a selection made before the wheel opened would keep its bar
        // on screen underneath it.
        ColorPickerService.ObstacleChanged += () => _selChrome?.Refresh();

        // 17.9 / 17.10. Attached to the ROOT grid, not the canvas area: this
        // surface maps no world coordinates and it has to be able to sit above
        // the colour picker's overlay, which is a root-grid child at z-index 150
        // - and z-index only orders siblings. See BottomMenu's remarks for the
        // two decisions that shape everything hanging off it: one surface rather
        // than two, and the tool menu COVERING the mode bar rather than
        // replacing it.
        _bottomMenu = BottomMenu.Attach(RootGrid);
        _toolMenuPlate = BottomMenu.Plate(_toolMenuItems);
        _pickerMenuPlate = BottomMenu.Plate(_pickerMenuItems);
        _rotateMenuPlate = BottomMenu.Plate(_rotateMenuItems);
        // Whether a page shows a back button depends on what is UNDER it, which
        // changes without either page changing - so both rebuild on the stack
        // rather than only when their own state moves.
        BottomMenu.Changed += () => { BuildToolMenu(); BuildPickerMenu(); BuildRotateMenu(); };
        ToolUiChanged += SyncBottomMenu;
        SelectionState.Changed += SyncBottomMenu;
        // 16.3: the legacy row's colour swatch greys with the dial, so it listens
        // to the same state - the same subscription PenBar makes for the Concepts
        // row ("the pen row greys with the dial"). Without it 17.17a's "no 16.3
        // capability greying" held for the one control on the row that 16.3 names
        // by hand, and the dot stayed live with an attachment selected.
        SelectionState.Changed += SyncPenRowColour;
        // 17.11a's angle moves under the hand rather than on a click, so its
        // report is driven by the surface rather than polled. BuildRotateMenu
        // decides for itself whether the printed value actually changed.
        Surface.PageRotationChanged += _ => ReportRotateAngle();
        SyncBottomMenu();


        // K.21: the Notebooks window and the radial dial join the panel solver.
        // The dial is an OBSTACLE - ToolWheel owns its own placement through
        // TopInset - so the Notebooks window is the one that gives way, which is
        // exactly the collision the user reported.
        // 11.20 item 16: the Objects library previews the live pen, so a change
        // of pen, colour or size redraws its tiles. Registered here rather than at
        // the library's own construction because the library is built lazily and
        // may not exist yet.
        ToolUiChanged += () => _chromeBars?.RefreshObjects();
        _chromeBars.Layout.Register("notebooks", NotebookPanel, PanelLayout.Anchor.TopLeft, movable: true, order: 10);
        _chromeBars.Layout.Register("penrow", PenRow);
        _chromeBars.Layout.Register("calc", CalcPanel);
        // §59.2 (TODO 8.21): "Panels open clear of the dial". The dial joins as a
        // DISC the solver reads on every pass, and announces its own moves -
        // it used to join by automation id as a rectangle whose Visibility never
        // changes (the dial hides by collapsing its parent layer), so a panel
        // could be placed, and left, on top of it.
        if (_toolWheel != null)
        {
            var wheel = _toolWheel;
            _chromeBars.Layout.RegisterDial(() => wheel.Disc);
            wheel.DiscChanged += () => _chromeBars?.Layout.Invalidate();
        }
        _chromeBars.Layout.RegisterByAutomationId("penbar", CanvasArea, "PenBar");
        // Section 9.3 asks for the floating bars and any open pane to be pushed
        // aside while the COPIC wheel is up. The wheel reports itself as an
        // obstacle over the whole canvas and the existing solver does the rest.
        _chromeBars.Layout.RegisterRect("copic", () =>
            ColorPickerService.Obstructing && CanvasArea.ActualWidth > 0
                ? new Rect(0, 0, CanvasArea.ActualWidth, CanvasArea.ActualHeight)
                : (Rect?)null);
        ColorPickerService.ObstacleChanged += () => _chromeBars?.Layout.Invalidate();
        // 11.19: while the wheel is up the corner chrome fades and everything
        // else - page, ink, dial - stays exactly as it was.
        ColorPickerService.DimChanged += DimChromeForPicker;
    }

    // ── 11.19: dimming, in place of the wheel's scrim ──────────────────────
    //
    // The wheel used to paint a grey rectangle over the whole window. That dims
    // the page and the ink and the dial along with the chrome, and the user's
    // reference shows the opposite: a fully saturated dial against visibly
    // faded top-bar icons. So nothing is painted, and the chrome's own opacity
    // comes down instead.
    //
    // Reached through PanelLayout rather than through ChromeBars: the two
    // clusters and every canvas pane are registered there by name already, so
    // this needs no reference to - and makes no change in - the files that own
    // them. The floating windows are composited into XamlRoot's popup layer,
    // which is not in the host's visual tree at all, so they are reached
    // through the framework's own list of open popups.
    //
    // Explicitly NOT dimmed: "dial", "penbar" and "penrow". The dial staying
    // fully opaque is the entire point of the effect, and the pen row is the
    // other control you pick a colour FOR.
    private const double PickerDimOpacity = 0.32;
    private static readonly string[] DimExempt = { "dial", "penbar", "penrow", "copic" };
    private readonly Dictionary<UIElement, double> _dimmed = new();

    private void DimChromeForPicker(bool on)
    {
        try
        {
            if (on)
            {
                if (_dimmed.Count > 0) return;      // already down; do not stack
                foreach (var (id, el) in DimTargets())
                {
                    // The element's own opacity is remembered, not assumed to be
                    // 1: a cluster can already be part-faded by whatever owns it,
                    // and restoring everything to 1 would BRIGHTEN it on close.
                    double was = el.Opacity;
                    _dimmed[el] = was;
                    el.Opacity = was * PickerDimOpacity;
                    GeometryProbe.Write("DIM-DOWN",
                        $"id={id} was={was:F3} now={el.Opacity:F3}");
                }
            }
            else
            {
                foreach (var kv in _dimmed)
                {
                    double from = kv.Key.Opacity;
                    kv.Key.Opacity = kv.Value;
                    GeometryProbe.Write("DIM-UP",
                        $"from={from:F3} to={kv.Key.Opacity:F3} " +
                        $"exact={(Math.Abs(kv.Key.Opacity - kv.Value) < 1e-9 ? 1 : 0)}");
                }
                _dimmed.Clear();
            }
        }
        catch { }
    }

    private IEnumerable<(string Id, UIElement El)> DimTargets()
    {
        if (_chromeBars?.Layout is { } layout)
            foreach (var id in new[] { "chrome-left", "chrome-right", "notebooks", "calc",
                                       "layers", "precision", "comments", "dial" })
            {
                // 11.19 exempts the dial: a fully saturated dial against faded
                // chrome IS the colour-wheel effect. 12.6's capture shows the
                // opposite while the grid's points are being edited, so the
                // exemption is lifted for that mode and only that mode.
                if (id == "dial" && !ColorPickerService.DimIncludesDial) continue;
                if (id != "dial" && Array.IndexOf(DimExempt, id) >= 0) continue;
                // §59.2: the dial no longer joins the solver as an element (it is
                // a disc there now), so its element comes from the dial itself -
                // the same canvas the old automation-id lookup found.
                var found = id == "dial" ? _toolWheel?.DialCanvas : layout.Element(id);
                if (found is { Visibility: Visibility.Visible } el)
                    yield return (id, el);
            }

        // Settings, Objects, Export and Brushes are FloatingWindow, which hosts
        // its content in a Popup. A popup's child is not under RootGrid, so the
        // only handle on it from out here is the framework's own registry.
        //
        // Guarded, because that registry is not only ours: the framework parks
        // popups of its own there, and a measurement with the wheel CLOSED
        // found one already open with nothing of it on screen. "Any open
        // floating panel" means a panel the user can see, so a popup has to be
        // visible and have been laid out before it counts.
        if (Content?.XamlRoot is { } xr)
            foreach (var pop in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(xr))
            {
                if (pop.Child is not FrameworkElement child) continue;
                if (child.Visibility != Visibility.Visible) continue;
                if (child.ActualWidth < 1 || child.ActualHeight < 1) continue;
                // A tooltip is not a floating panel. It is also a child of the
                // cluster already being faded, so fading it again would take it
                // to 0.10 while the button under it sat at 0.32.
                if (child is ToolTip || child.GetType().Name == "ToolTip") continue;
                yield return ("popup:" + child.GetType().Name, child);
            }
    }

    private void LogStartupFault(string what, Exception? ex)
    {
        if (ex != null) ShowProblem("Part of the interface could not be built (" + what + "): " + ex.Message);
        try
        {
            System.IO.File.AppendAllText(System.IO.Path.Combine(LibraryStore.Dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] startup {what}: {ex}" + Environment.NewLine);
        }
        catch { }
    }

    private void HideVeil()
    {
        if (LoadingVeil.Visibility != Visibility.Visible) return;
        // The veil swallows input by design, so it must stop doing that the
        // instant the app is ready - before the fade, not after it.
        LoadingVeil.IsHitTestVisible = false;
        FadeTo(LoadingVeil, 0, 180, collapseAtEnd: true);
        // Belt to that brace. Every other fade in the app can afford to be
        // dropped; this one cannot, because a veil left up is indistinguishable
        // from a hung app. A one-shot timer collapses it regardless of whether
        // the storyboard ever reports Completed.
        var sure = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        sure.Tick += (_, _) =>
        {
            sure.Stop();
            LoadingVeil.Visibility = Visibility.Collapsed;
            LoadingVeil.Opacity = 1;
        };
        sure.Start();
    }

    // The veil becomes the error state rather than dismissing: _libraryReady
    // stays false and LibraryStore.EnableSaving is never called, so nothing in
    // the app can overwrite a library we merely failed to read.
    private void ShowLibraryError(string message, LibraryStore.LoadIssueKind kind = LibraryStore.LoadIssueKind.Other)
    {
        _loadErrorBase = message;
        LoadingBusy.Visibility = Visibility.Collapsed;
        LoadingErrorText.Text = message;
        // What the choices are depends on why the load stopped. Whatever is shown,
        // Quill writes nothing to the library until the user picks one.
        // Round 3: WHICH title, hint and buttons is LibraryStore.VeilFor (LoadStopVeil.Decide), driven by the harness over
        // every load-stop state; this only maps the answer onto the controls and the words
        var veil = LibraryStore.VeilFor(kind);
        // Follow-up (item 4): the words are LoadStopVeil.TitleText / HintText (read by the harness), not switches in here
        LoadingErrorTitle.Text = LoadStopVeil.TitleText(veil.Title);
        LoadingErrorHint.Text = LoadStopVeil.HintText(veil.Hint);
        LoadRetryBtn.Visibility = veil.Retry ? Visibility.Visible : Visibility.Collapsed;
        LoadChooseBtn.Visibility = veil.Choose ? Visibility.Visible : Visibility.Collapsed;
        LoadAdoptBtn.Visibility = veil.Adopt ? Visibility.Visible : Visibility.Collapsed;
        LoadKeepBtn.Visibility = veil.Keep ? Visibility.Visible : Visibility.Collapsed;
        LoadFolderBtn.Visibility = veil.Folder ? Visibility.Visible : Visibility.Collapsed;
        LoadingError.Visibility = Visibility.Visible;
        LoadingVeil.Visibility = Visibility.Visible;
        LoadingVeil.Opacity = 1;
    }

    private bool _loadDialogOpen;
    private string _loadErrorBase = "";

    private async Task RetryLoadAsync()
    {
        LoadingError.Visibility = Visibility.Collapsed;
        LoadingBusy.Visibility = Visibility.Visible;
        LibraryStore.ResetPendingLoad();   // really re-read the disk
        await BeginLibraryLoadAsync();
    }

    private async void LoadRetry_Click(object sender, RoutedEventArgs e) => await RetryLoadAsync();

    /// <summary>Finding 12: the user picks the folder to use instead. A folder with
    /// no library in it is only used after they confirm that a new, empty library
    /// will be created there.</summary>
    private async void LoadChoose_Click(object sender, RoutedEventArgs e)
    {
        string? folder;
        try { folder = await PickFolderAsync(); } catch { return; }
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (!LibraryStore.HasLibraryIn(folder))
        {
            _loadDialogOpen = true;
            try
            {
                var dlg = new ContentDialog
                {
                    Title = "No library in that folder",
                    Content = new TextBlock
                    {
                        Text = LibraryStore.NewLibraryHereText(folder),
                        TextWrapping = TextWrapping.Wrap, MaxWidth = 440,
                    },
                    PrimaryButtonText = "Create a new library here",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = RootGrid.XamlRoot,
                };
                if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            }
            catch { return; }
            finally { _loadDialogOpen = false; }
        }
        if (!LibraryStore.UseDataFolderAfterFailure(folder, out var why))
        {
            LoadingErrorText.Text = _loadErrorBase + "\n\n" + (why ?? "That folder could not be used.");
            return;
        }
        await RetryLoadAsync();
    }

    /// <summary>Finding 8: the user chose the newer, parked copy.</summary>
    private async void LoadAdopt_Click(object sender, RoutedEventArgs e)
    {
        if (!LibraryStore.AdoptParkedCopy(out var why))
        {
            LoadingErrorText.Text = _loadErrorBase + "\n\n" + why;
            return;
        }
        await RetryLoadAsync();
    }

    /// <summary>Finding 8: the user chose library.json. The parked copy stays.</summary>
    private async void LoadKeep_Click(object sender, RoutedEventArgs e)
    {
        LibraryStore.KeepLibraryOverParkedCopy();
        await RetryLoadAsync();
    }

    private void LoadOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // the folder the "no library in it" stop named (Settings.DataFolder, which QUILL_DATA_FOLDER
            // does not move), otherwise the library's own folder
            var open = LibraryStore.FolderStopExists && !string.IsNullOrWhiteSpace(LibraryStore.FolderStopPath)
                ? LibraryStore.FolderStopPath! : LibraryStore.Dir;
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(open) { UseShellExecute = true });
        }
        catch { }
    }

    private async void LoadQuit_Click(object sender, RoutedEventArgs e) => await RequestWindowCloseAsync();

    // ---- unified glow engine (#1/#4-batch3): ONE timer drives every glow
    // brush (shared rims + per-card hover glows), so Breathe is a pure sine
    // (no stacked easing curves) and Circulate rotates the gradient axis at a
    // constant rate for ALL glows, not just the shared ones. ----
    private DispatcherTimer? _glowTimer;
    private double _glowT;
    private long _rippleStartMs = -1;
    private static readonly List<WeakReference<LinearGradientBrush>> _glowClients = new();

    // Comet mode: a true rim runner. Each equipped panel gets 3 dashed
    // Rectangles overlaid on its rim; a single dash segment travels the
    // rounded-rect path at constant PATH speed via StrokeDashOffset (#comet).
    private readonly List<CometRim> _cometRims = new();

    // per-instance glow brushes (gallery hover glows) opt in here
    public static void RegisterGlowBrush(LinearGradientBrush b)
    {
        lock (_glowClients) _glowClients.Add(new WeakReference<LinearGradientBrush>(b));
    }

    // Hand a brush back so the engine stops driving its opacity — without this
    // a hover fade-OUT is overwritten by the next GlowTick (#anim).
    public static void UnregisterGlowBrush(LinearGradientBrush b)
    {
        lock (_glowClients)
            for (int i = _glowClients.Count - 1; i >= 0; i--)
                if (!_glowClients[i].TryGetTarget(out var t) || ReferenceEquals(t, b))
                    _glowClients.RemoveAt(i);
    }

    private static IEnumerable<LinearGradientBrush> GlowBrushes()
    {
        var res = Application.Current.Resources;
        if (res["GlassEdgeBrush"] is LinearGradientBrush e) yield return e;
        if (res["GlowBrush"] is LinearGradientBrush g) yield return g;
        lock (_glowClients)
            for (int i = _glowClients.Count - 1; i >= 0; i--)
            {
                if (_glowClients[i].TryGetTarget(out var b)) { }
                else { _glowClients.RemoveAt(i); continue; }
            }
        List<LinearGradientBrush> live;
        lock (_glowClients)
            live = _glowClients.Select(w => w.TryGetTarget(out var b) ? b : null)
                               .Where(b => b != null).Cast<LinearGradientBrush>().ToList();
        foreach (var b in live) yield return b;
    }

    private void ApplyGlowMode()
    {
        if (_glowTimer == null)
        {
            _glowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _glowTimer.Tick += (_, _) => GlowTick();
        }
        foreach (var b in GlowBrushes()) b.Opacity = 0.9;
        SetGradientAxes(0, 0, 1, 1);
        // leaving Circulate restores every brush's own artistic stops (#4)
        // a mode change always restores the original stops; the animated modes
        // rebuild their own pattern on the next tick
        RestoreCirculateStops();
        // Comet is now a dashed rim runner, not a brush animation: flip the
        // overlay rectangles on only for Comet (and only when motion is allowed);
        // every other mode collapses them so they cost nothing.
        // Comet and Chase share the rim runner; they differ only in the dash
        // layout — Chase tiles 4 evenly spaced heads with short tails where
        // Comet runs one head with a long one.
        bool chase = _library.GlowMode == "Chase";
        bool rimOn = !_reduceMotion && (chase || _library.GlowMode == "Comet");
        // the static rim is the accent mixed 45% toward white (see ApplyAccent);
        // the comet must be that exact colour, since it replaces it (#anim)
        var rimAccent = Mix(_accentCurrent ?? ColorUtil.Parse(_library.AccentColor), Colors.White, 0.45);
        foreach (var rim in _cometRims)
        {
            rim.SetColor(rimAccent);
            if (rimOn) rim.Configure(chase ? 4 : 1, chase ? 0.30 : 0.34, chase ? 14 : CometRim.Segments);
            rim.SetActive(rimOn);
        }
        if (_reduceMotion || _library.GlowMode == "Off") _glowTimer.Stop();
        else
        {
            _glowTimer.Start();
            // Paint the first animated frame NOW rather than a whole tick (40ms)
            // later: when the glow surface is (re)built — or the gallery first
            // appears right after this runs in FinishStartup — the animated modes
            // set their brush-level state this frame instead of showing a static
            // rim until the timer catches up (#anim).
            GlowTick();
        }
    }

    private void GlowTick()
    {
        _glowT += 0.04;
        string mode = _reduceMotion ? "Off" : _library.GlowMode;
        double opacity = 0.9;
        if (mode == "Breathe")
        {
            // pure sinusoid: perfectly even rise and fall
            opacity = 0.675 + 0.325 * Math.Sin(_glowT * (2 * Math.PI / 5.0));
        }
        else if (mode == "Comet")
        {
            opacity = 0.95;
            // The glow brushes keep their designed static look (RestoreCirculateStops
            // already ran on the mode switch); the motion lives entirely in the
            // overlay rim rectangles, whose dash segment travels the rounded-rect
            // path at CONSTANT path speed — follows corners, never mirrors (#comet).
            double ct = (_glowT / 3.5) % 1.0;   // one lap ~3.5s
            foreach (var rim in _cometRims) rim.SetProgress(ct);
        }
        else if (mode == "Circulate")
        {
            opacity = 0.95;
            // A single bright band travelling at a constant rate, done by
            // animating the gradient STOPS on a fixed 0..1 axis. Moving the
            // axis itself washed out any brush that registered after startup
            // (Pad spread painted the whole element with one end colour — the
            // white fog over the gallery, and the washed "disabled-looking"
            // chrome). Stops stay in [0,1], so nothing can wash out (#4).
            double band = (_glowT / 4.5) % 1.0;   // brisk enough that the motion clearly reads
            var seen = new HashSet<LinearGradientBrush>();
            foreach (var b in GlowBrushes()) { seen.Add(b); CirculateStops(b, band); }
            PruneSnapshots(seen);
        }
        else if (mode == "Aurora")
        {
            // Two speeds from two brush-level properties: the axis TRANSLATES at
            // one rate while its SPAN breathes at another, so the three analogous
            // bands slide across each other instead of moving as one rigid
            // pattern — the colour mix changes even where the drift alone would
            // repeat. Stops are baked once (see EnsureAuroraStops).
            double drift = (_glowT / 11.0) % 1.0;
            double span = 1.0 + 0.30 * Math.Sin(_glowT * (2 * Math.PI / 17.0));
            var seen = new HashSet<LinearGradientBrush>();
            foreach (var b in GlowBrushes())
            {
                seen.Add(b);
                EnsureAuroraStops(b);
                b.StartPoint = new Point(drift, drift * 0.6);
                b.EndPoint = new Point(drift + span, drift * 0.6 + span);
            }
            PruneSnapshots(seen);
            opacity = 0.80 + 0.14 * Math.Sin(_glowT * (2 * Math.PI / 7.3));   // never dark
        }
        else if (mode == "Shimmer")
        {
            // One fast sweep, then a long rest. The narrow specular band is baked
            // into the stops; the sweep is the axis sliding it across the panel.
            const double SweepSec = 0.85, RestSec = 4.6;
            double ph = _glowT % (SweepSec + RestSec);
            double p = ph < SweepSec ? ph / SweepSec : 1.0;
            double e = p * p * p * (p * (p * 6 - 15) + 10);   // smootherstep: eases in AND out
            double pos = -0.55 + 1.85 * e;                    // starts and ends off the panel
            var seen = new HashSet<LinearGradientBrush>();
            foreach (var b in GlowBrushes())
            {
                seen.Add(b);
                EnsureShimmerStops(b);
                b.StartPoint = new Point(-pos, -pos * 0.35);
                b.EndPoint = new Point(1 - pos, 1 - pos * 0.35);
            }
            PruneSnapshots(seen);
        }
        else if (mode == "Ember")
        {
            // Smoothed value noise, not white noise: a fixed lattice sampled
            // through a smootherstep interpolant, two octaves. A third, much
            // slower channel is thresholded to gate the occasional surge.
            double n = 0.65 * ValueNoise(_glowT * 0.55) + 0.35 * ValueNoise(_glowT * 1.6 + 31.7);
            double surge = Math.Max(0, ValueNoise(_glowT * 0.17 + 77.3) - 0.62) / 0.38;
            var seen = new HashSet<LinearGradientBrush>();
            foreach (var b in GlowBrushes()) { seen.Add(b); EnsureEmberStops(b); }
            PruneSnapshots(seen);
            opacity = Math.Min(1.0, 0.66 + 0.20 * n + 0.26 * surge * surge);
        }
        else if (mode == "Chase")
        {
            opacity = 0.95;
            // Same rim runner as Comet, reconfigured in ApplyGlowMode into four
            // evenly spaced heads; the lap is slower because four heads now pass
            // any point per lap.
            double ht = (_glowT / 6.0) % 1.0;
            foreach (var rim in _cometRims) rim.SetProgress(ht);
        }
        else if (mode == "Heartbeat")
        {
            // 60bpm double thump: systole, a weaker diastole, then rest.
            // Brightness only — nothing travels.
            double ph = _glowT % 1.0;
            double beat = Thump(ph, 0.00, 1.00) + Thump(ph, 0.26, 0.52);
            opacity = 0.62 + 0.36 * Math.Min(1.0, beat);
        }
        if (_rippleStartMs >= 0)
        {
            double rt = (Environment.TickCount64 - _rippleStartMs) / 340.0;
            if (rt >= 1) _rippleStartMs = -1;
            else opacity *= 0.25 + 0.75 * rt;
        }
        foreach (var b in GlowBrushes()) b.Opacity = opacity;
        if (mode == "Off" && _rippleStartMs < 0) _glowTimer!.Stop();
    }

    // ---- Circulate via gradient stops (#4): each managed brush gets 12
    // fixed-offset stops whose alphas form one travelling peak; the brush's
    // original stops are snapshotted and restored when the mode changes. ----
    private static readonly Dictionary<LinearGradientBrush, List<(double O, Color C)>> _circSnapshot = new();

    private static void CirculateStops(LinearGradientBrush b, double band)
    {
        // WinUI 3 re-renders BRUSH-level property changes (Start/EndPoint,
        // SpreadMethod) but caches gradient stop mutations — every
        // stops-animated variant looked frozen. So: build a STATIC comet
        // gradient once (blazing head at offset 1, tail decaying behind it,
        // faint far side), then animate by SLIDING THE AXIS each tick with
        // Repeat wrap. Repeat is (re)assigned per brush, which also prevents
        // the Pad end-colour wash that fogged late-registered brushes (#4).
        const int N = 24;
        if (!_circSnapshot.ContainsKey(b))
        {
            var snap = b.GradientStops.Select(gs => (gs.Offset, gs.Color)).ToList();
            _circSnapshot[b] = snap;
            if (snap.Count == 0) return;
            b.GradientStops.Clear();
            for (int i = 0; i < N; i++)
            {
                double off = i / (double)(N - 1);
                var orig = SampleStops(snap, off);
                double behindHead = 1 - off;                     // the head lives at offset 1
                double intensity = behindHead < 0.42
                    ? Math.Pow(1 - behindHead / 0.42, 2.2)       // long accelerating tail
                    : 0;                                          // faint far side
                byte a = (byte)Math.Clamp(orig.A * (0.10 + 1.25 * intensity), 0, 255);
                b.GradientStops.Add(new GradientStop { Offset = off, Color = Color.FromArgb(a, orig.R, orig.G, orig.B) });
            }
            b.SpreadMethod = GradientSpreadMethod.Repeat;
        }
        // Repeat tiles the comet; the 1 -> 0 wrap forms the crisp leading edge
        b.StartPoint = new Point(band, band);
        b.EndPoint = new Point(band + 1, band + 1);
    }

    // Aurora/Shimmer/Ember also rebuild their stops ONCE and then animate only
    // brush-level properties (or nothing but Opacity), for the same caching
    // reason spelled out in CirculateStops. They share Circulate's snapshot
    // dictionary so RestoreCirculateStops undoes every one of them.
    private static bool TakeSnapshot(LinearGradientBrush b, out List<(double O, Color C)> snap)
    {
        if (_circSnapshot.TryGetValue(b, out var have)) { snap = have; return false; }
        snap = b.GradientStops.Select(gs => (gs.Offset, gs.Color)).ToList();
        _circSnapshot[b] = snap;
        return true;
    }

    // hover glows come and go — drop snapshots of brushes that left the engine
    // so the dictionary can't pin them alive forever
    private static void PruneSnapshots(HashSet<LinearGradientBrush> seen)
    {
        foreach (var dead in _circSnapshot.Keys.Where(k => !seen.Contains(k)).ToList())
            _circSnapshot.Remove(dead);
    }

    // Three broad, overlapping analogous bands either side of the brush's own
    // hue. Offset 1 reproduces offset 0 exactly so Repeat tiles seamlessly, and
    // the alpha floor keeps every band lit — Aurora is never fully dark.
    private static void EnsureAuroraStops(LinearGradientBrush b)
    {
        if (!TakeSnapshot(b, out var snap) || snap.Count == 0) return;
        const int N = 24;
        b.GradientStops.Clear();
        for (int i = 0; i < N; i++)
        {
            double off = i / (double)(N - 1);
            var orig = SampleStops(snap, off);
            double h = off * 2 * Math.PI;
            var c = RotateHue(orig, 26 * Math.Sin(h) + 14 * Math.Sin(2 * h + 1.1));
            double lift = 0.72 + 0.28 * (0.5 + 0.5 * Math.Sin(h - 0.7));
            byte a = (byte)Math.Clamp(orig.A * lift, 0, 255);
            b.GradientStops.Add(new GradientStop { Offset = off, Color = Color.FromArgb(a, c.R, c.G, c.B) });
        }
        b.SpreadMethod = GradientSpreadMethod.Repeat;
    }

    // A narrow white-hot band on an otherwise resting gradient. Pad is safe
    // here (unlike the wash described in CirculateStops) because BOTH ends
    // carry the brush's own resting colour, not the highlight.
    private static void EnsureShimmerStops(LinearGradientBrush b)
    {
        if (!TakeSnapshot(b, out var snap) || snap.Count == 0) return;
        const int N = 41;
        b.GradientStops.Clear();
        for (int i = 0; i < N; i++)
        {
            double off = i / (double)(N - 1);
            var orig = SampleStops(snap, off);
            double d = Math.Abs(off - 0.5) / 0.085;
            double spec = d >= 1 ? 0 : Math.Pow(1 - d, 2.0);
            var c = Mix(orig, Colors.White, 0.85 * spec);
            byte a = (byte)Math.Clamp(orig.A * (0.55 + 1.9 * spec), 0, 255);
            b.GradientStops.Add(new GradientStop { Offset = off, Color = Color.FromArgb(a, c.R, c.G, c.B) });
        }
        b.SpreadMethod = GradientSpreadMethod.Pad;
    }

    // Ember only warms the palette toward coal-amber; the flicker is Opacity.
    private static void EnsureEmberStops(LinearGradientBrush b)
    {
        if (!TakeSnapshot(b, out var snap) || snap.Count == 0) return;
        const int N = 12;
        b.GradientStops.Clear();
        for (int i = 0; i < N; i++)
        {
            double off = i / (double)(N - 1);
            var orig = SampleStops(snap, off);
            var c = Mix(orig, Color.FromArgb(255, 255, 148, 62), 0.42);
            b.GradientStops.Add(new GradientStop { Offset = off, Color = Color.FromArgb(orig.A, c.R, c.G, c.B) });
        }
        b.SpreadMethod = GradientSpreadMethod.Pad;
    }

    // Fixed lattice, wrapped at both ends so the noise is seamless. Sampling it
    // through smootherstep is what turns it from static into a slow wander.
    private static readonly double[] _noiseLattice = BuildNoiseLattice();

    private static double[] BuildNoiseLattice()
    {
        var r = new Random(4242);
        var a = new double[257];
        for (int i = 0; i < 256; i++) a[i] = r.NextDouble();
        a[256] = a[0];
        return a;
    }

    private static double ValueNoise(double t)
    {
        t %= 256.0;
        if (t < 0) t += 256.0;
        int i = (int)t;
        double f = t - i;
        f = f * f * f * (f * (f * 6 - 15) + 10);
        return _noiseLattice[i] + (_noiseLattice[i + 1] - _noiseLattice[i]) * f;
    }

    // One heartbeat lobe: fast attack, slower decay, zero outside its window.
    private static double Thump(double ph, double at, double amp)
    {
        double d = ph - at;
        if (d < 0 || d > 0.22) return 0;
        double u = d / 0.22;
        return amp * Math.Pow(1 - u, 2.6) * Math.Min(1, u / 0.12);
    }

    // Hue rotation via HSV. Alpha is the caller's business.
    private static Color RotateHue(Color c, double degrees)
    {
        double r = c.R / 255.0, g = c.G / 255.0, bl = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, bl)), min = Math.Min(r, Math.Min(g, bl));
        double d = max - min, v = max, sat = max <= 0 ? 0 : d / max;
        double h;
        if (d <= 1e-6) h = 0;
        else if (max == r) h = 60 * (((g - bl) / d) % 6);
        else if (max == g) h = 60 * ((bl - r) / d + 2);
        else h = 60 * ((r - g) / d + 4);
        h = (h + degrees) % 360;
        if (h < 0) h += 360;
        double cc = v * sat, x = cc * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - cc;
        double rr, gg, bb;
        if (h < 60) { rr = cc; gg = x; bb = 0; }
        else if (h < 120) { rr = x; gg = cc; bb = 0; }
        else if (h < 180) { rr = 0; gg = cc; bb = x; }
        else if (h < 240) { rr = 0; gg = x; bb = cc; }
        else if (h < 300) { rr = x; gg = 0; bb = cc; }
        else { rr = cc; gg = 0; bb = x; }
        return Color.FromArgb(255, (byte)Math.Round((rr + m) * 255),
                                   (byte)Math.Round((gg + m) * 255),
                                   (byte)Math.Round((bb + m) * 255));
    }

    // Comet no longer touches the glow brushes at all — it is a dashed rim
    // runner built from overlay Rectangles (see CometRim below). The brushes
    // simply keep their designed static gradient, restored here on mode switch.
    private static void RestoreCirculateStops()
    {
        foreach (var kv in _circSnapshot)
        {
            try
            {
                kv.Key.GradientStops.Clear();
                foreach (var (o, c) in kv.Value)
                    kv.Key.GradientStops.Add(new GradientStop { Offset = o, Color = c });
                kv.Key.SpreadMethod = GradientSpreadMethod.Pad;
                kv.Key.StartPoint = new Point(0, 0);
                kv.Key.EndPoint = new Point(1, 1);
            }
            catch { }
        }
        _circSnapshot.Clear();
    }

    // Piecewise-linear sample of a brush's snapshotted stops at a given offset.
    private static Color SampleStops(List<(double O, Color C)> snap, double off)
    {
        if (off <= snap[0].O) return snap[0].C;
        for (int i = 1; i < snap.Count; i++)
        {
            if (off > snap[i].O) continue;
            double span = Math.Max(1e-6, snap[i].O - snap[i - 1].O);
            double f = (off - snap[i - 1].O) / span;
            Color a = snap[i - 1].C, c = snap[i].C;
            return Color.FromArgb(
                (byte)(a.A + (c.A - a.A) * f), (byte)(a.R + (c.R - a.R) * f),
                (byte)(a.G + (c.G - a.G) * f), (byte)(a.B + (c.B - a.B) * f));
        }
        return snap[^1].C;
    }


    private static void SetGradientAxes(double sx, double sy, double ex, double ey)
    {
        foreach (var b in GlowBrushes())
        {
            b.StartPoint = new Point(sx, sy);
            b.EndPoint = new Point(ex, ey);
        }
    }

    // The accent that the GlowBrush derives from (App.xaml SystemAccentColor
    // #D97757); the comet rim is stroked in the same hue.
    private static Color AccentGlowColor()
    {
        try
        {
            if (Application.Current.Resources["SystemAccentColor"] is Color c) return c;
        }
        catch { }
        return Color.FromArgb(0xFF, 0xD9, 0x77, 0x57);
    }

    // Wrap a panel's single child in a Grid and overlay 3 dashed Rectangles that
    // run the comet head + fading wake around the rim. Built at runtime so the
    // XAML children are never hand-edited.
    private CometRim AttachCometRim(Border host)
    {
        var rim = new CometRim(host, AccentGlowColor());
        _cometRims.Add(rim);
        return rim;
    }

    // A true rim runner. StrokeDashArray/StrokeDashOffset are expressed in
    // multiples of StrokeThickness (WinUI dash units); we convert the rounded-
    // rect path length into those units so ONE dash = the comet head and the
    // offset advances linearly in path-length units => constant physical speed
    // that follows the corners and never mirrors onto a second edge.
    private sealed class CometRim
    {
        private const double Thick = 2.5;
        public const int Segments = 36;         // short segments so no banding is visible
        private const double TrailFrac = 0.34;  // comet occupies ~a third of the rim
        private int _heads = 1;                 // Chase tiles the dash pattern N times
        private double _trailFrac = TrailFrac;
        private int _live = Segments;           // segments actually drawn (shorter tail = fewer)
        private double _headPeriod;             // dash-pattern period, in thickness units
        private readonly Rectangle[] _segs = new Rectangle[Segments];
        private readonly Border _host;
        private readonly Brush? _restBorder;
        private readonly double[] _fade = new double[Segments];
        private double _perimUnits;             // full lap length, in thickness units
        private double _segUnits;               // one segment's dash length
        private double _radius;
        private bool _active;

        public CometRim(Border host, Color color)
        {
            _host = host;
            _restBorder = host.BorderBrush;   // restored when Comet is switched off
            double rx = host.CornerRadius.TopLeft;
            // Three phases along the trail, as one smooth curve rather than
            // discrete blocks: [0] the main light at full strength, then a
            // steady smooth decay, reaching exactly zero at the tail's end so
            // the far side of the rim carries no glow at all.
            for (int i = 0; i < Segments; i++)
            {
                double u = i / (double)(Segments - 1);          // 0 = head, 1 = tail end
                // raised cosine: flat at both ends, so the head doesn't start
                // with a hard step and the tail reaches zero imperceptibly
                _fade[i] = Math.Pow(0.5 * (1 + Math.Cos(Math.PI * u)), 1.3);
                _segs[i] = MakeRect(color, _fade[i], rx);
            }

            var original = host.Child;
            host.Child = null;
            var grid = new Grid();
            if (original != null) grid.Children.Add(original);
            for (int i = Segments - 1; i >= 0; i--) grid.Children.Add(_segs[i]);   // head paints last
            host.Child = grid;

            // the child grid lives INSIDE the border + padding — pull the rim
            // rectangles back out so they trace the panel's OUTER edge
            var pad = host.Padding; var bt = host.BorderThickness;
            var outset = new Thickness(-(pad.Left + bt.Left), -(pad.Top + bt.Top),
                                       -(pad.Right + bt.Right), -(pad.Bottom + bt.Bottom));
            foreach (var s in _segs) s.Margin = outset;

            _radius = rx;
            // Recompute dash metrics from a rectangle's own rendered size so
            // insets/padding never desync the maths.
            _segs[0].SizeChanged += (_, e) => Recompute(e.NewSize.Width, e.NewSize.Height);
            SetActive(false);
        }

        // Every segment MUST share one StrokeThickness: dash units are
        // thickness-relative, so differing thickness would desync the offsets.
        private static Rectangle MakeRect(Color c, double opacity, double rx) => new Rectangle
        {
            IsHitTestVisible = false,
            Fill = null,
            Stroke = new SolidColorBrush(c),
            StrokeThickness = Thick,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeDashCap = PenLineCap.Round,
            RadiusX = rx,
            RadiusY = rx,
            Opacity = opacity,
            Visibility = Visibility.Collapsed,
        };

        public void SetColor(Color c)
        {
            foreach (var s in _segs) ((SolidColorBrush)s.Stroke).Color = c;
        }

        private void Recompute(double w, double h)
        {
            if (w <= 0 || h <= 0) return;
            double r = Math.Min(_radius, Math.Min(w, h) / 2.0);
            // rounded-rect perimeter: straight runs (corners removed) + one full
            // circle from the four quarter arcs.
            double perimPx = 2 * (w - 2 * r) + 2 * (h - 2 * r) + 2 * Math.PI * r;
            _perimUnits = perimPx / Thick;
            // one dash period per head: the pattern tiles _heads times around
            // the rim, which is what puts the heads at even spacing for free.
            _headPeriod = _perimUnits / _heads;
            _segUnits = _trailFrac * _headPeriod / _live;
            double gap = Math.Max(0.01, _headPeriod - _segUnits);
            foreach (var s in _segs)
            {
                s.StrokeDashArray = new DoubleCollection { _segUnits, gap };
                s.RadiusX = r;
                s.RadiusY = r;
            }
        }

        // t01 in [0,1): fraction of one lap. Each segment sits one segment-length
        // further back along the path than the one ahead of it, so the whole
        // trail travels as a single continuous comet.
        public void SetProgress(double t01)
        {
            if (!_active || _perimUnits <= 0) return;
            double off = -t01 * _perimUnits;
            for (int i = 0; i < _live; i++)
                _segs[i].StrokeDashOffset = off + i * _segUnits;
        }

        // Reshape the runner: how many heads travel the rim, how much of one
        // head's spacing the tail spans, and how many segments render it.
        public void Configure(int heads, double trailFrac, int live)
        {
            _heads = Math.Max(1, heads);
            _trailFrac = Math.Clamp(trailFrac, 0.02, 0.9);
            _live = Math.Clamp(live, 2, Segments);
            // steeper decay for a multi-head chase, so each tail dies before the
            // next head arrives; the single comet keeps its long gentle falloff.
            double exp = _heads > 1 ? 1.9 : 1.3;
            for (int i = 0; i < Segments; i++)
            {
                double u = Math.Min(1.0, i / (double)(_live - 1));
                _fade[i] = i < _live ? Math.Pow(0.5 * (1 + Math.Cos(Math.PI * u)), exp) : 0;
                _segs[i].Opacity = _fade[i];
            }
            Recompute(_segs[0].ActualWidth, _segs[0].ActualHeight);
            ApplyVisibility();
        }

        private void ApplyVisibility()
        {
            for (int i = 0; i < Segments; i++)
                _segs[i].Visibility = _active && i < _live ? Visibility.Visible : Visibility.Collapsed;
        }

        public void SetActive(bool on)
        {
            _active = on;
            ApplyVisibility();
            // only ONE glow on the edge: the panel's static rim steps aside so
            // the comet is the sole light travelling it (#anim)
            _host.BorderBrush = on ? new SolidColorBrush(Colors.Transparent) : _restBorder;
        }
    }

    // ---- drag-time render cost control (#12-batch2) ----
    // The glow pulse is a dependent animation: every tick invalidates every
    // glass panel. And dragging an acrylic panel re-blurs it per frame. Both
    // together are what tanked drag framerate — pause the pulse and swap the
    // dragged panel's acrylic for its cheap fallback colour while dragging.
    private readonly Dictionary<FrameworkElement, Brush> _dragAcrylicSwap = new();

    private void BeginCheapDrag(FrameworkElement el)
    {
        _glowTimer?.Stop();
        if (el is Border b && b.Background is AcrylicBrush a && !_dragAcrylicSwap.ContainsKey(el))
        {
            _dragAcrylicSwap[el] = b.Background;
            b.Background = new SolidColorBrush(a.FallbackColor);
        }
    }

    private void EndCheapDrag(FrameworkElement el)
    {
        if (el is Border b && _dragAcrylicSwap.TryGetValue(el, out var orig))
        {
            b.Background = orig;
            _dragAcrylicSwap.Remove(el);
        }
        if (!_reduceMotion && _library.GlowMode != "Off") _glowTimer?.Start();
    }

    // Remembers the window's real (non-maximised) placement on close so the
    // next launch can restore it (#14-batch2).
    private void CaptureWindowPlacement()
    {
        if (!_libraryReady) return;   // no real library to record the placement into
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
            {
                _library.WinMaximized = op.State == OverlappedPresenterState.Maximized;
                if (op.State == OverlappedPresenterState.Restored)
                {
                    _library.WinX = AppWindow.Position.X;
                    _library.WinY = AppWindow.Position.Y;
                    _library.WinW = AppWindow.Size.Width;
                    _library.WinH = AppWindow.Size.Height;
                }
            }
            // full-screen at close: keep the previously stored placement as-is
        }
        catch { }
    }

    // =======================================================================
    // UI transitions (#32): panels fade in and out instead of snapping.
    // A version counter per element keeps rapid toggles from fighting each
    // other (an interrupted fade-out must not collapse a re-shown panel).
    // =======================================================================
    private readonly Dictionary<FrameworkElement, int> _fadeVer = new();
    // The RUNNING storyboards, held for their lifetime. A Storyboard that is
    // only referenced by a local can be collected mid-run: Completed never
    // fires, and a fade that collapses its element at the end therefore never
    // collapses it. For LoadingVeil that is fatal - the startup veil stays over
    // a fully built app and the whole thing reads as a hang. (FloatingWindow
    // already learned this; the same rule belongs here.)
    private readonly Dictionary<FrameworkElement, Storyboard> _fadeRun = new();

    private void FadeTo(FrameworkElement el, double to, int ms, bool collapseAtEnd)
    {
        // reduced motion: jump to the end state, exactly as the failure path does
        if (_reduceMotion)
        {
            el.Opacity = collapseAtEnd ? 1 : to;
            if (collapseAtEnd) el.Visibility = Visibility.Collapsed;
            return;
        }
        int ver = _fadeVer.TryGetValue(el, out var v) ? v + 1 : 1;
        _fadeVer[el] = ver;
        try
        {
            var anim = new DoubleAnimation
            {
                To = to,   // no From: animates from the current opacity
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(anim, el);
            Storyboard.SetTargetProperty(anim, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            sb.Completed += (_, _) =>
            {
                _fadeRun.Remove(el);
                if (_fadeVer[el] != ver) return;
                if (collapseAtEnd) { el.Visibility = Visibility.Collapsed; el.Opacity = 1; }
            };
            _fadeRun[el] = sb;   // rooted until it completes
            sb.Begin();
        }
        catch
        {
            el.Opacity = collapseAtEnd ? 1 : to;
            if (collapseAtEnd) el.Visibility = Visibility.Collapsed;
        }
    }

    // ---- liquid glass motion (#48) ----
    private static CompositeTransform EnsureCT(FrameworkElement el)
    {
        if (el.RenderTransform is CompositeTransform ct) return ct;
        var t = new CompositeTransform();
        if (el.RenderTransform is TranslateTransform tt) { t.TranslateX = tt.X; t.TranslateY = tt.Y; }
        el.RenderTransform = t;
        return t;
    }

    // Dragging a floating window squashes and skews it with the momentum of
    // the movement, like pulling something through water.
    private static void JellyDrag(FrameworkElement el, ManipulationDeltaRoutedEventArgs e)
    {
        var ct = EnsureCT(el);
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        ct.TranslateX += e.Delta.Translation.X;
        ct.TranslateY += e.Delta.Translation.Y;
        double vx = e.Velocities.Linear.X, vy = e.Velocities.Linear.Y;   // px/ms
        ct.SkewX = Math.Clamp(vx * 4.5, -7, 7);
        ct.SkewY = Math.Clamp(vy * 2.2, -4, 4);
        ct.ScaleX = Math.Clamp(1 + Math.Abs(vx) * 0.02, 1.0, 1.045);
        ct.ScaleY = Math.Clamp(1 + Math.Abs(vy) * 0.02, 1.0, 1.045);
    }

    // On release the window wobbles back into shape (elastic spring).
    private void JellyRelease(FrameworkElement el)
    {
        if (el.RenderTransform is not CompositeTransform) return;
        foreach (var (prop, to) in new[] { ("SkewX", 0.0), ("SkewY", 0.0), ("ScaleX", 1.0), ("ScaleY", 1.0) })
        {
            var a = new DoubleAnimation
            {
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(560)),
                EasingFunction = new ElasticEase { Oscillations = 2, Springiness = 5, EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(a, el);
            Storyboard.SetTargetProperty(a, $"(UIElement.RenderTransform).(CompositeTransform.{prop})");
            var sb = new Storyboard();
            sb.Children.Add(a);
            sb.Begin();
        }
    }

    private void FadeIn(FrameworkElement el, int ms = 170, bool pop = true, double slideX = 0, double slideY = 0)
    {
        bool wasHidden = el.Visibility != Visibility.Visible;
        if (wasHidden) { el.Opacity = 0; el.Visibility = Visibility.Visible; }
        FadeTo(el, 1, ms, collapseAtEnd: false);

        // liquid pop: the panel swells into place with a soft overshoot
        if (pop && wasHidden) PopIn(el, 0.92, Math.Max(240, ms));
        // slide-out: bars and panels glide in from their edge (#51)
        if (wasHidden && (slideX != 0 || slideY != 0)) SlideNudge(el, slideX, slideY);
    }

    // Animates the element's translation from the given offset back to rest.
    // Only used on elements that don't drag via their transform.
    private void SlideNudge(FrameworkElement el, double fromX, double fromY)
    {
        if (_reduceMotion) return;
        try
        {
            EnsureCT(el);
            foreach (var (prop, from) in new[] { ("TranslateX", fromX), ("TranslateY", fromY) })
            {
                if (from == 0) continue;
                var a = new DoubleAnimation
                {
                    From = from, To = 0,
                    Duration = new Duration(TimeSpan.FromMilliseconds(300)),
                    EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(a, el);
                Storyboard.SetTargetProperty(a, $"(UIElement.RenderTransform).(CompositeTransform.{prop})");
                var sb = new Storyboard();
                sb.Children.Add(a);
                sb.Begin();
            }
        }
        catch { }
    }

    /// <summary>Liquid pop-in: scales the element from slightly small to full
    /// size with a watery overshoot. Safe on elements that also drag.</summary>
    private void PopIn(FrameworkElement el, double from = 0.9, int ms = 300)
    {
        if (_reduceMotion) return;
        try
        {
            EnsureCT(el);
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            foreach (var prop in new[] { "ScaleX", "ScaleY" })
            {
                var a = new DoubleAnimation
                {
                    From = from, To = 1,
                    Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                    EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(a, el);
                Storyboard.SetTargetProperty(a, $"(UIElement.RenderTransform).(CompositeTransform.{prop})");
                var sb = new Storyboard();
                sb.Children.Add(a);
                sb.Begin();
            }
        }
        catch { }
    }

    /// <summary>Uniform scale about the centre. `from` null animates from the
    /// element's current scale. Open and close pass mirrored values so the two
    /// read as one motion reversed.</summary>
    private void SwellScale(FrameworkElement el, double? from, double to, int ms)
    {
        // reduced motion: the resting state is unscaled, whichever leg this was
        if (_reduceMotion)
        {
            if (el.RenderTransform is CompositeTransform rest) { rest.ScaleX = 1; rest.ScaleY = 1; }
            return;
        }
        try
        {
            EnsureCT(el);
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            foreach (var prop in new[] { "ScaleX", "ScaleY" })
            {
                var a = new DoubleAnimation
                {
                    From = from, To = to,
                    Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(a, el);
                Storyboard.SetTargetProperty(a, $"(UIElement.RenderTransform).(CompositeTransform.{prop})");
                var sb = new Storyboard();
                sb.Children.Add(a);
                sb.Begin();
            }
        }
        catch { }
    }

    private void FadeOut(FrameworkElement el, int ms = 140)
    {
        if (el.Visibility != Visibility.Visible) return;
        FadeTo(el, 0, ms, collapseAtEnd: true);
    }

    // =======================================================================
    // Connected card → page transition (C3). The page is a Win2D canvas and
    // cannot be animated as a XAML element, so MorphCard stands in for it: it
    // starts on the activated card's bounds, travels to the page bounds, and
    // fades out onto the live surface — and runs in reverse when the gallery
    // comes back. Only the frame and fill morph; the card's contents are
    // deliberately absent so the aspect stretch between a 188x134 card and a
    // full page never shows.
    // =======================================================================
    private Rect _morphSource;              // last activated card, in CanvasArea space
    private Color _morphAccent = Colors.Gray;
    private int _morphVer;

    /// <summary>Bounds of an element in CanvasArea coordinates, or null when it
    /// is not laid out. Must be read while the element is still visible.</summary>
    private Rect? BoundsInCanvas(FrameworkElement? el)
    {
        if (el == null || el.ActualWidth <= 0 || el.ActualHeight <= 0) return null;
        try
        {
            var p = el.TransformToVisual(CanvasArea).TransformPoint(new Point(0, 0));
            return new Rect(p.X, p.Y, el.ActualWidth, el.ActualHeight);
        }
        catch { return null; }
    }

    private Rect PageBounds() => new(0, 0, CanvasArea.ActualWidth, CanvasArea.ActualHeight);

    /// <summary>Grows the activated card into the page and remembers it as the
    /// anchor for the return leg.</summary>
    private void MorphCardToPage(Rect? source, Color accent)
    {
        if (source is not Rect r) return;
        _morphSource = r;
        _morphAccent = accent;
        if (_reduceMotion) return;
        RunMorph(r, PageBounds(), 340);
    }

    /// <summary>Return leg: the page contracts onto the card it was opened from.</summary>
    private void MorphPageToCard()
    {
        if (_reduceMotion || _morphSource.Width <= 0) return;
        RunMorph(PageBounds(), _morphSource, 260);
    }

    // The placeholder RESTS at `to`, and the transform starts it on `from`, so
    // scale 1 / translate 0 is always the finished frame in both directions.
    private void RunMorph(Rect from, Rect to, int ms)
    {
        if (from.Width <= 0 || from.Height <= 0 || to.Width <= 0 || to.Height <= 0) return;
        int ver = ++_morphVer;
        try
        {
            Canvas.SetLeft(MorphCard, to.X);
            Canvas.SetTop(MorphCard, to.Y);
            MorphCard.Width = to.Width;
            MorphCard.Height = to.Height;
            MorphCard.BorderBrush = new SolidColorBrush(_morphAccent);
            MorphCard.RenderTransformOrigin = new Point(0, 0);
            EnsureCT(MorphCard);
            MorphHost.Opacity = 1;
            MorphHost.Visibility = Visibility.Visible;

            foreach (var (prop, start) in new[]
                     {
                         ("ScaleX", from.Width / to.Width), ("ScaleY", from.Height / to.Height),
                         ("TranslateX", from.X - to.X),     ("TranslateY", from.Y - to.Y)
                     })
                MorphTrack(prop, start, prop[0] == 'S' ? 1 : 0, ms);

            // opaque through most of the travel, then hand over to the canvas
            var fade = new DoubleAnimation
            {
                From = 1, To = 0,
                BeginTime = TimeSpan.FromMilliseconds(ms * 0.55),
                Duration = new Duration(TimeSpan.FromMilliseconds(ms * 0.45)),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(fade, MorphHost);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(fade);
            sb.Completed += (_, _) => { if (_morphVer == ver) MorphHost.Visibility = Visibility.Collapsed; };
            sb.Begin();
        }
        catch { MorphHost.Visibility = Visibility.Collapsed; }
    }

    private void MorphTrack(string prop, double from, double to, int ms)
    {
        var a = new DoubleAnimation
        {
            From = from, To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(a, MorphCard);
        Storyboard.SetTargetProperty(a, $"(UIElement.RenderTransform).(CompositeTransform.{prop})");
        var sb = new Storyboard();
        sb.Children.Add(a);
        sb.Begin();
    }

    private void BarScroll_Wheel(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        int delta = e.GetCurrentPoint(sv).Properties.MouseWheelDelta;
        sv.ChangeView(sv.HorizontalOffset - delta, null, null);
        e.Handled = true;
    }

    // =======================================================================
    // Persistence / status
    // =======================================================================
    private void ScheduleSave() => ScheduleSave(navigationOnly: false);

    private void ScheduleSave(bool navigationOnly)
    {
        // Before the library is adopted — and forever, if the load failed — the
        // model in memory is a placeholder; never let it queue a write.
        if (!_libraryReady) return;
        if (!navigationOnly) _hasContentChange = true;
        // Settings are tiny and must not depend on the debounced multi-MB library
        // write landing: mirror them now, so closing, crashing or another instance
        // clobbering library.json cannot lose them. No-ops unless one changed.
        LibraryStore.PersistSettings(_library);
        // Finding 10 (orchestrator default 1): the debounce restarts on every change,
        // so steady handwriting with no pause as long as the debounce never saved.
        // The wait is now the debounce OR what is left of a 10 s cap measured from
        // the first unsaved change, whichever is shorter.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        _pendingSinceTs ??= now;
        _lastChangeTs = now;
        _saveTimer.Stop();
        _saveTimer.Interval = AutosavePolicy.NextDelay(
            TimeSpan.FromSeconds(Math.Clamp(_library.AutosaveSeconds, 0.5, 10)),
            System.Diagnostics.Stopwatch.GetElapsedTime(_pendingSinceTs.Value, now));
        _saveTimer.Start();
    }

    /// <summary>Speed round 2, step 1 (F5; owner ruling 2026-11-30): the autosave
    /// timer waits for a 600 ms quiet window on the canvas and dial, bounded by the
    /// 10 s cap measured from <see cref="_pendingSinceTs"/>. Explicit SaveNow calls
    /// (page switch, close, session end, import) keep saving immediately.</summary>
    private void OnSaveTimerTick()
    {
        _saveTimer.Stop();
        // 78.3: whatever throws here, the timer is never left stopped with work unsaved.
        AutosavePolicy.RunTick(
            () =>
            {
                if (_pendingSinceTs is not long sinceTs) return TimeSpan.Zero;
                long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
                long nowMs = AutosavePolicy.TimestampToMs(nowTs);
                long firstUnsavedMs = AutosavePolicy.TimestampToMs(sinceTs);
                long lastChangeMs = _lastChangeTs is long changeTs && changeTs >= sinceTs
                    ? AutosavePolicy.TimestampToMs(changeTs)
                    : firstUnsavedMs;
                long debounceMs = (long)Math.Round(Math.Clamp(_library.AutosaveSeconds, 0.5, 10) * 1000.0);
                return AutosavePolicy.QuietDelay(
                    nowMs, AutosavePolicy.LastInputMs, firstUnsavedMs, debounceMs, lastChangeMs);
            },
            wait =>
            {
                _saveTimer.Interval = wait;
                _saveTimer.Start();
            },
            () => SaveNow(),
            ex => LibraryStore.LogProblemOnce("autosave tick", $"an autosave did not run to its end, it is tried again: {ex.GetType().Name}: {ex.Message}"));
    }

    // ---- Windows logoff / shutdown (finding 10, orchestrator default 1) -------

    /// <summary>Runs on the UI thread, from the subclass procedure. The decision is
    /// <see cref="SessionEnd.Decide"/>; this is the wiring.</summary>
    private void OnSessionEndMessage(uint message, long wParam)
    {
        bool prevClosing = _closingOrSessionEnd;
        _closingOrSessionEnd = true;
        try
        {
            switch (SessionEnd.Decide(message, wParam))
            {
                case SessionEndAction.SaveLibrary:
                    // WM_QUERYENDSESSION: the session may still be cancelled, so the
                    // recording is left running; the notes are written now.
                    SaveNow(allowNotice: false);
                    LibraryStore.Flush();
                    break;
                case SessionEndAction.EndSession:
                    // WM_ENDSESSION, wParam set: the process can be killed as soon as
                    // this returns. Drop any queued status lines, finish a running
                    // recording, then save what is still unsaved (the commit itself is one such change).
                    // Follow-up (screen step 9): SessionEnd.Finish runs the save and the
                    // flush whether or not the recording step threw.
                    _sessionEnding = true;
                    _statusQueue.Clear();
                    _windowClosing = true;   // round 8 (Argon F12): a notice dialog the session end tears down is not dismissed
                    SessionEnd.Finish(
                        () => CommitRecordingForShutdown(StopReason.SessionEnd, 2000),
                        () => SessionEnd.NeedsSave(_pendingSinceTs != null, _hasContentChange, Surface.HasUnsavedFlushChange, LibraryStore.WriteError != null),
                        () => SaveNow(allowNotice: false),
                        LibraryStore.Flush);
                    break;
            }
        }
        catch (Exception ex)
        {
            LibraryStore.LogNote($"session end ({message:X}): the save failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _closingOrSessionEnd = prevClosing;
        }
    }

    /// <summary>ShutdownBlockReason, registered only while a library write is in
    /// flight. Re-reads the state each call, so racing notifications cannot leave
    /// the reason up after the last write has landed.
    ///
    /// <para>Round 2: the "write over" notification arrives on LibraryStore's writer
    /// thread, and ShutdownBlockReasonCreate/Destroy are documented to work only on
    /// the thread that created the window, so off the UI thread the call is posted to
    /// the window's dispatcher instead of being made here. The last reading wins:
    /// each posted call asks LibraryStore.WriteInFlight again when it runs.</para></summary>
    private void OnLibraryWriteInFlight(bool _)
    {
        if (_sessionEnd == null) return;
        // Round 3: the inline-or-post decision is UiThreadCall.Dispatch (driven by the harness with a fake dispatcher)
        UiThreadCall.Dispatch(DispatcherQueue.HasThreadAccess,
            () => _sessionEnd?.SetBlocked(() => LibraryStore.WriteInFlight),
            work => DispatcherQueue.TryEnqueue(() => work()));
    }

    /// <summary>§56: <paramref name="releasing"/> is true only where every live
    /// text box is about to be torn down (a page switch, the window closing), so
    /// the flush may drop an EDITED box's trailing empty paragraphs. One flush,
    /// not a releasing flush followed by an ordinary one.</summary>
    private void SaveNow(bool releasing = false, bool allowNotice = true)
    {
        if (!_libraryReady) return;
        // round 8 (59.61): a release never raises a box's LostFocus, so a box THIS PAGE VISIT made
        // (the Text tool's, or a paste's) that is empty NOW is discarded here, as LostFocus would
        // have done it. NOT "empty when first reached": a Text-tool box is reached after its first
        // key, so that baseline is never empty (the first round 8 attempt's rule, 59.61). A box that
        // was on the page when it was loaded is kept, emptied by hand or not (open question 59.67).
        if (releasing) { try { Surface.DiscardEmptyBoxesOnRelease(); } catch { } }   // never lets the save fail
        // Audit 20.10: if a text flush throws (e.g. disposed COM RichEdit pointer),
        // log it once to crash.log but STILL save the library so an exit or close
        // never discards the user's unsaved notes. If one box throws, the rest of the
        // page still flushes; when saving outside close/shutdown, tell the user once per page.
        var pageId = _curPage?.Id ?? Guid.Empty;
        bool flushOk = true;
        bool saved = false;
        TextFlushSafety.FlushAndSave(
            () => Surface.FlushTexts(releasing),
            () => saved = LibraryStore.Save(_library),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed, the save itself goes on: {ex.GetType().Name}: {ex.Message}"),
            ok => flushOk = ok);
        if (AutosavePolicy.ShouldClearUnsaved(saved))
        {
            _pendingSinceTs = null;   // everything up to here is in the write that was just queued
            _hasContentChange = false;
            Surface.ClearUnsavedFlushChange();
        }
        else
        {
            _pendingSinceTs = AutosavePolicy.PendingAfterFailedSave(_pendingSinceTs, System.Diagnostics.Stopwatch.GetTimestamp());
        }
        // Audit 20.10 (R4 & R3): evaluate TextFlushFailed first with WriteError state so a failed
        // save shows ONLY the write error (never "Everything else was saved.") without counting the
        // page as told; when WriteError is clear, any RepairNotice or ConflictWarning waits behind
        // the hold in _statusQueue instead of being overwritten unseen.
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice);
        // A save that had to repair the model, or could not serialise it, says so
        // here, on the UI thread, in the same breath - not up to 20 s later when
        // the sync timer polls, which a close would never reach. SaveNow also runs
        // while the window closes, when a status line may already be gone.
        try { ReportStorageProblems(); } catch { }
    }

    private void NotifyTextFlushOutcome(Guid pageId, bool flushSucceeded, bool allowNotice)
    {
        bool writeErrorActive = LibraryStore.WriteError != null;
        bool shouldNotify = _textFlushNotice.RecordOutcome(
            pageId, flushSucceeded, allowNotice && !_closingOrSessionEnd, writeErrorActive);
        if (flushSucceeded)
        {
            TextFlushNoticePolicy.DispatchNotice(
                DispatcherQueue.HasThreadAccess,
                () => _closingOrSessionEnd,
                () =>
                {
                    var next = _statusQueue.ReleaseHoldForPage(pageId, DateTime.UtcNow, _closingOrSessionEnd);
                    if (next != null) DisplayQueuedStatusEntry(next);
                },
                work => DispatcherQueue.TryEnqueue(() => work()));
            return;
        }
        if (!shouldNotify) return;
        TextFlushNoticePolicy.DispatchNotice(
            DispatcherQueue.HasThreadAccess,
            () => _closingOrSessionEnd,
            () =>
            {
                if (LibraryStore.WriteError != null)
                {
                    _textFlushNotice.UntellPage(pageId);
                    return;
                }
                var now = DateTime.UtcNow;
                var entry = new StatusEntry(
                    Loc.T(TextFlushNoticePolicy.MessageKey),
                    StatusSeverity.Serious,
                    Kind: StatusEntryKind.TextFlushFailed,
                    PageId: pageId);
                var res = _statusQueue.Submit(entry, now, _closingOrSessionEnd);
                if (res.Outcome == StatusSubmitOutcome.ShownNow && res.ToShow != null)
                {
                    if (DisplayStatusEntry(res.ToShow))
                        _textFlushNotice.RecordNoticeShown(pageId, now);
                    else
                    {
                        _statusQueue.DismissCurrent();
                        _textFlushNotice.UntellPage(pageId);
                    }
                }
                else if (res.Outcome == StatusSubmitOutcome.Dropped)
                {
                    _textFlushNotice.UntellPage(pageId);
                }
            },
            work => DispatcherQueue.TryEnqueue(() => work()));
    }

    private void NotifyTextFlushStopped(Guid pageId)
    {
        if (!_textFlushNotice.RecordStopped(!_closingOrSessionEnd)) return;
        TextFlushNoticePolicy.DispatchNotice(
            DispatcherQueue.HasThreadAccess,
            () => _closingOrSessionEnd,
            () =>
            {
                var now = DateTime.UtcNow;
                var entry = new StatusEntry(
                    Loc.T(TextFlushNoticePolicy.StoppedMessageKey),
                    StatusSeverity.Serious,
                    Kind: StatusEntryKind.TextFlushStopped,
                    PageId: pageId);
                var res = _statusQueue.Submit(entry, now, _closingOrSessionEnd);
                if (res.Outcome == StatusSubmitOutcome.ShownNow && res.ToShow != null)
                {
                    if (DisplayStatusEntry(res.ToShow))
                        _textFlushNotice.RecordStoppedShown(pageId, now);
                    else
                        _statusQueue.DismissCurrent();
                }
            },
            work => DispatcherQueue.TryEnqueue(() => work()));
    }

    private bool TryFlushSurfaceTexts(string context, bool releasing = false, bool notify = true, bool stopOnFail = false)
    {
        var pageId = _curPage?.Id ?? Guid.Empty;
        return TextFlushSafety.TryFlush(
            () => Surface.FlushTexts(releasing),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed ({context}): {ex.GetType().Name}: {ex.Message}"),
            notify ? ok =>
            {
                if (!ok && stopOnFail) NotifyTextFlushStopped(pageId);
                else NotifyTextFlushOutcome(pageId, ok, allowNotice: true);
            } : null);
    }

    /// <summary>A soft delete that could not be filed in the trash is ABORTED,
    /// not committed — say so, rather than leaving the user thinking it worked.</summary>
    private void ReportDeleteFailed(string name)
    {
        _textFlushNotice.ClearDepartureTokens();
        ShowProblem($"“{name}” was NOT deleted: the trash could not be written " +
                    $"({LibraryStore.TrashError ?? "unknown error"}). Nothing was removed.");
    }

    // Saving happens on a worker thread, so failures are reported by polling
    // rather than thrown at the caller.
    private string? _shownWriteError, _shownConflict, _shownRepair;
    private DateTime _shownWriteErrorAt;

    private void ReportStorageProblems()
    {
        // The save repaired invalid numbers in the model (or loaded a library that
        // carried them). Latch ONLY if the line was shown or queued (never dropped).
        var rn = LibraryStore.RepairNotice;
        if (rn != null && rn != _shownRepair && ShowProblem(rn.Replace("\n", " ")))
            _shownRepair = rn;
        var we = LibraryStore.WriteError;
        if (we != null)
        {
            // While this is set, NOTHING the user types is reaching library.json.
            // Announcing it once would let the status bar fade after a few seconds
            // and leave the app looking healthy for the rest of the session, so
            // the warning is repeated for as long as the condition lasts.
            if ((we != _shownWriteError ||
                 DateTime.UtcNow - _shownWriteErrorAt > TimeSpan.FromSeconds(60)) &&
                ShowWriteError(we.Replace("\n", " ")))
            {
                _shownWriteError = we;
                _shownWriteErrorAt = DateTime.UtcNow;
            }
            return;
        }
        _shownWriteError = null;
        var cw = LibraryStore.ConflictWarning;
        if (cw != null && cw != _shownConflict && ShowProblem(cw.Replace("\n", " ")))
            _shownConflict = cw;
    }

    private void ShowStatus(string message) => SubmitStatusEntry(new StatusEntry(message, StatusSeverity.Ordinary, Kind: StatusEntryKind.Ordinary));

    // §58.11 R1: the status line's one optional action, and the message it
    // belongs to. Replaced by the next message, cleared when the line fades.
    private Action? _statusAction;

    /// <summary>Audit 20.10 round 4a (R3): a serious status line (failure, refusal,
    /// or warning about the user's data), optionally with ONE action beside the message
    /// (§58.11 R1: "Show it" stays up for 6 s). Waits in FIFO order behind any active
    /// hold rather than being dropped. Returns true if shown or guaranteed to be shown.</summary>
    private bool ShowProblem(string message, string? actionLabel = null, Action? action = null) =>
        SubmitStatusEntry(new StatusEntry(message, StatusSeverity.Serious, actionLabel, action, StatusEntryKind.Serious));

    /// <summary>Audit 20.10 round 4a (R4): reports <c>LibraryStore.WriteError</c>. If
    /// <c>Status.TextFlushFailed</c> ("Everything else was saved.") is currently on screen,
    /// replaces it at once and untells that page.</summary>
    private bool ShowWriteError(string message) =>
        SubmitStatusEntry(new StatusEntry(message, StatusSeverity.Serious, Kind: StatusEntryKind.WriteError));

    private bool SubmitStatusEntry(StatusEntry entry)
    {
        var now = DateTime.UtcNow;
        var res = _statusQueue.Submit(entry, now, _closingOrSessionEnd);
        foreach (var invalidatedPage in res.InvalidatedPageIds)
            _textFlushNotice.UntellPage(invalidatedPage);
        if (entry.Kind == StatusEntryKind.WriteError)
            _textFlushNotice.OnWriteErrorDetected(now);
        if (res.Outcome == StatusSubmitOutcome.Dropped) return false;
        if (res.Outcome == StatusSubmitOutcome.Queued) return true;
        if (res.ToShow == null) return false;
        if (!DisplayStatusEntry(res.ToShow))
        {
            _statusQueue.DismissCurrent();
            return false;
        }
        return true;
    }

    private bool DisplayQueuedStatusEntry(StatusEntry? next)
    {
        while (next != null)
        {
            if (next.Kind == StatusEntryKind.TextFlushFailed && LibraryStore.WriteError != null)
            {
                _textFlushNotice.UntellPage(next.PageId);
                next = _statusQueue.OnTimerElapsed(DateTime.UtcNow, _closingOrSessionEnd);
                continue;
            }
            if (DisplayStatusEntry(next))
            {
                if (next.Kind == StatusEntryKind.TextFlushFailed)
                    _textFlushNotice.RecordNoticeShown(next.PageId, DateTime.UtcNow);
                else if (next.Kind == StatusEntryKind.TextFlushStopped)
                    _textFlushNotice.RecordStoppedShown(next.PageId, DateTime.UtcNow);
                return true;
            }
            if (next.Kind == StatusEntryKind.TextFlushFailed)
                _textFlushNotice.UntellPage(next.PageId);
            next = _statusQueue.OnTimerElapsed(DateTime.UtcNow, _closingOrSessionEnd);
        }
        return false;
    }

    private bool DisplayStatusEntry(StatusEntry entry)
    {
        try
        {
            ShowStatusCore(entry.Message, entry.ActionLabel, entry.Action, entry.Duration);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ShowStatusCore(string message, string? actionLabel, Action? action, TimeSpan? duration = null)
    {
        StatusText.Text = message;
        bool withAction = action != null && !string.IsNullOrEmpty(actionLabel);
        _statusAction = withAction ? action : null;
        // §59.1: the label is a TextBlock with its OWN foreground rather than a
        // string. A string content takes the HyperlinkButton template's
        // theme-resource foreground, which changes per visual state and was
        // measured at 1.77:1 on screen; an explicit Foreground on the TextBlock
        // outranks the inherited one in every state. The automation name is set
        // explicitly so UIA still reads "Show it".
        StatusAction.Content = withAction ? new TextBlock { Text = actionLabel } : null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StatusAction, withAction ? actionLabel : "");
        StatusAction.Visibility = withAction ? Visibility.Visible : Visibility.Collapsed;
        PaintStatusLine();
        // slide-fade entrance instead of an instant text swap (#anim-roadmap)
        if (StatusPlate.Visibility != Visibility.Visible || StatusPlate.Opacity < 0.99)
            FadeIn(StatusPlate, 150, pop: false, slideY: 10);
        _statusTimer.Stop();
        _statusTimer.Interval = duration ?? TimeSpan.FromSeconds(withAction ? 6 : 3);
        _statusTimer.Start();
    }

    /// <summary>§59.1 (TODO 8.19): EVERY COLOUR ON THE STATUS LINE, RESOLVED
    /// AGAINST THE PLATE IT IS DRAWN ON.
    ///
    /// <para>The plate is <see cref="PageTheme.StatusPlate"/> (the page-derived
    /// panel fill), the words <see cref="PageTheme.StatusInk"/> and the action
    /// <see cref="PageTheme.StatusAction"/> - both judged against that plate
    /// and held to 4.5:1 by <c>tools/PanelProof</c> section 12 over every
    /// shipped paper, both app themes and every accent preset. Nothing here
    /// reads the app theme: the old <c>{ThemeResource InkBrush}</c> is what put
    /// #F4F2EC on a #FAF9F5 page.</para>
    ///
    /// <para>The element theme follows the PLATE, so the HyperlinkButton's own
    /// pointer-over fill is the one <see cref="PageTheme.HoverOver"/> assumed
    /// when the action colour was resolved.</para>
    ///
    /// <para>Run on every message (so a changed accent is always current) and on
    /// <see cref="PageTheme.Changed"/> (a page turn under a message that is
    /// still up).</para></summary>
    private void PaintStatusLine()
    {
        try
        {
            StatusPlateFill.Background = new SolidColorBrush(PageTheme.StatusPlate);
            StatusText.Foreground = new SolidColorBrush(PageTheme.StatusInk);
            if (StatusAction.Content is TextBlock label)
                label.Foreground = new SolidColorBrush(PageTheme.StatusAction);
            StatusPlate.RequestedTheme = PageTheme.PanelIsDark ? ElementTheme.Dark : ElementTheme.Light;
        }
        catch { }
    }

    private void StatusAction_Click(object sender, RoutedEventArgs e)
    {
        var act = _statusAction;
        _statusAction = null;
        StatusAction.Visibility = Visibility.Collapsed;
        _statusQueue.DismissCurrent();
        act?.Invoke();
        if (!_statusQueue.HasCurrent)
        {
            var next = _statusQueue.OnTimerElapsed(DateTime.UtcNow, _closingOrSessionEnd);
            if (next != null) DisplayQueuedStatusEntry(next);
        }
    }

    // =======================================================================
    // Theme
    // =======================================================================
    private bool _uiReady;

    // "System" theme follows Windows' light/dark preference; there is no direct
    // boolean API at this OS floor, so use the well-known background-luminance check.
    private bool SystemPrefersDark()
    {
        try
        {
            var bg = (_uiSettings ?? new Windows.UI.ViewManagement.UISettings())
                .GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return bg.R + (int)bg.G + bg.B < 384;
        }
        catch { return true; }
    }

    // =======================================================================
    // The page-derived palette (CONCEPTS-REF-2026-08-07 §0/§6/§7)
    //
    // Quill's chrome is NOT a light theme and a dark theme. Every custom-drawn
    // surface - the dial, the pen row, the value popover, the floating bars, the
    // export and objects windows - reads Quill.Services.PageTheme, and PageTheme
    // derives its whole palette from ONE colour: the ground. A blue page gives
    // blue chrome, a kraft page gives brown chrome. Light and dark fall out of
    // the ground's luminance rather than being picked.
    //
    // Nothing else in the app may call PageTheme.SetGround. This is the only
    // place that knows what the ground currently is, so it is the only place
    // allowed to say so.
    // =======================================================================

    /// <summary>The ONE read of the paper ground table. A texture is a ground
    /// plus grain and only the GROUND feeds the derivation, so this deliberately
    /// never looks at the grain. Kept as a single call site because the textures
    /// are being rebuilt on another branch: if that table is renamed, exactly
    /// one line here changes.</summary>
    private static Color PaperGround(NotePage page) => PaperTextures.Ground(page);

    /// <summary>The colour the whole shell derives from.
    ///
    /// <para>ThemeSource "Page": the ACTIVE PAGE's effective ground - the fixed
    /// colour of its paper for Blueprint / Brown / Darkprint, its own background
    /// otherwise. With no page open (gallery, startup) it uses the LAST page's
    /// ground, so the gallery stays continuous with the page you came from.
    /// Falling through to the Manual branch there was wrong: Theme defaults to
    /// "Dark", so a Page-mode user who never opened Settings got a dark gallery
    /// and a dark startup flash from a choice they never made.</para>
    ///
    /// <para>ThemeSource "Manual": the ground the user pinned, expressed as the
    /// colour the root actually paints under that choice - including OLED black,
    /// so pinning Dark with OLED on gives the chrome the true black ground it is
    /// really sitting on rather than a near-black one it is not.</para></summary>
    /// <summary>The last page's ground, remembered so the gallery can keep
    /// deriving after the page closes. Null until a page has been opened once.</summary>
    private Color? _lastPageGround;

    private Color ResolveGround()
    {
        if (_library.ThemeSource == "Page")
        {
            if (_curPage != null)
            {
                var g = PaperGround(_curPage);
                _lastPageGround = g;
                return g;
            }
            // gallery / startup: the page we came from, if there was one
            if (_lastPageGround is { } last) return last;
        }
        bool dark = _library.Theme == "System" ? SystemPrefersDark() : _library.Theme == "Dark";
        return dark
            ? (_library.OledBlack ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 0x0F, 0x0E, 0x10))
            : Color.FromArgb(255, 0xF7, 0xF6, 0xF1);
    }

    /// <summary>Whether the shell is on its dark resolution. Answered by
    /// PageTheme's own threshold and never by a second one: ColorUtil.IsDark
    /// averages the raw bytes and puts Brown Paper on the LIGHT side, and Brown
    /// Paper is one of the three cases §7 calls out as dark with white text.
    /// Two thresholds would mean the WinUI controls and the custom chrome
    /// disagreed about the same page.</summary>
    private bool ResolvedDark() => PageTheme.Luminance(ResolveGround()) < 0.5;

    // The theme ApplyTheme last committed. ApplyTheme rebuilds the tree, the pen
    // strip, the calc history, the gallery and the canvas, so calling it on every
    // page turn would rebuild the whole UI each time the user flips a page. This
    // is the gate: re-derive cheaply, and only apply when the answer CHANGED.
    private bool? _appliedDark;

    // The colour picker calls back on EVERY drag frame, so pushing the ground
    // straight through would re-derive the palette and repaint every custom
    // surface dozens of times a second while the user scrubs. Coalesce.
    private DispatcherTimer? _groundTimer;

    /// <summary>§24: the PAGE ground the chrome bars were last painted for.
    ///
    /// <para>Separate from <see cref="_lastPageGround"/>, which remembers a
    /// ground so the GALLERY can keep deriving after the page closes. This one
    /// exists to answer a different question: did the paper move without the
    /// shell's ground moving with it? Under the default ThemeSource = "Manual"
    /// that is EVERY paper change, and it is the exact case
    /// <c>PageTheme.Changed</c> cannot see.</para></summary>
    private Color? _pushedPageGround;

    /// <summary>Re-points <see cref="PageTheme"/> at whatever the ground is now.
    /// Call after anything that can move it: page open, page switch, background
    /// change, paper change, theme-source change.
    ///
    /// <para>Discrete events (opening a page, picking a paper) pass
    /// <paramref name="immediate"/> so a new page never shows for a frame under
    /// the old page's chrome. Continuous ones (dragging the background picker)
    /// do not, and are coalesced onto one tick.</para></summary>
    private void SyncThemeToPage(bool immediate = false)
    {
        if (immediate)
        {
            _groundTimer?.Stop();
            PushGround();
            return;
        }
        if (_groundTimer == null)
        {
            _groundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _groundTimer.Tick += (_, _) => { _groundTimer!.Stop(); PushGround(); };
        }
        _groundTimer.Stop();
        _groundTimer.Start();
    }

    /// <summary>Hands the current ground to <see cref="PageTheme"/> and, only if
    /// that flipped the shell between its light and dark resolutions, rebuilds
    /// the WinUI side with it.
    ///
    /// <para>The two halves are separate on purpose. Moving from a blue page to a
    /// brown one repaints every custom surface (through PageTheme.Changed) but
    /// must NOT rebuild the tree, the gallery and the pen strip: those read WinUI
    /// theme resources, which did not move, and rebuilding them on every page
    /// turn is the cost ApplyTheme's gate has always existed to avoid.</para></summary>
    private void PushGround()
    {
        // §27: THE PAGE IS PUBLISHED HERE, ALONGSIDE THE SHELL, AND THIS IS THE
        // ONLY PLACE THAT DOES IT.
        //
        // PageTheme.Panel is derived from the PAGE now, and a panel's ground is
        // read from static factories (BottomMenu.Plate, SettingsWindow.PanelFill)
        // that have no page in reach - so unlike §24's chrome, which reads the
        // page at each call site, the panels need it published. Without this line
        // PageTheme.PageGround never leaves its #FAFAFA construction default and
        // every panel in the app is a fixed light grey whatever paper is up.
        //
        // ONE call, not two: SetGrounds raises Changed at most once for the pair,
        // so a page turn under ThemeSource = "Page" - which moves both - still
        // costs one repaint rather than two.
        //
        // The shell is resolved FIRST and is the no-page fallback, rather than
        // letting PagePlate.Ground(null) supply it. That overload falls back to
        // PageTheme.Ground, which at this instant is still the ground we are
        // about to replace - so in the gallery, where _curPage is null, taking it
        // would publish the PREVIOUS shell colour as the page and leave every
        // panel one theme change behind.
        var shellGround = ResolveGround();
        var pageGround = _curPage == null ? shellGround : PagePlate.Ground(_curPage);
        // idempotent; raises Changed only on a real move of either ground
        bool raised = PageTheme.SetGrounds(shellGround, pageGround);
        if (_appliedDark != PageTheme.IsDark) ApplyTheme();
        // 17.19, and §24 has only widened it: the dial's plates come from THE
        // PAGE, not from the shell - and those two part company the moment
        // ThemeSource is "Manual", which is the default. On a pinned theme the
        // line above is a no-op for every paper change, PageTheme.Changed never
        // fires, and the dial would keep whichever plate it had when the shell
        // was last rebuilt. PushGround is the one funnel every paper, background
        // and theme change already runs through - SetPagePaper's comment calls it
        // "single entry point, so the theme re-derive can never be forgotten" -
        // so the repaint goes here rather than at the four call sites that
        // would each have to remember it. Refresh is a dumb re-render of shared
        // state and never writes any, so a double call after a real ground move
        // costs a repaint and nothing else.
        _toolWheel?.Refresh();

        // §24: THE CHROME BARS NEED THE SAME, AND FOR THE SAME REASON. Their
        // §17.2 plates are the page's colour now, so they are stale under exactly
        // the condition PageTheme.Changed cannot report - a paper that moved
        // while the shell's ground stood still. Without this the bars keep the
        // PREVIOUS paper's plate until something else invalidates them, which is
        // invisible to any test that changes paper before opening the chrome.
        //
        // GUARDED, unlike the dial's. ToolWheel.Refresh is a re-render;
        // ChromeBars.Refresh rebuilds both clusters, re-measures the inset and
        // repaints four panes, and it is ALREADY subscribed to PageTheme.Changed
        // - which has run synchronously inside SetGrounds by the time we get
        // here. So this fires only in the case that subscription cannot see, and
        // a page turn does not pay for two rebuilds.
        //
        // §27 SHRANK THAT CASE ALMOST TO NOTHING, and the guard is rewritten to
        // say so honestly. It used to test "did the SHELL stand still?", because
        // a paper change under ThemeSource = "Manual" moved nothing PageTheme
        // could see. It moves PageGround now, so SetGrounds raises Changed and
        // the subscription has already done the work - which is exactly what its
        // return value reports. Testing `raised` instead of `shellMoved` is
        // therefore the same guard asking the question that is now decidable,
        // and it stops a paper change costing two full ChromeBars rebuilds.
        //
        // It is NOT deleted: _curPage can be null (gallery, startup) or throw,
        // in which case PagePlate.Ground falls back to the shell's ground and
        // the page genuinely did not move for PageTheme even though the bars'
        // §17.2 plates did.
        try
        {
            if (!raised && _pushedPageGround != pageGround) _chromeBars?.Refresh();
            _pushedPageGround = pageGround;
        }
        catch { }
    }

    // Code-built UI captures its strings at build time exactly the way it
    // captures theme colours, so a language change has to repaint the same set of
    // surfaces ApplyTheme does. Anything still declared in XAML stays English
    // until it is extracted.
    private void ApplyLanguage()
    {
        Loc.SetLanguage(_library.Language);
        if (!_uiReady) return;
        try
        {
            BuildTree();
            SyncPenStrip();
            ApplyKeyPreset();   // the F1 sheet is built from localized labels
            if (GalleryPanel.Visibility == Visibility.Visible) BuildGallery();
            Surface.Refresh();
        }
        catch { }
        var name = Loc.Languages.FirstOrDefault(l => l.Tag == Loc.Current).Name ?? Loc.Current;
        ShowStatus(Loc.T("Status.LanguageChanged", name));
    }

    private void ApplyTheme()
    {
        // The palette first: everything rebuilt below - the floating bars, the
        // settings panel, the dial - reads PageTheme, so it has to be pointing
        // at the right ground already or they all rebuild from the old one. This
        // also covers every MANUAL route in (the theme combo, the sun/moon pill,
        // the OLED toggle), none of which goes through SyncThemeToPage.
        //
        // §27: BOTH grounds here too. SetGround alone would leave PageGround at
        // whatever it last held, which is right on the PushGround path (that call
        // has just set it) and wrong on the manual routes, where ApplyTheme can
        // be the first thing to touch PageTheme after a page opened - leaving
        // every panel derived from the previous page, or from the #FAFAFA
        // default if there was no previous page. Same no-page fallback as
        // PushGround's, and for the same reason.
        var applyShell = ResolveGround();
        PageTheme.SetGrounds(applyShell, _curPage == null ? applyShell : PagePlate.Ground(_curPage));
        bool dark = PageTheme.IsDark;
        _appliedDark = dark;   // the anti-thrash baseline SyncThemeToPage compares against
        ApplyOledBlack(dark && _library.OledBlack);
        // with a live Mica/acrylic backdrop the root goes translucent so the
        // desktop reads through; OLED black and reduced transparency stay opaque
        bool translucentRoot = _backdropActive && !_reduceTransparency && !(dark && _library.OledBlack);
        RootGrid.Background = new SolidColorBrush(dark
            ? (translucentRoot ? Color.FromArgb(0xD0, 0x0F, 0x0E, 0x10)
               : _library.OledBlack ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 0x0F, 0x0E, 0x10))
            : (translucentRoot ? Color.FromArgb(0xD0, 0xF7, 0xF6, 0xF1) : Color.FromArgb(255, 0xF7, 0xF6, 0xF1)));
        RootGrid.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        UpdateThemeToggle(dark);
        ApplyTitleBarColors(dark);
        // Code-built UI (gallery cards, tree, pen strip, calc history) captures
        // theme colours at build time and doesn't react to RequestedTheme — the
        // "half the UI stays in the old theme" bug. Rebuild those surfaces.
        if (_uiReady)
        {
            try
            {
                BuildTree();
                SyncPenStrip();
                RefreshCalcHistory();
                _settingsWin?.Refresh();   // the floating panel captures colours at build time too
                _chromeBars?.Refresh();    // ...and so do the two floating bars
                if (GalleryPanel.Visibility == Visibility.Visible) BuildGallery();
                Surface.Refresh();
            }
            catch { }
        }
    }

    // Pure-black dark theme for OLED displays (#32-batch2): mutates the Default
    // (dark) theme dictionary's brushes in place, the same trick ApplyLiquidness uses.
    private void ApplyOledBlack(bool on)
    {
        try
        {
            if (Application.Current.Resources.ThemeDictionaries.TryGetValue("Default", out var d) &&
                d is ResourceDictionary rd)
            {
                if (rd["SurfaceBrush"] is SolidColorBrush s)
                    s.Color = on ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 0x0F, 0x0E, 0x10);
                if (rd["CardBrush"] is AcrylicBrush a)
                {
                    a.TintColor = on ? Color.FromArgb(255, 0x08, 0x08, 0x0A) : Color.FromArgb(255, 0x1A, 0x19, 0x1D);
                    a.FallbackColor = on ? Color.FromArgb(0xE6, 0x02, 0x02, 0x03) : Color.FromArgb(0xCC, 0x15, 0x14, 0x1A);
                }
                if (rd["CardBrushFloat"] is AcrylicBrush f)
                {
                    f.TintColor = on ? Color.FromArgb(255, 0x06, 0x06, 0x08) : Color.FromArgb(255, 0x1A, 0x19, 0x1D);
                    f.FallbackColor = on ? Color.FromArgb(0xE0, 0x02, 0x02, 0x03) : Color.FromArgb(0xC4, 0x15, 0x14, 0x1A);
                }
            }
        }
        catch { }
    }

    // ---- Apple-style sun/moon theme pill (#48) ----
    private void ThemeToggle_Tapped(object sender, TappedRoutedEventArgs e)
        => Theme_Click(sender, new RoutedEventArgs());

    private void UpdateThemeToggle(bool dark)
    {
        try
        {
            // the knob covers the INACTIVE side: light mode shows the sun
            // (knob sits right, over the moon), dark mode shows the moon.
            var a = new DoubleAnimation
            {
                To = dark ? 0.0 : 30.0,
                Duration = new Duration(TimeSpan.FromMilliseconds(280)),
                EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(a, ThemeKnobTT);
            Storyboard.SetTargetProperty(a, "X");
            var sb = new Storyboard();
            sb.Children.Add(a);
            sb.Begin();
        }
        catch { }
    }

    // Windows accessibility preferences (#glass-roadmap): when the user turns
    // off "Transparency effects" or "Animation effects" system-wide, the app
    // respects that instead of overriding it.
    private bool _reduceTransparency;
    private bool _reduceMotion;
    private Windows.UI.ViewManagement.UISettings? _uiSettings;

    private void HookAccessibilitySettings()
    {
        try
        {
            var ui = new Windows.UI.ViewManagement.UISettings();
            _reduceTransparency = !ui.AdvancedEffectsEnabled;
            _reduceMotion = !ui.AnimationsEnabled;
            // these callbacks arrive off the UI thread — marshal before touching brushes
            ui.AdvancedEffectsEnabledChanged += (s, _) => DispatcherQueue.TryEnqueue(() =>
            {
                _reduceTransparency = !s.AdvancedEffectsEnabled;
                ApplyLiquidness(_library.Liquidness);
            });
            // the changed-event only exists on Windows 10 2004+; older builds
            // still get the startup snapshot above
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                ui.AnimationsEnabledChanged += (s, _) => DispatcherQueue.TryEnqueue(() =>
                {
                    _reduceMotion = !s.AnimationsEnabled;
                    ApplyGlowMode();
                });
            ui.ColorValuesChanged += (s, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_library.Theme == "System") ApplyTheme();
            });
            _uiSettings = ui;   // keep the subscription alive
        }
        catch { }
    }

    // ---- liquid glass transparency (#48): retints the acrylic panels live.
    //      Two depth tiers: chrome (CardBrush) and floating docks (CardBrushFloat),
    //      the latter noticeably clearer, both driven by the one Liquidness dial. ----
    private void ApplyLiquidness(double v)
    {
        v = Math.Clamp(v, 0, 1);
        try
        {
            foreach (var key in new object[] { "Light", "Default" })
            {
                if (!Application.Current.Resources.ThemeDictionaries.TryGetValue(key, out var dict) ||
                    dict is not ResourceDictionary rd) continue;
                if (rd["CardBrush"] is AcrylicBrush a)
                {
                    if (_reduceTransparency) { a.TintOpacity = 0.96; a.TintLuminosityOpacity = 0.92; }
                    else
                    {
                        // aggressive curve so the glass genuinely reads as glass:
                        // at full liquidness the pane is practically clear.
                        a.TintOpacity = 0.50 - v * 0.48;             // solid 0.50 … liquid 0.02
                        a.TintLuminosityOpacity = 0.60 - v * 0.58;   // 0.60 … 0.02
                    }
                }
                if (rd["CardBrushFloat"] is AcrylicBrush f)
                {
                    if (_reduceTransparency) { f.TintOpacity = 0.96; f.TintLuminosityOpacity = 0.92; }
                    else
                    {
                        f.TintOpacity = 0.40 - v * 0.385;            // one tier clearer than chrome
                        f.TintLuminosityOpacity = 0.48 - v * 0.465;
                    }
                }
            }
        }
        catch { }
    }

    // =======================================================================
    // Accent colour (#33): retints the glow, brand brush and system accent so
    // every glow, icon highlight and control picks up the user's colour.
    // =======================================================================
    private readonly DispatcherTimer _accentTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private bool _accentTimerHooked;

    private void SetAccent(Color c)
    {
        _library.AccentColor = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        ApplyAccentLive(c);
        ScheduleSave();
    }

    // Immediate retint + debounced theme refresh — shared by manual picking AND
    // accent-follow, so following the pen retints EVERYTHING too (#3-batch3).
    private Color? _accentCurrent;
    private Color _accentFrom, _accentTarget;
    private double _accentLerpT;
    private DispatcherTimer? _accentLerp;

    private static Color LerpColor(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private void ApplyAccentLive(Color c)
    {
        // strictly linear ramp from the on-screen colour, ~220 ms (#7-batch4)
        _accentFrom = _accentCurrent ?? c;
        _accentTarget = c;
        _accentLerpT = 0;
        if (_accentLerp == null)
        {
            _accentLerp = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _accentLerp.Tick += (_, _) =>
            {
                _accentLerpT = Math.Min(1, _accentLerpT + 16.0 / 220.0);
                ApplyAccent(LerpColor(_accentFrom, _accentTarget, _accentLerpT), refreshTheme: false);
                if (_accentLerpT >= 1)
                {
                    _accentLerp!.Stop();
                    // Preset flyouts rebuild on open and read Surface.Accent live,
                    // so accent completion no longer needs a pen-strip rebuild.
                    RefreshEraserChip();
                    if (!_accentTimerHooked)
                    {
                        _accentTimerHooked = true;
                        _accentTimer.Tick += (_, _) => { _accentTimer.Stop(); RefreshThemeForAccent(); };
                    }
                    _accentTimer.Stop();
                    _accentTimer.Start();
                }
            };
        }
        _accentLerp.Stop();
        _accentLerp.Start();
    }

    private void ApplyAccent(Color c, bool refreshTheme)
    {
        _accentCurrent = c;
        try { Surface.Accent = c; Surface.Refresh(); } catch { }
        var res = Application.Current.Resources;
        if (res["BrandOrangeBrush"] is SolidColorBrush brand) brand.Color = c;
        if (res["GlowBrush"] is LinearGradientBrush glow)
            foreach (var stop in glow.GradientStops)
                stop.Color = Color.FromArgb(stop.Color.A, c.R, c.G, c.B);
        // the glass rim keeps the accent's colour — a light, luminous tint (#51)
        if (res["GlassEdgeBrush"] is LinearGradientBrush glassEdge)
        {
            var tint = Mix(c, Colors.White, 0.45);
            foreach (var stop in glassEdge.GradientStops)
                stop.Color = Color.FromArgb(stop.Color.A, tint.R, tint.G, tint.B);
        }
        res["SystemAccentColor"] = c;
        res["SystemAccentColorLight1"] = Mix(c, Colors.White, 0.15);
        res["SystemAccentColorLight2"] = Mix(c, Colors.White, 0.30);
        res["SystemAccentColorLight3"] = Mix(c, Colors.White, 0.45);
        res["SystemAccentColorDark1"] = Mix(c, Colors.Black, 0.12);
        res["SystemAccentColorDark2"] = Mix(c, Colors.Black, 0.25);
        res["SystemAccentColorDark3"] = Mix(c, Colors.Black, 0.38);
        // §6: the accent is the USER's choice, not the paper's - PageTheme leaves
        // it untouched by the derivation, but it still has to be told what it is.
        PageTheme.Accent = c;
        if (refreshTheme) RefreshThemeForAccent();
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));

    // Theme resources cache the accent-derived brushes, so flip the theme once
    // and back to force WinUI to re-resolve them with the new accent.
    private void RefreshThemeForAccent()
    {
        try
        {
            var cur = RootGrid.RequestedTheme;
            RootGrid.RequestedTheme = cur == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            RootGrid.RequestedTheme = cur;
        }
        catch { }
        // commit ripple: the rim dips and re-brightens once when a new accent
        // lands — driven by the glow engine so it composes with any mode.
        if (_reduceMotion) return;
        _rippleStartMs = Environment.TickCount64;
        _glowTimer?.Start();
    }

    // ---- custom window controls (#caption) -------------------------------
    // The system title bar is removed entirely so the app draws its own
    // minimise / maximise / close in the top bar. Dragging and snap are
    // restored by handing the press to the OS as a caption hit.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "ShowWindow")]
    private static extern bool ShowWindowNative(IntPtr hWnd, int nCmdShow);
    private const int SW_MINIMIZE = 6;
    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    private void ConfigureCustomTitleBar()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op)
                op.SetBorderAndTitleBar(true, false);   // keep the resize border, drop the caption
        }
        catch { }

        // empty space in the top bar drags the window, and double-click toggles
        // maximise — exactly what a real title bar does
        TopBar.PointerPressed += (s, e) =>
        {
            if (e.GetCurrentPoint(TopBar).Properties.IsLeftButtonPressed && !OverInteractive(e.OriginalSource))
            {
                try
                {
                    ReleaseCapture();
                    SendMessage(WinRT.Interop.WindowNative.GetWindowHandle(this),
                                WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                }
                catch { }
            }
        };
        TopBar.DoubleTapped += (s, e) => { if (!OverInteractive(e.OriginalSource)) ToggleMaximise(); };

        // close goes red on hover, the one caption affordance users expect
        BtnWinClose.PointerEntered += (_, _) =>
        {
            BtnWinClose.Background = new SolidColorBrush(Color.FromArgb(255, 0xC4, 0x2B, 0x1C));
            BtnWinCloseIcon.Foreground = new SolidColorBrush(Colors.White);
        };
        BtnWinClose.PointerExited += (_, _) =>
        {
            BtnWinClose.Background = new SolidColorBrush(Colors.Transparent);
            BtnWinCloseIcon.ClearValue(FontIcon.ForegroundProperty);
        };

        UpdateFullscreenIcon();
        this.SizeChanged += (_, _) => UpdateFullscreenIcon();
    }

    // A press on any button/menu must not start a window drag.
    private static bool OverInteractive(object? src)
    {
        var d = src as DependencyObject;
        while (d != null)
        {
            if (d is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or ComboBox or Slider or TextBox or ScrollViewer)
                return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    // also reachable by double-clicking the bar, like a real title bar
    private void ToggleMaximise()
    {
        if (AppWindow.Presenter is not OverlappedPresenter op) return;
        if (op.State == OverlappedPresenterState.Maximized) op.Restore(); else op.Maximize();
        UpdateFullscreenIcon();
    }

    private void WinMax_Click(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            LeaveFullscreen();
            return;
        }
        ToggleMaximise();
    }

    // Switching presenters hands back a fresh OverlappedPresenter WITH the
    // system caption, which would undo the custom window controls.
    private void ReapplyBorderlessCaption()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op) op.SetBorderAndTitleBar(true, false);
        }
        catch { }
    }

    private void WinMin_Click(object sender, RoutedEventArgs e)
    {
        // OverlappedPresenter.Minimize() does nothing under the full-screen
        // presenter, so minimise the window itself in that case (#caption)
        if (AppWindow.Presenter is OverlappedPresenter op) { op.Minimize(); return; }
        try { ShowWindowNative(WinRT.Interop.WindowNative.GetWindowHandle(this), SW_MINIMIZE); } catch { }
    }

    private async void WinClose_Click(object sender, RoutedEventArgs e) => await RequestWindowCloseAsync();

    // ---- Audit 20.10 round 4b (L1 / L2 / L3): leave-page & close-window gates ----

    private void CompleteWindowClose()
    {
        _allowCloseWithoutPrompt = true;
        Close();
    }

    private async Task<bool?> TryShowTextFlushPromptAsync(string titleKey, string bodyKey, string stayKey, string proceedKey)
    {
        try
        {
            var xamlRoot = RootGrid?.XamlRoot;
            if (xamlRoot == null) return null;
            var dlg = new ContentDialog
            {
                Title = Loc.T(titleKey),
                Content = new TextBlock
                {
                    Text = Loc.T(bodyKey),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 440,
                },
                PrimaryButtonText = Loc.T(proceedKey),
                CloseButtonText = Loc.T(stayKey),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = xamlRoot,
            };
            var res = await dlg.ShowAsync();
            if (_closingOrSessionEnd || _sessionEnding) return null;
            return res == ContentDialogResult.Primary;
        }
        catch
        {
            // Another ContentDialog is already open, or XamlRoot cannot host a dialog -> STAY.
            return null;
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowCloseWithoutPrompt) return;
        bool isSessionEnd = _closingOrSessionEnd || _sessionEnding;
        bool hasCurrentPage = _libraryReady && _curPage != null;
        if (PageLeaveClosePolicy.DecideCloseWindow(hasCurrentPage, flushOk: false, isSessionEnd) == CloseWindowDecision.Proceed)
            return;
        if (_leaveOrCloseDialogOpen)
        {
            args.Cancel = true;
            return;
        }
        bool flushOk = TryFlushSurfaceTexts("close window", releasing: false, notify: false);
        if (PageLeaveClosePolicy.DecideCloseWindow(hasCurrentPage, flushOk, isSessionEnd) == CloseWindowDecision.Proceed)
        {
            _allowCloseWithoutPrompt = true;
            return;
        }
        args.Cancel = true;
        _ = AskCloseAfterCancelAsync();
    }

    private Task<bool> AskCloseAfterCancelAsync()
    {
        return PageLeaveClosePolicy.GateCloseWindowAsync(
            hasCurrentPage: _libraryReady && _curPage != null,
            isSessionEnd: _closingOrSessionEnd || _sessionEnding,
            tryCheckFlush: () => false,
            isPromptOpen: () => _leaveOrCloseDialogOpen,
            setPromptOpen: open => _leaveOrCloseDialogOpen = open,
            askUser: () => TryShowTextFlushPromptAsync(
                PageLeaveClosePolicy.CloseTitleKey,
                PageLeaveClosePolicy.CloseBodyKey,
                PageLeaveClosePolicy.CloseStayKey,
                PageLeaveClosePolicy.CloseGoKey),
            performClose: CompleteWindowClose,
            onStay: () => Surface.FocusUnflushableTextBox());
    }

    private Task<bool> RequestWindowCloseAsync()
    {
        if (_allowCloseWithoutPrompt)
        {
            Close();
            return Task.FromResult(true);
        }
        return PageLeaveClosePolicy.GateCloseWindowAsync(
            hasCurrentPage: _libraryReady && _curPage != null,
            isSessionEnd: _closingOrSessionEnd || _sessionEnding,
            tryCheckFlush: () => TryFlushSurfaceTexts("close window", releasing: false, notify: false),
            isPromptOpen: () => _leaveOrCloseDialogOpen,
            setPromptOpen: open => _leaveOrCloseDialogOpen = open,
            askUser: () => TryShowTextFlushPromptAsync(
                PageLeaveClosePolicy.CloseTitleKey,
                PageLeaveClosePolicy.CloseBodyKey,
                PageLeaveClosePolicy.CloseStayKey,
                PageLeaveClosePolicy.CloseGoKey),
            performClose: CompleteWindowClose,
            onStay: () => Surface.FocusUnflushableTextBox());
    }

    private void ApplyTitleBarColors(bool dark)
    {
        try
        {
            if (!Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported()) return;
            var tb = AppWindow.TitleBar;
            var bg = dark
                ? (_library.OledBlack ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 0x0F, 0x0E, 0x10))
                : Color.FromArgb(255, 0xF7, 0xF6, 0xF1);
            var fg = dark ? Color.FromArgb(255, 0xF4, 0xF2, 0xEC) : Color.FromArgb(255, 0x1B, 0x1A, 0x18);
            var hover = dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);
            var press = dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(48, 0, 0, 0);
            tb.BackgroundColor = bg;
            tb.InactiveBackgroundColor = bg;
            tb.ForegroundColor = fg;
            tb.InactiveForegroundColor = fg;
            tb.ButtonBackgroundColor = bg;
            tb.ButtonInactiveBackgroundColor = bg;
            tb.ButtonForegroundColor = fg;
            tb.ButtonInactiveForegroundColor = fg;
            tb.ButtonHoverBackgroundColor = hover;
            tb.ButtonHoverForegroundColor = fg;
            tb.ButtonPressedBackgroundColor = press;
            tb.ButtonPressedForegroundColor = fg;
        }
        catch { /* title-bar theming is best-effort */ }
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        // An explicit tap on the sun/moon pill is an explicit choice: it leaves
        // "follow page background" mode rather than being silently overridden by
        // the next page turn.
        _library.Theme = ResolvedDark() ? "Light" : "Dark";
        _library.ThemeSource = "Manual";
        ApplyTheme();
        ScheduleSave();
        ShowStatus(_library.Theme == "Dark" ? "Dark mode on." : "Light mode on.");
    }

    // =======================================================================
    // §60.8: THE MENU TRIANGLE on every square XAML button that opens a
    // dropdown. One statement per site, so tools/MenuMarkProof can pin each by
    // name and COUNT them against the flyout-owning buttons in MainWindow.xaml
    // (it fails on one that is neither here nor excluded with a reason). The two
    // code-built bars (ChromeBars' AI and Import) and Settings' page-size
    // ellipsis draw theirs where they build the button. Not here, with the
    // reason: ZoomBtn (a DropDownButton - wide, with its own chevron), the
    // gallery's text buttons (GallerySaveBtn "Save...", CalcConstBtn "Const").
    // The colour is the shell's (ShellPlate / ShellInk) because these buttons
    // stand on the shell's glass (CardBrush, whose real colour is PageTheme.ShellPlate -
    // the screen run measured the triangle against PageTheme.Surface and it was
    // 1.96:1 and, under ThemeSource Page, 8.8:1); the accent "+" stands on the accent.
    // Whether a button carries one is decided on its MEASURED size by MenuMarkModel,
    // on every layout, so touch mode's 44 x 42 keeps the mark; since the screen run
    // (orchestrator default 12) every button that opens a menu carries it unless it
    // is round, which takes in Search, Order, Highlight, the gallery buttons and the +.
    // =======================================================================
    private static (Color Plate, Color Ink) ShellGrounds() => (PageTheme.ShellPlate(PageTheme.IsDark), PageTheme.ShellInk(PageTheme.IsDark));
    private static (Color Plate, Color Ink) AccentGrounds() => (PageTheme.Accent, Colors.White);

    private void AttachMenuMarks()
    {
        MenuMark.Attach(TopBarAppMenuBtn, ShellGrounds);
        MenuMark.Attach(ShapeBtn, ShellGrounds);
        MenuMark.Attach(BtnAi, ShellGrounds);
        MenuMark.Attach(PageSettingsBtn, ShellGrounds);
        MenuMark.Attach(ExportBtn, ShellGrounds);
        MenuMark.Attach(TextColourBtn, ShellGrounds);
        MenuMark.Attach(HighlightBtn, ShellGrounds);
        MenuMark.Attach(SymbolBtn, ShellGrounds);
        MenuMark.Attach(SearchBtn, ShellGrounds);
        MenuMark.Attach(OrderBtn, ShellGrounds);
        MenuMark.Attach(AddMenuBtn, AccentGrounds);
        MenuMark.Attach(GalleryAppMenuBtn, ShellGrounds);
        MenuMark.Attach(GallerySearchBtn, ShellGrounds);
    }

    // =======================================================================
    // Pen panel docking
    // =======================================================================
    private void ApplyPenDock()
    {
        string dock = _library.PenDock;
        bool vertical = dock is "Left" or "Right";

        PenStack.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        PresetPanel.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;

        PenScroll.HorizontalScrollMode = vertical ? ScrollMode.Disabled : ScrollMode.Enabled;
        PenScroll.VerticalScrollMode = vertical ? ScrollMode.Enabled : ScrollMode.Disabled;
        PenScroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        PenScroll.HorizontalScrollBarVisibility = vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        PenScroll.MaxWidth = vertical ? 200 : 1280;
        PenScroll.MaxHeight = vertical ? 760 : 96;

        switch (dock)
        {
            case "Top":
                PenRow.HorizontalAlignment = HorizontalAlignment.Center;
                PenRow.VerticalAlignment = VerticalAlignment.Top;
                PenRow.Margin = new Thickness(24, 12, 24, 0);
                SetShowBtn(HorizontalAlignment.Center, VerticalAlignment.Top, new Thickness(0, 12, 0, 0));
                break;
            case "Left":
                PenRow.HorizontalAlignment = HorizontalAlignment.Left;
                PenRow.VerticalAlignment = VerticalAlignment.Center;
                PenRow.Margin = new Thickness(12, 24, 0, 24);
                SetShowBtn(HorizontalAlignment.Left, VerticalAlignment.Center, new Thickness(12, 0, 0, 0));
                break;
            case "Right":
                PenRow.HorizontalAlignment = HorizontalAlignment.Right;
                PenRow.VerticalAlignment = VerticalAlignment.Center;
                PenRow.Margin = new Thickness(0, 24, 12, 24);
                SetShowBtn(HorizontalAlignment.Right, VerticalAlignment.Center, new Thickness(0, 0, 12, 0));
                break;
            default:
                PenRow.HorizontalAlignment = HorizontalAlignment.Center;
                PenRow.VerticalAlignment = VerticalAlignment.Bottom;
                PenRow.Margin = new Thickness(24, 0, 24, 16);
                SetShowBtn(HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, 16));
                break;
        }
        PenRow.RenderTransform = null;
        PenTrayApply(dock);   // [tray]
    }

    private void SetShowBtn(HorizontalAlignment h, VerticalAlignment v, Thickness m)
    {
        PenRowShowBtn.HorizontalAlignment = h;
        PenRowShowBtn.VerticalAlignment = v;
        PenRowShowBtn.Margin = m;
    }

    private void DockPenRowFromPosition()
    {
        try
        {
            var t = PenRow.TransformToVisual(CanvasArea);
            var tl = t.TransformPoint(new Point(0, 0));
            double cx = tl.X + PenRow.ActualWidth / 2.0;
            double cy = tl.Y + PenRow.ActualHeight / 2.0;
            double w = CanvasArea.ActualWidth, h = CanvasArea.ActualHeight;
            double dl = cx, dr = w - cx, dt = cy, db = h - cy;
            double min = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));
            _library.PenDock = min == dl ? "Left" : min == dr ? "Right" : min == dt ? "Top" : "Bottom";
        }
        catch { }
        ApplyPenDock();
        ScheduleSave();
    }

    // =======================================================================
    // Pen presets
    // =======================================================================
    private void SeedPens()
    {
        // round 10 (59.68): the first-run pens FIRST (Ink is Pens[0] and is what launch selects), then the
        // one-time Oil seed that reaches existing libraries; before this the Oil seed ran first, made the
        // count 1, and a fresh library never got the first-run pens and started on Oil
        PenSeeding.Seed(_library);
    }

    // Original vector silhouettes for every pen type (#15-batch2) — no more
    // generic emoji. 16x16 path data, filled with a contrast colour over the
    // preset's own colour disc.
    private static string PenIconData(PenType t) => t switch
    {
        // approved v2 set (24-grid)
        PenType.Ballpoint => "M14.8 6.4 a1.8 1.8 0 0 1 2.6 2.6 L10.8 15.6 8.2 13 Z M8.2 13 10.8 15.6 4.8 19 Z M16.6 4.2 18.6 6.2 19.8 5 A1.7 1.7 0 0 0 17.8 3 Z",
        PenType.Rollerball => "M15 5.8 a2.1 2.1 0 0 1 3.1 3.1 L11 16 7.9 12.9 Z M7.9 12.9 11 16 5.6 18.4 Z M4.5 18.3 a1.35 1.35 0 1 0 0.01 0 Z",
        PenType.Gel => "M15.4 6.2 a1.9 1.9 0 0 1 2.7 2.7 L11 16 8.3 13.3 Z M8.3 13.3 11 16 4.6 19.7 Z M18.4 14.6 19.1 16.5 21 17.2 19.1 17.9 18.4 19.8 17.7 17.9 15.8 17.2 17.7 16.5 Z",
        PenType.Monoline => "M15.5 5.5 a1.9 1.9 0 0 1 2.9 2.9 L12 15.3 8.6 11.9 Z M9.8 13.1 10.9 14.2 4 20 Z",
        PenType.Brush => "M15.2 5.2 a2.4 2.4 0 0 1 3.6 3.6 L13.6 14 10 10.4 Z M10 10.4 13.6 14 C11.6 16 9.6 17 7.6 17.6 C6 18.1 4.6 19.4 4 20 C4.4 18.8 5.6 17.4 6.2 15.8 C7 13.8 8.2 12.2 10 10.4 Z",
        PenType.Pencil => "M15.3 4.7 a2 2 0 0 1 4 4 l-0.9 0.9 -4 -4 Z M13.6 6.4 l4 4 L10.6 17.4 6.6 13.4 Z M6.6 13.4 l4 4 L4 20 Z",
        PenType.Crayon => "M14 6 L18 10 L9.4 18.6 5.4 14.6 Z M5.4 14.6 9.4 18.6 7.6 19.2 4.8 19.2 4.8 16.4 Z M12.2 7.8 16.2 11.8 14.8 13.2 10.8 9.2 Z",
        PenType.Highlighter => "M14 4.6 L19.4 10 L12.6 16.8 L7.2 11.4 Z M7.2 11.4 L12.6 16.8 L10.2 17.6 5.6 17.6 6.4 13.2 Z M3 20.4 H14.6 V22.6 H3 Z",
        // kept v1 by request (16-grid)
        PenType.Watercolor => "M3 13 C5.5 12.5 6.5 11 7.5 9.5 L11.5 4.5 L12.5 5.5 L8.5 10.5 C7.5 12 5.5 13 3 13 Z M13.4 9 C14.4 10.2 14.4 11.4 13.4 12 C12.4 11.4 12.4 10.2 13.4 9 Z",
        // detailed redesigns (24-grid); fountain matches the user's reference:
        // a classic vertical nib — grip, band, flared nib, breather hole, slit
        PenType.Fountain => "M17.5 2.3 A2.55 2.55 0 0 1 21.7 6.5 L20.1 8.1 L15.9 3.9 Z M14.9 4.9 L19.1 9.1 L11.2 17 L7 12.8 Z M6.4 13.4 L10.6 17.6 C9.2 19.6 6.4 20.7 2.9 21.1 C3.3 17.6 4.4 14.8 6.4 13.4 Z M7.0 15.45 a0.85 0.85 0 1 0 0.001 0 Z M4.2 19.5 L6.0 17.5 L6.6 18.1 L4.8 20.1 Z M18.9 10.1 L14.0 15.0 L14.9 15.9 L19.8 11.0 Z",
        PenType.Calligraphy => "M4 20 C5.6 14.6 8.8 9.6 13.6 5.4 C15.6 3.7 17.6 2.7 19.6 2.3 C19.3 4 18.6 5.8 17.6 7.6 L15.8 7.5 L16.8 9 C16 10.3 15 11.6 13.9 12.8 L12.1 12.7 L13.1 14.2 C11.9 15.4 10.5 16.5 9 17.5 L7.3 17.3 L8.2 18.6 C6.9 19.3 5.5 19.8 4 20 Z M5.4 18.6 C7.6 13.9 10.8 9.5 16.9 4.5 L17.4 5 C11.6 10 8.4 14.4 6 19 Z",
        PenType.Marker or PenType.Marker1 or PenType.Marker2 or PenType.Marker3 => "M12.4 3.2 20.8 11.6 15.6 16.8 7.2 8.4 Z M13.9 4.7 19.3 10.1 18.5 10.9 13.1 5.5 Z M12.8 8.6 15.4 11.2 13.6 13 11 10.4 Z M7.2 8.4 15.6 16.8 11 18.2 5.8 18.2 5.8 13 Z M7.9 12.6 11.4 16.1 10.6 16.9 7.1 13.4 Z",
        PenType.FeltTip => "M14.6 3 21 9.4 17.2 13.2 10.8 6.8 Z M15.9 4.3 19.7 8.1 19 8.8 15.2 5 Z M10.8 6.8 17.2 13.2 15.6 14.8 9.2 8.4 Z M9.2 8.4 15.6 14.8 7.3 18.1 5.9 16.7 Z M7.3 18.1 5.9 16.7 4 20 Z M12.2 10 13.6 11.4 6.9 16.5 6.3 15.9 Z",
        PenType.Charcoal => "M15.4 3.4 L20.6 8.6 L9.8 19.4 L4.4 18.8 L5.2 13.6 Z M13.4 6.8 L17.2 10.6 L15.8 12.0 L12.0 8.2 Z M3.2 21.0 a1.0 1.0 0 1 0 0.01 0 Z M7.4 21.4 a0.8 0.8 0 1 0 0.01 0 Z",
        PenType.Airbrush => "M15.8 3.2 L20.8 8.2 L13.4 15.6 L10.2 14.8 L9.2 13.8 L8.4 10.6 Z M9.2 13.8 L10.2 14.8 L6.8 17.2 Z M4.6 17.4 a0.9 0.9 0 1 0 0.01 0 Z M3.2 19.8 a1.0 1.0 0 1 0 0.01 0 Z M6.4 20.4 a0.85 0.85 0 1 0 0.01 0 Z",
        // 75 (24-grid): the pen, or what it leaves, beside the thing that sets it apart
        PenType.SpeedPen => "M16.4 4.4 a1.9 1.9 0 0 1 2.9 2.9 L11.8 15.4 8.4 12 Z M8.4 12 11.8 15.4 5.4 18.6 Z M2.4 6 H9.4 V7.3 H2.4 Z M4.4 9.2 H8.4 V10.5 H4.4 Z",
        PenType.FlowPen => "M16.4 2.4 a1.9 1.9 0 0 1 2.9 2.9 L11.8 13.4 8.4 10 Z M8.4 10 11.8 13.4 5.4 16.6 Z M2.6 20.4 C6 17.4 8.4 21.4 12 19.4 C15 17.6 18 19 21.4 18 C18.4 21.6 15 20.6 12 22 C8.4 23.4 6 20 2.6 20.4 Z",
        PenType.DipPen => "M17.6 2.6 L21.4 6.4 L15.2 12.6 L11.4 8.8 Z M10.6 9.6 L14.4 13.4 C12.6 16.8 8.8 19.4 3.2 20.8 C4.6 15.2 7.2 11.4 10.6 9.6 Z",
        PenType.Dotted => "M3.6 18.2 a1.7 1.7 0 1 0 0.01 0 Z M9.2 18.2 a1.7 1.7 0 1 0 0.01 0 Z M14.8 18.2 a1.7 1.7 0 1 0 0.01 0 Z M20.4 18.2 a1.7 1.7 0 1 0 0.01 0 Z M16.4 2.4 a1.9 1.9 0 0 1 2.9 2.9 L11.8 13.4 8.4 10 Z M8.4 10 11.8 13.4 5.4 16 Z",
        PenType.Dashed => "M2.2 18.8 H7 V21 H2.2 Z M9.6 18.8 H14.4 V21 H9.6 Z M17 18.8 H21.8 V21 H17 Z M16.4 2.4 a1.9 1.9 0 0 1 2.9 2.9 L11.8 13.4 8.4 10 Z M8.4 10 11.8 13.4 5.4 16 Z",
        PenType.Pencil1 => "M15.3 4.7 a2 2 0 0 1 4 4 l-0.9 0.9 -4 -4 Z M13.6 6.4 l4 4 L10.6 17.4 6.6 13.4 Z M6.6 13.4 l4 4 L4 20 Z M13.6 19 H21 V20.6 H13.6 Z",
        PenType.Pencil2 => "M15.3 4.7 a2 2 0 0 1 4 4 l-0.9 0.9 -4 -4 Z M13.6 6.4 l4 4 L10.6 17.4 6.6 13.4 Z M6.6 13.4 l4 4 L4 20 Z M13.6 19 H21 V20.6 H13.6 Z M15.4 16 H21 V17.6 H15.4 Z",
        PenType.GraphiteStick => "M14.4 3 L21 9.6 L11.4 19.2 L4.8 12.6 Z M4 13.6 L10.4 20 L3.2 20.8 Z",
        PenType.Chalk => "M14 4.6 C16.4 3.6 20.4 7.6 19.4 10 L10.6 18.8 L5.2 13.4 Z M4.4 14.4 L9.6 19.6 L8 20.6 L3.4 16 Z M14.6 19 a0.9 0.9 0 1 0 0.01 0 Z M18 17 a0.8 0.8 0 1 0 0.01 0 Z M18.6 20.2 a0.7 0.7 0 1 0 0.01 0 Z",
        PenType.OilPastel => "M14 3.6 L20.4 10 L13 17.4 L6.6 11 Z M5.8 11.8 L12.2 18.2 C9.8 20.8 6.4 21.2 3.8 20.2 C2.8 17.6 3.2 14.2 5.8 11.8 Z",
        PenType.DryBrush => "M16 3 L21 8 L16.4 12.6 L11.4 7.6 Z M10.6 8.4 L15.6 13.4 L12.6 21 L11 17.4 L8.8 20 L8.2 16.2 L5 17.4 L6.6 14 L3 12.4 Z",
        PenType.Spatter => "M9 6.4 a3.4 3.4 0 1 0 0.01 0 Z M17 4 a1.7 1.7 0 1 0 0.01 0 Z M17.4 12 a2.3 2.3 0 1 0 0.01 0 Z M4 4.4 a1.1 1.1 0 1 0 0.01 0 Z M5.4 16.6 a1.5 1.5 0 1 0 0.01 0 Z M12.6 17.4 a1.2 1.2 0 1 0 0.01 0 Z M20.6 19 a0.9 0.9 0 1 0 0.01 0 Z",
        PenType.Hatch => "M2.6 11 L11 2.6 L12.4 4 L4 12.4 Z M2.6 17 L17 2.6 L18.4 4 L4 18.4 Z M5.6 20 L20 5.6 L21.4 7 L7 21.4 Z M11.6 20 L20 11.6 L21.4 13 L13 21.4 Z",
        PenType.Halftone => "M5 2.6 a2.4 2.4 0 1 0 0.01 0 Z M12 3.2 a1.8 1.8 0 1 0 0.01 0 Z M19 3.8 a1.2 1.2 0 1 0 0.01 0 Z M5 9.8 a2.2 2.2 0 1 0 0.01 0 Z M12 10.4 a1.6 1.6 0 1 0 0.01 0 Z M19 11 a1 1 0 1 0 0.01 0 Z M5 17 a2 2 0 1 0 0.01 0 Z M12 17.6 a1.4 1.4 0 1 0 0.01 0 Z M19 18.2 a0.8 0.8 0 1 0 0.01 0 Z",
        // Standard: kept v1 by request (16-grid)
        _ => "M3.5 12.5 L5 9 L11.5 2.5 L13.5 4.5 L7 11 Z M12.3 1.7 L14.3 3.7 L15 3 A1.4 1.4 0 0 0 13 1 Z"
    };

    // OneNote-style two-tone pen chips (#3-batch4): a neutral-grey body plus a
    // second path that carries the pen's own colour on the tip and top band, on
    // a shared 30x46 grid so both paths scale together. Replaces the colour disc.
    private static (string Body, string Colour) PenChipData(PenType t) => t switch
    {
        PenType.Fountain => ("M10 7.5 H20 V28 L15 33 L10 28 Z",
            "M10 3 H20 V6.5 H10 Z M15 43 C12.2 40.4 11.2 37.8 12.6 33.4 L15 31 L17.4 33.4 C18.8 37.8 17.8 40.4 15 43 Z"),
        PenType.Brush or PenType.Watercolor => ("M12 4 H18 V22 H12 Z M11.3 22 H18.7 V27 H11.3 Z",
            "M12 4 H18 V7.5 H12 Z M15 44 C11.5 39 11 33 12.6 27.5 H17.4 C19 33 18.5 39 15 44 Z"),
        PenType.Pencil or PenType.Crayon => ("M10 7 H20 V32 H10 Z",
            "M10 3 H20 V6.5 H10 Z M10 32 H20 L15 43 Z"),
        // Marker 1, 2 and 3 wear one, two and three bands: the row has no names on it, and all three can carry one colour
        PenType.Marker or PenType.Marker1 or PenType.Marker2 or PenType.Marker3 => ("M9.5 4.5 H20.5 C21.3 4.5 22 5.2 22 6 V31 H8 V6 C8 5.2 8.7 4.5 9.5 4.5 Z",
            "M9.5 0.8 H20.5 V3.6 H9.5 Z M11 31.5 H19 L17.2 42 H12.8 Z"
            + (t is PenType.Marker1 or PenType.Marker2 or PenType.Marker3 ? " M8 25 H22 V27.4 H8 Z" : "")
            + (t is PenType.Marker2 or PenType.Marker3 ? " M8 20.2 H22 V22.6 H8 Z" : "")
            + (t is PenType.Marker3 ? " M8 15.4 H22 V17.8 H8 Z" : "")),
        PenType.FeltTip => ("M11 6 H19 V33 L15 36.5 L11 33 Z",
            "M11 2.6 H19 V5.6 H11 Z M15 43 C13.4 41 12.6 38.6 13.2 35.4 L15 33.8 L16.8 35.4 C17.4 38.6 16.6 41 15 43 Z"),
        PenType.Highlighter => ("M8.5 5 H21.5 V28 H8.5 Z",
            "M8.5 2 H21.5 V5 H8.5 Z M8.5 28 H21.5 L18 42 H12 Z"),
        PenType.Calligraphy => ("M10 7.5 H20 V28 L15 33 L10 28 Z",
            "M10 3 H20 V6.5 H10 Z M12 33 L20 37 L17.5 43 L13.5 41 Z"),
        PenType.Charcoal => ("M9.5 7 H20.5 V29 L19 31.5 H11 L9.5 29 Z",
            "M9.5 3 H20.5 V6.4 H9.5 Z M11 31.5 H19 L17.4 42.5 L12.2 41.2 Z"),
        PenType.Airbrush => ("M10.5 6.5 H19.5 V28 L17.2 33.5 H12.8 L10.5 28 Z",
            "M10.5 2.8 H19.5 V6 H10.5 Z M13.4 33.5 H16.6 L15 39.5 Z M15 41.6 a1.2 1.2 0 1 0 0.01 0 Z M12.2 43.2 a0.9 0.9 0 1 0 0.01 0 Z M17.8 43.2 a0.9 0.9 0 1 0 0.01 0 Z"),
        // 75. The row has no names on it, so each of these carries its own cue beside the common barrel.
        PenType.SpeedPen => ("M12 7.5 H20 V30 L16 36 L12 30 Z",
            "M12 3 H20 V6.5 H12 Z M16 43.5 L13.2 36 H18.8 Z M3 13 H10 V15 H3 Z M5.5 18.5 H10 V20.5 H5.5 Z M3 24 H10 V26 H3 Z"),
        PenType.FlowPen => ("M10 7.5 H20 V30 L15 35 L10 30 Z",
            "M10 3 H20 V6.5 H10 Z M15 44 C9.6 41.6 11.4 38 13.6 35 H16.4 C18.6 38 20.4 41.6 15 44 Z M10 16 C13 13.4 17 18.6 20 16 V19 C17 21.6 13 16.4 10 19 Z"),
        PenType.DipPen => ("M12.6 2.5 H17.4 L19 24 H11 Z",
            "M11 25.5 H19 C19.8 32 18 38 15 44.5 C12 38 10.2 32 11 25.5 Z"),
        PenType.Dotted => ("M10 6 H20 V25 L15 31 L10 25 Z",
            "M10 1.5 H20 V5 H10 Z M15 36.5 L12.2 31 H17.8 Z M7 40 a2 2 0 1 0 0.01 0 Z M15 40 a2 2 0 1 0 0.01 0 Z M23 40 a2 2 0 1 0 0.01 0 Z"),
        PenType.Dashed => ("M10 6 H20 V25 L15 31 L10 25 Z",
            "M10 1.5 H20 V5 H10 Z M15 36.5 L12.2 31 H17.8 Z M4 40.6 H12.6 V43.6 H4 Z M17.4 40.6 H26 V43.6 H17.4 Z"),
        PenType.Pencil1 or PenType.Pencil2 => ("M11 7 H19 V31 L16.4 36 H13.6 L11 31 Z",
            "M11 3 H19 V6.5 H11 Z M14 36.8 H16 L15.4 43.5 H14.6 Z M11 25 H19 V27.4 H11 Z"
            + (t is PenType.Pencil2 ? " M11 20.2 H19 V22.6 H11 Z" : "")),
        PenType.GraphiteStick => ("M9 11 H21 V32 H9 Z",
            "M9 5.5 H21 V10 H9 Z M9 33 H21 L18.6 42.5 H9 Z"),
        PenType.Chalk => ("M10.5 15 H19.5 V34 H10.5 Z",
            "M12 6 H18 C19 6 19.5 6.5 19.5 7.5 V14 H10.5 V7.5 C10.5 6.5 11 6 12 6 Z M10.5 35 H19.5 V39.5 C17.4 42.4 13 43 10.5 41 Z"),
        PenType.OilPastel => ("M10 10 H20 V31 H10 Z",
            "M10 4.5 H20 V9 H10 Z M10 32 H20 C20 38 18.4 43 15 43 C11.6 43 10 38 10 32 Z"),
        PenType.DryBrush => ("M12.4 3 H17.6 V20 H12.4 Z M9.6 20.6 H20.4 V27 H9.6 Z",
            "M12.4 3 H17.6 V6.5 H12.4 Z M9.6 28 H20.4 L22 43 L19 39.6 L17.4 44 L15.2 40 L13 44 L11.4 39.6 L8 43 Z"),
        PenType.Spatter => ("M12 4 H18 V20 H12 Z M11.3 20 H18.7 V24.6 H11.3 Z",
            "M12 4 H18 V7.5 H12 Z M15 36 C11.8 33 11.4 29 12.6 25.4 H17.4 C18.6 29 18.2 33 15 36 Z M8 37 a2 2 0 1 0 0.01 0 Z M15.6 40 a1.8 1.8 0 1 0 0.01 0 Z M22.4 36 a1.4 1.4 0 1 0 0.01 0 Z M22 42 a0.9 0.9 0 1 0 0.01 0 Z M5.4 43 a0.9 0.9 0 1 0 0.01 0 Z"),
        PenType.Hatch => ("M9.5 4.5 H20.5 C21.3 4.5 22 5.2 22 6 V24 H8 V6 C8 5.2 8.7 4.5 9.5 4.5 Z",
            "M9.5 0.8 H20.5 V3.6 H9.5 Z M8 34 L16.4 25.6 H20 L8 37.6 Z M8 41 L22 27 V30.6 L9.6 43 H8 Z M13.2 43 L22 34.2 V37.8 L16.8 43 Z"),
        PenType.Halftone => ("M9.5 4.5 H20.5 C21.3 4.5 22 5.2 22 6 V24 H8 V6 C8 5.2 8.7 4.5 9.5 4.5 Z",
            "M9.5 0.8 H20.5 V3.6 H9.5 Z M10 26.4 a2 2 0 1 0 0.01 0 Z M15 26.4 a2 2 0 1 0 0.01 0 Z M20 26.4 a2 2 0 1 0 0.01 0 Z M10 32.6 a1.6 1.6 0 1 0 0.01 0 Z M15 32.6 a1.6 1.6 0 1 0 0.01 0 Z M20 32.6 a1.6 1.6 0 1 0 0.01 0 Z M10 38.4 a1.2 1.2 0 1 0 0.01 0 Z M15 38.4 a1.2 1.2 0 1 0 0.01 0 Z M20 38.4 a1.2 1.2 0 1 0 0.01 0 Z"),
        _ => ("M10 7.5 H20 V30 L15 36 L10 30 Z",
            "M10 3 H20 V6.5 H10 Z M15 43.5 L11.6 36 H18.4 Z")
    };

    // Speed round 2, step 3 (F4): Icons.Geo parses each path string once and builds a fresh
    // Geometry from the parsed numbers (a Geometry still cannot sit on two Paths at
    // once - #3-batch4 - so it is never shared); XamlReader.Load is only its fallback.
    private static Microsoft.UI.Xaml.Media.Geometry ParseGeometry(string data) => Icons.Geo(data);

    private Color ChipBodyGrey() =>
        ((FrameworkElement)Content).ActualTheme == ElementTheme.Dark
            ? Color.FromArgb(255, 0xC3, 0xBE, 0xB3)
            : Color.FromArgb(255, 0x7E, 0x7A, 0x71);

    // Builds the two-tone chip visual and hands back the two live paths and the
    // lift transform so selection and flyout edits can update it in place.
    private FrameworkElement BuildTwoToneChip(string bodyData, string colData, Color color,
        out Microsoft.UI.Xaml.Shapes.Path bodyPath, out Microsoft.UI.Xaml.Shapes.Path colPath,
        out TranslateTransform lift)
    {
        bodyPath = new Microsoft.UI.Xaml.Shapes.Path { Fill = new SolidColorBrush(ChipBodyGrey()) };
        colPath = new Microsoft.UI.Xaml.Shapes.Path { Fill = new SolidColorBrush(color) };
        // a malformed path must never take the whole pen row (and app) down
        try { bodyPath.Data = ParseGeometry(bodyData); } catch { }
        try { colPath.Data = ParseGeometry(colData); } catch { }
        var art = new Grid { Width = 30, Height = 46 };
        art.Children.Add(bodyPath);
        art.Children.Add(colPath);
        var chip = new Viewbox { Child = art, Width = 20, Height = 31, Stretch = Stretch.Uniform,
                                 VerticalAlignment = VerticalAlignment.Bottom };
        lift = new TranslateTransform();
        chip.RenderTransform = lift;
        var content = new Grid { Width = 26, Height = 40 };
        content.Children.Add(chip);
        return content;
    }

    // The selected pen (in pen mode) or the eraser (in eraser mode) pops up out
    // of the row; everything else sits tucked at the baseline. The lift replaces
    // the old accent ring as the selection cue.
    private readonly Dictionary<Guid, TranslateTransform> _penLifts = new();
    private TranslateTransform? _eraserLift;
    // 17.21: the tool cells join the same cue rather than inventing a second
    // one. A pen lifts, a tool lifts, and the row has one way of saying "this
    // is the live cell" whatever kind of cell it is.
    private readonly Dictionary<string, TranslateTransform> _toolLifts = new();
    private void RefreshPenSelection()
    {
        if (PenTrayRefresh()) return;   // [tray]
        bool penMode = Surface.Tool == ToolType.Pen;
        foreach (var kv in _penLifts)
            kv.Value.Y = (penMode && kv.Key == _activePresetId) ? -8 : 0;
        if (_eraserLift != null)
            _eraserLift.Y = Surface.Tool == ToolType.Eraser ? -8 : 0;
        foreach (var kv in _toolLifts)
            kv.Value.Y = ToolCellLive(kv.Key) ? -8 : 0;
    }

    private static Microsoft.UI.Xaml.Shapes.Path MakeIconPath(string data, Color fill, double size = 14)
    {
        var p = new Microsoft.UI.Xaml.Shapes.Path { Data = Icons.Geo(data) };
        p.Fill = new SolidColorBrush(fill);
        p.Width = size;
        p.Height = size;
        p.Stretch = Stretch.Uniform;
        p.HorizontalAlignment = HorizontalAlignment.Center;
        p.VerticalAlignment = VerticalAlignment.Center;
        return p;
    }

    private static void SetPenChipIcon(Grid host, PenType t, Color penColor)
    {
        host.Children.Clear();
        var fg = ColorUtil.IsDark(penColor) ? Colors.White : Color.FromArgb(255, 0x14, 0x14, 0x13);
        try { host.Children.Add(MakeIconPath(PenIconData(t), fg)); } catch { }
    }


    private PenPreset? ActivePreset() => _library?.Pens.FirstOrDefault(x => x.Id == _activePresetId);

    // Speed round 2, step 3 (F3): rebuild the pen strip only when something the
    // strip draws has changed; pressing another pen only refreshes the lift and
    // ink swatch. BuildPenStrip() itself is left untouched for PenTrayProof's
    // legacy hash pin.
    private PenStripPolicy.Signature? _penStripSig;
    private Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase? _hookedEraserFlyout;

    private PenStripPolicy.Signature CurrentPenStripSignature()
    {
        var pg = PageTheme.PageGround;
        return PenStripPolicy.Capture(
            _library?.Pens,
            _library?.PenQuality,
            _library?.PenDock,
            _library?.TouchMode ?? false,
            PageTheme.IsDark,
            PenStripPolicy.PackArgb(pg.A, pg.R, pg.G, pg.B),
            Loc.Current,
            Surface?.EraserMode ?? EraserMode.Object,
            Surface?.EraserStyle ?? EraserStyle.HardMask,
            _library?.EraserSize ?? 0);
    }

    private void HookEraserFlyoutSync()
    {
        if (_eraserChip?.ContextFlyout is { } fly && !ReferenceEquals(fly, _hookedEraserFlyout))
        {
            _hookedEraserFlyout = fly;
            fly.Closed += (_, _) => SyncPenStrip();
        }
    }

    private void SyncPenStrip(bool force = false)
    {
        if (_library == null) return;
        var next = CurrentPenStripSignature();
        if (!force && !PenStripPolicy.NeedsRebuild(_penStripSig, next))
        {
            RefreshPenSelection();
            SyncPenRowColour();
            return;
        }
        _penStripSig = next;
        BuildPenStrip();
        HookEraserFlyoutSync();
    }

    private void BuildPenStrip()
    {
        if (PenTrayBuild()) return;   // [tray]
        PresetPanel.Children.Clear();
        // 17.21: the eraser chip is ToolOrder[0] and stays exactly where it has
        // always been - first cell, immediately before the shelf. It is not
        // rebuilt as a generic tool cell: it is the one tool with a right-click
        // flyout of its own (point/stroke mode, the four point styles, its own
        // size), and a generic cell would throw all of that away to gain
        // nothing. There is still exactly ONE way to reach the eraser.
        BuildEraserChip();
        BuildToolCells();
        // freshly built chips must honour touch mode (#36)
        if (_library.TouchMode)
            DispatcherQueue.TryEnqueue(() => ApplyTouchMode(true));
        _penLifts.Clear();
        foreach (var preset in _library.Pens)
        {
            var p = preset;
            var color = ColorUtil.Parse(p.Color);
            var (bodyData, colData) = PenChipData(p.Pen);
            var content = BuildTwoToneChip(bodyData, colData, color,
                out var bodyPath, out var colPath, out var lift);
            _penLifts[p.Id] = lift;

            var btn = new Button
            {
                Content = content,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Colors.Transparent)
            };
            ToolTipService.SetToolTip(btn, $"{p.Name} (right-click to edit)");
            btn.Click += (_, _) => ApplyPreset(p);
            btn.ContextFlyout = CreatePresetFlyout(p, bodyPath, colPath);

            PresetPanel.Children.Add(btn);
        }
        RefreshPenSelection();
        // The row's ink swatch (V3 K.9) is part of the row, so it is repainted
        // with it. ApplyPreset alone is not enough: the eyedropper and the pen
        // editor both rewrite the active pen's colour and rebuild the strip
        // WITHOUT re-applying the preset, and the swatch would sit stale.
        SyncPenRowColour();
    }

    /// <summary>CONCEPTS-REF 17.21. The legacy pen row's TOOL CELLS.
    ///
    /// <para><b>Why they exist.</b> 17.17a found the row's one real hole: it had
    /// no tool cells at all. Windowed that cost nothing, because the legacy
    /// TopBar was still on screen; in fullscreen <c>ApplyFullscreenChrome</c>
    /// folds TopBar away on a rule written when the surface was the DIAL, which
    /// carries the tools itself - so the legacy row plus fullscreen left the
    /// user with pens, one eraser and no pointer route to anything else. The
    /// legacy row is the DEFAULT meaning of <c>Bar</c>, so that was two clicks
    /// away, not a corner case. The user ruled on the fix: give the old row tool
    /// cells rather than making the fold conditional.</para>
    ///
    /// <para><b>Which tools.</b> <see cref="ToolWheel.ToolOrder"/>, taken whole
    /// and in order - Eraser, Select, Text, FreeSpace, Fill, Eyedropper, Ruler,
    /// Mix. The boundary is deliberate and it is the DIAL'S SECTORS: the row
    /// gets what a sector can hold and nothing else. Mouse, Pan and Rotate stay
    /// in the Brushes library, because they were never on the dial either and
    /// the row is not the place to fix a gap the dial also has. Anything less
    /// than the whole list leaves some tool with no pointer route in fullscreen,
    /// which is the hole this closes.</para>
    ///
    /// <para><b>What it is NOT.</b> The dial also carries commands (undo, redo,
    /// mouse mode), three property readouts, a colour dot and slot assignment.
    /// None of that comes here. A row that did all of it would be a dial drawn
    /// in a line, and "old" is the point of the setting - 16.8's undo pair
    /// already came back to the TOP BAR for exactly this row, so putting undo
    /// in it as well would be two routes to one command.</para>
    ///
    /// <para><b>16.3 greying: NO, and not by assumption.</b> The rule is "a
    /// subject that LACKS a PROPERTY greys that PROPERTY's control", and every
    /// flag on <see cref="Services.SelectionSubject"/> is a property -
    /// HasPenSize, HasStability, HasOpacity, CanRecolour. A tool cell sets no
    /// property; it changes what the next pointer action means. The reference
    /// already settled the identical case in the same words: undo and redo "are
    /// not here at all, deliberately - 16.3 keeps them live for every subject
    /// because they are page-level commands rather than properties of the thing
    /// selected". Measured against the dial, which is the surface that must
    /// agree with this one: <c>ToolWheel.Enabled</c> covers Size, Opacity and
    /// Smooth only, and <c>ColourInert</c> covers the dot - the dial does not
    /// grey its tool sectors either. So the two surfaces agree, and they agree
    /// by both doing nothing.</para></summary>
    private void BuildToolCells()
    {
        _toolLifts.Clear();
        var order = ToolWheel.ToolOrder;
        for (int i = 1; i < order.Count; i++)          // [0] is the eraser chip
            PresetPanel.Children.Add(BuildToolCell(order[i]));
        // The row's own vocabulary for "a different kind of thing" - the same
        // AppBarSeparator it already puts before the collapse chevron. Without
        // it the tools and the pens read as one undifferentiated run; with it
        // the row is still a shelf of pens, now with a tool rack beside it.
        PresetPanel.Children.Add(new AppBarSeparator
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
    }

    /// <summary>One tool cell, built in the ROW's language rather than the
    /// dial's: the same 26x40 seat a pen chip sits in, the same body grey, and
    /// the same 8 DIP LIFT for the live one. The mark itself is the canonical
    /// 24-grid one <see cref="Icons.Tool"/> hands the dial and the Brushes
    /// library, so the three surfaces cannot draw the same tool differently.
    /// </summary>
    private Button BuildToolCell(string tag)
    {
        var mark = Icons.Mark(Icons.Tool(tag), ChipBodyGrey(), 22);
        var lift = new TranslateTransform();
        mark.RenderTransform = lift;
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        mark.VerticalAlignment = VerticalAlignment.Bottom;
        // The pens are 31 DIP of art standing on the bottom of a 40 DIP seat, so
        // their optical centre is 24.5 up from it. A 22 DIP mark 5 clear of the
        // bottom centres at 24, which puts the tools on the pens' own midline.
        mark.Margin = new Thickness(0, 0, 0, 5);
        var content = new Grid { Width = 26, Height = 40 };
        content.Children.Add(mark);

        var cell = new Button
        {
            Content = content,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Bottom,
            // Icons.Mark's host is IsHitTestVisible=false by design, so the
            // press has to land on the Button's own template. It does: a Button
            // is hit-testable through its template whatever its Background is,
            // which is why every chip in this row is a Button and not a Border.
            Background = new SolidColorBrush(Colors.Transparent)
        };
        ToolTipService.SetToolTip(cell, Loc.T("Wheel.Tool." + tag));
        cell.Click += (_, _) => SelectTool(tag);
        _toolLifts[tag] = lift;
        return cell;
    }

    /// <summary>Which tool cell is the live one. 17.10 folds Select into Mouse
    /// inside <c>InkSurface.SetTool</c>, so the tag the user picked and the tool
    /// the surface is running can spell differently; this is the TOP BAR's own
    /// answer to that, character for character, so the row and the bar cannot
    /// disagree about which of them is lit.</summary>
    private bool ToolCellLive(string tag) => tag == "Select"
        ? _toolTag is "Select" or "Mouse"
        : _toolTag == tag;

    private void BuildEraserChip()
    {
        // OneNote-style block eraser: grey body, soft pink-purple base (#3-batch4)
        var content = BuildTwoToneChip(
            "M9 8 C9 6.3 10.3 5 12 5 H18 C19.7 5 21 6.3 21 8 V26 H9 Z",
            "M9 26 H21 V37 C21 38.7 19.7 40 18 40 H12 C10.3 40 9 38.7 9 37 Z",
            Color.FromArgb(255, 0xC0, 0x7C, 0xB4),
            out _, out _, out var elift);
        _eraserLift = elift;

        var chip = new Button
        {
            Content = content,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Colors.Transparent)
        };
        ToolTipService.SetToolTip(chip, "Eraser (right-click to pick point or stroke mode)");
        chip.Click += (_, _) => SelectTool("Eraser");

        var fly = new Flyout();
        var panel = new StackPanel { Spacing = 6, Width = 220 };
        var rbPoint = new RadioButton { Content = "Point eraser — erases only what you touch", FontSize = 12, IsChecked = Surface.EraserMode == EraserMode.Point };
        var rbObject = new RadioButton { Content = "Stroke eraser — removes whole strokes", FontSize = 12, IsChecked = Surface.EraserMode == EraserMode.Object };
        rbPoint.Checked += (_, _) => { Surface.EraserMode = EraserMode.Point; _library.LastEraserMode = "Point"; ScheduleSave(); SelectTool("Eraser"); };
        rbObject.Checked += (_, _) => { Surface.EraserMode = EraserMode.Object; _library.LastEraserMode = "Object"; ScheduleSave(); SelectTool("Eraser"); };
        panel.Children.Add(rbPoint);
        panel.Children.Add(rbObject);

        // Point-mode styles (E1): how the geometry under the eraser is treated.
        panel.Children.Add(new TextBlock { Text = "Point eraser style", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        var styleNames = new (EraserStyle St, string Label)[]
        {
            (EraserStyle.HardMask, "Hard - crisp removal"),
            (EraserStyle.SoftMask, "Soft - feathered edge"),
            (EraserStyle.Slice,    "Slice - cut strokes in two"),
            (EraserStyle.Nudge,    "Nudge - push ink aside"),
        };
        foreach (var (st, label) in styleNames)
        {
            var rb = new RadioButton { Content = label, FontSize = 12, GroupName = "EraserStyle", IsChecked = Surface.EraserStyle == st };
            rb.Checked += (_, _) =>
            {
                Surface.EraserStyle = st;
                _library.LastEraserStyle = st;
                ScheduleSave();
                SelectTool("Eraser");
            };
            panel.Children.Add(rb);
        }

        var sizeLabel = new TextBlock { FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        var sizeSlider = new Slider { Minimum = 0, Maximum = 80, StepFrequency = 2, Value = _library.EraserSize };
        void SyncSizeLabel() => sizeLabel.Text = _library.EraserSize <= 0
            ? "Eraser size: auto (follows pen size)"
            : $"Eraser size: {_library.EraserSize:0}";
        SyncSizeLabel();
        sizeSlider.ValueChanged += (_, args) =>
        {
            _library.EraserSize = args.NewValue;
            Surface.EraserSize = args.NewValue;
            SyncSizeLabel();
            ScheduleSave();
        };
        panel.Children.Add(sizeLabel);
        panel.Children.Add(sizeSlider);

        fly.Content = panel;
        chip.ContextFlyout = fly;

        _eraserChip = chip;
        PresetPanel.Children.Add(chip);
    }

    private void RefreshEraserChip()
    {
        RefreshPenSelection();   // the lift now shows which tool is active (#3-batch4)
    }

    private Flyout CreatePresetFlyout(PenPreset p, Microsoft.UI.Xaml.Shapes.Path bodyPath, Microsoft.UI.Xaml.Shapes.Path colPath)
    {
        var fly = new Flyout();
        fly.Opening += (_, _) =>
        {
            var panel = new StackPanel { Spacing = 8, Width = 272 };

            var nameBox = new TextBox { Header = "Name", Text = p.Name };
            nameBox.TextChanged += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(nameBox.Text)) p.Name = nameBox.Text.Trim();
                ScheduleSave();
            };
            panel.Children.Add(nameBox);

            var typeCombo = new ComboBox
            {
                Header = "Pen type",
                SelectedIndex = -1,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            string[] penNames = { "Standard pen", "Brush pen", "Fountain pen", "Highlighter", "Pencil", "Marker (chisel)", "Calligraphy",
                                  "Crayon", "Watercolour", "Monoline", "Rollerball", "Gel pen", "Ballpoint", "Felt-tip",
                                  "Oil", Loc.T("Pen.Charcoal"), Loc.T("Pen.Airbrush"),
                                  Loc.T("Pen.Marker1"), Loc.T("Pen.Marker2"), Loc.T("Pen.Marker3"),
                                  Loc.T("Pen.SpeedPen"), Loc.T("Pen.FlowPen"), Loc.T("Pen.DipPen"), Loc.T("Pen.Dotted"), Loc.T("Pen.Dashed"),
                                  Loc.T("Pen.Pencil1"), Loc.T("Pen.Pencil2"), Loc.T("Pen.GraphiteStick"), Loc.T("Pen.Chalk"),
                                  Loc.T("Pen.OilPastel"), Loc.T("Pen.DryBrush"), Loc.T("Pen.Spatter"), Loc.T("Pen.Hatch"), Loc.T("Pen.Halftone") };
            // Rows up to Airbrush are the pen's own number; from Marker 1 on (73, 75) the numbers run on from 101.
            static PenType TypeOfRow(int row) => row <= (int)PenType.Airbrush
                ? (PenType)row : PenType.Marker1 + (row - (int)PenType.Airbrush - 1);
            for (int ti = 0; ti < penNames.Length; ti++)
            {
                var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                try { rowPanel.Children.Add(MakeIconPath(PenIconData(TypeOfRow(ti)), Color.FromArgb(255, 0x8a, 0x88, 0x82), 13)); } catch { }
                rowPanel.Children.Add(new TextBlock { Text = penNames[ti], VerticalAlignment = VerticalAlignment.Center });
                typeCombo.Items.Add(new ComboBoxItem { Content = rowPanel });
            }
            // Clamp: a saved pen can carry a PenType ordinal this build no longer has
            // (the user's own settings hold Pen=18 against a 14-member enum), and an
            // out-of-range SelectedIndex throws straight out of a ComboBox setter.
            typeCombo.SelectedIndex = p.Pen is >= PenType.Marker1 and <= PenType.Halftone
                ? (int)PenType.Airbrush + 1 + (p.Pen - PenType.Marker1)
                : System.Math.Clamp((int)p.Pen, 0, (int)PenType.Airbrush);
            typeCombo.SelectionChanged += (_, _) =>
            {
                if (typeCombo.SelectedIndex < 0) return;
                p.Pen = TypeOfRow(typeCombo.SelectedIndex);
                var (bd, cd) = PenChipData(p.Pen);
                bodyPath.Data = ParseGeometry(bd);
                colPath.Data = ParseGeometry(cd);
                if (_activePresetId == p.Id) Surface.Pen = p.Pen;
                ScheduleSave();
            };
            panel.Children.Add(typeCombo);

            ColorPicker? pickerRef = null;
            void SetColor(Color c)
            {
                var hex = ColorUtil.ToHex(c);
                p.Color = hex;
                colPath.Fill = new SolidColorBrush(c);
                if (_activePresetId == p.Id) Surface.PenColor = c;

                _library.RecentColors.Remove(hex);
                _library.RecentColors.Insert(0, hex);
                if (_library.RecentColors.Count > 16) _library.RecentColors.RemoveAt(16);

                ScheduleSave();
            }

            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var hex in QuickColors)
            {
                var c = ColorUtil.Parse(hex);
                var sb = new Button
                {
                    Padding = new Thickness(3),
                    Content = new Ellipse
                    {
                        Width = 16, Height = 16,
                        Fill = new SolidColorBrush(c),
                        Stroke = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)),
                        StrokeThickness = 1
                    }
                };
                sb.Click += (_, _) =>
                {
                    SetColor(c);
                    if (pickerRef != null)
                    {
                        _syncingUi = true;
                        pickerRef.Color = c;
                        _syncingUi = false;
                    }
                };
                swatches.Children.Add(sb);
            }
            panel.Children.Add(swatches);

            panel.Children.Add(new TextBlock { Text = "Recent colours", FontSize = 11, Opacity = 0.7 });
            var recents = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var hex in _library.RecentColors.Take(8))
            {
                var c = ColorUtil.Parse(hex);
                var rb = new Button
                {
                    Padding = new Thickness(3),
                    Content = new Ellipse
                    {
                        Width = 16, Height = 16,
                        Fill = new SolidColorBrush(c),
                        Stroke = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)),
                        StrokeThickness = 1
                    }
                };
                rb.Click += (_, _) =>
                {
                    SetColor(c);
                    if (pickerRef != null)
                    {
                        _syncingUi = true;
                        pickerRef.Color = c;
                        _syncingUi = false;
                    }
                };
                recents.Children.Add(rb);
            }
            if (_library.RecentColors.Count == 0)
            {
                recents.Children.Add(new TextBlock { Text = "None yet", FontSize = 11, Opacity = 0.5, Margin = new Thickness(4, 2, 0, 2) });
            }
            panel.Children.Add(recents);

            // Custom colour now opens the system picker (the Copic ring / HSL /
            // RGB wheel) rather than an inline box; the quick + recent swatches
            // above stay for one-tap reuse. pickerRef stays null, which the
            // swatch handlers already treat as "no inline picker to sync".
            var customBtn = new Button { Content = "Custom colour…", HorizontalAlignment = HorizontalAlignment.Stretch };
            customBtn.Click += (_, _) => OpenColorPicker(customBtn, ColorUtil.Parse(p.Color), SetColor);
            panel.Children.Add(customBtn);

            var sizeLabel = new TextBlock { Text = $"Size: {p.Size:0.#}", FontSize = 12 };
            var size = new Slider { Minimum = 1, Maximum = 24, StepFrequency = 0.5, Value = p.Size };
            size.ValueChanged += (_, args) =>
            {
                p.Size = (float)args.NewValue;
                sizeLabel.Text = $"Size: {p.Size:0.#}";
                if (_activePresetId == p.Id) Surface.PenSize = p.Size;
                ScheduleSave();
            };
            panel.Children.Add(sizeLabel);
            panel.Children.Add(size);

            var sensLabel = new TextBlock { Text = $"Pressure response: {p.Sens:0.0}×", FontSize = 12 };
            var sens = new Slider { Minimum = 0.2, Maximum = 2.5, StepFrequency = 0.1, Value = p.Sens };
            sens.ValueChanged += (_, args) =>
            {
                p.Sens = (float)args.NewValue;
                sensLabel.Text = $"Pressure response: {p.Sens:0.0}×";
                if (_activePresetId == p.Id) Surface.PenSensitivity = p.Sens;
                ScheduleSave();
            };
            panel.Children.Add(sensLabel);
            panel.Children.Add(sens);

            var stabLabel = new TextBlock { Text = $"Stabiliser: {p.Stabiliser * 100:0}%", FontSize = 12 };
            var stab = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 5, Value = p.Stabiliser * 100 };
            stab.ValueChanged += (_, args) =>
            {
                p.Stabiliser = (float)args.NewValue / 100f;
                stabLabel.Text = $"Stabiliser: {p.Stabiliser * 100:0}%";
                if (_activePresetId == p.Id) Surface.PenStabiliser = p.Stabiliser;
                ScheduleSave();
            };
            panel.Children.Add(stabLabel);
            panel.Children.Add(stab);

            // Pressure response (#curve): Soft / Hard presets, or a Custom
            // curve with THREE draggable points — all move vertically, the
            // outer two move sideways as well. The engine interpolates
            // piecewise-linearly through (0,0), the three points, and (1,1).
            const double cvW = 240, cvH = 116, cvPad = 12;
            double plotW = cvW - 2 * cvPad, plotH = cvH - 2 * cvPad;

            double[] cpts = p.PressureCurve is { Count: >= 6 } pc6
                ? new[] { (double)pc6[0], pc6[1], pc6[2], pc6[3], pc6[4], pc6[5] }
                : p.PressureCurve is { Count: >= 3 } pc3
                    ? new[] { 0.25, Math.Clamp(pc3[1] - 0.15, 0.02, 0.98), 0.5, (double)pc3[1], 0.75, Math.Clamp(pc3[1] + 0.35, 0.02, 0.98) }
                    : new[] { 0.25, 0.25, 0.5, 0.5, 0.75, 0.75 };   // identity diagonal

            var modeCombo = new ComboBox
            {
                Header = "Pressure response",
                ItemsSource = new[] { "Soft (thickens easily)", "Hard (needs pressure)", "Custom curve", "Simple (2 points)" },
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var curveHost = new Grid { Width = cvW, Height = cvH, HorizontalAlignment = HorizontalAlignment.Left };
            curveHost.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            });
            var curveCanvas = new Canvas();
            curveHost.Children.Add(curveCanvas);
            curveCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
            {
                X1 = cvPad, Y1 = cvPad + plotH, X2 = cvPad + plotW, Y2 = cvPad,
                Stroke = new SolidColorBrush(Color.FromArgb(50, 128, 128, 128)),
                StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 }
            });
            var poly = new Microsoft.UI.Xaml.Shapes.Polyline
            {
                Stroke = new SolidColorBrush(Surface.Accent), StrokeThickness = 2.5
            };
            curveCanvas.Children.Add(poly);
            var knobs = new Microsoft.UI.Xaml.Shapes.Ellipse[3];
            for (int ki = 0; ki < 3; ki++)
            {
                knobs[ki] = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = 15, Height = 15,
                    Fill = new SolidColorBrush(Surface.Accent),
                    Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 2
                };
                curveCanvas.Children.Add(knobs[ki]);
            }
            var curveCaption = new TextBlock
            {
                Text = "Drag the dots — the outer two slide sideways too.",
                FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap
            };

            double PxX(double x) => cvPad + x * plotW;
            double PxY(double y) => cvPad + (1 - y) * plotH;
            void RedrawCurve()
            {
                poly.Points = new PointCollection
                {
                    new Point(PxX(0), PxY(0)),
                    new Point(PxX(cpts[0]), PxY(cpts[1])),
                    new Point(PxX(cpts[2]), PxY(cpts[3])),
                    new Point(PxX(cpts[4]), PxY(cpts[5])),
                    new Point(PxX(1), PxY(1))
                };
                for (int ki = 0; ki < 3; ki++)
                {
                    Canvas.SetLeft(knobs[ki], PxX(cpts[ki * 2]) - 7.5);
                    Canvas.SetTop(knobs[ki], PxY(cpts[ki * 2 + 1]) - 7.5);
                }
            }
            void CommitCurve()
            {
                p.PressureCurve = new List<float>
                {
                    (float)cpts[0], (float)cpts[1], (float)cpts[2],
                    (float)cpts[3], (float)cpts[4], (float)cpts[5]
                };
                if (_activePresetId == p.Id) Surface.PenPressureCurve = p.PressureCurve;
                ScheduleSave();
            }
            int dragKnob = -1;
            curveHost.PointerPressed += (s2, e2) =>
            {
                var pt = e2.GetCurrentPoint(curveHost).Position;
                double best = 24 * 24; dragKnob = -1;
                for (int ki = 0; ki < 3; ki++)
                {
                    double dx = pt.X - PxX(cpts[ki * 2]), dy = pt.Y - PxY(cpts[ki * 2 + 1]);
                    double d2 = dx * dx + dy * dy;
                    if (d2 < best) { best = d2; dragKnob = ki; }
                }
                if (dragKnob >= 0) curveHost.CapturePointer(e2.Pointer);
            };
            curveHost.PointerMoved += (s2, e2) =>
            {
                if (dragKnob < 0) return;
                var pt = e2.GetCurrentPoint(curveHost).Position;
                double ny = Math.Clamp(1 - (pt.Y - cvPad) / plotH, 0, 1);
                cpts[dragKnob * 2 + 1] = ny;
                if (dragKnob != 1)   // the middle point keeps its x; the outer two slide
                {
                    double nx = Math.Clamp((pt.X - cvPad) / plotW, 0.02, 0.98);
                    if (dragKnob == 0) nx = Math.Min(nx, cpts[2] - 0.05);
                    else nx = Math.Max(nx, cpts[2] + 0.05);
                    cpts[dragKnob * 2] = Math.Clamp(nx, 0.02, 0.98);
                }
                RedrawCurve();
                CommitCurve();
            };
            curveHost.PointerReleased += (s2, e2) => { dragKnob = -1; curveHost.ReleasePointerCaptures(); };

            // Simple mode (#curve v2): two pinned control points - output at zero
            // pressure and output at full pressure - plus a bend. Baked down to
            // the legacy 6-float list so the renderer needs no change.
            var simplePanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
            var zeroLabel = new TextBlock { FontSize = 12 };
            var zeroSlider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 5 };
            var fullLabel = new TextBlock { FontSize = 12 };
            var fullSlider = new Slider { Minimum = 10, Maximum = 100, StepFrequency = 5 };
            var bendLabel = new TextBlock { FontSize = 12 };
            var bendSlider = new Slider { Minimum = -100, Maximum = 100, StepFrequency = 10 };
            simplePanel.Children.Add(zeroLabel); simplePanel.Children.Add(zeroSlider);
            simplePanel.Children.Add(fullLabel); simplePanel.Children.Add(fullSlider);
            simplePanel.Children.Add(bendLabel); simplePanel.Children.Add(bendSlider);

            void SyncSimpleLabels()
            {
                zeroLabel.Text = $"Width at zero pressure: {zeroSlider.Value:0}%";
                fullLabel.Text = $"Width at full pressure: {fullSlider.Value:0}%";
                bendLabel.Text = bendSlider.Value switch
                {
                    < -5 => $"Response: eases in ({-bendSlider.Value:0}%)",
                    > 5 => $"Response: jumps early ({bendSlider.Value:0}%)",
                    _ => "Response: linear"
                };
            }
            void LoadSimple()
            {
                var r = p.PressureResponse ?? PressureCurve2.FromLegacy(p.PressureCurve) ?? new PressureCurve2();
                zeroSlider.Value = Math.Clamp(r.Out0 * 100, 0, 100);
                fullSlider.Value = Math.Clamp(r.Out100 * 100, 10, 100);
                bendSlider.Value = Math.Clamp(r.Bend * 100, -100, 100);
                SyncSimpleLabels();
            }
            void CommitSimple()
            {
                var r = p.PressureResponse ??= new PressureCurve2();
                r.Out0 = (float)zeroSlider.Value / 100f;
                r.Out100 = (float)fullSlider.Value / 100f;
                r.Bend = (float)bendSlider.Value / 100f;
                p.PressureCurve = r.ToLegacyPoints();
                if (_activePresetId == p.Id) Surface.PenPressureCurve = p.PressureCurve;
                SyncSimpleLabels();
                ScheduleSave();
            }

            bool syncingCurve = true;
            modeCombo.SelectedIndex = p.PressureResponse != null ? 3
                : p.PressureCurve is { Count: >= 6 } ? 2
                : p.PressureCurve is { Count: >= 3 } lm ? (lm[1] > 0.5f ? 0 : 1)
                : 2;   // null (linear) shows Custom with the identity diagonal, untouched until dragged
            curveHost.Visibility = modeCombo.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            curveCaption.Visibility = curveHost.Visibility;
            simplePanel.Visibility = modeCombo.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            if (modeCombo.SelectedIndex == 3) LoadSimple();
            zeroSlider.ValueChanged += (_, _) => { if (!syncingCurve) CommitSimple(); };
            fullSlider.ValueChanged += (_, _) => { if (!syncingCurve) CommitSimple(); };
            bendSlider.ValueChanged += (_, _) => { if (!syncingCurve) CommitSimple(); };
            modeCombo.SelectionChanged += (_, _) =>
            {
                if (syncingCurve) return;
                if (modeCombo.SelectedIndex != 3) p.PressureResponse = null;
                switch (modeCombo.SelectedIndex)
                {
                    case 0: p.PressureCurve = new List<float> { 0f, 0.6f, 1f }; break;
                    case 1: p.PressureCurve = new List<float> { 0f, 0.2f, 1f }; break;
                    case 2: CommitCurve(); break;   // adopt the drawn points
                    case 3: LoadSimple(); CommitSimple(); break;
                }
                if (_activePresetId == p.Id) Surface.PenPressureCurve = p.PressureCurve;
                curveHost.Visibility = modeCombo.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
                curveCaption.Visibility = curveHost.Visibility;
                simplePanel.Visibility = modeCombo.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
                ScheduleSave();
            };
            syncingCurve = false;

            RedrawCurve();
            panel.Children.Add(modeCombo);
            panel.Children.Add(curveHost);
            panel.Children.Add(curveCaption);
            panel.Children.Add(simplePanel);

            panel.Children.Add(new TextBlock
            {
                Text = "Brush and fountain pens react most: press lightly for a hairline, hard for a broad stroke. Stabiliser smooths out pen jitter.",
                FontSize = 11,
                Opacity = 0.7,
                TextWrapping = TextWrapping.Wrap
            });

            var del = new Button { Content = "Delete this pen", HorizontalAlignment = HorizontalAlignment.Stretch };
            del.Click += (_, _) =>
            {
                if (_library.Pens.Count <= 1)
                {
                    ShowProblem("Keep at least one pen — add another first.");
                    return;
                }
                fly.Hide();
                _library.Pens.Remove(p);
                if (_activePresetId == p.Id) ApplyPreset(_library.Pens[0]);
                else SyncPenStrip();
                ScheduleSave();
            };
            panel.Children.Add(del);

            fly.Content = panel;
        };
        fly.Closed += (_, _) => SyncPenStrip(); // refresh tooltips/icons after edits
        return fly;
    }

    private void ApplyPreset(PenPreset p)
    {
        Surface.Pen = p.Pen;
        Surface.PenColor = ColorUtil.Parse(p.Color);
        Surface.PenSize = p.Size;
        Surface.PenOpacity = p.Opacity;
        Surface.PenSensitivity = p.Sens;
        Surface.PenStabiliser = p.Stabiliser;
        Surface.PenPressureCurve = p.PressureCurve;
        _activePresetId = p.Id;
        SelectTool("Pen");
        SyncPenStrip();
        // accent-follow (#6-batch2): the app tints itself to the active pen.
        // Applied visually only — the stored manual AccentColor is untouched,
        // so switching back to Manual restores the user's own pick.
        if (_library.AccentFollow == "Pen")
            try { ApplyAccentLive(ColorUtil.Parse(p.Color)); } catch { }
        SyncPenRowColour();
        ToolUiChanged?.Invoke();
    }

    /// <summary>25.5: the user picked a colour for typed words. InkSurface owns
    /// the live value and has never known what a library is; this is the shell
    /// remembering it, which is the same division the font and the size use.</summary>
    private void OnTextColourChosen(string hex)
    {
        if (_library == null) return;
        _library.DefaultTextColor = hex;
        ScheduleSave();
        SyncPenRowColour();
    }

    /// <summary>The pen row's ink swatch (V3 K.9). It opens the same COPIC ring
    /// the dial's centre disc opens, centred on ITSELF - so with the radial dial
    /// switched off the wheel still arrives around the control that summoned it
    /// rather than in the middle of the window.</summary>
    private void PenRowColour_Click(object sender, RoutedEventArgs e)
    {
        // 16.3: white AND UNUSABLE. The dial refuses the press on its dot and
        // PenBar never wires the tap at all; this row is the third surface the
        // section names, and it was the one that still opened the wheel on a
        // subject that cannot take a colour.
        if (ColourInert) return;
        var tl = PenRowColourBtn.TransformToVisual(RootGrid).TransformPoint(new Point(0, 0));
        var at = new Point(tl.X + PenRowColourBtn.ActualWidth / 2, tl.Y + PenRowColourBtn.ActualHeight / 2);
        var p = ActivePreset() ?? _library.Pens.FirstOrDefault();

        // 16.9 / 25.1: a recolourable SELECTION takes the wheel before the pen
        // does. This row, PenBar's dot and the dial's dot are the three surfaces
        // 16.3 names, and until 25 only the dial actually recoloured a selection
        // from them - the other two quietly retyped the pen instead.
        var subject = SelectionState.Current;
        if (subject is { Any: true, CanRecolour: true, SetInk: not null })
        {
            var from = subject.Ink ?? (p != null ? ColorUtil.Parse(p.Color) : PageTheme.OnSurface);
            ColorPickerService.Open(at, from, c => subject.SetInk!(c),
                                    SyncPenRowColour, centreOnPoint: true);
            return;
        }

        // 25.5: Text tool with nothing selected - the wheel is about the words
        // the user is about to type, and about the box open under the caret.
        if (_toolTag == "Text")
        {
            ColorPickerService.Open(at, Surface.TextColourNow,
                c => { Surface.SetTextColour(c); SyncPenRowColour(); },
                null, centreOnPoint: true);
            return;
        }

        if (p == null) return;
        ColorPickerService.Open(at, ColorUtil.Parse(p.Color), c =>
        {
            p.Color = ColorUtil.ToHex(c);
            ApplyPreset(p);
            ScheduleSave();
        }, null, centreOnPoint: true);
    }

    /// <summary>Keeps the pen row's ink swatch showing the live colour.</summary>
    private void SyncPenRowColour()
    {
        try
        {
            // 16.3, the legacy row's half of "in the dial AND IN THE PEN ROW":
            // WHITE when the subject cannot be recoloured. Not muted, not dimmed -
            // white is the one fill that cannot be read as a colour the subject
            // carries, which is the same choice ToolWheel and PenBar make.
            if (ColourInert)
            {
                PenRowColourDot.Fill = new SolidColorBrush(Microsoft.UI.Colors.White);
                return;
            }
            // 16.9 / 25.1: with a recolourable subject in hand the dot reports
            // THE SUBJECT'S colour, which is what the dial's dot has shown since
            // 16.9. A control that opens on the selection has to report the
            // selection, or the swatch is a promise about the wrong thing.
            if (SelectionState.Current is { Any: true, CanRecolour: true, Ink: { } subjectInk })
            {
                PenRowColourDot.Fill = new SolidColorBrush(subjectInk);
                return;
            }
            // 25.5: in the Text tool the dot is the colour the next box gets.
            if (_toolTag == "Text")
            {
                PenRowColourDot.Fill = new SolidColorBrush(Surface.TextColourNow);
                return;
            }
            var p = ActivePreset() ?? _library?.Pens.FirstOrDefault();
            PenRowColourDot.Fill = new SolidColorBrush(
                p != null ? ColorUtil.Parse(p.Color) : Microsoft.UI.Colors.Transparent);
        }
        catch { }
    }

    /// <summary>16.3: the colour circle goes WHITE and unusable "in the dial AND
    /// IN THE PEN ROW" for a subject that cannot be recoloured. With 17.17's
    /// setting on this row IS the pen row, so it asks the same question of the
    /// same object as ToolWheel and PenBar and the three cannot disagree.</summary>
    private static bool ColourInert => SelectionState.Current is { Any: true, CanRecolour: false };

    private async void AddPreset_Click(object sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("Name this pen", $"My {Surface.Pen}");
        if (name == null) return;
        var p = new PenPreset
        {
            Name = name,
            Pen = Surface.Pen,
            Color = ColorUtil.ToHex(Surface.PenColor),
            Size = Surface.PenSize,
            Sens = Surface.PenSensitivity,
            Stabiliser = Surface.PenStabiliser,
            PressureCurve = Surface.PenPressureCurve
        };
        _library.Pens.Add(p);
        _activePresetId = p.Id;
        SyncPenStrip();
        ScheduleSave();
        ShowStatus($"Saved pen “{name}”. Right-click it to change its type, colour or feel.");
    }

    // =======================================================================
    // Notebook tree
    // =======================================================================
    private NotePage NewPage(string name, Notebook? parentNotebook = null)
    {
        var nb = parentNotebook ?? _curNb ?? ResolveSelection().nb;
        return new NotePage
        {
            Name = name,
            Background = nb?.DefaultBackground ?? _library.DefaultBackground,
            Grid = nb?.DefaultGrid ?? _library.DefaultGrid,
            GridSpacing = nb?.DefaultGridSpacing ?? _library.DefaultGridSpacing
        };
    }

    private void BuildTree()
    {
        // Everything starts collapsed; remember what the user expanded so a
        // rebuild (after add / rename / reorder / move) keeps their state (#29).
        var expanded = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Scan(IList<TreeViewNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.IsExpanded && n.Content != null) expanded.Add(n.Content);
                Scan(n.Children);
            }
        }
        Scan(NotebookTree.RootNodes);

        NotebookTree.RootNodes.Clear();
        foreach (var nb in _library.Notebooks)
        {
            var nbNode = new TreeViewNode { Content = nb, IsExpanded = expanded.Contains(nb) };
            foreach (var sec in nb.Sections)
            {
                var secNode = new TreeViewNode { Content = sec, IsExpanded = expanded.Contains(sec) };
                foreach (var pg in sec.Pages)
                    secNode.Children.Add(new TreeViewNode { Content = pg });
                nbNode.Children.Add(secNode);
            }
            NotebookTree.RootNodes.Add(nbNode);
        }
    }

    private TreeViewNode? FindNode(object content)
    {
        TreeViewNode? Walk(IList<TreeViewNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (ReferenceEquals(n.Content, content)) return n;
                var hit = Walk(n.Children);
                if (hit != null) return hit;
            }
            return null;
        }
        return Walk(NotebookTree.RootNodes);
    }

    // Right-click on a tree item: rename / delete / move / lock (#39)
    private void NotebookTree_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        // walk up to the TreeViewItem that was clicked
        var el = e.OriginalSource as DependencyObject;
        while (el != null && el is not TreeViewItem)
            el = VisualTreeHelper.GetParent(el);
        if (el is not TreeViewItem item) return;
        var node = NotebookTree.NodeFromContainer(item);
        if (node?.Content == null) return;
        _selNode = node;
        NotebookTree.SelectedNode = node;

        var fly = new MenuFlyout();
        void Add(string txt, RoutedEventHandler h)
        {
            var it = new MenuFlyoutItem { Text = txt };
            it.Click += h;
            fly.Items.Add(it);
        }
        Add("Rename…", Rename_Click);
        Add("Delete…", DeleteItem_Click);
        fly.Items.Add(new MenuFlyoutSeparator());
        Add("Move up", MoveUp_Click);
        Add("Move down", MoveDown_Click);
        if (node.Content is Section or NotePage)
            Add("Move to…", MoveTo_Click);
        if (node.Content is Notebook nb)
        {
            fly.Items.Add(new MenuFlyoutSeparator());
            Add(nb.PasswordHash == null ? "Lock…" : "Remove lock…", LockToggle_Click);
        }
        fly.ShowAt(NotebookTree, e.GetPosition(NotebookTree));
        e.Handled = true;
    }

    // Keep the tree tidy: only the notebook/section being worked on expands.
    private void ExpandCurrentInTree()
    {
        foreach (var nbNode in NotebookTree.RootNodes)
        {
            if (!ReferenceEquals(nbNode.Content, _curNb)) continue;
            nbNode.IsExpanded = true;
            foreach (var secNode in nbNode.Children)
                if (ReferenceEquals(secNode.Content, _curSec))
                    secNode.IsExpanded = true;
        }
    }

    private async void NotebookTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        object? item = args.InvokedItem;
        if (item is TreeViewNode node) item = node.Content;
        if (item == null) return;
        var prevSel = _selNode;
        _selNode = FindNode(item);

        if (item is NotePage page)
        {
            var (nb, sec) = FindContext(page);
            if (nb != null && sec != null)
            {
                if (PageLeaveClosePolicy.DecideLeavePage(_curPage?.Id ?? Guid.Empty, page.Id, flushOk: false, LeavePageRoute.User) == LeavePageDecision.Nothing)
                    return;
                if (!await EnsureUnlockedAsync(nb))
                {
                    RestoreTreeSelection(prevSel);
                    return;
                }
                if (await SwitchToPageUserAsync(nb, sec, page) == LeavePageResult.Stay)
                    RestoreTreeSelection(prevSel);
            }
        }
    }

    private void RestoreTreeSelection(TreeViewNode? prevSel)
    {
        _selNode = prevSel;
        try { NotebookTree.SelectedNode = prevSel; } catch { }
    }

    // ---- password locking (#23) ----
    private static string HashPw(string pw)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(pw)));
    }

    private async Task<string?> PromptPasswordAsync(string title)
    {
        var box = new PasswordBox { PlaceholderText = "Password" };
        var dlg = new ContentDialog
        {
            Title = title,
            Content = box,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        return await dlg.ShowAsync() == ContentDialogResult.Primary && box.Password.Length > 0 ? box.Password : null;
    }

    /// <summary>Round 10 (OWNER RULING 2026-11-19, locked notebooks, "ask everywhere"): the unlock prompt the app already has, for the notebook that
    /// holds <paramref name="item"/> (a notebook, a section or a page) NOW. Every delete (the tree's and the gallery's, of a page, a section and a
    /// notebook) and every "Move to..." out of a notebook asks this first, before anything is stopped or moved. False (cancelled, or a wrong
    /// password): the command does nothing at all.</summary>
    private async Task<bool> EnsureItemUnlockedAsync(object item)
    {
        var nb = ItemScope.OwnerNow(_library, item);
        return nb == null || await EnsureUnlockedAsync(nb);
    }

    private async Task<bool> EnsureUnlockedAsync(Notebook nb)
    {
        if (nb.PasswordHash == null || _unlockedNotebooks.Contains(nb.Id)) return true;
        var pw = await PromptPasswordAsync($"“{nb.Name}” is locked");
        if (pw == null) return false;
        if (HashPw(pw) == nb.PasswordHash) { _unlockedNotebooks.Add(nb.Id); return true; }
        ShowProblem("Incorrect password.");
        return false;
    }

    private async void LockToggle_Click(object sender, RoutedEventArgs e)
    {
        var (nb, _, _) = ResolveSelection();
        if (nb == null) { ShowStatus("Select a notebook to lock or unlock."); return; }
        if (nb.PasswordHash == null)
        {
            var pw = await PromptPasswordAsync($"Set a password to lock “{nb.Name}”");
            if (pw == null) return;
            nb.PasswordHash = HashPw(pw);
            _unlockedNotebooks.Add(nb.Id);
            ScheduleSave();
            ShowStatus($"“{nb.Name}” is locked — it'll ask for the password when you open it.");
        }
        else
        {
            var pw = await PromptPasswordAsync($"Enter the password to remove the lock on “{nb.Name}”");
            if (pw == null) return;
            if (HashPw(pw) == nb.PasswordHash)
            {
                nb.PasswordHash = null;
                ScheduleSave();
                ShowStatus($"“{nb.Name}” is unlocked.");
            }
            else ShowProblem("Incorrect password.");
        }
    }

    private async Task<Color?> PickColorAsync(string title, Color initial)
    {
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            ColorSpectrumShape = ColorSpectrumShape.Box,
            Color = initial
        };
        // The palette mark (Icons.Palette) is authored and measured but NOT in
        // use: the user asked for it to be held back until they have decided
        // where a picker mark belongs. Re-adding it here is a one-line change.
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        head.Children.Add(new TextBlock
        {
            Text = title,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        var dlg = new ContentDialog
        {
            Title = head,
            Content = picker,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        return await dlg.ShowAsync() == ContentDialogResult.Primary ? picker.Color : null;
    }

    private (Notebook?, Section?) FindContext(NotePage page)
    {
        foreach (var nb in _library.Notebooks)
            foreach (var sec in nb.Sections)
                if (sec.Pages.Contains(page))
                    return (nb, sec);
        return (null, null);
    }

    private (Notebook? nb, Section? sec, NotePage? pg) FindPageById(Guid? id)
    {
        if (id == null) return (null, null, null);
        foreach (var nb in _library.Notebooks)
            foreach (var sec in nb.Sections)
                foreach (var pg in sec.Pages)
                    if (pg.Id == id) return (nb, sec, pg);
        return (null, null, null);
    }

    // Loads the page the user worked on last (so the startup picker sits over it),
    // skipping locked notebooks; falls back to the first available page.
    private void OpenStartupPage()
    {
        var (nb, sec, pg) = FindPageById(_library.LastPageId);
        if (pg != null && nb!.PasswordHash == null)
        {
            SwitchToPageInternal(nb, sec!, pg);
            return;
        }
        foreach (var n in _library.Notebooks)
        {
            if (n.PasswordHash != null) continue;
            if (n.Sections.Count == 0) n.Sections.Add(new Section { Name = "Section 1" });
            var s = n.Sections[0];
            if (s.Pages.Count == 0) s.Pages.Add(NewPage("Page 1"));
            BuildTree();
            SwitchToPageInternal(n, s, s.Pages[0]);
            return;
        }
        OpenFirstPage();
    }

    private void OpenFirstPage()
    {
        bool seeded = false;
        if (_library.Notebooks.Count == 0)
        {
            // A library with zero notebooks is legitimate (the user deleted the
            // last one) and now loads normally — seed a fresh notebook so they
            // land in a usable app rather than an empty shell.
            _library.Notebooks.Add(new Notebook { Name = "My Notebook" });
            seeded = true;
        }
        var nb = _library.Notebooks[0];
        if (nb.Sections.Count == 0)
            nb.Sections.Add(new Section { Name = "Section 1" });
        var sec = nb.Sections[0];
        if (sec.Pages.Count == 0)
            sec.Pages.Add(NewPage("Page 1"));
        if (seeded) BuildTree();   // the tree was built before the notebook existed
        SwitchToPageInternal(nb, sec, sec.Pages[0]);
    }

    private bool ContainsCurrentPage(object? target)
    {
        if (_curPage == null || target == null) return false;
        return target switch
        {
            NotePage pg => ReferenceEquals(pg, _curPage),
            Section sec => sec.Pages.Contains(_curPage),
            Notebook nb => nb.Sections.Any(s => s.Pages.Contains(_curPage)),
            _ => false,
        };
    }

    private Task<LeavePageResult> GateLeaveCurrentPageAsync(Guid targetPageId)
    {
        return PageLeaveClosePolicy.GateLeavePageAsync(
            currentPageId: _curPage?.Id ?? Guid.Empty,
            targetPageId: targetPageId,
            route: LeavePageRoute.User,
            tryCheckFlush: () => TryFlushSurfaceTexts("leave page", releasing: false, notify: false),
            isPromptOpen: () => _leaveOrCloseDialogOpen,
            setPromptOpen: open => _leaveOrCloseDialogOpen = open,
            askUser: () => TryShowTextFlushPromptAsync(
                PageLeaveClosePolicy.LeaveTitleKey,
                PageLeaveClosePolicy.LeaveBodyKey,
                PageLeaveClosePolicy.LeaveStayKey,
                PageLeaveClosePolicy.LeaveGoKey),
            markPageTold: id => _textFlushNotice.MarkPageTold(id),
            onStay: () =>
            {
                if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();
                Surface.FocusUnflushableTextBox();
            });
    }

    private async Task<bool> ConfirmLeaveForDeleteAsync(object? target)
    {
        if (!ContainsCurrentPage(target)) return true;
        return await GateLeaveCurrentPageAsync(Guid.Empty) == LeavePageResult.Proceed;
    }

    private async Task<LeavePageResult> SwitchToPageUserAsync(Notebook nb, Section sec, NotePage page, Action? beforeSwitch = null)
    {
        var gate = await GateLeaveCurrentPageAsync(page.Id);
        if (gate != LeavePageResult.Proceed) return gate;
        beforeSwitch?.Invoke();
        return SwitchToPageInternal(nb, sec, page) ? LeavePageResult.Proceed : LeavePageResult.Stay;
    }

    private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)
    {
        if (_leaveOrCloseDialogOpen) return false;
        bool pageChanged = !ReferenceEquals(_curPage, page);
        // §56 and speed round 2, step 2 (F6; owner rulings 2026-11-30, 2026-12-14):
        // LoadPage below tears every live text box down, so (a) sweep empty boxes
        // made this visit and run the guarded RELEASING text flush FIRST, before
        // deciding whether the outgoing page needs a save; (b) ask
        // PageLeaveSavePolicy.NeedsSave whether anything was unsaved before this
        // switch, changed by the flush/sweep, or failed to flush. Only when true
        // run the departure SaveNow(releasing: true); a plain look at another page
        // costs 0 synchronous saves.
        if (_curPage != null)
        {
            bool unsavedBefore = _hasContentChange;
            int discarded = 0;
            try { discarded = Surface.DiscardEmptyBoxesOnRelease(); } catch { }
            bool flushOk = TryFlushSurfaceTexts("page switch", releasing: true, notify: false);
            bool flushChanged = Surface.HasUnsavedFlushChange;
            if (PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk, LibraryStore.WriteError != null))
                SaveNow(releasing: true);
            else
                NotifyTextFlushOutcome(_curPage.Id, flushOk, allowNotice: true);
        }
        // Round 4c: the "Leave anyway" token (MarkPageTold) is good for THIS departure save only.
        _textFlushNotice.ClearDepartureTokens();
        _curNb = nb;
        _curSec = sec;
        _curPage = page;
        // CONCEPTS-REF 71.4: registered BEFORE LoadPage. If LoadPage throws, App logs it and the
        // window carries on with this page, so what is typed here must already be saved as the
        // active page's. (Nothing saves between here and the end of LoadPage, so the outgoing
        // page's mark still covers what LoadPage writes to it.)
        LibraryStore.SetActivePage(page);

        EndContrastSession();   // a new page is never a continuation of the last one's edit
        Surface.LoadPage(page);
        // (c) F6: merge the recent-pages and LastPageId saves into ONE debounced
        // post-load ScheduleSave (navigation-only so rapid read-only flips cost 0
        // synchronous departure saves; lands by autosave, edit-switch, or close).
        bool navChanged = false;
        if (_uiReady) { LibraryStore.RecordRecent(_library, nb, sec, page); navChanged = true; }
        if (_library.LastPageId != page.Id)
        {
            _library.LastPageId = page.Id;   // remembered for "Continue" at startup
            navChanged = true;
        }
        if (navChanged) ScheduleSave(navigationOnly: true);
        // §paper-theme: the page that is now active carries its own ground and
        // the whole shell derives from it. Immediate - a page must never appear
        // for a frame wearing the previous page's chrome.
        SyncThemeToPage(immediate: true);
        if (pageChanged && !_suppressPageFade)
        {
            // gentle cross-fade so the new page eases in rather than snapping
            Surface.Opacity = 0.25;
            FadeTo(Surface, 1, 200, collapseAtEnd: false);
        }
        CrumbText.Text = $"{nb.Name} ▸ {sec.Name} ▸ {page.Name}";
        _chromeBars?.SyncReadouts();   // the floating bar carries the page name now

        // accent-follow (#6-batch2): tint the app to the notebook's colour
        if (_library.AccentFollow == "Notebook")
            try { ApplyAccentLive(ColorUtil.Parse(nb.Color)); } catch { }

        // per-notebook text defaults (#10-roadmap)
        var (efFont, efSize) = EffectiveTextDefaults();
        Surface.PendingFontFamily = efFont;
        Surface.PendingFontSize = efSize;

        _syncingUi = true;
        GridRadios.SelectedIndex = Math.Max(0, Array.IndexOf(GridKindMap, page.Grid));
        SpacingSlider.Value = page.GridSpacing;
        SyncPageSizeUi(page);
        _syncingUi = false;

        // The floating settings panel is built from the page and, on its grid
        // editor page, EDITS A SNAPSHOT of it. Left alone across a page turn that
        // snapshot still belongs to the page the user left, and the next control
        // they touch writes it onto this one. Told here, at the one place
        // _curPage is assigned, and after the ground has been pushed so the
        // panel rebuilds under the new page's palette.
        _settingsWin?.OnPageChanged();

        ApplyPenRowVisibility();
        UpdateUndoButtons();
        UpdateFormatBarVisibility();
        ExpandCurrentInTree();
        SyncAudioPlaybackStateForCurrentPage();
        return true;
    }

    private async Task<string?> PromptAsync(string title, string initial)
    {
        var box = new TextBox { Text = initial, SelectionStart = initial.Length };
        var dlg = new ContentDialog
        {
            Title = title,
            Content = box,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        var result = await dlg.ShowAsync();
        return result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text)
            ? box.Text.Trim()
            : null;
    }

    private async Task<bool> ConfirmAsync(string message)
    {
        var dlg = new ContentDialog
        {
            Title = "Are you sure?",
            Content = message,
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };
        return await dlg.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void AddNotebook_Click(object sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("New notebook", $"Notebook {_library.Notebooks.Count + 1}");
        if (name == null) return;
        if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;
        var nb = new Notebook { Name = name };
        var sec = new Section { Name = "Section 1" };
        var pg = NewPage("Page 1");
        sec.Pages.Add(pg);
        nb.Sections.Add(sec);
        _library.Notebooks.Add(nb);
        BuildTree();
        SwitchToPageInternal(nb, sec, pg);
        ScheduleSave();
    }

    private async void AddSection_Click(object sender, RoutedEventArgs e)
    {
        var (nb, _, _) = ResolveSelection();
        if (nb == null) { ShowStatus("Select a notebook first."); return; }
        var name = await PromptAsync("New section", $"Section {nb.Sections.Count + 1}");
        if (name == null) return;
        if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;
        var sec = new Section { Name = name };
        var pg = NewPage("Page 1");
        sec.Pages.Add(pg);
        nb.Sections.Add(sec);
        BuildTree();
        SwitchToPageInternal(nb, sec, pg);
        ScheduleSave();
    }

    private async void AddPage_Click(object sender, RoutedEventArgs e)
    {
        var (nb, sec, _) = ResolveSelection();
        if (nb == null || sec == null) { ShowStatus("Select a section (or a page in it) first."); return; }
        var name = await PromptAsync("New page", $"Page {sec.Pages.Count + 1}");
        if (name == null) return;
        if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;
        var pg = NewPage(name);
        sec.Pages.Add(pg);
        BuildTree();
        SwitchToPageInternal(nb, sec, pg);
        ScheduleSave();
    }

    private (Notebook? nb, Section? sec, NotePage? pg) ResolveSelection()
    {
        var content = _selNode?.Content;
        switch (content)
        {
            case NotePage pg:
            {
                var (nb, sec) = FindContext(pg);
                return (nb, sec, pg);
            }
            case Section sec:
            {
                var nb = _library.Notebooks.FirstOrDefault(n => n.Sections.Contains(sec));
                return (nb, sec, null);
            }
            case Notebook nb:
                return (nb, null, null);
            default:
                return (_curNb, _curSec, _curPage);
        }
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        var content = _selNode?.Content;
        if (content == null) { ShowStatus("Select an item in the tree first."); return; }
        string current = content switch
        {
            Notebook nb => nb.Name,
            Section sec => sec.Name,
            NotePage pg => pg.Name,
            _ => ""
        };
        var name = await PromptAsync("Rename", current);
        if (name == null) return;
        switch (content)
        {
            case Notebook nb: nb.Name = name; break;
            case Section sec: sec.Name = name; break;
            case NotePage pg: pg.Name = name; LibraryStore.InvalidatePage(pg); break;
        }
        BuildTree();
        if (_curNb != null && _curSec != null && _curPage != null)
            CrumbText.Text = $"{_curNb.Name} ▸ {_curSec.Name} ▸ {_curPage.Name}";
        Surface.Refresh();
        ScheduleSave();
    }

    private async void DeleteItem_Click(object sender, RoutedEventArgs e)
    {
        var content = _selNode?.Content;
        if (content == null) { ShowStatus("Select an item in the tree first."); return; }
        if (!await EnsureItemUnlockedAsync(content)) return;   // round 10 (OWNER RULING 2026-11-19): a locked notebook asks to unlock first

        switch (content)
        {
            case Notebook nb:
                if (!await ConfirmAsync($"Move notebook “{nb.Name}” and everything inside it to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(nb)) return;
                break;
            case Section sec:
            {
                if (!await ConfirmAsync($"Move section “{sec.Name}” and all its pages to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(sec)) return;
                break;
            }
            case NotePage pg:
            {
                if (!await ConfirmAsync($"Move page “{pg.Name}” to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(pg)) return;
                break;
            }
        }

        // Round 9 (round 8 review M1): the ONE road of every delete - stop and decide a recording on what is being moved, then move it
        await DeleteThroughRecorderAsync(content, () =>
        {
            _selNode = null;
            BuildTree();
            if (_curPage == null || FindContext(_curPage).Item1 == null)
                OpenFirstPage();
            else
                _textFlushNotice.ClearDepartureTokens();
            ScheduleSave();
        });
    }

    // Order notebooks / sections / pages by creation date. Tag = "scope:dir",
    // e.g. "pg:desc", "sec:asc", "nb:desc". Manual order is via Move up/down.
    private void Order_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not string tag) return;
        var parts = tag.Split(':');
        if (parts.Length != 2) return;
        string scope = parts[0];
        bool asc = parts[1] == "asc";
        var (selNb, selSec, _) = ResolveSelection();

        switch (scope)
        {
            case "nb":
                ReorderBy(_library.Notebooks, asc, n => n.CreatedTicks);
                ShowStatus(asc ? "Notebooks: oldest first." : "Notebooks: newest first.");
                break;
            case "sec":
            {
                var nbs = selNb != null ? new List<Notebook> { selNb } : _library.Notebooks;
                foreach (var nb in nbs) ReorderBy(nb.Sections, asc, s => s.CreatedTicks);
                ShowStatus(asc ? "Sections: oldest first." : "Sections: newest first.");
                break;
            }
            default: // pages
            {
                List<Section> targets = selSec != null ? new() { selSec }
                    : selNb != null ? selNb.Sections.ToList()
                    : _library.Notebooks.SelectMany(n => n.Sections).ToList();
                foreach (var sec in targets)
                {
                    ReorderBy(sec.Pages, asc, p => p.CreatedTicks);
                    LibraryStore.InvalidatePages(sec.Pages);
                }
                ShowStatus(asc ? "Pages: oldest first." : "Pages: newest first.");
                break;
            }
        }
        BuildTree();
        ScheduleSave();
    }

    private static void ReorderBy<T>(List<T> list, bool asc, Func<T, long> key)
    {
        var sorted = asc ? list.OrderBy(key).ToList() : list.OrderByDescending(key).ToList();
        list.Clear();
        list.AddRange(sorted);
    }

    // ---- manual reordering (replaces the old drag-reorder that lost notes) ----
    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(+1);

    private void MoveSelected(int delta)
    {
        var content = _selNode?.Content;
        if (content == null) { ShowStatus("Select an item in the tree first."); return; }
        bool moved = false;
        switch (content)
        {
            case Notebook nb:
                moved = MoveInList(_library.Notebooks, nb, delta);
                break;
            case Section sec:
            {
                var owner = _library.Notebooks.FirstOrDefault(n => n.Sections.Contains(sec));
                if (owner != null) moved = MoveInList(owner.Sections, sec, delta);
                break;
            }
            case NotePage pg:
            {
                var (_, sec) = FindContext(pg);
                if (sec != null) moved = MoveInList(sec.Pages, pg, delta);
                if (moved) LibraryStore.InvalidatePage(pg);
                break;
            }
        }
        if (!moved) return;
        BuildTree();
        var node = FindNode(content);
        if (node != null)
        {
            _selNode = node;
            try { NotebookTree.SelectedNode = node; } catch { }
        }
        ScheduleSave();
    }

    private static bool MoveInList<T>(IList<T> list, T item, int delta)
    {
        int i = list.IndexOf(item);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return false;
        list.RemoveAt(i);
        list.Insert(j, item);
        return true;
    }

    // Move a section to another notebook, or a page to another section, with no
    // data loss (this is the safe replacement for cross-notebook drag).
    private async void MoveTo_Click(object sender, RoutedEventArgs e)
    {
        var content = _selNode?.Content;
        if (content is Section sec)
        {
            var owner = _library.Notebooks.FirstOrDefault(n => n.Sections.Contains(sec));
            var targets = _library.Notebooks.Where(n => !ReferenceEquals(n, owner)).ToList();
            if (targets.Count == 0) { ShowStatus("There's no other notebook to move this section into."); return; }
            if (owner != null && !await EnsureUnlockedAsync(owner)) return;   // round 10 (OWNER RULING 2026-11-19): out of a locked notebook asks to unlock first
            int pick = await PickFromAsync("Move section to notebook", targets.Select(n => n.Name).ToList());
            if (pick < 0) return;
            owner?.Sections.Remove(sec);
            targets[pick].Sections.Add(sec);
            BuildTree();
            RefreshCrumb();
            ScheduleSave();
            ShowStatus($"Moved section “{sec.Name}” to “{targets[pick].Name}”.");
        }
        else if (content is NotePage pg)
        {
            var (curNb, curSec) = FindContext(pg);
            var dests = _library.Notebooks
                .SelectMany(n => n.Sections.Select(s => (Nb: n, Sec: s)))
                .Where(t => !ReferenceEquals(t.Sec, curSec))
                .ToList();
            if (dests.Count == 0) { ShowStatus("There's no other section to move this page into."); return; }
            if (curNb != null && !await EnsureUnlockedAsync(curNb)) return;   // round 10 (OWNER RULING 2026-11-19): out of a locked notebook asks to unlock first
            int pick = await PickFromAsync("Move page to section",
                dests.Select(t => $"{t.Nb.Name} ▸ {t.Sec.Name}").ToList());
            if (pick < 0) return;
            curSec?.Pages.Remove(pg);
            dests[pick].Sec.Pages.Add(pg);
            BuildTree();
            RefreshCrumb();
            ScheduleSave();
            ShowStatus($"Moved page “{pg.Name}” to “{dests[pick].Sec.Name}”.");
        }
        else
        {
            ShowStatus("Select a section or a page to move it elsewhere.");
        }
    }

    private async Task<int> PickFromAsync(string title, List<string> options)
    {
        var combo = new ComboBox
        {
            ItemsSource = options,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var dlg = new ContentDialog
        {
            Title = title,
            Content = combo,
            PrimaryButtonText = "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        return await dlg.ShowAsync() == ContentDialogResult.Primary ? combo.SelectedIndex : -1;
    }

    private void RefreshCrumb()
    {
        if (_curPage == null) return;
        var (nb, sec) = FindContext(_curPage);
        if (nb != null && sec != null)
        {
            _curNb = nb;
            _curSec = sec;
            CrumbText.Text = $"{nb.Name} ▸ {sec.Name} ▸ {_curPage.Name}";
        }
    }

    // =======================================================================
    // Search across all notes, incl. handwriting OCR (#18)
    // =======================================================================
    private sealed class SearchHit
    {
        public Notebook Nb = null!;
        public Section Sec = null!;
        public NotePage Page = null!;
        public string Display = "";
        public TextElement? TextHit;   // the text box that matched, if any
        public bool OcrHit;            // matched recognised handwriting
        public string Query = "";
        public override string ToString() => Display;
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = RunSearchAsync(SearchBox.Text); }
    }

    // Set once ink analysis fails, so a broken analyzer can't take the whole
    // search down with it — typed text and names remain searchable.
    private static bool _inkAnalysisBroken;

    private async Task RunSearchAsync(string q)
    {
        q = (q ?? "").Trim();
        SearchResults.ItemsSource = null;
        if (q.Length == 0) { SearchStatus.Text = ""; return; }
        SearchStatus.Text = "Searching…";
        string ql = q.ToLowerInvariant();
        var hits = new List<SearchHit>();
        bool indexedSomething = false;

        try
        {
            foreach (var nb in _library.Notebooks)
                foreach (var sec in nb.Sections)
                    foreach (var pg in sec.Pages)
                    {
                        try
                        {
                            // lazily OCR handwriting that hasn't been indexed yet
                            if (!_inkAnalysisBroken && string.IsNullOrEmpty(pg.OcrText) && pg.Strokes.Count > 0)
                            {
                                await IndexHandwritingAsync(pg);
                                indexedSomething = true;
                            }
                            // remember WHERE the match is so clicking a result can jump there (#46)
                            var textHit = pg.Texts.FirstOrDefault(t => RtfToText(t.Rtf).ToLowerInvariant().Contains(ql));
                            bool ocrHit = (pg.OcrText ?? "").ToLowerInvariant().Contains(ql);
                            string hay = ($"{nb.Name} {sec.Name} {pg.Name} {pg.OcrText}").ToLowerInvariant();
                            if (textHit != null || ocrHit || hay.Contains(ql))
                                hits.Add(new SearchHit
                                {
                                    Nb = nb, Sec = sec, Page = pg,
                                    Display = $"{nb.Name} ▸ {sec.Name} ▸ {pg.Name}",
                                    TextHit = textHit, OcrHit = ocrHit, Query = ql
                                });
                        }
                        catch
                        {
                            // one bad page must never abort the whole search
                        }
                    }
        }
        catch { }

        SearchResults.ItemsSource = hits;
        SearchStatus.Text = hits.Count == 0 ? "No matches." : $"{hits.Count} match{(hits.Count == 1 ? "" : "es")}.";
        if (indexedSomething) ScheduleSave(); // persist the new OCR index
    }

    private async void SearchResult_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SearchHit hit) return;
        if (PageLeaveClosePolicy.DecideLeavePage(_curPage?.Id ?? Guid.Empty, hit.Page.Id, flushOk: false, LeavePageRoute.User) == LeavePageDecision.Nothing)
        {
            // the page is already open: just put the gallery and the flyout away, no reload
            SearchBtn.Flyout?.Hide();
            if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();
            return;
        }
        if (!await EnsureUnlockedAsync(hit.Nb)) return;
        if (await SwitchToPageUserAsync(hit.Nb, hit.Sec, hit.Page, beforeSwitch: BuildTree) != LeavePageResult.Proceed)
        {
            SearchBtn.Flyout?.Hide();   // Stay: the gallery close already happened in onStay
            return;
        }

        // the search flyout is anchored to the gallery's button when the gallery is up: put both away
        // BEFORE the jump so the page is on screen when it centres
        SearchBtn.Flyout?.Hide();
        if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();

        // jump to the exact spot the text was found (#46)
        try
        {
            if (hit.TextHit != null)
            {
                Surface.CenterOnWorld(hit.TextHit.X + hit.TextHit.Width / 2, hit.TextHit.Y + 30);
            }
            else if (hit.OcrHit)
            {
                var rect = await FindInkWordRectAsync(hit.Page, hit.Query);
                if (rect is Rect r)
                    Surface.CenterOnWorld(r.X + r.Width / 2, r.Y + r.Height / 2);
            }
        }
        catch { /* navigation is best-effort */ }
    }

    // Re-analyses the page's ink to locate the matched word's bounding box.
    private static async Task<Rect?> FindInkWordRectAsync(NotePage page, string query)
    {
        try
        {
            if (_inkAnalysisBroken || page.Strokes.Count == 0) return null;
            var analyzer = new Windows.UI.Input.Inking.Analysis.InkAnalyzer();
            var builder = new Windows.UI.Input.Inking.InkStrokeBuilder();
            foreach (var s in page.Strokes)
            {
                if (s.Points.Count < 2) continue;
                var pts = s.Points.Select(p =>
                    new Windows.UI.Input.Inking.InkPoint(new Windows.Foundation.Point(p.X, p.Y), p.Pressure));
                analyzer.AddDataForStroke(builder.CreateStrokeFromInkPoints(pts, System.Numerics.Matrix3x2.Identity));
            }
            await analyzer.AnalyzeAsync();
            var words = analyzer.AnalysisRoot.FindNodes(Windows.UI.Input.Inking.Analysis.InkAnalysisNodeKind.InkWord);
            foreach (var w in words)
            {
                var word = (Windows.UI.Input.Inking.Analysis.InkAnalysisInkWord)w;
                if (word.RecognizedText.ToLowerInvariant().Contains(query))
                    return word.BoundingRect;
            }
        }
        catch { }
        return null;
    }

    // Recognise handwriting on a page with the Windows ink analyzer and cache it.
    private static async Task IndexHandwritingAsync(NotePage page)
    {
        try
        {
            if (page.Strokes.Count == 0) { page.OcrText = " "; LibraryStore.InvalidatePage(page); return; }
            var analyzer = new Windows.UI.Input.Inking.Analysis.InkAnalyzer();
            var builder = new Windows.UI.Input.Inking.InkStrokeBuilder();
            foreach (var s in page.Strokes)
            {
                if (s.Points.Count < 2) continue;
                var pts = s.Points.Select(p =>
                    new Windows.UI.Input.Inking.InkPoint(new Windows.Foundation.Point(p.X, p.Y), p.Pressure));
                var stroke = builder.CreateStrokeFromInkPoints(pts, System.Numerics.Matrix3x2.Identity);
                analyzer.AddDataForStroke(stroke);
            }
            await analyzer.AnalyzeAsync();
            var words = analyzer.AnalysisRoot.FindNodes(Windows.UI.Input.Inking.Analysis.InkAnalysisNodeKind.InkWord);
            var sb = new System.Text.StringBuilder();
            foreach (var w in words)
                sb.Append(((Windows.UI.Input.Inking.Analysis.InkAnalysisInkWord)w).RecognizedText).Append(' ');
            page.OcrText = sb.Length > 0 ? sb.ToString() : " ";
            LibraryStore.InvalidatePage(page);
        }
        catch
        {
            page.OcrText = " "; // mark as attempted so we don't retry endlessly
            LibraryStore.InvalidatePage(page);
            _inkAnalysisBroken = true;
        }
    }

    // =======================================================================
    // Handwriting → text / maths (phase 2 #35): recognise the lasso-selected
    // strokes and replace them with an editable text box.
    // =======================================================================
    private static async Task<string?> RecognizeStrokesAsync(IReadOnlyList<PenStroke> strokes)
    {
        try
        {
            var analyzer = new Windows.UI.Input.Inking.Analysis.InkAnalyzer();
            var builder = new Windows.UI.Input.Inking.InkStrokeBuilder();
            int added = 0;
            foreach (var s in strokes)
            {
                if (s.Points.Count < 2) continue;
                var pts = s.Points.Select(p =>
                    new Windows.UI.Input.Inking.InkPoint(new Windows.Foundation.Point(p.X, p.Y), p.Pressure));
                analyzer.AddDataForStroke(builder.CreateStrokeFromInkPoints(pts, System.Numerics.Matrix3x2.Identity));
                added++;
            }
            if (added == 0) return null;
            await analyzer.AnalyzeAsync();
            var lines = analyzer.AnalysisRoot.FindNodes(Windows.UI.Input.Inking.Analysis.InkAnalysisNodeKind.Line);
            var sb = new System.Text.StringBuilder();
            foreach (var l in lines)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(((Windows.UI.Input.Inking.Analysis.InkAnalysisLine)l).RecognizedText);
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task ConvertSelectionAsync(bool math)
    {
        try
        {
            var strokes = Surface.SelectedStrokes.ToList();
            if (strokes.Count == 0) { ShowStatus("Lasso-select some handwriting first."); return; }
            // §58.11 R1: the text lands on the active layer. Asked BEFORE the
            // handwriting is read and deleted, so a refusal costs nothing.
            if (!Surface.CanCreateOnActiveLayer()) return;
            var bounds = Surface.SelectionBoundsWorld;
            ShowStatus("Reading your handwriting…");
            var text = await RecognizeStrokesAsync(strokes);
            if (string.IsNullOrWhiteSpace(text)) { ShowProblem("Couldn't read that handwriting — try selecting a full word or line."); return; }

            if (math)
            {
                var expr = NormalizeMathText(text);
                text = CalcEngine.TryEvaluate(expr, true, out double val, out _)
                    ? $"{expr} = {val:G10}"
                    : expr;   // couldn't evaluate: still insert the recognised expression
            }

            // §58.11 R1, again: the recogniser awaited, and the layer may have
            // been hidden meanwhile. Never delete the handwriting and then have
            // the text refused.
            if (!Surface.CanCreateOnActiveLayer()) return;
            if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem("The selection is locked"); return; }   // undoable; Audit 20.10: stop on failed flush
            double x = bounds.IsEmpty ? 100 : bounds.X;
            double y = bounds.IsEmpty ? 100 : bounds.Y;
            double w = bounds.IsEmpty ? 320 : Math.Max(220, bounds.Width + 60);
            Surface.AddTextElement(x, y, w,
                PlainToRtf(text, _library.DefaultFont, (float)_library.DefaultFontSize, ContrastHexForPage()));
            ShowStatus(math ? "Converted to maths." : "Converted to text — tap it with the Text tool to edit.");
        }
        catch (Exception ex)
        {
            ShowProblem("Convert failed: " + ex.Message);
        }
    }

    // Text inserted programmatically should be readable on the page: use the
    // opposite of the background (ivory on dark pages, near-black on light).
    private string ContrastHexForPage() =>
        ColorUtil.IsDark(ColorUtil.Parse(_curPage?.Background ?? "#FFFFFF")) ? "#FAF9F5" : "#141413";

    // Common handwriting-recognition slips for maths input.
    private static string NormalizeMathText(string t) => t
        .Replace("×", "*").Replace("÷", "/").Replace("−", "-").Replace("–", "-")
        .Replace("^", "^").Replace(",", ".").Replace(" ", "");

    private static string PlainToRtf(string text, string font, float size, string hexColor)
    {
        var body = new System.Text.StringBuilder();
        foreach (var ch in text)
        {
            if (ch is '\\' or '{' or '}') body.Append('\\').Append(ch);
            else if (ch == '\n') body.Append("\\par ");
            else if (ch == '\r') { }
            else if (ch > 127) body.Append("\\u").Append((int)ch).Append('?');
            else body.Append(ch);
        }
        int halfPts = Math.Max(8, (int)Math.Round(size * 2));
        var c = ColorUtil.Parse(hexColor);
        return "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 " + font + ";}}" +
               "{\\colortbl ;\\red" + c.R + "\\green" + c.G + "\\blue" + c.B + ";}" +
               "\\f0\\cf1\\fs" + halfPts + " " + body + "}";
    }

    // §59.5 (TODO 8.22): search, the Markdown export and the AI page context.
    // This was the gallery card's leaky walker a second time - it kept the font
    // names, colour-table semicolons and generator string of every box - so it
    // now reads the RTF the same way the card does.
    private static string RtfToText(string rtf) => RtfPlainText.Extract(rtf);

    // =======================================================================
    // Notebook gallery (#16)
    // =======================================================================
    private static readonly (string Hex, string Name)[] NotebookColours =
    {
        ("#D97757", "Clay"), ("#6A9BCC", "Sky"), ("#788C5D", "Sage"), ("#D32F2F", "Red"),
        ("#FBC02D", "Amber"), ("#7B1FA2", "Violet"), ("#3A3A38", "Graphite"), ("#2E7D6B", "Teal")
    };

    private void OpenGallery_Click(object sender, RoutedEventArgs e) => ShowGallery(launcher: false);

    // Shows the gallery as an overlay. launcher = the startup picker variant
    // (welcome title + "Continue where I left off").
    private void ShowGallery(bool launcher, Notebook? nb = null)
    {
        // return leg of the connected transition: the page contracts onto the
        // card it was opened from, under the gallery fading in (C3)
        if (!launcher && GalleryPanel.Visibility != Visibility.Visible) MorphPageToCard();
        _galleryLauncher = launcher;
        _galleryNb = nb;
        // The dial lives inside CanvasArea at ZIndex 60, above GalleryPanel — it
        // has to be told to stand down rather than being covered up (V3 A.2).
        _toolWheel?.SetVisible(false);
        _chromeBars?.SetVisible(false);   // ...and so do the two bars that hang off it
        BuildGallery();
        // mirror of CloseGallery's dissolve: settle inward from 1.035 with the
        // same Sine curve, so open and close read as one motion reversed
        FadeIn(GalleryPanel, 220, pop: false);
        SwellScale(GalleryPanel, 1.035, 1.0, 180);
        _fsChrome?.RepaintPinned();   // over the gallery the window's buttons take its ink
        // start-screen top bar: settings takes the hamburger's spot, crumb hides
        BtnSidebar.Visibility = Visibility.Collapsed;
        BtnSettings.Visibility = Visibility.Visible;
        CrumbText.Visibility = Visibility.Collapsed;
    }

    private void CloseGallery()
    {
        // liquid dissolve: the glass swells slightly as it fades away (#51)
        SwellScale(GalleryPanel, null, 1.035, 180);
        FadeOut(GalleryPanel, 160);
        _galleryLauncher = false;
        _galleryNb = null;
        ApplyPenRowVisibility();   // back on a page: the dial comes back with it
        _fsChrome?.RepaintPinned();
        BtnSidebar.Visibility = Visibility.Visible;
        BtnSettings.Visibility = Visibility.Collapsed;
        CrumbText.Visibility = Visibility.Visible;
        RefreshOpenPageChrome();
    }

    // Round 4c (suspect d): a click on the open page no longer reloads it, so a notebook renamed or
    // recoloured in the gallery is no longer refreshed by that reload. Refresh the crumb text and the
    // notebook accent here, WITHOUT reloading the page (nothing on the canvas is touched).
    private void RefreshOpenPageChrome()
    {
        if (_curPage == null) return;
        RefreshCrumb();
        if (_library.AccentFollow == "Notebook" && _curNb != null)
            try { ApplyAccentLive(ColorUtil.Parse(_curNb.Color)); } catch { }
    }

    private void CloseGallery_Click(object sender, RoutedEventArgs e) => CloseGallery();

    // Rename the labels on an x-y / x-y-z axes shape (#28-batch2).
    // `owner` is the page the axes are on: the page can turn while the dialog is up (71.4).
    private async Task EditAxisLabelsAsync(NotePage owner, ShapeElement ax)
    {
        bool threeD = ax.Kind == ShapeKind.AxesXYZ;
        var bx = new TextBox { Header = "Horizontal axis", Text = ax.AxisLabelX ?? "x" };
        var by = new TextBox { Header = "Vertical axis", Text = ax.AxisLabelY ?? "y" };
        var bz = new TextBox { Header = "Depth axis", Text = ax.AxisLabelZ ?? "z", Visibility = threeD ? Visibility.Visible : Visibility.Collapsed };
        var panel = new StackPanel { Spacing = 8, Width = 320 };
        panel.Children.Add(bx);
        panel.Children.Add(by);
        if (threeD) panel.Children.Add(bz);
        panel.Children.Add(new TextBlock { Text = "Leave a field as x/y/z for the default label.", FontSize = 12, Opacity = 0.7 });
        var dlg = new ContentDialog
        {
            Title = "Axis labels",
            Content = panel,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        PageWrites.SetAxisLabels(owner, ax,
            string.IsNullOrWhiteSpace(bx.Text) || bx.Text == "x" ? null : bx.Text.Trim(),
            string.IsNullOrWhiteSpace(by.Text) || by.Text == "y" ? null : by.Text.Trim(),
            string.IsNullOrWhiteSpace(bz.Text) || bz.Text == "z" ? null : bz.Text.Trim());
        Surface.Refresh();
        ScheduleSave();
    }

    // Visual emoji picker for notebook covers (#cust-roadmap): a tappable grid of
    // common study/subject emoji plus a free-text field for anything else.
    // Returns null on cancel, "" to clear, or the chosen emoji.
    private async Task<string?> PickEmojiAsync(string? current)
    {
        string[] choices =
        {
            "📓", "📔", "📕", "📗", "📘", "📙", "📚", "📝",
            "🧮", "📐", "📏", "🧪", "🧬", "🔬", "🔭", "⚗️",
            "💻", "⌨️", "🌍", "🗺️", "🏛️", "⚖️", "🎨", "🎵",
            "🧠", "❤️", "⭐", "🔥", "🌱", "☕", "🏀", "✈️"
        };
        var box = new TextBox { Text = current ?? "", PlaceholderText = "…or type any emoji", Margin = new Thickness(0, 10, 0, 0) };
        var grid = new GridView { MaxWidth = 380, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
        foreach (var em in choices)
            grid.Items.Add(new Border
            {
                Width = 40, Height = 40, Tag = em,
                Child = new TextBlock { Text = em, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            });
        var panel = new StackPanel { Width = 400 };
        panel.Children.Add(grid);
        panel.Children.Add(box);
        var dlg = new ContentDialog
        {
            Title = "Notebook cover",
            Content = panel,
            PrimaryButtonText = "OK",
            SecondaryButtonText = "Remove emoji",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        grid.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is Border b && b.Tag is string em) box.Text = em;
        };
        var res = await dlg.ShowAsync();
        if (res == ContentDialogResult.Primary) return box.Text;
        if (res == ContentDialogResult.Secondary) return "";
        return null;
    }

    private void GalleryBack_Click(object sender, RoutedEventArgs e)
    {
        _galleryNb = null;
        BuildGallery();
    }

    private void BuildGallery()
    {
        GalleryHost.Children.Clear();
        // liquid transition when moving between the grid and a notebook (#51):
        // the content fades in while gliding up into place
        GalleryHost.Opacity = 0;
        FadeTo(GalleryHost, 1, 180, collapseAtEnd: false);
        SlideNudge(GalleryHost, 0, 22);

        bool detail = _galleryNb != null;
        GalleryBackBtn.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        GalleryNbBtn.Visibility = detail ? Visibility.Collapsed : Visibility.Visible;
        GalleryFolderBtn.Visibility = detail ? Visibility.Collapsed : Visibility.Visible;
        GallerySecBtn.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        GallerySaveBtn.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;

        if (detail)
        {
            GalleryTitle.Text = _galleryNb!.Name;
            GallerySubtitle.Text = "Pick a page to work on — or create a new section or page.";
            GalleryContinueBtn.Visibility = Visibility.Collapsed;
            BuildNotebookDetail(_galleryNb!);
            return;
        }

        GalleryTitle.Text = _galleryLauncher ? "Welcome back" : "Notebooks";
        GallerySubtitle.Text = _galleryLauncher
            ? "Choose a notebook to browse its sections and pages — or continue where you left off."
            : "Click a notebook to browse its sections and pages · right-click for colour, folder, rename, lock.";

        var (lnb, lsec, lpg) = FindPageById(_library.LastPageId);
        if (lpg != null)   // launcher AND gallery: always offer the way back
        {
            GalleryContinueBtn.Content = new TextBlock
            {
                Text = $"Continue: {lnb!.Name}, {lsec!.Name}, {lpg.Name}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 380
            };
            ToolTipService.SetToolTip(GalleryContinueBtn, $"{lnb.Name} ▸ {lsec!.Name} ▸ {lpg.Name}");
            GalleryContinueBtn.Visibility = Visibility.Visible;
        }
        else GalleryContinueBtn.Visibility = Visibility.Collapsed;

        BuildRecentsRow();
        BuildTrashRow();

        // ungrouped notebooks first
        var ungrouped = _library.Notebooks.Where(n => string.IsNullOrEmpty(n.Folder)).ToList();
        if (ungrouped.Count > 0) GalleryHost.Children.Add(BuildCardRow(ungrouped));

        // then each folder (union of declared folders and folders in use)
        var folders = _library.Folders
            .Concat(_library.Notebooks.Select(n => n.Folder ?? "").Where(f => f != ""))
            .Distinct().OrderBy(f => f).ToList();
        foreach (var folder in folders)
        {
            GalleryHost.Children.Add(new TextBlock
            {
                Text = "\U0001F4C1  " + folder,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Poppins"),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = 15,
                Opacity = 0.85,
                Margin = new Thickness(2, 6, 0, 0)
            });
            var inFolder = _library.Notebooks.Where(n => n.Folder == folder).ToList();
            GalleryHost.Children.Add(inFolder.Count > 0
                ? BuildCardRow(inFolder)
                : new TextBlock { Text = "(empty — move a notebook here)", Opacity = 0.5, FontSize = 12, Margin = new Thickness(4, 0, 0, 0) });
        }
    }

    private GridView BuildCardRow(List<Notebook> notebooks)
    {
        var gv = new GridView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
        foreach (var nb in notebooks) gv.Items.Add(MakeNotebookCard(nb));
        return gv;
    }

    // Animated per-instance hover glow shared by every gallery level — notebook
    // cards, section cards and page chips — breathing while hovered (#8-batch2).
    private static void AttachHoverGlow(FrameworkElement el, Color col, Brush? restBrush, Thickness restThickness, Thickness hoverThickness)
    {
        void SetBorder(Brush? b, Thickness th)
        {
            if (el is Border bd) { bd.BorderBrush = b; bd.BorderThickness = th; }
            else if (el is Control c) { c.BorderBrush = b; c.BorderThickness = th; }
        }
        // One brush + one timer for the element's whole lifetime: the glow eases
        // IN on enter and OUT on exit, and a re-entry mid-fade simply reverses
        // direction instead of stacking brushes/timers (#anim).
        LinearGradientBrush? glow = null;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? ramp = null;
        double target = 0;
        bool joined = false;

        void EnsureRamp()
        {
            if (ramp != null) return;
            ramp = el.DispatcherQueue.CreateTimer();
            ramp.Interval = TimeSpan.FromMilliseconds(33);
            ramp.Tick += (_, _) =>
            {
                if (glow == null) { ramp!.Stop(); return; }
                // out is a touch slower than in — the classic ease asymmetry.
                // In reaches full in ~3 ticks (~100ms); the old 0.11 took ~8
                // ticks (~264ms), which read as the glow arriving late (#glowlag).
                double step = target > glow.Opacity ? 0.26 : -0.07;
                double next = glow.Opacity + step;
                if ((step > 0 && next >= target) || (step < 0 && next <= target)) next = target;
                glow.Opacity = next;
                if (next >= 1)
                {
                    ramp!.Stop();
                }
                else if (next <= 0)
                {
                    ramp!.Stop();
                    SetBorder(restBrush, restThickness);
                    glow = null;
                }
            };
        }

        el.PointerEntered += (_, _) =>
        {
            if (glow == null)
            {
                glow = MakeColorGlowBrush(col);
                // First light on the NEXT frame, not a ramp interval (33ms) later:
                // start at the first eased step so the glow appears immediately and
                // the ramp keeps easing it the rest of the way in (#anim).
                glow.Opacity = 0.22;
                SetBorder(glow, restThickness);   // paint-only hover: geometry never changes
            }
            // Join the glow engine on ENTER so animated modes (Aurora, Breathe,
            // Shimmer…) drive the brush from the first frame. Registering only
            // once the fade completed left ~0.26s where the border was a frozen
            // gradient — which is exactly the "glow kicks in late" report
            // (#glowlag). Re-entry mid-fade-out re-joins here too, since the
            // exit handler unregisters.
            if (!joined) { RegisterGlowBrush(glow); joined = true; }
            target = 1;
            EnsureRamp();
            ramp!.Start();
        };
        el.PointerExited += (_, _) =>
        {
            if (glow == null) { SetBorder(restBrush, restThickness); return; }
            if (joined) { UnregisterGlowBrush(glow); joined = false; }   // let the fade own the opacity
            target = 0;
            EnsureRamp();
            ramp!.Start();
        };
    }

    // A glow gradient in an arbitrary colour (used per-notebook in the gallery).
    private static LinearGradientBrush MakeColorGlowBrush(Color c)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (alpha, offset) in new (byte, double)[]
                 { (0xE6, 0), (0x59, 0.35), (0x26, 0.5), (0x59, 0.65), (0xE6, 1) })
            b.GradientStops.Add(new GradientStop { Color = Color.FromArgb(alpha, c.R, c.G, c.B), Offset = offset });
        return b;
    }

    // Prefer the shared acrylic so cards read as liquid glass (#50).
    private static Brush GlassBrush(Brush fallback)
    {
        try
        {
            if (Application.Current.Resources["CardBrush"] is Brush b) return b;
        }
        catch { }
        return fallback;
    }

    private Border MakeNotebookCard(Notebook nb)
    {
        bool dark = ResolvedDark();
        var cardBg = GlassBrush(new SolidColorBrush(dark ? Color.FromArgb(255, 0x22, 0x21, 0x1F) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF)));
        var inkBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0xF4, 0xF2, 0xEC) : Color.FromArgb(255, 0x1B, 0x1A, 0x18));
        var col = ColorUtil.Parse(nb.Color);
        var card = new Border
        {
            Width = 188,
            Height = 134,
            Margin = new Thickness(0, 0, 14, 14),
            CornerRadius = new CornerRadius(12),
            Background = cardBg,
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
            BorderThickness = new Thickness(1)
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var strip = new Border { Background = new SolidColorBrush(col), CornerRadius = new CornerRadius(12, 12, 0, 0) };
        var stripGrid = new Grid();
        strip.Child = stripGrid;

        // Cover thumbnail of the notebook's first page. It fills in behind the
        // emoji/lock badges once the worker has it; until then — and for a
        // locked, empty or unrenderable notebook — the colour block stands alone.
        var coverPage = nb.PasswordHash == null
            ? nb.Sections.SelectMany(s => s.Pages).FirstOrDefault()
            : null;
        if (coverPage != null)
        {
            var cover = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
            stripGrid.Children.Add(cover);
            // Composite the preview over the notebook colour (not the dark page bg)
            // so the card keeps reading as its identity colour (#coverfix).
            LoadThumbAsync(cover, coverPage, 376, 120, true, 0.92, col);
        }

        if (nb.CoverEmoji != null)
        {
            stripGrid.Children.Add(new TextBlock
            {
                Text = nb.CoverEmoji,
                FontSize = 24,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        if (nb.PasswordHash != null)
        {
            stripGrid.Children.Add(new FontIcon
            {
                Glyph = "",
                FontSize = 16,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 8, 0)
            });
        }
        Grid.SetRow(strip, 0);

        var name = new TextBlock { Text = nb.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, Margin = new Thickness(12, 8, 12, 0), Foreground = inkBrush };
        Grid.SetRow(name, 1);

        int pages = nb.Sections.Sum(s => s.Pages.Count);
        var counts = new TextBlock { Text = $"{nb.Sections.Count} sections · {pages} pages", FontSize = 11, Opacity = 0.65, Margin = new Thickness(12, 2, 12, 10) };
        Grid.SetRow(counts, 2);

        grid.Children.Add(strip);
        grid.Children.Add(name);
        grid.Children.Add(counts);
        card.Child = grid;

        card.Tapped += async (_, _) =>
        {
            if (!await EnsureUnlockedAsync(nb)) return;
            _galleryNb = nb;             // drill into sections & pages
            BuildGallery();
        };

        // hover polish: the card glows in ITS OWN colour and keeps breathing (#51, #8-batch2)
        AttachHoverGlow(card, col, card.BorderBrush, new Thickness(1), new Thickness(1.6));

        card.ContextFlyout = BuildCardFlyout(nb, card);
        ToolTipService.SetToolTip(card, "Click to browse sections & pages · right-click for more");
        return card;
    }

    private MenuFlyout BuildCardFlyout(Notebook nb, FrameworkElement card)
    {
        var fly = new MenuFlyout();

        var openItem = new MenuFlyoutItem { Text = "Open first page" };
        openItem.Click += async (_, _) =>
        {
            if (!await EnsureUnlockedAsync(nb)) return;
            var from = BoundsInCanvas(card);
            var res = await OpenNotebookAsync(nb);
            if (res == LeavePageResult.Stay) return;
            CloseGallery();
            if (res == LeavePageResult.Proceed)
                MorphCardToPage(from, ColorUtil.Parse(nb.Color));
        };
        fly.Items.Add(openItem);
        fly.Items.Add(new MenuFlyoutSeparator());

        var colourSub = new MenuFlyoutSubItem { Text = "Colour" };
        foreach (var (hex, cname) in NotebookColours)
        {
            var h = hex;
            var it = new MenuFlyoutItem { Text = cname };
            it.Click += (_, _) => { nb.Color = h; ScheduleSave(); BuildGallery(); };
            colourSub.Items.Add(it);
        }
        colourSub.Items.Add(new MenuFlyoutSeparator());
        var customColour = new MenuFlyoutItem { Text = "Custom…" };
        customColour.Click += async (_, _) =>
        {
            var picked = await PickColorAsync($"Colour for “{nb.Name}”", ColorUtil.Parse(nb.Color));
            if (picked is not Color c) return;
            nb.Color = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            ScheduleSave();
            BuildGallery();
        };
        colourSub.Items.Add(customColour);
        fly.Items.Add(colourSub);

        var folderSub = new MenuFlyoutSubItem { Text = "Move to folder" };
        var none = new MenuFlyoutItem { Text = "(none)" };
        none.Click += (_, _) => { nb.Folder = null; ScheduleSave(); BuildGallery(); };
        folderSub.Items.Add(none);
        foreach (var f in _library.Folders.OrderBy(x => x))
        {
            var ff = f;
            var it = new MenuFlyoutItem { Text = f };
            it.Click += (_, _) => { nb.Folder = ff; ScheduleSave(); BuildGallery(); };
            folderSub.Items.Add(it);
        }
        var newF = new MenuFlyoutItem { Text = "New folder…" };
        newF.Click += async (_, _) =>
        {
            var f = await PromptAsync("New folder", "Folder");
            if (f == null) return;
            if (!_library.Folders.Contains(f)) _library.Folders.Add(f);
            nb.Folder = f;
            ScheduleSave();
            BuildGallery();
        };
        folderSub.Items.Add(newF);
        fly.Items.Add(folderSub);

        var rename = new MenuFlyoutItem { Text = "Rename" };
        rename.Click += async (_, _) =>
        {
            var n = await PromptAsync("Rename notebook", nb.Name);
            if (n == null) return;
            nb.Name = n; ScheduleSave(); BuildGallery(); BuildTree();
        };
        fly.Items.Add(rename);

        var emojiItem = new MenuFlyoutItem { Text = "Cover emoji…" };
        emojiItem.Click += async (_, _) =>
        {
            var e = await PickEmojiAsync(nb.CoverEmoji);
            if (e != null)
            {
                nb.CoverEmoji = string.IsNullOrWhiteSpace(e) ? null : e.Trim();
                ScheduleSave();
                BuildGallery();
            }
        };
        fly.Items.Add(emojiItem);

        var lockItem = new MenuFlyoutItem { Text = nb.PasswordHash == null ? "Lock…" : "Remove lock…" };
        lockItem.Click += (_, _) => { _selNode = FindNode(nb); LockToggle_Click(this, new RoutedEventArgs()); };
        fly.Items.Add(lockItem);

        fly.Items.Add(new MenuFlyoutSeparator());
        var delItem = new MenuFlyoutItem { Text = "Delete notebook…" };
        delItem.Click += async (_, _) =>
        {
            if (!await EnsureUnlockedAsync(nb)) return;
            if (!await ConfirmAsync($"Move notebook “{nb.Name}” and everything inside it to the trash?")) return;
            if (!await ConfirmLeaveForDeleteAsync(nb)) return;
            await DeleteThroughRecorderAsync(nb, () =>
            {
                _selNode = null;
                BuildTree();
                if (_curPage == null || FindContext(_curPage).Item1 == null) OpenFirstPage();
                else _textFlushNotice.ClearDepartureTokens();
                ScheduleSave();
                BuildGallery();
            });
        };
        fly.Items.Add(delItem);

        return fly;
    }

    // ---- notebook detail: sections with page chips (start-screen drill-down) ----
    private void BuildNotebookDetail(Notebook nb)
    {
        bool dark = ResolvedDark();
        var inkBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 0xF4, 0xF2, 0xEC) : Color.FromArgb(255, 0x1B, 0x1A, 0x18));
        var cardBg = GlassBrush(new SolidColorBrush(dark ? Color.FromArgb(255, 0x1C, 0x1B, 0x20) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF)));
        var chipBg = GlassBrush(new SolidColorBrush(dark ? Color.FromArgb(255, 0x27, 0x26, 0x2C) : Color.FromArgb(255, 0xF3, 0xF1, 0xEA)));
        var hairline = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128));
        var accent = new SolidColorBrush(ColorUtil.Parse(nb.Color));

        if (nb.Sections.Count == 0)
            GalleryHost.Children.Add(new TextBlock
            {
                Text = "This notebook is empty — click “New section” above to get started.",
                Opacity = 0.6, FontSize = 13, Margin = new Thickness(4, 8, 0, 0)
            });

        foreach (var sec in nb.Sections)
        {
            var s0 = sec;
            var secCard = new Border
            {
                Background = cardBg,
                BorderBrush = hairline,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 12, 16, 12)
            };
            // section cards share the same breathing hover glow as the other levels (#8-batch2)
            AttachHoverGlow(secCard, ColorUtil.Parse(nb.Color), hairline, new Thickness(1), new Thickness(1.6));
            var stack = new StackPanel { Spacing = 8 };

            var header = new Grid();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
                Background = accent, VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = sec.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 16,
                Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = $"{sec.Pages.Count} page{(sec.Pages.Count == 1 ? "" : "s")}",
                FontSize = 11, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center
            });
            header.Children.Add(titleRow);

            var addPg = new Button
            {
                Content = "+ New page", FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(10, 4, 10, 4)
            };
            addPg.Click += async (_, _) => await GalleryNewPageAsync(nb, s0, addPg);
            header.Children.Add(addPg);
            stack.Children.Add(header);

            var secFly = new MenuFlyout();
            var renSec = new MenuFlyoutItem { Text = "Rename section" };
            renSec.Click += async (_, _) =>
            {
                var n2 = await PromptAsync("Rename section", s0.Name);
                if (n2 == null) return;
                s0.Name = n2;
                ScheduleSave(); BuildTree(); BuildGallery();
                if (_curSec == s0 && _curNb != null && _curPage != null)
                    CrumbText.Text = $"{_curNb.Name} ▸ {_curSec.Name} ▸ {_curPage.Name}";
            };
            secFly.Items.Add(renSec);
            var delSec = new MenuFlyoutItem { Text = "Delete section…" };
            delSec.Click += async (_, _) =>
            {
                if (!await EnsureItemUnlockedAsync(s0)) return;   // round 10 (OWNER RULING 2026-11-19)
                if (!await ConfirmAsync($"Move section “{s0.Name}” and all its pages to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(s0)) return;
                await DeleteThroughRecorderAsync(s0, () =>
                {
                    ScheduleSave(); BuildTree();
                    if (_curPage != null && FindContext(_curPage).Item1 == null) OpenFirstPage();
                    else _textFlushNotice.ClearDepartureTokens();
                    BuildGallery();
                });
            };
            secFly.Items.Add(delSec);
            secCard.ContextFlyout = secFly;
            ToolTipService.SetToolTip(secCard, "Right-click to rename or delete this section");

            if (sec.Pages.Count == 0)
                stack.Children.Add(new TextBlock { Text = "No pages yet — add one above.", FontSize = 12, Opacity = 0.55 });
            else
            {
                var wrap = new GridView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
                foreach (var pg in sec.Pages) wrap.Items.Add(MakePageChip(nb, sec, pg, chipBg, inkBrush));
                stack.Children.Add(wrap);
            }

            secCard.Child = stack;
            GalleryHost.Children.Add(secCard);
        }
    }

    // Fills a gallery Image from the disk thumbnail cache. Fire-and-forget by
    // design: the card is already on screen and simply gains its picture, and
    // every failure path leaves the caller's own fallback showing.
    private async void LoadThumbAsync(Image target, NotePage page, int w, int h, bool crop, double opacity, Color? bgOverride = null)
    {
        byte[]? bytes;
        try { bytes = await ThumbnailCache.GetAsync(page, w, h, crop, bgOverride); }
        catch { return; }
        if (bytes == null || bytes.Length == 0) return;

        try
        {
            var bmi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            using (var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                using (var writer = new Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(bytes);
                    await writer.StoreAsync();
                }
                ms.Seek(0);
                await bmi.SetSourceAsync(ms);
            }
            target.Source = bmi;
            target.Opacity = opacity;
        }
        catch { }
    }

    private FrameworkElement MakePageChip(Notebook nb, Section sec, NotePage pg, Brush bg, Brush ink)
    {
        bool current = ReferenceEquals(pg, _curPage);
        var inner = new StackPanel { Spacing = 2 };

        var img = new Image { Width = 160, Height = 100, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 0, 6) };
        inner.Children.Add(img);

        LoadThumbAsync(img, pg, 320, 200, false, 1.0);

        inner.Children.Add(new TextBlock
        {
            Text = pg.Name, Foreground = ink, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160
        });
        inner.Children.Add(new TextBlock
        {
            Text = new DateTime(pg.CreatedTicks, DateTimeKind.Utc).ToLocalTime().ToString("d MMM yyyy"),
            FontSize = 10, Opacity = 0.55
        });

        var chip = new Button
        {
            Content = inner,
            Background = bg,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(current ? 1.5 : 1),
            BorderBrush = current
                ? (Brush)Application.Current.Resources["BrandOrangeBrush"]
                : new SolidColorBrush(Color.FromArgb(50, 128, 128, 128))
        };
        ToolTipService.SetToolTip(chip, current
            ? "This page is open right now"
            : "Open this page · right-click to rename or delete");

        chip.Click += async (_, _) =>
        {
            // measured while the gallery is still up, then grown into the page (C3)
            var from = BoundsInCanvas(chip);
            var res = await SwitchToPageUserAsync(nb, sec, pg, beforeSwitch: BuildTree);
            if (res == LeavePageResult.Stay) return;
            CloseGallery();
            if (res == LeavePageResult.Proceed)
                MorphCardToPage(from, ColorUtil.Parse(nb.Color));
        };

        var fly = new MenuFlyout();
        var ren = new MenuFlyoutItem { Text = "Rename page" };
        ren.Click += async (_, _) =>
        {
            var n2 = await PromptAsync("Rename page", pg.Name);
            if (n2 == null) return;
            pg.Name = n2;
            LibraryStore.InvalidatePage(pg);
            ScheduleSave(); BuildTree(); BuildGallery();
            if (ReferenceEquals(pg, _curPage))
            {
                CrumbText.Text = $"{nb.Name} ▸ {sec.Name} ▸ {pg.Name}";
                Surface.Refresh();
            }
        };
        fly.Items.Add(ren);
        var del = new MenuFlyoutItem { Text = "Delete page…" };
        del.Click += async (_, _) =>
        {
            if (!await EnsureItemUnlockedAsync(pg)) return;   // round 10 (OWNER RULING 2026-11-19)
            if (!await ConfirmAsync($"Move page “{pg.Name}” to the trash?")) return;
            if (!await ConfirmLeaveForDeleteAsync(pg)) return;
            await DeleteThroughRecorderAsync(pg, () =>
            {
                ScheduleSave(); BuildTree();
                if (ReferenceEquals(pg, _curPage)) OpenFirstPage();
                else _textFlushNotice.ClearDepartureTokens();
                BuildGallery();
            });
        };
        fly.Items.Add(del);
        chip.ContextFlyout = fly;

        // glow lives on a wrapper Border: Button visual states overwrite the
        // chip's own BorderBrush on hover, which is why unselected pages never
        // glowed (#25-batch3)
        var glowWrap = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1.6),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            Child = chip
        };
        AttachHoverGlow(glowWrap, ColorUtil.Parse(nb.Color), glowWrap.BorderBrush, new Thickness(1.6), new Thickness(2.6));
        return glowWrap;
    }

    private async Task GalleryNewPageAsync(Notebook nb, Section sec, FrameworkElement? origin = null)
    {
        var name = await PromptAsync("New page", $"Page {sec.Pages.Count + 1}");
        if (name == null) return;
        if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;
        var pg = NewPage(name);
        sec.Pages.Add(pg);
        BuildTree();
        ScheduleSave();
        var from = BoundsInCanvas(origin);
        SwitchToPageInternal(nb, sec, pg);   // creating a page means "work on it now"
        CloseGallery();
        MorphCardToPage(from, ColorUtil.Parse(nb.Color));
    }

    private async void GalleryNewSection_Click(object sender, RoutedEventArgs e)
    {
        if (_galleryNb == null) return;
        var name = await PromptAsync("New section", $"Section {_galleryNb.Sections.Count + 1}");
        if (name == null) return;
        _galleryNb.Sections.Add(new Section { Name = name });
        BuildTree();
        ScheduleSave();
        BuildGallery();   // stay in the picker so a page can be added next
    }

    // "Recently opened" strip (U3): up to eight chips under the header, straight
    // back into a page without drilling notebook -> section -> page.
    private void BuildRecentsRow()
    {
        var recents = _library.Recents;
        if (recents == null || recents.Count == 0) return;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        int shown = 0;
        foreach (var r in recents)
        {
            if (shown >= 8) break;
            var (nb, sec, pg) = FindPageById(r.PageId);
            if (pg == null || nb!.PasswordHash != null) continue;   // gone or locked: skip
            shown++;

            var chip = new Button
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(10),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = pg.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                                        TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 },
                        new TextBlock { Text = $"{nb.Name} ▸ {sec!.Name}", FontSize = 11, Opacity = 0.65,
                                        TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 },
                    }
                }
            };
            var target = (nb, sec, pg);
            chip.Click += async (_, _) =>
            {
                var res = await SwitchToPageUserAsync(target.nb, target.sec!, target.pg);
                if (res == LeavePageResult.Stay) return;
                CloseGallery();
            };
            row.Children.Add(chip);
        }
        if (shown == 0) return;

        GalleryHost.Children.Add(new TextBlock
        {
            Text = "Recent",
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            Content = row,
            Margin = new Thickness(0, 0, 0, 14)
        };
        GalleryHost.Children.Add(scroll);
    }

    // Trash entry point (U3): shows only when the bin has content.
    // Drawn in the same language as the toolbar icons: a 24-unit box, filled
    // bands about 1.6 wide, square corners, and a hollow body punched out by a
    // second subpath, exactly like the shape and select icons.
    private const string TrashIconData =
        "M3.4 5.2 H20.6 V6.8 H3.4 Z M9.6 2.8 H14.4 V5.2 H9.6 Z " +                  // lid + handle
        "M5.6 7.6 H18.4 L17.3 21.2 H6.7 Z M7.3 9.2 L8.2 19.6 H15.8 L16.7 9.2 Z " +  // tapered can, hollowed
        "M10.2 11.2 H11.4 L11.1 17.8 H9.9 Z M12.6 11.2 H13.8 L14.1 17.8 H12.9 Z";   // two ribs

    private void BuildTrashRow()
    {
        int n = LibraryStore.Trash.Items.Count;
        if (n == 0) return;
        // the Viewbox takes the 24-unit drawing down to the 12pt text beside it
        // without giving up any of the vector's crispness
        var icon = new PathIcon { Width = 24, Height = 24 };
        try { icon.Data = ParseGeometry(TrashIconData); } catch { }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        row.Children.Add(new Viewbox
        {
            Child = icon, Width = 14, Height = 14, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new TextBlock { Text = $"Trash ({n})", VerticalAlignment = VerticalAlignment.Center });
        var btn = new Button
        {
            Content = row,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 12)
        };
        btn.Click += async (_, _) => await ShowTrashDialogAsync();
        GalleryHost.Children.Add(btn);
    }

    private async System.Threading.Tasks.Task ShowTrashDialogAsync()
    {
        var listPanel = new StackPanel { Spacing = 6 };

        void Rebuild()
        {
            listPanel.Children.Clear();
            foreach (var entry in LibraryStore.Trash.Items.OrderByDescending(x => x.DeletedTicks).ToList())
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var age = DateTime.UtcNow - new DateTime(entry.DeletedTicks, DateTimeKind.Utc);
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = entry.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                info.Children.Add(new TextBlock
                {
                    Text = $"{entry.Kind} · deleted {(age.TotalDays >= 1 ? $"{(int)age.TotalDays}d" : age.TotalHours >= 1 ? $"{(int)age.TotalHours}h" : "just now")} ago",
                    FontSize = 11,
                    Opacity = 0.65
                });
                row.Children.Add(info);

                var restore = new Button { Content = "Restore", FontSize = 12 };
                Grid.SetColumn(restore, 1);
                var entryId = entry.Id;
                restore.Click += (_, _) =>
                {
                    if (LibraryStore.Restore(_library, entryId))
                    {
                        BuildTree(); BuildGallery(); Rebuild();
                        ShowStatus($"Restored “{entry.Name}”.");
                    }
                };
                row.Children.Add(restore);

                var purge = new Button { Content = "Delete forever", FontSize = 12 };
                Grid.SetColumn(purge, 2);
                purge.Click += (_, _) => { LibraryStore.Purge(entryId); Rebuild(); };
                row.Children.Add(purge);

                listPanel.Children.Add(row);
            }
            if (listPanel.Children.Count == 0)
                listPanel.Children.Add(new TextBlock { Text = "The trash is empty.", Opacity = 0.7 });
        }
        Rebuild();

        var dlg = new ContentDialog
        {
            Title = "Trash",
            Content = new ScrollViewer { Content = listPanel, MaxHeight = 420 },
            PrimaryButtonText = "Empty trash",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };
        dlg.PrimaryButtonClick += async (_, dargs) =>
        {
            var deferral = dargs.GetDeferral();
            dargs.Cancel = true;   // stay open; the list refreshes to show it emptied
            if (await ConfirmAsync("Permanently delete everything in the trash? This cannot be undone."))
            {
                LibraryStore.PurgeAll();
                Rebuild();
                BuildGallery();
            }
            deferral.Complete();
        };
        await dlg.ShowAsync();
        BuildGallery();   // the trash button count may have changed
    }

    // Capture dialog for a shortcut rebind (U4). Shows the chord live; refuses
    // Windows-reserved combos; a combo already in use warns with its owner and
    // asks the SAME chord again to confirm stealing (the loser is explicitly
    // unbound rather than silently shadowed).
    private async System.Threading.Tasks.Task CaptureBindingAsync(string commandId, string commandLabel)
    {
        var status = new TextBlock { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        var chordText = new TextBlock { FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                                        HorizontalAlignment = HorizontalAlignment.Center, Text = "…" };
        var body = new StackPanel
        {
            Spacing = 10, MinWidth = 300,
            Children =
            {
                new TextBlock { Text = $"Press the new shortcut for “{commandLabel}”.", TextWrapping = TextWrapping.Wrap },
                chordText, status
            }
        };
        var dlg = new ContentDialog
        {
            Title = "Rebind shortcut",
            Content = body,
            CloseButtonText = "Cancel",
            SecondaryButtonText = "Remove binding",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };

        (VKey Key, VMod Mods)? pendingSteal = null;
        string? stealVictim = null;

        void OnKeyDown(object s2, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs ke)
        {
            var key = (VKey)ke.Key;
            if (key is VKey.Control or VKey.Shift or VKey.Menu or VKey.LeftWindows or VKey.RightWindows) return;
            ke.Handled = true;

            var mods = VMod.None;
            var down = Windows.UI.Core.CoreVirtualKeyStates.Down;
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VKey.Control) & down) == down) mods |= Ctrl;
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VKey.Shift) & down) == down) mods |= VMod.Shift;
            if ((Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VKey.Menu) & down) == down) mods |= VMod.Menu;

            chordText.Text = ComboText(key, mods);

            if (IsReservedCombo(key, mods))
            {
                status.Text = "That combination belongs to Windows and cannot be used.";
                return;
            }

            var owner = EffectiveBinds(KeyPresetId(_library.KeyPreset))
                .FirstOrDefault(b => b.Key == key && b.Mods == mods && b.Id != commandId);
            if (owner != null && (pendingSteal == null || pendingSteal.Value.Key != key || pendingSteal.Value.Mods != mods))
            {
                string ownerLabel = KeyCommands.FirstOrDefault(c => c.Id == owner.Id).Label ?? owner.Id;
                status.Text = $"{ComboText(key, mods)} already runs “{ownerLabel}”. Press it again to move it here (that command becomes unbound), or press a different combination.";
                pendingSteal = (key, mods);
                stealVictim = owner.Id;
                return;
            }

            _library.KeyOverrides.RemoveAll(o => o.CommandId == commandId);
            _library.KeyOverrides.Add(new KeyOverride { CommandId = commandId, Key = key.ToString(), Mods = ModsToString(mods) });
            if (pendingSteal != null && stealVictim != null &&
                pendingSteal.Value.Key == key && pendingSteal.Value.Mods == mods)
            {
                _library.KeyOverrides.RemoveAll(o => o.CommandId == stealVictim);
                _library.KeyOverrides.Add(new KeyOverride { CommandId = stealVictim, Disabled = true });
            }
            ApplyKeyPreset();
            ScheduleSave();
            dlg.Hide();
        }

        body.KeyDown += OnKeyDown;
        dlg.Opened += (_, _) => body.Focus(FocusState.Programmatic);
        body.IsTabStop = true;

        var result = await dlg.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            _library.KeyOverrides.RemoveAll(o => o.CommandId == commandId);
            _library.KeyOverrides.Add(new KeyOverride { CommandId = commandId, Disabled = true });
            ApplyKeyPreset();
            ScheduleSave();
        }
    }

    private async void GalleryContinue_Click(object sender, RoutedEventArgs e)
    {
        var (nb, sec, pg) = FindPageById(_library.LastPageId);
        if (pg == null) { CloseGallery(); return; }
        if (PageLeaveClosePolicy.DecideLeavePage(_curPage?.Id ?? Guid.Empty, pg.Id, flushOk: false, LeavePageRoute.User) == LeavePageDecision.Nothing)
        {
            CloseGallery();
            return;
        }
        if (!await EnsureUnlockedAsync(nb!)) return;
        var from = BoundsInCanvas(GalleryContinueBtn);
        var res = await SwitchToPageUserAsync(nb!, sec!, pg, beforeSwitch: BuildTree);
        if (res == LeavePageResult.Stay) return;
        CloseGallery();
        if (res == LeavePageResult.Proceed)
            MorphCardToPage(from, ColorUtil.Parse(nb!.Color));
    }

    private async Task<LeavePageResult> OpenNotebookAsync(Notebook nb)
    {
        var existingTarget = nb.Sections.Count > 0 && nb.Sections[0].Pages.Count > 0
            ? nb.Sections[0].Pages[0]
            : null;
        var gate = await GateLeaveCurrentPageAsync(existingTarget?.Id ?? Guid.Empty);
        if (gate != LeavePageResult.Proceed) return gate;
        if (nb.Sections.Count == 0) nb.Sections.Add(new Section { Name = "Section 1" });
        var sec = nb.Sections[0];
        if (sec.Pages.Count == 0) sec.Pages.Add(NewPage("Page 1"));
        BuildTree();
        if (!SwitchToPageInternal(nb, sec, sec.Pages[0])) return LeavePageResult.Stay;
        ScheduleSave();
        return LeavePageResult.Proceed;
    }

    private async void GalleryNewNotebook_Click(object sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("New notebook", $"Notebook {_library.Notebooks.Count + 1}");
        if (name == null) return;
        var nb = new Notebook { Name = name };
        var sec = new Section { Name = "Section 1" };
        sec.Pages.Add(NewPage("Page 1"));
        nb.Sections.Add(sec);
        _library.Notebooks.Add(nb);
        BuildTree();
        _galleryNb = nb;      // jump straight into the new notebook's pages
        BuildGallery();
        ScheduleSave();
    }

    private async void GalleryNewFolder_Click(object sender, RoutedEventArgs e)
    {
        var f = await PromptAsync("New folder", "Folder");
        if (f == null) return;
        if (!_library.Folders.Contains(f)) _library.Folders.Add(f);
        ScheduleSave();
        BuildGallery();
    }

    // =======================================================================
    // Settings page — central storage folder + recover/import notebooks
    // =======================================================================
    // The panel is code-built, so it captures its strings at build time exactly
    // the way the gallery captures theme colours. Switching language therefore
    // closes and re-presents the dialog rather than trying to patch it in place.
    // The settings surface is the floating, draggable, resizable glass window
    // (Controls/FloatingWindow.cs hosts Controls/SettingsWindow.cs). Everything
    // the old dialog carried still lives in ShowSettingsDialogAsync below: the
    // window's Interaction tab hosts THAT VERY PANEL through the `into`
    // parameter, which is why the rebuild costs this contended file only the
    // wiring block instead of a 500-line move.
    private SettingsWindow? _settingsWin;

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettingsWindow();

    private void OpenSettingsWindow()
    {
        try { OpenSettingsWindowCore(); }
        catch (Exception ex)
        {
            // The command palette swallows exceptions from the commands it runs,
            // so a failure here would otherwise be a settings button that simply
            // does nothing. Surface it instead.
            ShowProblem("Settings could not open: " + ex.Message);
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(LibraryStore.Dir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] settings window: {ex}" + Environment.NewLine);
            }
            catch { }
        }
    }

    private void OpenSettingsWindowCore()
    {
        _settingsWin ??= SettingsWindow.Attach(CanvasArea, PageOps);
        _settingsWin.DockChanged ??= () => _chromeBars?.ApplyDockInset();
        _settingsWin.Toggle();
    }

    // ---- CONCEPTS-REF 4: the Brushes panel ------------------------------
    // The fourth tenant of the floating-window family, and the beginning of the
    // pen library. Everything it needs is a delegate bundle of the SAME shape
    // the dial and the pen row already take, pointing at the same ApplyPreset -
    // so the three surfaces cannot disagree about what is selected.
    private BrushesWindow? _brushesWin;

    private void Brushes_Click(object sender, RoutedEventArgs e) => OpenBrushesWindow();

    /// <summary>Reference 11.22 item 4 on the dial. Right-clicking a sector, or
    /// tapping one of 11.2 item 11's <c>+</c> cells, opens the Brushes library
    /// with THAT SECTOR as the target rather than applying to the live tool.
    ///
    /// <para>11.24 item 1 is emphatic about what must not be lost here: the
    /// <c>+</c> cells' only assignment route ran through the dial's flyout, and
    /// a picker aimed at the active tool would have destroyed it silently. So
    /// the target carries every one of the flyout's powers - a pen, a tool, an
    /// empty slot - and <c>More</c> opens the flyout itself for the one thing
    /// the library has no cells for, the commands.</para>
    ///
    /// <para>False means "I could not", and the dial then falls back to the
    /// flyout, so a right-click is never a dead gesture.</para></summary>
    private bool BrushPickerForSlot(int slot)
    {
        var win = EnsureBrushesWindow();
        if (win == null || _toolWheel == null) return false;
        var dial = _toolWheel;
        win.ShowFor(new BrushesWindow.Target
        {
            Label = $"dial slot {slot + 1}",
            Current = () => dial.SlotPen(slot),
            Pick = (_, preset) => { dial.SetSlotPen(slot, preset); SyncPenStrip(); },
            PickTool = (tag, style) =>
            {
                if (style is EraserStyle st) { Surface.EraserStyle = st; _library.LastEraserStyle = st; SyncPenStrip(); }
                dial.SetSlotTool(slot, tag);
            },
            Clear = () => dial.ClearSlot(slot),
            More = () => dial.ShowSlotMenu(slot),
        });
        return true;
    }

    /// <summary>11.22 item 4 on the pen row. The bar is a LIST of pens, not a
    /// ring of slots, so "the slot" is the preset in that cell: choosing a brush
    /// RETYPES it and keeps its colour, size and pressure curve, which is what
    /// makes the row a library of the user's own pens rather than a set of
    /// fourteen fixed engines. No Tools row is offered, because a cell in a pen
    /// list cannot hold Slice.</summary>
    private bool BrushPickerForPen(PenPreset pen)
    {
        var win = EnsureBrushesWindow();
        if (win == null) return false;
        win.ShowFor(new BrushesWindow.Target
        {
            Label = string.IsNullOrWhiteSpace(pen.Name) ? "this pen" : $"\u201c{pen.Name}\u201d",
            Current = () => pen,
            Pick = (type, _) =>
            {
                pen.Pen = type;
                ApplyPreset(pen);
                ScheduleSave();
            },
        });
        return true;
    }

    private void OpenBrushesWindow()
    {
        var win = EnsureBrushesWindow();
        win?.Toggle();
    }

    /// <summary>The library, built on first use. Split out of
    /// <see cref="OpenBrushesWindow"/> so 11.22 item 4's two right-click hooks
    /// can reach the same instance without going through a toggle.</summary>
    private BrushesWindow? EnsureBrushesWindow()
    {
        try
        {
            if (_brushesWin == null)
            {
                _brushesWin = BrushesWindow.Attach(CanvasArea, Surface, new BrushesWindow.Host
                {
                    Library = () => _library,
                    ActivePreset = () => _activePresetId,
                    ToolTag = () => _toolTag,
                    ApplyPreset = ApplyPreset,
                    SelectTool = SelectTool,
                    Save = ScheduleSave,
                    Status = ShowStatus,
                    StatusProblem = msg => ShowProblem(msg),
                    SetEraserStyle = st => { Surface.EraserStyle = st; _library.LastEraserStyle = st; SyncPenStrip(); },
                });
                // The dial and the pen row change the selection too, so the
                // panel's highlight and its live sample follow them.
                ToolUiChanged += _brushesWin.Refresh;
            }
            return _brushesWin;
        }
        catch (Exception ex)
        {
            ShowProblem("The Brushes panel could not open: " + ex.Message);
            return null;
        }
    }

    /// <summary>The page-editing delegate bundle. Hoisted out of the settings
    /// window's attach call so the floating bars' Precision panel and the export
    /// pane drive the page through the SAME code path instead of a second copy.</summary>
    private SettingsWindow.Host? _pageOps;

    private SettingsWindow.Host PageOps => _pageOps ??= new SettingsWindow.Host
        {
            Library = () => _library,
            Page = () => _curPage,
            SetPaper = SetPagePaper,
            PickColor = OpenColorPicker,
            SetGrid = g =>
            {
                if (_curPage == null) return;
                _curPage.Grid = g;
                _syncingUi = true;
                GridRadios.SelectedIndex = Math.Max(0, Array.IndexOf(GridKindMap, g));
                _syncingUi = false;
                Surface.Refresh(); ScheduleSave();
            },
            SetGridSpacing = v => { if (_curPage != null) { _curPage.GridSpacing = v; Surface.Refresh(); ScheduleSave(); } },
            SetGridColor = c => { if (_curPage != null) { _curPage.GridColor = c; Surface.Refresh(); ScheduleSave(); } },
            SetGridOpacity = v => { if (_curPage != null) { _curPage.GridOpacity = Math.Clamp(v, 0, 1); Surface.Refresh(); ScheduleSave(); } },
            // ---- CONCEPTS-REF 12: the grid editor page -----------------------
            ApplyGrid = ApplyGridSpec,
            SetPerspective = SetPerspectiveCount,
            EditPoints = BeginGridPointEdit,
            ApplyKeyPreset = ApplyKeyPreset,
            SetPageSize = (preset, w, h, unit) =>
            {
                if (_curPage == null) return;
                // Refuses a non-finite or absurd Custom size whole (see PageSizes).
                if (!PageSizes.TryApply(_curPage, preset, w, h, unit)) return;
                _syncingUi = true; SyncPageSizeUi(_curPage); _syncingUi = false;
                Surface.Refresh(); ScheduleSave();
            },
            SetLandscape = on =>
            {
                if (_curPage == null) return;
                _curPage.PageLandscape = on;
                _syncingUi = true; SyncPageSizeUi(_curPage); _syncingUi = false;
                Surface.Refresh(); ScheduleSave();
            },
            SetUnitsPerInch = v => { if (_curPage != null) { _curPage.UnitsPerInch = v; Surface.Refresh(); ScheduleSave(); } },
            // The settings panel used to push the PAGE's ground into PageTheme
            // itself, which overrode a pinned theme every time it opened. This is
            // the one function in the app that knows what the ground is.
            Ground = ResolveGround,
            // CONCEPTS-REF 10.5 item 29: mouse modes move into the Interaction
            // page. Routed through SetMouseMode so the top bar's own radio state
            // and glyph stay in step with the circles.
            // §11.11's Stylus and Gestures tabs drive the live surface, not just
            // the stored preference. ApplyPen is MainWindow's own ApplyPreset — the
            // same call the dial, the pen row and the Brushes panel are handed.
            ActivePen = ActivePreset,
            ApplyPen = ApplyPreset,
            SetEraserStyle = st => { Surface.EraserStyle = st; _library.LastEraserStyle = st; SyncPenStrip(); },
            SetEraserSize = v => { Surface.EraserSize = v; SyncPenStrip(); },
            SetShapeRecognition = v => Surface.ShapeRecognition = v,
            SetPenQuality = q => { _library.PenQuality = q; Surface.PenQuality = q; SyncPenStrip(); ToolUiChanged?.Invoke(); },
            MouseMode = () => Surface.MouseMode.ToString(),
            SetMouseMode = t =>
            {
                if (Enum.TryParse<MouseMode>(t, out var m)) SetMouseMode(m);
            },
            // §21: the Settings dock picker. Routed straight at the dial's own
            // public face (ToolWheel.Dock / SetDock) rather than the library -
            // SetAnchor's write-only-on-change and Place()/Refresh() are what a
            // rim drag gets, and the picker must get exactly the same thing or
            // the two fall out of step with each other.
            DialDock = () => _toolWheel?.Dock ?? DialAnchor.TopLeft,
            SetDialDock = a => _toolWheel?.SetDock(a),
            DialDockChanged = cb => { if (_toolWheel != null) _toolWheel.DockChanged += cb; },
            // §60: the dial's size, through the dial - the slider here and a
            // two-finger pinch on the dial are two writers of one field.
            DialScale = () => _toolWheel?.UserScale ?? DialSize.Default,
            SetDialScale = v => _toolWheel?.SetUserScale(v),
            DialScaleChanged = cb => { if (_toolWheel != null) _toolWheel.ScaleChanged += cb; },
            DialDragEnabled = () => _toolWheel?.DragEnabled ?? _library.DialDragEnabled,
            SetDialDragEnabled = v => { if (_toolWheel != null) _toolWheel.SetDragEnabled(v); else { _library.DialDragEnabled = v; ScheduleSave(); } },
            DialHoldTime = () => _toolWheel?.HoldTime ?? DialDrag.ClampHoldMs(_library.DialHoldTime),
            SetDialHoldTime = ms => { if (_toolWheel != null) _toolWheel.SetHoldTime(ms); else { _library.DialHoldTime = DialDrag.ClampHoldMs(ms); ScheduleSave(); } },
            ResetDialDock = () => { if (_toolWheel != null) _toolWheel.ResetDock(); else { _library.DialAnchor = ""; _library.DialRelX = -1; _library.DialRelY = -1; ScheduleSave(); } },
            ApplyTheme = ApplyTheme,
            Save = ScheduleSave,
            TouchDraw = () => TouchDrawToggle.IsChecked == true,
            SetTouchDraw = v => { TouchDrawToggle.IsChecked = v; TouchDraw_Click(this, new RoutedEventArgs()); },
            FillLegacySettings = p => { _ = ShowSettingsDialogAsync(p); },
            Status = ShowStatus,
            StatusProblem = msg => ShowProblem(msg),
        };

    // Returns true when the language changed and the dialog should be reopened.
    // With `into` supplied the very same controls are handed to that panel
    // instead of a ContentDialog — this is the floating window's Interaction tab.
    private async Task<bool> ShowSettingsDialogAsync(Panel? into = null)
    {
        bool languageChanged = false;
        var panel = new StackPanel { Spacing = 10, Width = 480 };

        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Storage.Header"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15 });
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Storage.Desc"), FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        var folderText = new TextBlock { Text = LibraryStore.Dir, FontSize = 12, Opacity = 0.9, TextWrapping = TextWrapping.Wrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas") };
        panel.Children.Add(folderText);
        var changeBtn = new Button { Content = Loc.T("Settings.Storage.Change"), HorizontalAlignment = HorizontalAlignment.Left };
        changeBtn.Click += async (_, _) =>
        {
            var f = await PickFolderAsync();
            if (f == null) return;
            // Audit finding 9: a library another Quill window has open is refused, and
            // nothing is written, copied or created.
            if (!SingleInstance.MaySwitchTo(f))
            {
                ShowStatus(Loc.T(Quill.Services.SingleInstancePolicy.FolderOpenElsewhereKey));
                return;
            }
            // Audit 20.10: if a text flush throws, log it and still save into the new folder.
            // Healthy boxes still flush; notify once per page after the save when not closing.
            var pageId = _curPage?.Id ?? Guid.Empty;
            bool flushOk = true;
            TextFlushSafety.FlushAndSave(
                () => Surface.FlushTexts(),
                () => LibraryStore.SetDataFolder(f, _library),
                ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed before changing storage folder: {ex.GetType().Name}: {ex.Message}"),
                ok => flushOk = ok);
            SingleInstance.Rekey(LibraryStore.Dir);
            folderText.Text = LibraryStore.Dir;
            NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
            try { ReportStorageProblems(); } catch { }
            ShowStatus(Loc.T("Status.StorageUpdated"));
        };
        panel.Children.Add(changeBtn);

        // ---- language (#C7) ----
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Language.Header"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 10, 0, 0) });
        var langBox = new ComboBox { Width = 220 };
        langBox.Items.Add(new ComboBoxItem { Content = Loc.T("Settings.Language.System"), Tag = "" });
        foreach (var (tag, name) in Loc.Languages)
            langBox.Items.Add(new ComboBoxItem { Content = name, Tag = tag });
        foreach (ComboBoxItem it in langBox.Items)
            if ((string)it.Tag == _library.Language) { langBox.SelectedItem = it; break; }
        if (langBox.SelectedItem == null) langBox.SelectedIndex = 0;
        langBox.SelectionChanged += (_, _) =>
        {
            if (langBox.SelectedItem is not ComboBoxItem ci || ci.Tag is not string tag) return;
            if (tag == _library.Language) return;
            _library.Language = tag;
            ApplyLanguage();
            ScheduleSave();
            languageChanged = true;
            _settingsDialog?.Hide();   // the while-loop in Settings_Click reopens it
        };
        panel.Children.Add(langBox);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Language.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- default text font & size ----
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Font.Header"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 10, 0, 0) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var defFont = new ComboBox { Width = 200 };
        foreach (var f in Fonts)
            defFont.Items.Add(new ComboBoxItem { Content = new TextBlock { Text = f, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(f) }, Tag = f });
        foreach (ComboBoxItem it in defFont.Items)
            if ((string)it.Tag == _library.DefaultFont) { defFont.SelectedItem = it; break; }
        defFont.SelectionChanged += (_, _) =>
        {
            if (defFont.SelectedItem is ComboBoxItem ci && ci.Tag is string fn)
            { _library.DefaultFont = fn; Surface.PendingFontFamily = fn; ScheduleSave(); }
        };
        var defSize = new ComboBox { Width = 92, IsEditable = true };
        foreach (var sz in FontSizes) defSize.Items.Add(sz);
        string curSize = ((int)_library.DefaultFontSize).ToString();
        foreach (var it in defSize.Items)
            if (it?.ToString() == curSize) { defSize.SelectedItem = it; break; }
        // an editable ComboBox discards Text set before it is templated, which
        // left the box blank even though the size was stored — restore it on
        // load, which also covers custom sizes that aren't in the list
        defSize.Loaded += (_, _) => { if (defSize.SelectedItem == null) defSize.Text = curSize; };
        void ApplyDefaultSize(string? txt)
        {
            if (ParseSize(txt) is float v) { _library.DefaultFontSize = v; Surface.PendingFontSize = v; ScheduleSave(); }
        }
        defSize.SelectionChanged += (_, _) => { if (defSize.SelectedItem is string s2) ApplyDefaultSize(s2); };
        defSize.TextSubmitted += (cb, args) => { ApplyDefaultSize(args.Text); };
        row.Children.Add(new TextBlock { Text = Loc.T("Settings.Font.Font"), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        row.Children.Add(defFont);
        row.Children.Add(new TextBlock { Text = Loc.T("Settings.Font.Size"), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        row.Children.Add(defSize);
        panel.Children.Add(row);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Font.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        var nbFontRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var nbFontBtn = new Button { Content = Loc.T("Settings.Font.UseForNotebook"), FontSize = 12 };
        nbFontBtn.Click += (_, _) =>
        {
            if (_curNb == null) { ShowStatus(Loc.T("Status.NoNotebookOpen")); return; }
            _curNb.DefaultFont = _library.DefaultFont;
            _curNb.DefaultFontSize = _library.DefaultFontSize;
            ScheduleSave();
            ShowStatus(Loc.T("Status.NotebookFontSet", _curNb.Name, _curNb.DefaultFont, (int)_curNb.DefaultFontSize.GetValueOrDefault()));
        };
        var nbFontClear = new Button { Content = Loc.T("Settings.Font.ClearOverride"), FontSize = 12 };
        nbFontClear.Click += (_, _) =>
        {
            if (_curNb == null) { ShowStatus(Loc.T("Status.NoNotebookOpen")); return; }
            _curNb.DefaultFont = null;
            _curNb.DefaultFontSize = null;
            ScheduleSave();
            ShowStatus(Loc.T("Status.NotebookFontCleared", _curNb.Name));
        };
        nbFontRow.Children.Add(nbFontBtn);
        nbFontRow.Children.Add(nbFontClear);
        panel.Children.Add(nbFontRow);

        // ---- startup behaviour ----
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Startup.Header"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 10, 0, 0) });
        var maxToggle = new ToggleSwitch { Header = Loc.T("Settings.Startup.Maximised"), IsOn = _library.StartMaximised };
        maxToggle.Toggled += (_, _) => { _library.StartMaximised = maxToggle.IsOn; ScheduleSave(); };
        panel.Children.Add(maxToggle);
        var pickerToggle = new ToggleSwitch { Header = Loc.T("Settings.Startup.ShowPicker"), IsOn = _library.StartOnGallery };
        pickerToggle.Toggled += (_, _) => { _library.StartOnGallery = pickerToggle.IsOn; ScheduleSave(); };
        panel.Children.Add(pickerToggle);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Startup.PickerDesc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- touch-screen mode (#36) ----
        var touchToggle = new ToggleSwitch { Header = Loc.T("Settings.TouchMode"), IsOn = _library.TouchMode };
        touchToggle.Toggled += (_, _) =>
        {
            _library.TouchMode = touchToggle.IsOn;
            ApplyTouchMode(touchToggle.IsOn);
            SyncPenStrip();
            ScheduleSave();
        };
        panel.Children.Add(touchToggle);

        // ---- liquid glass (#48) ----
        var liquidSlider = new Slider
        {
            Minimum = 0, Maximum = 100, StepFrequency = 5,
            Value = _library.Liquidness * 100,
            Header = Loc.T("Settings.Liquid")
        };
        liquidSlider.ValueChanged += (_, args) =>
        {
            _library.Liquidness = args.NewValue / 100.0;
            ApplyLiquidness(_library.Liquidness);
            ScheduleSave();
        };
        panel.Children.Add(liquidSlider);

        // ---- glow animation (#4-batch2) ----
        // the mode names are persisted ids, so the label is localized and the id
        // rides along in Tag — same shape as the theme and key-preset boxes below
        var glowBox = new ComboBox { Header = Loc.T("Settings.Glow.Header"), Width = 220 };
        foreach (var mode in new[] { "Off", "Breathe", "Circulate", "Comet",
                                     "Aurora", "Shimmer", "Ember", "Chase", "Heartbeat" })
            glowBox.Items.Add(new ComboBoxItem { Content = Loc.T("Glow." + mode), Tag = mode });
        foreach (ComboBoxItem it in glowBox.Items)
            if ((string)it.Tag == _library.GlowMode) { glowBox.SelectedItem = it; break; }
        if (glowBox.SelectedItem == null) glowBox.SelectedIndex = 1;   // Breathe
        glowBox.SelectionChanged += (_, _) =>
        {
            if (glowBox.SelectedItem is ComboBoxItem ci && ci.Tag is string gm)
            { _library.GlowMode = gm; ApplyGlowMode(); ScheduleSave(); }
        };
        panel.Children.Add(glowBox);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Glow.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- keyboard layout (C5) ----
        var keyBox = new ComboBox { Header = Loc.T("Settings.Keys.Header"), Width = 220 };
        foreach (var (tag, key) in KeyPresetOptions)
            keyBox.Items.Add(new ComboBoxItem { Content = Loc.T(key), Tag = tag });
        foreach (ComboBoxItem it in keyBox.Items)
            if ((string)it.Tag == KeyPresetId(_library.KeyPreset)) { keyBox.SelectedItem = it; break; }
        keyBox.SelectionChanged += (_, _) =>
        {
            if (keyBox.SelectedItem is not ComboBoxItem ci || ci.Tag is not string kp) return;
            _library.KeyPreset = kp;
            ApplyKeyPreset();   // rebinds live; no restart
            ScheduleSave();
            ShowStatus(Loc.T("Status.KeyPresetActive", KeyPresetLabel(kp)));
        };
        panel.Children.Add(keyBox);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Keys.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- per-command rebinding (U4) ----
        var customList = new StackPanel { Spacing = 4 };
        var customExp = new Expander
        {
            Header = "Customise shortcuts",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = customList
        };

        void RebuildCustomRows()
        {
            customList.Children.Clear();
            string pid = KeyPresetId(_library.KeyPreset);
            var eff = EffectiveBinds(pid);
            foreach (var cmd in KeyCommands)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                row.Children.Add(new TextBlock { Text = cmd.Label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                                                 TextTrimming = TextTrimming.CharacterEllipsis });

                var ov = _library.KeyOverrides.FirstOrDefault(o => o.CommandId == cmd.Id);
                var bind = eff.FirstOrDefault(b => b.Id == cmd.Id);   // KeyBind is a record class: null = unbound
                string comboText = ov is { Disabled: true } ? "unbound"
                    : bind != null ? ComboText(bind.Key, bind.Mods) : "unbound";
                var comboLabel = new TextBlock
                {
                    Text = comboText, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                    Opacity = ov != null ? 1.0 : 0.65,
                    FontWeight = ov != null ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
                };
                Grid.SetColumn(comboLabel, 1);
                row.Children.Add(comboLabel);

                var rebind = new Button { Content = "Rebind", FontSize = 11, Padding = new Thickness(8, 3, 8, 3) };
                Grid.SetColumn(rebind, 2);
                var cmdId = cmd.Id; var cmdLabel = cmd.Label;
                rebind.Click += async (_, _) => { await CaptureBindingAsync(cmdId, cmdLabel); RebuildCustomRows(); };
                row.Children.Add(rebind);

                var reset = new Button { Content = "Reset", FontSize = 11, Padding = new Thickness(8, 3, 8, 3),
                                         Visibility = ov != null ? Visibility.Visible : Visibility.Collapsed };
                Grid.SetColumn(reset, 3);
                reset.Click += (_, _) =>
                {
                    _library.KeyOverrides.RemoveAll(o => o.CommandId == cmdId);
                    ApplyKeyPreset(); ScheduleSave(); RebuildCustomRows();
                };
                row.Children.Add(reset);

                customList.Children.Add(row);
            }

            var resetAll = new Button { Content = "Reset all to preset defaults", FontSize = 12,
                                        Margin = new Thickness(0, 6, 0, 0),
                                        Visibility = _library.KeyOverrides.Count > 0 ? Visibility.Visible : Visibility.Collapsed };
            resetAll.Click += (_, _) =>
            {
                _library.KeyOverrides.Clear();
                ApplyKeyPreset(); ScheduleSave(); RebuildCustomRows();
            };
            customList.Children.Add(resetAll);
        }
        RebuildCustomRows();
        keyBox.SelectionChanged += (_, _) => RebuildCustomRows();   // presets change the base the rows show
        panel.Children.Add(customExp);

        // ---- theme mode (#10-roadmap) ----
        var themeBox = new ComboBox { Header = Loc.T("Settings.Theme.Header"), Width = 260 };
        // "Page" is a THEME SOURCE, not a Theme value: picking it leaves the saved
        // Light/Dark/System choice untouched so switching back restores it.
        foreach (var tag in new[] { "Page", "Light", "Dark", "System" })
            themeBox.Items.Add(new ComboBoxItem { Content = Loc.T("Theme." + tag), Tag = tag });
        string curTheme = _library.ThemeSource == "Page" ? "Page" : _library.Theme;
        foreach (ComboBoxItem it in themeBox.Items)
            if ((string)it.Tag == curTheme) { themeBox.SelectedItem = it; break; }
        if (themeBox.SelectedItem == null) themeBox.SelectedIndex = 2;
        themeBox.SelectionChanged += (_, _) =>
        {
            if (themeBox.SelectedItem is not ComboBoxItem ci || ci.Tag is not string t) return;
            if (t == "Page") _library.ThemeSource = "Page";
            else { _library.ThemeSource = "Manual"; _library.Theme = t; }
            ApplyTheme(); ScheduleSave();
        };
        panel.Children.Add(themeBox);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Theme.PageDesc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- true black for OLED (#32-batch2) ----
        var oledToggle = new ToggleSwitch { Header = Loc.T("Settings.Oled"), IsOn = _library.OledBlack };
        oledToggle.Toggled += (_, _) =>
        {
            _library.OledBlack = oledToggle.IsOn;
            ApplyTheme();
            ScheduleSave();
        };
        panel.Children.Add(oledToggle);

        // ---- autosave interval ----
        var autosaveSlider = new Slider
        {
            Minimum = 0.5, Maximum = 10, StepFrequency = 0.5,
            Value = Math.Clamp(_library.AutosaveSeconds, 0.5, 10),
            Header = Loc.T("Settings.Autosave")
        };
        autosaveSlider.ValueChanged += (_, args) =>
        {
            _library.AutosaveSeconds = args.NewValue;
            _saveTimer.Interval = TimeSpan.FromSeconds(args.NewValue);
            ScheduleSave();
        };
        panel.Children.Add(autosaveSlider);

        // ---- pen repair (#2-batch2) ----
        var penFixDots = new ToggleSwitch { Header = Loc.T("Settings.PenRepair.Dots"), IsOn = _library.PenRepairDots };
        penFixDots.Toggled += (_, _) =>
        {
            _library.PenRepairDots = penFixDots.IsOn;
            Surface.PenRepairDots = penFixDots.IsOn;
            ScheduleSave();
        };
        panel.Children.Add(penFixDots);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.PenRepair.DotsDesc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        var penFixBridge = new ToggleSwitch { Header = Loc.T("Settings.PenRepair.Bridge"), IsOn = _library.PenRepairBridge };
        penFixBridge.Toggled += (_, _) =>
        {
            _library.PenRepairBridge = penFixBridge.IsOn;
            Surface.PenRepairBridge = penFixBridge.IsOn;
            ScheduleSave();
        };
        panel.Children.Add(penFixBridge);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.PenRepair.BridgeDesc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- radial tool dial (#radial) ----
        var radialDial = new ToggleSwitch { Header = Loc.T("Settings.RadialDial.Header"), IsOn = _library.RadialToolDial };
        radialDial.Toggled += (_, _) =>
        {
            _library.RadialToolDial = radialDial.IsOn;
            SyncPenStrip();
            ApplyPenRowVisibility();   // swaps the two surfaces live, in both directions
            ScheduleSave();
        };
        panel.Children.Add(radialDial);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.RadialDial.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- motion blur (#A5) ----
        var motionBlur = new ToggleSwitch { Header = Loc.T("Settings.MotionBlur.Header"), IsOn = _library.MotionBlur };
        motionBlur.Toggled += (_, _) =>
        {
            _library.MotionBlur = motionBlur.IsOn;
            Surface.MotionBlur = motionBlur.IsOn;
            ScheduleSave();
        };
        panel.Children.Add(motionBlur);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.MotionBlur.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- pen overhaul quality safety valve (CONCEPTS-REF 63) ----
        var qualityLevels = new[] { PenQualityLevel.Fast, PenQualityLevel.Normal, PenQualityLevel.High };
        var penQualityCombo = new ComboBox
        {
            Header = Loc.T("Settings.PenQuality.Header"),
            Width = 220,
            ItemsSource = new[]
            {
                Loc.T("PenQuality.Fast"),
                Loc.T("PenQuality.Normal"),
                Loc.T("PenQuality.High"),
            },
            SelectedIndex = (int)PenRenderVersion.ParseQuality(_library.PenQuality),
        };
        penQualityCombo.SelectionChanged += (_, _) =>
        {
            int idx = Math.Clamp(penQualityCombo.SelectedIndex, 0, qualityLevels.Length - 1);
            string q = PenRenderVersion.FormatQuality(qualityLevels[idx]);
            _library.PenQuality = q;
            Surface.PenQuality = q;
            SyncPenStrip();
            ToolUiChanged?.Invoke();
            ScheduleSave();
        };
        panel.Children.Add(penQualityCombo);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.PenQuality.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- comment pins outside comment mode (#A3) ----
        var pinsToggle = new ToggleSwitch { Header = Loc.T("Settings.CommentPins.Header"), IsOn = _library.ShowCommentPins };
        pinsToggle.Toggled += (_, _) =>
        {
            _library.ShowCommentPins = pinsToggle.IsOn;
            Surface.ShowCommentsAlways = pinsToggle.IsOn;
            Surface.Refresh();
            ScheduleSave();
        };
        panel.Children.Add(pinsToggle);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.CommentPins.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // ---- toolbar buttons (#topbar) ----
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Toolbar.Header"), FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["HeadingFont"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Toolbar.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        foreach (var key in OptionalTools)
        {
            var k = key;
            var cb = new CheckBox { Content = Loc.T("Tool." + k), IsChecked = !_library.HiddenTools.Contains(k), MinHeight = 0, Margin = new Thickness(0, 2, 0, 2) };
            void Toggle()
            {
                if (cb.IsChecked == true) _library.HiddenTools.Remove(k);
                else if (!_library.HiddenTools.Contains(k)) _library.HiddenTools.Add(k);
                ApplyToolbarVisibility();
                ScheduleSave();
            }
            cb.Checked += (_, _) => Toggle();
            cb.Unchecked += (_, _) => Toggle();
            panel.Children.Add(cb);
        }

        // ---- pen dock position (#cust-roadmap): the drag gesture already works;
        //      this makes the four dock sides discoverable without dragging ----
        var dockBox = new ComboBox { Header = Loc.T("Settings.PenDock.Header"), Width = 220 };
        foreach (var d in new[] { "Bottom", "Top", "Left", "Right" })
            dockBox.Items.Add(new ComboBoxItem { Content = Loc.T("PenDock." + d), Tag = d });
        string curDock = _library.PenDock is "Top" or "Left" or "Right" ? _library.PenDock : "Bottom";
        foreach (ComboBoxItem it in dockBox.Items)
            if ((string)it.Tag == curDock) { dockBox.SelectedItem = it; break; }
        dockBox.SelectionChanged += (_, _) =>
        {
            if (dockBox.SelectedItem is ComboBoxItem ci && ci.Tag is string d)
            { _library.PenDock = d; ApplyPenDock(); ScheduleSave(); }
        };
        panel.Children.Add(dockBox);

        // ---- AI assistant (#25-batch2) ----
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Ai.Header"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Ai.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        // provider ids are also the vendors' names, so only "None" is translated
        var aiProviderBox = new ComboBox { Header = Loc.T("Settings.Ai.Provider"), Width = 220 };
        foreach (var prov in new[] { "None", "Claude", "OpenAI", "Gemini", "Local" })
            aiProviderBox.Items.Add(new ComboBoxItem { Content = prov == "None" ? Loc.T("Settings.Ai.ProviderNone") : prov, Tag = prov });
        string curProv = _library.AiProvider is "Claude" or "OpenAI" or "Gemini" or "Local" ? _library.AiProvider : "None";
        foreach (ComboBoxItem it in aiProviderBox.Items)
            if ((string)it.Tag == curProv) { aiProviderBox.SelectedItem = it; break; }
        var aiModelBox = new TextBox { Header = Loc.T("Settings.Ai.Model"), Text = _library.AiModel, Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        var aiEndpointBox = new TextBox
        {
            Header = Loc.T("Settings.Ai.Endpoint"),
            PlaceholderText = "http://localhost:11434/v1",
            Text = _library.AiEndpoint,
            Visibility = _library.AiProvider == "Local" ? Visibility.Visible : Visibility.Collapsed
        };
        var aiKeyBox = new PasswordBox { Header = Loc.T("Settings.Ai.Key"), Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        var aiKeyState = new TextBlock { FontSize = 12, Opacity = 0.7 };
        string SelectedProvider() =>
            (aiProviderBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "None";
        void RefreshKeyState()
        {
            var prov = SelectedProvider();
            aiKeyState.Text = prov is "None" ? "" :
                prov == "Local" ? Loc.T("Settings.Ai.KeyLocal") :
                AiService.GetKey(prov) != null ? Loc.T("Settings.Ai.KeySaved", prov) : Loc.T("Settings.Ai.KeyMissing", prov);
        }
        RefreshKeyState();
        aiProviderBox.SelectionChanged += (_, _) =>
        {
            var prov = SelectedProvider();
            _library.AiProvider = prov;
            aiEndpointBox.Visibility = prov == "Local" ? Visibility.Visible : Visibility.Collapsed;
            aiModelBox.PlaceholderText = AiService.DefaultModel(prov);
            RefreshKeyState();
            ScheduleSave();
        };
        aiModelBox.TextChanged += (_, _) => { _library.AiModel = aiModelBox.Text.Trim(); ScheduleSave(); };
        aiEndpointBox.TextChanged += (_, _) => { _library.AiEndpoint = aiEndpointBox.Text.Trim(); ScheduleSave(); };
        var aiKeySave = new Button { Content = Loc.T("Settings.Ai.SaveKey"), FontSize = 12 };
        aiKeySave.Click += (_, _) =>
        {
            var prov = SelectedProvider();
            if (prov is "None") { ShowStatus(Loc.T("Status.AiPickProvider")); return; }
            AiService.SetKey(prov, aiKeyBox.Password);
            aiKeyBox.Password = "";
            RefreshKeyState();
            ShowStatus(Loc.T("Status.AiKeySaved"));
        };
        var aiKeyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        aiKeyRow.Children.Add(aiKeyBox);
        aiKeyRow.Children.Add(aiKeySave);
        panel.Children.Add(aiProviderBox);
        panel.Children.Add(aiModelBox);
        panel.Children.Add(aiEndpointBox);
        panel.Children.Add(aiKeyRow);
        panel.Children.Add(aiKeyState);

        // ---- accent colour (#33) ----
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Accent.Header"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Accent.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        // Custom accent opens the system picker; the preset + saved swatches
        // below still set the accent in one tap. SetAccent is the single apply
        // path, and _library.AccentColor is the live "current accent".
        var accentCustomBtn = new Button { Content = Loc.T("Settings.Accent.Custom"), HorizontalAlignment = HorizontalAlignment.Stretch };
        accentCustomBtn.Click += (_, _) => OpenColorPicker(accentCustomBtn, ColorUtil.Parse(_library.AccentColor), SetAccent);
        var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        string[] accentPresets = { "#D97757", "#6A9BCC", "#788C5D", "#7B1FA2", "#2E7D6B", "#FBC02D", "#D32F2F" };
        foreach (var hex in accentPresets)
        {
            var h = hex;
            var sw = new Button
            {
                Width = 36, Height = 26,
                Background = new SolidColorBrush(ColorUtil.Parse(h)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 128, 128, 128))
            };
            ToolTipService.SetToolTip(sw, h == "#D97757" ? Loc.T("Settings.Accent.ClayDefault") : h);
            sw.Click += (_, _) => SetAccent(ColorUtil.Parse(h));
            swatchRow.Children.Add(sw);
        }
        panel.Children.Add(swatchRow);
        panel.Children.Add(accentCustomBtn);

        // ---- user-saved custom colours (#5-batch2): a second, user-curated row ----
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Accent.Mine"), FontSize = 12, Opacity = 0.8, Margin = new Thickness(0, 6, 0, 0) });
        var customRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void RebuildCustomRow()
        {
            customRow.Children.Clear();
            foreach (var hex in _library.CustomColors)
            {
                var h = hex;
                var sw = new Button
                {
                    Width = 36, Height = 26,
                    Background = new SolidColorBrush(ColorUtil.Parse(h)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(90, 128, 128, 128))
                };
                ToolTipService.SetToolTip(sw, Loc.T("Settings.Accent.SwatchTip", h));
                sw.Click += (_, _) => SetAccent(ColorUtil.Parse(h));
                sw.RightTapped += (_, _) => { _library.CustomColors.Remove(h); ScheduleSave(); RebuildCustomRow(); };
                customRow.Children.Add(sw);
            }
            var add = new Button { Width = 36, Height = 26, Content = new TextBlock { Text = "+", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center }, Padding = new Thickness(0) };
            ToolTipService.SetToolTip(add, Loc.T("Settings.Accent.AddTip"));
            add.Click += (_, _) =>
            {
                var hex = _library.AccentColor;
                if (!_library.CustomColors.Contains(hex))
                {
                    _library.CustomColors.Add(hex);
                    if (_library.CustomColors.Count > 12) _library.CustomColors.RemoveAt(0);
                    ScheduleSave();
                    RebuildCustomRow();
                }
            };
            customRow.Children.Add(add);
        }
        RebuildCustomRow();
        panel.Children.Add(customRow);

        // ---- accent follows pen / notebook (#6-batch2) ----
        var followBox = new ComboBox { Header = Loc.T("Settings.AccentFollow.Header"), Width = 220 };
        foreach (var tag in new[] { "Manual", "Pen", "Notebook" })
            followBox.Items.Add(new ComboBoxItem { Content = Loc.T("AccentFollow." + tag), Tag = tag });
        foreach (ComboBoxItem it in followBox.Items)
            if ((string)it.Tag == _library.AccentFollow) { followBox.SelectedItem = it; break; }
        if (followBox.SelectedItem == null) followBox.SelectedIndex = 0;
        followBox.SelectionChanged += (_, _) =>
        {
            if (followBox.SelectedItem is not ComboBoxItem ci || ci.Tag is not string mode) return;
            _library.AccentFollow = mode;
            ScheduleSave();
            try
            {
                // apply the new source immediately
                if (mode == "Pen" && _library.Pens.FirstOrDefault(p => p.Id == _activePresetId) is PenPreset ap)
                    ApplyAccent(ColorUtil.Parse(ap.Color), refreshTheme: true);
                else if (mode == "Notebook" && _curNb != null)
                    ApplyAccent(ColorUtil.Parse(_curNb.Color), refreshTheme: true);
                else
                    ApplyAccent(ColorUtil.Parse(_library.AccentColor), refreshTheme: true);
            }
            catch { }
        };
        panel.Children.Add(followBox);

        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Import.Header"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 10, 0, 0) });
        var recoverBtn = new Button { Content = Loc.T("Settings.Import.Recover"), HorizontalAlignment = HorizontalAlignment.Left };
        recoverBtn.Click += (_, _) => ImportFromLegacy();
        panel.Children.Add(recoverBtn);
        var importBtn = new Button { Content = Loc.T("Settings.Import.FromFile"), HorizontalAlignment = HorizontalAlignment.Left };
        importBtn.Click += async (_, _) => { var p = await PickJsonFileAsync(); if (p != null) ImportFromFile(p); };
        panel.Children.Add(importBtn);
        panel.Children.Add(new TextBlock { Text = Loc.T("Settings.Import.Desc"), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });

        // Hosted inside the floating settings window: hand the built controls over
        // and stop here. Everything above ran synchronously, so the panel is fully
        // populated by the time this returns.
        if (into != null) { into.Children.Add(panel); return false; }

        // scrollable so every section (incl. the colour picker) stays reachable
        var scroller = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 540,
            Padding = new Thickness(0, 0, 12, 0)
        };
        var dlg = new ContentDialog
        {
            Title = Loc.T("Settings.Title"),
            Content = scroller,
            CloseButtonText = Loc.T("Common.Done"),
            XamlRoot = RootGrid.XamlRoot
        };
        _settingsDialog = dlg;
        try { await dlg.ShowAsync(); } finally { _settingsDialog = null; }
        return languageChanged;
    }

    // Held only while the Settings dialog is up, so the language picker can
    // dismiss it and let ShowSettingsDialogAsync's caller present a fresh one.
    private ContentDialog? _settingsDialog;

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    /// <summary>Open picker for the floating bars' import menu. Lives here
    /// because a picker has to be initialised with the window's HWND.</summary>
    private async Task<StorageFile?> PickOpenFileAsync(string[] extensions)
    {
        var picker = new FileOpenPicker();
        foreach (var ext in extensions) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return await picker.PickSingleFileAsync();
    }

    private async Task<string?> PickJsonFileAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private void ImportFromLegacy()
    {
        var legacyPath = System.IO.Path.Combine(LibraryStore.LegacyDir, "library.json");
        var src = LibraryStore.LoadFrom(legacyPath) ?? LibraryStore.LoadFrom(legacyPath + ".bak");
        if (src == null) { ShowProblem("No notebooks found in the previous location."); return; }
        int n = LibraryStore.Merge(_library, src);
        BuildTree();
        SaveNow();
        ShowStatus(n > 0 ? $"Recovered {n} notebook(s)." : "Those notebooks are already here.");
    }

    private void ImportFromFile(string path)
    {
        var src = LibraryStore.LoadFrom(path);
        if (src == null) { ShowProblem("That file didn't contain any notebooks."); return; }
        int n = LibraryStore.Merge(_library, src);
        BuildTree();
        SaveNow();
        ShowStatus(n > 0 ? $"Imported {n} notebook(s)." : "Those notebooks are already here.");
    }

    private void Sidebar_Toggle(object sender, RoutedEventArgs e)
    {
        if (BtnSidebar.IsChecked == true) FadeIn(NotebookPanel, slideX: -18);
        else FadeOut(NotebookPanel);
    }

    private void Sidebar_Close(object sender, RoutedEventArgs e)
    {
        BtnSidebar.IsChecked = false;
        FadeOut(NotebookPanel);
    }

    // =======================================================================
    // Tools
    // =======================================================================
    // Lasso button click-count mapping (#7-batch2): single click = lasso tool;
    // double click = leave blank space ONCE then return to the pen; pressing the
    // lasso button while in that one-shot mode backs out to the pen untouched.
    private long _lassoClickMs;
    private bool _blankSpaceOnce;

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb || tb.Tag is not string tag) return;
        if (tag == "Select")
        {
            long now = Environment.TickCount64;
            if (_blankSpaceOnce)
            {
                // already in one-shot blank-space mode -> bail out to the pen
                _blankSpaceOnce = false;
                SelectTool("Pen");
                return;
            }
            if (now - _lassoClickMs < 400)
            {
                _lassoClickMs = 0;
                _blankSpaceOnce = true;
                SelectTool("FreeSpace");
                ShowStatus("Leave blank space once — drag on the page, then the pen comes back. Tap the lasso again to cancel.");
                return;
            }
            _lassoClickMs = now;
        }
        SelectTool(tag);
    }

    // Text defaults resolve per-notebook first, then library-wide (#10-roadmap).
    private (string Font, float Size) EffectiveTextDefaults() => (
        _curNb?.DefaultFont ?? _library.DefaultFont,
        (float)(_curNb?.DefaultFontSize ?? _library.DefaultFontSize));

    private string _toolTag = "Pen";

    private void SelectTool(string tag)
    {
        if (tag != "FreeSpace") _blankSpaceOnce = false;   // any explicit tool pick cancels the one-shot
        _toolTag = tag;
        // picking a drawing tool leaves comment mode, so the user is never stuck
        // unable to draw with the pin tool still armed (#roadmap)
        if (ToolComment.IsChecked == true) { ToolComment.IsChecked = false; Surface.CommentMode = false; }
        ApplyToolbarVisibility();   // pen-only buttons follow the active tool (#topbar)
        ToolPen.IsChecked = tag == "Pen";
        ToolText.IsChecked = tag == "Text";
        // 17.10 renamed the Select tool to the MOUSE tool and SetTool folds the
        // one into the other, so the top bar's radio follows either spelling -
        // an accelerator, a stored tag or a dial sector may still say "Select".
        ToolSelect.IsChecked = tag is "Select" or "Mouse";
        ToolSpace.IsChecked = tag == "FreeSpace";

        var tool = Enum.Parse<ToolType>(tag);
        // Leaving writing mode reverts the chosen size/font to the saved defaults (#8).
        if (tool != ToolType.Text)
        {
            var (df, ds) = EffectiveTextDefaults();
            Surface.PendingFontSize = ds;
            Surface.PendingFontFamily = df;
        }
        Surface.SetTool(tool);
        UpdateFormatBarVisibility();
        RefreshEraserChip();
        ApplyPenRowVisibility();   // the pen row only belongs to pen mode (#14-batch4)

        switch (tool)
        {
            case ToolType.Text:
                ShowStatus("Tap anywhere on the page to add a text box.");
                break;
            case ToolType.Select:
            case ToolType.Mouse:
                ShowStatus("Draw a lasso around strokes, then drag inside the box to move them. Del removes them.");
                break;
            case ToolType.Pan:
                ShowStatus("Drag anywhere to move the page under the view.");
                break;
            case ToolType.Rotate:
                ShowStatus("Drag around the selection to turn it, or tap it to turn a quarter.");
                break;
            case ToolType.FreeSpace:
                ShowStatus("Drag downwards to push everything below apart; drag up to pull together.");
                break;
            case ToolType.Eyedropper:
                ShowStatus("Tap anything on the page to take its colour as your ink.");
                break;
            case ToolType.Ruler:
                ShowStatus("Draw along the straightedge. Twist with two fingers to tilt it, " +
                           "or click the angle bubble to type an exact one.");
                break;
            case ToolType.Mix:
                ShowStatus("Tap a colour on the page to mix it into your ink. " +
                           "Tap bare paper and the ink thins instead, the way water thins paint.");
                break;
        }
        ToolUiChanged?.Invoke();
    }

    // =====================================================================
    // 17.10 / 17.9: the two bottom menus this window owns
    // =====================================================================
    //
    // The mode bar's page is NOT here - it belongs to the selection presentation
    // and is published by SelectionChrome, because it appears with a selection
    // and greys on that selection's lock. These two are the window's because
    // neither belongs to a selection: one describes the active TOOL, the other
    // the colour picker.

    /// <summary>Publish or retract the two pages this window owns. Called
    /// whenever the tool changes, the selection changes, or the picker opens or
    /// closes - never from the pages' own build, so a rebuild cannot loop.</summary>
    private void SyncBottomMenu()
    {
        if (_bottomMenu == null) return;

        // A CHANGE of tool reopens the Tool page. Backing out of the mouse
        // menu must not leave the next tool's menu invisible, and Retract
        // cannot do this job - it would also throw away the plate and rebuild
        // the stack on every selection change.
        if (_bottomMenuTool != Surface.Tool)
        {
            _bottomMenuTool = Surface.Tool;
            _bottomMenu.Reopen(BottomPage.Tool);
        }

        // 17.10's menu belongs to the MOUSE TOOL and to no other. A tool with
        // nothing to configure publishes nothing, which is what lets the mode
        // bar be the visible page while the pen is in hand.
        if (Surface.MouseTool && _toolMenuPlate != null)
        {
            BuildToolMenu();
            _bottomMenu.Publish(BottomPage.Tool, _toolMenuPlate);
        }
        // 17.11a's rotate tool has one thing to configure - whether its free
        // rotation snaps at all - and one thing to REPORT, which is the angle it
        // is driving. Both belong on the tool's own page rather than in the
        // mode bar, which describes the selection.
        else if (Surface.Tool == ToolType.Rotate && _rotateMenuPlate != null)
        {
            BuildRotateMenu();
            _bottomMenu.Publish(BottomPage.Tool, _rotateMenuPlate);
        }
        else _bottomMenu.Retract(BottomPage.Tool);

        if (ColorPickerService.IsOpen && _pickerMenuPlate != null)
        {
            BuildPickerMenu();
            _bottomMenu.Publish(BottomPage.Picker, _pickerMenuPlate);
        }
        else _bottomMenu.Retract(BottomPage.Picker);
    }

    /// <summary>17.10's capture, in order: <c>&lt; | Lasso | Complete | Include |
    /// All</c>.
    ///
    /// <para>The leading <c>&lt;</c> is not drawn here and not decided here -
    /// <see cref="BottomMenu.Lead"/> yields it when a page sits underneath this
    /// one, which with a selection made is the mode bar. That is why the capture
    /// has it: the mouse menu is not a root, it is covering something.</para>
    ///
    /// <para>Each control is ONE cell showing its CURRENT value, which is how the
    /// capture reads - "Lasso", not "Item picker | Lasso". Pressing it
    /// switches.</para></summary>
    private void BuildToolMenu()
    {
        if (_bottomMenu == null || !Surface.MouseTool) return;
        var items = _toolMenuItems;
        items.Children.Clear();
        foreach (var lead in _bottomMenu.Lead(BottomPage.Tool)) items.Children.Add(lead);

        bool lasso = Surface.Pick == MousePick.Lasso;
        items.Children.Add(BottomMenu.Toggle(lasso,
            Icons.ItemPicker, "Item", Icons.Lasso, "Lasso",
            on => { Surface.Pick = on ? MousePick.Lasso : MousePick.Item; BuildToolMenu(); },
            tip: "Click an item to select it, or draw a lasso round several",
            strokedB: true));

        // 17.10: "when Lasso is chosen, a further control appears to its right".
        // Only then - "partially inside" has no meaning for a click, and a
        // control that cannot apply is worse present and dead than absent.
        if (lasso)
            items.Children.Add(BottomMenu.Toggle(Surface.SelectPartial,
                Icons.Complete, "Complete", Icons.Partial, "Partial",
                on => { Surface.SelectPartial = on; BuildToolMenu(); },
                tip: "Partial catches a stroke the lasso only crosses; complete needs all of it inside",
                strokedA: true, strokedB: true));

        // A LOCKED padlock and an UNLOCKED one, 17.10's own words. Open means
        // include - nothing is being kept out.
        items.Children.Add(BottomMenu.Toggle(Surface.IgnoreLocked,
            Icons.LockOpen, "Include", Icons.LockClosed, "Ignore",
            on => { Surface.IgnoreLocked = on; BuildToolMenu(); },
            tip: "Whether a locked stroke can be caught by a selection"));

        // The layer scope. Real, not a stub: it is passed to
        // PageLayers.CanSelect, and on a page with one implicit layer both
        // scopes answer true for everything (18.1).
        items.Children.Add(BottomMenu.Toggle(Surface.SelectScope == LayerScope.ActiveLayer,
            Icons.Layers, "All", Icons.LayerOne, "Active",
            on => { Surface.SelectScope = on ? LayerScope.ActiveLayer : LayerScope.AllLayers; BuildToolMenu(); },
            tip: "Select across every layer, or only the active one"));
    }

    /// <summary>17.11a's rotate tool menu: the angle the tool is driving,
    /// whether that drive snaps at all, and a way to put the pivot back.
    ///
    /// <para><b>THE ANGLE CELL IS DEAD ON PURPOSE, and it is the same refusal
    /// MeasurementMenu makes about its own 90/180/270 chips.</b> Quill has no
    /// canvas rotation. The number here is what the tool's HANDLE is set to, not
    /// what the page has turned to, and today those differ by all of it. A cell
    /// that looked live would be claiming the second; a disabled one whose
    /// tooltip says why claims only the first. The top bar's tilt readout is
    /// untouched and still reads 0 degrees, because the canvas is still at 0
    /// degrees - see <see cref="ChromeBars"/>'s <c>Tilt = () =&gt; 0</c>, which
    /// this deliberately does not wire itself into.</para>
    ///
    /// <para>The DRAG's route in is <see cref="ReportRotateAngle"/>, which drops
    /// the rebuild when the printed string has not moved. This method always
    /// rebuilds, because everything else that calls it - the stack changing
    /// under it, the snap being switched - changes something a string comparison
    /// cannot see.</para></summary>
    private void BuildRotateMenu()
    {
        if (_bottomMenu == null || Surface.Tool != ToolType.Rotate) return;
        string shown = MeasurementMenu.Degrees(Surface.PageRotationDeg);
        _rotateMenuShown = shown;

        var items = _rotateMenuItems;
        items.Children.Clear();
        foreach (var lead in _bottomMenu.Lead(BottomPage.Tool)) items.Children.Add(lead);

        // Icons.Tilt and NOT Icons.Rotate, which is the opposite of the choice
        // MeasurementMenu records beside its own rotation row - and for that
        // note's own reason. Tilt "reads as an angle MEASUREMENT, not as a
        // rotation", which is wrong for a row that means "this object turns" and
        // exactly right for a cell that means "this is the number". It also
        // keeps the dead readout from wearing the live tool's own mark.
        items.Children.Add(BottomMenu.Cell(Icons.Tilt, shown, false, () => { },
            tip: "The angle this tool is set to. The PAGE HAS NOT TURNED: Quill has no canvas " +
                 "rotation yet, so this drives nothing and the top bar's tilt still reads 0°.",
            stroked: true, live: false));

        // Beside the readout, because it is the readout's own reset - the shape
        // 17.10 gives a control that qualifies the one to its left. It also
        // closes a hole a free rotation opens: with Snap off there is no detent
        // at 0, so a hand cannot land exactly on it, and the interface has to be
        // returnable to the angle the page is ACTUALLY at.
        items.Children.Add(BottomMenu.Cell(Icons.Level, "Level", false,
            () => Surface.ResetPageRotation(),
            tip: "Put the handle back on the horizontal - 0°, which is where the page is.",
            stroked: true));

        items.Children.Add(BottomMenu.Divider());

        // One switch for BOTH halves of the tool. 17.11a's snap is opt-in and a
        // property of the tool, so it would be a stranger rule for it to hold
        // for the handle and not for the sweep - and there is no state in which
        // "Snap: on" means only half of what it says.
        items.Children.Add(BottomMenu.Cell(Icons.Snap, "Snap", Surface.RotateSnap,
            () => { Surface.RotateSnap = !Surface.RotateSnap; BuildRotateMenu(); },
            tip: "Off, the rotation is free and has no detent anywhere - 0° included. " +
                 "On, it steps by 15°. Applies to both the handle and a drag on the selection."));

        items.Children.Add(BottomMenu.Cell(Icons.Pivot, "Pivot", false,
            () => Surface.ResetRotatePivot(),
            tip: "Put the pivot back under the middle of the view. Drag the crosshair on the " +
                 "canvas to place it anywhere.",
            stroked: true));
    }

    /// <summary>The drag's route into the report. 17.11a's angle moves on every
    /// pointer move and the cell prints WHOLE degrees, so a rebuild per event
    /// would tear down and rebuild twenty live elements a frame for a string
    /// that did not change. Dropping the ones that print the same is the whole
    /// of it - there is no timer and nothing to keep in step.</summary>
    private void ReportRotateAngle()
    {
        // 17.11a, THE ONE MOMENT A USER IS ACTUALLY LIKELY TO BE MISLED: the
        // handle has moved and the page has not. The dead cell and its tooltip
        // are there to be read, and this is the instant nobody reads them - so
        // it is said out loud, ONCE per session, at the first turn rather than
        // every time the tool is picked up. A line on every selection would be
        // noise, and noise is not honesty.
        if (!_saidRotationIsInterfaceOnly && Math.Abs(Surface.PageRotationDeg) > 0.5)
        {
            _saidRotationIsInterfaceOnly = true;
            ShowStatus("Rotate is an interface preview: the handle turns, the page does not. " +
                       "Canvas rotation is not implemented yet, so the tilt readout stays at 0°.");
        }
        if (MeasurementMenu.Degrees(Surface.PageRotationDeg) == _rotateMenuShown) return;
        BuildRotateMenu();
    }

    private bool _saidRotationIsInterfaceOnly;

    /// <summary>The colour picker's own bottom menu (17.9).
    ///
    /// <para><b>The conditional back button lives in one place and it is not
    /// here.</b> This menu asks <see cref="BottomMenu.Lead"/> the same question
    /// every other page asks - is a page underneath me - so reached from the
    /// mode bar's Filter it has a back button, and opened as a tool in its own
    /// right with nothing beneath it, it does not. There is no flag saying which
    /// way it was reached, because a flag is a thing that can be set
    /// wrong.</para></summary>
    private void BuildPickerMenu()
    {
        if (_bottomMenu == null || !ColorPickerService.IsOpen) return;
        var items = _pickerMenuItems;
        items.Children.Clear();
        foreach (var lead in _bottomMenu.Lead(BottomPage.Picker)) items.Children.Add(lead);

        items.Children.Add(BottomMenu.Cell(Icons.Alpha, "Alpha", _filterAlpha,
            () => { _filterAlpha = !_filterAlpha; BuildPickerMenu(); },
            tip: "Keep the alpha a colour was picked with, or apply it opaque"));
    }

    /// <summary>17.9 item 3. Filter opens the colour picker AND descends the
    /// bottom menu into the picker's own - one press, both, because "descends
    /// into" is the behaviour and opening the wheel without moving the menu
    /// would be half of it.</summary>
    private void OpenFilterMenu()
    {
        var subject = SelectionState.Current;
        var current = subject.Ink ?? Surface.PenColor;
        OpenColorPicker(PenRowColourBtn, current, c =>
        {
            var applied = _filterAlpha ? c : Color.FromArgb(255, c.R, c.G, c.B);
            // 16.9: editing a control while a selection is up edits THE
            // SELECTION. SetInk is null when the subject cannot be recoloured -
            // a photograph - and then Filter changes nothing rather than
            // silently retargeting the pen, which is the surprise 16.3 spends a
            // paragraph on.
            subject.SetInk?.Invoke(applied);
        }, () => SyncBottomMenu());
        SyncBottomMenu();
    }

    private void TouchDraw_Click(object sender, RoutedEventArgs e)
    {
        Surface.HandDrawMode = TouchDrawToggle.IsChecked == true;
        ShowStatus(Surface.HandDrawMode
            ? "Finger and mouse drawing enabled."
            : "Finger and mouse drawing disabled; touch pans the page.");
    }

    private void ToggleComment_Click(object sender, RoutedEventArgs e)
    {
        Surface.CommentMode = ToolComment.IsChecked == true;
        ShowStatus(Surface.CommentMode
            ? "Comment mode: tap the page to drop a note pin, or tap a pin to read, resolve or delete it. Tap the button again to leave."
            : "Comment mode off.");
    }

    // Read / edit / resolve / delete a comment pin (#roadmap). An empty comment
    // (a mis-tap) is discarded when the flyout closes.
    // `owner` is the page the pin is on. Every edit below goes to it, even if an export has turned
    // the page under the open flyout (CONCEPTS-REF 71.4).
    private void ShowCommentFlyout(NotePage owner, PageComment c, Point screenPos)
    {
        var fly = new Flyout();
        var panel = new StackPanel { Spacing = 8, Width = 260 };
        panel.Children.Add(new TextBlock
        {
            Text = c.Resolved ? "Resolved comment" : "Comment",
            FontSize = 12, Opacity = 0.7
        });
        var box = new TextBox
        {
            PlaceholderText = "Write a note…",
            Text = c.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 160
        };
        box.TextChanged += (_, _) => { Surface.SetCommentText(owner, c, box.Text); ScheduleSave(); };
        panel.Children.Add(box);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var resolveBtn = new Button { Content = c.Resolved ? "Reopen" : "Resolve" };
        resolveBtn.Click += (_, _) => { Surface.ResolveComment(owner, c, !c.Resolved); ScheduleSave(); fly.Hide(); };
        var delBtn = new Button { Content = "Delete" };
        delBtn.Click += (_, _) => { Surface.DeleteComment(owner, c); ScheduleSave(); fly.Hide(); };
        row.Children.Add(resolveBtn);
        row.Children.Add(delBtn);
        panel.Children.Add(row);

        fly.Content = panel;
        fly.Closed += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(c.Text)) { Surface.DeleteComment(owner, c); ScheduleSave(); }
        };
        fly.ShowAt(Surface, new FlyoutShowOptions { Position = screenPos });
        box.Focus(FocusState.Programmatic);
    }

    /// <summary>CONCEPTS-REF 11.6 item 38 / 11.20 item 15 - mouse modes moved
    /// into <b>Settings &gt; Interaction</b>, drawn as circles like every other
    /// option group there, and came OFF the top bar permanently.
    ///
    /// <para>The dropdown that used to call this is gone, and with it the four
    /// radio items and the arrow glyph it kept in step. What is left is the state
    /// change itself, which the settings circles and the dial's mouse-mode cell
    /// both call - so there is exactly one path into it and the panel can never
    /// disagree with the surface about which mode is live.</para></summary>
    private void SetMouseMode(MouseMode mode)
    {
        Surface.MouseMode = mode;
        // The settings circles are the mode's home now, so they follow a change
        // made from the dial. TouchMouseMode rebuilds ONLY that section -
        // Refresh() rebuilds the whole tab, which is 11.1 item 1's 5/5 defect.
        _settingsWin?.TouchMouseMode();
        ShowStatus(mode switch
        {
            MouseMode.Grab => "Mouse: grab — drag to pan the page.",
            MouseMode.Select => "Mouse: select — drag a box to lasso strokes.",
            MouseMode.Move => "Mouse: move — drag images and shapes; drag a handle to resize.",
            _ => "Mouse: auto — click to select or edit, drag empty space to select."
        });
    }

    /// <summary>11.4 item 29's tilt visualiser, on the mouse path: "clickable by
    /// mouse to type an exact angle." The bubble the ruler already draws at its
    /// centre is the visualiser; clicking it opens this.
    ///
    /// <para>A plain text box rather than a slider. The gesture and the slider
    /// both give you an approximate angle already - what a keyboard is for here
    /// is 30 exactly, and a slider cannot promise that at any width.</para></summary>
    private void ShowRulerAngleEntry(System.Numerics.Vector2 screen)
    {
        var fly = new Flyout();
        var panel = new StackPanel { Spacing = 8, Width = 188 };
        panel.Children.Add(new TextBlock
        {
            Text = "Ruler angle",
            FontSize = 12,
            Opacity = 0.7,
        });
        var box = new TextBox
        {
            Text = $"{(((Surface.RulerAngle % 180) + 180) % 180):0}",
            SelectionStart = 0,
        };
        panel.Children.Add(box);
        panel.Children.Add(new TextBlock
        {
            Text = "Degrees. Two fingers on the page twist it too.",
            FontSize = 11,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });

        void Commit()
        {
            if (double.TryParse(box.Text.Trim().TrimEnd('\u00B0'),
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.CurrentCulture, out double deg) ||
                double.TryParse(box.Text.Trim().TrimEnd('\u00B0'),
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out deg))
            {
                Surface.RulerAngle = deg;
                Surface.Refresh();
                ShowStatus($"Ruler at {(((deg % 180) + 180) % 180):0}\u00B0.");
            }
            fly.Hide();
        }

        box.KeyDown += (_, ke) =>
        {
            if (ke.Key != Windows.System.VirtualKey.Enter) return;
            ke.Handled = true;
            Commit();
        };
        var set = new Button { Content = "Set", HorizontalAlignment = HorizontalAlignment.Right };
        set.Click += (_, _) => Commit();
        panel.Children.Add(set);

        fly.Content = panel;
        fly.ShowAt(Surface, new FlyoutShowOptions
        {
            Position = new Point(screen.X, screen.Y),
        });
        box.Focus(FocusState.Programmatic);
        box.SelectAll();
    }

    /// <summary>11.4 item 28 and 10.8 - what the two sampling tools do with what
    /// they picked up.
    ///
    /// <para><b>Eyedropper</b> takes the colour, exactly as the keyboard
    /// accelerator has always done.</para>
    ///
    /// <para><b>Mix</b> blends it into the ink you are holding. The interesting
    /// case is a tap on bare paper: 10.8 rules that mixing with the page
    /// DILUTES rather than tints, so tapping the paper thins your ink toward
    /// transparency instead of dragging it toward the paper's colour. The fork
    /// is not made here - the ground is simply handed to
    /// <see cref="PigmentMix.Blend"/>, which is where 10.8 asks for it to
    /// live.</para>
    ///
    /// <para>The ground passed is <c>PaperTextures.Ground</c>, not
    /// <c>NotePage.Background</c>: on a Blueprint or Brown Paper page those
    /// differ, and it is the one the reader can SEE that a tap on the paper
    /// means.</para></summary>
    private void OnToolSampled(ToolType tool, Windows.UI.Color sampled, bool bareGround)
    {
        var ground = PaperTextures.Ground(_curPage);
        Windows.UI.Color result;
        if (tool == ToolType.Eyedropper)
        {
            result = sampled;
        }
        else
        {
            // A tap that fell through to the paper means the ground itself,
            // whatever NotePage.Background happens to hold under a texture.
            var other = bareGround ? ground : sampled;
            var ink = ActivePreset() is { } cur ? ColorUtil.Parse(cur.Color) : Surface.PenColor;
            result = PigmentMix.Blend(ink, other, 0.5, ground);
        }

        if (ActivePreset() is { } preset)
        {
            preset.Color = ColorUtil.ToHex(result);
            SyncPenStrip();
            ScheduleSave();
        }
        Surface.PenColor = result;
        PushRecentColor(result);
        ToolUiChanged?.Invoke();

        if (tool == ToolType.Eyedropper)
        {
            ShowStatus($"Picked {ColorUtil.ToHex(result)}");
        }
        else if (bareGround)
        {
            ShowStatus($"Thinned to {Math.Round(result.A / 255.0 * 100)}% \u2014 " +
                       "mixing with the page dilutes the ink rather than tinting it.");
        }
        else
        {
            ShowStatus($"Mixed to {ColorUtil.ToHex(result)}");
        }
    }

    private void InsertShape_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not string tag) return;
        (ShapeKind kind, bool equal)? spec = tag switch
        {
            "Line" => (ShapeKind.Line, false),
            "Arrow" => (ShapeKind.Arrow, false),
            "Rect" => (ShapeKind.Rect, false),
            "Square" => (ShapeKind.Rect, true),
            "Ellipse" => (ShapeKind.Ellipse, false),
            "Circle" => (ShapeKind.Ellipse, true),
            "Triangle" => (ShapeKind.Triangle, false),
            "RightTriangle" => (ShapeKind.RightTriangle, false),
            "Diamond" => (ShapeKind.Diamond, false),
            "Parallelogram" => (ShapeKind.Parallelogram, false),
            "Trapezoid" => (ShapeKind.Trapezoid, false),
            "Pentagon" => (ShapeKind.Pentagon, false),
            "Hexagon" => (ShapeKind.Hexagon, false),
            "Star" => (ShapeKind.Star, false),
            "AxesXY" => (ShapeKind.AxesXY, false),
            "AxesXYZ" => (ShapeKind.AxesXYZ, false),
            _ => null,
        };
        if (spec is not { } sp) return;
        // §58.12: the tool switches to Select only when the shape was actually
        // placed (LayerGate.CreateThen). Round 3 switched it first, so a
        // refused insert (§58.11 R1) still took the user's pen away.
        bool placed = LayerGate.CreateThen(() => Surface.InsertShape(sp.kind, sp.equal),
                                           () => SelectTool("Select"));
        // §58.11 R1: a refused insert has already put its message up; do not
        // cover it with instructions for a shape that is not there.
        if (!placed) return;
        ShowStatus("Drag the shape to move it; drag a corner handle to resize. Del removes it.");
    }

    // =======================================================================
    // Undo / redo / history / replay
    // =======================================================================
    private void Undo_Click(object sender, RoutedEventArgs e) => Surface.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Surface.Redo();

    /// <summary>16.8 item 3. This must not fault when the pair is not there and
    /// must not be the thing that puts it back.
    ///
    /// <para>It only ever writes IsEnabled - never Visibility - so it cannot
    /// undo <see cref="ApplyToolbarVisibility"/>'s decision, and the
    /// null-conditional covers the case where the fields have not been realised
    /// yet. Enabling a collapsed button is harmless; the point is that whether
    /// the pair is SHOWN has exactly one owner.</para></summary>
    private void UpdateUndoButtons()
    {
        if (BtnUndo != null) BtnUndo.IsEnabled = Surface.UndoManager.CanUndo;
        if (BtnRedo != null) BtnRedo.IsEnabled = Surface.UndoManager.CanRedo;
    }

    // ---- CONCEPTS-REF 11.5 item 34 / 11.20 item 14 ----------------------
    // HISTORY MOVED INTO THE QUILL DROPDOWN, opening a floating panel docked to
    // the RIGHT of the screen in the Settings / Export / Objects family. What was
    // a 240 DIP flyout hung off BtnHistory is now Controls/HistoryWindow.cs, and
    // the replay toggle went with it.
    private HistoryWindow? _historyWin;

    private void History_Click(object sender, RoutedEventArgs e) => OpenHistoryWindow();

    private void OpenHistoryWindow()
    {
        var win = EnsureHistoryWindow();
        win?.Toggle();
    }

    /// <summary>Built on first use, exactly like the Brushes and Objects
    /// libraries. Every delegate points at the SAME call the top bar's flyout
    /// made, so the panel cannot report or drive anything the old surface did
    /// not.</summary>
    private HistoryWindow? EnsureHistoryWindow()
    {
        try
        {
            if (_historyWin == null)
            {
                _historyWin = HistoryWindow.Attach(CanvasArea, new HistoryWindow.Host
                {
                    Entries = () => Surface.UndoManager.History,
                    StrokeCount = () => _curPage?.Strokes.Count ?? 0,
                    Replaying = () => Surface.IsReplaying,
                    SetReplaying = on =>
                    {
                        if (on) Surface.StartReplay();
                        else Surface.StopReplay();
                    },
                    Undo = () => Surface.Undo(),
                    Redo = () => Surface.Redo(),
                    CanUndo = () => Surface.UndoManager.CanUndo,
                    CanRedo = () => Surface.UndoManager.CanRedo,
                    Status = ShowStatus,
                });
                // K.21: it lives in the popup layer, so it joins the solver as a
                // VIRTUAL obstacle reporting its own rectangle - the bare canvas
                // panes move out from under it and it is never moved itself.
                try { _chromeBars?.Layout.RegisterRect("history", () => _historyWin?.Bounds); } catch { }
            }
            return _historyWin;
        }
        catch (Exception ex)
        {
            ShowProblem("The History panel could not open: " + ex.Message);
            return null;
        }
    }

    private void UndoAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AnyTextInputFocused)
        {
            if (Surface.TryUndoFocusedPastedBox()) { args.Handled = true; return; }
            args.Handled = false;
            return;
        }
        Surface.Undo();
        args.Handled = true;
    }

    private void RedoAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AnyTextInputFocused)
        {
            args.Handled = false;
            return;
        }
        Surface.Redo();
        args.Handled = true;
    }

    private void DeleteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AnyTextInputFocused)
        {
            args.Handled = false;
            return;
        }
        if (Surface.HasDeletable)
        {
            if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem("The selection is locked"); args.Handled = true; return; }
            args.Handled = true;
        }
        else
        {
            args.Handled = false;
        }
    }

    private void DuplicateAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AnyTextInputFocused)
        {
            args.Handled = false;
            return;
        }
        Surface.CommitActiveSelection();
        Surface.DuplicateSelection();
        args.Handled = true;
    }

    /// <summary>§59.10 (TODO 8.20, screen run 27: Ctrl+Shift+V typed "yy"): the
    /// paste-as-plain-text key. It used to type the text itself AND the box
    /// pasted as well. The box's own Paste event now owns the plain paste too
    /// (<see cref="OnTextBoxPaste"/> reads the chord); this handler may also
    /// paste, in case the box does not raise its event for this key, and the
    /// two share one <see cref="PasteOnce"/> claim so exactly one of them
    /// inserts, in either order. The decision is
    /// <see cref="PasteRoute.ForPlainAccelerator"/>.</summary>
    private void PastePlainTextAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var box = Surface.ActiveTextBox;
        var clip = ReadClipboardShape();
        bool fresh = TextBoxFocused && _pasteOnce.TryClaim(Environment.TickCount64);
        switch (PasteRoute.ForPlainAccelerator(TextBoxFocused, clip, fresh))
        {
            case PasteAction.TextIntoBox:
                args.Handled = true;
                _ = PasteTextIntoBoxAsync(box, clip, plain: true);
                return;
            case PasteAction.Swallow:
                args.Handled = true;    // this key press already pasted
                return;
            default:
                args.Handled = false;
                return;
        }
    }

    /// <summary>The canvas menu's "Paste as plain text" (a click, one
    /// request): through the same one inserter as every other paste, into the
    /// box that was focused when the menu OPENED (§59.19).</summary>
    private void PastePlainText(MenuBox? opened)
    {
        var box = ReclaimMenuBox(opened);
        var clip = ReadClipboardShape();
        if (PasteRoute.ForContextMenuPlain(box != null, clip) == PasteAction.TextIntoBox)
            _ = PasteTextIntoBoxAsync(box, clip, plain: true);
    }

    /// <summary>§59.19 (older bug): the box that had the keyboard when the
    /// canvas menu opened, and its selection. A <c>MenuFlyout</c> takes the
    /// focus as it opens, and the box gives up being the active box on the
    /// next tick, so by the time an item is clicked the box no longer looks
    /// focused - the menu's Paste went to the canvas and its Paste as plain
    /// text did nothing.</summary>
    private sealed record MenuBox(RichEditBox Box, int Start, int End);

    /// <summary>§59.19: the menu's box, focused again with its selection put
    /// back, if it is still on the page (<see cref="PasteRoute.MenuBoxFocused"/>);
    /// otherwise null and the canvas routes as before.</summary>
    private RichEditBox? ReclaimMenuBox(MenuBox? opened)
    {
        if (!PasteRoute.MenuBoxFocused(opened != null, opened != null && Surface.IsLiveTextBox(opened.Box))) return null;
        var box = opened!.Box;
        try { box.Focus(FocusState.Programmatic); } catch { }
        try { box.Document.Selection.SetRange(opened.Start, opened.End); } catch { }
        return box;
    }

    // =======================================================================
    // Zoom / view
    // =======================================================================
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(1.25f);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Surface.ZoomBy(1f / 1.25f);
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => Surface.SetViewZoom(1f);
    private void HomeView_Click(object sender, RoutedEventArgs e) => Surface.ResetView();
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => Surface.FitToContent(28);

    private void OnViewChanged()
    {
        int pctNum = (int)Math.Round(Surface.ViewZoom * 100);
        if (pctNum != _lastZoomPctNum)
        {
            _lastZoomPctNum = pctNum;
            var pct = $"{pctNum}%";
            ZoomText.Text = pct;
            ZoomBtnText.Text = pct;
            FadeIn(ZoomBorder, 120, pop: false);
            _zoomTimer.Stop();
            _zoomTimer.Start();
        }
        // Speed round 2, step 1 (F1; owner ruling 2026-11-30): a pan, zoom or page
        // load does NOT schedule a save. ScheduleSave ran LibraryStore.PersistSettings
        // on every view delta (120 to 240 a second) and restarted _saveTimer, so a pan
        // after a stroke pushed that stroke's save back and a pan alone queued a full
        // library write 1.5 s later. InkSurface.OnViewChanged has already written
        // ViewX, ViewY and ViewZoom into the page model, so the view rides every later
        // save, page switch, close and session-end save.
    }

    // =======================================================================
    // Page settings
    // =======================================================================
    private void BgPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null || sender is not Button b || b.Tag is not string hex) return;
        SetPageBackground(hex);
    }

    /// <summary>§9.5 / §17.3 — press once to APPLY the remembered colour, press
    /// again to EDIT it.
    ///
    /// <para>This button used to open the wheel on EVERY press, seeded with
    /// <c>_curPage.Background</c>, and it never wrote the user's choice down.
    /// That is 17.3's "mirrors the current page colour" in its purest form: the
    /// control held nothing, so there was nothing to apply and no second press
    /// to distinguish. It now reads the same remembered colour and asks the same
    /// question the settings panel's swatch does - <see cref="PaperTextures"/>
    /// owns both, so the two surfaces cannot drift into two conventions.</para></summary>
    private void BgCustom_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null) return;
        if (!PaperTextures.CustomPressEdits(_library, _curPage))
        {
            // FIRST press: apply what the user already chose. No wheel.
            SetPagePaper(null, _library.CustomPageColor);
            SyncBgCustomButton();
            return;
        }
        // One drag of the picker is ONE edit session: the contrast baseline is
        // taken on the first callback and held until the picker closes, so the
        // sixty callbacks in between cannot compound.
        EndContrastSession();
        OpenColorPicker(BgCustomBtn, PaperTextures.CustomSeed(_library, _curPage),
            c =>
            {
                PaperTextures.RememberCustom(_library, c);
                SetPageBackground(ColorUtil.ToHex(c));
                SyncBgCustomButton();
            },
            EndContrastSession);
    }

    /// <summary>Keeps the flyout's custom-colour button telling the truth about
    /// which of §9.5's two presses it is offering. Called wherever the page or
    /// the remembered colour can have moved.</summary>
    private void SyncBgCustomButton()
    {
        if (BgCustomBtn == null) return;
        bool edits = PaperTextures.CustomPressEdits(_library, _curPage);
        BgCustomBtn.Content = PaperTextures.CustomColour(_library) == null
            ? "Custom colour…"
            : edits ? "Custom colour — edit…" : "Custom colour";
        ToolTipService.SetToolTip(BgCustomBtn,
            PaperTextures.CustomColour(_library) == null
                ? "Pick a custom page colour."
                : edits ? "Press to edit this colour."
                        : "Applies your custom colour. Press it again to edit it.");
    }

    // Applies a page background and, when the page flips between light and dark,
    // flips near-black/near-white text with it so notes stay readable (#10-batch2).
    private void SetPageBackground(string hex)
    {
        if (_curPage == null) return;
        _curPage.Background = hex;
        ApplyTextContrast();
        Surface.Refresh();
        SyncThemeToPage();   // §paper-theme: a dark page can now darken the whole app
        ScheduleSave();
    }

    // ---- the contrast flip, made non-destructive --------------------------
    //
    // The flip used to run STRAIGHT ON THE STORED RTF, and the colour picker
    // calls back on every drag frame. Dragging a background across the
    // light/dark threshold therefore rewrote every text box repeatedly, and it
    // was lossy each time: a deliberate #303030 became ivory on the way into
    // dark and #141413 on the way back out, so the colour the user chose was
    // gone after one wobble of the picker, with nothing to undo.
    //
    // Now every flip is computed from a BASELINE captured when the edit session
    // opened, not from whatever the last frame left behind. That makes the
    // operation idempotent and exactly reversible: drag into dark and back out
    // and the text is byte-for-byte what it started as, #303030 included.
    //
    // What this deliberately does NOT do is derive the display colour at render
    // time. Text boxes are real RichEditBoxes and the RTF in the model is what
    // the control is loaded from and saved back to, so an "automatic" colour
    // would have to be threaded through every SetText/GetText round trip in
    // InkSurface. That is the right end state and it is a separate change.
    private Dictionary<Guid, string>? _contrastBaseline;

    /// <summary>Drops the baseline, so the NEXT background change starts a new
    /// edit session from the text as it stands now. Called when the page changes
    /// under us and when the background picker closes - anything later is a
    /// fresh user action and must not be undone by an older snapshot.</summary>
    private void EndContrastSession() => _contrastBaseline = null;

    private void ApplyTextContrast()
    {
        if (_curPage == null || _curPage.Texts.Count == 0) return;
        // The live RichEditBox is the truth for whichever box is open, so pull
        // it into the model BEFORE snapshotting or comparing. The old order
        // flipped the model and then flushed the editor over the top, which
        // silently discarded the flip for the box being edited.
        // Audit 20.10: if the flush fails, stop BEFORE snapshotting _contrastBaseline,
        // rewriting t.Rtf, or calling RebuildTextLayer(), so live typed text stays on screen.
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, TryFlushSurfaceTexts("text contrast", stopOnFail: true))) return;

        _contrastBaseline ??= _curPage.Texts.ToDictionary(t => t.Id, t => t.Rtf ?? "");

        bool nowDark = PageTheme.Luminance(PaperGround(_curPage)) < 0.5;
        bool moved = false;
        foreach (var t in _curPage.Texts)
        {
            if (!_contrastBaseline.TryGetValue(t.Id, out var original)) continue;   // added mid-session
            var next = FlipTextContrast(original, nowDark);
            if (next == t.Rtf) continue;
            t.Rtf = next;
            moved = true;
        }
        if (moved) Surface.RebuildTextLayer();
    }

    /// <summary>Applies a paper texture (and the plain colour that goes with it)
    /// to the active page. <paramref name="paper"/> null/empty = today's plain
    /// colour. Single entry point, so the theme re-derive can never be forgotten.</summary>
    internal void SetPagePaper(string? paper, string? hex)
    {
        if (_curPage == null) return;
        _curPage.Paper = string.IsNullOrEmpty(paper) ? null : paper;
        if (!string.IsNullOrEmpty(hex)) { SetPageBackground(hex); return; }   // that path syncs + saves
        Surface.Refresh();
        SyncThemeToPage(immediate: true);   // a discrete pick, not a drag
        ScheduleSave();
    }

    // Rewrites one RTF colour table: near-black ink turns ivory on a dark page
    // and near-white ink turns near-black on a light page. Colours with real hue
    // (reds, blues, highlights) are left alone.
    //
    // PURE: it takes the ORIGINAL rtf and returns the flipped one rather than
    // mutating the page in place, which is what lets ApplyTextContrast recompute
    // from a baseline on every frame of a drag instead of compounding.
    private static string FlipTextContrast(string rtf, bool nowDark)
    {
        if (string.IsNullOrEmpty(rtf)) return rtf;
        return System.Text.RegularExpressions.Regex.Replace(rtf,
            @"\\red(\d{1,3})\\green(\d{1,3})\\blue(\d{1,3})",
            m =>
            {
                int r = int.Parse(m.Groups[1].Value), g = int.Parse(m.Groups[2].Value), b = int.Parse(m.Groups[3].Value);
                int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                bool greyish = max - min < 40;   // only flip near-neutral colours
                int lum = (r * 299 + g * 587 + b * 114) / 1000;
                if (greyish && nowDark && lum < 100) return @"\red250\green249\blue245";   // ivory
                if (greyish && !nowDark && lum > 180) return @"\red20\green20\blue19";     // near-black
                return m.Value;
            });
    }

    private void SetDefaultBg_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null) return;
        _library.DefaultBackground = _curPage.Background;
        ScheduleSave();
        ShowStatus($"New pages will now start with {_library.DefaultBackground}.");
    }

    private void SetNotebookDefaultBg_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null || _curNb == null) { ShowStatus("No active notebook."); return; }
        _curNb.DefaultBackground = _curPage.Background;
        ScheduleSave();
        ShowStatus($"New pages in this notebook will start with {_curNb.DefaultBackground}.");
    }

    private void SetDefaultGrid_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null) return;
        _library.DefaultGrid = _curPage.Grid;
        _library.DefaultGridSpacing = _curPage.GridSpacing;
        ScheduleSave();
        ShowStatus("New pages will now start with this grid.");
    }

    private void SetNotebookDefaultGrid_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null || _curNb == null) { ShowStatus("No active notebook."); return; }
        _curNb.DefaultGrid = _curPage.Grid;
        _curNb.DefaultGridSpacing = _curPage.GridSpacing;
        ScheduleSave();
        ShowStatus("New pages in this notebook will start with this grid.");
    }

    // Single owner of the picker-row <-> GridType relation (CONCEPTS-DIRECTION
    // 7.4): the enum serialises by integer, so the picker must never be a bare
    // index cast that a reordered list could silently repoint.
    private static readonly GridType[] GridKindMap =
        { GridType.None, GridType.Dotted, GridType.Square, GridType.Lines, GridType.Isometric, GridType.Triangle };

    private void GridRadios_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || _curPage == null || GridRadios.SelectedIndex < 0) return;
        if (GridRadios.SelectedIndex < GridKindMap.Length)
            _curPage.Grid = GridKindMap[GridRadios.SelectedIndex];
        Surface.Refresh();
        ScheduleSave();
    }

    // ---- page size + perspective (U1, CONCEPTS-DIRECTION 7) ----

    private void EnsurePageSizeCombo()
    {
        if (PageSizeCombo.Items.Count == 0)
            foreach (var d in PageSizes.Table)
                PageSizeCombo.Items.Add(new ComboBoxItem { Content = d.Name, Tag = d.Preset });

        // The unit list is built FROM THE ENUM, in enum order, so the combo's
        // index is the enum value by construction. It used to be three items
        // hard-coded in XAML while this method assigned SelectedIndex =
        // (int)page.PageUnit - so the moment K.23 appended cm / m / km / ft / yd
        // / mi, opening a page that used one of them threw
        // ArgumentException out of Selector.SelectedIndex, and the throw took
        // SwitchToPage with it: no dial, no floating bars, no page.
        if (CustomUnitCombo.Items.Count == 0)
            foreach (PageSizeUnit u in Enum.GetValues<PageSizeUnit>())
                CustomUnitCombo.Items.Add(new ComboBoxItem
                {
                    Content = PageSizes.Abbrev(u),
                    Tag = u,
                });
    }

    private void SyncPageSizeUi(NotePage page)
    {
        EnsurePageSizeCombo();
        int idx = Array.FindIndex(PageSizes.Table, d => d.Preset == page.PageSize);
        PageSizeCombo.SelectedIndex = Math.Max(0, idx);
        PageLandscapeCheck.IsChecked = page.PageLandscape;
        CustomSizePanel.Visibility = page.PageSize == PageSizePreset.Custom ? Visibility.Visible : Visibility.Collapsed;
        CustomWidthBox.Value = page.PageWidth > 0 ? page.PageWidth : 800;
        CustomHeightBox.Value = page.PageHeight > 0 ? page.PageHeight : 1100;
        // Clamped as well as filled: a library.json written by a newer build
        // could still carry a unit this one has never heard of, and a settings
        // combo is never worth throwing a page load away for.
        CustomUnitCombo.SelectedIndex =
            Math.Clamp((int)page.PageUnit, 0, Math.Max(0, CustomUnitCombo.Items.Count - 1));
        PerspectiveCombo.SelectedIndex = Math.Clamp(page.Perspective?.Vps.Count ?? 0, 0, 3);
        PerspectiveRecentreBtn.Visibility = page.Perspective == null ? Visibility.Collapsed : Visibility.Visible;
        UpdatePageSizeInfo(page);
    }

    private void UpdatePageSizeInfo(NotePage page)
    {
        if (PageSizes.TryResolve(page, out double w, out double h))
            PageSizeInfo.Text = $"{w:0} x {h:0} world units ({w / 96.0:0.##} x {h / 96.0:0.##} in)";
        else
            PageSizeInfo.Text = "Infinite canvas - no page boundary.";
    }

    private void PageSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || _curPage == null) return;
        if ((PageSizeCombo.SelectedItem as ComboBoxItem)?.Tag is not PageSizePreset preset) return;
        _curPage.PageSize = preset;
        CustomSizePanel.Visibility = preset == PageSizePreset.Custom ? Visibility.Visible : Visibility.Collapsed;
        if (preset == PageSizePreset.Custom && _curPage.PageWidth <= 0)
        {
            // An emptied NumberBox reads NaN; never store it.
            if (PageSizes.IsValidDimension(CustomWidthBox.Value)) _curPage.PageWidth = CustomWidthBox.Value;
            if (PageSizes.IsValidDimension(CustomHeightBox.Value)) _curPage.PageHeight = CustomHeightBox.Value;
            _curPage.PageUnit = (CustomUnitCombo.SelectedItem as ComboBoxItem)?.Tag is PageSizeUnit cu ? cu : PageSizeUnit.Pixels;
        }
        UpdatePageSizeInfo(_curPage);
        Surface.Refresh();
        ScheduleSave();
    }

    private void PageLandscape_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _curPage == null) return;
        _curPage.PageLandscape = PageLandscapeCheck.IsChecked == true;
        UpdatePageSizeInfo(_curPage);
        Surface.Refresh();
        ScheduleSave();
    }

    private void CustomSize_Changed(object sender, object e)
    {
        if (_syncingUi || _curPage == null || _curPage.PageSize != PageSizePreset.Custom) return;
        if (PageSizes.IsValidDimension(CustomWidthBox.Value)) _curPage.PageWidth = CustomWidthBox.Value;
        if (PageSizes.IsValidDimension(CustomHeightBox.Value)) _curPage.PageHeight = CustomHeightBox.Value;
        _curPage.PageUnit = (CustomUnitCombo.SelectedItem as ComboBoxItem)?.Tag is PageSizeUnit cu ? cu : PageSizeUnit.Pixels;
        UpdatePageSizeInfo(_curPage);
        Surface.Refresh();
        ScheduleSave();
    }

    private void PerspectiveCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || _curPage == null || PerspectiveCombo.SelectedIndex < 0) return;
        int vps = PerspectiveCombo.SelectedIndex;   // 0 = off, else VP count
        if (vps == 0)
        {
            _curPage.Perspective = null;
        }
        else
        {
            _curPage.Perspective ??= new PerspectiveDef();
            PlacePerspectivePoints(_curPage.Perspective, vps);
        }
        PerspectiveRecentreBtn.Visibility = _curPage.Perspective == null ? Visibility.Collapsed : Visibility.Visible;
        Surface.Refresh();
        ScheduleSave();
    }

    private void PerspectiveRecentre_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage?.Perspective == null) return;
        PlacePerspectivePoints(_curPage.Perspective, _curPage.Perspective.Vps.Count);
        Surface.Refresh();
        ScheduleSave();
    }

    // =======================================================================
    // CONCEPTS-REF 12 - the grid editor page's host side
    // =======================================================================
    /// <summary>Writes a whole <see cref="GridSpec"/> onto the page. ONE call,
    /// one canvas invalidation and one scheduled save, however many fields a
    /// 12.4 preset moved.
    ///
    /// <para>The new fields are all zero-means-unset, so a value that IS the
    /// default is stored as zero and the page's JSON does not grow.</para></summary>
    private void ApplyGridSpec(GridSpec s)
    {
        if (_curPage is not { } p) return;

        // A preset PLACES the points; nothing else may. Read what the page was on
        // BEFORE the spec overwrites it: committing the density or the line weight
        // must not silently drag a hand-placed vanishing point back onto the
        // preset's geometry, and 12.6's Edit Points commits on its way out.
        bool presetMoved = s.IsPerspective && s.Preset != "Custom" &&
                           !string.Equals(p.GridPreset, s.Preset, StringComparison.Ordinal);
        bool countMoved = s.IsPerspective && (p.Perspective?.Vps.Count ?? 0) != s.VpCount;

        // Snapshotted BEFORE anything below moves it, and only when there is
        // something to lose: a preset (or a point-count change) that OVERWRITES
        // an existing hand-placed or previously-preset grid gets a way back
        // (SetPerspectivePresetAction, pushed below); a page with no points yet
        // is not replacing anything, so no undo entry is pushed for it, exactly
        // as turning any OTHER grid kind on has never been an undo step.
        var priorDef = p.Perspective;
        bool hadPoints = priorDef != null && priorDef.Vps.Count > 0;
        string? priorPreset = p.GridPreset;
        var priorVps = hadPoints ? priorDef!.Vps.Select(v => new CanvasPoint(v.X, v.Y)).ToList() : null;
        double priorHorizonY = priorDef?.HorizonY ?? 0;
        double priorAngle = priorDef?.HorizonAngle ?? 0;

        p.GridPreset = s.Preset == "Custom" ? null : s.Preset;
        p.GridSpacing = Math.Max(2, s.Spacing);
        p.GridDivisions = s.Divisions <= 1 ? 0 : Math.Clamp(s.Divisions, 2, 64);
        p.GridWeight = Math.Abs(s.Weight - 1) < 1e-6 ? 0 : Math.Clamp(s.Weight, 0.25, 8);
        p.GridOpacity = Math.Clamp(s.Opacity, 0, 1);
        p.GridColor = s.Colour;
        p.GridAngle = s.Angle;
        p.GridPortrait = s.Portrait;
        p.GridConfine = s.Confine;

        if (s.IsPerspective)
        {
            // 12.5 puts the perspective kinds in the same one-of row as the
            // lattices, so choosing one clears the other.
            p.Grid = GridType.None;
            p.Perspective ??= new PerspectiveDef();
            p.Perspective.RayCount = Math.Clamp(s.Density, 4, 96);
            if (presetMoved || countMoved || p.Perspective.Vps.Count == 0)
            {
                PlacePerspectiveShape(p.Perspective, s);
                if (hadPoints)
                {
                    var def = p.Perspective;
                    var toVps = def.Vps.Select(v => new CanvasPoint(v.X, v.Y)).ToList();
                    Surface.ApplyPageAction(new SetPerspectivePresetAction(
                        def, priorPreset, p.GridPreset,
                        priorHorizonY, priorAngle, priorVps!,
                        def.HorizonY, def.HorizonAngle, toVps));
                }
            }
        }
        else
        {
            p.Grid = s.AsGridType;
            p.Perspective = null;
        }

        _syncingUi = true;
        GridRadios.SelectedIndex = Math.Max(0, Array.IndexOf(GridKindMap, p.Grid));
        PerspectiveCombo.SelectedIndex = Math.Clamp(p.Perspective?.Vps.Count ?? 0, 0, 3);
        PerspectiveRecentreBtn.Visibility = p.Perspective == null ? Visibility.Collapsed : Visibility.Visible;
        _syncingUi = false;

        _gridEditor?.Sync();
        Surface.Refresh();
        ScheduleSave();
    }

    /// <summary>12.5: turn a perspective grid of N points on, or off with 0.</summary>
    private void SetPerspectiveCount(int n)
    {
        if (_curPage is not { } p) return;
        if (n <= 0) p.Perspective = null;
        else
        {
            p.Perspective ??= new PerspectiveDef();
            PlacePerspectivePoints(p.Perspective, n);
        }
        _syncingUi = true;
        PerspectiveCombo.SelectedIndex = Math.Clamp(n, 0, 3);
        PerspectiveRecentreBtn.Visibility = p.Perspective == null ? Visibility.Collapsed : Visibility.Visible;
        _syncingUi = false;
        _gridEditor?.Sync();
        Surface.Refresh();
        ScheduleSave();
    }

    /// <summary>Resolves a 12.4 preset's FRAME FRACTIONS into the canvas
    /// coordinates the model actually stores, against 14.5's REFERENCE FRAME.
    ///
    /// <para>The frame is <see cref="NotePage.RefFrame"/> - the viewport as it
    /// stood on the page's first frame - and nothing else. Not the live view,
    /// which the user has panned and zoomed by the time a preset is picked, and
    /// which would slide every point each time it moved. Not the artboard
    /// either, which this used to prefer when the page had one: 14.5 is explicit
    /// that the frame is the FIRST VIEW and therefore differs between screens,
    /// and an artboard-derived frame is the same on every screen. A page that
    /// somehow reaches here without one - the surface has never painted it - gets
    /// the live view as a last resort, which is what the capture would have
    /// stored anyway.</para></summary>
    private void PlacePerspectiveShape(PerspectiveDef def, GridSpec s)
    {
        var shape = s.Shape();
        if (shape == null || shape.VpXF.Length == 0) return;

        Surface.EnsureRefFrame();
        double fx, fy, fw, fh;
        if (_curPage?.RefFrame is { IsUsable: true } frame)
        {
            fx = frame.X; fy = frame.Y; fw = frame.W; fh = frame.H;
        }
        else
        {
            float z = Math.Max(0.01f, Surface.ViewZoom);
            var off = Surface.ViewOffset;
            fx = -off.X / z; fy = -off.Y / z;
            fw = Math.Max(64, Surface.ActualWidth) / z;
            fh = Math.Max(64, Surface.ActualHeight) / z;
        }

        // Portrait measures the SAME fractions against a portrait frame, which is
        // why a perspective grid carries the control at all and a square one does
        // not: the points genuinely land somewhere else.
        if (s.Portrait)
        {
            double cx = fx + fw / 2, cy = fy + fh / 2;
            (fw, fh) = (fh, fw);
            fx = cx - fw / 2; fy = cy - fh / 2;
        }

        def.HorizonY = fy + shape.HorizonF * fh;
        // 12.4 describes positions and never a tilt, so a preset is LEVEL. Left
        // standing, a tilt the user had put in with 12.9's rotation grip would
        // survive the placement and the horizon - drawn through the first point
        // at the stored angle - would no longer pass through the second.
        def.HorizonAngle = 0;
        def.Vps.Clear();
        foreach (double xf in shape.VpXF)
            def.Vps.Add(new CanvasPoint(fx + xf * fw, def.HorizonY));
        // The third point's x comes from its OWN measured fraction
        // (VpShape.ThirdXF), not a hardcoded frame centre - §15.5d.2 found
        // most 3-point presets put it well off-centre. This used to write a
        // literal 0.5 here, independently of the same literal 0.5 GridArt and
        // GridPresets.Shape each wrote - three copies of one assumption, the
        // shape of defect §0 and §49 both describe.
        if (shape.ThirdYF is double t)
            def.Vps.Add(new CanvasPoint(fx + (shape.ThirdXF ?? 0.5) * fw, fy + t * fh));
    }

    // ---- 12.6: the on-canvas vanishing-point editor -----------------------
    private GridPointEditor? _gridEditor;

    /// <summary>12.6. Pressing Edit Points dismisses the panel (the panel does
    /// that itself before calling) and enters an on-canvas editing mode.</summary>
    private void BeginGridPointEdit()
    {
        if (_curPage?.Perspective == null || _curPage.Perspective.Vps.Count == 0)
        {
            ShowStatus("This page has no vanishing points to edit.");
            return;
        }
        _gridEditor ??= GridPointEditor.Attach(CanvasArea, new GridPointEditor.Host
        {
            Surface = Surface,
            Page = () => _curPage,
            Changed = () => Surface.Refresh(),
            Save = ScheduleSave,
            // 12.8's tilt readout borrows two cells of the top bar. Reached
            // through PanelLayout, which already registers them by id, so the
            // files that OWN the chrome are not touched by this feature.
            Chrome = id => _chromeBars?.Layout.Element(id),
            SyncChrome = () => _chromeBars?.SyncReadouts(),
        });
        _gridEditor.Closed = () => _settingsWin?.Show();
        _gridEditor.Begin();
    }

    /// <summary>Places N points with no preset named - the perspective combo and
    /// the Recentre button.
    ///
    /// <para>14.5 leaves ONE placement rule, so this is the default preset put
    /// through the same quartering rather than a second geometry of its own. The
    /// version it replaces spread the points 1.3 half-views either side of the
    /// LIVE view centre, which is both the "far left edge" 14.5 rejects and the
    /// read-the-viewport-live behaviour it forbids.</para></summary>
    private void PlacePerspectivePoints(PerspectiveDef def, int vpCount)
    {
        int n = Math.Clamp(vpCount, 1, 3);
        PlacePerspectiveShape(def, new GridSpec
        {
            Kind = n switch
            {
                1 => GridKind.OnePoint,
                2 => GridKind.TwoPoint,
                _ => GridKind.ThreePoint,
            },
            Preset = GridPresets.DefaultPreset(n),
            Portrait = _curPage?.GridPortrait ?? false,
        });
    }

    private void GridColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null) return;
        // Tag holds "#RRGGBB"; the untagged "Auto" swatch clears back to automatic
        _curPage.GridColor = (sender as FrameworkElement)?.Tag as string;
        Surface.Refresh();
        ScheduleSave();
    }

    private void SpacingSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingUi || _curPage == null) return;
        _curPage.GridSpacing = e.NewValue;
        Surface.Refresh();
        ScheduleSave();
    }

    // =======================================================================
    // Pen panel visibility
    // =======================================================================
    private void ApplyPenRowVisibility()
    {
        bool rowOn = _curPage?.PenRowVisible ?? true;
        bool showRow = _uiHidden ? _floatPen : rowOn;
        bool showChip = !_uiHidden && !rowOn;
        // outside pen/eraser mode neither the row nor its reopen chip belongs
        // on screen (#14-batch4); the floating pen in minimal UI stays manual
        //
        // The three tools 11.4 and 10.8 add all ACT ON THE PEN, so the row stays:
        // the ruler draws with it, and the eyedropper and Mix both write its
        // colour. Hiding the row under them would hide the one thing they change,
        // and Mix in particular is unreadable without it - the whole feedback for
        // a dilution is watching the row's swatch go pale.
        //
        // 17.21 RETIRES THE PEN-MODE GATE, and the reason is that its premise
        // expired. It read "outside pen/eraser mode neither the row nor its
        // reopen chip belongs on screen" (#14-batch4), which was true while the
        // row was a shelf of pens and nothing else. The row now CARRIES THE
        // TOOLS, so the gate had become self-defeating: clicking the row's own
        // Text, Select, FreeSpace or Fill cell hid the row that carried it - the
        // control disappearing at the moment it was used.
        //
        // Retiring it rather than widening the tag list, because a list would
        // have to name all eight and then be edited again by the next tool.
        // "The row belongs on screen because it is a tool surface" is the rule,
        // and the row is a tool surface in EVERY configuration it appears in:
        // with the Concepts shell up, legacyIsSurface below already said so
        // explicitly; with the shell off, the row is the only route the app has
        // to Fill, Eyedropper, Ruler and Mix, since the legacy TopBar carries
        // just Pen, Text, Select and FreeSpace.
        //
        // WHAT THIS CHANGES ON SCREEN. Nothing in the default configuration -
        // legacyIsSurface already overrode this gate there, which is exactly the
        // behaviour being generalised. With RadialToolDial switched OFF the row
        // now also stays up under Text, Select, FreeSpace and Fill, where it
        // used to fade; that is the fix, and it is the whole of the difference.
        // ONE request, THREE surfaces, exactly one of them up. The dial and the
        // section 2 palette each re-filter this on ToolSurfaceService inside
        // their own Wanted, so this call site cannot show two of them by getting
        // one condition wrong - which is the whole reason the choice lives in a
        // service rather than in an if here.
        //
        // 10.3 item 10: with "Bar" chosen the surface is the ORIGINAL horizontal
        // pen row, not PenBar. 17.17 gives the user the switch between the two -
        // ToolSurfaceService.LegacyBar - and it REPLACES rather than adding: the
        // enum is still two-valued and this only decides which implementation
        // "Bar" is. PenBar re-filters on the same flag inside its own Wanted, so
        // this call site cannot show both by getting one condition wrong.
        bool surfaceOn = _library.RadialToolDial && (!_uiHidden || _floatPen);
        bool bar = ToolSurfaceService.Current == ToolSurface.Bar;
        bool legacy = ToolSurfaceService.LegacyBar;
        bool conceptsBar = surfaceOn && bar && !legacy;
        // The legacy row IS the Bar surface unless the switch is off. It then
        // ignores the pen-mode gate above: inside the Concepts shell it is the
        // only tool surface on screen, and hiding it the moment the user picks
        // Text would leave them with nothing to draw from.
        bool legacyIsSurface = surfaceOn && bar && legacy;
        if (legacyIsSurface) { showRow = rowOn; showChip = !_uiHidden && !rowOn; }
        else if (_library.RadialToolDial) { showRow = false; showChip = false; }
        _toolWheel?.SetVisible(surfaceOn);
        _penBar?.SetVisible(conceptsBar);
        _chromeBars?.SetVisible(surfaceOn);   // the floating bars are chrome for both (V3 I)
        // slide in from the bottom edge the dock lives on, like the other bars
        if (PenTrayFadeIn(showRow)) { } else   // [tray]
        if (showRow) FadeIn(PenRow, slideY: 24); else FadeOut(PenRow);
        if (showChip) FadeIn(PenRowShowBtn); else FadeOut(PenRowShowBtn);
        // 15.3's fold depends on whether the floating clusters are up, and this
        // is the one place that decides it.
        ApplyFullscreenChrome();
    }

    private void PenRowCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (_uiHidden)
        {
            _floatPen = false;
        }
        else if (_curPage != null)
        {
            _curPage.PenRowVisible = false;
            ScheduleSave();
        }
        ApplyPenRowVisibility();
    }

    private void PenRowShow_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage != null)
        {
            _curPage.PenRowVisible = true;
            ScheduleSave();
        }
        ApplyPenRowVisibility();
    }

    // =======================================================================
    // Minimal UI / fullscreen
    // =======================================================================
    private void HideUi_Click(object sender, RoutedEventArgs e)
    {
        _uiHidden = true;
        _floatPen = false;
        FadeOut(TopBar);
        FadeOut(FormatBar);
        FadeOut(NotebookPanel);
        SetCalcOpen(false);
        // if the cluster was left tucked away as an edge tab, keep it tucked
        // (rather than popping the full 3-button cluster back over it).
        if (_minimalDocked) { PositionDockedTab(); FadeIn(MinimalButtonsTab, pop: false); }
        else FadeIn(MinimalButtons);
        ApplyPenRowVisibility();
        // hiding everything also goes full screen — but only take credit for it
        // if we weren't already full screen, so restore won't yank the user out.
        try
        {
            if (AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen)
            {
                _hideEnteredFullscreen = true;
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
            else
            {
                _hideEnteredFullscreen = false;
            }
        }
        catch { }
        UpdateFullscreenIcon();
    }

    private void RestoreUi_Click(object sender, RoutedEventArgs e)
    {
        if (_minimalButtonsDragged) return;
        _uiHidden = false;
        if (!RowFolded) FadeIn(TopBar, pop: false, slideY: -14);
        FadeOut(MinimalButtons);
        FadeOut(MinimalButtonsTab);
        if (BtnSidebar.IsChecked == true) FadeIn(NotebookPanel, slideX: -18);
        else FadeOut(NotebookPanel);
        UpdateFormatBarVisibility();
        ApplyPenRowVisibility();
        // only leave full screen if hiding the UI is what entered it; if the user
        // was already full screen beforehand, stay full screen.
        try
        {
            if (_hideEnteredFullscreen && AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                AppWindow.SetPresenter(AppWindowPresenterKind.Default);
                ReapplyBorderlessCaption();   // as in LeaveFullscreen: the fresh presenter brings the system caption back
            }
        }
        catch { }
        _hideEnteredFullscreen = false;
        UpdateFullscreenIcon();
    }

    private void SnapMinimalButtons()
    {
        try
        {
            var t = MinimalButtons.TransformToVisual(CanvasArea);
            var tl = t.TransformPoint(new Point(0, 0));
            double bw = MinimalButtons.ActualWidth, bh = MinimalButtons.ActualHeight;
            double cx = tl.X + bw / 2.0, cy = tl.Y + bh / 2.0;
            double w = CanvasArea.ActualWidth, h = CanvasArea.ActualHeight;

            // dragged flush against a side edge -> tuck away as a pull-out tab
            const double dockZone = 34;
            if (cx < dockZone || cx > w - dockZone)
            {
                CollapseMinimalButtons(left: cx < dockZone, top: cy < h / 2);
                return;
            }

            const double pad = 14;
            // snap to the NEAREST edge; near an edge's middle, magnetise to centre (#16-batch2)
            double dL = cx, dR = w - cx, dT = cy, dB = h - cy;
            double m = Math.Min(Math.Min(dL, dR), Math.Min(dT, dB));
            if (m == dT || m == dB)
            {
                bool top = m == dT;
                MinimalButtons.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                if (Math.Abs(cx - w / 2) < w / 6)
                {
                    MinimalButtons.HorizontalAlignment = HorizontalAlignment.Center;
                    MinimalButtons.Margin = new Thickness(0, top ? pad : 0, 0, top ? 0 : pad);
                }
                else
                {
                    bool left = cx < w / 2;
                    MinimalButtons.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                    double off = Math.Clamp(left ? cx - bw / 2 : w - cx - bw / 2, pad, Math.Max(pad, w - bw - pad));
                    MinimalButtons.Margin = new Thickness(left ? off : 0, top ? pad : 0, left ? 0 : off, top ? 0 : pad);
                }
            }
            else
            {
                bool left = m == dL;
                MinimalButtons.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                if (Math.Abs(cy - h / 2) < h / 6)
                {
                    MinimalButtons.VerticalAlignment = VerticalAlignment.Center;
                    MinimalButtons.Margin = new Thickness(left ? pad : 0, 0, left ? 0 : pad, 0);
                }
                else
                {
                    bool top = cy < h / 2;
                    MinimalButtons.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                    double off = Math.Clamp(top ? cy - bh / 2 : h - cy - bh / 2, pad, Math.Max(pad, h - bh - pad));
                    MinimalButtons.Margin = new Thickness(left ? pad : 0, top ? off : 0, left ? 0 : pad, top ? 0 : off);
                }
            }
            MinimalButtons.RenderTransform = null;
            PopIn(MinimalButtons, 0.96, 240);   // settle wobble on snap
        }
        catch { }
    }

    // Tucks the 3-button cluster away as a small tab flush in the nearest corner
    // of that edge -- exactly in the corner, never a pixel off-screen (#16-batch2).
    private void CollapseMinimalButtons(bool left, bool top)
    {
        _minimalDocked = true;
        _minimalDockedLeft = left;
        _minimalDockedTop = top;
        MinimalButtons.RenderTransform = null;
        FadeOut(MinimalButtons, 130);

        MinimalButtonsTabGlyph.Glyph = left ? "" : "";  // chevron points inward, toward the canvas
        MinimalButtonsTab.RenderTransform = null;
        PositionDockedTab();
        FadeIn(MinimalButtonsTab, pop: false);
    }

    private void PositionDockedTab()
    {
        MinimalButtonsTab.HorizontalAlignment = _minimalDockedLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        MinimalButtonsTab.VerticalAlignment = _minimalDockedTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        MinimalButtonsTab.Margin = new Thickness(0);
    }

    // Restores the full 3-button cluster near the corner the tab was docked in.
    private void ExpandMinimalButtons()
    {
        _minimalDocked = false;
        FadeOut(MinimalButtonsTab, 110);
        MinimalButtons.HorizontalAlignment = _minimalDockedLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        MinimalButtons.VerticalAlignment = _minimalDockedTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        MinimalButtons.Margin = new Thickness(
            _minimalDockedLeft ? 14 : 0, _minimalDockedTop ? 14 : 0,
            _minimalDockedLeft ? 0 : 14, _minimalDockedTop ? 0 : 14);
        MinimalButtons.RenderTransform = null;
        FadeIn(MinimalButtons);
    }

    private void MinimalButtonsTab_Tapped(object sender, TappedRoutedEventArgs e) => ExpandMinimalButtons();

    // Dragging the tab far enough away from its edge undocks it back to the full
    // cluster; a small nudge that doesn't clear the edge just snaps back into place.
    private void TryUndockFromDrag()
    {
        try
        {
            var t = MinimalButtonsTab.TransformToVisual(CanvasArea);
            var tl = t.TransformPoint(new Point(0, 0));
            double cx = tl.X + MinimalButtonsTab.ActualWidth / 2.0;
            double w = CanvasArea.ActualWidth;
            double distFromEdge = _minimalDockedLeft ? cx : w - cx;
            if (distFromEdge > 46) ExpandMinimalButtons();
            else MinimalButtonsTab.RenderTransform = null;
        }
        catch { }
    }

    private void FloatPen_Click(object sender, RoutedEventArgs e)
    {
        if (_minimalButtonsDragged) return;
        _floatPen = !_floatPen;
        ApplyPenRowVisibility();
    }

    private void FloatNotebook_Click(object sender, RoutedEventArgs e)
    {
        if (_minimalButtonsDragged) return;
        NotebookPanel.Visibility = NotebookPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) { LeaveFullscreen(); return; }
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        UpdateFullscreenIcon();
    }

    /// <summary>ONE way out of fullscreen, for all five routes into it: the
    /// caption button, F11, Esc, the top bar's own `[ ]` bracket (15.3) and the
    /// hover strip's middle mark. Switching presenters hands back a fresh
    /// OverlappedPresenter WITH the system caption, so restoring the borderless
    /// one is part of leaving - Esc used to skip that step and come back with a
    /// system title bar above Quill's own.</summary>
    private void LeaveFullscreen()
    {
        if (AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen) return;
        AppWindow.SetPresenter(AppWindowPresenterKind.Default);
        ReapplyBorderlessCaption();
        UpdateFullscreenIcon();
    }

    private void UpdateFullscreenIcon()
    {
        try
        {
            bool covers = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
                       || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            BtnFullscreenIcon.Glyph = covers ? "" : "";   // inward once it fills the screen
            ToolTipService.SetToolTip(BtnWinFull, covers ? "Restore down" : "Maximise");
        }
        catch { }
        ApplyFullscreenChrome();
    }

    /// <summary>CONCEPTS-REF 17.15. HOW MUCH OF THE TOP BAR'S RIGHT END IS KEPT
    /// CLEAR FOR THE HOVER STRIP — the horizontal answer that replaces §15.3 item
    /// c's vertical one.
    ///
    /// <para><b>What was wrong.</b> §15.3 item c kept the strip off the format
    /// bar's controls by pushing the whole bar DOWN by
    /// <c>StripHeight + FormatBarStripGap</c> = 34 + 12 = 46 DIP, and §16 raised
    /// the gap from 4 to 12 which widened it further. The user: "in full screen
    /// text mode text appears a long way down. There's a big margin there still."
    /// They are right, and the cost was being paid on the scarce axis: in text
    /// mode the page loses 46 DIP of height for a strip that is only ever 34 tall,
    /// only ever covers the RIGHT 138 DIP, and is not even on screen until the
    /// pointer asks for it.</para>
    ///
    /// <para><b>The fix, and why it still satisfies §15.3 item c.</b> The actual
    /// requirement is "no live control may sit under the strip". The strip is
    /// flush to the top-RIGHT, so that can be met by reserving width instead of
    /// height — and width is the axis a horizontally scrolling toolbar has to
    /// spare. So the vertical offset is gone entirely, and the topmost bar in
    /// fullscreen instead carries this much extra RIGHT padding. Nothing is lost:
    /// the bar scrolls, so every control is still reachable, and the page gets all
    /// 46 DIP back.</para>
    ///
    /// <para><b>This is NOT the hover-driven optimisation §15.3 item c refused.</b>
    /// That refusal was about moving controls WHILE the pointer reaches for them —
    /// "it would move a row of buttons under the pointer as the user reaches for
    /// them, which reads as broken however correct the geometry is". This
    /// reservation is a property of being fullscreen, exactly as the old offset
    /// was: it does not change when the strip reveals or retracts, and no control
    /// moves under the pointer. The ruling was fixed-versus-hover, and this stays
    /// on the fixed side of it.</para>
    ///
    /// <para><b>It tracks the strip rather than restating it.</b>
    /// <c>StripWidth</c> is <c>MarkPitch * MarkCount</c> and Build asserts the
    /// count, and <c>StripSlack</c> is included because the strip's own hit
    /// rectangle in <c>OverStrip</c> is that much wider than the strip — which is
    /// the slack §15.3 item c's arithmetic originally forgot and had to be
    /// corrected for.</para></summary>
    private static double StripReserve =>
        FullscreenChrome.Metrics.StripWidth + FullscreenChrome.Metrics.StripSlack;

    /// <summary>CONCEPTS-REF 16.8 / 17.20 - whether the TOOL SURFACE carries
    /// undo and redo, so the top bar does not have to.
    ///
    /// <para>The dial carries its own pair in the hub. The Bar palette does
    /// too - unless the user has switched on the LEGACY pen row, which has
    /// none of its own and says so in its own Settings tooltip. In that one
    /// combination the top bar is the only route to undo in the whole app.</para>
    ///
    /// <para>Hoisted from ApplyToolbarVisibility, which was already asking it
    /// to decide whether to SHOW the pair. ApplyFullscreenChrome has to ask
    /// the same question to decide whether it may HIDE the row carrying them,
    /// and two copies of that expression would have drifted.</para></summary>
    private static bool SurfaceCarriesUndo =>
        ToolSurfaceService.IsWheel || !ToolSurfaceService.LegacyBar;

    /// <summary>CONCEPTS-REF 23 / 17.15 - whether the FORMAT BAR is up. This is
    /// the other half of "is ChromeBars the topmost bar", and the half the
    /// reserve was missing.
    ///
    /// <para>Hoisted out of <see cref="UpdateFormatBarVisibility"/> for exactly
    /// the reason <see cref="SurfaceCarriesUndo"/> was hoisted out of
    /// ApplyToolbarVisibility: the question is now asked by the code that SHOWS
    /// the bar and by the code that decides which bar is under the strip, and
    /// two copies of the expression would have drifted.</para>
    ///
    /// <para><b>It asks the STATE, not the element.</b> Reading
    /// <c>FormatBar.Visibility</c> would have been wrong by a frame:
    /// <see cref="FadeOut"/> passes <c>collapseAtEnd: true</c>, so the bar stays
    /// Visible for the whole 120 ms of its fade. A reserve computed off the
    /// element would therefore keep the padding on the format bar - and off
    /// ChromeBars - for one animation after the bar had gone, which is the same
    /// "held for a strip it is no longer under" defect one layer along.</para></summary>
    private bool FormatBarUp =>
        !_uiHidden && (Surface.Tool == ToolType.Text || Surface.ActiveTextBox != null);

    /// <summary>CONCEPTS-REF 15.3 — the chrome changes SHAPE in fullscreen.
    ///
    /// <para>Windowed, <c>TopBar</c> IS the caption bar: the system one is
    /// removed (<see cref="ReapplyBorderlessCaption"/>) and that row's own three
    /// buttons are the minimise / maximise / close the user gets. 15.3 says that
    /// in fullscreen the title bar is GONE — so this folds it away, which lets
    /// the app's own top bar (which under the dial surface is ChromeBars, per
    /// section 5, not this row) rise to the screen's top edge where 15.3 draws
    /// it. The fullscreen glyph and PRO migrate into its right cluster, and the
    /// three window controls become the hover-revealed strip.</para>
    ///
    /// <para><b>The row is only folded away when ChromeBars is actually up.</b>
    /// With the radial surface switched off there are no floating clusters, this
    /// row is the only chrome there is, and hiding it would leave a bare canvas
    /// with no way back except the keyboard. Self-correcting rather than
    /// change-guarded, because it also runs on SizeChanged and after every
    /// surface switch, and several of those paths fade the bar the other way
    /// first.</para></summary>
    private void ApplyFullscreenChrome()
    {
        try
        {
            bool fs = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
            _chromeBars?.SetFullscreen(fs);
            _fsChrome?.SetActive(fs);
            // CONCEPTS-REF 16.8 / 17.20 - AND ONLY IF SOMETHING ELSE CARRIES UNDO.
            //
            // This was unconditional on the surface, and 16.8's stranding came
            // back through it: under Bar + the legacy pen row the top bar holds
            // the only undo and redo in the app, and folding it in fullscreen
            // took them away with it. Swept on screen at 2x across the whole
            // fullscreen top strip - notebook, Study, layers, precision,
            // artboard, the pen row entire, exit-fullscreen, the readouts,
            // sparkle, download, upload, gear, ? - and there was no undo
            // anywhere. Two clicks from the default.
            //
            // 17.20 named this hole as being about TOOLS, and the tools are the
            // half 17.17a already fixed by giving the legacy row tool cells.
            // What it actually strands is undo, which that section never names.
            //
            // THE COST, STATED RATHER THAN HIDDEN: in that one combination
            // fullscreen now keeps a bar it would otherwise hide. That is a real
            // price and it is paid only there - every other surface folds
            // exactly as before, because every other surface has its own pair.
            // The alternative, giving the strip or ChromeBars an undo pair of
            // their own, invents chrome no section asks for.
            // §76.2: AND NOT ONLY IN FULLSCREEN. A window has the same single row, with
            // its own buttons at the end of it, so the question is no longer which
            // presenter is up but whether the clusters are the bar (RowFolded).
            bool fold = RowFolded;
            ApplyTopRow(fs, fold);

            // 17.15 - CHROMEBARS IS THE BAR UNDER THE STRIP WHENEVER THE ROW IS
            // FOLDED, and it was the one bar getting no reservation. Measured in
            // a 1440x900 DIP viewport with no format bar up - i.e. every tool
            // except Text, the pen included - the strip occupies x 1302..1440,
            // y 0..33 and upload (1308), gear (1350) and help (1392) all sat
            // inside it, overlapped by 19 of their 34 DIP. With a format bar up
            // the problem vanishes because that bar takes the top row and pushes
            // this cluster down to y 57..90.5 - which is exactly why the failing
            // case is the one nobody looks at.
            //
            // Sideways, like every other 17.15 reservation: reserving HEIGHT is
            // what cost the page 46 DIP on the axis text needs most.
            //
            // 23 ROW 3, AND THE CONDITION IS "TOPMOST", NOT "FOLDED". This read
            // `fold` alone, and `fold` answers "is the caption row away" - which
            // coincides with "is this cluster topmost" only while no format bar
            // is up. With one up BOTH bars held the reserve, and only one of them
            // can be under the strip: the format bar takes the top row and pushes
            // this cluster down to y 57..90.5, where it then spent 144 DIP
            // holding itself clear of a strip it is not under. Measured on screen
            // before the change - the cluster's nine boxes were byte-identical
            // with and without a format bar, sparkle 1089.0..1104.5 through help
            // 1260.5..1269.0 DIP in both - and 23's own table calls that out as
            // the row to watch: "it has slid left as well, wasting 144 DIP".
            //
            // StripReserve's own doc has always said "Zero unless this cluster is
            // the topmost bar on screen". This is that sentence, implemented.
            _chromeBars?.SetStripReserve(fold && !FormatBarUp ? StripReserve : 0);

            // CONCEPTS-REF 17.15 - THE FORMAT BAR MOVES OUT FROM UNDER THE STRIP
            // SIDEWAYS, NOT DOWNWARD. See StripReserve for the whole argument;
            // the short version is that the requirement is "no live control under
            // the strip", the strip is flush top-RIGHT, and reserving width costs
            // a horizontally scrolling toolbar nothing while reserving height cost
            // the page 46 DIP on the axis text needs most.
            //
            // The vertical offset is therefore GONE. This is not the hover-driven
            // optimisation 15.3 item c refused: that refusal was about controls
            // moving WHILE the pointer reaches for them, and this reservation is a
            // property of being fullscreen exactly as the old offset was.
            //
            // WHICH bar gets the reservation is whichever one is topmost. Folded,
            // the caption row is away and the format bar is at the screen's top
            // edge; unfolded, the caption row is that bar and the format bar sits
            // safely below it. Only the topmost can be under the strip, and giving
            // both the padding would cost the unfolded case 144 DIP for nothing.
            //
            // 17.15 also asks whether the two bars need separate ROWS in
            // fullscreen at all. They do not, and the code already reflects it in
            // the case that matters: with ChromeBars up the caption row is folded
            // and there is exactly ONE bar - the 46 DIP that replaced the folded
            // row was the entire fault, not the row. With ChromeBars down the two
            // are not a caption row plus a toolbar but two genuine toolbars, and
            // that top bar is then the only chrome there is, so folding it would
            // leave a bare canvas with no way back except the keyboard.
            FormatBar.Margin = new Thickness(0);
            FormatBar.Padding = new Thickness(8, 4, 8 + (fold ? StripReserve : 0), 4);
            TopBar.Padding = new Thickness(6, 1, 6 + (fs && !fold ? StripReserve : 0), 1);

            if (fold)
            {
                if (TopBar.Visibility == Visibility.Visible) FadeOut(TopBar);
            }
            else if (!_uiHidden && TopBar.Visibility != Visibility.Visible)
                FadeIn(TopBar, pop: false, slideY: -14);
        }
        catch { }
    }

    private void FullscreenAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        Fullscreen_Click(this, new RoutedEventArgs());
        args.Handled = true;
    }

    // Esc: close the start screen / gallery if it's open; otherwise leave full
    // screen (unless a text box has focus — then let the control handle it).
    private void EscAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ShortcutsPanel.Visibility == Visibility.Visible)
        {
            FadeOut(ShortcutsPanel, 140);
            args.Handled = true;
            return;
        }
        if (GalleryPanel.Visibility == Visibility.Visible)
        {
            if (_galleryNb != null) { _galleryNb = null; BuildGallery(); }   // step back first
            else CloseGallery();
            args.Handled = true;
            return;
        }
        if (Surface.ActiveTextBox == null && AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            LeaveFullscreen();
            args.Handled = true;
            return;
        }
        args.Handled = false;
    }

    private void ShortcutsAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ToggleShortcutsPanel();
        args.Handled = true;
    }

    private void ToggleShortcutsPanel()
    {
        if (ShortcutsPanel.Visibility == Visibility.Visible) FadeOut(ShortcutsPanel, 140);
        else FadeIn(ShortcutsPanel, 200);
    }

    private void Shortcuts_Close(object sender, TappedRoutedEventArgs e) => FadeOut(ShortcutsPanel, 140);

    // =======================================================================
    // KEYBOARD PRESETS (C5)
    // The accelerators live here rather than in XAML so the preset is the only
    // source of truth for both the live bindings and the F1 sheet — the sheet
    // is generated from the accelerators that actually got installed, so it
    // cannot claim a key that no longer works. Per-command remapping is out of
    // scope; Ctrl+K reaches every command by name.
    // =======================================================================
    private sealed record KeyBind(string Id, VKey Key, VMod Mods);

    private const VMod Ctrl = VMod.Control;
    private const VMod CtrlShift = VMod.Control | VMod.Shift;

    // Esc, Delete and F1 are identical in every preset on purpose: they are the
    // escape hatches, and a preset that moved them could strand the user.
    private static readonly Dictionary<string, KeyBind[]> KeyPresets = new()
    {
        ["Quill"] = new[]
        {
            new KeyBind("Undo", VKey.Z, Ctrl),
            new KeyBind("Redo", VKey.Y, Ctrl),
            new KeyBind("Cut", VKey.X, Ctrl),
            new KeyBind("Copy", VKey.C, Ctrl),
            new KeyBind("Paste", VKey.V, Ctrl),
            new KeyBind("PastePlain", VKey.V, CtrlShift),
            new KeyBind("Duplicate", VKey.D, Ctrl),
            new KeyBind("Delete", VKey.Delete, VMod.None),
            new KeyBind("Search", VKey.F, Ctrl),
            new KeyBind("Palette", VKey.K, Ctrl),
            new KeyBind("Fullscreen", VKey.F11, VMod.None),
            new KeyBind("Shortcuts", VKey.F1, VMod.None),
            new KeyBind("Escape", VKey.Escape, VMod.None),
            new KeyBind("ToolPen", VKey.P, VMod.None),
            new KeyBind("ToolText", VKey.T, VMod.None),
            new KeyBind("ToolSelect", VKey.L, VMod.None),
            new KeyBind("ToolSpace", VKey.S, VMod.None),
            new KeyBind("Eyedrop", VKey.I, VMod.None),
        },
        ["OneNote"] = new[]
        {
            new KeyBind("Undo", VKey.Z, Ctrl),
            new KeyBind("Redo", VKey.Y, Ctrl),
            new KeyBind("Cut", VKey.X, Ctrl),
            new KeyBind("Copy", VKey.C, Ctrl),
            new KeyBind("Paste", VKey.V, Ctrl),
            new KeyBind("PastePlain", VKey.V, CtrlShift),
            new KeyBind("Duplicate", VKey.D, Ctrl),
            new KeyBind("Delete", VKey.Delete, VMod.None),
            new KeyBind("Search", VKey.E, Ctrl),          // OneNote searches with Ctrl+E
            new KeyBind("Palette", VKey.K, Ctrl),
            new KeyBind("Fullscreen", VKey.F11, VMod.None),
            new KeyBind("Shortcuts", VKey.F1, VMod.None),
            new KeyBind("Escape", VKey.Escape, VMod.None),
            // OneNote never steals bare letters — they belong to the text box.
            new KeyBind("ToolPen", VKey.P, CtrlShift),
            new KeyBind("ToolText", VKey.T, CtrlShift),
            new KeyBind("ToolSelect", VKey.L, CtrlShift),
            new KeyBind("Eyedrop", VKey.I, CtrlShift),
            new KeyBind("ToolSpace", VKey.S, CtrlShift),
        },
        ["Photoshop"] = new[]
        {
            new KeyBind("Undo", VKey.Z, Ctrl),
            new KeyBind("Redo", VKey.Z, CtrlShift),       // Photoshop steps forward with Ctrl+Shift+Z
            new KeyBind("Cut", VKey.X, Ctrl),
            new KeyBind("Copy", VKey.C, Ctrl),
            new KeyBind("Paste", VKey.V, Ctrl),
            new KeyBind("PastePlain", VKey.V, CtrlShift),
            new KeyBind("Duplicate", VKey.J, Ctrl),       // "duplicate layer"
            new KeyBind("Delete", VKey.Delete, VMod.None),
            new KeyBind("Search", VKey.F, Ctrl),
            new KeyBind("Palette", VKey.K, Ctrl),
            new KeyBind("Fullscreen", VKey.F, VMod.None),
            new KeyBind("Shortcuts", VKey.F1, VMod.None),
            new KeyBind("Escape", VKey.Escape, VMod.None),
            new KeyBind("ToolPen", VKey.B, VMod.None),    // brush
            new KeyBind("ToolText", VKey.T, VMod.None),
            new KeyBind("ToolSelect", VKey.L, VMod.None), // lasso
            new KeyBind("ToolSpace", VKey.H, VMod.None),  // hand
            new KeyBind("Eyedrop", VKey.I, VMod.None),
        },
    };

    // id -> resource key; the visible label comes from Loc so the picker and the
    // F1 sheet both follow the chosen language.
    private static readonly (string Id, string LocKey)[] KeyPresetOptions =
    {
        ("Quill", "KeyPreset.Quill"),
        ("OneNote", "KeyPreset.OneNote"),
        ("Photoshop", "KeyPreset.Photoshop"),
    };

    // Label + handler per command id, in the order the F1 sheet lists them.
    private (string Id, string Label, TypedEventHandler<KeyboardAccelerator, KeyboardAcceleratorInvokedEventArgs> Run)[] KeyCommands => new (string, string, TypedEventHandler<KeyboardAccelerator, KeyboardAcceleratorInvokedEventArgs>)[]
    {
        ("Fullscreen", "Full screen", FullscreenAccel_Invoked),
        ("Escape", "Close picker / leave full screen", EscAccel_Invoked),
        ("Shortcuts", "This sheet", ShortcutsAccel_Invoked),
        ("Search", "Search all notes", SearchAccel_Invoked),
        ("Palette", "Command palette", PaletteAccel_Invoked),
        ("Undo", "Undo", UndoAccel_Invoked),
        ("Redo", "Redo", RedoAccel_Invoked),
        ("Copy", "Copy (ink, images and text)", CopyAccel_Invoked),
        ("Cut", "Cut", CutAccel_Invoked),
        ("Paste", "Paste", PasteAccel_Invoked),
        ("PastePlain", "Paste as plain text", PastePlainTextAccel_Invoked),
        ("Duplicate", "Duplicate the selection", DuplicateAccel_Invoked),
        ("Delete", "Remove the selection", DeleteAccel_Invoked),
        ("ToolPen", "Pen tool", ToolPenAccel_Invoked),
        ("ToolText", "Text tool", ToolTextAccel_Invoked),
        ("ToolSelect", "Lasso tool", ToolSelectAccel_Invoked),
        ("ToolSpace", "Insert-space tool", ToolSpaceAccel_Invoked),
        ("Eyedrop", "Pick the colour under the pointer", EyedropAccel_Invoked),
    };

    // Eyedropper (U2): samples the authored colour under the last pointer
    // position on the canvas and makes it the active pen's colour. Logical
    // sampling lives in InkSurface.SampleColorAt.
    private Windows.Foundation.Point _lastCanvasPt;

    // =======================================================================
    // System colour picker (colour-system): the ColorWheel + ColorPickerService
    // are the one picker for the whole app. This block is the entire MainWindow
    // footprint — the host wiring, the MRU push, and one opener that call sites
    // route through. See ColorWheel.cs / ColorPickerService.cs for the rest.
    // =======================================================================
    private void ConfigureColorPicker()
    {
        ColorPickerService.Configure(new ColorPickerService.HostConfig
        {
            Overlay = RootGrid,
            GetRecents = () => _library.RecentColors.Select(ColorUtil.Parse).ToList(),
            PushRecent = PushRecentColor,
            // the picker floats over the whole window; map its point down into
            // the canvas before the logical eyedropper hit-tests it
            Sample = p =>
            {
                var cp = RootGrid.TransformToVisual(Surface).TransformPoint(p);
                return Surface.SampleColorAt(new System.Numerics.Vector2((float)cp.X, (float)cp.Y));
            },
            GetMode = () => (ColorWheelMode)Math.Clamp(_library.ColorPickerMode, 0, 2),
            SetMode = m => { _library.ColorPickerMode = (int)m; ScheduleSave(); },
            // 11.3 item 25: the wheel's star reaches the Colors tab.
            OpenPalettes = () => EnsureBrushesWindow()?.ShowColors()
        });
    }

    // The single MRU updater. Newest first, deduped, capped at 16 — the same
    // rule the inline pen swatches used, now shared so every entry point feeds
    // one list.
    private void PushRecentColor(Color c)
    {
        var hex = ColorUtil.ToHex(c);
        _library.RecentColors.Remove(hex);
        _library.RecentColors.Insert(0, hex);
        if (_library.RecentColors.Count > 16) _library.RecentColors.RemoveAt(16);
        ScheduleSave();
    }

    // Opens the system picker centred on a control (its middle, in root coords)
    // or on an explicit root point. onPicked fires live on every change.
    // Two members rather than one optional parameter: this is passed around as a
    // method GROUP (Action<FrameworkElement, Color, Action<Color>>), and a method
    // with an optional trailing parameter does not convert to that delegate.
    private void OpenColorPicker(FrameworkElement anchor, Color current, Action<Color> onPicked)
        => OpenColorPicker(anchor, current, onPicked, null);

    private void OpenColorPicker(FrameworkElement anchor, Color current, Action<Color> onPicked,
                                 Action? onClosed)
    {
        // 10.4 item 13: "page custom colour centres the wheel on the pen colour
        // icon - the same centre point as 10.2 item 8." Every caller of this
        // helper is a colour a page carries (background, grid, accent, a table
        // cell), and all of them used to open the ring centred in the VIEWPORT
        // while the dial's own colour dot opened it centred on the dial. Two
        // different mount points for one control is the whole complaint; there
        // is now exactly one, and it is the dial's, whenever the dial is up.
        if (_toolWheel is { } dial && dial.Bounds.Width > 0)
        {
            ColorPickerService.Open(dial.DotRootPoint(), current, onPicked, onClosed,
                                    centreOnPoint: true, hubClearance: dial.Bounds.Width / 2);
            return;
        }
        var tl = anchor.TransformToVisual(RootGrid).TransformPoint(new Point(0, 0));
        var pt = new Point(tl.X + anchor.ActualWidth / 2, tl.Y + anchor.ActualHeight / 2);
        // With the dial down the pen row's colour button IS the app's colour
        // control (V3 K.9), so the ring centres on that instead - the same rule,
        // applied to whichever surface is actually on screen.
        bool onRow = ReferenceEquals(anchor, PenRowColourBtn);
        ColorPickerService.Open(pt, current, onPicked, onClosed,
                                centreOnPoint: onRow,
                                hubClearance: onRow ? Math.Max(anchor.ActualWidth, anchor.ActualHeight) / 2 : 0);
    }

    private void EyedropAccel_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AnyTextInputFocused) { args.Handled = false; return; }
        args.Handled = true;
        var c = Surface.SampleColorAt(new System.Numerics.Vector2((float)_lastCanvasPt.X, (float)_lastCanvasPt.Y));
        if (c == null) return;
        var preset = ActivePreset();
        if (preset != null)
        {
            preset.Color = ColorUtil.ToHex(c.Value);
            SyncPenStrip();
            ScheduleSave();
        }
        Surface.PenColor = c.Value;
        PushRecentColor(c.Value);
        ShowStatus($"Picked {ColorUtil.ToHex(c.Value)}");
    }

    private void ToolPenAccel_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) => ToolAccel("Pen", a);
    private void ToolTextAccel_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) => ToolAccel("Text", a);
    private void ToolSelectAccel_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) => ToolAccel("Select", a);
    private void ToolSpaceAccel_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) => ToolAccel("FreeSpace", a);

    private void ToolAccel(string tag, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Presets that bind bare letters must still let those letters be typed.
        if (AnyTextInputFocused) { args.Handled = false; return; }
        SelectTool(tag);
        args.Handled = true;
    }

    // Combos Windows owns outright: binding one produces an accelerator that
    // never fires, which is exactly the silent breakage this step must avoid.
    private static bool IsReservedCombo(VKey k, VMod m)
    {
        if (m.HasFlag(VMod.Windows)) return true;
        if (m.HasFlag(VMod.Menu) && (k == VKey.F4 || k == VKey.Tab || k == VKey.Escape)) return true;
        if (m.HasFlag(Ctrl) && k == VKey.Escape) return true;
        return false;
    }

    private static string ComboText(VKey k, VMod m)
    {
        var sb = new System.Text.StringBuilder();
        if (m.HasFlag(Ctrl)) sb.Append("Ctrl+");
        if (m.HasFlag(VMod.Menu)) sb.Append("Alt+");
        if (m.HasFlag(VMod.Shift)) sb.Append("Shift+");
        if (m.HasFlag(VMod.Windows)) sb.Append("Win+");
        sb.Append(k switch
        {
            VKey.Escape => "Esc",
            VKey.Delete => "Del",
            _ => k.ToString()
        });
        return sb.ToString();
    }

    private static string KeyPresetId(string? s) =>
        s != null && KeyPresets.ContainsKey(s) ? s : "Quill";

    private static string KeyPresetLabel(string id) =>
        Loc.T(KeyPresetOptions.FirstOrDefault(o => o.Id == id).LocKey ?? "KeyPreset.Quill");

    // Rebuilds the live accelerators and the F1 sheet from the saved preset.
    // Safe to call at any time — switching presets is just another call.
    private void ApplyKeyPreset()
    {
        string id = KeyPresetId(_library.KeyPreset);
        _library.KeyPreset = id;

        RootGrid.KeyboardAccelerators.Clear();
        var rows = new List<(string Combo, string Label)>();
        // Settings > Interaction > Keyboard & Mouse can switch the whole layout
        // off (CONCEPTS-REF 3.3). Off installs no accelerator at all; the F1
        // sheet still builds and says why it is empty.
        if (!_library.KeyboardShortcuts)
        {
            BuildShortcutsSheet(id, rows,
                new List<string> { "Keyboard shortcuts are switched off in Settings > Interaction." });
            return;
        }
        var dropped = new List<string>();
        var taken = new Dictionary<(VKey, VMod), string>();

        var commands = KeyCommands;
        foreach (var b in EffectiveBinds(id))
        {
            var cmd = commands.FirstOrDefault(c => c.Id == b.Id);
            if (cmd.Run == null) continue;
            string combo = ComboText(b.Key, b.Mods);

            if (IsReservedCombo(b.Key, b.Mods))
            {
                dropped.Add($"{cmd.Label} — {combo} belongs to Windows, so it is unbound");
                continue;
            }
            // First entry wins; the later one loses and says so on the F1 sheet
            // rather than installing a second accelerator that never runs.
            if (taken.TryGetValue((b.Key, b.Mods), out string? owner))
            {
                dropped.Add($"{cmd.Label} — {combo} already runs {owner}, so it is unbound");
                continue;
            }

            taken[(b.Key, b.Mods)] = cmd.Label;
            var acc = new KeyboardAccelerator { Key = b.Key, Modifiers = b.Mods };
            acc.Invoked += cmd.Run;
            RootGrid.KeyboardAccelerators.Add(acc);
            rows.Add((combo, cmd.Label));
        }

        BuildShortcutsSheet(id, rows, dropped);
    }

    // Preset binds with the user's per-command overrides layered on (U4).
    // Overrides come FIRST so a user rebind wins any combo tie against a preset
    // entry - the losing preset bind lands on the F1 sheet's unbound list.
    private List<KeyBind> EffectiveBinds(string presetId)
    {
        var eff = new List<KeyBind>();
        var overridden = new HashSet<string>();
        foreach (var ov in _library.KeyOverrides)
        {
            overridden.Add(ov.CommandId);
            if (ov.Disabled) continue;
            if (Enum.TryParse<VKey>(ov.Key, out var k))
                eff.Add(new KeyBind(ov.CommandId, k, ParseMods(ov.Mods)));
        }
        foreach (var b in KeyPresets[presetId])
            if (!overridden.Contains(b.Id)) eff.Add(b);
        return eff;
    }

    private static VMod ParseMods(string mods)
    {
        var m = VMod.None;
        foreach (var part in mods.Split('+', StringSplitOptions.RemoveEmptyEntries))
            if (Enum.TryParse<VMod>(part, out var one)) m |= one;
        return m;
    }

    private static string ModsToString(VMod m)
    {
        var parts = new List<string>();
        if (m.HasFlag(Ctrl)) parts.Add("Control");
        if (m.HasFlag(VMod.Menu)) parts.Add("Menu");
        if (m.HasFlag(VMod.Shift)) parts.Add("Shift");
        return string.Join("+", parts);
    }

    private void BuildShortcutsSheet(string id, List<(string Combo, string Label)> rows, List<string> dropped)
    {
        ShortcutsPresetLine.Text = $"{KeyPresetLabel(id)} layout — change it in Settings";
        ShortcutsKeyRows.Children.Clear();

        // Foreground is deliberately left unset: these rows are rebuilt only on a
        // preset change, so a captured brush would survive a theme flip stale.
        foreach (var (combo, label) in rows)
        {
            var tb = new TextBlock { FontSize = 13 };
            tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = combo, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "   " + label });
            ShortcutsKeyRows.Children.Add(tb);
        }
        foreach (var d in dropped)
            ShortcutsKeyRows.Children.Add(new TextBlock
            {
                Text = "! " + d,
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap
            });
    }

    // Search entry point on the gallery (#19-batch2) — reuses the one search flyout.
    private void GallerySearch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SearchBtn.Flyout?.ShowAt(GallerySearchBtn);
            SearchBox.Focus(FocusState.Programmatic);
        }
        catch { }
    }

    // Save button on the notebook gallery (#21-batch2): export the whole notebook,
    // one section, or one page — built as a menu from the browsed notebook.
    private void GallerySave_Click(object sender, RoutedEventArgs e)
    {
        var nb = _galleryNb;
        if (nb == null) return;
        var menu = new MenuFlyout();

        var whole = new MenuFlyoutItem { Text = $"Whole notebook “{nb.Name}” (PDF)" };
        whole.Click += async (_, _) => await ExportFromGalleryAsync(nb, null, null);
        menu.Items.Add(whole);
        menu.Items.Add(new MenuFlyoutSeparator());

        foreach (var sec in nb.Sections)
        {
            var s = sec;
            var sub = new MenuFlyoutSubItem { Text = $"Section “{s.Name}”" };
            var secPdf = new MenuFlyoutItem { Text = "Whole section (PDF)" };
            secPdf.Click += async (_, _) => await ExportFromGalleryAsync(nb, s, null);
            sub.Items.Add(secPdf);
            if (s.Pages.Count > 0) sub.Items.Add(new MenuFlyoutSeparator());
            foreach (var pg in s.Pages)
            {
                var p = pg;
                var pageItem = new MenuFlyoutItem { Text = $"Page “{p.Name}” (PDF)" };
                pageItem.Click += async (_, _) => await ExportFromGalleryAsync(nb, s, p);
                sub.Items.Add(pageItem);
            }
            menu.Items.Add(sub);
        }
        menu.ShowAt(GallerySaveBtn);
    }

    // Navigates to the chosen scope, then drives the existing export pipeline.
    private async Task ExportFromGalleryAsync(Notebook nb, Section? sec, NotePage? page)
    {
        var targetSec = sec ?? nb.Sections.FirstOrDefault();
        var targetPage = page ?? targetSec?.Pages.FirstOrDefault();
        if (targetSec == null || targetPage == null) { ShowStatus("Nothing to export — this notebook has no pages."); return; }
        if (await SwitchToPageUserAsync(nb, targetSec, targetPage) == LeavePageResult.Stay) return;
        if (page != null) ExportVectorPdf_Click(GallerySaveBtn, new RoutedEventArgs());
        else if (sec != null) ExportSectionVectorPdf_Click(GallerySaveBtn, new RoutedEventArgs());
        else ExportNotebookVectorPdf_Click(GallerySaveBtn, new RoutedEventArgs());
    }

    private void SearchAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        try
        {
            if (_uiHidden || SearchBtn.Flyout == null) { args.Handled = false; return; }
            // the search button lives in the notebook panel now (#19-batch2);
            // anchor the flyout to whichever search entry point is on screen.
            FrameworkElement anchor =
                GalleryPanel.Visibility == Visibility.Visible ? GallerySearchBtn :
                NotebookPanel.Visibility == Visibility.Visible ? SearchBtn : SearchAnchor();
            SearchBtn.Flyout.ShowAt(anchor);
            SearchBox.Focus(FocusState.Programmatic);
            args.Handled = true;
        }
        catch { args.Handled = false; }
    }

    // =======================================================================
    // Text formatting
    // =======================================================================
    private void UpdateFormatBarVisibility()
    {
        bool show = FormatBarUp;
        if (show) FadeIn(FormatBar, 150, pop: false, slideY: -14); else FadeOut(FormatBar, 120);
        // 23 row 3: WHICH BAR IS TOPMOST HAS JUST CHANGED, so the strip reserve
        // has to be recomputed. ApplyFullscreenChrome is self-correcting and
        // idempotent, and it was already reached on a surface switch, a resize
        // and a presenter change - but never on the format bar coming or going,
        // which is precisely the transition that moves ChromeBars between the
        // top row and the row below it. Without this the reserve would be
        // correct only until the user picked Text, and then stale until
        // something else happened to call it.
        ApplyFullscreenChrome();
    }

    private ITextSelection? Sel()
    {
        var box = Surface.ActiveTextBox;
        if (box == null)
        {
            ShowStatus("Pick the Text tool and tap a text box first.");
            return null;
        }
        return box.Document.Selection;
    }

    private void FormatBold_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s != null) { s.CharacterFormat.Bold = FormatEffect.Toggle; ScheduleSave(); }
    }

    private void FormatItalic_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s != null) { s.CharacterFormat.Italic = FormatEffect.Toggle; ScheduleSave(); }
    }

    private void FormatUnderline_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s == null) return;
        s.CharacterFormat.Underline = s.CharacterFormat.Underline == UnderlineType.Single
            ? UnderlineType.None
            : UnderlineType.Single;
        ScheduleSave();
    }

    private void FormatStrike_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s != null) { s.CharacterFormat.Strikethrough = FormatEffect.Toggle; ScheduleSave(); }
    }

    private void FormatSuper_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s != null) { s.CharacterFormat.Superscript = FormatEffect.Toggle; ScheduleSave(); }
    }

    private void FormatSub_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s != null) { s.CharacterFormat.Subscript = FormatEffect.Toggle; ScheduleSave(); }
    }

    /// <summary>True only while <see cref="TextColorFlyout_Opening"/> is pushing
    /// the subject's own colour into the picker, so that sync cannot be mistaken
    /// for the user choosing a colour. It is cleared through the dispatcher
    /// rather than in a finally, because a ColorPicker may raise ColorChanged
    /// from its own spectrum update rather than from inside the property set —
    /// and releasing a box's whole-box colour because the picker was merely
    /// OPENED would be exactly the silent data change 25.3 is trying to
    /// avoid.</summary>
    private bool _syncingTextColour;

    /// <summary>16.3's rule, applied to the one colour control 25 left out of it:
    /// <b>a control that sets something has to show what it will set.</b>
    ///
    /// <para>25.5 states that rule for the three colour dots and makes each of
    /// them report <c>Surface.TextColourNow</c>. This picker never reported
    /// anything. It opened at WinUI's own default — <c>#FFFFFF</c>, a white
    /// swatch and a white spectrum reticle over a box whose words are crimson —
    /// and on every later open it showed the last colour <i>it</i> had been
    /// given, which is the colour of some other box entirely. Wave 3 item 3.1
    /// was reported as "opening it turns the whole box white"; the box does not
    /// move (measured, run 19), but a picker that says <c>#FFFFFF</c> about
    /// crimson words is the thing that has to change either way.</para>
    ///
    /// <para>The subject is the SELECTION's own foreground, because that is
    /// precisely what <see cref="TextColorPicker_ColorChanged"/> writes — asking
    /// the same object the setter will write keeps the report and the action
    /// from being two different questions. A transparent answer means RichEdit
    /// has no single colour for the range (a mixed selection), and the picker is
    /// then left alone rather than shown a colour no word in it has.</para></summary>
    private void TextColorFlyout_Opening(object? sender, object e)
    {
        var box = Surface.ActiveTextBox;
        if (box == null) return;
        Windows.UI.Color subject;
        try { subject = box.Document.Selection.CharacterFormat.ForegroundColor; }
        catch { return; }
        if (subject.A == 0) return;              // mixed / undefined — say nothing
        _syncingTextColour = true;
        try { TextColorPicker.Color = subject; } catch { }
        DispatcherQueue.TryEnqueue(() => _syncingTextColour = false);
    }

    private void TextColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_syncingTextColour) return;          // the flyout reporting, not the user choosing
        var s = Surface.ActiveTextBox?.Document.Selection;
        if (s == null) return;
        // 25.3: THE LAST CONTROL YOU USED WINS. This picker colours a RUN inside
        // the RTF; 25's colour is a property of the whole box and is stamped over
        // the document every time the box is built. Left alone the two fight in
        // silence - this run would look right until the next rebuild and then go
        // back - so reaching for this one releases the box's whole-box colour.
        // What that costs is stated in 25.3 and is not new: a run's colour has
        // never reached the canvas raster or either exporter.
        Surface.ClearActiveTextColour();
        s.CharacterFormat.ForegroundColor = args.NewColor;
        ScheduleSave();
    }

    private void HighlightPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        var s = Surface.ActiveTextBox?.Document.Selection;
        if (s != null) { s.CharacterFormat.BackgroundColor = args.NewColor; ScheduleSave(); }
    }

    private void ClearHighlight_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s != null) { s.CharacterFormat.BackgroundColor = Colors.Transparent; ScheduleSave(); }
    }

    private void FormatBullets_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s == null) return;
        var pf = s.ParagraphFormat;
        pf.ListType = pf.ListType == MarkerType.Bullet ? MarkerType.None : MarkerType.Bullet;
        ScheduleSave();
    }

    private void FormatIndent_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s == null) return;
        try
        {
            var pf = s.ParagraphFormat;
            pf.SetIndents(pf.FirstLineIndent, pf.LeftIndent + 24, pf.RightIndent);
            ScheduleSave();
        }
        catch { }
    }

    private void FormatOutdent_Click(object sender, RoutedEventArgs e)
    {
        var s = Sel();
        if (s == null) return;
        try
        {
            var pf = s.ParagraphFormat;
            pf.SetIndents(pf.FirstLineIndent, Math.Max(0, pf.LeftIndent - 24), pf.RightIndent);
            ScheduleSave();
        }
        catch { }
    }

    // Checklist: cycle the current paragraph through none -> ☐ -> ☑ -> none (#22).
    private void FormatChecklist_Click(object sender, RoutedEventArgs e)
    {
        var box = Surface.ActiveTextBox;
        if (box == null) { ShowStatus("Tap a text box first, then add a checklist."); return; }
        try
        {
            var sel = box.Document.Selection;
            var para = box.Document.GetRange(sel.StartPosition, sel.EndPosition);
            para.Expand(TextRangeUnit.Paragraph);
            para.GetText(TextGetOptions.None, out string txt);
            string body = txt.TrimEnd('\r');
            string tail = txt.Substring(body.Length);
            string next;
            if (body.StartsWith("☐ ")) next = "☑ " + body.Substring(2);
            else if (body.StartsWith("☑ ")) next = body.Substring(2);
            else next = "☐ " + body;
            para.SetText(TextSetOptions.None, next + tail);
            ScheduleSave();
        }
        catch { ShowProblem("Couldn't update the checklist here."); }
        box.Focus(FocusState.Programmatic);
    }

    // Add a hyperlink to the selected text (#24).
    private async void FormatLink_Click(object sender, RoutedEventArgs e)
    {
        var box = Surface.ActiveTextBox;
        if (box == null) { ShowStatus("Select some text in a text box first."); return; }
        var sel = box.Document.Selection;
        if (sel.StartPosition == sel.EndPosition)
        {
            ShowStatus("Select the text you want to turn into a link first.");
            return;
        }
        var url = await PromptAsync("Add link", "https://");
        if (url == null) return;
        if (!url.Contains("://")) url = "https://" + url;
        try { sel.Link = "\"" + url + "\""; }
        catch { ShowProblem("Couldn't add that link."); return; }
        ScheduleSave();
        box.Focus(FocusState.Programmatic);
        ShowStatus("Link added. Ctrl+click it to open.");
    }

    private void RotateText_Click(object sender, RoutedEventArgs e) => Surface.RotateActiveText(15);

    private void AlignLeft_Click(object sender, RoutedEventArgs e) => SetAlignment(ParagraphAlignment.Left);
    private void AlignCenter_Click(object sender, RoutedEventArgs e) => SetAlignment(ParagraphAlignment.Center);
    private void AlignRight_Click(object sender, RoutedEventArgs e) => SetAlignment(ParagraphAlignment.Right);
    private void AlignJustify_Click(object sender, RoutedEventArgs e) => SetAlignment(ParagraphAlignment.Justify);

    private void SetAlignment(ParagraphAlignment alignment)
    {
        var s = Sel();
        if (s != null) { s.ParagraphFormat.Alignment = alignment; ScheduleSave(); }
    }

    private void FontCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (FontCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string font) return;
        Surface.PendingFontFamily = font; // also becomes the default for new boxes this session
        var s = Surface.ActiveTextBox?.Document.Selection;
        if (s != null)
        {
            s.CharacterFormat.Name = font;
            ScheduleSave();
            Surface.ActiveTextBox?.Focus(FocusState.Programmatic);
        }
    }

    private static float? ParseSize(string? s) =>
        float.TryParse(s, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 1 && v <= 400
            ? v : (float?)null;

    private void SizeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSize) return; // ignore programmatic sync (prevents cross-box bleed)
        if (SizeCombo.SelectedItem is string s && ParseSize(s) is float v) ApplyFontSize(v);
    }

    // Typed-in size (e.g. "37" + Enter) — makes the size fully typeable (#1).
    private void SizeCombo_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        if (ParseSize(args.Text) is float v)
        {
            ApplyFontSize(v);
            args.Handled = true;
        }
    }

    // Applies a size to the active text box's selection if there is one, and
    // always records it as the session default for new boxes / new typing (#2, #8).
    private void ApplyFontSize(float size)
    {
        Surface.PendingFontSize = size;
        var box = Surface.ActiveTextBox;
        if (box != null)
        {
            try { box.Document.Selection.CharacterFormat.Size = size; ScheduleSave(); } catch { }
            box.Focus(FocusState.Programmatic);
        }
    }

    // Reflect the focused box's actual size in the combo so a later change is
    // intentional and never carries a stale value onto another box (#14).
    private void SyncSizeComboFromSelection(RichEditBox? box)
    {
        if (box == null) return;
        try
        {
            float sz = box.Document.Selection.CharacterFormat.Size;
            if (sz > 0)
            {
                _syncingSize = true;
                SizeCombo.Text = sz % 1 == 0 ? ((int)sz).ToString() : sz.ToString("0.#");
            }
        }
        catch { }
        finally { _syncingSize = false; }
    }

    private void Symbol_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not string symbol) return;
        var box = Surface.ActiveTextBox;
        if (box == null)
        {
            ShowStatus("Pick the Text tool, tap a text box, then insert symbols.");
            return;
        }
        box.Document.Selection.TypeText(symbol);
        box.Focus(FocusState.Programmatic);
    }

    // =======================================================================
    // Text styles (brand typography)
    // =======================================================================
    private record StyleDef(string Font, float Size, int Weight, bool Italic, Color? Color);

    // Shared definitions used both to render the dropdown (each name shown in its
    // own style, #26) and to apply the style to selected text.
    private static readonly (string Name, StyleDef Def)[] StyleDefs =
    {
        ("Normal",     new StyleDef("Lora", 12, 400, false, null)),
        ("Heading 1",  new StyleDef("Poppins", 22, 700, false, null)),
        ("Heading 2",  new StyleDef("Poppins", 18, 700, false, null)),
        ("Heading 3",  new StyleDef("Poppins", 16, 600, false, null)),
        ("Heading 4",  new StyleDef("Poppins", 14, 600, true, null)),
        ("Heading 5",  new StyleDef("Poppins", 13, 600, false, null)),
        ("Heading 6",  new StyleDef("Poppins", 12, 600, false, Color.FromArgb(255, 138, 136, 127))),
        ("Page Title", new StyleDef("Poppins", 28, 700, false, null)),
        ("Citation",   new StyleDef("Lora", 10.5f, 400, true, Color.FromArgb(255, 138, 136, 127))),
        ("Quote",      new StyleDef("Lora", 13, 400, true, Color.FromArgb(255, 106, 104, 98))),
        ("Code",       new StyleDef("Consolas", 11.5f, 400, false, null)),
    };

    private void BuildStyleItems()
    {
        StyleCombo.Items.Clear();
        foreach (var (name, d) in StyleDefs)
        {
            float display = Math.Clamp(d.Size, 11f, 19f); // keep the list compact
            var tb = new TextBlock
            {
                Text = name,
                FontFamily = new FontFamily(d.Font),
                FontSize = display,
                FontWeight = new Windows.UI.Text.FontWeight { Weight = (ushort)d.Weight },
                FontStyle = d.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal
            };
            if (d.Color is Color c) tb.Foreground = new SolidColorBrush(c);
            StyleCombo.Items.Add(new ComboBoxItem { Content = tb, Tag = name, MinHeight = 0 });
        }
    }

    private void BuildFontItems()
    {
        FontCombo.Items.Clear();
        foreach (var f in Fonts)
        {
            FontCombo.Items.Add(new ComboBoxItem
            {
                Content = new TextBlock { Text = f, FontFamily = new FontFamily(f) },
                Tag = f,
                MinHeight = 0
            });
        }
    }

    private void StyleCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (StyleCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string style) return;
        var def = StyleDefs.FirstOrDefault(x => x.Name == style).Def;
        if (def == null) return;
        var s = Surface.ActiveTextBox?.Document.Selection;
        if (s == null) return;
        var cf = s.CharacterFormat;
        cf.Name = def.Font;
        cf.Size = def.Size;
        cf.Weight = def.Weight;
        cf.Italic = def.Italic ? FormatEffect.On : FormatEffect.Off;
        if (def.Color is Color c) cf.ForegroundColor = c;
        ScheduleSave();
        Surface.ActiveTextBox?.Focus(FocusState.Programmatic);
    }

    private void StyleChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string style)
        {
            var def = StyleDefs.FirstOrDefault(x => x.Name == style).Def;
            if (def == null) return;
            var s = Surface.ActiveTextBox?.Document.Selection;
            if (s == null) return;
            var cf = s.CharacterFormat;
            cf.Name = def.Font;
            cf.Size = def.Size;
            cf.Weight = def.Weight;
            cf.Italic = def.Italic ? FormatEffect.On : FormatEffect.Off;
            if (def.Color is Color c) cf.ForegroundColor = c;
            ScheduleSave();
            Surface.ActiveTextBox?.Focus(FocusState.Programmatic);
        }
    }

    // =======================================================================
    // Canvas context menu (right-click / pen barrel-tap / touch long-press)
    // =======================================================================
    // =======================================================================
    // Phase 2: tables, typed equations, multi-page & vector PDF, touch mode
    // =======================================================================
    private async void InsertTable_Click(object sender, RoutedEventArgs e)
    {
        await InsertTableAsync();
    }

    private async Task InsertTableAsync()
    {
        // §58.11 R1: refuse before the dialog, not after the user has filled it.
        if (!Surface.CanCreateOnActiveLayer()) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, TryFlushSurfaceTexts("insert table", stopOnFail: true))) return;
        var rows = new NumberBox { Header = "Rows", Value = 3, Minimum = 1, Maximum = 20, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var cols = new NumberBox { Header = "Columns", Value = 3, Minimum = 1, Maximum = 12, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var panel = new StackPanel { Spacing = 10, Width = 260 };
        panel.Children.Add(rows);
        panel.Children.Add(cols);
        panel.Children.Add(new TextBlock
        {
            Text = "Cells are text boxes — click one with the Text tool to type. Lines can be moved with the Move mouse mode.",
            FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap
        });
        var dlg = new ContentDialog
        {
            Title = "Insert table",
            Content = panel,
            PrimaryButtonText = "Insert",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        int r = double.IsNaN(rows.Value) ? 3 : (int)rows.Value;
        int c = double.IsNaN(cols.Value) ? 3 : (int)cols.Value;
        // cells sized from the default text size, like a fresh Word table (#49)
        double fs = _library.DefaultFontSize;
        // §58.11 R1: a refused table has put its message up; leave the tool.
        if (!Surface.InsertTable(r, c, Math.Max(120, fs * 11), TableOps.NewRowHeight(fs))) return;
        SelectTool("Text");   // writing-first: tap any cell and type straight away
        ShowStatus("Table inserted — tap a cell to type. Use the + buttons or right-click for rows and columns; drag a grid line to resize.");
    }

    private const string EquationHtml = """
<!DOCTYPE html><html><head><meta charset="utf-8">
<script defer src="https://cdn.jsdelivr.net/npm/mathlive"></script>
<style>
 body{background:#ffffff;margin:12px;font-family:sans-serif}
 math-field{font-size:26px;display:block;border:1px solid #bbb;border-radius:6px;padding:8px;min-height:44px}
 #out{margin-top:18px;display:inline-block;padding:10px;background:#ffffff}
 #hint{color:#777;font-size:12px;margin-top:6px}
</style></head><body>
<math-field id="mf">x=\frac{-b\pm\sqrt{b^2-4ac}}{2a}</math-field>
<div id="hint">Type maths above (LaTeX shortcuts work: \frac, \sqrt, ^, _ ...). The preview below is what gets inserted.</div>
<div id="out"></div>
<script>
const mf=document.getElementById('mf'),out=document.getElementById('out');
function render(){out.innerHTML='';const m=document.createElement('math-field');m.setAttribute('read-only','');m.style.border='none';m.style.fontSize='34px';m.value=mf.value;out.appendChild(m);}
window.addEventListener('load',()=>{mf.addEventListener('input',render);setTimeout(render,400);});
function getFormulaRect(){const r=out.getBoundingClientRect();return JSON.stringify({x:r.x,y:r.y,w:r.width,h:r.height,s:window.devicePixelRatio||1});}
</script></body></html>
""";

    private async void InsertEquation_Click(object sender, RoutedEventArgs e)
    {
        await InsertEquationAsync();
    }

    private async Task InsertEquationAsync()
    {
        await InsertOrEditEquationAsync(null);
    }

    // Insert a new equation, or reopen an existing one with its LaTeX already
    // in the editor so the user tweaks instead of retyping (#27-batch2).
    // Offline LaTeX prompt with a live preview rendered by the built-in
    // equation renderer — no internet, no WebView2 required (#roughedge).
    private async Task<string?> PromptLatexWithPreviewAsync(string initial)
    {
        var box = new TextBox { Text = initial, AcceptsReturn = false };
        var img = new Image { MaxHeight = 120, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        var err = new TextBlock { FontSize = 11, Opacity = 0.7, Visibility = Visibility.Collapsed, Text = "Could not preview — the equation may still insert fine." };
        var panel = new StackPanel { Spacing = 4, Width = 420 };
        panel.Children.Add(box);
        panel.Children.Add(img);
        panel.Children.Add(err);

        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        async void Render()
        {
            try
            {
                var device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
                var color = ColorUtil.Parse(ContrastHexForPage());
                var bytes = await Quill.Services.EquationRenderer.RenderToPngBytesAsync(device, box.Text, 28f, "Cambria Math", color);
                if (bytes == null) { err.Visibility = Visibility.Visible; return; }
                using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var wtr = new Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0)))
                { wtr.WriteBytes(bytes); await wtr.StoreAsync(); }
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                await bmp.SetSourceAsync(ms);
                img.Source = bmp;
                err.Visibility = Visibility.Collapsed;
            }
            catch { err.Visibility = Visibility.Visible; }
        }
        debounce.Tick += (_, _) => { debounce.Stop(); Render(); };
        box.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        Render();

        var dlg = new ContentDialog
        {
            Title = "Equation (LaTeX)",
            Content = panel,
            PrimaryButtonText = "OK",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        var res = await dlg.ShowAsync();
        return res == ContentDialogResult.Primary ? box.Text : null;
    }

    private async Task InsertOrEditEquationAsync(ShapeElement? existing)
    {
        // §58.11 R1: a NEW equation lands on the active layer; refuse before
        // the editor opens. Editing an existing one creates nothing.
        if (existing == null && !Surface.CanCreateOnActiveLayer()) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, TryFlushSurfaceTexts("equation", stopOnFail: true))) return;
        string? latex = null;
        string? initial = existing?.EquationLatex;
        byte[]? webShot = null;
        double[]? webRect = null;
        WebView2? web = null;
        try
        {
            web = new WebView2 { Width = 640, Height = 360 };
            var dlg = new ContentDialog
            {
                Title = existing == null ? "Insert equation" : "Edit equation",
                Content = web,
                PrimaryButtonText = existing == null ? "Insert" : "Update",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootGrid.XamlRoot
            };
            bool webReady = false;
            dlg.Opened += async (_, _) =>
            {
                try
                {
                    await web.EnsureCoreWebView2Async();
                    web.NavigateToString(EquationHtml);
                    webReady = true;
                    // tint the preview to match the page, so the captured image
                    // blends seamlessly instead of arriving as a white card
                    try
                    {
                        string bgHex = _curPage?.Background ?? "#FFFFFF";
                        string inkHex = ContrastHexForPage();
                        await web.CoreWebView2.ExecuteScriptAsync(
                            "document.body.style.background='" + bgHex + "';" +
                            "var o=document.getElementById('out');" +
                            "o.style.background='" + bgHex + "';o.style.color='" + inkHex + "';");
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(initial))
                    {
                        // MathLive registers <math-field> asynchronously — poll
                        // until setValue exists, then prefill the existing LaTeX
                        string js = "window.__init=" + System.Text.Json.JsonSerializer.Serialize(initial) +
                                    ";(function f(){var m=document.getElementById('mf');" +
                                    "if(m&&m.setValue){m.setValue(window.__init);}else{setTimeout(f,120);}})();";
                        await web.CoreWebView2.ExecuteScriptAsync(js);
                    }
                }
                catch { /* fall through to the plain LaTeX prompt below */ }
            };
            dlg.PrimaryButtonClick += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    if (webReady && web.CoreWebView2 != null)
                    {
                        string raw = await web.CoreWebView2.ExecuteScriptAsync("document.getElementById('mf').value");
                        latex = System.Text.Json.JsonSerializer.Deserialize<string>(raw);
                        // capture MathLive's own preview: pixel-perfect layout,
                        // no re-rendering bugs (#14-batch3). Must happen while
                        // the WebView is still on screen.
                        try
                        {
                            string rectRaw = await web.CoreWebView2.ExecuteScriptAsync("getFormulaRect()");
                            var rectJson = System.Text.Json.JsonSerializer.Deserialize<string>(rectRaw);
                            if (!string.IsNullOrEmpty(rectJson))
                            {
                                using var doc = System.Text.Json.JsonDocument.Parse(rectJson);
                                var r = doc.RootElement;
                                webRect = new[]
                                {
                                    r.GetProperty("x").GetDouble(), r.GetProperty("y").GetDouble(),
                                    r.GetProperty("w").GetDouble(), r.GetProperty("h").GetDouble(),
                                    r.GetProperty("s").GetDouble()
                                };
                                using var shotStream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                                await web.CoreWebView2.CapturePreviewAsync(
                                    Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, shotStream);
                                webShot = new byte[shotStream.Size];
                                using var reader = new Windows.Storage.Streams.DataReader(shotStream.GetInputStreamAt(0));
                                await reader.LoadAsync((uint)shotStream.Size);
                                reader.ReadBytes(webShot);
                            }
                        }
                        catch { webShot = null; }
                    }
                }
                catch { }
                finally { deferral.Complete(); }
            };
            var res = await dlg.ShowAsync();
            if (res != ContentDialogResult.Primary) return;
        }
        catch { /* WebView2 runtime missing */ }
        finally { try { web?.Close(); } catch { } }

        // offline / no-WebView2 fallback: type LaTeX with a LIVE preview from
        // the built-in renderer (#roughedge — offline used to be blind)
        latex ??= await PromptLatexWithPreviewAsync(initial ?? @"x=\frac{-b\pm\sqrt{b^2-4ac}}{2a}");
        if (string.IsNullOrWhiteSpace(latex)) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, TryFlushSurfaceTexts("equation", stopOnFail: true))) return;

        // Preferred path: crop the MathLive screenshot to the formula (#14-batch3)
        try
        {
            if (webShot != null && webRect is { Length: 5 } && webRect[2] > 4 && webRect[3] > 4)
            {
                var device0 = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
                using var msIn = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var writer = new Windows.Storage.Streams.DataWriter(msIn.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(webShot);
                    await writer.StoreAsync();
                }
                using var full = await Microsoft.Graphics.Canvas.CanvasBitmap.LoadAsync(device0, msIn);
                double s = Math.Max(0.5, webRect[4]);
                double pad = 6 * s;
                double px = Math.Max(0, webRect[0] * s - pad);
                double py = Math.Max(0, webRect[1] * s - pad);
                double pw = Math.Min(full.SizeInPixels.Width - px, webRect[2] * s + 2 * pad);
                double ph = Math.Min(full.SizeInPixels.Height - py, webRect[3] * s + 2 * pad);
                if (pw > 8 && ph > 8)
                {
                    using var rt = new Microsoft.Graphics.Canvas.CanvasRenderTarget(device0, (float)pw, (float)ph, 96);
                    using (var ds0 = rt.CreateDrawingSession())
                        ds0.DrawImage(full, new Rect(0, 0, pw, ph), new Rect(px, py, pw, ph));
                    // page-coloured pixels become transparent, so the equation
                    // floats over grids, ruling and images instead of sitting
                    // on an opaque card (#17-batch4)
                    try
                    {
                        var bgc = ColorUtil.Parse(_curPage?.Background ?? "#FFFFFF");
                        var pix = rt.GetPixelColors();
                        for (int i = 0; i < pix.Length; i++)
                        {
                            int d = Math.Abs(pix[i].R - bgc.R) + Math.Abs(pix[i].G - bgc.G) + Math.Abs(pix[i].B - bgc.B);
                            if (d < 24) pix[i] = Microsoft.UI.Colors.Transparent;
                        }
                        rt.SetPixelColors(pix);
                    }
                    catch { }
                    var dir0 = System.IO.Path.Combine(LibraryStore.Dir, "images");
                    Directory.CreateDirectory(dir0);
                    var shotPath = System.IO.Path.Combine(dir0, $"{Guid.NewGuid()}.png");
                    using (var outStream = new Windows.Storage.Streams.InMemoryRandomAccessStream())
                    {
                        await rt.SaveAsync(outStream, Microsoft.Graphics.Canvas.CanvasBitmapFileFormat.Png);
                        var outBytes = new byte[outStream.Size];
                        using var r2 = new Windows.Storage.Streams.DataReader(outStream.GetInputStreamAt(0));
                        await r2.LoadAsync((uint)outStream.Size);
                        r2.ReadBytes(outBytes);
                        await System.IO.File.WriteAllBytesAsync(shotPath, outBytes);
                    }
                    if (existing != null)
                    {
                        if (!Surface.UpdateEquationImage(existing, shotPath, pw / s, ph / s, latex))
                            return;
                    }
                    else if (!Surface.InsertImage(shotPath, pw / s, ph / s, latex))
                        return;   // §58.11 R1: refused; its message is up
                    ShowStatus(existing == null
                        ? "Equation inserted — right-click it any time to edit."
                        : "Equation updated.");
                    return;
                }
            }
        }
        catch { /* fall back to the built-in renderer below */ }

        try
        {
            var dir = System.IO.Path.Combine(LibraryStore.Dir, "images");
            Directory.CreateDirectory(dir);
            var filename = $"{Guid.NewGuid()}.png";
            var filePath = System.IO.Path.Combine(dir, filename);

            var device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
            var color = ColorUtil.Parse(ContrastHexForPage());
            var bytes = await Quill.Services.EquationRenderer.RenderToPngBytesAsync(device, latex, 36f, "Cambria Math", color);
            if (bytes != null)
            {
                await System.IO.File.WriteAllBytesAsync(filePath, bytes);
                using (var bmp = await Microsoft.Graphics.Canvas.CanvasBitmap.LoadAsync(device, filePath))
                {
                    if (existing != null)
                    {
                        if (!Surface.UpdateEquationImage(existing, filePath, bmp.Size.Width, bmp.Size.Height, latex))
                            return;
                    }
                    else if (!Surface.InsertImage(filePath, bmp.Size.Width, bmp.Size.Height, latex))
                        return;   // §58.11 R1: refused; its message is up
                }
                ShowStatus(existing == null
                    ? "Equation inserted — right-click it any time to edit."
                    : "Equation updated.");
                return;
            }
        }
        catch { }

        if (existing != null) { ShowProblem("Could not re-render the equation."); return; }
        var unicode = LatexToUnicode(latex);
        var centre = Surface.ScreenToWorld(new Point(Surface.ActualWidth / 2, Surface.ActualHeight / 2));
        if (!Surface.AddTextElement(centre.X - 160, centre.Y - 20, 360,
                PlainToRtf(unicode, "Cambria Math", 20f, ContrastHexForPage())))
            return;   // §58.11 R1: refused; its message is up
        ShowStatus("Equation inserted as text.");
    }

    // ---- LaTeX → Unicode maths text (#37): keeps equations editable ----
    private static readonly Dictionary<string, string> LatexSymbols = new()
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ε",
        ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π",
        ["rho"] = "ρ", ["sigma"] = "σ", ["tau"] = "τ", ["upsilon"] = "υ", ["phi"] = "φ",
        ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Xi"] = "Ξ",
        ["Pi"] = "Π", ["Sigma"] = "Σ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
        ["pm"] = "±", ["mp"] = "∓", ["times"] = "×", ["div"] = "÷", ["cdot"] = "·",
        ["le"] = "≤", ["leq"] = "≤", ["ge"] = "≥", ["geq"] = "≥", ["ne"] = "≠", ["neq"] = "≠",
        ["approx"] = "≈", ["equiv"] = "≡", ["propto"] = "∝", ["infty"] = "∞",
        ["sum"] = "∑", ["prod"] = "∏", ["int"] = "∫", ["iint"] = "∬", ["oint"] = "∮",
        ["partial"] = "∂", ["nabla"] = "∇", ["to"] = "→", ["rightarrow"] = "→",
        ["leftarrow"] = "←", ["Rightarrow"] = "⇒", ["Leftrightarrow"] = "⇔",
        ["in"] = "∈", ["notin"] = "∉", ["subset"] = "⊂", ["subseteq"] = "⊆",
        ["cup"] = "∪", ["cap"] = "∩", ["emptyset"] = "∅", ["forall"] = "∀", ["exists"] = "∃",
        ["land"] = "∧", ["lor"] = "∨", ["neg"] = "¬", ["angle"] = "∠", ["degree"] = "°",
        ["therefore"] = "∴", ["because"] = "∵", ["ldots"] = "…", ["cdots"] = "⋯",
        ["prime"] = "′", ["hbar"] = "ℏ", ["ell"] = "ℓ",
        ["left"] = "", ["right"] = "", ["!"] = "", [","] = " ", [";"] = " ", ["quad"] = "  ", ["qquad"] = "    "
    };

    private static readonly Dictionary<char, char> SuperMap = new()
    {
        ['0'] = '⁰', ['1'] = '¹', ['2'] = '²', ['3'] = '³', ['4'] = '⁴', ['5'] = '⁵',
        ['6'] = '⁶', ['7'] = '⁷', ['8'] = '⁸', ['9'] = '⁹', ['+'] = '⁺', ['-'] = '⁻',
        ['='] = '⁼', ['('] = '⁽', [')'] = '⁾', ['n'] = 'ⁿ', ['i'] = 'ⁱ'
    };

    private static readonly Dictionary<char, char> SubMap = new()
    {
        ['0'] = '₀', ['1'] = '₁', ['2'] = '₂', ['3'] = '₃', ['4'] = '₄', ['5'] = '₅',
        ['6'] = '₆', ['7'] = '₇', ['8'] = '₈', ['9'] = '₉', ['+'] = '₊', ['-'] = '₋',
        ['='] = '₌', ['('] = '₍', [')'] = '₎', ['a'] = 'ₐ', ['e'] = 'ₑ', ['i'] = 'ᵢ',
        ['n'] = 'ₙ', ['m'] = 'ₘ', ['x'] = 'ₓ', ['k'] = 'ₖ', ['t'] = 'ₜ'
    };

    /// <summary>Best-effort LaTeX → Unicode plain-text maths. Handles \frac,
    /// \sqrt, super/subscripts, Greek letters and common operators; unknown
    /// commands are kept as-is so nothing is silently lost.</summary>
    private static string LatexToUnicode(string latex)
    {
        // grab the {...} group starting at index i (which must point at '{')
        static string Group(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '{') { var ch = i < s.Length ? s[i++].ToString() : ""; return ch; }
            int depth = 0, start = ++i;
            for (; i < s.Length; i++)
            {
                if (s[i] == '{') depth++;
                else if (s[i] == '}')
                {
                    if (depth == 0) { var inner = s[start..i]; i++; return inner; }
                    depth--;
                }
            }
            return s[start..];
        }

        static string MapScript(string s, Dictionary<char, char> map, string fallbackPrefix)
        {
            if (s.Length > 0 && s.All(map.ContainsKey))
                return new string(s.Select(c => map[c]).ToArray());
            return fallbackPrefix + "(" + s + ")";
        }

        var output = new System.Text.StringBuilder();
        int p = 0;
        while (p < latex.Length)
        {
            char c = latex[p];
            if (c == '\\')
            {
                p++;
                int cmdStart = p;
                while (p < latex.Length && char.IsLetter(latex[p])) p++;
                string cmd = latex[cmdStart..p];
                if (cmd.Length == 0 && p < latex.Length) { cmd = latex[p].ToString(); p++; }

                switch (cmd)
                {
                    case "frac":
                    {
                        string a = LatexToUnicode(Group(latex, ref p));
                        string b = LatexToUnicode(Group(latex, ref p));
                        bool simpleA = a.Length <= 2, simpleB = b.Length <= 2;
                        output.Append(simpleA ? a : "(" + a + ")").Append('/')
                              .Append(simpleB ? b : "(" + b + ")");
                        break;
                    }
                    case "sqrt":
                    {
                        if (p < latex.Length && latex[p] == '[')
                        {
                            int close = latex.IndexOf(']', p);
                            if (close > 0) { output.Append(LatexToUnicode(latex[(p + 1)..close])).Append('√'); p = close + 1; }
                        }
                        else output.Append('√');
                        string inner = LatexToUnicode(Group(latex, ref p));
                        output.Append('(').Append(inner).Append(')');
                        break;
                    }
                    case "text":
                    case "mathrm":
                    case "operatorname":
                        output.Append(Group(latex, ref p));
                        break;
                    default:
                        output.Append(LatexSymbols.TryGetValue(cmd, out var sym) ? sym : cmd);
                        break;
                }
            }
            else if (c == '^')
            {
                p++;
                output.Append(MapScript(LatexToUnicode(Group(latex, ref p)), SuperMap, "^"));
            }
            else if (c == '_')
            {
                p++;
                output.Append(MapScript(LatexToUnicode(Group(latex, ref p)), SubMap, "_"));
            }
            else if (c is '{' or '}')
            {
                p++;
            }
            else
            {
                output.Append(c);
                p++;
            }
        }
        return output.ToString();
    }

    // ---- PDF import: render each page to an image and ink over it (#53) ----
    private async void ImportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_curNb == null) { ShowStatus("Open a notebook first."); return; }
        ContentDialog? progressDlg = null;
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".pdf");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;

            ShowStatus("Importing PDF…");
            var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            // effectively uncapped, with a guardrail against pathological files
            // (pages rasterise to page-backdrop images; text stays non-selectable)
            int count = (int)Math.Min(doc.PageCount, 2000);
            var dir = System.IO.Path.Combine(LibraryStore.Dir, "assets");
            Directory.CreateDirectory(dir);

            var textBlock = new TextBlock { Text = $"Processing page 1 of {count}...", HorizontalAlignment = HorizontalAlignment.Center };
            var progressBar = new Microsoft.UI.Xaml.Controls.ProgressBar { Minimum = 0, Maximum = count, Value = 0, Width = 300, Margin = new Thickness(0, 10, 0, 0) };
            var panel = new StackPanel { Spacing = 10, Padding = new Thickness(10) };
            panel.Children.Add(textBlock);
            panel.Children.Add(progressBar);

            progressDlg = new ContentDialog
            {
                Title = "Importing PDF",
                Content = panel,
                XamlRoot = RootGrid.XamlRoot
            };

            var dlgTask = progressDlg.ShowAsync();

            var sec = new Section { Name = file.DisplayName };

            await Task.Run(async () =>
            {
                for (int i = 0; i < count; i++)
                {
                    using var pdfPage = doc.GetPage((uint)i);
                    double w = pdfPage.Size.Width, h = pdfPage.Size.Height;
                    var path = System.IO.Path.Combine(dir, $"{Guid.NewGuid():N}.png");
                    uint px = (uint)Math.Clamp(w * 2, 600, 3200);
                    await PdfPageRender.RenderAsync(pdfPage, path, px);
                    if (await PdfPageRender.IsBlankAsync(path))   // 78.9: an empty page, or a render that failed without saying so
                        await PdfPageRender.RenderAgainAsync(file, (uint)i, path, px);

                    var idx = i;
                    var pagePath = path;
                    var pageW = w;
                    var pageH = h;

                    var tcs = new TaskCompletionSource<bool>();
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        try
                        {
                            var page = NewPage($"Page {idx + 1}");
                            page.Background = "#FFFFFF";
                            const double scale = 1.4;
                            page.Shapes.Add(new ShapeElement
                            {
                                Kind = ShapeKind.Image, ImagePath = pagePath,
                                X = 44, Y = 104, W = pageW * scale, H = pageH * scale
                            });
                            sec.Pages.Add(page);

                            progressBar.Value = idx + 1;
                            textBlock.Text = $"Processing page {idx + 1} of {count}...";
                            tcs.SetResult(true);
                        }
                        catch (Exception ex)
                        {
                            tcs.SetException(ex);
                        }
                    });
                    await tcs.Task;
                }
                GC.KeepAlive(doc);   // 78.9: through the last page, not only to the last GetPage
            });

            progressDlg.Hide();

            _curNb.Sections.Add(sec);
            LibraryStore.InvalidatePages(sec.Pages);
            BuildTree();
            ScheduleSave();
            if (sec.Pages.Count > 0) SwitchToPageInternal(_curNb, sec, sec.Pages[0]);
            else _textFlushNotice.ClearDepartureTokens();
            ShowStatus($"Imported {sec.Pages.Count} PDF pages into “{sec.Name}” — ink over them freely.");
        }
        catch
        {
            _textFlushNotice.ClearDepartureTokens();
            ShowProblem("Couldn't import that PDF.");
        }
        finally { try { progressDlg?.Hide(); } catch { } }   // it has no button of its own to close it
    }

    // ---- image exports (#53) ----
    private static string Sanitize(string s) =>
        string.Concat(s.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static async Task SavePngAsync(string path, byte[] bgra, int w, int h)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, fs.AsRandomAccessStream());
        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)w, (uint)h, 96, 96, bgra);
        await enc.FlushAsync();
    }

    private async void CopyPageImage_Click(object sender, RoutedEventArgs e)
    {
        var pageId = _curPage?.Id ?? Guid.Empty;
        bool flushOk = TryFlushSurfaceTexts("copy page image", notify: false);
        var cap = await CapturePageAsync();
        if (cap == null)
        {
            NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
            return;
        }
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
        try
        {
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)cap.Value.Width, (uint)cap.Value.Height, 96, 96, cap.Value.Pixels);
            await enc.FlushAsync();
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            ShowStatus("Page copied to the clipboard as an image.");
        }
        catch
        {
            ShowProblem("Couldn't copy the page.");
        }
    }

    private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)
    {
        if (_curSec == null || _curNb == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export section PNGs", stopOnFail: true))) return;
        var keep = (_curNb, _curSec, _curPage);
        int n = 0;
        bool aborted = false;
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
        _suppressPageFade = true;
        try
        {
            var pages = _curSec.Pages.ToList();
            foreach (var pg in pages)
            {
                var (nb, sec) = FindContext(pg);
                if (nb == null || sec == null) continue;
                if (!SwitchToPageInternal(nb, sec, pg))
                {
                    NotifyTextFlushStopped(_curPage?.Id ?? Guid.Empty);
                    aborted = true;
                    break;
                }
                ShowStatus($"Exporting image {n + 1} of {pages.Count}…");
                var cap = await CapturePageAsync();
                if (cap == null) continue;
                await SavePngAsync(System.IO.Path.Combine(folder, $"{++n:00} - {Sanitize(pg.Name)}.png"),
                    cap.Value.Pixels, cap.Value.Width, cap.Value.Height);
            }
        }
        finally
        {
            if (!ReferenceEquals(_curPage, keep.Item3))
                SwitchToPageInternal(keep.Item1, keep.Item2, keep.Item3);
            _suppressPageFade = false;
        }
        if (!aborted) ShowStatus($"Exported {n} PNG{(n == 1 ? "" : "s")}.");
    }

    private async void ExportNotebookMarkdown_Click(object sender, RoutedEventArgs e)
    {
        if (_curNb == null) return;
        await ExportMarkdownAsync(_curNb.Name, _curNb.Sections);
    }

    private async void ExportSectionMarkdown_Click(object sender, RoutedEventArgs e)
    {
        if (_curNb == null || _curSec == null) return;
        await ExportMarkdownAsync($"{_curNb.Name} — {_curSec.Name}", new List<Section> { _curSec });
    }

    // Markdown + page-image export for any scope: the whole notebook or one
    // section (#24-batch2 extended the notebook-only export to sections).
    private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)
    {
        if (_curNb == null || _curSec == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export markdown", stopOnFail: true))) return;
        var keep = (_curNb, _curSec, _curPage);
        var nbDir = System.IO.Path.Combine(folder, Sanitize(title));
        var imgDir = System.IO.Path.Combine(nbDir, "images");
        Directory.CreateDirectory(imgDir);
        var md = new System.Text.StringBuilder();
        md.AppendLine($"# {title}");
        int n = 0;
        bool aborted = false;
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
        _suppressPageFade = true;
        try
        {
            foreach (var sec in sections)
            {
                md.AppendLine().AppendLine($"## {sec.Name}");
                foreach (var pg in sec.Pages)
                {
                    if (!SwitchToPageInternal(_curNb, sec, pg))
                    {
                        NotifyTextFlushStopped(_curPage?.Id ?? Guid.Empty);
                        aborted = true;
                        break;
                    }
                    ShowStatus($"Exporting page {++n}…");
                    var cap = await CapturePageAsync();
                    string img = $"images/{n:00}-{Sanitize(pg.Name)}.png";
                    if (cap != null)
                        await SavePngAsync(System.IO.Path.Combine(imgDir, $"{n:00}-{Sanitize(pg.Name)}.png"),
                            cap.Value.Pixels, cap.Value.Width, cap.Value.Height);
                    md.AppendLine().AppendLine($"### {pg.Name}");
                    md.AppendLine($"![{pg.Name}]({img})");
                    var texts = string.Join("\n\n",
                        PageLayers.TextsInPaintOrder(pg).Where(t => PageLayers.IsVisible(pg, t.LayerKey))   // 74.6
                            .Select(t => RtfRunParser.ToMarkdown(t.Rtf)).Where(t => !string.IsNullOrWhiteSpace(t)));
                    if (!string.IsNullOrWhiteSpace(texts)) md.AppendLine().AppendLine(texts.Trim());
                    var hand = await VisibleHandwritingAsync(pg);   // 78.5
                    if (hand.Length > 0) md.AppendLine().AppendLine("> " + hand);
                }
                if (aborted) break;
            }
            if (!aborted)
                File.WriteAllText(System.IO.Path.Combine(nbDir, $"{Sanitize(title)}.md"), md.ToString());
        }
        finally
        {
            if (!ReferenceEquals(_curPage, keep.Item3))
                SwitchToPageInternal(keep.Item1, keep.Item2, keep.Item3);
            _suppressPageFade = false;
        }
        if (!aborted) ShowStatus($"Exported {n} page{(n == 1 ? "" : "s")} as Markdown with images.");
    }

    // ---- vector PDF export (the raster PDF path was retired in #45) ----
    private bool _suppressPageFade;

    private async void ExportVectorPdf_Click(object sender, RoutedEventArgs e)
        => await ExportVectorAsync(_curPage != null ? new List<NotePage> { _curPage } : new List<NotePage>());

    private async void ExportSectionVectorPdf_Click(object sender, RoutedEventArgs e)
        => await ExportVectorAsync(_curSec?.Pages.ToList() ?? new List<NotePage>());

    private async void ExportNotebookVectorPdf_Click(object sender, RoutedEventArgs e)
        => await ExportVectorAsync(_curNb?.Sections.SelectMany(s => s.Pages).ToList() ?? new List<NotePage>());

    private async Task ExportVectorAsync(List<NotePage> pages)
    {
        if (pages.Count == 0 || _curNb == null || _curSec == null || _curPage == null)
        {
            ShowStatus("Nothing to export.");
            return;
        }
        var file = await PickSaveFileAsync(".pdf", "PDF document");
        if (file == null) return;

        var vpages = await CollectVectorPagesAsync(pages);
        if (vpages == null) return;
        if (vpages.Count == 0) { ShowStatus("Nothing to export."); return; }
        try
        {
            await FileIO.WriteBytesAsync(file, PdfExporter.CreateVector(vpages));
            ShowStatus($"Exported {vpages.Count} vector page{(vpages.Count == 1 ? "" : "s")} to {file.Name} — ink stays crisp, text stays selectable.");
        }
        catch
        {
            ShowProblem("Could not save the PDF. Check the location and try again.");
        }
    }

    // Walks the given pages through the live surface and flattens each into the
    // vector page model shared by the PDF, SVG and HTML exporters (#24-batch2).
    private async Task<List<PdfVectorPage>?> CollectVectorPagesAsync(List<NotePage> pages)
    {
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export vector", stopOnFail: true))) return null;
        var (keepNb, keepSec, keepPage) = (_curNb!, _curSec!, _curPage!);
        var vpages = new List<PdfVectorPage>();
        bool aborted = false;
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
        _suppressPageFade = true;
        try
        {
            foreach (var pg in pages)
            {
                var (nb, sec) = FindContext(pg);
                if (nb == null || sec == null) continue;
                if (!SwitchToPageInternal(nb, sec, pg))
                {
                    NotifyTextFlushStopped(_curPage?.Id ?? Guid.Empty);
                    aborted = true;
                    break;
                }
                ShowStatus($"Exporting page {vpages.Count + 1} of {pages.Count}…");
                var vp = await Surface.BuildVectorPageAsync(28);
                if (vp == null)
                {
                    aborted = true;
                    break;
                }
                vpages.Add(vp);
            }
        }
        finally
        {
            if (!ReferenceEquals(_curPage, keepPage))
                SwitchToPageInternal(keepNb, keepSec, keepPage);
            _suppressPageFade = false;
        }
        return aborted ? null : vpages;
    }

    // ---- SVG: the honest "vector PNG" (#18-batch2). PNG is raster by
    //      definition; SVG is the vector image format, so that's what we offer. ----
    private async void ExportSvg_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null || _curNb == null || _curSec == null) { ShowStatus("Nothing to export."); return; }
        var file = await PickSaveFileAsync(".svg", "SVG vector image");
        if (file == null) return;
        var vpages = await CollectVectorPagesAsync(new List<NotePage> { _curPage });
        if (vpages == null) return;
        if (vpages.Count == 0) { ShowStatus("Nothing to export."); return; }
        try
        {
            await FileIO.WriteTextAsync(file, HtmlSvgExporter.PageToSvg(vpages[0]));
            ShowStatus($"Exported {file.Name} — a true vector image, crisp at any zoom.");
        }
        catch { ShowProblem("Could not save the SVG. Check the location and try again."); }
    }

    // ---- HTML with vector pages, for every scope (#24-batch2) ----
    private async void ExportHtml_Click(object sender, RoutedEventArgs e)
        => await ExportHtmlAsync(_curPage != null ? new List<NotePage> { _curPage } : new List<NotePage>(), _curPage?.Name ?? "Page");

    private async void ExportSectionHtml_Click(object sender, RoutedEventArgs e)
        => await ExportHtmlAsync(_curSec?.Pages.ToList() ?? new List<NotePage>(), _curSec?.Name ?? "Section");

    private async void ExportNotebookHtml_Click(object sender, RoutedEventArgs e)
        => await ExportHtmlAsync(_curNb?.Sections.SelectMany(s => s.Pages).ToList() ?? new List<NotePage>(), _curNb?.Name ?? "Notebook");

    private async Task ExportHtmlAsync(List<NotePage> pages, string title)
    {
        if (pages.Count == 0 || _curNb == null || _curSec == null || _curPage == null)
        {
            ShowStatus("Nothing to export.");
            return;
        }
        var file = await PickSaveFileAsync(".html", "HTML document");
        if (file == null) return;
        var vpages = await CollectVectorPagesAsync(pages);
        if (vpages == null) return;
        if (vpages.Count == 0) { ShowStatus("Nothing to export."); return; }
        try
        {
            await FileIO.WriteTextAsync(file, HtmlSvgExporter.BuildHtml(title, vpages));
            ShowStatus($"Exported {vpages.Count} vector page{(vpages.Count == 1 ? "" : "s")} to {file.Name} — opens in any browser.");
        }
        catch { ShowProblem("Could not save the HTML. Check the location and try again."); }
    }

    // Stage 1 collaboration (#collab): fold other devices' ops into the local
    // library; refresh whatever the merge touched.
    private readonly DispatcherTimer _syncTimer = new();
    private void RunForeignMerge()
    {
        try
        {
            if ((_hasContentChange || Surface.HasUnsavedFlushChange) && SyncLog.HasPendingForeign())
            {
                if (_leaveOrCloseDialogOpen) return;
                SaveNow();
                if (_hasContentChange || Surface.HasUnsavedFlushChange) return;
            }
            var changed = SyncLog.MergeForeign(_library);
            if (changed.Count == 0) return;
            BuildTree();
            if (GalleryPanel.Visibility == Visibility.Visible) BuildGallery();
            Guid mergedPageId = Guid.Empty;
            bool flushOk = true;
            if (_curPage != null && changed.Contains(_curPage.Id) && !_leaveOrCloseDialogOpen)
            {
                mergedPageId = _curPage.Id;
                // Audit 20.10: text flush exception must not abort reloading and saving the merged state.
                // The unflushable box's live text cannot be read, so its model.Rtf keeps its last good
                // flush while healthy boxes still flush; LoadPage then reloads the page from the model.
                flushOk = TryFlushSurfaceTexts("foreign merge", releasing: true, notify: false);
                Surface.LoadPage(_curPage);   // re-render the merged content
            }
            ScheduleSave();                    // persist the merged state
            if (mergedPageId != Guid.Empty) NotifyTextFlushOutcome(mergedPageId, flushOk, allowNotice: true);
            ShowStatus("Synced changes from another device.");
        }
        catch { }
    }

    // ---- toolbar visibility (#topbar) ------------------------------------
    // Two independent filters: the user's own show/hide choices, and context
    // (pen-only buttons are pointless while the text or lasso tool is active).
    // Element names only; the checkbox labels live in Strings as "Tool.<name>".
    // MouseModeBtn, BtnHistory and VoiceBtn are NOT missing from this list by
    // accident. All three left the top bar for good (11.4 item 26, 11.5 item 34,
    // 11.6 item 38): mouse modes are circles in Settings > Interaction, history is
    // a floating panel opened from the Quill dropdown, dictation is on the writing
    // bar and recording is in the Quill dropdown. A show/hide checkbox for a
    // control that no longer exists is exactly the "toolbar button-hiding behaves
    // oddly" of 11.4 item 30.
    private static readonly string[] OptionalTools =
    {
        "ToolSpace", "TouchDrawToggle", "ToolComment", "ShapeBtn",
        "BtnAi", "ZoomBtn", "PageSettingsBtn", "ExportBtn",
    };

    private void ApplyToolbarVisibility()
    {
        // 11.4 item 29: the ruler is the pen with a straightedge under it, so the
        // pen's own top-bar controls stay in context while it is up. The two
        // sampling tools are NOT drawing tools and are deliberately not included.
        bool pen = _toolTag is "Pen" or "Ruler";
        void Set(FrameworkElement? el, string key, bool inContext = true)
        {
            if (el == null) return;
            // V3 K.15 — "Leave free space moves to the toolbar". Free space is a
            // page-structure edit, not a marking tool: putting it in a dial slot
            // used to take it OFF the toolbar (the dial hands its keys back), and
            // then the only way to reach it was to un-assign the slot. It is now
            // exempt from both hand-backs, so it is on the toolbar whatever the
            // dial and the bars are doing. The user's own show/hide choice still
            // rules, so it can still be hidden deliberately.
            bool pinned = key == "ToolSpace";
            bool on = !_library.HiddenTools.Contains(key) &&
                      (pinned || (!_dialTools.Contains(key) && !_barTools.Contains(key))) && inContext;
            el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        try
        {
            Set(ToolPen, "ToolPen");
            Set(ToolText, "ToolText");
            Set(ToolSelect, "ToolSelect");
            // CONCEPTS-REF 16.8: "remove redo and undo if radial dial is
            // selected from top bar as redo and undo is already present in the
            // radial dial." CONDITIONAL ON THE SURFACE, not a removal. The dial
            // carries the pair in its lower quadrant (10.2 item 5), so a second
            // pair up here is duplication - but the PEN ROW has no undo or redo
            // of its own, so under the Bar surface the top-bar pair is the only
            // pointer route there is and it stays.
            //
            // THE PREMISE ABOVE WAS FALSE AND THE USER HAS RULED. The pen row
            // DOES carry undo and redo: Controls/PenBar.cs floats them below the
            // panel as bare satellites, from the same Icons.UndoRound the dial
            // and this bar draw, hit-tested and painted live/dim off the same
            // UndoManager. They are hard-wired rather than cells, so
            // PenBar.TopBarKey never names them and the existing hand-back never
            // hid the top-bar pair for them - so under Bar the pair was
            // duplicated exactly the way 16.8 objects to under Wheel.
            //
            // Told that, the user ruled that Bar loses the top-bar pair too. So
            // the condition was made unconditional - a const true - and the
            // variable was named for the reason rather than for the dial.
            //
            // THAT WAS TRUE OF PenBar AND OF NOTHING A USER COULD SELECT. The
            // safety argument written here said ToolSurface has two members, they
            // are mutually exclusive, and "whichever surface is up is carrying
            // the pair". The second half was false. `Bar` had ALREADY been two
            // implementations behind Library.ConceptsBarPalette - default false,
            // no Settings UI - so the only Bar a user could reach was the legacy
            // horizontal PenRow, which carries no undo and no redo at all. A
            // screen run confirmed both halves: PenBar's satellites render
            // perfectly and unclipped, in a state nobody could switch to, while
            // BtnUndo/BtnRedo were collapsed in EVERY configuration this build
            // could be put into. 16.8's own text names that outcome as the one
            // thing that must not happen - "removing them outright would leave
            // that surface with no pointer route to undo at all".
            //
            // 17.17 surfaced that flag as ToolSurfaceService.LegacyBar, so the
            // question finally has an answer worth asking. The pair comes back
            // exactly when the LEGACY ROW is the surface, which is 16.8's
            // original ruling applied to the surface it was actually written
            // about:
            //
            //     Wheel            - lower quadrant carries it   -> no top bar
            //     Bar + PenBar     - satellites carry it         -> no top bar
            //     Bar + legacy row - nothing carries it          -> TOP BAR
            //
            // Do not collapse this back to a constant. If a future surface
            // carries no undo of its own, THIS is the line that has to learn
            // about it, and a const cannot.
            //
            // Live by construction: ApplyToolbarVisibility already re-runs on
            // ToolSurfaceService.Changed (see the subscription beside
            // ToolSurfaceService.Configure), and SetLegacyBar raises exactly that
            // event - so flipping either the surface or the row style moves these
            // two buttons with no restart and no page reopen, which is 16.8
            // item 4's own requirement.
            //
            // This rides the existing in-context channel rather than adding a
            // parallel one: it is the same question ApplyToolbarVisibility
            // already asks of TouchDrawToggle and ShapeBtn - is this control's
            // job being done elsewhere right now - and the user's own
            // HiddenTools choice still overrides it either way.
            bool surfaceCarriesUndo = SurfaceCarriesUndo;
            Set(BtnUndo, "BtnUndo", !surfaceCarriesUndo);
            Set(BtnRedo, "BtnRedo", !surfaceCarriesUndo);
            // The separator above the pair exists only to fence it off, so it
            // follows whatever the pair actually did - including the case where
            // the user hid both through HiddenTools, which used to leave it
            // stranded against the separator below.
            // Null-conditional for the same reason UpdateUndoButtons is,
            // and it matters more here: this whole body sits inside one
            // try/catch, so a null reference would be SWALLOWED and would
            // take every Set() below it with it - the toolbar would simply
            // stop following the user's choices, silently.
            if (SepUndo != null)
                SepUndo.Visibility =
                    BtnUndo?.Visibility == Visibility.Visible ||
                    BtnRedo?.Visibility == Visibility.Visible
                        ? Visibility.Visible : Visibility.Collapsed;
            Set(ToolSpace, "ToolSpace");
            Set(TouchDrawToggle, "TouchDrawToggle", pen);
            Set(ToolComment, "ToolComment");
            Set(ShapeBtn, "ShapeBtn", pen);
            Set(BtnAi, "BtnAi");
            Set(ZoomBtn, "ZoomBtn");
            Set(PageSettingsBtn, "PageSettingsBtn");
            Set(ExportBtn, "ExportBtn");
        }
        catch { }
    }

    private void ShortcutsMenu_Click(object sender, RoutedEventArgs e) => ToggleShortcutsPanel();

    private async void About_Click(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Spacing = 6, Width = 320 };
        panel.Children.Add(new TextBlock { Text = "Quill", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Pen-first lecture notes.", Opacity = 0.75 });
        panel.Children.Add(new TextBlock
        {
            Text = $"Notebooks are stored in {LibraryStore.Dir}",
            FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
        });
        await new ContentDialog
        {
            Title = "About",
            Content = panel,
            CloseButtonText = "Close",
            XamlRoot = RootGrid.XamlRoot
        }.ShowAsync();
    }

    // Pushes the real monitor width (in DIPs, DPI-corrected) to the surface so
    // new text boxes can cap their growth at half the physical screen (#15).
    private void UpdateScreenMetrics()
    {
        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            double scale = RootGrid?.XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0) scale = 1.0;
            Surface.ScreenWidthDip = area.OuterBounds.Width / scale;
        }
        catch { }
    }

    // ---- touch-screen mode (#36): larger tap targets on every toolbar ----
    private void ApplyTouchMode(bool on)
    {
        void Walk(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var ch = VisualTreeHelper.GetChild(root, i);
                switch (ch)
                {
                    case Microsoft.UI.Xaml.Controls.Primitives.ButtonBase bb:
                        bb.MinWidth = on ? 44 : 0;
                        bb.MinHeight = on ? 42 : 0;
                        break;
                    case ComboBox cb:
                        cb.MinHeight = on ? 42 : 0;
                        break;
                    case Slider sl:
                        sl.MinHeight = on ? 42 : 0;
                        break;
                }
                Walk(ch);
            }
        }
        // reverted to the original coverage on request — touch mode behaves
        // exactly as it did before the batch-10 changes, PLUS the three buttons
        // that used to be missed (they sit outside these roots):
        foreach (var root in new FrameworkElement[] { TopBarScroll, FormatBarScroll, PenRow, MinimalButtons, CalcPanel, NotebookPanel })
            try { Walk(root); } catch { }
        // the minimal-UI and full-screen buttons live in the pinned strip, not
        // the scrolling top bar; the gallery icon buttons sit beside New
        // notebook / Close, which must stay normal size — enlarge only these
        // four so they match the rest of touch mode (#touch). The app-menu
        // button gets exactly the search button's numbers: the two are meant to
        // be the same size in every mode (#topbar)
        try { Walk(TopBarPinned); } catch { }
        try { GallerySearchBtn.MinWidth = on ? 44 : 0; GallerySearchBtn.MinHeight = on ? 42 : 0; } catch { }
        try { GalleryAppMenuBtn.MinWidth = on ? 44 : 0; GalleryAppMenuBtn.MinHeight = on ? 42 : 0; } catch { }
    }


    // =======================================================================
    // AI assistant (#25-batch2): summaries, action items, smart tags, Q&A and
    // a writing assistant over the current page, via the provider configured
    // in Settings (Claude / OpenAI / Gemini / local OpenAI-compatible server).
    // =======================================================================
    // 78.5: only what the page shows. Nothing on a hidden layer goes to the AI.
    private async Task<string?> PageContextTextAsync()
    {
        if (_curPage is not { } page) return "";
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("AI page context", stopOnFail: true))) return null;
        var texts = string.Join("\n\n",
            PageLayers.VisibleTexts(page).Select(t => RtfToText(t.Rtf)).Where(s => !string.IsNullOrWhiteSpace(s)));
        string hand = await VisibleHandwritingAsync(page);
        return (texts + (hand.Length == 0 ? "" : "\n\n[Handwriting]: " + hand)).Trim();
    }

    /// <summary>78.5: a page's recognised handwriting, without the ink on hidden layers. The
    /// stored text was read from all the ink at once and does not say which word came from
    /// where, so with ink on a hidden layer the visible ink is read again. A page whose
    /// handwriting was never read stays that way.</summary>
    private static async Task<string> VisibleHandwritingAsync(NotePage page)
    {
        if (string.IsNullOrWhiteSpace(page.OcrText)) return "";
        if (!PageLayers.HasHiddenInk(page)) return page.OcrText.Trim();
        return (await RecognizeStrokesAsync(PageLayers.VisibleStrokes(page).ToList()))?.Trim() ?? "";
    }

    private async Task<string?> RunAiAsync(string system, string user)
    {
        if (_library.AiProvider is null or "" or "None")
        {
            ShowStatus("Pick an AI provider in Settings first.");
            return null;
        }
        var key = AiService.GetKey(_library.AiProvider);
        if (string.IsNullOrEmpty(key) && _library.AiProvider != "Local")
        {
            ShowStatus("Add your API key in Settings — AI assistant.");
            return null;
        }
        ShowStatus("Asking the AI…");
        try
        {
            var result = await AiService.CompleteAsync(_library.AiProvider, _library.AiModel, _library.AiEndpoint, key, system, user);
            ShowStatus("Done.");
            return result;
        }
        catch (Exception ex)
        {
            ShowProblem("AI request failed: " + ex.Message);
            return null;
        }
    }

    private async Task ShowAiResultAsync(string title, string text)
    {
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var scroller = new ScrollViewer { Content = body, MaxHeight = 420, MaxWidth = 520 };
        var dlg = new ContentDialog
        {
            Title = title,
            Content = scroller,
            PrimaryButtonText = "Insert onto page",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && _curPage != null)
        {
            var centre = Surface.ScreenToWorld(new Point(Surface.ActualWidth / 2, Surface.ActualHeight / 2));
            var (df, ds2) = EffectiveTextDefaults();
            Surface.AddTextElement(centre.X - 180, centre.Y - 40, 400,
                PlainToRtf(text, df, ds2, ContrastHexForPage()));
        }
    }

    // =======================================================================
    // AI chat window (#22-batch3): a floating conversation with history that
    // can SEE the page — each message optionally attaches a PNG snapshot of
    // the canvas (ink included), not an OCR/text approximation.
    // =======================================================================
    private readonly List<(string Role, string Text)> _aiChat = new();
    private bool _aiBusy;

    private void AiChat_Click(object sender, RoutedEventArgs e)
    {
        if (AiPanel.Visibility == Visibility.Visible) { FadeOut(AiPanel); return; }
        FadeIn(AiPanel, slideX: 18);
        RebuildAiMessages();
        AiInput.Focus(FocusState.Programmatic);
    }

    private void AiClose_Click(object sender, RoutedEventArgs e) => FadeOut(AiPanel);

    private void AiClear_Click(object sender, RoutedEventArgs e)
    {
        _aiChat.Clear();
        RebuildAiMessages();
    }

    private void AiInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter &&
            !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            _ = SendAiChatAsync();
        }
    }

    private void AiSend_Click(object sender, RoutedEventArgs e) => _ = SendAiChatAsync();

    private void AddAiBubble(string role, string text)
    {
        bool user = role == "user";
        var accent = ColorUtil.Parse(_library.AccentColor);
        var bubble = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 6, 10, 6),
            MaxWidth = 300,
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = user
                ? new SolidColorBrush(Color.FromArgb(60, accent.R, accent.G, accent.B))
                : new SolidColorBrush(Color.FromArgb(28, 128, 128, 128)),
            Child = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                IsTextSelectionEnabled = true
                // Foreground inherits the theme ink
            }
        };
        AiMessages.Children.Add(bubble);
    }

    private void RebuildAiMessages()
    {
        AiMessages.Children.Clear();
        if (_aiChat.Count == 0)
            AiMessages.Children.Add(new TextBlock
            {
                Text = "Ask anything about this page. With the eye toggled on, the AI sees your actual ink and drawings.",
                FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap
            });
        foreach (var (role, text) in _aiChat) AddAiBubble(role, text);
        AiScroll.UpdateLayout();
        AiScroll.ChangeView(null, AiScroll.ScrollableHeight, null, true);
    }

    private async Task SendAiChatAsync()
    {
        if (_aiBusy) return;
        var q = AiInput.Text.Trim();
        if (q.Length == 0) return;
        if (_library.AiProvider is null or "" or "None")
        { ShowStatus("Pick an AI provider in Settings first."); return; }
        var key = AiService.GetKey(_library.AiProvider);
        if (string.IsNullOrEmpty(key) && _library.AiProvider != "Local")
        { ShowStatus("Add your API key in Settings first."); return; }
        if (AiSeePage.IsChecked == true && _library.AiProvider != "Local" && _curPage != null &&
            !TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export vector", stopOnFail: true)))
            return;

        AiInput.Text = "";
        if (_aiPendingText.Length > 0) { q += _aiPendingText; _aiPendingText = ""; }
        _aiChat.Add(("user", q));
        RebuildAiMessages();
        AddAiBubble("assistant", "thinking…");
        AiScroll.UpdateLayout();
        AiScroll.ChangeView(null, AiScroll.ScrollableHeight, null, true);

        var atts = new List<AiService.AiAttachment>();
        if (AiSeePage.IsChecked == true)
        {
            try
            {
                if (_library.AiProvider == "Local")
                {
                    // local vision models take images, not PDFs
                    var cap = await CapturePageAsync();
                    if (cap != null)
                        atts.Add(new AiService.AiAttachment(
                            MiniPng.FromBgra(cap.Value.Pixels, cap.Value.Width, cap.Value.Height),
                            "image/png", "page.png"));
                }
                else if (_curPage != null)
                {
                    // the page as a vector PDF: real geometry and selectable
                    // text instead of a flat screenshot (#9-batch4)
                    var vp = await CollectVectorPagesAsync(new List<NotePage> { _curPage });
                    if (vp is { Count: > 0 })
                        atts.Add(new AiService.AiAttachment(PdfExporter.CreateVector(vp), "application/pdf", "page.pdf"));
                }
            }
            catch { }
        }
        atts.AddRange(_aiPendingFiles);   // user-attached files ride along (#11-batch4)

        _aiBusy = true;
        try
        {
            var history = _aiChat.Count > 12 ? _aiChat.GetRange(_aiChat.Count - 12, 12) : _aiChat;
            var reply = await AiService.ChatAsync(
                _library.AiProvider, _library.AiModel, _library.AiEndpoint, key,
                AiSystem + " You may be shown the user's page as an attached PDF or image, plus files they attach - read them directly.",
                history, atts);
            _aiChat.Add(("assistant", reply.Trim()));
        }
        catch (Exception ex)
        {
            _aiChat.Add(("assistant", "[request failed] " + ex.Message));
        }
        finally
        {
            _aiBusy = false;
            _aiPendingFiles.Clear();
            _aiPendingText = "";
            UpdateAiAttachChip();
            RebuildAiMessages();
        }
    }

    // ---- user file attachments for the AI chat (#11-batch4) ----
    private readonly List<AiService.AiAttachment> _aiPendingFiles = new();
    private string _aiPendingText = "";
    private readonly List<string> _aiAttachNames = new();

    private async void AiAttach_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".pdf", ".txt", ".md" })
                picker.FileTypeFilter.Add(ext);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            var ext2 = System.IO.Path.GetExtension(file.Path).ToLowerInvariant();
            if (ext2 is ".txt" or ".md")
            {
                // plain text rides along inside the message itself
                var txt = await System.IO.File.ReadAllTextAsync(file.Path);
                if (txt.Length > 60000) txt = txt[..60000];
                _aiPendingText += "\n\n[Attached file " + file.Name + "]\n" + txt;
            }
            else
            {
                string mime = ext2 switch
                {
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".gif" => "image/gif",
                    ".webp" => "image/webp",
                    ".pdf" => "application/pdf",
                    _ => "image/png"
                };
                _aiPendingFiles.Add(new AiService.AiAttachment(
                    await System.IO.File.ReadAllBytesAsync(file.Path), mime, file.Name));
            }
            _aiAttachNames.Add(file.Name);
            UpdateAiAttachChip();
        }
        catch (Exception ex) { ShowProblem("Could not attach: " + ex.Message); }
    }

    private void UpdateAiAttachChip()
    {
        if (_aiPendingFiles.Count == 0 && _aiPendingText.Length == 0) _aiAttachNames.Clear();
        AiAttachChip.Text = _aiAttachNames.Count == 0 ? "" : "Attached: " + string.Join(", ", _aiAttachNames);
        AiAttachChip.Visibility = _aiAttachNames.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private const string AiSystem = "You are a study assistant inside Quill, a pen-first lecture notes app. Be concise and concrete. Use plain text (no markdown syntax).";

    private async void AiSummarize_Click(object sender, RoutedEventArgs e)
    {
        var ctx = await PageContextTextAsync();
        if (ctx == null) return;
        if (ctx.Length == 0) { ShowStatus("This page has no text to summarise (handwriting needs OCR first: lasso it and convert)."); return; }
        var r = await RunAiAsync(AiSystem, "Summarise these lecture notes in a short paragraph followed by 3-6 bullet points:\n\n" + ctx);
        if (r != null) await ShowAiResultAsync("Summary", r);
    }

    private async void AiActions_Click(object sender, RoutedEventArgs e)
    {
        var ctx = await PageContextTextAsync();
        if (ctx == null) return;
        if (ctx.Length == 0) { ShowStatus("This page has no text to scan for action items."); return; }
        var r = await RunAiAsync(AiSystem, "List every action item, task, deadline or follow-up implied by these notes, one per line starting with '- ':\n\n" + ctx);
        if (r != null) await ShowAiResultAsync("Action items", r);
    }

    private async void AiTags_Click(object sender, RoutedEventArgs e)
    {
        var ctx = await PageContextTextAsync();
        if (ctx == null) return;
        if (ctx.Length == 0) { ShowStatus("This page has no text to tag."); return; }
        var r = await RunAiAsync(AiSystem, "Suggest 3-8 short topic tags for these notes, comma-separated, lowercase:\n\n" + ctx);
        if (r != null) await ShowAiResultAsync("Smart tags", r);
    }

    private async void AiAsk_Click(object sender, RoutedEventArgs e)
    {
        var q = await PromptAsync("Ask about this page", "");
        if (string.IsNullOrWhiteSpace(q)) return;
        var ctx = await PageContextTextAsync();
        if (ctx == null) return;
        var r = await RunAiAsync(AiSystem, "Notes:\n" + ctx + "\n\nQuestion: " + q + "\nAnswer using the notes where possible.");
        if (r != null) await ShowAiResultAsync(q, r);
    }

    private async void AiImprove_Click(object sender, RoutedEventArgs e)
    {
        // opening the flyout steals focus before the click lands, so the box
        // is no longer "active" — fall back to the last focused box, whose
        // document still remembers its selection (#12-batch4)
        var box = Surface.ActiveTextBox ?? Surface.LastTextBox;
        if (box == null || !HasTextSelection(box))
        {
            ShowStatus("Select some text in a text box first.");
            return;
        }
        box.Document.Selection.GetText(Microsoft.UI.Text.TextGetOptions.None, out string selected);
        if (string.IsNullOrWhiteSpace(selected)) { ShowStatus("Select some text in a text box first."); return; }
        var r = await RunAiAsync(AiSystem, "Rewrite this text to be clearer and better written, keeping its meaning and language. Return ONLY the rewritten text:\n\n" + selected);
        if (r != null)
        {
            try { box.Document.Selection.TypeText(r.Trim()); ShowStatus("Rewritten."); }
            catch { await ShowAiResultAsync("Rewritten text", r); }
        }
    }

    // Resolves a [[Note Name]] to a page by name across every notebook and
    // opens it; ambiguity opens the first match and says how many exist (#31-batch2).
    private async Task OpenLinkedPageAsync(string name)
    {
        var matches = new List<(Notebook nb, Section sec, NotePage pg)>();
        foreach (var nb in _library.Notebooks)
            foreach (var sec in nb.Sections)
                foreach (var pg in sec.Pages)
                    if (string.Equals(pg.Name, name, StringComparison.OrdinalIgnoreCase))
                        matches.Add((nb, sec, pg));
        if (matches.Count == 0)
        {
            ShowStatus($"No page named “{name}” — create one and the link will work.");
            return;
        }
        var (n0, s0, p0) = matches[0];
        var res = await SwitchToPageUserAsync(n0, s0, p0);
        if (res != LeavePageResult.Proceed)
        {
            if (res == LeavePageResult.Nothing && GalleryPanel.Visibility == Visibility.Visible) CloseGallery();
            return;
        }
        if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();
        ShowStatus(matches.Count == 1
            ? $"Opened “{p0.Name}”."
            : $"{matches.Count} pages are named “{name}” — opened the one in “{n0.Name}”.");
    }

    // =======================================================================
    // Command palette (Ctrl+K, #30-batch2): keyboard-driven hub to jump to any
    // page or run any common action without touching the mouse.
    // =======================================================================
    private sealed record PaletteCmd(string Label, Action Run);

    private void PaletteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = ShowCommandPaletteAsync();
    }

    private async Task ShowCommandPaletteAsync()
    {
        var cmds = new List<PaletteCmd>();
        void Add(string label, Action run) => cmds.Add(new PaletteCmd(label, run));

        Add("New page", () => AddPage_Click(this, new RoutedEventArgs()));
        Add("New section", () => AddSection_Click(this, new RoutedEventArgs()));
        Add("New notebook", () => AddNotebook_Click(this, new RoutedEventArgs()));
        Add("Notebook gallery", () => ShowGallery(launcher: false));
        Add("Settings", () => Settings_Click(this, new RoutedEventArgs()));
        Add("Brushes", OpenBrushesWindow);
        Add("Toggle light / dark theme", () => Theme_Click(this, new RoutedEventArgs()));
        Add("Toggle full screen", () => Fullscreen_Click(this, new RoutedEventArgs()));
        Add("Minimal UI (hide all panels)", () => HideUi_Click(this, new RoutedEventArgs()));
        Add("Undo", () => Surface.Undo());
        Add("Redo", () => Surface.Redo());
        Add("Zoom to fit", () => ZoomFit_Click(this, new RoutedEventArgs()));
        Add("Reset zoom to 100%", () => ZoomReset_Click(this, new RoutedEventArgs()));
        Add("Export page as PDF", () => ExportVectorPdf_Click(this, new RoutedEventArgs()));
        Add("Export page as PNG", () => ExportPng_Click(this, new RoutedEventArgs()));
        Add("Export page as SVG (vector)", () => ExportSvg_Click(this, new RoutedEventArgs()));
        Add("Export page as HTML (vector)", () => ExportHtml_Click(this, new RoutedEventArgs()));
        Add("Import PDF as section", () => ImportPdf_Click(this, new RoutedEventArgs()));
        Add("Search all notes", () =>
        {
            try
            {
                FrameworkElement anchorEl =
                    GalleryPanel.Visibility == Visibility.Visible ? GallerySearchBtn :
                    NotebookPanel.Visibility == Visibility.Visible ? SearchBtn : SearchAnchor();
                SearchBtn.Flyout?.ShowAt(anchorEl);
                SearchBox.Focus(FocusState.Programmatic);
            }
            catch { }
        });
        Add("Tool: Pen", () => SelectTool("Pen"));
        Add("Tool: Text", () => SelectTool("Text"));
        Add("Tool: Lasso select", () => SelectTool("Select"));
        Add("Tool: Insert free space", () => SelectTool("FreeSpace"));
        foreach (var nb in _library.Notebooks)
            foreach (var sec in nb.Sections)
                foreach (var pg in sec.Pages)
                {
                    var (n0, s0, p0) = (nb, sec, pg);
                    Add($"Open: {n0.Name} ▸ {s0.Name} ▸ {p0.Name}", async () =>
                    {
                        var res = await SwitchToPageUserAsync(n0, s0, p0);
                        if (res != LeavePageResult.Stay && GalleryPanel.Visibility == Visibility.Visible)
                            CloseGallery();
                    });
                }

        var box = new TextBox { PlaceholderText = "Type a command or page name…" };
        var list = new ListView { MaxHeight = 320, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.Single };
        void Refill()
        {
            var words = box.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var hits = cmds.Where(c => words.All(w => c.Label.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(12).ToList();
            list.Items.Clear();
            foreach (var c in hits)
                list.Items.Add(new ListViewItem { Content = new TextBlock { Text = c.Label, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = c });
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        Refill();
        box.TextChanged += (_, _) => Refill();

        var panel = new StackPanel { Width = 480, Spacing = 8 };
        panel.Children.Add(box);
        panel.Children.Add(list);
        var dlg = new ContentDialog { Title = "Command palette", Content = panel, CloseButtonText = "Cancel", XamlRoot = RootGrid.XamlRoot };

        PaletteCmd? chosen = null;
        void Run(object? item)
        {
            if (item is ListViewItem lvi && lvi.Tag is PaletteCmd c)
            {
                chosen = c;
                dlg.Hide();
            }
        }
        list.ItemClick += (_, e) => Run(e.ClickedItem);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            { Run(list.SelectedItem ?? (list.Items.Count > 0 ? list.Items[0] : null)); e.Handled = true; }
            else if (e.Key == Windows.System.VirtualKey.Down && list.Items.Count > 0)
            { list.SelectedIndex = Math.Min(list.SelectedIndex + 1, list.Items.Count - 1); e.Handled = true; }
            else if (e.Key == Windows.System.VirtualKey.Up && list.SelectedIndex > 0)
            { list.SelectedIndex--; e.Handled = true; }
        };
        dlg.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        await dlg.ShowAsync();
        if (chosen != null)
        {
            try { chosen.Run(); } catch { }
        }
    }

    // Voice-to-text (#26-batch2): Windows' built-in dictation engine.
    private async void Dictate_Click(object sender, RoutedEventArgs e)
    {
        if (BtnDictate.IsChecked == true)
        {
            ShowStatus("Starting dictation…");
            bool ok = await _dictation.StartAsync();
            if (!ok)
            {
                BtnDictate.IsChecked = false;
                ShowProblem("Dictation couldn't start: " + (_dictation.LastError ?? "unknown error."));
                return;
            }
            ShowStatus("Dictating — speak, and the text lands in the focused text box (or a new one).");
        }
        else
        {
            await _dictation.StopAsync();
            ShowStatus("Dictation stopped.");
        }
    }

    private void ShowCanvasContextMenu(Point pos)
    {
        var menu = new MenuFlyout();
        var box = Surface.ActiveTextBox;
        bool textSel = box != null && box.FocusState != FocusState.Unfocused &&
                       HasTextSelection(box);
        var world = Surface.ScreenToWorld(pos);
        // §59.19: remembered NOW - the menu takes the focus as it opens.
        MenuBox? opened = null;
        if (box != null && box.FocusState != FocusState.Unfocused)
        {
            try { var s = box.Document.Selection; opened = new MenuBox(box, s.StartPosition, s.EndPosition); }
            catch { opened = new MenuBox(box, 0, 0); }
        }

        var copy = new MenuFlyoutItem { Text = "Copy", Icon = new FontIcon { Glyph = "" } };
        copy.IsEnabled = textSel || Surface.HasCanvasSelection;
        copy.Click += (_, _) => ContextCopy();
        menu.Items.Add(copy);

        var cut = new MenuFlyoutItem { Text = "Cut", Icon = new FontIcon { Glyph = "" } };
        cut.IsEnabled = textSel || Surface.HasCanvasSelection;
        cut.Click += (_, _) => ContextCut();
        menu.Items.Add(cut);

        var paste = new MenuFlyoutItem { Text = "Paste", Icon = new FontIcon { Glyph = "" } };
        paste.Click += (_, _) => ContextPaste(world, opened);
        menu.Items.Add(paste);

        if (opened != null)
        {
            var pastePlain = new MenuFlyoutItem { Text = "Paste as plain text" };
            pastePlain.Click += (_, _) => PastePlainText(opened);
            menu.Items.Add(pastePlain);
        }
        // right-clicked a typed equation -> reopen it in the editor with its
        // LaTeX already loaded (#27-batch2)
        var eqShape = Surface.EquationShapeAt(world);
        if (eqShape != null)
        {
            var editEq = new MenuFlyoutItem { Text = "Edit equation…" };
            editEq.Click += async (_, _) => await InsertOrEditEquationAsync(eqShape);
            menu.Items.Add(editEq);
        }

        // [[Note Name]] links (#31-batch2): right-clicking a text box that
        // contains link syntax offers to jump to each linked page
        foreach (var linkName in Surface.TextLinksAt(world))
        {
            var ln = linkName;
            var go = new MenuFlyoutItem { Text = $"Open [[{ln}]]" };
            go.Click += async (_, _) => await OpenLinkedPageAsync(ln);
            menu.Items.Add(go);
        }

        // right-clicked an x-y / x-y-z axes shape -> rename its axis labels (#28-batch2)
        var axShape = Surface.AxesShapeAt(world);
        if (axShape != null && Surface.Page is { } axPage)
        {
            var editAx = new MenuFlyoutItem { Text = "Axis labels…" };
            editAx.Click += async (_, _) => await EditAxisLabelsAsync(axPage, axShape);
            menu.Items.Add(editAx);
        }

        if (Surface.HasCanvasSelection)
        {
            var del = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "" } };
            del.Click += (_, _) => { if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem("The selection is locked"); return; } };
            menu.Items.Add(del);
        }

        // Handwriting → text / maths for lasso-selected ink (#35)
        if (Surface.SelectedStrokes.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var toText = new MenuFlyoutItem { Text = "Convert handwriting to text", Icon = new FontIcon { Glyph = "" } };
            toText.Click += async (_, _) => await ConvertSelectionAsync(math: false);
            menu.Items.Add(toText);
            var toMath = new MenuFlyoutItem { Text = "Convert handwriting to maths (evaluate)", Icon = new FontIcon { Glyph = "" } };
            toMath.Click += async (_, _) => await ConvertSelectionAsync(math: true);
            menu.Items.Add(toMath);
        }

        // Word-like table actions, positional to the clicked cell (#49)
        if (Surface.TableForContextMenu(world) is { } table)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var cell = Surface.TableCellAt(table, world);
            void AddItem(string txt, Action act, bool enabled = true, string? tip = null)
            {
                var it = new MenuFlyoutItem { Text = txt, IsEnabled = enabled };
                if (tip != null) ToolTipService.SetToolTip(it, tip);
                it.Click += (_, _) => act();
                menu.Items.Add(it);
            }
            string? lockedTip = table.Locked ? "The selection is locked" : null;
            if (cell is (int cr, int cc))
            {
                AddItem("Add row above", () => Surface.TableInsertRow(table, cr));
                AddItem("Add row below", () => Surface.TableInsertRow(table, cr + 1));
                AddItem("Add column left", () => Surface.TableInsertColumn(table, cc));
                AddItem("Add column right", () => Surface.TableInsertColumn(table, cc + 1));
                menu.Items.Add(new MenuFlyoutSeparator());
                AddItem("Select this row", () => Surface.SelectTableRow(table, cr));
                AddItem("Select this column", () => Surface.SelectTableColumn(table, cc));
                menu.Items.Add(new MenuFlyoutSeparator());
                AddItem("Delete this row", () => Surface.TableDeleteRow(table, cr), !table.Locked && table.TRows > 1, lockedTip);
                AddItem("Delete this column", () => Surface.TableDeleteColumn(table, cc), !table.Locked && table.TCols > 1, lockedTip);
            }
            else
            {
                AddItem("Add row below", () => Surface.TableInsertRow(table, Math.Max(1, table.TRows)));
                AddItem("Add column right", () => Surface.TableInsertColumn(table, Math.Max(1, table.TCols)));
            }

            var selectedCells = Surface.GetSelectedTableCells(table);
            menu.Items.Add(new MenuFlyoutSeparator());
            AddItem("Toggle header row", () => Surface.TableToggleHeaderRow(table));
            AddItem("Merge selected cells", () => Surface.TableMergeSelectedCells(table), !table.Locked && TableOps.IsRectangularCellSelection(_curPage, table, selectedCells), lockedTip);
            AddItem("Split cell", () => Surface.TableSplitSelectedCell(table), !table.Locked && selectedCells.Count == 1 && (selectedCells[0].CellColSpan > 1 || selectedCells[0].CellRowSpan > 1), lockedTip);
            AddItem("Cell background…", async () =>
            {
                var picked = await PickColorAsync("Cell background fill", Colors.White);
                if (picked is Color c) Surface.TableSetSelectedCellsFill(table, ColorUtil.ToHex(c));
            }, selectedCells.Count > 0);
            AddItem("Cell border…", async () =>
            {
                var picked = await PickColorAsync("Cell border colour", Colors.Black);
                if (picked is Color c) Surface.TableSetSelectedCellsBorder(table, ColorUtil.ToHex(c), 2.5f);
            }, selectedCells.Count > 0);
        }

        // Word-style formatting when text is selected: style, font, size (punto).
        if (textSel)
        {
            menu.Items.Add(new MenuFlyoutSeparator());

            var style = new MenuFlyoutSubItem { Text = "Style" };
            AddClick(style, "Bold", FormatBold_Click);
            AddClick(style, "Italic", FormatItalic_Click);
            AddClick(style, "Underline", FormatUnderline_Click);
            AddClick(style, "Strikethrough", FormatStrike_Click);
            AddClick(style, "Superscript", FormatSuper_Click);
            AddClick(style, "Subscript", FormatSub_Click);
            menu.Items.Add(style);

            var font = new MenuFlyoutSubItem { Text = "Font" };
            foreach (var f in Fonts)
            {
                var name = f;
                var it = new MenuFlyoutItem { Text = f };
                it.Click += (_, _) => SetSelectionFont(name);
                font.Items.Add(it);
            }
            menu.Items.Add(font);

            var size = new MenuFlyoutSubItem { Text = "Size (punto)" };
            foreach (var sz in FontSizes)
            {
                var s = sz;
                var it = new MenuFlyoutItem { Text = sz };
                it.Click += (_, _) => SetSelectionSize(s);
                size.Items.Add(it);
            }
            menu.Items.Add(size);
        }

        menu.ShowAt(Surface, new FlyoutShowOptions { Position = pos });
    }

    private static void AddClick(MenuFlyoutSubItem parent, string text, RoutedEventHandler handler)
    {
        var it = new MenuFlyoutItem { Text = text };
        it.Click += handler;
        parent.Items.Add(it);
    }

    private static bool HasTextSelection(RichEditBox box)
    {
        var sel = box.Document.Selection;
        return sel.StartPosition != sel.EndPosition;
    }

    private async void ContextCopy()
    {
        var box = Surface.ActiveTextBox;
        if (box != null && box.FocusState != FocusState.Unfocused && HasTextSelection(box))
            box.Document.Selection.Copy();
        else
        {
            Surface.CommitActiveSelection();
            if (Surface.HasCanvasSelection)
            {
                if (!Surface.CopySelection()) return;
                // round 8 (59.58): only the copy that is the current one says anything
                var pushed = await PushSelectionToClipboardAsync();
                if (pushed == PushOutcome.Landed) ShowStatus("Copied — right-click where you want to paste.");
                else if (pushed == PushOutcome.Failed) ShowProblem(ClipboardBusyCopy);
            }
        }
    }

    private async void ContextCut()
    {
        var box = Surface.ActiveTextBox;
        if (box != null && box.FocusState != FocusState.Unfocused && HasTextSelection(box))
        {
            box.Document.Selection.Cut();
        }
        else
        {
            Surface.CommitActiveSelection();
            if (Surface.HasCanvasSelection)
            {
                if (!Surface.CopySelection()) return;
                var cutTarget = Surface.CaptureCutTarget();   // round 10 (59.68): WHAT was copied, by identity, now
                string? cutToken = InkSurface.CanvasClipboardToken;
                // round 8 (59.58): the selection is deleted ONLY after this cut's own copy landed.
                // round 10 (59.68): and exactly what it copied. save-flush: DeleteCutTarget stops (false, and
                // the flush's own notice) when a text box cannot be flushed - then nothing was cut
                var cut = await ClipboardFlow.CutAsync(PushSelectionToClipboardAsync, () => cutToken == InkSurface.CanvasClipboardToken, () => Surface.DeleteCutTarget(cutTarget));
                if (cut == CutResult.Cut) ShowStatus("Cut — right-click where you want to paste.");
                else if (cut == CutResult.NotCut) ShowProblem(ClipboardBusyCut);
                else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);
            }
        }
    }

    private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)
    {
        // §59.4: the same decision as Ctrl+V and the box's own Paste event, so a
        // focused box gets markdown conversion and one paste here too.
        // §59.19: "focused" means focused when the menu OPENED, and that box
        // is given the focus back.
        // round 10 (59.68): a copy still being written lands first (bounded)
        if (CopyIsLanding) await ClipboardFlow.WaitForCopyAsync(_copyInFlight, ClipboardFlow.CopyWaitMs, Task.Delay);
        var box = ReclaimMenuBox(opened);
        bool boxFocused = box != null;
        // round 8 (59.58): a clipboard another program holds is read again (the first read is made
        // before anything is awaited) and, if it stays held, is a busy clipboard - not an empty one
        var read = await ClipboardFlow.ReadWithRetryAsync(ReadClipboardShapeChecked, Task.Delay);
        if (read.Failed) { ShowProblem(ClipboardBusyPaste); return; }
        var clip = read.Value;
        switch (PasteRoute.ForContextMenu(boxFocused, clip))
        {
            case PasteAction.TextIntoBox: await PasteTextIntoBoxAsync(box, clip, plain: false); return;
            case PasteAction.CanvasImage: await PasteImageAsync(world, clip.HasCanvasMark); return;
            case PasteAction.TextIntoNewBox:
                // §59.35 (owner's ruling): text from elsewhere is a NEW box at the click point
                await PasteTextIntoBoxAsync(null, clip, plain: false, PasteRoute.NewBoxAt(world, null, Surface.ViewCentreWorld));
                return;
            default: ShowStatus("Nothing to paste."); return;
        }
    }

    /// <summary>§59.45: what a copy says when the system clipboard could not be
    /// written (another program held it for the whole retry): the copy is in
    /// Quill's memory but nothing on the clipboard says so, so a paste could not
    /// bring the ink back.</summary>
    private const string ClipboardBusyCopy = "Copied, but another program is holding the clipboard - press Ctrl+C again.";
    private const string ClipboardBusyCut = "Not cut: another program is holding the clipboard - try again.";
    /// <summary>ROUND 11 (59.72; an orchestrator default, not the owner's words): a cut whose copy landed but
    /// that had nothing left to remove (every copied element had left the page meanwhile, or one is padlocked).</summary>
    private const string CutNothingRemoved = "Copied, but nothing was removed: what was cut is padlocked or no longer on the page.";
    /// <summary>Round 8 (59.58): what a paste says when the clipboard could not be read
    /// after the bounded retries (<see cref="ClipboardFlow.ReadWithRetryAsync"/>) or its
    /// mark stayed unreadable (<see cref="OwnCopy.Busy"/>). Never "Nothing to paste." and
    /// never a picture of Quill's own copy.</summary>
    private const string ClipboardBusyPaste = "Another program is holding the clipboard - try again.";

    /// <summary>ROUND 10 (59.68, the owner's ruling of 2026-10-19): the push of the newest copy,
    /// while it is being written. A paste pressed meanwhile waits for it
    /// (<see cref="ClipboardFlow.WaitForCopyAsync"/>, at most <see cref="ClipboardFlow.CopyWaitMs"/>)
    /// instead of reading the clipboard the copy is about to replace.</summary>
    private Task<PushOutcome>? _copyInFlight;
    private bool CopyIsLanding => _copyInFlight is { IsCompleted: false };

    /// <summary>Every canvas copy and cut writes through here: the push runs (to its first await,
    /// as before) and is remembered as the copy in flight.</summary>
    private Task<PushOutcome> PushSelectionToClipboardAsync()
    {
        var push = WriteSelectionToClipboardAsync();
        _copyInFlight = push;
        return push;
    }

    /// <summary>A canvas copy on the system clipboard: a PNG for other apps,
    /// and (§59.19) Quill's private mark with this copy's token, so Quill's
    /// own paste can bring back the editable ink and shapes instead of the
    /// PNG. The token is read before the first await: it is the copy that
    /// asked for this push. A selection too large to render still gets the
    /// mark alone, so the clipboard never goes on holding an older picture
    /// that a paste would take for this copy.
    ///
    /// <para>§59.45 (round 6): setting the content threw silently before,
    /// whatever the reason - another process holding the clipboard (clipboard
    /// history opens it right after a change) - and the clipboard then went on
    /// holding the PREVIOUS copy's picture and mark. It is tried again for up to
    /// 600 ms (<see cref="CanvasCopyMark.RetryDelayMs"/>), and a copy that never
    /// lands says so.</para>
    ///
    /// <para>ROUND 8 (59.58): the answer is a <see cref="PushOutcome"/>, not a
    /// bool. Round 6 returned TRUE when a newer copy had taken over ("its push
    /// owns the clipboard"), and a cut read that as "the copy landed": screen
    /// run 30 step 6 e saw "Cut." at +142 ms and the stroke gone while the newer
    /// push was still failing, and "Not cut" at +699 ms. Only
    /// <see cref="PushOutcome.Landed"/> - this copy's own <c>SetContent</c>
    /// returned - says the clipboard holds it. The loop is
    /// <see cref="ClipboardFlow.PushAsync"/>, which tools/PasteProof runs with a
    /// scripted clipboard.</para></summary>
    private async Task<PushOutcome> WriteSelectionToClipboardAsync()
    {
        string? token = InkSurface.CanvasClipboardToken;
        try
        {
            var cap = await Surface.CaptureSelectionAsync();
            Windows.Storage.Streams.InMemoryRandomAccessStream? stream = null;
            if (cap != null)
            {
                stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
                enc.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    (uint)cap.Value.Width, (uint)cap.Value.Height, 96, 96, cap.Value.Pixels);
                await enc.FlushAsync();
            }
            // a package for each try: the mark must never cost other apps the PNG
            Windows.ApplicationModel.DataTransfer.DataPackage Package(out bool marked)
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                marked = false;
                try { if (token != null) { dp.SetData(CanvasCopyMark.Format, CanvasCopyMark.Payload(token)); marked = true; } } catch { }
                if (stream != null)
                    dp.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
                return dp;
            }
            var first = Package(out bool markedFirst);
            // §59.19 (round 4): the decision is CanvasCopyMark.ShouldPush,
            // which tools/PasteProof checks; with no picture the mark alone.
            // Round 8: nothing to put on the clipboard is not a copy that landed.
            if (!CanvasCopyMark.ShouldPush(markedFirst, cap != null)) return PushOutcome.Failed;
            return await ClipboardFlow.PushAsync(token, () => InkSurface.CanvasClipboardToken,
                attempt =>
                {
                    try { Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(attempt == 0 ? first : Package(out _)); return true; }
                    catch { return false; }
                }, Task.Delay);
        }
        catch { return PushOutcome.Failed; }
    }

    /// <summary>One try of the mark read of <see cref="ClipboardFlow.ReadOwnAsync"/>:
    /// the token asked afresh (a copy made while we wait is the current one) and a
    /// fresh view of the clipboard each time. §59.45 (round 6): a read that THROWS,
    /// or that finds no mark when the shape read at the same key press saw one, is
    /// tried again (40, 80, 160, 320 ms) instead of being taken for "not ours" -
    /// which pasted Quill's own fresh copy as a PICTURE in screen run 29. A mark
    /// that is read and carries ANOTHER token is final at once
    /// (<see cref="CanvasCopyMark.ShouldRetry"/>). ROUND 8 (59.58): when every try
    /// fails the answer is <see cref="OwnCopy.Busy"/> - "Another program is holding
    /// the clipboard - try again." - not "not ours", and so never a picture of
    /// Quill's own copy.</summary>
    private static async Task<CanvasCopyMark.MarkRead> ReadMarkOnceAsync()
    {
        string? token = InkSurface.CanvasClipboardToken;
        if (token == null) return CanvasCopyMark.MarkRead.Stale;   // no canvas copy in memory: nothing is ours, and that is final
        Windows.ApplicationModel.DataTransfer.DataPackageView content;
        try { content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent(); }
        catch { return CanvasCopyMark.MarkRead.Busy; }
        return await ReadMarkAsync(content, token);
    }

    /// <summary>One read of the mark: no mark, Quill's current token, another
    /// token, or a read that threw (<see cref="CanvasCopyMark.MarkRead"/>).</summary>
    private static async Task<CanvasCopyMark.MarkRead> ReadMarkAsync(Windows.ApplicationModel.DataTransfer.DataPackageView content, string token)
    {
        try
        {
            if (!content.Contains(CanvasCopyMark.Format)) return CanvasCopyMark.MarkRead.NoMark;
            object data = await content.GetDataAsync(CanvasCopyMark.Format);
            string? mark = data switch
            {
                string s => s,
                byte[] b => CanvasCopyMark.FromBytes(b),
                Windows.Storage.Streams.IRandomAccessStream st => CanvasCopyMark.FromBytes(await ReadAllAsync(st)),
                Windows.Storage.Streams.IRandomAccessStreamReference r => CanvasCopyMark.FromBytes(await ReadAllAsync(await r.OpenReadAsync())),
                Windows.Storage.Streams.IBuffer buf => CanvasCopyMark.FromBytes(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(buf)),
                _ => data?.ToString(),
            };
            return CanvasCopyMark.Judge(true, mark, token);
        }
        catch { return CanvasCopyMark.MarkRead.Busy; }

        static async Task<byte[]> ReadAllAsync(Windows.Storage.Streams.IRandomAccessStream st)
        {
            using var s = st.AsStreamForRead();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            return ms.ToArray();
        }
    }

    private void SetSelectionFont(string font)
    {
        var s = Surface.ActiveTextBox?.Document.Selection;
        if (s != null) { s.CharacterFormat.Name = font; ScheduleSave(); Surface.ActiveTextBox?.Focus(FocusState.Programmatic); }
    }

    private void SetSelectionSize(string sizeStr)
    {
        var s = Surface.ActiveTextBox?.Document.Selection;
        if (s != null && float.TryParse(sizeStr, out float v))
        {
            s.CharacterFormat.Size = v;
            ScheduleSave();
            Surface.ActiveTextBox?.Focus(FocusState.Programmatic);
        }
    }

    // =======================================================================
    // Calculator
    // =======================================================================
    // The calculator moved into the Quill menu (§9.7), so its open/closed
    // state can no longer live in a top-bar ToggleButton's IsChecked. It is a
    // field now, and the menu item is TOLD what it is rather than asked - a
    // ToggleMenuFlyoutItem toggles itself on click, so reading it back would
    // make every other close path (Escape, the panel's own X, minimal UI)
    // leave the tick and the panel disagreeing.
    private bool _calcOpen;

    private void SetCalcOpen(bool on)
    {
        _calcOpen = on;
        try { CalcMenuItem.IsChecked = on; } catch { }
        if (on)
        {
            FadeIn(CalcPanel);
            CalcInput.Focus(FocusState.Programmatic);
        }
        else FadeOut(CalcPanel);
    }

    private void Calc_Toggle(object sender, RoutedEventArgs e) => SetCalcOpen(!_calcOpen);

    private void Calc_Close(object sender, RoutedEventArgs e) => SetCalcOpen(false);

    private void CalcMode_Click(object sender, RoutedEventArgs e) => BuildCalcButtons();

    private string CalcModeName => CalcModeBox?.SelectedItem as string ?? "Scientific";

    private void CalcModeBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_calcReady) return;
        ApplyCalcMode();
        BuildCalcButtons();
    }

    private void ApplyCalcMode()
    {
        string m = CalcModeName;
        bool buttons = m is "Standard" or "Scientific" or "Programmer";
        CalcHistory.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        CalcInput.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        CalcButtons.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        CalcToggles.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        bool sci = m == "Scientific";
        CalcDeg.Visibility = sci ? Visibility.Visible : Visibility.Collapsed;
        Calc2nd.Visibility = sci ? Visibility.Visible : Visibility.Collapsed;
        CalcHyp.Visibility = sci ? Visibility.Visible : Visibility.Collapsed;
        // the mode hosts share one slot: the outgoing one must collapse on the
        // spot or the panel jumps taller for the length of a fade
        foreach (var (host, wanted) in new (FrameworkElement, bool)[]
                 { (ProgHost, m == "Programmer"), (GraphHost, m == "Graphing"), (ConvHost, m == "Converter") })
        {
            if (!wanted) { host.Visibility = Visibility.Collapsed; host.Opacity = 1; }
            else FadeIn(host, 150, pop: false, slideY: 8);
        }
        CalcError.Text = "";
        if (m == "Graphing") GraphCanvas.Invalidate();
    }

    private int ProgBaseNum => (ProgBase?.SelectedItem as string) switch
    {
        "HEX" => 16,
        "OCT" => 8,
        "BIN" => 2,
        _ => 10
    };

    private void BuildCalcButtons()
    {
        if (CalcButtons == null) return;
        CalcButtons.Children.Clear();
        if (_library.TouchMode)
            DispatcherQueue.TryEnqueue(() => ApplyTouchMode(true));
        if (CalcModeName == "Programmer")
        {
            BuildProgButtons();
            return;
        }
        if (CalcModeName == "Standard")
        {
            BuildButtonRows(new List<(string, string)[]>
            {
                new[] { ("(", "("), (")", ")"), ("C", "C"), ("⌫", "⌫"), ("÷", "÷") },
                new[] { ("7", "7"), ("8", "8"), ("9", "9"), ("×", "×"), ("√", "√(") },
                new[] { ("4", "4"), ("5", "5"), ("6", "6"), ("−", "−"), ("x²", "^2") },
                new[] { ("1", "1"), ("2", "2"), ("3", "3"), ("+", "+"), ("1/x", "1/(") },
                new[] { ("+/−", "±"), ("0", "0"), (".", "."), ("=", "=") }
            }, null);
            return;
        }
        bool inv = Calc2nd?.IsChecked == true;
        bool hyp = CalcHyp?.IsChecked == true;

        string Trig(string baseName)
        {
            var n = baseName;
            if (hyp) n += "h";
            if (inv) n = "a" + n;
            return n;
        }
        string TrigLabel(string baseName)
        {
            var n = baseName + (hyp ? "h" : "");
            return inv ? n + "⁻¹" : n;
        }

        var rows = new List<(string Label, string Token)[]>
        {
            new[] { (TrigLabel("sin"), Trig("sin") + "("), (TrigLabel("cos"), Trig("cos") + "("),
                    (TrigLabel("tan"), Trig("tan") + "("), (TrigLabel("sec"), Trig("sec") + "("),
                    (TrigLabel("csc"), Trig("csc") + "("), (TrigLabel("cot"), Trig("cot") + "(") },
            new[] { ("π", "π"), ("e", "e"), ("x²", "^2"), ("xʸ", "^"), ("10ˣ", "10^"), ("√", "√(") },
            new[] { ("log", "log("), ("ln", "ln("), ("eˣ", "exp("), ("|x|", "abs("), ("n!", "!"), ("mod", " mod ") },
            new[] { ("(", "("), (")", ")"), ("C", "C"), ("⌫", "⌫"), ("÷", "÷") },
            new[] { ("7", "7"), ("8", "8"), ("9", "9"), ("×", "×"), ("1/x", "1/(") },
            new[] { ("4", "4"), ("5", "5"), ("6", "6"), ("−", "−"), ("ʸ√x", "^(1/") },
            new[] { ("1", "1"), ("2", "2"), ("3", "3"), ("+", "+"), ("=", "=") },
            new[] { ("+/−", "±"), ("0", "0"), (".", ".") }
        };

        BuildButtonRows(rows, null);
    }

    private void BuildButtonRows(List<(string Label, string Token)[]> rows, Func<string, bool>? enabled)
    {
        foreach (var row in rows)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
            foreach (var (label, token) in row)
            {
                var b = new Button
                {
                    Content = label,
                    Tag = token,
                    Width = row.Length >= 6 ? 48 : 58,
                    Height = 32,
                    FontSize = 13,
                    Padding = new Thickness(0)
                };
                if (token == "=") b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
                if (enabled != null) b.IsEnabled = enabled(label);
                b.Click += Calc_Click;
                sp.Children.Add(b);
            }
            CalcButtons.Children.Add(sp);
        }
    }

    private void BuildProgButtons()
    {
        int nb = ProgBaseNum;
        bool DigitOk(string d)
        {
            if (d.Length == 1 && d[0] >= 'A' && d[0] <= 'F') return nb == 16;
            if (d.Length == 1 && char.IsDigit(d[0]))
            {
                int v = d[0] - '0';
                return v < nb;
            }
            return true;
        }
        BuildButtonRows(new List<(string, string)[]>
        {
            new[] { ("A", "A"), ("B", "B"), ("C", "C₁"), ("D", "D"), ("E", "E"), ("F", "F") },
            new[] { ("AND", " and "), ("OR", " or "), ("XOR", " xor "), ("NOT", "not("), ("mod", " mod ") },
            new[] { ("(", "("), (")", ")"), ("CE", "C"), ("⌫", "⌫"), ("÷", "÷") },
            new[] { ("7", "7"), ("8", "8"), ("9", "9"), ("×", "×"), ("<<", "<<") },
            new[] { ("4", "4"), ("5", "5"), ("6", "6"), ("−", "−"), (">>", ">>") },
            new[] { ("1", "1"), ("2", "2"), ("3", "3"), ("+", "+"), ("=", "=") },
            new[] { ("+/−", "±"), ("0", "0") }
        }, label => label switch
        {
            "AND" or "OR" or "XOR" or "NOT" or "mod" or "(" or ")" or "CE" or "⌫" or "÷" or "×"
                or "<<" or ">>" or "−" or "+" or "=" or "+/−" => true,
            "C" => true,
            _ => DigitOk(label)
        });
    }

    // Physical constants page (#18-batch3): tap to insert at the caret; users
    // can save their own. Values avoid bare e-notation because the calc parser
    // would read "6.02e23" as 6.02*euler*23 — powers of ten are written as 10^n.
    private static readonly (string Name, string Value, string Hint)[] BuiltinConstants =
    {
        ("g",    "9.80665",              "standard gravity (m/s^2)"),
        ("R",    "8.314462618",          "gas constant (J/(mol*K))"),
        ("N_A",  "6.02214076*10^23",     "Avogadro (1/mol)"),
        ("c",    "2.99792458*10^8",      "speed of light (m/s)"),
        ("h",    "6.62607015*10^-34",    "Planck (J*s)"),
        ("k_B",  "1.380649*10^-23",      "Boltzmann (J/K)"),
        ("G",    "6.6743*10^-11",        "gravitation (N*m^2/kg^2)"),
        ("eps0", "8.8541878128*10^-12",  "vacuum permittivity (F/m)"),
        ("m_e",  "9.1093837015*10^-31",  "electron mass (kg)"),
        ("q_e",  "1.602176634*10^-19",   "elementary charge (C)"),
    };

    private void CalcConst_Click(object sender, RoutedEventArgs e)
    {
        void InsertIntoInput(string val)
        {
            int p = Math.Clamp(CalcInput.SelectionStart, 0, CalcInput.Text.Length);
            CalcInput.Text = CalcInput.Text.Insert(p, val);
            CalcInput.SelectionStart = p + val.Length;
            CalcInput.Focus(FocusState.Programmatic);
        }

        var menu = new MenuFlyout();
        foreach (var (name, value, hint) in BuiltinConstants)
        {
            var item = new MenuFlyoutItem { Text = $"{name} = {value}   ({hint})" };
            item.Click += (_, _) => InsertIntoInput(value);
            menu.Items.Add(item);
        }
        if (_library.CalcConstants.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var entry in _library.CalcConstants)
            {
                var parts = entry.Split('=', 2);
                if (parts.Length != 2) continue;
                var val = parts[1];
                var item = new MenuFlyoutItem { Text = $"{parts[0]} = {val}" };
                item.Click += (_, _) => InsertIntoInput(val);
                menu.Items.Add(item);
            }
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = "Save current input as a constant…" };
        add.Click += async (_, _) =>
        {
            var val = CalcInput.Text.Trim();
            if (val.Length == 0) { ShowStatus("Type the value into the calculator first."); return; }
            var name = await PromptAsync("Constant name", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            _library.CalcConstants.RemoveAll(x => x.StartsWith(name.Trim() + "=", StringComparison.OrdinalIgnoreCase));
            _library.CalcConstants.Add($"{name.Trim()}={val}");
            ScheduleSave();
            ShowStatus($"Saved constant {name.Trim()} = {val}.");
        };
        menu.Items.Add(add);
        if (_library.CalcConstants.Count > 0)
        {
            var removeSub = new MenuFlyoutSubItem { Text = "Remove a constant" };
            foreach (var entry in _library.CalcConstants.ToList())
            {
                var en = entry;
                var rem = new MenuFlyoutItem { Text = en };
                rem.Click += (_, _) => { _library.CalcConstants.Remove(en); ScheduleSave(); };
                removeSub.Items.Add(rem);
            }
            menu.Items.Add(removeSub);
        }
        menu.ShowAt(CalcConstBtn);
    }

    private static string FormatBase(long v, int b)
    {
        if (b == 10) return v.ToString();
        string raw = Convert.ToString(v, b).ToUpperInvariant();
        return raw;
    }

    private void ProgBase_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_calcReady) return;
        if (_progHasValue) CalcInput.Text = FormatBase(_progValue, ProgBaseNum);
        BuildCalcButtons();
    }

    private void ProgEvaluate()
    {
        var expr = CalcInput.Text.Trim();
        if (expr.Length == 0) return;
        if (ProgCalc.TryEvaluate(expr, ProgBaseNum, out long v, out string error))
        {
            _progValue = v;
            _progHasValue = true;
            ProgHex.Text = "HEX  " + FormatBase(v, 16);
            ProgDec.Text = "DEC  " + v;
            ProgOct.Text = "OCT  " + FormatBase(v, 8);
            ProgBin.Text = "BIN  " + FormatBase(v, 2);
            var items = CalcHistory.ItemsSource as List<string> ?? new List<string>();
            items.Insert(0, $"{expr} = {FormatBase(v, ProgBaseNum)}");
            if (items.Count > 60) items.RemoveAt(items.Count - 1);
            CalcHistory.ItemsSource = null;
            // The scientific calculator (RefreshCalcHistory) populates Items
            // directly; ItemsSource cannot be assigned while Items is non-empty,
            // so clear it first or WinUI throws InvalidOperationException.
            CalcHistory.Items.Clear();
            CalcHistory.ItemsSource = items;
            CalcInput.Text = FormatBase(v, ProgBaseNum);
        }
        else
        {
            CalcError.Text = error;
        }
    }

    // ---- graphing ----
    private void GraphInput_Changed(object sender, TextChangedEventArgs e) => GraphCanvas.Invalidate();

    private void GraphZoomIn_Click(object sender, RoutedEventArgs e) => GraphSetRange(0.5);
    private void GraphZoomOut_Click(object sender, RoutedEventArgs e) => GraphSetRange(2.0);

    private void GraphReset_Click(object sender, RoutedEventArgs e)
    {
        _gxMin = -10; _gxMax = 10;
        GraphRangeText.Text = "x: −10 … 10";
        GraphCanvas.Invalidate();
    }

    private void GraphSetRange(double factor)
    {
        double c = (_gxMin + _gxMax) / 2, half = (_gxMax - _gxMin) / 2 * factor;
        half = Math.Clamp(half, 0.5, 1e6);
        _gxMin = c - half;
        _gxMax = c + half;
        GraphRangeText.Text = $"x: {_gxMin:0.##} … {_gxMax:0.##}";
        GraphCanvas.Invalidate();
    }

    private void GraphCanvas_Draw(Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl sender,
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        float W = (float)sender.ActualWidth, H = (float)sender.ActualHeight;
        if (W < 10 || H < 10) return;

        var axis = Color.FromArgb(140, 128, 128, 128);
        var exprs = (GraphInput.Text ?? "")
            .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim()).Where(t => t.Length > 0).Take(4).ToArray();

        int n = Math.Max(64, (int)W);
        var curves = new List<double?[]>();
        double yMin = double.MaxValue, yMax = double.MinValue;
        foreach (var ex in exprs)
        {
            var ys = new double?[n];
            for (int i = 0; i < n; i++)
            {
                double x = _gxMin + (_gxMax - _gxMin) * i / (n - 1);
                if (CalcEngine.TryEvaluate(ex, false, x, out double y, out _) &&
                    !double.IsNaN(y) && !double.IsInfinity(y) && Math.Abs(y) < 1e9)
                {
                    ys[i] = y;
                    if (y < yMin) yMin = y;
                    if (y > yMax) yMax = y;
                }
            }
            curves.Add(ys);
        }
        if (yMin > yMax) { yMin = -10; yMax = 10; }
        if (Math.Abs(yMax - yMin) < 1e-12) { yMin -= 1; yMax += 1; }
        double pad = (yMax - yMin) * 0.08;
        yMin -= pad; yMax += pad;

        float Sx(double x) => (float)((x - _gxMin) / (_gxMax - _gxMin) * W);
        float Sy(double y) => (float)(H - (y - yMin) / (yMax - yMin) * H);

        if (yMin < 0 && yMax > 0)
            ds.DrawLine(0, Sy(0), W, Sy(0), axis, 1f);
        if (_gxMin < 0 && _gxMax > 0)
            ds.DrawLine(Sx(0), 0, Sx(0), H, axis, 1f);

        var palette = new[]
        {
            Color.FromArgb(255, 217, 119, 87),
            Color.FromArgb(255, 106, 155, 204),
            Color.FromArgb(255, 120, 140, 93),
            Color.FromArgb(255, 176, 174, 165)
        };
        for (int c = 0; c < curves.Count; c++)
        {
            var ys = curves[c];
            var col = palette[c % palette.Length];
            for (int i = 1; i < n; i++)
            {
                if (ys[i - 1] is double y0 && ys[i] is double y1)
                {
                    double x0 = _gxMin + (_gxMax - _gxMin) * (i - 1) / (n - 1);
                    double x1 = _gxMin + (_gxMax - _gxMin) * i / (n - 1);
                    ds.DrawLine(Sx(x0), Sy(y0), Sx(x1), Sy(y1), col, 1.8f);
                }
            }
        }
        ds.DrawText($"y: {yMin:0.##} … {yMax:0.##}  (radians)",
            new System.Numerics.Vector2(6, 4), axis, _graphLabelFormat);
    }

    // ---- converter ----
    private static readonly string[] ConvCategories =
        { "Length", "Mass", "Temperature", "Area", "Volume", "Speed", "Time", "Data", "Energy", "Power", "Pressure", "Angle" };

    private static readonly Dictionary<string, (string Unit, double Factor)[]> ConvData = new()
    {
        ["Length"] = new[] { ("millimetre", 0.001), ("centimetre", 0.01), ("metre", 1.0), ("kilometre", 1000.0), ("inch", 0.0254), ("foot", 0.3048), ("yard", 0.9144), ("mile", 1609.344) },
        ["Mass"] = new[] { ("milligram", 1e-6), ("gram", 0.001), ("kilogram", 1.0), ("tonne", 1000.0), ("ounce", 0.0283495), ("pound", 0.453592), ("stone", 6.35029) },
        ["Area"] = new[] { ("cm²", 1e-4), ("m²", 1.0), ("km²", 1e6), ("in²", 0.00064516), ("ft²", 0.092903), ("acre", 4046.8564), ("hectare", 10000.0) },
        ["Volume"] = new[] { ("millilitre", 0.001), ("litre", 1.0), ("m³", 1000.0), ("teaspoon", 0.00492892), ("tablespoon", 0.0147868), ("cup", 0.24), ("pint (US)", 0.473176), ("gallon (US)", 3.78541) },
        ["Speed"] = new[] { ("m/s", 1.0), ("km/h", 0.2777778), ("mph", 0.44704), ("knot", 0.514444) },
        ["Time"] = new[] { ("millisecond", 0.001), ("second", 1.0), ("minute", 60.0), ("hour", 3600.0), ("day", 86400.0), ("week", 604800.0) },
        ["Data"] = new[] { ("bit", 0.125), ("byte", 1.0), ("kB", 1e3), ("MB", 1e6), ("GB", 1e9), ("TB", 1e12), ("KiB", 1024.0), ("MiB", 1048576.0), ("GiB", 1073741824.0) },
        ["Energy"] = new[] { ("joule", 1.0), ("kilojoule", 1000.0), ("calorie", 4.184), ("kcal", 4184.0), ("watt-hour", 3600.0), ("kWh", 3.6e6) },
        ["Power"] = new[] { ("watt", 1.0), ("kilowatt", 1000.0), ("megawatt", 1e6), ("horsepower", 745.7) },
        ["Pressure"] = new[] { ("pascal", 1.0), ("kPa", 1000.0), ("bar", 1e5), ("atm", 101325.0), ("psi", 6894.757), ("mmHg", 133.322) },
        ["Angle"] = new[] { ("degree", 1.0), ("radian", 57.29577951), ("gradian", 0.9), ("turn", 360.0) }
    };

    private static readonly string[] TempUnits = { "Celsius", "Fahrenheit", "Kelvin" };

    private void FillConvUnits()
    {
        if (ConvCat.SelectedItem is not string cat) return;
        string[] units = cat == "Temperature" ? TempUnits : ConvData[cat].Select(u => u.Unit).ToArray();
        ConvFrom.ItemsSource = units;
        ConvTo.ItemsSource = units;
        ConvFrom.SelectedIndex = 0;
        ConvTo.SelectedIndex = Math.Min(1, units.Length - 1);
    }

    private void ConvCat_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_calcReady) return;
        FillConvUnits();
        DoConvert();
    }

    private void Conv_Changed(object sender, object e)
    {
        if (!_calcReady) return;
        DoConvert();
    }

    private void ConvSwap_Click(object sender, RoutedEventArgs e)
    {
        (ConvFrom.SelectedIndex, ConvTo.SelectedIndex) = (ConvTo.SelectedIndex, ConvFrom.SelectedIndex);
        DoConvert();
    }

    private void DoConvert()
    {
        if (ConvCat.SelectedItem is not string cat ||
            ConvFrom.SelectedItem is not string fu ||
            ConvTo.SelectedItem is not string tu)
        {
            return;
        }
        var raw = ConvInput.Text.Trim();
        if (raw.Length == 0) { ConvResult.Text = ""; return; }
        if (!CalcEngine.TryEvaluate(raw, true, out double v, out _))
        {
            ConvResult.Text = "…";
            return;
        }

        double result;
        if (cat == "Temperature")
        {
            double c = fu switch
            {
                "Fahrenheit" => (v - 32) * 5 / 9,
                "Kelvin" => v - 273.15,
                _ => v
            };
            result = tu switch
            {
                "Fahrenheit" => c * 9 / 5 + 32,
                "Kelvin" => c + 273.15,
                _ => c
            };
        }
        else
        {
            var units = ConvData[cat];
            double f1 = units.First(u => u.Unit == fu).Factor;
            double f2 = units.First(u => u.Unit == tu).Factor;
            result = v * f1 / f2;
        }
        ConvResult.Text = $"= {result:G10} {tu}";
    }

    private async Task RenamePageFromTitleAsync()
    {
        var page = _curPage;   // the page the dialog is about, whatever is open when it closes (71.4)
        if (page == null) return;
        var name = await PromptAsync("Rename page", page.Name);
        if (name == null) return;
        PageWrites.SetName(page, name);
        BuildTree();
        if (_curNb != null && _curSec != null && _curPage != null)
            CrumbText.Text = $"{_curNb.Name} ▸ {_curSec.Name} ▸ {_curPage.Name}";
        _chromeBars?.SyncReadouts();   // the floating bar carries the page name now
        Surface.Refresh();
        ScheduleSave();
    }

    private async Task EditPageDateAsync()
    {
        var page = _curPage;   // as in RenamePageFromTitleAsync (71.4)
        if (page == null) return;
        var local = new DateTime(page.CreatedTicks, DateTimeKind.Utc).ToLocalTime();
        var datePick = new DatePicker { Date = new DateTimeOffset(local.Date) };
        var timePick = new TimePicker { Time = local.TimeOfDay, ClockIdentifier = "24HourClock" };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(datePick);
        panel.Children.Add(timePick);
        var dlg = new ContentDialog
        {
            Title = "Page date and time",
            Content = panel,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        var dt = datePick.Date.Date + timePick.Time;
        PageWrites.SetCreated(page, DateTime.SpecifyKind(dt, DateTimeKind.Local).ToUniversalTime().Ticks);
        Surface.Refresh();
        ScheduleSave();
    }

    private void Calc_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string token) return;
        CalcError.Text = "";
        switch (token)
        {
            case "C":
                CalcInput.Text = "";
                break;
            case "⌫":
                if (CalcInput.Text.Length > 0)
                    CalcInput.Text = CalcInput.Text[..^1];
                break;
            case "=":
                if (CalcModeName == "Programmer") ProgEvaluate();
                else CalcEvaluate();
                break;
            case "C₁": // programmer hex digit C
                CalcInput.Text += "C";
                break;
            case "±":
                CalcInput.Text = CalcInput.Text.StartsWith("-(") && CalcInput.Text.EndsWith(")")
                    ? CalcInput.Text[2..^1]
                    : (CalcInput.Text.Length > 0 ? $"-({CalcInput.Text})" : "-");
                break;
            default:
                CalcInput.Text += token;
                break;
        }
        if (token != "=") CalcInput.SelectionStart = CalcInput.Text.Length;
    }

    // ---- calculator upgrades (#47): Ans, memory, variables, live preview,
    //      persistent history with insert-onto-page ----
    private double? _calcAns;
    private double _calcMem;
    private readonly Dictionary<string, double> _calcVars = new();

    private static readonly HashSet<string> CalcReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "sin", "cos", "tan", "asin", "acos", "atan", "sinh", "cosh", "tanh",
        "log", "ln", "sqrt", "abs", "exp", "pi", "e", "ans", "mod", "floor", "ceil", "round"
    };

    // Substitutes Ans and user variables into the expression; a value directly
    // after a digit or ')' gets an implicit multiply so "3x" works.
    private string PrepCalcExpr(string expr)
    {
        if (_calcAns is double ans) expr = SubstIdent(expr, "Ans", ans);
        foreach (var kv in _calcVars.OrderByDescending(k => k.Key.Length))
            expr = SubstIdent(expr, kv.Key, kv.Value);
        return expr;
    }

    private static string SubstIdent(string input, string name, double value)
    {
        var lit = value.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);
        return System.Text.RegularExpressions.Regex.Replace(input,
            "(?<![A-Za-z_])" + System.Text.RegularExpressions.Regex.Escape(name) + "(?![A-Za-z0-9_])",
            m => (m.Index > 0 && (char.IsDigit(input[m.Index - 1]) || input[m.Index - 1] == ')') ? "*(" : "(") + lit + ")",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private void CalcEvaluate()
    {
        var expr = CalcInput.Text.Trim();
        if (expr.Length == 0) return;

        // variable assignment: name = expression
        var m = System.Text.RegularExpressions.Regex.Match(expr, @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)$");
        if (m.Success && !CalcReserved.Contains(m.Groups[1].Value))
        {
            if (CalcEngine.TryEvaluate(PrepCalcExpr(m.Groups[2].Value), CalcDeg.IsChecked == true, out double vv, out string verr))
            {
                _calcVars[m.Groups[1].Value] = vv;
                PersistCalcVars();
                _calcAns = vv;
                AddCalcHistory($"{m.Groups[1].Value} = {vv.ToString("G12")}");
                CalcInput.Text = "";
                CalcPreview.Text = "";
                RefreshCalcVars();
            }
            else CalcError.Text = verr;
            return;
        }

        if (CalcEngine.TryEvaluate(PrepCalcExpr(expr), CalcDeg.IsChecked == true, out double result, out string error))
        {
            // Invariant culture: the result is written back into CalcInput and
            // re-parsed by CalcEngine (which parses with '.'). On a tr-TR machine
            // the default ToString yields "0,125", which then fails to re-evaluate.
            string res = result.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);
            _calcAns = result;
            AddCalcHistory($"{expr} = {res}");
            CalcInput.Text = res;
            CalcInput.SelectionStart = CalcInput.Text.Length;
            CalcPreview.Text = "";
        }
        else
        {
            CalcError.Text = error;
        }
    }

    private void AddCalcHistory(string entry)
    {
        _library.CalcHistory.Insert(0, entry);
        if (_library.CalcHistory.Count > 60) _library.CalcHistory.RemoveAt(_library.CalcHistory.Count - 1);
        RefreshCalcHistory();
        ScheduleSave();
    }

    private void RefreshCalcHistory()
    {
        CalcHistory.ItemsSource = null;
        CalcHistory.Items.Clear();
        foreach (var entry in _library.CalcHistory)
        {
            var g = new Grid { Tag = entry };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tbx = new TextBlock { Text = entry, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var ins = new Button
            {
                Content = new TextBlock { Text = "↳", FontSize = 12 },
                Padding = new Thickness(6, 0, 6, 0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(ins, "Insert onto the page");
            var entryCopy = entry;
            ins.Click += (_, _) =>
            {
                var centre = Surface.ScreenToWorld(new Point(Surface.ActualWidth / 2, Surface.ActualHeight / 2));
                if (Surface.AddTextElement(centre.X - 120, centre.Y - 14, 320,
                        PlainToRtf(entryCopy, _library.DefaultFont, (float)_library.DefaultFontSize, ContrastHexForPage())))
                    ShowStatus("Inserted onto the page.");   // §58.11 R1: else the refusal is up
            };
            Grid.SetColumn(tbx, 0);
            Grid.SetColumn(ins, 1);
            g.Children.Add(tbx);
            g.Children.Add(ins);
            CalcHistory.Items.Add(g);
        }
    }

    // Variables survive restarts via the library (#A7). Values round-trip in
    // invariant culture — same "0,125" pitfall as CalcEvaluate's result field.
    private void PersistCalcVars()
    {
        _library.CalcVars = _calcVars
            .Select(kv => $"{kv.Key}={kv.Value.ToString("G12", System.Globalization.CultureInfo.InvariantCulture)}")
            .ToList();
        ScheduleSave();
    }

    private void RestoreCalcVars()
    {
        foreach (var entry in _library.CalcVars)
        {
            var parts = entry.Split('=', 2);
            if (parts.Length == 2 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double v))
                _calcVars[parts[0]] = v;
        }
        if (_calcVars.Count > 0) RefreshCalcVars();
    }

    private void RefreshCalcVars()
    {
        CalcVarsPanel.Children.Clear();
        foreach (var kv in _calcVars.OrderBy(k => k.Key))
        {
            var chip = new Button { Content = $"{kv.Key} = {kv.Value:G6}", FontSize = 11, Padding = new Thickness(6, 2, 6, 2) };
            ToolTipService.SetToolTip(chip, "Tap to insert into the expression · right-click to remove");
            var name = kv.Key;
            chip.Click += (_, _) =>
            {
                CalcInput.Text += name;
                CalcInput.SelectionStart = CalcInput.Text.Length;
            };
            var fly = new MenuFlyout();
            var rm = new MenuFlyoutItem { Text = "Remove " + name };
            rm.Click += (_, _) => { _calcVars.Remove(name); PersistCalcVars(); RefreshCalcVars(); };
            fly.Items.Add(rm);
            chip.ContextFlyout = fly;
            CalcVarsPanel.Children.Add(chip);
        }
        CalcVarsPanel.Visibility = _calcVars.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CalcInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        CalcError.Text = "";
        if (CalcModeName == "Programmer") { CalcPreview.Text = ""; return; }
        var txt = CalcInput.Text.Trim();
        if (txt.Length == 0) { CalcPreview.Text = ""; return; }
        var m = System.Text.RegularExpressions.Regex.Match(txt, @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)$");
        var expr = m.Success && !CalcReserved.Contains(m.Groups[1].Value) ? m.Groups[2].Value : txt;
        CalcPreview.Text = CalcEngine.TryEvaluate(PrepCalcExpr(expr), CalcDeg.IsChecked == true, out double v, out _)
            ? "= " + v.ToString("G12")
            : "";
    }

    private void CalcAns_Click(object sender, RoutedEventArgs e)
    {
        CalcInput.Text += "Ans";
        CalcInput.SelectionStart = CalcInput.Text.Length;
    }

    private void CalcMemClear_Click(object sender, RoutedEventArgs e) { _calcMem = 0; ShowStatus("Memory cleared."); }

    private void CalcMemRecall_Click(object sender, RoutedEventArgs e)
    {
        CalcInput.Text += _calcMem.ToString("G12", System.Globalization.CultureInfo.InvariantCulture);
        CalcInput.SelectionStart = CalcInput.Text.Length;
    }

    private void CalcMemPlus_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentCalcValue() is double v) { _calcMem += v; ShowStatus($"M = {_calcMem:G12}"); }
    }

    private void CalcMemMinus_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentCalcValue() is double v) { _calcMem -= v; ShowStatus($"M = {_calcMem:G12}"); }
    }

    private double? CurrentCalcValue()
    {
        var txt = CalcInput.Text.Trim();
        if (txt.Length > 0 && CalcEngine.TryEvaluate(PrepCalcExpr(txt), CalcDeg.IsChecked == true, out double v, out _)) return v;
        return _calcAns;
    }

    private void CalcInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            CalcEvaluate();
            e.Handled = true;
        }
    }

    private bool TextBoxFocused =>
        Surface.ActiveTextBox != null && Surface.ActiveTextBox.FocusState != FocusState.Unfocused;

    /// <summary>Decides "the user is typing" from real keyboard focus (any live
    /// canvas editor, including a cell whose ActiveTextBox was cleared by
    /// Select this row/column, or any shell text input), not only ActiveTextBox.</summary>
    private bool AnyTextInputFocused =>
        TableOps.IsUserTypingInTextBox(TextBoxFocused, Surface.HasFocusedTextBox, OtherTextInputFocused);

    /// <summary>§59.35 / §59.37: a text control that is not the active canvas
    /// box has the keyboard - Settings, the calculator, the chat. It pastes
    /// into itself; Ctrl+V must not also paste onto the canvas by any route
    /// (<see cref="PasteRoute.ForAccelerator"/>). A canvas box that has the
    /// focus without being the active box counts here too: its own Paste event
    /// (<see cref="OnTextBoxPaste"/>) is then the one paste.</summary>
    private bool OtherTextInputFocused
    {
        get
        {
            try { return FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox; }
            catch { return false; }
        }
    }

    private async void CopyAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AnyTextInputFocused) { args.Handled = false; return; } // text box keeps its own Ctrl+C
        Surface.CommitActiveSelection();
        if (Surface.HasCanvasSelection)
        {
            // round 8 (59.58): Handled BEFORE the first await. Set afterwards (as it was) it is set
            // after the handler has returned, so the key press stayed unhandled and was processed a
            // second time - two copies, two pushes, the older one superseded (screen run 30 step 6).
            args.Handled = true;
            if (!Surface.CopySelection()) return;   // save-flush: a copy that did not happen (failed guarded flush) says so itself
            var pushed = await PushSelectionToClipboardAsync();
            if (pushed == PushOutcome.Landed) ShowStatus("Copied.");
            else if (pushed == PushOutcome.Failed) ShowProblem(ClipboardBusyCopy);
        }
        else args.Handled = false;
    }

    private async void CutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (AnyTextInputFocused) { args.Handled = false; return; }
        Surface.CommitActiveSelection();
        if (Surface.HasCanvasSelection)
        {
            args.Handled = true;   // round 8 (59.58): before the first await, see CopyAccel_Invoked
            if (!Surface.CopySelection()) return;   // save-flush: a copy that did not happen (failed guarded flush) says so itself
            var cutTarget = Surface.CaptureCutTarget();   // round 10 (59.68): WHAT was copied, by identity, now
            string? cutToken = InkSurface.CanvasClipboardToken;
            // §59.45 / round 8 (59.58): a cut whose copy did not LAND is not made - nothing could
            // paste the ink back, so deleting it would lose it. ClipboardFlow.CutAsync deletes only
            // after PushOutcome.Landed: not on a failed push, and not on a push a newer copy superseded.
            // Round 10 (59.68): and it deletes exactly cutTarget, not whatever is selected by then.
            // save-flush: DeleteCutTarget stops (false, and the flush's own notice) when a text box cannot be flushed
            var cut = await ClipboardFlow.CutAsync(PushSelectionToClipboardAsync, () => cutToken == InkSurface.CanvasClipboardToken, () => Surface.DeleteCutTarget(cutTarget));
            if (cut == CutResult.Cut) ShowStatus("Cut.");
            else if (cut == CutResult.NotCut) ShowProblem(ClipboardBusyCut);
            else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);
        }
        else args.Handled = false;
    }

    // §59.4 / §59.10 (TODO 8.20): what the clipboard holds, read synchronously -
    // the box's Paste event must decide before its first await. RTF and HTML
    // are read so that rich text from Word or a browser keeps its own
    // formatting instead of being converted from its plain form.
    private static ClipboardShape ReadClipboardShape() => ReadClipboardShapeChecked().Shape;

    // round 9 (59.64): whether the clipboard can be opened tells a clipboard another program holds
    // from one that is empty. Opened and closed at once; the owner is the current task.
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetOpenClipboardWindow();

    /// <summary>Round 10 (59.68): Quill's main window, set once in the constructor. Zero when it
    /// could not be read - the probe then says "opens" and never falls back to NULL.</summary>
    private static IntPtr _clipboardOwner;

    /// <summary>ROUND 9 (59.64), the window made Quill's OWN in ROUND 10 (59.68): true when the
    /// clipboard opens (nobody holds it). It opens with Quill's window, never NULL: on this Windows
    /// build an <c>OpenClipboard(NULL)</c> is granted while another program holds the clipboard
    /// with <c>OpenClipboard(NULL)</c>, and the probe's close then ended that program's session
    /// (the round 9 recheck, measured without Quill). A session this probe did not open is never
    /// closed (<see cref="ClipboardFlow.ProbeOpens"/>). A probe that cannot run says "opens": it
    /// must not turn every empty clipboard into a busy one.</summary>
    private static bool ClipboardOpens()
    {
        try { return ClipboardFlow.ProbeOpens(_clipboardOwner, GetOpenClipboardWindow, OpenClipboard, CloseClipboard); }
        catch { return true; }
    }

    /// <summary>One look through the WinRT clipboard view: what it holds, and whether reading it threw.</summary>
    private static ClipboardLook LookAtClipboard()
    {
        bool hasBitmap = false, hasText = false, hasRtf = false, hasHtml = false, hasMark = false, threw = false;
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            hasBitmap = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap);
            hasText = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text);
            hasRtf = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Rtf);
            hasHtml = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Html);
            // §59.35: Quill's own canvas-copy mark is on the clipboard (presence only)
            hasMark = content.Contains(CanvasCopyMark.Format);
        }
        catch { threw = true; }
        return new ClipboardLook(
            new ClipboardShape(hasBitmap, hasText, InkSurface.HasCanvasClipboard, hasRtf, hasHtml, hasMark), threw);
    }

    /// <summary>ROUND 8 (59.58), told apart differently in ROUND 9 (59.64): the same read, told
    /// apart from "nothing there" by what actually failed. A look that THREW, or a clipboard that
    /// holds nothing Quill can use and WILL NOT OPEN, is a clipboard another program holds and
    /// comes back <c>Failed</c> (<see cref="ClipboardFlow.ReadChecked"/>); one that opens and holds
    /// nothing usable is empty. It used to come back as an empty shape, and Ctrl+V answered
    /// "Nothing to paste." at once, before any retry (screen run 30 step 6 b and c); round 8's
    /// count of formats then called an emptied-by-Clear() clipboard held (run 31 step 2 e).</summary>
    private static (ClipboardShape Shape, bool Failed) ReadClipboardShapeChecked()
        => ClipboardFlow.ReadChecked(LookAtClipboard, ClipboardOpens);

    /// <summary>§59.4 (TODO 8.20): ONE CTRL+V, ONE PASTE. The decision is
    /// <see cref="PasteRoute.ForAccelerator"/>. With a text box focused this
    /// does NOTHING: the RichEditBox pastes on its own whatever this handler
    /// says (the old code set Handled and pasted a second time, which is the
    /// double paste run 26 saw and the owner confirmed), so the box's own
    /// Paste event, <see cref="OnTextBoxPaste"/>, is the one owner.</summary>
    private void PasteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // round 10 (59.68): a copy still being written lands first (bounded), then the paste reads
        // the clipboard. Only a paste this window owns: a box or another text control pastes itself.
        if (PasteRoute.WaitsForCopy(CopyIsLanding, TextBoxFocused, OtherTextInputFocused))
        {
            args.Handled = true;
            _ = PasteAfterCopyAsync();
            return;
        }
        var read = ReadClipboardShapeChecked();
        args.Handled = RunAcceleratorPaste(read.Shape, read.Failed);
    }

    /// <summary>The window's Ctrl+V, once the clipboard's shape is known (or known to
    /// be unreadable, round 8). True when this handler owns the key press. The
    /// decision is <see cref="PasteRoute.ForAccelerator"/>; nothing is inserted here.</summary>
    private bool RunAcceleratorPaste(ClipboardShape clip, bool readFailed)
    {
        switch (PasteRoute.ForAccelerator(TextBoxFocused, Surface.HasPendingText, clip, OtherTextInputFocused, readFailed))
        {
            case PasteAction.RetryRead:
                // round 8 (59.58): the clipboard could not be read. NOT "Nothing to paste.": the
                // whole read is tried again with the bounded backoff, and a clipboard that stays
                // held says so. The key press is ours meanwhile.
                _ = PasteAfterBusyClipboardAsync();
                return true;
            case PasteAction.CanvasImage:
                // no box focused: images become resizable canvas objects
                _ = PasteImageAsync(null, clip.HasCanvasMark);
                return true;
            case PasteAction.TextIntoBox:
                // A blinking Text caret is not yet a focused box, but paste must
                // still land there — materialise it and paste into it (#5, VERY
                // IMPORTANT). No box has the key, so nothing else pastes.
                _ = PasteTextIntoBoxAsync(null, clip, plain: false);
                return true;
            case PasteAction.TextIntoNewBox:
                // §59.35 (owner's ruling): text from elsewhere, no box, no caret:
                // a NEW box at the pointer (the view centre if it is off the
                // page). Quill's old canvas copy is not pasted over it.
                _ = PasteTextIntoBoxAsync(null, clip, plain: false, PasteRoute.NewBoxAt(null, Surface.PointerWorld, Surface.ViewCentreWorld));
                return true;
            case PasteAction.NothingToPaste:
                // §59.37: no box, no other text control, nothing pasteable:
                // the words the canvas menu's Paste says for the same clipboard.
                ShowStatus("Nothing to paste.");
                return true;
            default:
                // LeaveToBox and NotMine: not this handler's paste (NotMine
                // is also another text control owning the key, §59.37)
                return false;
        }
    }

    /// <summary>Round 8 (59.58): Ctrl+V's read, tried again. A second key press while this
    /// runs is swallowed (it would paste a second time once the clipboard opened).</summary>
    private bool _pasteRetrying;

    private async Task PasteAfterBusyClipboardAsync()
    {
        if (_pasteRetrying) return;
        _pasteRetrying = true;
        try
        {
            var read = await ClipboardFlow.ReadWithRetryAsync(ReadClipboardShapeChecked, Task.Delay);
            if (read.Failed) { ShowProblem(ClipboardBusyPaste); return; }
            RunAcceleratorPaste(read.Value, false);
        }
        finally { _pasteRetrying = false; }
    }

    /// <summary>Round 10 (59.68): Ctrl+V pressed while a copy is still being written. Waits for the
    /// copy (at most <see cref="ClipboardFlow.CopyWaitMs"/>), reads the clipboard once, and then
    /// routes as Ctrl+V always does. A second key press meanwhile is swallowed (it would paste a
    /// second time); the guard is released before the routing, which sets its own if it must retry.</summary>
    private async Task PasteAfterCopyAsync()
    {
        if (_pasteRetrying) return;
        _pasteRetrying = true;
        (ClipboardShape Shape, bool Failed) read;
        try
        {
            await ClipboardFlow.WaitForCopyAsync(_copyInFlight, ClipboardFlow.CopyWaitMs, Task.Delay);
            read = ReadClipboardShapeChecked();
        }
        finally { _pasteRetrying = false; }
        RunAcceleratorPaste(read.Shape, read.Failed);
    }

    /// <summary>§59.10: one claim per key press, shared by the box's Paste
    /// event and the plain-paste accelerator.</summary>
    private readonly PasteOnce _pasteOnce = new();

    /// <summary>§59.10: is the paste-as-plain-text chord (Ctrl+Shift+V unless
    /// the user rebound it) held right now? Read from the keyboard state, so it
    /// is right whichever handler of the key press runs first.</summary>
    private bool PlainPasteChordHeld()
    {
        try
        {
            var down = Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool Down(VKey k) => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k) & down) == down;
            var mods = VMod.None;
            if (Down(VKey.Control)) mods |= VMod.Control;
            if (Down(VKey.Shift)) mods |= VMod.Shift;
            if (Down(VKey.Menu)) mods |= VMod.Menu;
            foreach (var b in EffectiveBinds(KeyPresetId(_library.KeyPreset)))
                if (b.Id == "PastePlain" && PasteRoute.ChordHeld(Down(b.Key), (int)b.Mods, (int)mods))
                    return true;
        }
        catch { }
        return false;
    }

    /// <summary>§59.4 / §59.10 (TODO 8.20): the focused box's own Paste event -
    /// raised before anything is inserted, for Ctrl+V, Shift+Insert, the box's
    /// context menu, and Ctrl+Shift+V if the box treats that as a paste. The
    /// decision is <see cref="PasteRoute.ForBoxPasteEvent"/>; <c>Handled</c> is
    /// set, before any await, whenever this handler does the paste itself or
    /// the key press has already pasted, and then the box's own paste does not
    /// run.</summary>
    private void OnTextBoxPaste(RichEditBox box, TextControlPasteEventArgs e)
    {
        var clip = ReadClipboardShape();
        bool plain = PlainPasteChordHeld();
        bool fresh = _pasteOnce.TryClaim(Environment.TickCount64);
        switch (PasteRoute.ForBoxPasteEvent(clip, fresh, plain))
        {
            case PasteAction.CanvasImage:
                e.Handled = true;
                _ = PasteImageAsync(null, clip.HasCanvasMark);
                return;
            case PasteAction.TextIntoBox:
                e.Handled = true;
                _ = PasteTextIntoBoxAsync(box, clip, plain);
                return;
            case PasteAction.Swallow:
                e.Handled = true;       // this key press already pasted
                return;
            default:
                return;   // BoxDefault: the box's own paste runs, once
        }
    }

    /// <summary>§59.4 / §59.10 / §59.19: THE one place clipboard text goes into
    /// a box. Null target: the pending Text caret is materialised AFTER the
    /// clipboard read, so the key that asked for it has finished routing
    /// first. <see cref="PasteRoute.ForText"/> chooses the format and
    /// <see cref="BoxPaste.Insert"/> inserts it, once - RTF with its own
    /// formatting, markdown converted (a block on lines of its own, the
    /// caret's look put back), anything else as words in the box's own format.
    /// §59.19: Quill no longer calls <c>Selection.Paste</c>, which took a
    /// clipboard's bitmap over its text; tools/PasteEngineProof runs
    /// <c>BoxPaste</c> against the engine.</summary>
    private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)
    {
        string? text = null, rtf = null;
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
                text = await content.GetTextAsync();
            if (!plain && clip.HasRtf && content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Rtf))
                rtf = await content.GetRtfAsync();
        }
        catch { }

        // a pending Text caret becomes the paste target (#5-batch4). §59.35:
        // with no caret and a point (text from elsewhere, no box), a NEW box
        // there, made the way the Text tool makes one. §59.46: a point wins over
        // a pending caret - the canvas menu is the only route that passes one,
        // and a right-click removes the caret before the menu opens (screen run
        // 29, steps 18 and E4), so no caret is pending when it does.
        bool madeHere = false;
        if (target == null)
        {
            if (text == null)
            {
                if (newBoxAt != null) ShowProblem("Could not paste that text.");
                return;
            }
            target = newBoxAt is { } at ? Surface.SpawnTextBoxAt(at)
                   : Surface.HasPendingText ? Surface.MaterializePendingText() : null;
            if (target == null) return;   // §58.11 R1 refused it, and said so
            madeHere = true;
            // §59.42: the box is a moment old and has not been through its
            // template; the paste goes in after it has (an existing box's
            // heading is 20 pt, a new box's was 12).
            await Surface.WhenBoxLoadedAsync(target);
            if (!Surface.IsLiveTextBox(target)) return;
        }

        var done = BoxPaste.Insert(target.Document, PasteRoute.ForText(text, clip, plain), text, rtf,
                                   _library.DefaultFont, _library.DefaultFontSize);
        // §59.42: a box this paste made is taken off whole by the one Ctrl+Z.
        if (madeHere && done != BoxPasteOutcome.Nothing) Surface.NotePastedNewBox(target);
        if (done != BoxPasteOutcome.Nothing) ScheduleSave();
        if (done == BoxPasteOutcome.Markdown) ShowStatus("Markdown pasted as rich text.");
        // §59.19 (round 4): nothing went in - no words, an RTF that was not
        // RTF or inserted nothing and no words beside it - is always said.
        else if (done == BoxPasteOutcome.Nothing) ShowProblem("Could not paste that text.");
    }

    /// <summary>CONCEPTS-REF 16.2's paperclip. The bar offers it only when the
    /// subject IS a single attachment, so the guard here is the second line of
    /// defence rather than the first - the surface having re-published in the
    /// time it took the user to pick a file is exactly the case it catches.
    ///
    /// <para>The chosen file is COPIED into the library's own assets folder, not
    /// referenced where it sits. Every other image route in this window does the
    /// same, and for the same reason: a page that pointed at a file on the
    /// desktop would go blank the day the user tidied up.</para></summary>
    private async Task ReplaceAttachmentAsync()
    {
        var shape = Surface.SelectedAttachment;
        if (shape == null) { ShowStatus("Select an attachment to replace it."); return; }
        try
        {
            var file = await PickOpenFileAsync(new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" });
            if (file == null) return;
            // Re-read the subject AFTER the picker: it is modal, and anything from
            // an undo to a page switch can have happened behind it.
            shape = Surface.SelectedAttachment;
            if (shape == null) { ShowStatus("That attachment is no longer selected."); return; }

            uint pw, ph;
            using (var stream = await file.OpenReadAsync())
            {
                var decoder = await BitmapDecoder.CreateAsync(stream);
                pw = decoder.PixelWidth;
                ph = decoder.PixelHeight;
            }

            var dir = System.IO.Path.Combine(LibraryStore.Dir, "assets");
            Directory.CreateDirectory(dir);
            string ext = System.IO.Path.GetExtension(file.Path);
            if (string.IsNullOrEmpty(ext)) ext = ".png";
            var path = System.IO.Path.Combine(dir, $"{Guid.NewGuid():N}{ext}");
            System.IO.File.Copy(file.Path, path, overwrite: false);

            Surface.ReplaceAttachmentImage(shape, path, pw, ph);
            ShowStatus("Attachment replaced — Ctrl+Z puts the old one back.");
        }
        catch
        {
            ShowProblem("Could not replace that attachment.");
        }
    }

    /// <summary>The command palette's "paste image": no key press routed it, so the shape is read
    /// here. A shape that could not be read is treated as having seen the mark (the mark is then
    /// read with the retries, and a clipboard that stays held says so).</summary>
    private void PasteImageFromCommand() => _ = PasteImageFromCommandAsync();

    /// <summary>Round 10 (59.68): a copy still being written lands first (bounded); the shape is
    /// read after it.</summary>
    private async Task PasteImageFromCommandAsync()
    {
        if (CopyIsLanding) await ClipboardFlow.WaitForCopyAsync(_copyInFlight, ClipboardFlow.CopyWaitMs, Task.Delay);
        var read = ReadClipboardShapeChecked();
        await PasteImageAsync(null, read.Failed || read.Shape.HasCanvasMark);
    }

    /// <summary>Every route's image answer (<see cref="PasteAction.CanvasImage"/>)
    /// lands here. §59.19 (older bug): when the clipboard holds Quill's own
    /// current canvas copy, the canvas clipboard - editable ink and shapes -
    /// is pasted where the image would have gone (<see cref="PasteRoute.ForImage"/>);
    /// any other picture is a picture. Round 8 (59.58): the answer is
    /// <see cref="ClipboardFlow.ImageAnswerAsync"/>, which reads the mark with the
    /// bounded retries and says BUSY, not "a picture", when it stays unreadable.</summary>
    private async Task PasteImageAsync(System.Numerics.Vector2? worldTopLeft, bool shapeSawMark)
    {
        try
        {
            // §59.45: <paramref name="shapeSawMark"/> is whether the routing key press's own shape
            // read saw the mark (the same moment).
            var answer = await ClipboardFlow.ImageAnswerAsync(shapeSawMark, InkSurface.HasCanvasClipboard, ReadMarkOnceAsync, Task.Delay);
            if (answer == ClipboardFlow.ImageAnswer.Busy) { ShowProblem(ClipboardBusyPaste); return; }
            if (answer == ClipboardFlow.ImageAnswer.CanvasInk)
            {
                bool pasted = worldTopLeft is { } at ? Surface.PasteCanvasAt(at) : Surface.PasteCanvasAtViewCenter();
                if (pasted) ShowStatus("Pasted.");
                return;
            }
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))
            {
                ShowStatus("Clipboard has no image to paste.");
                return;
            }
            // §58.11 R1: an image lands on the active layer. Refused here,
            // before a file is written into the library's assets for it.
            if (!Surface.CanCreateOnActiveLayer()) return;
            var streamRef = await content.GetBitmapAsync();
            using var stream = await streamRef.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var software = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

            var dir = System.IO.Path.Combine(LibraryStore.Dir, "assets");
            Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, $"{Guid.NewGuid():N}.png");
            using (var outStream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(
                    BitmapEncoder.PngEncoderId, outStream.AsRandomAccessStream());
                encoder.SetSoftwareBitmap(software);
                await encoder.FlushAsync();
            }

            if (worldTopLeft is { } tl)
            {
                // pasted via the context menu at a specific point
                if (!Surface.InsertImageAt(path, decoder.PixelWidth, decoder.PixelHeight, tl)) return;   // §58.11 R1
            }
            else
            {
                // Insert first so the image can consume a pending text caret as its
                // position, then switch to Pen so pen and touch behave as normal,
                // but keep the mouse in Auto/Move mode to allow mouse dragging.
                if (!Surface.InsertImage(path, decoder.PixelWidth, decoder.PixelHeight)) return;   // §58.11 R1
                SelectTool("Pen");
                if (Surface.MouseMode == MouseMode.Grab)
                {
                    SetMouseMode(MouseMode.Auto);
                }
            }
            ShowStatus("Image pasted — drag it with the mouse to move, drag a corner to resize.");
        }
        catch
        {
            ShowProblem("Could not paste that image.");
        }
    }

    private void CalcHistory_Click(object sender, ItemClickEventArgs e)
    {
        // rows are Grids carrying the entry text in Tag (#47)
        var entry = (e.ClickedItem as FrameworkElement)?.Tag as string ?? e.ClickedItem as string;
        if (entry == null) return;
        int idx = entry.LastIndexOf("= ", StringComparison.Ordinal);
        if (idx >= 0) CalcInput.Text += entry[(idx + 2)..];
        CalcInput.SelectionStart = CalcInput.Text.Length;
    }

    // =======================================================================
    // Export
    // =======================================================================
    private async Task<(byte[] Pixels, int Width, int Height)?> CaptureViewportAsync()
    {
        try
        {
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(Surface);
            var buffer = await rtb.GetPixelsAsync();
            return (buffer.ToArray(), rtb.PixelWidth, rtb.PixelHeight);
        }
        catch
        {
            ShowProblem("Could not capture the page. Try again.");
            return null;
        }
    }

    // Export the WHOLE page (#13): fit all content into the viewport, render, then
    // restore the user's original view.
    private async Task<(byte[] Pixels, int Width, int Height)?> CapturePageAsync()
    {
        var saved = Surface.GetView();
        try
        {
            // drop text focus so a focused box's grip/handles aren't captured
            if (Surface.ActiveTextBox != null) ExportBtn.Focus(FocusState.Programmatic);
            Surface.FitToContent(28);
            await Task.Delay(110); // let the Win2D canvas + text layer re-render
            return await CaptureViewportAsync();
        }
        finally
        {
            Surface.SetView(saved.Offset, saved.Zoom);
        }
    }

    private async Task<StorageFile?> PickSaveFileAsync(string extension, string typeName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = _curPage?.Name ?? "page"
        };
        picker.FileTypeChoices.Add(typeName, new List<string> { extension });
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return await picker.PickSaveFileAsync();
    }

    private async void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        var pageId = _curPage?.Id ?? Guid.Empty;
        bool flushOk = TryFlushSurfaceTexts("export PNG", notify: false);
        var capture = await CapturePageAsync();
        if (capture == null) { NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true); return; }
        var file = await PickSaveFileAsync(".png", "PNG image");
        if (file == null) { NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true); return; }

        NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
        try
        {
            using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)capture.Value.Width, (uint)capture.Value.Height,
                96, 96, capture.Value.Pixels);
            await encoder.FlushAsync();
            ShowStatus($"Exported {file.Name}");
        }
        catch
        {
            ShowProblem("Could not save the PNG. Check the location and try again.");
        }
    }

    // =======================================================================
    // Lecture audio recording and playback (#roadmap: audio recording)
    // =======================================================================
    // Round 8 (OWNER RULING 2026-11-10). A page switch ends the take, whatever phase it is in: it asks the machine's ONE idempotent stop
    // (RequestStop), so two quick switches, a switch during a Stop, a switch during a start and the export's repeated switches never run a
    // second platform stop (audit F1, F2). Everything below belongs to the page on screen NOW: each await is followed by the epoch check,
    // so an older call can never set a newer page's player or tick (audit F8), and the record button, the dot, the live tick and the timer
    // are written by Render alone.
    private int _audioSyncEpoch;
    private long? _playbackTicks;   // the page's recording's start tick, for the ink filter while it plays (0 = unknown = none)
    // CONCEPTS-REF 77: a recording that was continued has several parts
    private AudioTimeline? _audioTimeline;   // where the ink sits on them
    private int _missingAudioParts;          // how many of them cannot be played now
    private TimeSpan _recordFrom;            // how long the page's recording was when Record was pressed: the clock goes on from there

    private static string AudioDir => System.IO.Path.Combine(LibraryStore.Dir, "audio");

    private async void SyncAudioPlaybackStateForCurrentPage()
    {
        int epoch = ++_audioSyncEpoch;
        // OWNER RULING 2026-11-11: a USER page switch asks the machine's one stop; an export's programmatic visit (the loops hold a
        // BeginProgrammaticVisits scope) asks nothing, and while a take is live the player and the recorder's UI are left exactly as they are.
        // Round 9 (review R1): a "switch" to the page the take is ON (gallery Continue, the page's own chip, a tree click on the current page,
        // the command list's Open of the same page) is not leaving the page: the machine is told which page is shown and asks nothing.
        var stop = _rec.PageVisit(_curPage);
        if (stop != null)
        {
            await stop;
            if (epoch != _audioSyncEpoch) return;
        }
        if (_rec.VisitLeavesTake(_curPage)) return;
        _audioPlayer.Pause();
        _audioPlayer.Close();

        Surface.AudioPlayheadPosition = null;
        _playbackTicks = null;
        _audioTimeline = null;
        _missingAudioParts = 0;
        _rec.Refresh();

        var parts = _curPage == null ? new List<AudioPart>() : PageAudio.Of(_curPage);
        var files = parts.Select(p => PageAudio.Find(p, AudioDir)).ToList();
        if (files.Any(f => f != null))
        {
            try
            {
                var lengths = await _audioPlayer.OpenAsync(files.OfType<string>().ToList());
                if (epoch != _audioSyncEpoch) return;
                AudioPlayBtn.IsEnabled = true;
                AudioSlider.IsEnabled = true;
                AudioSpeedBtn.IsEnabled = true;
                AudioSaveBtn.IsEnabled = true;
                if (_rec.Phase == TakePhase.Idle) AudioTimeText.Text = "0:00";
                // 0 = the start tick is unknown (a take re-attached at load, finding
                // 11): no ink sync, which is NOT the same as ink synced to tick zero
                // (every stroke would read as "in the future" and be hidden on playback).
                (_audioTimeline, _missingAudioParts) = Quill.Services.AudioTimeline.Of(parts, files, lengths);
                _playbackTicks = _audioTimeline?.FirstStartTicks;
                _rec.Refresh();
            }
            catch (OperationCanceledException) { return; }
            catch
            {
                if (epoch != _audioSyncEpoch) return;
                AudioPlayBtn.IsEnabled = false;
                AudioSlider.IsEnabled = false;
                AudioSpeedBtn.IsEnabled = false;
                AudioSaveBtn.IsEnabled = false;
                if (_rec.Phase == TakePhase.Idle) AudioTimeText.Text = "0:00";
            }
        }
        else
        {
            AudioPlayBtn.IsEnabled = false;
            AudioSlider.IsEnabled = false;
            AudioSpeedBtn.IsEnabled = false;
            AudioSaveBtn.IsEnabled = false;
            if (_rec.Phase == TakePhase.Idle) AudioTimeText.Text = "0:00";
        }
        AudioPlayIcon.Glyph = "\uE768"; // Play icon
        ResetAudioSlider();
        AudioSpeedBtn.Content = "1.0x";
    }

    /// <summary>The slider back to the start without its handler, which would put the playhead at 0:00 and so hide the page's ink.</summary>
    private void ResetAudioSlider()
    {
        _updatingAudioSlider = true;
        try { AudioSlider.Value = 0; }
        finally { _updatingAudioSlider = false; }
    }

    private void UpdateAudioPlayerPosition(TimeSpan position)
    {
        if (_updatingAudioSlider || _rec.Phase != TakePhase.Idle) return;   // a late tick must not hide the ink of a recording that has begun
        _updatingAudioSlider = true;
        try
        {
            var duration = _audioPlayer.Duration;
            if (duration.TotalSeconds > 0)
            {
                AudioSlider.Value = (position.TotalSeconds / duration.TotalSeconds) * 100.0;
            }
            AudioTimeText.Text = TakeWords.Clock(position);

            // Sync with InkSurface drawing!
            Surface.AudioPlayheadPosition = position;
            Surface.Refresh(); // Redraw canvas
        }
        finally
        {
            _updatingAudioSlider = false;
        }
    }

    private void SeekAudioToStroke(PenStroke stroke)
    {
        if (_curPage == null || _audioTimeline == null || _rec.Phase != TakePhase.Idle) return;   // never sound into an open microphone
        _audioPlayer.SeekTo(TimeSpan.FromTicks(Math.Max(0, _audioTimeline.OffsetOf(stroke.CreatedTicks))));
        if (!_audioPlayer.IsPlaying)
        {
            _audioPlayer.Play();
            AudioPlayIcon.Glyph = "\uE71A"; // Pause icon
        }
    }

    /// <summary>The Record button, the dial's record cell and the Quill dropdown all land here. Round 8 (OWNER RULING 2026-11-10): the toggle's
    /// own state is IGNORED; the take state machine decides what a press means (Idle: begin; Starting or Recording: stop, and a stop pressed
    /// during a start wins; a stop already running: say so and begin nothing), and <see cref="RenderRecorder"/> sets the button from the
    /// machine's state afterwards. A new take ALWAYS goes to a new file: the page's existing recording is never opened for writing.
    /// CONCEPTS-REF 77 (OWNER RULING 2026-11-25): on a page that has a recording the take continues it, and the clock goes on from its end.</summary>
    private async void AudioRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_rec.Phase == TakePhase.Idle)
        {
            _recordFrom = _audioPlayer.IsOpen ? _audioPlayer.Duration : TimeSpan.Zero;
            _audioPlayer.Pause();
            Surface.AudioPlayheadPosition = null;   // paused in the middle, the playhead would hide the ink written from now on
            AudioPlayIcon.Glyph = "\uE768"; // Play icon
            ResetAudioSlider();
        }
        try { await _rec.Press(_curPage); }
        catch (Exception ex) { ShowProblem($"Failed to start recording: {ex.Message}"); _rec.Refresh(); }
    }

    /// <summary>Round 8: the machine and what it needs from the window. The audio folder is created inside PathFor (a folder that cannot be
    /// created is a failed start with a status line, audit F6); the take's page is taken at the press, with its file (K62).</summary>
    private TakeMachine CreateTakeMachine()
    {
        return new TakeMachine(_audioRecorder, new TakeHost
        {
            PathFor = (page, inUse) =>
            {
                var dir = AudioDir;
                Directory.CreateDirectory(dir);
                // round 9: never a file an earlier take may still write to
                return PageAudio.Of(page).Count > 0
                    ? Quill.Services.AudioRecorder.NextPartPath(dir, page.Id, DateTime.Now, inUse)
                    : Quill.Services.AudioRecorder.NextTakePath(dir, page.Id, inUse);
            },
            Word = Loc.T,
            Render = view => UiThreadCall.Dispatch(DispatcherQueue.HasThreadAccess, () => RenderRecorder(view), call => DispatcherQueue.TryEnqueue(() => call())),
            KeepOff = KeepTakeOffPage,
            Changed = ScheduleSave,
            Note = LibraryStore.LogNote,
            Post = call => DispatcherQueue.TryEnqueue(() => call()),
            Decided = AfterTakeDecided,
        });
    }

    private TakePhase _renderedPhase = TakePhase.Idle;
    private bool _renderedOn;
    private int _renderedStatus;

    /// <summary>Round 8: the ONE place the recorder's UI is written, called by the machine on every transition: the Record button, the red
    /// dot, the live ink tick, the timer, the status line and the dial's record cell. No continuation sets any of these directly, so a late
    /// continuation cannot overwrite a newer take's UI (audit F11, F8).</summary>
    private void RenderRecorder(TakeView view)
    {
        try
        {
            AudioRecordBtn.IsChecked = view.ButtonOn;
            RecordDot.Fill = new SolidColorBrush(view.DotRecording ? Colors.DarkRed : Colors.Red);
            Surface.RecordingStartTicks = view.SurfaceTicks(_playbackTicks);
            Surface.AudioTimeline = view.LiveTicks == null ? _audioTimeline : null;
            bool idle = view.Phase == TakePhase.Idle;
            if (!idle || _renderedPhase != TakePhase.Idle) AudioTimeText.Text = TakeWords.Clock(idle ? TimeSpan.Zero : _recordFrom + view.Elapsed);
            if (idle != (_renderedPhase == TakePhase.Idle))   // the earlier part is not played, or moved through, while the page records
                AudioPlayBtn.IsEnabled = AudioSlider.IsEnabled = AudioSpeedBtn.IsEnabled = AudioSaveBtn.IsEnabled = idle && _audioPlayer.IsOpen;
            if (view.StatusSerial != _renderedStatus)
            {
                _renderedStatus = view.StatusSerial;
                if (view.Status != null) ShowStatus(view.Status);
            }
            if (view.ButtonOn != _renderedOn) { _renderedOn = view.ButtonOn; ToolUiChanged?.Invoke(); }
            _renderedPhase = view.Phase;
        }
        catch { }
    }

    /// <summary>A take was decided by an ordinary stop: when it was the Record button (or the microphone being lost) and its page is still
    /// the one on screen, the page's recording is opened for playback (a page switch and a delete do their own player work).</summary>
    private void AfterTakeDecided(RecordingTake take)
    {
        if (_windowClosing) return;
        // Round 10 (round 9 review MINOR 1): also a page-switch stop when the user came back to the take's own page before it finished
        if (TakeMachine.ReopensPlayerAfter(take.Reason, take.Page, _curPage))
            SyncAudioPlaybackStateForCurrentPage();
    }

    /// <summary>Round 9 (round 8 review M1 and m1; OWNER RULING 2026-11-10 item 1: stop, link, THEN trash) - THE ONE ROAD OF EVERY DELETE. The
    /// six delete commands (the tree's Delete… on a page, a section or a notebook; the gallery's Delete page…, Delete section…, Delete
    /// notebook…) all call this after their confirmation, and this is the ONLY code in the window that calls LibraryStore.DeletePage,
    /// DeleteSection or DeleteNotebook. It hands the machine (<see cref="TakeMachine.RunDeleteAsync"/>) which pages are being moved and ONE
    /// callback that moves the item and then runs the command's own tail (<paramref name="whenTrashed"/>: rebuild the tree and the gallery,
    /// open another page when the one on screen is gone). The machine first stops and DECIDES a recording on any of those pages, so the take
    /// is linked to its page before the page is serialised into the trash and restoring the page brings the recording back (audit F4a); it
    /// holds the delete as pending from before the stop until the tail has run, so a Record press on a page that is on its way to the trash
    /// begins nothing; and when the take is not decided in time it never calls the callback: nothing is moved (ORCHESTRATOR DEFAULT; a page
    /// must never be trashed with its take still on the way).</summary>
    private async Task DeleteThroughRecorderAsync(object item, Action whenTrashed)
    {
        // Round 10 (round 9 review MINOR 3): which pages the delete moves is ItemScope.Within, a plain function the harness drives
        var within = ItemScope.Within(item);
        if (within == null) return;
        Func<bool> move;
        string name;
        switch (item)
        {
            case Notebook nb:
                name = nb.Name;
                move = () => !_library.Notebooks.Contains(nb) || LibraryStore.DeleteNotebook(_library, nb);   // round 10 (MINOR 8): already in the trash is not a failure
                break;
            case Section sec:
                name = sec.Name;
                move = () =>
                {
                    var owner = _library.Notebooks.FirstOrDefault(n => n.Sections.Contains(sec));
                    return owner == null || LibraryStore.DeleteSection(_library, owner, sec);
                };
                break;
            case NotePage pg:
                name = pg.Name;
                move = () =>
                {
                    var (owner, parent) = FindContext(pg);
                    return owner == null || parent == null || LibraryStore.DeletePage(_library, owner, parent, pg);
                };
                break;
            default:
                return;
        }
        var run = await _rec.RunDeleteAsync(within, 8000, () =>
        {
            if (!move()) { ReportDeleteFailed(name); return false; }
            whenTrashed();
            return true;
        });
        if (run == DeleteRun.StopUndecided)
        {
            _textFlushNotice.ClearDepartureTokens();
            ShowStatus("The recording on this page is still being stopped, so nothing was moved to the trash. Try again in a moment.");
        }
    }

    /// <summary>Finding 11 (orchestrator default 2): closing the window while a recording was running lost it, because the page was linked
    /// to its take only on Stop or on a page switch and nothing ever stopped the recorder at close. Stops the take and commits it to its
    /// page; the caller saves AFTER this, so the link is in the file that is written. <b>Round 8:</b> this is the machine's
    /// <see cref="TakeMachine.StopForShutdown"/>: a take that is already stopping is waited for, never stopped a second time, and a start that
    /// is still in flight is waited for and stopped (stop wins); a take whose file has audio is committed with its tick whatever the stop did
    /// (ORCHESTRATOR DEFAULT 2026-10-14), except that a take whose finish failed never replaces a page's good recording (OWNER RULINGS
    /// 2026-10-25 and 2026-10-29: it is kept off, recorded for the next launch's one-time notice). The wait is bounded because a closing
    /// window and a Windows shutdown must never wait for ever. Can never throw.</summary>
    private void CommitRecordingForShutdown(StopReason reason, int timeoutMs)
    {
        try { _rec.StopForShutdown(reason, timeoutMs); }
        catch (Exception ex)
        {
            try { LibraryStore.LogNote($"audio: stopping the recording at shutdown failed: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>Round 4 (OWNER RULINGS 2026-10-29): writes the durable record of a take kept off its page into the library
    /// (<see cref="KeptOffNotice.Keep"/>) and schedules the save, so the next launch can say so, once, whatever the take's file name.</summary>
    private void KeepTakeOffPage(NotePage? page, string? path)
    {
        if (page == null || path == null) return;
        if (KeptOffNotice.Keep(_library, page.Id, path)) ScheduleSave();
    }

    private void AudioPlay_Click(object sender, RoutedEventArgs e)
    {
        if (!_audioPlayer.IsPlaying)
        {
            _audioPlayer.Play();
            AudioPlayIcon.Glyph = "\uE71A"; // Pause icon
            if (_missingAudioParts > 0) ShowStatus(Loc.T("Status.RecordPartMissing"));
        }
        else
        {
            _audioPlayer.Pause();
            AudioPlayIcon.Glyph = "\uE768"; // Play icon
            // pausing must not leave later ink hidden by the playhead filter (#55)
            Surface.AudioPlayheadPosition = null;
            Surface.Refresh();
        }
    }

    private void AudioSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingAudioSlider) return;
        var duration = _audioPlayer.Duration;
        if (duration.TotalSeconds > 0)
        {
            var targetPos = TimeSpan.FromSeconds((AudioSlider.Value / 100.0) * duration.TotalSeconds);
            _audioPlayer.SeekTo(targetPos);
            AudioTimeText.Text = TakeWords.Clock(targetPos);
            Surface.AudioPlayheadPosition = targetPos;
            Surface.Refresh();
        }
    }

    private void AudioSpeed_Click(object sender, RoutedEventArgs e)
    {
        double currentRate = _audioPlayer.PlaybackRate;
        double nextRate = 1.0;
        if (currentRate == 1.0) nextRate = 1.5;
        else if (currentRate == 1.5) nextRate = 2.0;
        else if (currentRate == 2.0) nextRate = 0.5;
        else nextRate = 1.0;

        _audioPlayer.PlaybackRate = nextRate;
        AudioSpeedBtn.Content = $"{nextRate:0.0}x";
    }

    private async void AudioSave_Click(object sender, RoutedEventArgs e)
    {
        var files = _curPage == null ? new List<string?>() : PageAudio.Of(_curPage).Select(p => PageAudio.Find(p, AudioDir)).ToList();
        var have = files.OfType<string>().ToList();
        if (_curPage == null || have.Count == 0)
        {
            ShowStatus("No audio recording available for this page.");
            return;
        }
        string? joined = null;   // CONCEPTS-REF 77.4: a recording with several parts is saved as one file, made for this

        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            picker.FileTypeChoices.Add("M4A audio", new List<string> { ".m4a" });
            picker.SuggestedFileName = $"{_curPage.Name}_audio";

            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

            var destFile = await picker.PickSaveFileAsync();
            if (destFile != null)
            {
                if (have.Count > 1)
                {
                    var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"quill-audio-{Guid.NewGuid():N}.m4a");
                    try { await Task.Run(() => M4aJoiner.Join(have, temp)); joined = temp; }
                    catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
                    {
                        LibraryStore.LogNote($"audio: the parts of the recording were saved one by one: {ex.Message}");
                    }
                }
                var srcFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(joined ?? have[0]);
                await srcFile.CopyAndReplaceAsync(destFile);
                if (joined == null && have.Count > 1)
                {
                    await Task.Run(() => { for (int i = 1; i < have.Count; i++) System.IO.File.Copy(have[i], M4aJoiner.FreeName(destFile.Path, i + 1), overwrite: false); });
                    ShowStatus(Loc.T("Status.RecordSavedParts", have.Count));
                }
                else ShowStatus(have.Count < files.Count ? Loc.T("Status.RecordSavedGap") : "Audio file saved successfully.");
            }
        }
        catch (Exception ex)
        {
            ShowProblem($"Failed to save audio file: {ex.Message}");
        }
        finally
        {
            if (joined != null) { try { System.IO.File.Delete(joined); } catch { } }
        }
    }

    /// <summary>CONCEPTS-REF 11.4 item 26 - <b>recording moved to the Quill
    /// dropdown</b> and the microphone options came off the top bar entirely.
    /// This is the old BtnAudioRecording handler, reading its state from the menu
    /// item instead of a toolbar toggle; the panel it shows is unchanged.</summary>
    private void RecordMenu_Toggle(object sender, RoutedEventArgs e)
    {
        // no slide: the panel is draggable, and a translate animation would
        // snap it back off wherever the user parked it
        if (RecordMenuItem.IsChecked) FadeIn(AudioFloatingPanel, 160);
        else FadeOut(AudioFloatingPanel, 130);
    }

}
