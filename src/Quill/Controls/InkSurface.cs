using System.Numerics;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// Infinite pen-first drawing surface. The canvas fills the viewport and all
/// content lives in "world" coordinates mapped through a pan/zoom transform
/// (screen = world * zoom + offset), so pages extend forever in every
/// direction. Pen input always draws; touch pans/pinches (unless touch-draw
/// is on); mouse pans with the wheel or middle-drag.
/// </summary>
public sealed class InkSurface : UserControl
{
    private readonly CanvasVirtualControl _canvas;
    private readonly Canvas _textLayer;
    private readonly CompositeTransform _textTransform = new();
    private readonly DispatcherTimer _zoomSettleTimer = new() { Interval = TimeSpan.FromMilliseconds(260) };
    // last moment a pen was seen on/over the canvas — used to ignore palm
    // touches while writing (#inkfix)
    private long _lastPenSeenMs;
    private NotePage? _page;

    // ---- view transform ---------------------------------------------------
    public Vector2 ViewOffset { get; private set; } = Vector2.Zero;
    public float ViewZoom { get; private set; } = 1f;
    public TimeSpan? AudioPlayheadPosition { get; set; }
    public long? RecordingStartTicks { get; set; }
    /// <summary>CONCEPTS-REF 77.2: the parts of the page's recording while it plays; null: one start tick, as always.</summary>
    public Services.AudioTimeline? AudioTimeline { get; set; }
    /// <summary>Where a stroke sits on the recording, in ticks (asked only while there is a start tick).</summary>
    private long AudioOffsetOf(PenStroke s) => AudioTimeline?.OffsetOf(s.CreatedTicks) ?? s.CreatedTicks - RecordingStartTicks!.Value;
    public event Action? ViewChanged;
    /// <summary>Raised when the SUBJECT's bounds move while the view holds still
    /// - a selection being dragged or scaled, and the recompute after the drop.
    ///
    /// <para>Neither existing signal can carry this. <see cref="ViewChanged"/> is
    /// about pan and zoom, and a drag changes nothing about the view;
    /// <c>SelectionState.Changed</c> deliberately drops a publish whose rendered
    /// properties match the last one, which a pure move's always do - same kind,
    /// same count, same flags. So the chrome had nothing to listen to and framed
    /// where the selection STARTED, through the drag and on past the drop.</para></summary>
    public event Action? SubjectMoved;
    /// <summary>Raised the one time a page's CONCEPTS-REF 14.5 reference frame is
    /// captured, so the host can get it persisted. Fires at most once per page.</summary>
    public event Action? RefFrameCaptured;
    public event Action<double>? RulerAngleChanged; // raised when 2-finger tilt changes the ruler

    /// <summary>11.4 item 28 and 10.8: one of the two SAMPLING tools was used.
    /// Carries which tool it was, the colour under the tap, and whether that tap
    /// landed on bare paper rather than on ink.
    ///
    /// <para>The bare-paper flag is reported rather than inferred by comparing
    /// the colour, because 10.8's dilution turns on exactly that question and a
    /// colour comparison would get it wrong in both directions - a stroke drawn
    /// in the page's own colour is not the page, and on a textured paper the
    /// ground the reader sees is not <c>NotePage.Background</c>.</para></summary>
    public event Action<ToolType, Color, bool>? Sampled;

    /// <summary>11.4 item 29's tilt visualiser was clicked with a mouse. Carries
    /// the screen point, so the host can put its angle entry there.</summary>
    public event Action<Vector2>? RulerDialRequested;

    // ---- tool state -------------------------------------------------------
    public ToolType Tool { get; private set; } = ToolType.Pen;
    private PenType _pen = PenType.Standard;
    public PenType Pen { get => _pen; set { if (_pen == value) return; _pen = value; WarmPen(); } }
    public Color PenColor { get; set; } = Color.FromArgb(255, 20, 20, 19);
    public float PenSize { get; set; } = 3.5f;
    public float PenSensitivity { get; set; } = 1f;
    public float PenStabiliser { get; set; }
    // Ink opacity of the live tool, 0-1 (1 = opaque). Fed from PenPreset.Opacity
    // and scrubbed by the dial's opacity arc; every renderer path multiplies its
    // own alpha by it, so a translucent pen builds up where it overlaps.
    public float PenOpacity { get; set; } = 1f;
    public List<float>? PenPressureCurve { get; set; }
    // Two-control-point pressure response (#curve v2). When set it is baked down
    // to the 6-float legacy curve the width renderer already interprets, so it
    // drives stroke width without growing per-stroke JSON. null = use the
    // PenPressureCurve above unchanged.
    public PressureCurve2? PenPressureResponse { get; set; }
    // Default font + point size applied to newly created text boxes and to the
    // first characters typed into them, so a size/font chosen with no box selected
    // is honoured instead of falling back to the RichEdit default (#2, #8).
    public float PendingFontSize { get; set; } = 16f;
    public string PendingFontFamily { get; set; } = "Lora";
    /// <summary>CONCEPTS-REF 25.5: THE COLOUR THE NEXT TEXT BOX IS CREATED IN.
    /// Null - the default - means "follow the page's ink convention", which is
    /// what every box did before 25. Its own remembered setting rather than the
    /// active pen's colour, and 25.5 argues why: a pen is a thing you draw
    /// with, and choosing a red pen to annotate a diagram is not a request for
    /// red prose. Persisted as Library.DefaultTextColor through
    /// <see cref="TextColourChosen"/>.</summary>
    public string? PendingTextColor { get; set; }

    /// <summary>Raised when the user picks a colour for TYPED WORDS, so the shell
    /// can remember it across launches. Deliberately an event rather than a reach
    /// into the library from here: this control has never known what a library
    /// is, and 25 is not the section that should teach it.</summary>
    public event Action<string>? TextColourChosen;

    /// <summary>What the colour controls SHOW while the Text tool is in hand -
    /// the pending colour, or the ink a box would actually be drawn in if it were
    /// created right now. Never a bare white or a bare black: on a dark page the
    /// honest answer is the light ink.</summary>
    public Color TextColourNow =>
        PendingTextColor is { Length: > 0 } hex
            ? ColorUtil.Parse(hex)
            : PageTheme.TextInk(_page != null ? ColorUtil.Parse(_page.Background) : Colors.White);
    public EraserMode EraserMode { get; set; } = EraserMode.Object;
    // How the point-eraser treats what it crosses (§7.c). Object mode always
    // removes whole strokes; these styles shape the Point-mode geometry result.
    public EraserStyle EraserStyle { get; set; } = EraserStyle.HardMask;
    // Eraser radius in world units; 0 = derive from the active pen size exactly
    // as before. Library.EraserSize feeds this.
    public double EraserSize { get; set; }
    // ---- selection tool options (UI-SPEC-V2 1.3), surfaced by the dial ----
    /// <summary>Lasso shape: false = freeform, true = square (rubber-band box).</summary>
    public bool LassoSquare { get; set; }
    /// <summary>true = a stroke is caught when it is PARTIALLY inside the lasso;
    /// false = only when every one of its points is inside.</summary>
    public bool SelectPartial { get; set; } = true;

    // ---- 17.10: the rest of the mouse tool's bottom menu ------------------
    // These three are the mouse tool's OWN state and they live here, beside
    // SelectPartial, because that is where the option this menu's second control
    // edits has always lived. 18.1 is explicit that where the layer scope is
    // stored is the mode bar's business and that the layer model must not grow a
    // second home for it, so it is a tool mode on the tool, like the other two.

    /// <summary>17.10's first control. <see cref="MousePick.Lasso"/> selects by
    /// enclosing, <see cref="MousePick.Item"/> by clicking the thing itself. The
    /// Partial/Complete control only appears while this is Lasso, because
    /// "partially inside" is meaningless for a click.</summary>
    public MousePick Pick { get; set; } = MousePick.Lasso;

    /// <summary>17.10's second control, drawn as a padlock: OPEN means INCLUDE
    /// (a locked stroke is still caught), CLOSED means IGNORE (the lasso passes
    /// over it). The capture shows Include, which is what selection did before
    /// it could be asked.</summary>
    public bool IgnoreLocked { get; set; }

    /// <summary>17.10's third control, and the one seam into the layer model.
    /// <c>AllLayers</c> is <see cref="LayerScope"/>'s zero value on purpose
    /// (18.1), so an unset scope means today's behaviour: everything is in
    /// scope. Read by <see cref="InScopeForSelect"/> and nowhere else.</summary>
    public LayerScope SelectScope { get; set; } = LayerScope.AllLayers;

    // ---- 17.9: the mode bar's two on/off modes ---------------------------

    /// <summary>17.9's Scale, on. Off, a corner is a corner and the rest of the
    /// selection box moves - which is what dragging a selection has always done.
    /// On, the WHOLE box is a scale grip: a press picks the corner it is nearest
    /// and drags from the one opposite. Nothing about the corner handles
    /// changes; the mode adds a second way in, it does not take one away.</summary>
    public bool ScaleMode { get; set; }

    /// <summary>17.9's "and stretch". False scales uniformly from the radial
    /// ratio, which is what this path did when it had one factor; true takes
    /// each axis from its own distance to the anchor, so the aspect is
    /// free.</summary>
    public bool ScaleStretch { get; set; }

    public bool RulerMode { get; set; }
    // On-screen ruler angle in degrees (any value, not just 15° steps) (#21).
    public double RulerAngle { get; set; }
    public bool HandDrawMode { get; set; }
    public MouseMode MouseMode { get; set; } = MouseMode.Auto;

    // 80: the finished ink as pictures, for pages of any size.
    private readonly InkTiles _tiles = new();
    private readonly List<InkTiles.Ink> _tileInk = new();
    private readonly List<PenStroke> _liveInk = new();      // drawn by themselves over the tiles: a selection and what lies on it
    private readonly HashSet<PenStroke> _liveSet = new(ReferenceEqualityComparer.Instance);
    private (int, int, int, bool, bool) _liveKey;
    private int _liveStep;               // counts the moments that can change who is drawn by itself
    private int _tileStep = -1;          // where in the paint order the tiles go this pass; -1 = every stroke by itself
    private bool _tileWorkQueued;
    private readonly InkTiles _liveTiles = new();           // the same for the strokes drawn by themselves, while they hold still
    private readonly List<InkTiles.Ink> _liveTileInk = new();
    private bool _liveTiled, _liveChanged;
    private Vector2 _liveOff;
    // An edit was announced: read every point of the page at the next draw (InkTiles.Sync). A change nobody
    // announces is still seen by a stroke's ends, middle, look and place in the list.
    private bool _inkCacheDirty = true;

    // ---- CONCEPTS-REF 63: stamped pen engine cache + wet tile accumulator ---
    private readonly StrokeBitmapCache _strokeCache = new();
    private readonly WetStampBuffer _wetStamp = new();
    private PenQualityLevel _penQualityLevel = PenQualityLevel.Normal;
    private int _wetSeed = 1;
    private bool _inCanvasDraw;
    private long _lastViewChangeMs;

    public string PenQuality
    {
        get => PenRenderVersion.FormatQuality(_penQualityLevel);
        set
        {
            var next = PenRenderVersion.ParseQuality(value);
            if (_penQualityLevel == next) return;
            _penQualityLevel = next;
            _strokeCache.Clear();
            _tiles.Clear();
            _liveTiles.Clear();
            _wetStamp.Reset();
            _inkCacheDirty = true;
            _canvas?.Invalidate();
        }
    }

    private bool IsViewMoving =>
        _mousePanning || _touchPanActive || _zoomSettleTimer.IsEnabled ||
        Environment.TickCount64 - _lastViewChangeMs < 200;

    // true while a pen is hovering with its eraser engaged (button/inverted) so
    // we can show the eraser ring before it touches down.
    private bool _penEraserHover;
    // pen barrel ("select") button gesture: a tap (no drag) opens the context
    // menu on release; a drag becomes a lasso selection.
    private bool _barrelGesture;
    private bool _barrelMoved;
    private Vector2 _barrelStartScreen;

    // ---- 16.10: click to select, without dragging ----
    // "make just holding selection button on pen and clicking (not dragging to
    // select) select the stroke."
    //
    // A press that never travels this far is a CLICK, however long it is held —
    // the test is movement, not time, because a held press that never moves is
    // exactly what the user described. SCREEN pixels deliberately: the canvas
    // runs 0.1x to 16x (16.1), so the same wobble of the hand is 50 world units
    // at one end and 0.3 at the other, and a world threshold would mean a
    // different gesture at every zoom. The barrel button's own tap-vs-drag test
    // has always used this number; now it reads it from here.
    private const float ClickSlopPx = 8f;
    // How far past a stroke's own painted width a click still counts, again in
    // screen pixels. The stroke's size does the rest of the work — see
    // HitStrokeForClick, which follows the eraser's rule (FindStrokeNear).
    private const float ClickHitPadPx = 10f;
    // Armed at press when selection is the active modality AND the press landed
    // on empty ground, so no other gesture (a grab, a resize, a selection move)
    // has already claimed it. Read on release.
    private bool _clickSelect;
    private bool _clickSelectMoved;
    // True when the whole tool is selection (the Select tool), as opposed to a
    // modality reached through a button. Only then does a click on empty canvas
    // mean "deselect and nothing else"; the barrel keeps its context menu (#44)
    // and the mouse modes keep their title/date/caret click.
    private bool _clickSelectDeselectsEmpty;
    private Vector2 _clickSelectStartScreen;
    private Vector2 _clickSelectStartWorld;

    /// <summary>Arms 16.10's click-to-select for this gesture. Called from every
    /// press where selection is the active modality and the press found empty
    /// ground: the Select tool, the pen's barrel button, and the mouse's Select
    /// mode.</summary>
    private void ArmClickSelect(Vector2 screen, Vector2 world, bool deselectsEmpty)
    {
        _clickSelect = true;
        _clickSelectMoved = false;
        _clickSelectDeselectsEmpty = deselectsEmpty;
        _clickSelectStartScreen = screen;
        _clickSelectStartWorld = world;
    }

    public UndoRedoManager UndoManager { get; } = new();
    public NotePage? Page => _page;
    public RichEditBox? ActiveTextBox { get; private set; }

    /// <summary>§59.19: is this box still one of the page's live text boxes?
    /// An empty box is torn down when it loses the focus (to a menu, say), and
    /// a page switch rebuilds them all; a paste must not go into a box that is
    /// no longer on the page.</summary>
    public bool IsLiveTextBox(RichEditBox box)
    {
        foreach (var ui in _textUi.Values)
            if (ReferenceEquals(ui.Box, box)) return true;
        return false;
    }
    // survives focus loss — menus steal focus before their click lands (#12-batch4)
    public RichEditBox? LastTextBox { get; private set; }

    public event Action? ContentChanged;
    public event Action<Guid, bool>? TextFlushOutcome;
    public event Action<Guid>? TextFlushStopped;
    public event Action<RichEditBox?>? ActiveTextChanged;
    public event Action? ReplayEnded;
    public event Action? TitleClicked;
    public event Action? DateClicked;
    /// <summary>Right-click / pen barrel-tap / touch long-press: position is in
    /// InkSurface-local coordinates so the menu can be shown there.</summary>
    public event Action<Point>? ContextMenuRequested;
    public event Action<PenStroke>? StrokeTapped;

    // Comment pins (#roadmap): a modal placing tool + a flash-highlight on undo.
    // The pin's own page goes with it: the flyout can outlive the page (71.4).
    public event Action<NotePage, PageComment, Point>? CommentActivated;
    public bool CommentMode { get; set; }
    public bool ShowResolvedComments { get; set; } = true;
    // pins stay hidden outside comment mode unless the user opts in (#A3)
    public bool ShowCommentsAlways { get; set; }
    private Rect? _flashRect;
    private long _flashStartMs;

    /// <summary>§27.1: an in-draw animation asking for the NEXT frame.
    ///
    /// <para>A frame-driven animation cannot call <c>_canvas.Invalidate()</c>
    /// where it is drawn. Under <c>CanvasVirtualControl</c> the draw runs
    /// inside an OPEN drawing session on the virtual surface, and Invalidate
    /// mutates the very update-region state that session is holding - the
    /// same state the next <c>CreateDrawingSession</c> reads. So the sites
    /// below set this flag instead, and <see cref="OnRegionsInvalidated"/>
    /// asks for the repaint once, after every session in the pass is
    /// closed.</para></summary>
    private bool _animRepaint;

    // Internal copy/paste clipboard for canvas objects (shared across pages).
    private static List<PenStroke>? _clipStrokes;
    private static List<ShapeElement>? _clipShapes;
    private static List<TextElement>? _clipTexts;
    /// <summary>ROUND 11 (59.72): the subject the LAST <see cref="CopySelection"/> cloned its canvas copy
    /// from - the one decision of what a copy holds (<see cref="CanvasSubject.Of"/>). The cut takes its
    /// target from THIS (<see cref="CaptureCutTarget"/>), so it deletes exactly what that copy cloned.
    /// <see cref="CanvasSubject.None"/> before the first copy and after one that had nothing to copy.</summary>
    private CanvasSubject _lastCopied = CanvasSubject.None;

    // ---- gesture state ----------------------------------------------------
    private uint? _activePointer;
    private ToolType? _gestureTool;
    private Vector2? _hover;

    private bool _mousePanning;
    private Vector2 _mousePanLast;
    private bool _touchPanActive;

    private List<StrokePoint>? _wet;

    // Pen repair (#2-batch2): compensates for faulty pen hardware. When on, a
    // pen-down right where a stroke just ended resumes that stroke (bridging a
    // momentary contact drop-out), and a tiny stroke at a fresh stroke's end is
    // discarded as lift-bounce.
    public bool PenRepairBridge { get; set; }   // resume a stroke after a contact drop-out
    public bool PenRepairDots { get; set; }     // drop the lift-bounce dot at a stroke's end

    // Motion blur (#A5): while the view pans/zooms, frames draw through a
    // Gaussian blur proportional to recent view velocity, decaying to sharp
    // within ~150ms of the motion stopping. Never active mid pen gesture.
    public bool MotionBlur { get; set; }
    private const float BlurVelocityMin = 350f;   // px/s — slower motion stays sharp
    private readonly DispatcherTimer _blurDecayTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private float _blurVelocity;                  // low-passed view speed, px/s
    private Vector2 _blurPrevOffset;
    private float _blurPrevZoom = 1f;
    private long _blurPrevMs;
    private CanvasRenderTarget? _blurScratch;     // intermediate target, alive only while blurred

    // the app accent, pushed from MainWindow so selection chrome, handles and
    // table adorners match the rest of the app instead of a hardcoded orange
    public Color Accent { get; set; } = Color.FromArgb(255, 217, 119, 87);
    // Real monitor width in DIPs, pushed by MainWindow, for the text-box growth
    // ceiling (half the physical screen); 0 falls back to the window width (#15).
    public double ScreenWidthDip { get; set; }

    // ---- page chrome + export switches (UI-SPEC-V3 B / J) ----------------
    // The page name and date are drawn ON the page today. When the floating
    // top-left bar is up it carries the title instead, and the spec says the
    // page must stop drawing them - so the bar owns this flag rather than the
    // surface guessing (UI-SPEC-V3 B, I).
    public bool ShowPageHeader { get; set; } = true;

    // Set for the duration of an export capture. Chromeless drops the editing
    // furniture (the header and the selection marquee + handles) so an exported
    // image is the drawing, never the editor; the two Omit flags are the export
    // pane's "Include Background" / "Include Grid" toggles. All three are
    // restored by the caller the moment the frame is taken.
    public bool ExportChromeless { get; set; }
    public bool ExportOmitBackground { get; set; }
    public bool ExportOmitGrid { get; set; }

    // Hold-still shape recognition. It has always run unconditionally; the
    // Precision panel needs a real switch for it (UI-SPEC-V3 I), and a user who
    // draws deliberately wobbly shapes needs one too.
    public bool ShapeRecognition { get; set; } = true;
    private PenStroke? _lastCommitted;
    // 75: pens whose width follows the speed of the hand, or that end in a point
    private readonly StrokeDynamics.Shaper _shaper = new();
    private List<float>? _lastCommittedHand;
    private PenStroke? _rulerLive;
    private long _lastCommitMs;
    private Vector2 _lastCommitEnd;
    private Vector2 _wetStart, _wetEnd;

    private Vector2 _eraseLast;
    private EraserMode _gestureEraserMode;
    // Style latched at pen-down so mid-gesture setting changes never split one
    // erase stroke across two behaviours.
    private EraserStyle _gestureEraserStyle;
    private List<(int Index, PenStroke Stroke)> _eraseRemoved = new();
    private HashSet<PenStroke> _gestureFragments = new();
    // Pre-erase snapshot of every paint tile this eraser gesture cuts into, keyed
    // by tile, recorded the first time each tile is touched (OILPAINT-SPEC §6.2).
    // Non-null only while an eraser gesture with paint on the page is live.
    private Dictionary<(int Tx, int Ty), (bool Existed, byte[]? ColourZ, byte[]? HeightZ)>? _paintEraseBefore;

    // §6.1: the running paint-undo history is capped at 128 MB, trimmed from the
    // oldest paint actions; vector undo is never trimmed.
    private const long PaintUndoCapBytes = 128L * 1024 * 1024;

    private List<Vector2>? _lasso;
    private readonly List<PenStroke> _selected = new();
    private readonly HashSet<PenStroke> _selectedSet = new();
    // Lasso/rubber-band can also select shapes and text boxes (#19).
    private readonly List<ShapeElement> _selShapes = new();
    private readonly HashSet<ShapeElement> _selShapeSet = new();
    private readonly List<TextElement> _selTexts = new();
    private readonly Dictionary<TextElement, (double L, double T)> _textMoveOrig = new();
    private Rect _selBounds = Rect.Empty;
    private bool _movingSel;
    private Vector2 _moveStart;
    private float _moveDx, _moveDy;

    private bool _spacing;
    private double _spaceY, _spaceDelta, _spaceStartY;

    private bool _replaying;
    private int _replayStroke, _replayPoint;
    private readonly DispatcherTimer _replayTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    public bool IsReplaying => _replaying;

    // Pending text caret: a Text-tool tap blinks a caret here; the text box is
    // only created once the user starts typing. An image pasted while a caret
    // is pending lands here instead of the screen centre.
    private Vector2? _pendingTextPos;
    private bool _caretOn;
    private readonly DispatcherTimer _caretTimer = new() { Interval = TimeSpan.FromMilliseconds(530) };

    // ---- shapes ----
    private ShapeElement? _activeShapeBack;
    /// <summary>The single selected shape or image. A PROPERTY rather than a
    /// field so that all twenty-odd places that set it publish the selection
    /// (CONCEPTS-REF 16.3 / 16.9) without any of them having to remember to.
    /// Adding the twenty-first cannot forget.</summary>
    private ShapeElement? _activeShape
    {
        get => _activeShapeBack;
        set
        {
            if (ReferenceEquals(_activeShapeBack, value)) return;
            _activeShapeBack = value;
            PublishSelection();
        }
    }
    private bool _shapeAdjust;
    private ShapeElement? _adjustShape;
    private Vector2 _adjustAnchor;
    private bool _adjustConstrain;
    private readonly DispatcherTimer _holdTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private Vector2 _stablePos;
    private Vector2 _lastSmoothedPos;
    private long _lastMoveMs;
    private bool _movingShape, _resizingShape;
    private bool _rotatingShape;
    private double _rotateStartPointerDeg, _rotateStartShapeDeg;
    private Vector2 _rotateCenter;
    // rotation centre frozen at resize-drag start: converting the live pointer
    // against the CURRENT centre made rotated shapes drift while resizing (#17-batch2)
    private Vector2 _resizeCenter;
    private double _resizeAspect;
    private Vector2 _shapeStart, _resizeAnchor;
    private (double X, double Y, double W, double H) _shapeOrig;
    private List<(int Index, ShapeElement Shape)> _eraseRemovedShapes = new();
    private readonly CanvasTextFormat _labelFormat = new() { FontSize = 15 };

    private bool _rectSelect;
    private Vector2 _rectStart, _rectCur;

    private readonly Dictionary<string, CanvasBitmap?> _bitmaps = new();
    /// <summary>§59.6 (TODO 8.23): when an image may load, be kept and ask to
    /// draw. Replaces the bare "loading" set.</summary>
    private readonly BitmapLoadGate _bitmapGate = new();
    /// <summary>§59.6: bumped whenever the control's device is not the one the
    /// cached bitmaps were made on, so a load that straddles it is not kept.</summary>
    private int _deviceGeneration;
    private CanvasDevice? _lastDevice;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _repaintRetry;

    // Last view that was numerically valid, kept so OnViewChanged can refuse a
    // non-finite one (16.1). Not a bound - see the note there.
    private Vector2 _lastGoodOffset = Vector2.Zero;
    private float _lastGoodZoom = 1f;
    private readonly CanvasTextFormat _titleFormat = new()
    {
        FontFamily = "Poppins",
        FontSize = 30,
        FontWeight = new Windows.UI.Text.FontWeight { Weight = 600 }
    };
    private readonly CanvasTextFormat _subtitleFormat = new()
    {
        FontFamily = "Poppins",
        FontSize = 12.5f
    };

    private readonly CanvasStrokeStyle _roundStyle = new()
    {
        StartCap = CanvasCapStyle.Round,
        EndCap = CanvasCapStyle.Round,
        LineJoin = CanvasLineJoin.Round
    };
    private readonly CanvasStrokeStyle _dashStyle = new()
    {
        DashStyle = CanvasDashStyle.Dash,
        StartCap = CanvasCapStyle.Round,
        EndCap = CanvasCapStyle.Round
    };
    // Flat caps for the highlighter so it doesn't leave rounded blobs at the ends.
    private readonly CanvasStrokeStyle _flatStyle = new()
    {
        StartCap = CanvasCapStyle.Flat,
        EndCap = CanvasCapStyle.Flat,
        LineJoin = CanvasLineJoin.Round
    };

    private readonly Dictionary<Guid, (Grid Container, RichEditBox Box)> _textUi = new();

    public InkSurface()
    {
        // CanvasVirtualControl (#cvc): the draw callback receives INVALIDATED
        // REGIONS instead of always painting the whole viewport, so wet ink can
        // repaint just the pixels around the fresh segment on dense pages.
        _canvas = new CanvasVirtualControl();
        _canvas.RegionsInvalidated += OnRegionsInvalidated;
        // A LOST DEVICE orphans every baked paper tile. PaperTextures caches its
        // render targets and image brushes PER DEVICE, so without this the dead
        // device's resources are pinned by that dictionary for the rest of the
        // session and the next draw bakes a second set beside them instead of
        // replacing them. Invalidate went a long time with NO caller at all,
        // which is precisely how that leak survived; this is the device-loss
        // caller it was written for, and SetDisplayDpi below is the other.
        //
        // The reason to watch is NewDevice, not a "DeviceLost" constant: Win2D
        // reports a recovered device loss by handing the control a NEW device
        // through this same event (the enum is FirstTime / NewDevice /
        // DpiChanged).
        //
        // DpiChanged matters too, but not for the page tiles - those are baked
        // at a fixed 96 DPI on purpose, so one tile pixel is one world unit and
        // a display change cannot affect them. It matters for the settings
        // swatches, which are CanvasImageSource and are XAML-composited:
        // rasterised at 96 on a 125% or 150% display they come out soft. So the
        // DPI is pushed into PaperTextures, which re-bakes only if it moved.
        _canvas.CreateResources += (_, args) =>
        {
            var reason = args.Reason;
            if (reason == Microsoft.Graphics.Canvas.UI.CanvasCreateResourcesReason.NewDevice)
            {
                PaperTextures.Invalidate();
                StampAtlas.Invalidate(_lastDevice);
                _strokeCache.Clear();
                _wetStamp.Dispose();
                GrainField.Invalidate(_lastDevice);
                ShapePens.Invalidate(_lastDevice);
                _tiles.Clear();
                _liveTiles.Clear();
                // §58.10 ruling B: a device loss ends a live oil gesture. Its
                // scratch targets belong to the LOST device, so they can be
                // neither committed nor drawn: the brush is dropped (scratch
                // with it) and the pen gesture ended, so nothing wet is left to
                // draw on top and the rest of the stroke does not turn into
                // vector ink. The next oil stroke builds a fresh brush.
                // §58.11: through EndOilGesture(GestureEnd.DeviceLoss), like
                // every other end: OilOutcome is OilEnd.Drop (nothing committed,
                // nothing restored), and EndsPenGesture ends the pen gesture.
                // Then the dead brush is disposed outright.
                if (_oil != null)
                {
                    try { EndOilGesture(GestureEnd.DeviceLoss); } catch { }
                    var dead = _oil;
                    _oil = null;
                    _oilStore = null;
                    try { dead.Dispose(); } catch { }
                }
            }
            if (reason != Microsoft.Graphics.Canvas.UI.CanvasCreateResourcesReason.FirstTime)
                PaperTextures.SetDisplayDpi(_canvas.Dpi);
            // §59.6 (TODO 8.23): images made on another device are dropped,
            // and a repaint an image load was owed is paid now.
            OnCanvasDeviceReady();
        };
        // §59.6: the other ready moment - back in the tree.
        _canvas.Loaded += (_, _) => OnCanvasDeviceReady();
        // FirstTime fires before the control has its real DPI in some shells, so
        // the initial value is taken from the XamlRoot once we are in the tree.
        Loaded += (_, _) =>
        {
            try { PaperTextures.SetDisplayDpi((float)(XamlRoot?.RasterizationScale ?? 1.0) * 96f); }
            catch { }
        };
        _textLayer = new Canvas { Background = null, RenderTransform = _textTransform };

        var root = new Grid();
        root.Children.Add(_canvas);
        root.Children.Add(_textLayer);
        Content = root;

        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        _canvas.PointerPressed += OnPointerPressed;
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerReleased += OnPointerReleased;
        _canvas.PointerCanceled += OnPointerLost;
        _canvas.PointerCaptureLost += OnPointerLost;
        _canvas.PointerWheelChanged += OnPointerWheel;
        _canvas.PointerExited += (_, _) => { _hover = null; _penEraserHover = false; _canvas.Invalidate(); };

        // Right mouse button, pen barrel-button tap, and touch press-and-hold all
        // raise RightTapped — our single context-menu trigger.
        _canvas.RightTapped += OnRightTapped;
        _canvas.Tapped += OnCanvasTapped;
        _canvas.DoubleTapped += OnCanvasDoubleTapped;

        // Touch panning / pinch zoom handled by us (no ScrollViewer anywhere,
        // so nothing can steal the pen mid-stroke).
        _canvas.ManipulationMode =
            ManipulationModes.TranslateX | ManipulationModes.TranslateY |
            ManipulationModes.Scale | ManipulationModes.Rotate |
            ManipulationModes.TranslateInertia | ManipulationModes.ScaleInertia;
        _canvas.ManipulationStarted += OnManipStarted;
        _canvas.ManipulationDelta += OnManipDelta;
        _canvas.ManipulationCompleted += OnManipCompleted;

        _replayTimer.Tick += ReplayTick;
        _holdTimer.Tick += HoldTick;
        _caretTimer.Tick += (_, _) => { _caretOn = !_caretOn; _canvas.Invalidate(); };

        // Motion blur (#A5): after the view stops moving, halve the tracked
        // velocity each tick (sharp within ~150ms) and repaint until it lands.
        _blurDecayTimer.Tick += (_, _) =>
        {
            _blurVelocity *= 0.5f;
            if (_blurVelocity <= BlurVelocityMin * 0.5f || !MotionBlur)
            {
                _blurVelocity = 0f;
                _blurDecayTimer.Stop();
                _blurScratch?.Dispose();
                _blurScratch = null;
            }
            _canvas.Invalidate();
        };

        // Receive the first typed character so a pending caret can spawn a box.
        CharacterReceived += OnCharacterReceived;
        KeyDown += OnKeyDown;

        ContentChanged += () =>
        {
            // text-box keystrokes never touch ink; every other edit is looked for (80)
            if (_inkCacheTextOnly) return;
            _inkCacheDirty = true;
        };
        _zoomSettleTimer.Tick += (_, _) =>
        {
            _zoomSettleTimer.Stop();
            bool needRepaint = RestOnPixels();
            if (_tileStep >= 0) QueueTileWork();
            CanvasDevice? curDev = null;
            try { curDev = _canvas.Device; } catch { }
            if (curDev != null && _strokeCache.NeedsLodRefresh(ViewZoom, curDev))
                needRepaint = true;
            if (_strokeCache.HasFastPreviewThisFrame)
                needRepaint = true;
            if (needRepaint)
                _canvas.Invalidate();
        };
        Unloaded += (_, _) => { FlushPaint(); _strokeCache.Clear(); _tiles.Clear(); _liveTiles.Clear(); _wetStamp.Dispose(); _canvas.RemoveFromVisualTree(); };
    }

    // =======================================================================
    // View transform
    // =======================================================================
    /// <summary>The zoom range, finalised by the user at 0.1x - 16x.
    ///
    /// <para>ONE definition, because there were three, at two different values:
    /// <see cref="ZoomAround"/> clamped 0.1..8, <see cref="SetView"/> clamped
    /// 0.05..8, and page restore clamped 0.1..8. Copies of a range drift the
    /// moment one is retuned - the fullscreen strip's clearance reached 2 DIP
    /// exactly this way - and the odd 0.05 meant a programmatic view could sit
    /// at a zoom the user could neither have chosen nor return to.</para>
    ///
    /// <para>This is an AFFORDANCE, not a canvas bound. 16.1 removed the wall
    /// that made the canvas finite; a zoom range stops you getting lost at
    /// scales where a stroke is subpixel or the whole page is a speck, which is
    /// a different concern from extent. Fit-to-content keeps its own 4x ceiling
    /// on top of this - it is a heuristic about not blowing a small drawing up,
    /// not a limit on where the user may go.</para></summary>
    public const float MinZoom = 0.1f, MaxZoom = 16f;

    private Vector2 ToWorld(Vector2 screen) => (screen - ViewOffset) / ViewZoom;
    private Vector2 ToWorld(Point screen) => ToWorld(new Vector2((float)screen.X, (float)screen.Y));

    private void ZoomAround(Vector2 screenPivot, float newZoom)
    {
        newZoom = Math.Clamp(newZoom, MinZoom, MaxZoom);
        var world = ToWorld(screenPivot);
        ViewZoom = newZoom;
        ViewOffset = screenPivot - world * newZoom;
        OnViewChanged();
        // crisp cache re-render once the zoom stops moving (#roughedge)
        _zoomSettleTimer.Stop();
        _zoomSettleTimer.Start();
    }

    public void SetViewZoom(float zoom) =>
        ZoomAround(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2), zoom);

    public void ZoomBy(float factor) => SetViewZoom(ViewZoom * factor);

    public void ResetView()
    {
        ViewZoom = 1f;
        ViewOffset = Vector2.Zero;
        OnViewChanged();
    }

    public (Vector2 Offset, float Zoom) GetView() => (ViewOffset, ViewZoom);

    public void SetView(Vector2 offset, float zoom)
    {
        ViewZoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        ViewOffset = offset;
        OnViewChanged();
    }

    /// <summary>World-space bounding rectangle of everything DRAWN on the page (strokes,
    /// shapes, text boxes and the title header). Used by whole-page export, so a hidden
    /// layer's marks do not stretch the picture (74.6).</summary>
    public Rect? ContentBoundsWorld()
    {
        if (_page == null) return null;
        var plan = CurrentDrawPlan(_page);
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Inc(double x, double y)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }

        foreach (var s in _page.Strokes)
        {
            if (s.Points.Count == 0 || !plan.IsDrawn(s.LayerKey)) continue;
            s.GetBounds(out float a, out float b, out float c, out float d);
            float pad = PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : 0f;
            Inc(a - pad, b - pad); Inc(c + pad, d + pad);
        }
        foreach (var sh in _page.Shapes)
        {
            if (!plan.IsDrawn(sh.LayerKey)) continue;
            var r = ShapeBounds(sh);
            Inc(r.Left, r.Top); Inc(r.Right, r.Bottom);
        }
        foreach (var (_, ui) in _textUi)
        {
            double l = Canvas.GetLeft(ui.Container), t = Canvas.GetTop(ui.Container);
            double w = ui.Container.ActualWidth > 0 ? ui.Container.ActualWidth : ui.Box.Width;
            double h = ui.Container.ActualHeight > 0 ? ui.Container.ActualHeight : 48;
            Inc(l, t); Inc(l + w, t + h);
        }
        // always include the title/date header at the top-left
        Inc(40, 14); Inc(470, 96);
        if (minX == double.MaxValue) { Inc(0, 0); Inc(_page.Width, _page.Height); }
        return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
    }

    /// <summary>Pans/zooms so the whole page content fits the viewport (for export).</summary>
    public void FitToContent(double marginPx)
    {
        var b = ContentBoundsWorld();
        if (b == null) return;
        var r = b.Value;
        double vw = ActualWidth, vh = ActualHeight;
        if (vw < 10 || vh < 10) return;
        double zx = (vw - 2 * marginPx) / r.Width;
        double zy = (vh - 2 * marginPx) / r.Height;
        float zoom = (float)Math.Clamp(Math.Min(zx, zy), 0.05, 4.0);
        float offX = (float)(marginPx - r.X * zoom);
        float offY = (float)(marginPx - r.Y * zoom);
        SetView(new Vector2(offX, offY), zoom);
    }

    /// <summary>Frames an arbitrary WORLD rectangle, the way FitToContent frames
    /// the whole page. The export pane uses it to point the viewport at the
    /// selection before a raster capture.</summary>
    public void FitToRect(Windows.Foundation.Rect r, double marginPx)
    {
        double vw = ActualWidth, vh = ActualHeight;
        if (vw < 10 || vh < 10 || r.Width <= 0 || r.Height <= 0) return;
        double zx = (vw - 2 * marginPx) / r.Width;
        double zy = (vh - 2 * marginPx) / r.Height;
        float zoom = (float)Math.Clamp(Math.Min(zx, zy), 0.05, 4.0);
        SetView(new Vector2((float)(marginPx - r.X * zoom), (float)(marginPx - r.Y * zoom)), zoom);
    }

    private void PanBy(Vector2 screenDelta)
    {
        ViewOffset += screenDelta;
        OnViewChanged();
    }

    private void OnViewChanged()
    {
        // CONCEPTS-REF 16.1: THE CANVAS IS INFINITE. Pan has no stop in any
        // direction, so NOTHING here may bound ViewOffset. Two walls used to
        // stand at this spot and both are gone:
        //
        // * The bottom/right clamp (27e999b, "Invisible-ink root cause (view
        //   teleport)"). It pinned the view inside max(page size, content) + 900
        //   world units, which on a default page is a wall about 2400 x 3100 out
        //   - roughly one page plus a screen, which is exactly the symptom the
        //   user reported. It was layer 1 of a THREE-layer fix for a palm-fling
        //   that hurled the view thousands of px past the content and then SAVED
        //   it there. Layers 2 and 3 are the ones that actually address that bug
        //   and both stay untouched: OnManipStarted rejects a touch pan within
        //   400ms of a pen, and LoadPage self-heals a restored view that shows
        //   none of the page's content by jumping to it. This clamp added no
        //   protection those two do not already give; it only made the canvas
        //   finite.
        //
        // * The top/left OriginMargin clamp, here since 1.0, which kept the world
        //   origin within 48px of the viewport's top-left corner and so made
        //   every negative coordinate unreachable. NormalizeContent existed only
        //   to shovel pre-clamp content back inside that wall "so it stays
        //   reachable"; with no wall nothing is unreachable, so the migration and
        //   the image-drop clamp that dodged its trigger zone have gone with it.
        //
        // What is left is a VALIDITY guard, not a bound. A degenerate
        // manipulation (a zero or NaN scale) can produce a non-finite offset or
        // zoom, and one of those poisons every ToWorld() that follows - the view
        // never recovers, and the page saves the poison. Such a value is refused
        // and the last good one kept. Any FINITE offset, however far out, is
        // accepted: there is no distance at which panning stops.
        if (float.IsFinite(ViewOffset.X) && float.IsFinite(ViewOffset.Y))
            _lastGoodOffset = ViewOffset;
        else
            ViewOffset = _lastGoodOffset;
        if (float.IsFinite(ViewZoom) && ViewZoom > 0f)
            _lastGoodZoom = ViewZoom;
        else
            ViewZoom = _lastGoodZoom;
        if (_page != null)
        {
            _page.ViewX = ViewOffset.X;
            _page.ViewY = ViewOffset.Y;
            _page.ViewZoom = ViewZoom;
        }
        if (_textTransform.ScaleX != ViewZoom) _textTransform.ScaleX = ViewZoom;
        if (_textTransform.ScaleY != ViewZoom) _textTransform.ScaleY = ViewZoom;
        if (_textTransform.TranslateX != ViewOffset.X) _textTransform.TranslateX = ViewOffset.X;
        if (_textTransform.TranslateY != ViewOffset.Y) _textTransform.TranslateY = ViewOffset.Y;
        TrackViewVelocity();
        if (!ExportChromeless)
        {
            _lastViewChangeMs = Environment.TickCount64;
            _zoomSettleTimer.Stop();
            _zoomSettleTimer.Start();
        }
        _canvas.Invalidate();
        ViewChanged?.Invoke();
    }

    /// <summary>80: a view that has come to rest is moved to the nearest whole screen pixel, less than half a pixel
    /// away, so that finished ink looks the same as ink drawn just now. True when it moved.</summary>
    private bool RestOnPixels()
    {
        if (ExportChromeless || _gestureTool != null || _touchPanActive || _mousePanning) return false;
        double d = 1;
        try { d = _canvas.Dpi / 96.0; } catch { }
        var rest = new Vector2((float)(Math.Round(ViewOffset.X * d) / d), (float)(Math.Round(ViewOffset.Y * d) / d));
        if (!float.IsFinite(rest.X) || !float.IsFinite(rest.Y) || Vector2.DistanceSquared(rest, ViewOffset) < 1e-6f) return false;
        ViewOffset = _lastGoodOffset = rest;
        if (_page != null) { _page.ViewX = rest.X; _page.ViewY = rest.Y; }
        _textTransform.TranslateX = rest.X;
        _textTransform.TranslateY = rest.Y;
        ViewChanged?.Invoke();
        return true;
    }

    private void OnManipStarted(object sender, ManipulationStartedRoutedEventArgs e)
    {
        _touchPanActive =
            e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch &&
            _gestureTool == null && !_replaying &&
            // a palm resting near an active pen must not pan the page (#inkfix)
            Environment.TickCount64 - _lastPenSeenMs > 400;
        if (_touchPanActive) AutosavePolicy.NoteInput();
    }

    private void OnManipDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (!_touchPanActive || _gestureTool != null) return;
        AutosavePolicy.NoteInput();
        // While the ruler is shown, a two-finger twist tilts it to any angle (#21).
        if (RulerMode && Math.Abs(e.Delta.Rotation) > 0.01)
        {
            RulerAngle += e.Delta.Rotation;
            RulerAngleChanged?.Invoke(RulerAngle);
            _canvas.Invalidate();
        }
        bool scaled = Math.Abs(e.Delta.Scale - 1f) > 0.001f;
        var pan = new Vector2((float)e.Delta.Translation.X, (float)e.Delta.Translation.Y);
        if (scaled)
        {
            var pivot = new Vector2((float)e.Position.X, (float)e.Position.Y);
            float newZoom = Math.Clamp(ViewZoom * e.Delta.Scale, MinZoom, MaxZoom);
            var world = ToWorld(pivot);
            ViewZoom = newZoom;
            ViewOffset = pivot - world * newZoom + pan;
            OnViewChanged();
            _zoomSettleTimer.Stop();
            _zoomSettleTimer.Start();
        }
        else if (pan != Vector2.Zero)
        {
            PanBy(pan);
        }
    }

    private void OnManipCompleted(object sender, ManipulationCompletedRoutedEventArgs e) =>
        EndTouchPan();

    private void EndTouchPan()
    {
        if (!_touchPanActive) return;
        _touchPanActive = false;
        ScheduleSettledRepaint();
    }

    private void ScheduleSettledRepaint()
    {
        if (_zoomSettleTimer.IsEnabled) return;
        if (Environment.TickCount64 - _lastViewChangeMs >= 200)
            _canvas.Invalidate();
        else
            _zoomSettleTimer.Start();
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        AutosavePolicy.NoteInput();
        var pp = e.GetCurrentPoint(_canvas);
        int wheel = pp.Properties.MouseWheelDelta;
        var mods = e.KeyModifiers;
        if (pp.Properties.IsHorizontalMouseWheel)
        {
            // trackpad two-finger horizontal swipe
            PanBy(new Vector2(-wheel * 0.5f, 0));
            e.Handled = true;
            return;
        }
        if (mods.HasFlag(VirtualKeyModifiers.Control))
        {
            float factor = wheel > 0 ? 1.1f : 1f / 1.1f;
            ZoomAround(new Vector2((float)pp.Position.X, (float)pp.Position.Y), ViewZoom * factor);
        }
        else if (mods.HasFlag(VirtualKeyModifiers.Shift))
        {
            PanBy(new Vector2(wheel * 0.5f, 0));
        }
        else
        {
            PanBy(new Vector2(0, wheel * 0.5f));
        }
        e.Handled = true;
    }

    // =======================================================================
    // Page lifecycle
    // =======================================================================
    /// <summary>74.4: another page has just become the open one. The Layers panel ends a name
    /// being typed and a row being dragged, and shows the new page's layers.</summary>
    public event Action? PageLoaded;

    public void LoadPage(NotePage page)
    {
        // §58.10 ruling B: a page switch mid-oil-stroke ends the gesture ON THE
        // OUTGOING PAGE - committed into its tiles and its undo stack while
        // _page is still that page - before OpenPaintForPage below flushes and
        // drops its store. Without this the brush stayed live with the old
        // page's scratch and the WetPaint step would draw it over the new page.
        EndOilGesture(GestureEnd.PageSwitch);
        StopReplay();
        CancelPendingText();
        _lastFailedFlushBoxId = null;
        _pasteBorn = null;
        _page = page;
        _textMadeThisVisit.Clear();   // round 8 (59.61): every box of the page just loaded is pre-existing
        PageLoaded?.Invoke();   // 74.4
        // Evict decoded image bitmaps the new page doesn't reference — the cache
        // previously only ever grew, keeping every pasted image of the whole
        // session resident in GPU memory (#perf-roadmap).
        try
        {
            var live = new HashSet<string>(page.Shapes.Where(s => s.ImagePath != null).Select(s => s.ImagePath!));
            foreach (var stale in _bitmaps.Keys.Where(k => !live.Contains(k)).ToList())
            {
                _bitmaps[stale]?.Dispose();
                _bitmaps.Remove(stale);
                _bitmapGate.Forget(stale);
            }
        }
        catch { }
        _inkCacheDirty = true;
        _tiles.Clear();
        _liveTiles.Clear();
        _strokeCache.Clear();
        _wetStamp.Reset();
        _gridDirty = true;       // fresh page, fresh spatial index
        UndoManager.Clear();
        ClearSelection();
        _activeShape = null;
        ViewOffset = new Vector2((float)page.ViewX, (float)page.ViewY);
        // MERGE (oilpaint): HEAD's clamp, oilpaint's two lines. oilpaint
        // branched before the zoom range was consolidated and still carried
        // 0.1f/8f inline; MinZoom/MaxZoom is the one definition that replaced
        // three copies at two values, and 8f was superseded by 16f. Taking
        // oilpaint's line would have re-introduced a deliberately fixed defect.
        ViewZoom = Math.Clamp((float)page.ViewZoom, MinZoom, MaxZoom);
        // oilpaint set _contentMaxDirty here. That field is GONE - it belonged to
        // the content-normalising pass removed with the view clamp when the canvas
        // was made infinite again, and nothing recomputes a content maximum now.
        // Dropped rather than revived: reviving it would restore the mechanism the
        // infinite-canvas work deliberately deleted.
        OpenPaintForPage(page);   // flushes the outgoing page's tiles, loads this one's (§4.4)
        // Heal cells eaten by the old empty-box cleanup (#cellfix): every grid
        // slot of every table needs a TextElement, EXCEPT slots covered by a
        // merged cell's span (merges legitimately remove hidden cells).
        try
        {
            TableOps.HealDuplicateTextIds(page);
            foreach (var tb in page.Shapes.Where(s => s.Kind == ShapeKind.Table))
            {
                var cw = TableColWidths(tb);
                var rh = TableRowHeights(tb);
                bool added = false;
                for (int r = 0; r < rh.Length; r++)
                    for (int c = 0; c < cw.Length; c++)
                    {
                        bool covered = page.Texts.Any(t => t.TableId == tb.Id &&
                            r >= t.TableRow && r < t.TableRow + Math.Max(1, t.CellRowSpan) &&
                            c >= t.TableCol && c < t.TableCol + Math.Max(1, t.CellColSpan));
                        if (covered) continue;
                        page.Texts.Add(new TextElement
                        {
                            TableId = tb.Id, TableRow = r, TableCol = c,
                            X = tb.X + 4, Y = tb.Y + 2, Width = Math.Max(28, cw[c] - 8),
                            LayerKey = tb.LayerKey,   // 18.10: with its table
                        });
                        added = true;
                    }
                if (added) ReflowTableCells(tb);
            }
        }
        catch { }
        _tablesPendingLoadedRefit.Clear();
        RebuildTextLayer(notifyFlushOutcome: false, forceTeardown: true);
        OnViewChanged();
        // Self-heal corrupt saved views (#inkfix): the palm-fling bug SAVED
        // runaway offsets with the page, so on open the ink looked gone. If the
        // restored view shows none of the page's content, jump to the content.
        try
        {
            if (ActualWidth > 10 && ContentBoundsWorld() is { } cb && (cb.Width > 1 || cb.Height > 1))
            {
                var tl = ToWorld(new Vector2(0, 0));
                var br = ToWorld(new Vector2((float)ActualWidth, (float)ActualHeight));
                var vis = new Rect(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y);
                vis.Intersect(cb);
                if (vis.IsEmpty || vis.Width < 1) FitToContent(48);
            }
        }
        catch { }
    }

    // ROUND 11 (59.72): nothing in LoadPage removes anything. Round 10 took the completely empty free
    // text boxes off every page it loaded - and LoadPage also runs on a sync tick, in the export loops
    // and on a tree click on the current page, so a box emptied by hand could go mid-visit (and sync as
    // a delete to the owner's other PCs). The owner's ruling of 2026-10-20: ONE sweep per library, once
    // (LeftoverBoxes.SweepOnce, run by MainWindow when the library is first opened by this build).

    // NormalizeContent stood here: a load-time migration that shifted every
    // stroke, text and shape down-right whenever anything sat more than 10 world
    // units above or left of the origin. Its whole purpose was the OriginMargin
    // wall - content out there could not be panned to, so it was moved where it
    // could. 16.1 removes the wall, which removes the premise: negative
    // coordinates are now ordinary canvas. Keeping the migration would have been
    // strictly worse than the bug it fixed, because ink the user had just drawn
    // up and to the left would be silently relocated on the next page load -
    // which is the "#27-batch2" failure (an equation insert moving the notes)
    // turned from an edge case into the normal path.

    /// <summary>True while the MOUSE TOOL is the live tool (17.10).
    ///
    /// <para>Every test that used to read <c>Tool == ToolType.Select</c> reads
    /// this instead. <see cref="SetTool"/> folds <c>Select</c> into
    /// <c>Mouse</c>, so the property can never be <c>Select</c> and this is
    /// simply the new spelling - but it is a named property rather than a bare
    /// comparison because there are a dozen sites and the fold has to be
    /// impossible to half-apply.</para></summary>
    public bool MouseTool => Tool == ToolType.Mouse;

    public void SetTool(ToolType tool)
    {
        // 17.10 folds the lasso into the MOUSE TOOL. Select is kept in the enum
        // because a dial sector or a pen-row cell stores its tag by NAME and
        // every library.json in existence spells it "Select" - but it is folded
        // here, on the way in, so exactly one of the two is ever live and no
        // downstream test has to know about both.
        if (tool == ToolType.Select) tool = ToolType.Mouse;
        // §58.11: a tool switch that arrives while an oil stroke is still under
        // the pen ENDS that stroke - committed as a lift would commit it - and
        // the pen gesture carrying it. Before this the brush stayed live across
        // the switch, its scratch drawn above all ink, and the pen's remaining
        // moves kept painting oil under whatever tool was now chosen.
        EndOilGesture(GestureEnd.ToolSwitch);
        Tool = tool;
        // 11.4 item 29: the ruler IS a tool now, so the straightedge follows the
        // selection instead of a separate switch on the top bar. Selecting any
        // other tool puts it away - which is what made the old toggle awkward,
        // since it could be left on under a tool that had no use for it.
        RulerMode = tool == ToolType.Ruler;
        CancelPendingText();
        // 17.11's rotate tool acts ON the selection, so unlike every other tool
        // it must not clear it: choosing it in order to turn what you just
        // lassoed would otherwise throw the lasso away first. Pan does not touch
        // the selection either - it moves the view, not the page.
        if (tool is not (ToolType.Mouse or ToolType.Rotate or ToolType.Pan))
        {
            _activeShape = null;
            ClearSelection();
        }
        SyncTextLayerHitTest();
        _canvas.Invalidate();
    }

    public void Refresh() => _canvas.Invalidate();

    /// <summary>§46.2 probe only: the colour table out of an RTF string. Every
    /// call site is behind <see cref="GeometryProbe.On"/>, so this does not run
    /// unless <c>QUILL_GEOM_PROBE</c> names a file.</summary>
    private static string ProbeCtbl(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return "(empty)";
        int i = rtf.IndexOf("\\colortbl", System.StringComparison.Ordinal);
        if (i < 0) return "(no colortbl)";
        int end = rtf.IndexOf('}', i);
        if (end < 0) end = System.Math.Min(rtf.Length - 1, i + 90);
        return rtf.Substring(i, System.Math.Min(end - i + 1, 120));
    }

    /// <summary>§50: the control's own serialisation of a box, captured the
    /// moment something reached that box — focus, in every case the app has.
    /// Absent means nothing has been near this box since it was built.
    ///
    /// <para>Captured at REACH rather than at build on purpose. 40.5/43.1
    /// established that the template pushes <c>Foreground</c> into the document
    /// after <c>Loaded</c>, so a baseline taken inside <c>BuildTextUi</c> would
    /// differ from the settled document and report a change nobody made. Nobody
    /// can focus a box that has not finished loading.</para></summary>
    private readonly Dictionary<Guid, string?> _textReached = new();

    /// <summary>§50: boxes Quill itself has edited on the user's behalf with no
    /// focus involved — 25.5's whole-box recolour is the one path that does
    /// that. Always written back, comparison or no comparison.</summary>
    private readonly HashSet<Guid> _textTouched = new();

    /// <summary>56.9: per box, the live serialisation a REFUSED trim's restore
    /// left behind in this release (see <c>TextTrim.FlushBox</c>). While the
    /// live document is exactly that, a second flush before the box is torn
    /// down - <c>RecolourSelection</c> flushes twice - stores nothing, so the
    /// restore's extra paragraph never reaches the model. Cleared with the
    /// reach latches, by every path that clears them.</summary>
    private readonly Dictionary<Guid, string> _trimRefused = new();

    /// <summary>59.41 (round 6): per box, the model's text from BEFORE the first
    /// edit this reach wrote over it (<c>TextTrim.FlushBox</c>); an empty string
    /// records that the model WAS empty (a new box). When the live box returns to
    /// the document it was reached with - an Undo of a paste, a typed character
    /// deleted - the model gets back what the box shows: this text when it has
    /// the box's words, else the box's own serialisation (round 7,
    /// <c>TextFlushPolicy.StoredToRestore</c>), so that library.json never keeps
    /// text the box no longer shows and never an empty or older text over words
    /// it does. Cleared with the reach latches, by every path that clears them.</summary>
    private readonly Dictionary<Guid, string> _textStoredBeforeEdit = new();

    /// <summary>ROUND 8 (59.61): the boxes the Text tool or a paste MADE since the
    /// current page was loaded (<c>SpawnTextBox</c> adds, <c>LoadPage</c> and the
    /// box's discard forget). A release discards an empty box only if it is one of
    /// these (<see cref="PasteRoute.DiscardEmptyOnRelease"/>): a box that was already
    /// on the page when it was loaded is the user's, and a release does not
    /// decide it should vanish.</summary>
    private readonly HashSet<Guid> _textMadeThisVisit = new();

    /// <summary>§50: the box has been reached, so record what its document looked
    /// like at that moment. Once per build — a second focus must not move the
    /// baseline forward over an edit made during the first.</summary>
    private void NoteTextReached(Guid id, RichEditBox box)
    {
        if (_textReached.ContainsKey(id)) return;
        try
        {
            box.Document.GetText(TextGetOptions.FormatRtf, out string at);
            _textReached[id] = at;
        }
        catch
        {
            // A box that cannot be read cannot be compared. Record the reach
            // with no baseline; TextFlushPolicy then falls back to writing,
            // which is the behaviour that predates §50.
            _textReached[id] = null;
        }
    }

    /// <summary>§50: Quill edited this box without anyone focusing it.</summary>
    private void NoteTextTouched(Guid id) => _textTouched.Add(id);

    /// <summary>Stores each live <c>RichEditBox</c>'s document back into its
    /// model — but only for a box something has actually been near.
    ///
    /// <para><b>§50: an untouched box is NOT written back, and that is the whole
    /// of the fix.</b> Windows' RTF writer is not idempotent: <c>SetText</c> then
    /// <c>GetText</c> returns the document plus one empty paragraph, the six
    /// characters <c>\par\r\n</c>. Writing that back unconditionally — which is
    /// what this method did at some thirty call sites — made the extra paragraph
    /// part of the stored document, so the next open added another. All 106
    /// stored notes carry the result; 20.8% of the library's RTF is empty
    /// paragraphs. The decision now lives in <see cref="TextFlushPolicy"/>,
    /// which is a plain function over strings so a harness can link it.</para>
    ///
    /// <para><b>The cheap refusal comes first.</b> A page of boxes nobody has
    /// been near costs no <c>GetText</c> at all now, where before it cost one
    /// full RTF serialisation per box per flush — and this runs on every save,
    /// every undo, every page change and every export.</para></summary>
    public void FlushTexts() => FlushTexts(releasing: false);

    /// <summary>§56: the same flush, told whether the live boxes are about to
    /// be RELEASED — torn down by <see cref="RebuildTextLayer"/>, by a page
    /// switch, or by the window closing. Only a releasing flush may drop an
    /// edited box's trailing empty paragraphs ("trim on next edit only"), because
    /// the trim deletes through the live document: on a box that outlives the
    /// flush it would take blank lines out from under a caret that may be on
    /// them, and it would sit on top of the control's own undo stack, where one
    /// Ctrl+Z in the box (MainWindow routes Ctrl+Z to the RichEditBox whenever
    /// one has focus) would bring the paragraphs back. A released box has
    /// neither a caret nor an undo history anyone can reach again. Every other
    /// flush behaves exactly as §50 left it.</summary>
    private Guid? _lastFailedFlushBoxId;

    /// <summary>Speed round 2, step 2 (F6): latched true whenever any
    /// ordinary or releasing text flush writes a changed RTF string into a
    /// text element, or a release sweep discards an empty box made this visit.
    /// Cleared only by <see cref="ClearUnsavedFlushChange"/> after
    /// <c>LibraryStore.Save</c>, so an earlier gate or in-page flush cannot
    /// hide an edit from the departure save check that follows.</summary>
    public bool HasUnsavedFlushChange { get; private set; }

    public void ClearUnsavedFlushChange() => HasUnsavedFlushChange = false;

    public void FlushTexts(bool releasing)
    {
        if (_page == null) return;
        var page = _page;
        _lastFailedFlushBoxId = null;
        TextFlushSafety.FlushAll(_textUi, entry =>
        {
            var (id, ui) = entry;
            var model = page.Texts.FirstOrDefault(t => t.Id == id);
            if (model == null) return;
            try
            {
                bool reached = _textReached.ContainsKey(id);
                bool touched = _textTouched.Contains(id);
                _textReached.TryGetValue(id, out string? baseline);
                _trimRefused.TryGetValue(id, out string? refusedLive);
                _textStoredBeforeEdit.TryGetValue(id, out string? storedBeforeEdit);
                // §50 and §56, in order: NeedsTheDocument, ShouldWriteBack on the
                // UNTRIMMED document (so the trim can never be the difference that
                // makes a box look edited), 56.9's refused-trim latch, MayTrim, the
                // trim. 56.9: the whole per-box step lives in Services/TextTrim.cs
                // so that tools/TrimEngineProof can compile it and replay this
                // flush order against the RichEdit engine this box is built on.
                var outcome = TextTrim.FlushBox(ui.Box.Document, model.Rtf, reached, touched, baseline, releasing,
                                                model.TableId != null, ref refusedLive, ref storedBeforeEdit, out string? live, out string? toStore);
                if (refusedLive is null) _trimRefused.Remove(id);
                else _trimRefused[id] = refusedLive;
                if (storedBeforeEdit is null) _textStoredBeforeEdit.Remove(id);
                else _textStoredBeforeEdit[id] = storedBeforeEdit;
                // §46.2: this is where a flattened document is written OVER the
                // model, so the probe records what is about to be saved.
                if (GeometryProbe.On && live != null)
                {
                    GeometryProbe.Write("[3.3]", $"flush id={id} -> {ProbeCtbl(live)}");
                    if (outcome == TextTrim.FlushOutcome.NotWritten)
                        GeometryProbe.Write("[8.7]", $"flush id={id} SKIPPED reached={reached} touched={touched}");
                    else if (outcome == TextTrim.FlushOutcome.RefusalKept)
                        GeometryProbe.Write("[8.7]", $"flush id={id} KEPT the untrimmed edit over a refused trim's restore");
                    else if (outcome == TextTrim.FlushOutcome.Trimmed && toStore != null)
                        GeometryProbe.Write("[8.7]", $"flush id={id} TRIMMED {live.Length} -> {toStore.Length}");
                    else if (outcome == TextTrim.FlushOutcome.Restored)
                        GeometryProbe.Write("[8.7]", $"flush id={id} RESTORED: the box is back at its reach baseline and the model gets what it shows (the pre-edit text if that is its words, else the box's own serialisation)");
                }
                if (toStore != null)
                {
                    if (!string.Equals(model.Rtf, toStore, StringComparison.Ordinal))
                        HasUnsavedFlushChange = true;
                    model.Rtf = toStore;
                    page.InvalidateSaveCache();   // 71.4: this page may not be the one the store has registered
                }
            }
            catch
            {
                _lastFailedFlushBoxId ??= id;
                throw;
            }
        });
    }

    /// <summary>Audit 20.10 round 4b (L1/L3): when the user chooses Stay after a flush
    /// failure, returns keyboard focus to the unflushable text box if it is still live
    /// so they can copy its live text right away.</summary>
    public bool FocusUnflushableTextBox()
    {
        try
        {
            RichEditBox? target = null;
            if (_lastFailedFlushBoxId is Guid id && _textUi.TryGetValue(id, out var ui))
                target = ui.Box;
            target ??= ActiveTextBox ?? LastTextBox;
            if (target == null) return false;
            bool ok = target.Focus(FocusState.Programmatic);
            if (ok)
            {
                ActiveTextBox = target;
                ActiveTextChanged?.Invoke(target);
            }
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public bool TryFlushForExport() => FlushTextsGuarded(stopOnFail: true);

    private bool FlushTextsGuarded(bool releasing = false, bool notify = true, bool stopOnFail = false)
    {
        var pageId = _page?.Id ?? Guid.Empty;
        return TextFlushSafety.TryFlush(
            () => FlushTexts(releasing),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed: {ex.GetType().Name}: {ex.Message}"),
            notify ? ok =>
            {
                if (!ok && stopOnFail) TextFlushStopped?.Invoke(pageId);
                else TextFlushOutcome?.Invoke(pageId, ok);
            } : null);
    }

    /// <summary>Flushes live text boxes prior to an operation that mutates
    /// <see cref="TextElement.Rtf"/> in the model and then rebuilds the text
    /// layer, clearing the live UI map and reach/touch latches so
    /// <see cref="RebuildTextLayer"/>'s own flush does not overwrite the newly
    /// mutated model RTF with the stale pre-operation <c>RichEditBox</c> document.
    /// Stops without tearing down live boxes when the guarded flush fails.</summary>
    private bool FlushAndDisarmTexts()
    {
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(releasing: true, stopOnFail: true))) return false;
        _textLayer.Children.Clear();
        _textUi.Clear();
        _textReached.Clear();
        _textTouched.Clear();
        _trimRefused.Clear();
        _textStoredBeforeEdit.Clear();
        ActiveTextBox = null;
        LastTextBox = null;
        return true;
    }

    // =======================================================================
    // Undo / redo
    // =======================================================================
    public void Undo()
    {
        if (_page == null || _replaying) return;
        // §58.11 ruling R4: Ctrl+Z (or the undo button, the dial, the History
        // panel - every undo reaches here) pressed while a stroke is still under
        // the pen CANCELS THAT STROKE, for every pen, and runs no history:
        // nothing is pushed, nothing popped. Round 2 (58.10.2) committed an oil
        // stroke and then undid it, and let a vector stroke draw on through the
        // undo; both are replaced by this.
        if (GestureRules.OnHistoryKey(StrokeInProgress) == HistoryKeyOutcome.CancelStroke)
        {
            CancelStrokeInProgress(GestureEnd.Undo);
            return;
        }
        var act = UndoManager.PeekUndo;
        bool touchesText = act?.TouchesText ?? true;
        if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return;
        _afterUndoFlush?.Invoke();   // 59.42: only RemovePastedBoxIfUndone sets it
        bool restoredPastedBox = RestorePastedBoxBeforeUndo(act);
        UndoManager.Undo(_page);
        PruneStrokeCache();
        _gridDirty = true;
        _activeShape = null; // don't leave a removed shape's selection box behind
        ClearSelection();
        // rebuilding every RichEditBox is expensive on text-heavy pages — only
        // do it when the undone action could actually change the text layer
        if (touchesText)
        {
            TableOps.SyncAllTablesToGrid(_page);
            RebuildTextLayer();
            RefitTablesForLayoutAction(act);
        }
        if (restoredPastedBox)
        {
            if (!TakeKeyboardForSurface())
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!TakeKeyboardForSurface() && GeometryProbe.On)
                        GeometryProbe.Write("[8.7]", "pasted box removed: the surface could not take the keyboard");
                });
            }
        }
        if (act != null) FlashAction(act);
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void Redo()
    {
        if (_page == null || _replaying) return;
        // §58.12: Redo mid-stroke is NOT covered by ruling R4, which is about
        // undo. With NOTHING to redo the key does nothing at all and the stroke
        // carries on (round 3 threw the live stroke away here). With something
        // to redo it does what Undo does - cancels the stroke under the pen and
        // touches no history, so the redo stack is kept - which is an
        // ASSUMPTION the owner can overturn (58.11.6). Round 2 committed the
        // stroke first, and that new edit emptied the redo stack.
        switch (GestureRules.OnRedoKey(StrokeInProgress, UndoManager.CanRedo))
        {
            case HistoryKeyOutcome.Ignore:
                return;
            case HistoryKeyOutcome.CancelStroke:
                CancelStrokeInProgress(GestureEnd.Redo);
                return;
        }
        var act = UndoManager.PeekRedo;
        bool touchesText = act?.TouchesText ?? true;
        if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return;
        UndoManager.Redo(_page);
        PruneStrokeCache();
        _gridDirty = true;
        _activeShape = null;
        ClearSelection();
        if (touchesText)
        {
            TableOps.SyncAllTablesToGrid(_page);
            RebuildTextLayer();
            RefitTablesForLayoutAction(act);
        }
        if (act != null) FlashAction(act);
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    /// <summary>§58.11 R4: is a pen or brush stroke under the pen right now?
    /// The decision is <see cref="GestureRules.StrokeInProgress"/>
    /// (Win2D-free, run by tools/LayerRoundTrip); this only hands it the
    /// surface's state.</summary>
    private bool StrokeInProgress => GestureRules.StrokeInProgress(
        pointerDown: _activePointer != null,
        penGesture: _gestureTool == ToolType.Pen,
        hasWet: _wet != null,
        shapeAdjust: _shapeAdjust && _adjustShape != null,
        oilActive: OilGestureActive);

    /// <summary>
    /// §58.11 R4: CANCELS the stroke under the pen. Nothing is committed and
    /// no history is touched, with one exception that restores rather than
    /// changes it (below).
    ///
    /// <list type="bullet">
    /// <item>OIL: the brush is DISCARDED (<see cref="OilBrush.Discard"/>): the
    /// wet scratch is dropped, and any part of the stroke a mid-gesture flush
    /// (ScratchTileFlushLimit) already composited into the tiles is put back
    /// to its pre-gesture bytes - no PaintTilesAction is pushed.</item>
    /// <item>VECTOR (every other pen, the ruler, a hold-snapped shape): the wet
    /// points or the shape being adjusted were never pushed; they are
    /// dropped.</item>
    /// <item>THE PEN-REPAIR BRIDGE: a stroke that RESUMED the previous one
    /// (pen-down within 200 ms where it ended) took that stroke's own entry off
    /// the undo stack at pen-down. Cancelling puts the same entry and the same
    /// stroke back, redo stack untouched (<see cref="UndoRedoManager.PutBack"/>),
    /// so the history is exactly what it was before the press.</item>
    /// </list>
    /// Then the pen gesture ends and capture is released: the pen draws nothing
    /// more until it is lifted and pressed again.
    /// </summary>
    private void CancelStrokeInProgress(GestureEnd why)
    {
        RestoreResumedStroke();
        EndOilGesture(why);   // OilOutcome(Undo/Redo) is Discard; ends the pen gesture too
        if (_gestureTool == ToolType.Pen)
        {
            ResetGesture();
            try { _canvas.ReleasePointerCaptures(); } catch { }
        }
        _settleShape = null;   // a snapped shape that never landed has nothing to pulse
        _canvas.Invalidate();
    }

    // §58.11 R4: the stroke the pen-repair bridge resumed at pen-down, and the
    // undo entry it took off the stack to do so; cleared by ResetGesture, which
    // every gesture end runs, so they only ever describe the LIVE gesture.
    private PenStroke? _resumedStroke;
    private IPageAction? _resumedAction;

    private void RestoreResumedStroke()
    {
        var rs = _resumedStroke;
        var ra = _resumedAction;
        _resumedStroke = null;
        _resumedAction = null;
        if (rs == null || _page == null || _page.Strokes.Contains(rs)) return;
        if (ra != null) UndoManager.PutBack(ra, _page);
        else _page.Strokes.Add(rs);
        _gridDirty = true;
        _inkCacheDirty = true;
        ContentChanged?.Invoke();
    }

    // ---- comment pins + undo flash (#roadmap) ----
    private void FlashAction(IPageAction act)
    {
        try
        {
            if (_page != null && act.AffectedBounds(_page) is { } r && r.Width >= 0 && r.Height >= 0)
            {
                _flashRect = r;
                _flashStartMs = Environment.TickCount64;
            }
        }
        catch { }
    }

    private PageComment? HitComment(Vector2 world)
    {
        if (_page == null) return null;
        float r = 14f / ViewZoom;
        for (int i = _page.Comments.Count - 1; i >= 0; i--)   // topmost first
        {
            var c = _page.Comments[i];
            if (c.Resolved && !ShowResolvedComments) continue;
            if (Vector2.Distance(world, new Vector2((float)c.X, (float)c.Y)) <= r) return c;
        }
        return null;
    }

    // `owner` is the page the pin is on, taken when the flyout or panel opened. It is NOT always
    // _page: an export can turn the page under an open flyout (CONCEPTS-REF 71.4).
    public void ResolveComment(NotePage owner, PageComment c, bool resolved)
    {
        PageWrites.SetCommentResolved(owner, c, resolved);
        ContentChanged?.Invoke();
        _canvas.Invalidate();
    }

    public void DeleteComment(NotePage owner, PageComment c)
    {
        PageWrites.RemoveComment(owner, c);
        ContentChanged?.Invoke();
        _canvas.Invalidate();
    }

    public void SetCommentText(NotePage owner, PageComment c, string text)
    {
        PageWrites.SetCommentText(owner, c, text);
        ContentChanged?.Invoke();
        _canvas.Invalidate();
    }

    // =======================================================================
    // Selection
    // =======================================================================
    public void ClearSelection()
    {
        _selected.Clear();
        _selectedSet.Clear();
        _selShapes.Clear();
        _selShapeSet.Clear();
        _selTexts.Clear();
        _textMoveOrig.Clear();
        _selBounds = Rect.Empty;
        _movingSel = false;
        _moveDx = _moveDy = 0;
        SyncTextLayerHitTest();
        PublishSelection();
        _canvas.Invalidate();
    }

    private bool HasMultiSelection => _selected.Count > 0 || _selShapes.Count > 0 || _selTexts.Count > 0;

    public bool HasSelection => HasMultiSelection;

    /// <summary>True when Delete should remove something: a multi-selection or
    /// the active shape/image.</summary>
    public bool HasDeletable => HasMultiSelection || _activeShape != null;

    public bool DeleteSelection()
    {
        // 16.2's padlock. A lock that stops a drag but not a delete is not a
        // lock; the waste bin greys instead, so the refusal is visible before it
        // is attempted rather than after.
        if (_page == null || AnyLocked) return false;
        // owner ruling 2026-12-20 (TODO 8.46): DELETE FOLLOWS THE SELECTION - the same subject the copy and the
        // cut use (CanvasSubject.Of). The active shape is the subject only when nothing is multi-selected, so a
        // table clicked and then "Select this row" clears the row's cells and never removes the table.
        if (!HasMultiSelection && _activeShape != null)
        {
            int idx = _page.Shapes.IndexOf(_activeShape);
            if (idx < 0) return false;
            // a whole table takes its cells with it (8.47): the live boxes are flushed first and torn down
            // after, and a failed flush stops here (nothing is removed)
            bool wholeTable = _activeShape.Kind == ShapeKind.Table;
            if (wholeTable && !FlushAndDisarmTexts()) return false;
            var removeActive = new RemoveShapesAction(new List<(int, ShapeElement)> { (idx, _activeShape) });
            PushAction(removeActive, _page);
            _activeShape = null;
            if (wholeTable) RebuildTextLayer();
            _canvas.Invalidate();
            ContentChanged?.Invoke();
            return true;
        }
        if (!HasMultiSelection) return false;
        var strokes = _selected.ToList();
        var shapes = _selShapes.ToList();
        var texts = _selTexts.ToList();
        if (TableOps.HasSurvivingTableCells(shapes, texts))
        {
            if (!FlushAndDisarmTexts()) return false;
        }
        else if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        PushAction(TableOps.BuildDeleteOrClearSelectionAction(strokes, shapes, texts), _page);
        if (_activeShape != null && !_page.Shapes.Contains(_activeShape)) _activeShape = null;
        ClearSelection();
        RebuildTextLayer();
        ContentChanged?.Invoke();
        return true;
    }

    /// <summary>ROUND 10 (59.68, the owner's ruling of 2026-10-19): THE ELEMENTS A CUT COPIED, by
    /// identity, taken at the key press right after <see cref="CopySelection"/> made its clones. The
    /// cut deletes these - not whatever is selected when the copy lands up to about 600 ms later.
    /// Empty when nothing is selected.
    ///
    /// <para>ROUND 11 (59.72): these are the subject <see cref="CopySelection"/> cloned its copy from
    /// (<c>_lastCopied</c>), not a second reading of the live selection in a second order - so the cut
    /// cannot delete what the copy did not hold.</para></summary>
    public CutTarget CaptureCutTarget() => CutTarget.Capture(_lastCopied);

    /// <summary>save-flush: true when the last <see cref="DeleteCutTarget"/> deleted nothing because a live text
    /// box could not be flushed (the flush has already told the user, so the window does not add "nothing was
    /// removed" to it).</summary>
    public bool LastCutStoppedByFlush { get; private set; }

    /// <summary>ROUND 10 (59.68): the deletion of a cut, once its copy has landed. Deletes exactly
    /// <paramref name="target"/>'s elements that are still on the page (as the one undoable action
    /// the Delete key makes), lets the live selection go of exactly those, and leaves any other
    /// selection the user has made meanwhile alone. Nothing happens when none is left on the page or
    /// one of them is padlocked (the Delete key's own rule).
    ///
    /// <para>ROUND 11 (59.72): returns whether anything was removed, so a cut that removed nothing
    /// (every captured element had left the page, or a padlock refused) does not say "Cut.".</para></summary>
    public bool DeleteCutTarget(CutTarget target)
    {
        LastCutStoppedByFlush = false;
        if (_page == null) return false;
        // save-flush: a cut that cannot flush its live text boxes deletes nothing (a broken box's stale
        // stored text would be deleted with the box); the flush says so itself
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) { LastCutStoppedByFlush = true; return false; }
        var plan = target.Plan(_page);
        if (plan == null) return false;
        if (TableOps.ShouldDisarmBeforeUndoRedo(plan.Action) && !FlushAndDisarmTexts()) { LastCutStoppedByFlush = true; return false; }
        PushAction(plan.Action, _page);
        var goneStrokes = new HashSet<PenStroke>(plan.Strokes);
        var goneShapes = new HashSet<ShapeElement>(plan.Shapes);
        var goneTexts = new HashSet<TextElement>(plan.Texts);
        _selected.RemoveAll(goneStrokes.Contains);
        foreach (var s in plan.Strokes) _selectedSet.Remove(s);
        _selShapes.RemoveAll(goneShapes.Contains);
        foreach (var sh in plan.Shapes) _selShapeSet.Remove(sh);
        _selTexts.RemoveAll(goneTexts.Contains);
        foreach (var tx in plan.Texts) _textMoveOrig.Remove(tx);
        if (plan.Active != null && ReferenceEquals(_activeShape, plan.Active)) _activeShape = null;
        if (!HasMultiSelection) { _movingSel = false; _moveDx = _moveDy = 0; }
        RecomputeSelectionBounds();   // publishes what is still selected (nothing, when the selection was the cut)
        if (plan.Action.TouchesText) RebuildTextLayer();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }

    public void DuplicateSelection()
    {
        if (_page == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;

        const float offset = 40f;

        // One rule for both branches, and it lives on the models
        // (Models/ElementClone.cs) so it can be proved headlessly rather than
        // asserted: tools/CloneRoundTrip runs this exact function. What used to be
        // here was two hand-written initialiser lists that had drifted apart, and
        // between them they dropped the padlock, the layer key, the pen, the
        // opacity and every table cell's styling.
        var (clonedStrokes, clonedShapes, clonedTexts) = _activeShape != null
            ? ElementClone.Duplicate(Array.Empty<PenStroke>(), new[] { _activeShape },
                                     Array.Empty<TextElement>(), _page.Texts, offset)
            : HasMultiSelection
                ? ElementClone.Duplicate(_selected, _selShapes, _selTexts, _page.Texts, offset)
                : (new List<PenStroke>(), new List<ShapeElement>(), new List<TextElement>());

        if (clonedStrokes.Count > 0 || clonedShapes.Count > 0 || clonedTexts.Count > 0)
        {
            PushAction(new AddMixedAction(clonedStrokes, clonedShapes, clonedTexts), _page);
            ClearSelection();
            _activeShape = null;

            if (clonedShapes.Count == 1 && clonedStrokes.Count == 0 && clonedTexts.Count == 0)
            {
                _activeShape = clonedShapes[0];
            }
            else
            {
                foreach (var s in clonedStrokes) _selected.Add(s);
                foreach (var sh in clonedShapes) _selShapes.Add(sh);
                foreach (var t in clonedTexts) _selTexts.Add(t);
                RecomputeSelectionBounds();
            }

            RebuildTextLayer();
            _canvas.Invalidate();
            ContentChanged?.Invoke();
        }
    }

    // =======================================================================
    // Replay
    // =======================================================================
    public void StartReplay()
    {
        if (_page == null || _page.Strokes.Count == 0) return;
        ClearSelection();
        _replaying = true;
        _replayStroke = 0;
        _replayPoint = 0;
        _textLayer.Visibility = Visibility.Collapsed;
        _replayTimer.Start();
        _canvas.Invalidate();
    }

    public void StopReplay()
    {
        if (!_replaying) return;
        _replayTimer.Stop();
        _replaying = false;
        _textLayer.Visibility = Visibility.Visible;
        _canvas.Invalidate();
        ReplayEnded?.Invoke();
    }

    private void ReplayTick(object? sender, object e)
    {
        if (_page == null || _replayStroke >= _page.Strokes.Count)
        {
            StopReplay();
            return;
        }
        var cur = _page.Strokes[_replayStroke];
        _replayPoint += Math.Max(2, cur.Points.Count / 30);
        if (_replayPoint >= cur.Points.Count)
        {
            _replayStroke++;
            _replayPoint = 0;
        }
        _canvas.Invalidate();
    }

    // =======================================================================
    // Pointer input
    // =======================================================================
    private float EraserRadius => EraserSize > 0 ? (float)EraserSize : Math.Max(8f, PenSize * 2.2f);

    // The pen's eraser tip / inverted end / extra barrel buttons all act as an
    // eraser. Shared by pointer-down routing and the hover-cursor detection.
    private static bool IsEraserButtons(Microsoft.UI.Input.PointerPointProperties p, bool isPen) =>
        p.IsEraser || p.IsInverted ||
        (isPen && (p.IsXButton1Pressed || p.IsXButton2Pressed || p.IsMiddleButtonPressed));

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_page == null || _replaying) return;
        CancelPendingText(); // a fresh press dismisses any blinking caret
        AutosavePolicy.NoteInput();
        // _skipNextRightTap is a one-shot that is only ever cleared by being
        // CONSUMED, so a gesture that arms it and then draws no RightTapped -
        // the barrel button's, which the recogniser raises unreliably over a
        // Win2D canvas - leaves it armed to eat somebody else's menu later.
        // Cleared here too (belt and suspenders: whatever armed it belonged to
        // the gesture that has just ended), but this is no longer the actual
        // bound - see the time check in OnRightTapped (4.3). A RightTapped
        // raised by the Menu key / Shift+F10 reaches OnRightTapped with no
        // PointerPressed in front of it at all, so a reset that only fires on
        // the next press could never catch that case by itself.
        _skipNextRightTap = false;
        var pp = e.GetCurrentPoint(_canvas);
        var props = pp.Properties;
        var device = e.Pointer.PointerDeviceType;
        bool isPen = device == Microsoft.UI.Input.PointerDeviceType.Pen;
        if (isPen) _lastPenSeenMs = Environment.TickCount64;   // (#inkfix)
        bool isMouse = device == Microsoft.UI.Input.PointerDeviceType.Mouse;
        var screen = new Vector2((float)pp.Position.X, (float)pp.Position.Y);
        var pos = ToWorld(screen);

        // Comment mode is modal: a press opens the pin under it, or drops a new
        // one, and never draws (#roadmap). Right-click still reaches the menu.
        if (CommentMode && !props.IsRightButtonPressed)
        {
            var hit = HitComment(pos);
            if (hit == null)
            {
                hit = new PageComment { X = pos.X, Y = pos.Y };
                PageWrites.AddComment(_page, hit);
                ContentChanged?.Invoke();
                _canvas.Invalidate();
            }
            CommentActivated?.Invoke(_page, hit, new Point(screen.X, screen.Y));
            e.Handled = true;
            return;
        }

        // middle-mouse drag pans
        if (isMouse && props.IsMiddleButtonPressed)
        {
            TakeOverGesture(e.Pointer.PointerId, GestureEnd.TakeoverPan);   // §58.11, first
            _mousePanning = true;
            _mousePanLast = screen;
            _canvas.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }
        // Right-button DRAG lassos; right-button TAP opens the context menu (#44).
        // Over an existing selection the tap keeps it (menu applies to it) and a
        // drag moves it — mirroring the pen's barrel button.
        if (isMouse && props.IsRightButtonPressed)
        {
            TakeOverGesture(e.Pointer.PointerId, GestureEnd.TakeoverOther);   // §58.11, first
            _barrelGesture = true;   // reuse the barrel tap-vs-drag machinery
            _barrelMoved = false;
            _barrelStartScreen = screen;
            ArmSkipNextRightTap();
            _gestureTool = ToolType.Mouse;
            _canvas.CapturePointer(e.Pointer);
            bool overCells = IsPointOverSelectedTableCells(pos);
            bool overSel = overCells ||
                (HasMultiSelection && !_selBounds.IsEmpty && _selBounds.Contains(new Point(pos.X, pos.Y))) ||
                (_activeShape != null && OnShapeBody(_activeShape, pos, 10f / ViewZoom));
            if (overCells)
            {
                // Keep the multi-cell selection intact so right-click opens the
                // table cell menu without switching to the whole table or text editing.
            }
            else if (overSel)
            {
                TryBeginShapeOrSelectionDrag(pos, 10f / ViewZoom);
            }
            else
            {
                _activeShape = null;
                ClearSelection();
                _lasso = new List<Vector2> { pos };
            }
            e.Handled = true;
            _canvas.Invalidate();
            return;
        }

        if (isMouse && !props.IsLeftButtonPressed) return;

        // Pen barrel ("select") button opens the context menu. RightTapped is
        // unreliable for the pen barrel over a Win2D canvas, so raise it here
        // directly rather than depending on the gesture recogniser.
        if (isPen && props.IsBarrelButtonPressed && !IsEraserButtons(props, isPen))
        {
            // Begin a barrel gesture: tapped (no drag) -> context menu on
            // release; dragged -> lasso selection.
            TakeOverGesture(e.Pointer.PointerId, GestureEnd.TakeoverOther);   // §58.11, first
            _barrelGesture = true;
            _barrelMoved = false;
            _barrelStartScreen = screen;
            _gestureTool = ToolType.Mouse;
            _canvas.CapturePointer(e.Pointer);
            // Barrel press ON the current selection keeps it: a tap opens the
            // selection's context menu, a drag moves it (#42). Elsewhere it
            // starts a fresh lasso as before.
            bool overCells = IsPointOverSelectedTableCells(pos);
            bool overSelection = overCells ||
                (HasMultiSelection && !_selBounds.IsEmpty && _selBounds.Contains(new Point(pos.X, pos.Y))) ||
                (_activeShape != null && OnShapeBody(_activeShape, pos, 10f / ViewZoom));
            if (overCells)
            {
                // Keep the multi-cell selection intact for the barrel context menu.
            }
            else if (overSelection)
            {
                TryBeginShapeOrSelectionDrag(pos, 10f / ViewZoom);
            }
            else
            {
                _activeShape = null;
                ClearSelection();
                _lasso = new List<Vector2> { pos };
                // 16.10: the barrel button IS "the selection button on the pen",
                // so a press-and-release here that never moves selects whatever
                // stroke is under it. Only a click that finds no stroke falls
                // through to the context menu this gesture has always opened.
                ArmClickSelect(screen, pos, deselectsEmpty: false);
            }
            e.Handled = true;
            _canvas.Invalidate();
            return;
        }

        // "+" adder buttons around a selected table work with any input (#49)
        if (_activeShape is { Kind: ShapeKind.Table } tPlus && HitTablePlus(tPlus, pos, out bool plusColumn))
        {
            ShowTablePlusMenu(tPlus, plusColumn, screen);
            e.Handled = true;
            return;
        }

        // 11.4 item 29: "a tilt visualiser clickable by mouse to type an exact
        // angle." The bubble is the visualiser, and it is tested before anything
        // else can claim the press - it sits in the middle of the page, over
        // whatever happens to be there.
        //
        // Mouse only, deliberately. The same bubble under a finger or a pen tip
        // would eat a stroke started in the centre of the page, and touch has
        // the two-finger twist for this already.
        if (RulerMode && isMouse && RulerBubble().Contains(new Point(pos.X, pos.Y)))
        {
            RulerDialRequested?.Invoke(screen);
            e.Handled = true;
            return;
        }

        var tool = Tool;
        // Pen first button (eraser tip / inverted pen / extra side buttons)
        // acts as the eraser.
        if (IsEraserButtons(props, isPen))
        {
            tool = ToolType.Eraser;
        }

        // 11.4 item 28 and 10.8. Both sampling tools ANSWER ON PRESS: they take
        // no capture, start no gesture and commit nothing to the page, so they
        // are handled here rather than as two more cases in the switch below,
        // every arm of which is about a drag.
        if (tool is ToolType.Eyedropper or ToolType.Mix)
        {
            var hit = SampleColorAt(screen, out bool bare);
            if (hit is Color got) Sampled?.Invoke(tool, got, bare);
            e.Handled = true;
            return;
        }

        // 11.4 item 29: the ruler is the PEN with a straightedge under it.
        // Everything below - the mouse modes, the selection grabs, the stroke
        // itself - is the pen's behaviour, and RulerMode is what bends the
        // committed points onto the edge (see BuildRulerPoints). Folding it in
        // here is what keeps the two from drifting apart; a ninth case in the
        // switch would have to be kept in step with the pen's by hand.
        if (tool == ToolType.Ruler) tool = ToolType.Pen;

        if (tool == ToolType.Pen && !isPen && !HandDrawMode)
        {
            if (!isMouse)
            {
                // touch can grab, move or scale an existing lasso selection (#42/#54)
                if (HasMultiSelection && !_selBounds.IsEmpty &&
                    (TryBeginSelectionScale(pos, 14f / ViewZoom) ||
                     _selBounds.Contains(new Point(pos.X, pos.Y))))
                {
                    TakeOverGesture(e.Pointer.PointerId, GestureEnd.TakeoverOther);   // §58.11
                    _gestureTool = ToolType.Mouse;
                    _canvas.CapturePointer(e.Pointer);
                    if (!_scalingSel) BeginSelectionMove(pos);
                    e.Handled = true;
                    return;
                }
                if (_activeShape != null)
                {
                    float tol = 10f / ViewZoom;
                    var handle = HitHandle(_activeShape, pos, tol);
                    bool onBody = OnShapeBody(_activeShape, pos, tol);
                    if (handle != null || onBody)
                    {
                        TakeOverGesture(e.Pointer.PointerId, GestureEnd.TakeoverOther);   // §58.11
                        _gestureTool = ToolType.Mouse;
                        _canvas.CapturePointer(e.Pointer);
                        if (_activeShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))
                        {
                            e.Handled = true;
                            return;
                        }
                        if (handle != null)
                        {
                            BeginShapeResize(_activeShape, handle.Value);
                        }
                        else
                        {
                            _movingShape = true;
                            _shapeStart = pos;
                            _shapeOrig = Snapshot(_activeShape);
                        }
                        e.Handled = true;
                        return;
                    }
                }
                return;            // touch pans
            }
            HandleMousePress(e, pos, screen); // routed by the selected mouse mode
            return;
        }

        if (tool == ToolType.Text)
        {
            if (HasMultiCellSelection)
            {
                ClearSelection();
                if (FocusTextAt(pos))
                {
                    e.Handled = true;
                    return;
                }
            }
            // Don't create a box yet — just blink a caret where text will go.
            // §58.11 R1: the Text tool is an intent to write, so a tap on a
            // page whose active layer draws nothing is refused HERE, with the
            // message, rather than at the first keystroke: no caret appears.
            if (CanCreateOnActiveLayer()) SetPendingText(pos);
            e.Handled = true;
            return;
        }

        // §58.11: a press that reaches here STARTS A GESTURE, so it takes the
        // live one over. A pan, an erase or anything else, each ends a live oil
        // brush first (GestureRules.OilOutcome: committed, as a lift would).
        TakeOverGesture(e.Pointer.PointerId, GestureRules.TakeoverFor(tool));
        _gestureTool = tool;
        _canvas.CapturePointer(e.Pointer);

        switch (tool)
        {
            case ToolType.Pen:
                // The pen can grab, drag or SCALE a lasso selection directly (#42/#54):
                // corner handles scale, anywhere inside moves; elsewhere draws.
                if (HasMultiSelection && !_selBounds.IsEmpty)
                {
                    if (TryBeginSelectionScale(pos, 10f / ViewZoom) ||
                        _selBounds.Contains(new Point(pos.X, pos.Y)))
                    {
                        _gestureTool = ToolType.Mouse;
                        if (!_scalingSel) BeginSelectionMove(pos);
                        break;
                    }
                    else
                    {
                        ClearSelection();
                    }
                }
                // A selected shape/image can be moved or resized with the pen:
                // pressing on the active shape's body or a handle grabs it,
                // pressing anywhere else draws — so you can still draw over
                // images that aren't selected.
                if (_activeShape != null)
                {
                    bool hitHandled = false;
                    if (_activeShape.Kind != ShapeKind.Image)
                    {
                        float tolP = 10f / ViewZoom;
                        var handleP = HitHandle(_activeShape, pos, tolP);
                        bool onBody = OnShapeBody(_activeShape, pos, tolP);
                        if (handleP != null || onBody)
                        {
                            _gestureTool = ToolType.Mouse; // reuse the move/resize machinery
                            if (_activeShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))
                            {
                                hitHandled = true;
                            }
                            else if (handleP != null)
                            {
                                BeginShapeResize(_activeShape, handleP.Value);
                                _resizeAspect = 0;
                            }
                            else
                            {
                                _movingShape = true;
                                _shapeStart = pos;
                                _shapeOrig = Snapshot(_activeShape);
                            }
                            hitHandled = true;
                        }
                    }
                    if (hitHandled) break;
                    _activeShape = null;
                }
                // §58.11 R1: a VECTOR stroke lands on the active layer, so the
                // press asks the one fact before anything is drawn. A layer
                // that draws nothing refuses: no wet ink, nothing committed, one
                // message with a one-tap Show action. Oil paint lands on no
                // layer (58.2) and is not refused (GestureRules.PenPressLandsOnLayer).
                if (GestureRules.PenPressLandsOnLayer(Pen, RulerMode) && !CanCreateOnActiveLayer())
                {
                    ResetGesture();
                    try { _canvas.ReleasePointerCaptures(); } catch { }
                    e.Handled = true;
                    return;
                }
                // Pen repair (#2-batch2): a faulty pen that momentarily loses
                // contact ends the stroke and instantly starts a new one. If a
                // pen-down lands right where a stroke just finished, pick that
                // stroke back up and keep drawing as if nothing happened.
                if (PenRepairBridge && !RulerMode && _lastCommitted != null && _page != null &&
                    Environment.TickCount64 - _lastCommitMs < 200 &&
                    Vector2.Distance(pos, _lastCommitEnd) < 14f / ViewZoom &&
                    _page.Strokes.Count > 0 && ReferenceEquals(_page.Strokes[^1], _lastCommitted))
                {
                    var resume = _lastCommitted;
                    var top = UndoManager.PeekUndo;
                    bool discarded = UndoManager.TryDiscardTop(a => a is AddStrokeAction asa && ReferenceEquals(asa.Stroke, resume));
                    // §58.11 R4: remembered, so an undo that cancels this
                    // resumed stroke can put the previous one back as it was.
                    _resumedStroke = resume;
                    _resumedAction = discarded ? top : null;
                    RemoveStroke(resume);
                    _wetSeed = resume.Seed != 0 ? resume.Seed : StampRenderer.NextSeed();
                    _wetStamp.Reset();
                    var hand = _lastCommittedHand is { } h && h.Count == resume.Points.Count
                        ? h : resume.Points.ConvertAll(p => p.Pressure);
                    _wet = new List<StrokePoint>(resume.Points)
                        { new(pos.X, pos.Y, _shaper.Begin(Pen, pos.X, pos.Y, props.Pressure, pp.Timestamp, hand)) };
                    _lastCommitted = null;
                }
                else
                {
                    _wetSeed = StampRenderer.NextSeed();
                    _wetStamp.Reset();
                    _wet = new List<StrokePoint>
                        { new(pos.X, pos.Y, _shaper.Begin(Pen, pos.X, pos.Y, props.Pressure, pp.Timestamp)) };
                }
                _wetStart = pos;
                _wetEnd = pos;
                _stablePos = pos;
                _lastSmoothedPos = pos;
                _lastMoveMs = Environment.TickCount64;
                _shapeAdjust = false;
                _adjustShape = null;
                // Oil paints raster dabs instead of a vector stroke; _wet still
                // accumulates so the existing invalidation maths keeps working.
                if (Pen == PenType.Oil && !RulerMode) BeginOilStroke(pos, props.Pressure);
                _holdTimer.Start();
                break;

            case ToolType.Eraser:
                ClearSelection();
                _activeShape = null;
                _gestureEraserMode = EraserMode;
                _gestureEraserStyle = EraserStyle;
                _eraseRemoved = new List<(int, PenStroke)>();
                _eraseRemovedShapes = new List<(int, ShapeElement)>();
                _gestureFragments = new HashSet<PenStroke>();
                // The eraser rubs paint away too (§6.2); arm the per-tile snapshot
                // only when this page actually has resident paint to cut into.
                _paintEraseBefore = _paint != null ? new() : null;
                _eraseLast = pos;
                EraseAt(pos, pos);
                break;

            case ToolType.Mouse:
            {
                float tol = 10f / ViewZoom;
                if (TryBeginTableCellSelection(pos, tol, e.KeyModifiers)) break;
                if (TryBeginShapeOrSelectionDrag(pos, tol)) break;
                _activeShape = null;
                ClearSelection();
                // 17.10's first control. ITEM PICKER starts no lasso at all - it
                // is the click gesture and nothing else, so a drag across the
                // page leaves no rubber band behind it. LASSO is what the tool
                // has always done: square lasso reuses the rubber-band rectangle
                // the mouse path already tracks and commits, so both shapes are
                // one code path.
                if (Pick == MousePick.Lasso)
                {
                    if (LassoSquare) { _rectSelect = true; _rectStart = pos; _rectCur = pos; }
                    else _lasso = new List<Vector2> { pos };
                }
                // 16.10: selection reached as a TOOL. A drag from here still
                // lassoes, freeform or square; a press-and-release that never
                // moves selects the stroke under it, and on empty canvas means
                // nothing more than the deselect ClearSelection just did.
                ArmClickSelect(screen, pos, deselectsEmpty: true);
                break;
            }

            // 17.11. Pan reuses the mouse's own pan state rather than a second
            // one: PanBy is already the single place the view offset moves, and
            // a tool with its own copy is how two pans drift apart.
            case ToolType.Pan:
                _mousePanning = true;
                _mousePanLast = screen;
                break;

            // 17.11a. A press arms the turn and captures the subject; the sweep
            // turns it live at a free angle and the release commits one action.
            // A press that never moves commits nothing - see CommitGesture.
            case ToolType.Rotate:
                BeginRotateGesture(pos);
                break;

            case ToolType.FreeSpace:
                _spacing = true;
                _spaceY = pos.Y;
                _spaceStartY = pos.Y;
                _spaceDelta = 0;
                break;
        }

        e.Handled = true;
        _canvas.Invalidate();
    }

    // Mouse press while the Pen tool is active: behaviour depends on the chosen
    // mouse mode. Auto = normal mouse, Grab = pan, Select = rubber-band select,
    // Move = drag images/shapes only.
    private void HandleMousePress(PointerRoutedEventArgs e, Vector2 pos, Vector2 screen)
    {
        // §58.11: Grab mode pans; every other mode selects, grabs or drags.
        TakeOverGesture(e.Pointer.PointerId, GestureRules.MouseModeTakeover(MouseMode));
        _canvas.CapturePointer(e.Pointer);
        float tol = 10f / ViewZoom;

        if (MouseMode == MouseMode.Grab)
        {
            _mousePanning = true;
            _mousePanLast = screen;
            e.Handled = true;
            return;
        }

        _gestureTool = ToolType.Mouse;

        // Grab a shape, image, or the existing selection first — Auto, Select
        // and Move all let you drag objects. In Select mode, dragging across
        // table cells selects a cell range rather than dragging the whole table.
        if (MouseMode == MouseMode.Select && TryBeginTableCellSelection(pos, tol, e.KeyModifiers))
        {
            e.Handled = true;
            _canvas.Invalidate();
            return;
        }
        if (TryBeginShapeOrSelectionDrag(pos, tol))
        {
            e.Handled = true;
            _canvas.Invalidate();
            return;
        }

        // Auto / Move: clicking a text box focuses it for editing (no drag).
        if (MouseMode != MouseMode.Select && FocusTextAt(pos))
        {
            ResetGesture();
            _canvas.ReleasePointerCaptures();
            e.Handled = true;
            return;
        }

        ClearSelection();
        _activeShape = null;

        if (MouseMode == MouseMode.Move)
        {
            // Move never rubber-bands: an empty press just deselects.
            ResetGesture();
            _canvas.ReleasePointerCaptures();
            e.Handled = true;
            _canvas.Invalidate();
            return;
        }

        // Auto / Select: rubber-band rectangle (also drives title/date/text-box
        // click handling in CommitGesture).
        _rectSelect = true;
        _rectStart = pos;
        _rectCur = pos;
        // 16.10: MouseMode.Select is the third way selection becomes the active
        // modality, so a click there selects the stroke under it too. Auto is
        // left alone on purpose — its click already means title, date, text box
        // or a fresh caret, and rubber-banding is only half of what it does.
        if (MouseMode == MouseMode.Select) ArmClickSelect(screen, pos, deselectsEmpty: false);
        e.Handled = true;
        _canvas.Invalidate();
    }

    /// <summary>78.6: whether the shape under the pointer is painted above
    /// <paramref name="table"/>, so that a press here belongs to it.</summary>
    private bool IsUnderAnotherShape(ShapeElement table, Vector2 pos, float tol) =>
        _page != null && HitShape(pos, tol) is { } over &&
        TableOps.IsShapeAbove(_page, CurrentDrawPlan(_page), over, table);

    /// <summary>
    /// Starts a move/resize on the active shape (handle or body), on a freshly
    /// hit shape, or on the current stroke selection. Returns false if the press
    /// landed on empty space. Shared by the Select tool, the mouse modes, and
    /// the pen's grab-the-selected-shape path.
    /// </summary>
    private bool TryBeginShapeOrSelectionDrag(Vector2 pos, float tol)
    {
        if (_page == null) return false;
        // table dividers first: grab an inner line to resize its column/row (#49)
        // 78.6: but not through an object lying over the line. The corner dots are drawn over
        // everything, so a press on one of those is still the table's.
        if (_activeShape is { Kind: ShapeKind.Table } tab && !IsUnderAnotherShape(tab, pos, tol) &&
            HitTableDivider(tab, pos, Math.Max(tol, 6f / ViewZoom), out int dc, out int dr))
        {
            if (tab.Locked) return true;
            if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return true;
            _tableDividerDrag = true;
            _tableDivCol = dc;
            _tableDivRow = dr;
            _tableOrigColW = TableColWidths(tab).ToList();
            _tableOrigRowH = TableRowHeights(tab).ToList();
            _tableOrigW = tab.W;
            _tableOrigH = tab.H;
            tab.TColW = _tableOrigColW.ToList();
            tab.TRowH = _tableOrigRowH.ToList();
            _tableDivRowMinH = dr > 0 ? TableRowMinHeight(tab, dr - 1) : 0;
            return true;
        }
        // selection scale handles win over a plain grab (#54)
        if (TryBeginSelectionScale(pos, tol)) return true;
        if (_activeShape != null)
        {
            if (HitRotateHandle(_activeShape, pos, tol))
            {
                BeginRotate(_activeShape, pos);
                return true;
            }
            var handle = HitHandle(_activeShape, pos, tol);
            if (handle != null)
            {
                if (_activeShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return true;
                BeginShapeResize(_activeShape, handle.Value);
                return true;
            }
            if (OnShapeBody(_activeShape, pos, tol))
            {
                var plan = CurrentDrawPlan(_page);
                if (HitShape(pos, tol) is { } overActive && TableOps.IsShapeAbove(_page, plan, overActive, _activeShape))
                {
                    // An image or object painted above the active shape (e.g. above an active table) wins the grab.
                }
                else
                {
                    if (_activeShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return true;
                    _movingShape = true;
                    _shapeStart = pos;
                    _shapeOrig = Snapshot(_activeShape);
                    return true;
                }
            }
        }
        var hitShape = HitShape(pos, tol);
        // §58.5: a selectable stroke on a HIGHER layer is drawn over this shape,
        // so the press is not the shape's. It falls through, and the click-select
        // armed by the caller picks the stroke on release (HitStrokeForClick).
        if (hitShape != null && _page.Layers is { Count: > 1 } &&
            HitStrokeForClick(pos) is { } overStroke &&
            StrokeLayerAbove(overStroke, hitShape))
            hitShape = null;
        if (hitShape != null)
        {
            _activeShape = hitShape;
            ClearSelection();
            if (hitShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return true;
            _movingShape = true;
            _shapeStart = pos;
            _shapeOrig = Snapshot(hitShape);
            return true;
        }
        if (HasMultiSelection && !_selBounds.IsEmpty && _selBounds.Contains(new Point(pos.X, pos.Y)))
        {
            BeginSelectionMove(pos);
            return true;
        }
        return false;
    }

    // ---- selection scaling (#54): corner handles resize the whole selection ----
    private bool _scalingSel;
    private Vector2 _scaleAnchor, _scaleStartPos;
    // 17.9's Scale is "on/off, AND STRETCH", so the scale carries a factor PER
    // AXIS. Uniform keeps both equal from the radial ratio, which is exactly
    // what this path did when it had one number; stretch takes each axis from
    // its own distance to the anchor. One pair of numbers rather than a second
    // scale path, because a second one is how the live drag and the committed
    // action end up disagreeing about where the selection went.
    private float _scaleFactor = 1f, _scaleFactorY = 1f;
    private List<(PenStroke S, float[] Xs, float[] Ys)>? _scaleStrokes;
    private List<(ShapeElement S, double X, double Y, double W, double H)>? _scaleShapes;
    private List<(TextElement T, double X, double Y, double W)>? _scaleTexts;
    private Rect _scaleBoundsOrig;

    private Vector2[] SelCorners() => new[]
    {
        new Vector2((float)_selBounds.Left, (float)_selBounds.Top),
        new Vector2((float)_selBounds.Right, (float)_selBounds.Top),
        new Vector2((float)_selBounds.Right, (float)_selBounds.Bottom),
        new Vector2((float)_selBounds.Left, (float)_selBounds.Bottom)
    };

    private bool TryBeginSelectionScale(Vector2 pos, float tol)
    {
        // 16.2's padlock, enforced. A locked selection still SHOWS its corner
        // handles - hiding them would leave no clue why dragging does nothing -
        // but the drag refuses to start.
        if (!HasMultiSelection || _selBounds.IsEmpty || AnyLocked) return false;
        var corners = SelCorners();
        for (int i = 0; i < 4; i++)
        {
            // 17.9's Scale MODE. Off, a corner is a corner and the rest of the
            // box moves - today's behaviour, unchanged. On, the whole box is a
            // scale grip: the press picks the corner it is nearest and drags
            // from the one opposite. That is what makes Scale a mode rather than
            // a label on a gesture that was already there.
            if (!ScaleMode && Vector2.Distance(pos, corners[i]) > Math.Max(tol, 9f / ViewZoom)) continue;
            if (ScaleMode && NearestCorner(pos, corners) != i) continue;
            _scalingSel = true;
            _scaleAnchor = corners[(i + 2) % 4];   // opposite corner stays put
            _scaleStartPos = pos;
            _scaleFactor = _scaleFactorY = 1f;
            _scaleBoundsOrig = _selBounds;
            _scaleStrokes = _selected
                .Select(s => (s, s.Points.Select(p => p.X).ToArray(), s.Points.Select(p => p.Y).ToArray()))
                .ToList();
            _scaleShapes = _selShapes.Select(s => (s, s.X, s.Y, s.W, s.H)).ToList();
            _scaleTexts = _selTexts.Select(t => (t, t.X, t.Y, t.Width)).ToList();
            return true;
        }
        return false;
    }

    private static int NearestCorner(Vector2 p, Vector2[] corners)
    {
        int best = 0;
        float bd = float.MaxValue;
        for (int i = 0; i < corners.Length; i++)
        {
            float d = Vector2.DistanceSquared(p, corners[i]);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    private void ApplyScaleLive()
    {
        if (_scaleStrokes == null || _scaleShapes == null || _scaleTexts == null) return;
        float f = _scaleFactor, g = _scaleFactorY, ax = _scaleAnchor.X, ay = _scaleAnchor.Y;
        foreach (var (s, xs, ys) in _scaleStrokes)
            for (int i = 0; i < s.Points.Count && i < xs.Length; i++)
            {
                s.Points[i].X = ax + (xs[i] - ax) * f;
                s.Points[i].Y = ay + (ys[i] - ay) * g;
            }
        foreach (var (s, x, y, w, h) in _scaleShapes)
        {
            s.X = ax + (x - ax) * f;
            s.Y = ay + (y - ay) * g;
            s.W = w * f;
            s.H = h * g;
        }
        foreach (var (t, x, y, w) in _scaleTexts)
        {
            t.X = ax + (x - ax) * f;
            t.Y = ay + (y - ay) * g;
            // A text box has a width and no height - it reflows - so the y
            // factor moves it and only the x factor resizes it. Stretching a
            // paragraph vertically is not a thing the model can express, and
            // pretending otherwise would put the box somewhere the user did not
            // drag it.
            t.Width = Math.Max(60, w * f);
            if (_textUi.TryGetValue(t.Id, out var ui))
            {
                Canvas.SetLeft(ui.Container, t.X);
                Canvas.SetTop(ui.Container, t.Y);
                ui.Box.Width = t.Width;
            }
        }
        // scale the visible selection box too
        double nx = ax + (_scaleBoundsOrig.X - ax) * f;
        double ny = ay + (_scaleBoundsOrig.Y - ay) * g;
        _selBounds = new Rect(Math.Min(nx, ax), Math.Min(ny, ay),
            _scaleBoundsOrig.Width * f, _scaleBoundsOrig.Height * g);
        _inkCacheDirty = true;
        SubjectMoved?.Invoke();   // the chrome follows the scale
    }

    // Preview which stroke the object eraser would remove (#53).
    //
    // §58.10 (check 2): the preview CHOOSES one stroke to tint, so it chooses
    // the way every single-answer pick does - LayerPick.Topmost, the visually
    // topmost by the draw plan, and never one on a layer that draws nothing
    // (ruling A). It used to take the FIRST hit in raw list order with no layer
    // test, so it could tint a stroke underneath, or one on a hidden or 0%
    // layer. No lock or scope test: the eraser does not ask them either.
    private PenStroke? FindStrokeNear(Vector2 p, float radius)
    {
        if (_page == null) return null;
        var cand = StrokeCandidates(p.X - radius, p.Y - radius, p.X + radius, p.Y + radius);
        return LayerPick.Topmost(CurrentDrawPlan(_page), _page.Strokes, DrawStepKind.Strokes,
            s => s.LayerKey,
            cand == null ? null : s => cand.Contains(s),
            s => StrokeWithin(s, p, radius + s.Size));
    }

    /// <summary>
    /// The stroke under a click, or null when the click found empty canvas
    /// (16.10). Not to be confused with <see cref="HitStroke"/>, whose flat
    /// tolerance serves the tap-to-inspect gesture.
    ///
    /// TOLERANCE follows the eraser's rule (see FindStrokeNear): pad by the
    /// stroke's OWN size, so a hairline is as clickable as a broad nib, plus a
    /// fixed reach expressed in screen pixels and divided by the zoom here — so
    /// the reach under the pen tip is the same at 0.1x as at 16x. There is no
    /// second notion of "near" in this file.
    ///
    /// OVERLAP resolves to the TOPMOST stroke: the page paints in _page.Strokes
    /// order, so walking it backwards answers with the one drawn on top, which
    /// is the one under the user's eye. Nothing here contradicts the lasso — a
    /// lasso takes every stroke it encloses and never has to choose — and it
    /// matches how the lasso's own result is drawn, newest ink over oldest.
    /// </summary>
    private PenStroke? HitStrokeForClick(Vector2 p)
    {
        if (_page == null) return null;
        float reach = ClickHitPadPx / ViewZoom;
        // The spatial index already inflates every stroke by its own size + 8,
        // so a query box of `reach` cannot drop a stroke that the wider per-
        // stroke pad below would have caught (FindStrokeNear reasons the same).
        var cand = StrokeCandidates(p.X - reach, p.Y - reach, p.X + reach, p.Y + reach);
        // §58.5: across layers the topmost stroke is the plan's, not the list's.
        // One layer: first hit from the back, as ever. §58.10 ruling A: the walk
        // is LayerPick.Topmost, which refuses an undrawn layer FIRST and
        // unconditionally - 58.4 tested it only inside `if (multi)`, so on a
        // one-layer page at 0% a click still found ink the plan did not draw.
        return LayerPick.Topmost(CurrentDrawPlan(_page), _page.Strokes, DrawStepKind.Strokes,
            s => s.LayerKey,
            // 17.10's scope and padlock bind here as well as on the lasso. A
            // click that selects and a lasso that selects are the mouse tool's
            // two gestures, not two tools, so they cannot disagree about what is
            // selectable - which is exactly what a second copy of this test in
            // one of the two paths would eventually produce.
            s => s.Points.Count > 0 && (cand == null || cand.Contains(s)) && CanCatch(s.LayerKey, s.Locked),
            s => StrokeWithin(s, p, reach + s.Size));
    }

    /// <summary>The geometry every stroke pick shares: is <paramref name="p"/>
    /// within <paramref name="pad"/> of the stroke's polyline (a single point
    /// counts as a dot)? Bounds first, then per segment.</summary>
    private static bool StrokeWithin(PenStroke s, Vector2 p, float pad)
    {
        var pts = s.Points;
        if (pts.Count == 0) return false;
        s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
        if (p.X < bx0 - pad || p.X > bx1 + pad || p.Y < by0 - pad || p.Y > by1 + pad) return false;
        if (pts.Count == 1)
            return Vector2.Distance(p, new Vector2(pts[0].X, pts[0].Y)) <= pad;
        for (int j = 1; j < pts.Count; j++)
            if (GeometryUtil.DistToSegment(p,
                    new Vector2(pts[j - 1].X, pts[j - 1].Y),
                    new Vector2(pts[j].X, pts[j].Y)) <= pad)
                return true;
        return false;
    }

    /// <summary>Makes one stroke the entire selection — what a click leaves
    /// behind (16.10). Deliberately the same tail as SelectWithLasso, so a
    /// clicked stroke and a lassoed one are selected in exactly the same
    /// state and every consumer of the selection sees no difference.</summary>
    private void SelectSingleStroke(PenStroke s)
    {
        _selected.Clear();
        _selectedSet.Clear();
        _selShapes.Clear();
        _selShapeSet.Clear();
        _selTexts.Clear();
        _selected.Add(s);
        _selectedSet.Add(s);
        _activeShape = null;
        RecomputeSelectionBounds();
    }

    private void BeginSelectionMove(Vector2 pos)
    {
        if (AnyLocked) return;   // 16.2's padlock
        _movingSel = true;
        _liveStep++;
        _moveStart = pos;
        _moveDx = _moveDy = 0;
        _textMoveOrig.Clear();
        foreach (var t in _selTexts)
            if (_textUi.TryGetValue(t.Id, out var ui))
                _textMoveOrig[t] = (Canvas.GetLeft(ui.Container), Canvas.GetTop(ui.Container));
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_page == null) return;
        AutosavePolicy.NoteInput();
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Pen)
            _lastPenSeenMs = Environment.TickCount64;   // pen hover counts (#inkfix)
        var pp = e.GetCurrentPoint(_canvas);
        var screen = new Vector2((float)pp.Position.X, (float)pp.Position.Y);
        _hover = ToWorld(screen);

        if (_activePointer == null || e.Pointer.PointerId != _activePointer)
        {
            // hovering, not dragging: light up the eraser ring when a pen
            // hovers with its eraser engaged.
            bool penEraser = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Pen &&
                             IsEraserButtons(pp.Properties, true);
            bool changed = penEraser != _penEraserHover;
            _penEraserHover = penEraser;
            // redraw to move/clear the ring (changed covers the falling edge).
            if (changed || Tool == ToolType.Eraser || _penEraserHover) _canvas.Invalidate();
            return;
        }

        if (_mousePanning)
        {
            PanBy(screen - _mousePanLast);
            _mousePanLast = screen;
            e.Handled = true;
            return;
        }

        var pos = ToWorld(screen);

        // a barrel gesture that moves past a small threshold is a drag (lasso),
        // not a tap (which would open the context menu on release).
        if (_barrelGesture && !_barrelMoved && Vector2.Distance(screen, _barrelStartScreen) > ClickSlopPx)
            _barrelMoved = true;

        // 16.10: the same question for the selection modality at large. Screen
        // space, and movement only — nothing here consults a clock, so a press
        // held still for a second is still a click.
        if (_clickSelect && !_clickSelectMoved && Vector2.Distance(screen, _clickSelectStartScreen) > ClickSlopPx)
            _clickSelectMoved = true;

        switch (_gestureTool)
        {
            case ToolType.Pen:
                if (_shapeAdjust && _adjustShape != null)
                {
                    ResizeShape(_adjustShape, _adjustAnchor, pos, _adjustConstrain);
                    break;
                }
                _wetEnd = pos;
                if (Vector2.Distance(pos, _stablePos) > 3.5f / ViewZoom)
                {
                    _stablePos = pos;
                    _lastMoveMs = Environment.TickCount64;
                }
                if (!RulerMode)
                {
                    int wetBefore = _wet?.Count ?? 0;
                    var pts = e.GetIntermediatePoints(_canvas);
                    for (int i = pts.Count - 1; i >= 0; i--)
                    {
                        var ip = pts[i];
                        var v = ToWorld(ip.Position);
                        if (PenStabiliser > 0)
                        {
                            float factor = 1f - PenStabiliser * 0.85f;
                            v.X = _lastSmoothedPos.X + (v.X - _lastSmoothedPos.X) * factor;
                            v.Y = _lastSmoothedPos.Y + (v.Y - _lastSmoothedPos.Y) * factor;
                            _lastSmoothedPos = v;
                        }
                        var last = _wet![^1];
                        float minGap = 0.7f / ViewZoom;
                        if (Math.Abs(v.X - last.X) + Math.Abs(v.Y - last.Y) < minGap) continue;
                        _wet.Add(new StrokePoint(v.X, v.Y,
                            _shaper.Next(v.X, v.Y, ip.Properties.Pressure, ip.Timestamp, ViewZoom)));
                        // dabs are walked per intermediate point, so the carry
                        // spans pointer events exactly as it spans segments
                        if (OilGestureActive) ExtendOilStroke(v, ip.Properties.Pressure);
                    }
                    // The virtual-control win (#cvc): while inking, repaint ONLY
                    // the pixels around the fresh segment instead of the whole
                    // viewport — dense pages stop re-drawing per pen move.
                    if (_wet != null && _wet.Count > wetBefore)
                    {
                        // 75: a pen with pointed ends also changes points already drawn
                        int changedFrom = Math.Min(wetBefore, _shaper.Shape(_wet, PenSize));
                        float mnX = float.MaxValue, mnY = float.MaxValue, mxX = float.MinValue, mxY = float.MinValue;
                        for (int i = Math.Max(0, changedFrom - 1); i < _wet.Count; i++)
                        {
                            mnX = Math.Min(mnX, _wet[i].X); mxX = Math.Max(mxX, _wet[i].X);
                            mnY = Math.Min(mnY, _wet[i].Y); mxY = Math.Max(mxY, _wet[i].Y);
                        }
                        double pad = Math.Max(PenSize * 3f, StampRenderer.BakePadFor(Pen, PenSize)) * ViewZoom + 12;
                        InvalidateScreenRect(new Rect(
                            mnX * ViewZoom + ViewOffset.X - pad, mnY * ViewZoom + ViewOffset.Y - pad,
                            (mxX - mnX) * ViewZoom + 2 * pad, (mxY - mnY) * ViewZoom + 2 * pad));
                    }
                    e.Handled = true;
                    return;
                }
                break;

            case ToolType.Eraser:
                var ptsE = e.GetIntermediatePoints(_canvas);
                for (int i = ptsE.Count - 1; i >= 0; i--)
                {
                    var v = ToWorld(ptsE[i].Position);
                    EraseAt(_eraseLast, v);
                    _eraseLast = v;
                }
                break;

            case ToolType.Mouse:
                if (_tableCellDrag && _tableCellDragTable != null)
                {
                    var cur = TableOps.TableCellAt(_tableCellDragTable, pos.X, pos.Y, clampToGrid: true);
                    if (cur is (int cr, int cc) && (cr != _tableCellDragCur.Row || cc != _tableCellDragCur.Col))
                    {
                        _tableCellDragCur = (cr, cc);
                        if (cr != _tableCellDragStart.Row || cc != _tableCellDragStart.Col)
                            _tableCellDragMoved = true;
                        _selected.Clear();
                        _selectedSet.Clear();
                        _selShapes.Clear();
                        _selShapeSet.Clear();
                        _activeShape = null;
                        TableOps.SelectTableCellRange(_page, _tableCellDragTable,
                            _tableCellDragStart.Row, _tableCellDragStart.Col, cr, cc,
                            _selTexts, ClearActiveTextForCellSelection);
                        RecomputeSelectionBounds();
                    }
                    break;
                }
                if (_rectSelect)
                {
                    _rectCur = pos;
                    break;
                }
                if (_tableDividerDrag && _activeShape is { Kind: ShapeKind.Table } tdrag)
                {
                    // live column/row resize (#49); cells snap on release
                    if (_tableDivCol > 0 && tdrag.TColW != null)
                    {
                        double before = 0;
                        for (int i = 0; i < _tableDivCol - 1; i++) before += tdrag.TColW[i];
                        tdrag.TColW[_tableDivCol - 1] = Math.Clamp(pos.X - tdrag.X - before, 28, 4000);
                        tdrag.W = tdrag.TColW.Sum();
                    }
                    else if (_tableDivRow > 0 && tdrag.TRowH != null)
                    {
                        double before = 0;
                        for (int i = 0; i < _tableDivRow - 1; i++) before += tdrag.TRowH[i];
                        tdrag.TRowH[_tableDivRow - 1] = TableOps.ClampRowHeight(pos.Y - tdrag.Y - before, _tableDivRowMinH);
                        tdrag.H = tdrag.TRowH.Sum();
                    }
                    break;
                }
                if (_rotatingShape && _activeShape != null)
                {
                    double cur = Math.Atan2(pos.Y - _rotateCenter.Y, pos.X - _rotateCenter.X) * 180.0 / Math.PI;
                    double ang = _rotateStartShapeDeg + (cur - _rotateStartPointerDeg);
                    double snap = Math.Round(ang / 15.0) * 15.0;     // gentle 15° snap
                    if (Math.Abs(snap - ang) < 4) ang = snap;
                    _activeShape.Rotation = ang;
                    SubjectMoved?.Invoke();   // the chrome follows the turn
                }
                else if (_resizingShape && _activeShape != null)
                {
                    var sR = _activeShape;
                    ResizeShape(sR, _resizeAnchor, ToShapeLocalAt(sR, pos, _resizeCenter), false, _resizeAspect);
                    if (sR.Kind == ShapeKind.Table && _tableResizeMinH > 0 && sR.H < _tableResizeMinH)
                    {
                        if (sR.Y < _resizeAnchor.Y) sR.Y = _resizeAnchor.Y - _tableResizeMinH;
                        sR.H = _tableResizeMinH;
                    }
                    // Resizing moves the centre, and rotation pivots about the
                    // centre — so a rotated shape used to swim away from the
                    // pointer. Translate so the grabbed anchor stays pinned at
                    // its original world position (#13-batch3).
                    if (Math.Abs(sR.Rotation) > 0.01)
                    {
                        var cNew = ShapeCenter(sR);
                        var wBefore = RotatePoint(_resizeAnchor, _resizeCenter, sR.Rotation);
                        var wAfter = RotatePoint(_resizeAnchor, cNew, sR.Rotation);
                        sR.X += wBefore.X - wAfter.X;
                        sR.Y += wBefore.Y - wAfter.Y;
                    }
                    SubjectMoved?.Invoke();   // the chrome follows the resize
                }
                else if (_movingShape && _activeShape != null)
                {
                    _activeShape.X = _shapeOrig.X + (pos.X - _shapeStart.X);
                    _activeShape.Y = _shapeOrig.Y + (pos.Y - _shapeStart.Y);
                    // 17.8: THE SINGLE-SHAPE DRAG HAS TO SAY SO TOO.
                    //
                    // SubjectBoundsWorld already reports this shape's live
                    // position - its active-shape branch reads ShapeBounds
                    // straight off the model, which the two lines above have just
                    // rewritten, so unlike the multi-selection it needs no move
                    // offset folded in. What was missing was the NOTIFICATION.
                    // SelectionChrome re-places itself on SubjectMoved and on
                    // nothing else that a pure drag raises: ViewChanged is about
                    // pan and zoom, and SelectionState.Changed drops a publish
                    // whose kind, count and flags match the last one - which a
                    // drag's always do. So the circles and the guides framed
                    // where the attachment STARTED, through the drag and on past
                    // the drop, while the Win2D chrome underneath followed. That
                    // disagreement is what a visual pass saw.
                    SubjectMoved?.Invoke();   // the chrome follows the drag
                }
                else if (_scalingSel)
                {
                    if (ScaleStretch)
                    {
                        // 17.9's stretch: each axis takes its own ratio to the
                        // anchor, so the aspect is free.
                        float x0 = _scaleStartPos.X - _scaleAnchor.X, y0 = _scaleStartPos.Y - _scaleAnchor.Y;
                        float x1 = pos.X - _scaleAnchor.X, y1 = pos.Y - _scaleAnchor.Y;
                        _scaleFactor = Math.Clamp(Math.Abs(x0) < 1f ? 1f : x1 / x0, 0.15f, 10f);
                        _scaleFactorY = Math.Clamp(Math.Abs(y0) < 1f ? 1f : y1 / y0, 0.15f, 10f);
                    }
                    else
                    {
                        float d0 = Vector2.Distance(_scaleStartPos, _scaleAnchor);
                        float d1 = Vector2.Distance(pos, _scaleAnchor);
                        _scaleFactor = _scaleFactorY =
                            Math.Clamp(d0 < 1f ? 1f : d1 / d0, 0.15f, 10f);
                    }
                    ApplyScaleLive();
                }
                else if (_movingSel)
                {
                    _moveDx = pos.X - _moveStart.X;
                    _moveDy = pos.Y - _moveStart.Y;
                    foreach (var kv in _textMoveOrig)
                        if (_textUi.TryGetValue(kv.Key.Id, out var ui))
                        {
                            Canvas.SetLeft(ui.Container, kv.Value.L + _moveDx);
                            Canvas.SetTop(ui.Container, kv.Value.T + _moveDy);
                        }
                    SubjectMoved?.Invoke();   // the chrome follows the drag
                }
                else
                {
                    _lasso?.Add(pos);
                }
                break;

            // 17.11. Pan is handled before this switch by the _mousePanning
            // block, which is the point of reusing it; 17.11a: Rotate turns the
            // subject live at whatever angle the hand has described so far.
            case ToolType.Rotate:
                RotateDragTo(pos);
                break;

            case ToolType.FreeSpace:
                _spaceDelta = pos.Y - _spaceStartY;
                break;
        }

        e.Handled = true;
        _canvas.Invalidate();
    }

    // Clamped partial invalidation with a full-repaint fallback (#cvc).
    private void InvalidateScreenRect(Rect r)
    {
        try
        {
            var clip = new Rect(0, 0, ActualWidth, ActualHeight);
            clip.Intersect(r);
            if (clip.IsEmpty || clip.Width <= 0 || clip.Height <= 0) return;
            _canvas.Invalidate(clip);
        }
        catch { try { _canvas.Invalidate(); } catch { } }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        AutosavePolicy.NoteInput();
        if (_activePointer == null || e.Pointer.PointerId != _activePointer) return;
        CommitGesture(GestureEnd.Lift);
        _canvas.ReleasePointerCaptures();
        e.Handled = true;
    }

    private void OnPointerLost(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch)
            EndTouchPan();
        if (_activePointer == null || e.Pointer.PointerId != _activePointer) return;
        CommitGesture(GestureEnd.PointerLost);
    }

    private bool _skipNextRightTap;
    // 4.3: pairs with the flag above. It used to be a pure one-shot armed by a
    // press or a release and consumed by the RightTapped the gesture
    // recognizer raises for that SAME gesture - fine as long as that
    // RightTapped actually arrives, but it "has been narrowed before, not
    // fixed": the recognizer is documented above as unreliable over a Win2D
    // canvas, and when it never fires the flag stayed armed until the next
    // PointerPressed, of ANY pointer, reset it. A RightTapped raised by the
    // Menu key / Shift+F10 goes straight to OnRightTapped with no
    // PointerPressed in front of it, so it could land arbitrarily long after
    // an unrelated gesture armed the flag and be silently eaten.
    //
    // Bound chosen: TIME. The RightTapped that belongs to a given press or
    // release is delivered in the same input dispatch, comfortably inside a
    // few tens of milliseconds; SkipNextRightTapWindowMs gives it a generous
    // margin and nothing else. Rejected:
    //   - pointer-id bound: RightTappedRoutedEventArgs exposes only a
    //     PointerDeviceType, not the PointerId that armed the flag, so there
    //     is nothing on the consuming side to compare against - and by the
    //     time RightTapped fires, capture has already been released and
    //     _activePointer already cleared by CommitGesture, so even tracking
    //     it ourselves would be comparing against state that gesture already
    //     tore down.
    //   - reset on every event that ends the gesture (PointerReleased/Lost):
    //     one of the two arm sites (the click-select case below) ARMS the
    //     flag from inside that very handler, so "reset on gesture end" would
    //     have to special-case the site that just set it - which collapses
    //     into the same press/release ordering this class already used and
    //     already proved insufficient.
    // This is also the same primitive PenRepairDots already uses a few
    // hundred lines up (Environment.TickCount64 - _lastCommitMs < 160) for an
    // identical shape of problem: a one-shot suppression that must not
    // outlive the gesture that armed it.
    private long _skipNextRightTapArmedMs;
    private const long SkipNextRightTapWindowMs = 500;

    private void ArmSkipNextRightTap()
    {
        _skipNextRightTap = true;
        _skipNextRightTapArmedMs = Environment.TickCount64;
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_page == null || _replaying) return;
        if (_skipNextRightTap)
        {
            bool fresh = Environment.TickCount64 - _skipNextRightTapArmedMs <= SkipNextRightTapWindowMs;
            // Always clear on consumption, fresh or not: a stale flag must
            // never survive to poison a LATER RightTapped either.
            _skipNextRightTap = false;
            if (fresh)
            {
                // the press-side right-button gesture already handled this click
                e.Handled = true;
                return;
            }
            // Stale: whatever armed this ended without ever producing a
            // RightTapped, so this RightTapped belongs to something else
            // entirely (most notably the Menu key / Shift+F10, which never
            // passes through the per-press reset above) - fall through and
            // show its menu normally rather than eating it.
        }
        ContextMenuRequested?.Invoke(e.GetPosition(this));
        e.Handled = true;
    }

    // The content-extent cache that used to live here fed the view clamp and
    // had no other reader; 16.1 removed the clamp, so it went with it.

    public Vector2 ScreenToWorld(Point screen) => ToWorld(new Vector2((float)screen.X, (float)screen.Y));

    /// <summary>Pans (keeping the current zoom) so the given world point sits
    /// in the middle of the view — used by search result navigation (#46).</summary>
    public void CenterOnWorld(double x, double y) =>
        SetView(new Vector2(
            (float)(ActualWidth / 2 - x * ViewZoom),
            (float)(ActualHeight / 2 - y * ViewZoom)), ViewZoom);

    /// <param name="end">§58.11: which of the two gesture ends this is - the
    /// pen lifting, or the pointer lost - handed to <see cref="EndOilGesture"/>
    /// by the oil branch. Both commit the brush (GestureRules.OilOutcome).</param>
    private void CommitGesture(GestureEnd end)
    {
        if (_mousePanning)
        {
            // §58.11: a pan that TOOK OVER an oil stroke ended its brush at the
            // press (TakeOverGesture). This early return skips ResetGesture,
            // which is why that could not be left to the release; the call here
            // is the second line, and a no-op whenever the first one ran.
            EndOilGesture(GestureEnd.Reset);
            _mousePanning = false;
            _activePointer = null;
            if (_strokeCache.HasFastPreviewThisFrame)
                ScheduleSettledRepaint();
            return;
        }
        if (_page == null)
        {
            ResetGesture();
            return;
        }
        bool changed = false;

        switch (_gestureTool)
        {
            case ToolType.Pen:
            {
                if (_shapeAdjust && _adjustShape != null)
                {
                    var sh = _adjustShape;
                    bool big = sh.Kind == ShapeKind.Line
                        ? Math.Abs(sh.W) + Math.Abs(sh.H) > 10
                        : sh.W > 8 && sh.H > 8;
                    // §58.11 R1, asked again at the lift: the press asked it,
                    // but the layer can have been hidden mid-stroke. A refused
                    // snap of a RESUMED stroke gives the previous one back.
                    if (big)
                    {
                        if (CanCreateOnActiveLayer())
                        {
                            sh.LayerKey = ActiveLayerKey;   // 18.9 seam 5
                            PushAction(new AddShapeAction(sh), _page);
                            changed = true;
                        }
                        else RestoreResumedStroke();
                    }
                    break;
                }
                // Oil committed its dabs into the tile store; there is no vector
                // stroke to add and nothing for the ink cache to rebuild.
                // §58.11: through EndOilGesture like every other end, so the
                // brush ends in ONE place (Commit, exactly as EndOilStroke did
                // here before).
                if (OilGestureActive)
                {
                    EndOilGesture(end);
                    break;
                }
                // §58.11 R1, asked again at the lift (see the shape branch). A
                // refused RESUMED stroke gives the previous one back as it was.
                if (!CanCreateOnActiveLayer()) { RestoreResumedStroke(); break; }
                if (!RulerMode && _wet != null) _shaper.Unshape(_wet);
                var pts = RulerMode ? BuildRulerPoints(_wetStart, _wetEnd) : FinalizeStroke(_wet ?? new List<StrokePoint>());
                var hand = RulerMode ? null : _shaper.Finish(pts, PenSize);
                if (pts.Count >= 1)
                {
                    // Pen repair (#2-batch2): a tiny stroke that lands where the
                    // previous one just ended is lift-bounce from a faulty pen —
                    // discard it. Deliberate dots (i-dots, full stops) land away
                    // from a stroke end or after a pause, so they still register.
                    bool bounceDot = false;
                    if (PenRepairDots && !RulerMode && _lastCommitted != null &&
                        Environment.TickCount64 - _lastCommitMs < 160 && pts.Count <= 2)
                    {
                        float span = 0;
                        for (int i = 1; i < pts.Count; i++)
                            span += Math.Abs(pts[i].X - pts[i - 1].X) + Math.Abs(pts[i].Y - pts[i - 1].Y);
                        var first = new Vector2(pts[0].X, pts[0].Y);
                        bounceDot = span < 3f / ViewZoom &&
                                    Vector2.Distance(first, _lastCommitEnd) < 12f / ViewZoom;
                    }
                    if (!bounceDot)
                    {
                        var (rv, seed, arcStart) = PenRenderVersion.ResolveStrokeStampMeta(Pen, _resumedStroke, _wetSeed);
                        var stroke = new PenStroke
                        {
                            Pen = Pen,
                            Color = ColorUtil.ToHex(PenColor),
                            Size = PenSize,
                            Sens = PenSensitivity,
                            Opacity = PenOpacity >= 0.999f ? (float?)null : PenOpacity,
                            Points = pts,
                            PressureCurve = EffectivePressureCurve(),
                            // 18.9 seam 5: new ink lands on the ACTIVE layer.
                            LayerKey = ActiveLayerKey,
                            Rv = rv,
                            Seed = seed,
                            ArcStart = arcStart,
                        };
                        PushAction(new AddStrokeAction(stroke), _page);
                        changed = true;
                        _lastCommitted = stroke;
                        _lastCommittedHand = hand;
                        _lastCommitMs = Environment.TickCount64;
                        _lastCommitEnd = new Vector2(pts[^1].X, pts[^1].Y);
                        try { _wetStamp.Reset(); } catch { }
                        // 80: with tiles on, the next draw puts the finished stroke into them
                        if (_tileStep < 0 && PenRenderVersion.UsesStampEngine(stroke) && !DrawnAsShapes(stroke))
                        {
                            try
                            {
                                _strokeCache.WarmBake(_canvas, stroke, PenColor, _penQualityLevel, ViewZoom);
                            }
                            catch { /* device loss during warm bake must never lose committed ink or wedge the gesture */ }
                        }
                    }
                }
                break;
            }
            case ToolType.Eraser:
            {
                // Collect this gesture's vector and paint erase into one list.
                // A single-type erase still pushes exactly one action (unchanged
                // from before); only when the pass also cut paint — or spanned
                // strokes AND shapes — is it bundled into one CompositeAction, so
                // vector + raster erase undo together in one step (§6.2).
                var eraseActs = new List<IPageAction>();
                if (_eraseRemoved.Count > 0)
                {
                    if (_gestureEraserMode == EraserMode.Object)
                        eraseActs.Add(new RemoveStrokesAction(_eraseRemoved));
                    else
                    {
                        var added = _gestureFragments.Where(f => _page.Strokes.Contains(f)).ToList();
                        eraseActs.Add(new ReplaceStrokesAction(_eraseRemoved, added));
                    }
                }
                if (_eraseRemovedShapes.Count > 0)
                {
                    eraseActs.Add(new RemoveShapesAction(_eraseRemovedShapes));
                    _eraseRemovedShapes = new List<(int, ShapeElement)>();
                }
                var paintErase = BuildPaintEraseAction();
                if (paintErase != null) eraseActs.Add(paintErase);

                if (eraseActs.Count == 1)
                    PushAction(eraseActs[0], _page, alreadyDone: true);
                else if (eraseActs.Count > 1)
                    PushAction(new CompositeAction(eraseActs, "Erase"), _page, alreadyDone: true);
                if (paintErase != null) UndoManager.TrimBottom(PaintUndoCapBytes);
                if (eraseActs.Count > 0) changed = true;
                _paintEraseBefore = null;
                break;
            }
            case ToolType.Mouse:
            {
                if (_tableCellDrag && _tableCellDragTable != null)
                {
                    var tab = _tableCellDragTable;
                    bool moved = _tableCellDragMoved;
                    _tableCellDrag = false;
                    _tableCellDragTable = null;
                    _tableCellDragMoved = false;
                    if (!moved)
                    {
                        _activeShape = tab;
                        ClearSelection();
                    }
                    break;
                }
                // 16.10: a press and a release with no meaningful movement
                // between them is a CLICK, and a click on a stroke selects that
                // stroke. Tested first, because the gestures below all assume a
                // drag happened. A click that finds no stroke falls straight
                // through to them, so every existing empty-canvas gesture —
                // most of all the barrel button's context menu (#44) — is
                // exactly where it was.
                if (_clickSelect && !_clickSelectMoved)
                {
                    var clicked = HitStrokeForClick(_clickSelectStartWorld);
                    if (clicked != null)
                    {
                        _lasso = null;
                        _rectSelect = false;
                        SelectSingleStroke(clicked);
                        // 17.7: this click SELECTED, so it must not also open the
                        // dropdown. The barrel button reaches here as a right-tap
                        // and the recogniser raises RightTapped behind it, which
                        // is where the second half of "both the quick actions and
                        // the dropdown" came from - the break below already keeps
                        // the release path's own menu (#44) out of it.
                        //
                        // Suppressed HERE, on the outcome, rather than at the
                        // press: a barrel tap on an ALREADY selected stroke never
                        // arms a click-select, so it still opens that selection's
                        // menu, which is #42 and is not what 17.7 is about.
                        ArmSkipNextRightTap();
                        break;
                    }
                    if (_clickSelectDeselectsEmpty)
                    {
                        // The Select tool: a click on empty canvas deselects and
                        // does no more. The press already cleared the selection;
                        // what this stops is the square lasso falling into the
                        // mouse path's click handling below and dropping a text
                        // caret, which is not something a selection tool does.
                        _lasso = null;
                        _rectSelect = false;
                        break;
                    }
                }
                if (_barrelGesture && !_barrelMoved)
                {
                    // tapped, not dragged -> open the context menu, no selection
                    _lasso = null;
                    ContextMenuRequested?.Invoke(new Point(_barrelStartScreen.X, _barrelStartScreen.Y));
                    break;
                }
                if (_rectSelect)
                {
                    _rectSelect = false;
                    float x1 = Math.Min(_rectStart.X, _rectCur.X), x2 = Math.Max(_rectStart.X, _rectCur.X);
                    float y1 = Math.Min(_rectStart.Y, _rectCur.Y), y2 = Math.Max(_rectStart.Y, _rectCur.Y);
                    if (x2 - x1 > 6 && y2 - y1 > 6)
                    {
                        SelectWithLasso(new List<Vector2>
                        {
                            new(x1, y1), new(x2, y1), new(x2, y2), new(x1, y2)
                        });
                    }
                    else if (_clickSelectDeselectsEmpty)
                    {
                        // 16.10: the Select tool's square lasso, dragged too
                        // small to enclose anything — at 16x, 8 screen px is
                        // half a world unit, so a real drag can land here.
                        // Deselect and no more, as for a click on empty canvas:
                        // a selection tool never opens a text box.
                    }
                    else
                    {
                        // a plain mouse click (no drag): title / date, then text
                        // boxes; otherwise empty space drops a blinking caret so
                        // you can start typing (or paste an image) right there.
                        var cp = _rectStart;
                        if (cp.X >= 38 && cp.X <= 470 && cp.Y >= 12 && cp.Y <= 58)
                            TitleClicked?.Invoke();
                        else if (cp.X >= 38 && cp.X <= 470 && cp.Y > 58 && cp.Y <= 92)
                            DateClicked?.Invoke();
                        else if (!FocusTextAt(cp))
                        {
                            ClearSelection();
                            _activeShape = null;
                            SetPendingText(cp);
                        }
                    }
                    break;
                }
                if (_tableDividerDrag && _activeShape is { Kind: ShapeKind.Table } tdone)
                {
                    var origColW = _tableOrigColW ?? TableColWidths(tdone).ToList();
                    var origRowH = _tableOrigRowH ?? TableRowHeights(tdone).ToList();
                    TableOps.SyncTableCellsToGrid(_page, tdone);
                    RebuildTextLayer();
                    RefitTableRowsGrowOnly(tdone);
                    var finalColW = TableColWidths(tdone).ToList();
                    var finalRowH = TableRowHeights(tdone).ToList();
                    PushAction(new TableLayoutAction(tdone,
                        origColW, origRowH, _tableOrigW, _tableOrigH,
                        finalColW, finalRowH, tdone.W, tdone.H), _page, alreadyDone: true);
                    _tableDividerDrag = false;
                    _tableDivCol = _tableDivRow = -1;
                    _tableDivRowMinH = 0;
                    changed = true;
                    break;
                }
                if (_rotatingShape && _activeShape != null)
                {
                    if (Math.Abs(_activeShape.Rotation - _rotateStartShapeDeg) > 0.1)
                    {
                        PushAction(new RotateShapeAction(_activeShape, _rotateStartShapeDeg, _activeShape.Rotation), _page, alreadyDone: true);
                        if (_activeShape.Kind == ShapeKind.Table) RebuildTextLayer();   // cells follow (#tablerot)
                        changed = true;
                    }
                    _rotatingShape = false;
                    SubjectMoved?.Invoke();   // ...and settles where it was dropped
                    break;
                }
                if ((_resizingShape || _movingShape) && _activeShape != null)
                {
                    bool wasResize = _resizingShape;
                    var now = Snapshot(_activeShape);
                    if (Math.Abs(now.X - _shapeOrig.X) > 0.5 || Math.Abs(now.Y - _shapeOrig.Y) > 0.5 ||
                        Math.Abs(now.W - _shapeOrig.W) > 0.5 || Math.Abs(now.H - _shapeOrig.H) > 0.5)
                    {
                        if (_activeShape.Kind == ShapeKind.Table && wasResize)
                        {
                            var origColW = _tableOrigColW ?? TableColWidths(_activeShape).ToList();
                            var origRowH = _tableOrigRowH ?? TableRowHeights(_activeShape).ToList();
                            _activeShape.TColW = TableColWidths(_activeShape).ToList();
                            _activeShape.TRowH = TableRowHeights(_activeShape).ToList();
                            TableOps.SyncTableCellsToGrid(_page, _activeShape);
                            RebuildTextLayer();
                            RefitTableRowsGrowOnly(_activeShape);
                            now = Snapshot(_activeShape);
                            var resizeActs = new IPageAction[]
                            {
                                new MoveResizeShapeAction(_activeShape, _shapeOrig, now),
                                new TableLayoutAction(_activeShape,
                                    origColW, origRowH, _shapeOrig.W, _shapeOrig.H,
                                    TableColWidths(_activeShape).ToList(), TableRowHeights(_activeShape).ToList(),
                                    _activeShape.W, _activeShape.H),
                            };
                            PushAction(new CompositeAction(resizeActs, "Resize table"), _page, alreadyDone: true);
                        }
                        else
                        {
                            PushAction(new MoveResizeShapeAction(_activeShape, _shapeOrig, now), _page, alreadyDone: true);
                            if (_activeShape.Kind == ShapeKind.Table)
                                ReflowTableCells(_activeShape);   // cells follow their table (#40)
                        }
                        changed = true;
                    }
                    _movingShape = _resizingShape = false;
                    // The DROP, for the same reason RecomputeSelectionBounds
                    // raises this after a multi-selection's drop: the drop can
                    // still move the subject (a table reflows its cells, a
                    // rotated resize translates to pin its anchor) and nothing
                    // else here will tell the chrome about it.
                    SubjectMoved?.Invoke();
                    break;
                }
                if (_scalingSel)
                {
                    IPageAction? scaleAct = null;
                    if ((Math.Abs(_scaleFactor - 1f) > 0.01f || Math.Abs(_scaleFactorY - 1f) > 0.01f)
                        && _scaleStrokes != null && _page != null)
                    {
                        scaleAct = new ScaleMixedAction(
                            _scaleStrokes, _scaleShapes!, _scaleTexts!,
                            _scaleAnchor.X, _scaleAnchor.Y, _scaleFactor, _scaleFactorY);
                        PushAction(scaleAct, _page, alreadyDone: true);
                        changed = true;
                    }
                    _scalingSel = false;
                    _scaleStrokes = null;
                    _scaleShapes = null;
                    _scaleTexts = null;
                    TableOps.SyncAllTablesToGrid(_page);
                    RebuildTextLayer();
                    if (scaleAct != null) RefitTablesForLayoutAction(scaleAct);
                    RecomputeSelectionBounds();
                    break;
                }
                if (_movingSel)
                {
                    if (Math.Abs(_moveDx) > 0.5f || Math.Abs(_moveDy) > 0.5f)
                    {
                        var acts = new List<IPageAction>();
                        if (_selected.Count > 0) acts.Add(new MoveStrokesAction(_selected.ToList(), _moveDx, _moveDy));
                        if (_selShapes.Count > 0) acts.Add(new MoveShapesAction(_selShapes.ToList(), _moveDx, _moveDy));
                        if (_selTexts.Count > 0) acts.Add(new MoveTextsAction(_selTexts.ToList(), _moveDx, _moveDy));
                        if (acts.Count > 0)
                        {
                            PushAction(new CompositeAction(acts, "Move selection"), _page);
                            changed = true;
                        }
                    }
                    _movingSel = false;
                    _moveDx = _moveDy = 0;
                    _textMoveOrig.Clear();
                    if (_selTexts.Count > 0) RebuildTextLayer(); // resync moved text to model
                    RecomputeSelectionBounds();
                }
                else if (_lasso is { Count: > 2 })
                {
                    SelectWithLasso(_lasso);
                }
                _lasso = null;
                break;
            }
            // 17.11a requirement 2: the sweep commits ONE action for the whole
            // gesture, at the angle the hand described.
            //
            // The subject has been turning live since the press, so the model is
            // already at the end angle and the action that has to go on the stack
            // needs the START angle to undo to. Rather than snapshot every stroke
            // point at press - the undo stack would grow like the page - the
            // sweep is UN-APPLIED here, the action is built against the restored
            // state (which is where it captures the shapes' and boxes' exact
            // before-values), and Push re-applies it. The user sees nothing: no
            // frame is drawn between the two.
            //
            // A TAP NO LONGER TURNS ANYTHING. It used to turn one quarter, which
            // made sense while the sweep was quartered too; inside a free
            // rotation a click that jumps 90 degrees is a surprise, and 17.11a is
            // explicit that "0 should not be sticky unless asked for". The
            // quarter turn is still one press away - it is what the mode bar's
            // Rotate button and 16.2's bottom row commit.
            //
            // 17.11a: only the SELECTION half reports a content change. A handle
            // or pivot drag moved a number the page does not contain, so marking
            // the document dirty for it would queue a save of nothing and put an
            // untouched page in the "edited" state.
            case ToolType.Rotate:
            {
                if (_rotateGrab == RotateGrab.None && _rotating &&
                    Math.Abs(_rotateTurnedDeg) > 1e-6 && _page != null)
                {
                    double total = _rotateTurnedDeg;
                    SpinRotateSubject(-total);
                    PushAction(new RotateFreeMixedAction(_rotateInk, _rotateShapes, _rotateTexts,
                                                         _rotateCentre.X, _rotateCentre.Y, total), _page);
                    AfterSelectionTransform(_rotateTexts.Count > 0);
                    changed = true;
                }
                _rotating = false;
                _rotateTurnedDeg = 0;
                _rotateInk = new();
                _rotateShapes = new();
                _rotateTexts = new();
                _rotateGrab = RotateGrab.None;
                break;
            }
            case ToolType.FreeSpace:
            {
                if (Math.Abs(_spaceDelta) > 2)
                {
                    PushAction(new InsertSpaceAction(_spaceY, _spaceDelta), _page);
                    RebuildTextLayer();
                    changed = true;
                }
                _spacing = false;
                _spaceDelta = 0;
                break;
            }
        }

        ResetGesture();
        _canvas.Invalidate();
        if (changed) ContentChanged?.Invoke();
    }

    private void ResetGesture()
    {
        // §58.10 ruling B: every gesture that ends ends its oil brush too. On
        // the normal lift CommitGesture has already ended it, so this is a
        // no-op there; it catches a reset that arrives with the brush live.
        // GestureEnd.Reset does not end the pen gesture: this IS it ending.
        EndOilGesture(GestureEnd.Reset);
        _resumedStroke = null;   // §58.11 R4: only ever the LIVE gesture's
        _resumedAction = null;
        _activePointer = null;
        _gestureTool = null;
        _wet = null;
        _wetStamp.Reset();
        _spacing = false;
        _mousePanning = false;
        // An ABANDONED sweep - capture lost, tool switched mid-drag, a second
        // pointer arriving - has already moved the drawing but will never reach
        // the commit in PointerReleased. Put it back rather than leaving the page
        // turned by a gesture that has no undo entry. On the normal path the
        // commit has already zeroed this, so this is a no-op there.
        if (_rotating && Math.Abs(_rotateTurnedDeg) > 1e-6)
        {
            SpinRotateSubject(-_rotateTurnedDeg);
            RecomputeSelectionBoundsFrozen();
        }
        _rotating = false;
        _rotateTurnedDeg = 0;
        _rotateInk = new();
        _rotateShapes = new();
        _rotateTexts = new();
        _rotateGrab = RotateGrab.None;
        _shapeAdjust = false;
        _adjustShape = null;
        _movingShape = _resizingShape = false;
        _rotatingShape = false;
        _tableCellDrag = false;
        _tableCellDragTable = null;
        _tableCellDragMoved = false;
        _tableDivRowMinH = 0;
        _tableResizeMinH = 0;
        _rectSelect = false;
        _barrelGesture = false;
        _barrelMoved = false;
        _clickSelect = false;
        _clickSelectMoved = false;
        _clickSelectDeselectsEmpty = false;
        _holdTimer.Stop();
    }

    private List<StrokePoint> BuildRulerPoints(Vector2 start, Vector2 end)
    {
        // Line locked to the ruler's exact angle (any degree), through the
        // point where the pen went down.
        double r = RulerAngle * Math.PI / 180.0;
        var dir = new Vector2((float)Math.Cos(r), (float)Math.Sin(r));
        var d = end - start;
        if (d.Length() < 2) return new List<StrokePoint> { new(start.X, start.Y, 0.5f) };
        float len = Vector2.Dot(d, dir);
        var pts = new List<StrokePoint>();
        int n = Math.Max(2, (int)(Math.Abs(len) / 4));
        for (int i = 0; i <= n; i++)
        {
            var p = start + dir * (len * i / n);
            pts.Add(new StrokePoint(p.X, p.Y, 0.5f));
        }
        if (StrokeDynamics.HasPointedEnds(Pen)) StrokeDynamics.ApplyPoints(pts, pts.ConvertAll(p => p.Pressure), PenSize);
        return pts;
    }

    /// <summary>The tilt visualiser's box, in WORLD units. One definition, two
    /// consumers - <see cref="DrawRuler"/> paints it and the press handler hit
    /// tests it - because a visualiser you can click is only as good as the
    /// agreement between where it is drawn and where the click is caught.</summary>
    private Rect RulerBubble()
    {
        var c = ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));
        float bw = 70f / ViewZoom, bh = 34f / ViewZoom;
        return new Rect(c.X - bw / 2, c.Y - bh / 2, bw, bh);
    }

    private void DrawRuler(CanvasDrawingSession ds, Color bg)
    {
        if (!RulerMode) return;
        var center = ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));
        double r = RulerAngle * Math.PI / 180.0;
        var dir = new Vector2((float)Math.Cos(r), (float)Math.Sin(r));
        var perp = new Vector2(-dir.Y, dir.X);
        float half = (float)(Math.Max(ActualWidth, ActualHeight) / ViewZoom);
        float width = 60f / ViewZoom;

        var bodyColor = ColorUtil.IsDark(bg) ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(46, 60, 80, 120);
        var edgeColor = Color.FromArgb(210, Accent.R, Accent.G, Accent.B);
        var a1 = center - dir * half;
        var a2 = center + dir * half;
        var e1 = a1 + perp * width;
        var e2 = a2 + perp * width;
        using (var pb = new CanvasPathBuilder(_canvas))
        {
            pb.BeginFigure(a1);
            pb.AddLine(a2);
            pb.AddLine(e2);
            pb.AddLine(e1);
            pb.EndFigure(CanvasFigureLoop.Closed);
            using var geo = CanvasGeometry.CreatePath(pb);
            ds.FillGeometry(geo, bodyColor);
        }
        ds.DrawLine(a1, a2, edgeColor, 2.5f / ViewZoom); // the straightedge

        var tickColor = ColorUtil.IsDark(bg) ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(150, 40, 40, 40);
        const float spacing = 40f;
        int count = (int)(half / spacing);
        for (int i = -count; i <= count; i++)
        {
            var p = center + dir * (i * spacing);
            float tl = (i % 5 == 0) ? 14f : 8f;
            ds.DrawLine(p, p + perp * (tl / ViewZoom), tickColor, 1f / ViewZoom);
        }
        // degree readout in a bubble at the centre of the ruler
        string deg = $"{(((RulerAngle % 180) + 180) % 180):0}°";
        var br = RulerBubble();
        ds.FillRoundedRectangle(br, 9f / ViewZoom, 9f / ViewZoom, Color.FromArgb(235, 28, 28, 32));
        ds.DrawRoundedRectangle(br, 9f / ViewZoom, 9f / ViewZoom, edgeColor, 1.5f / ViewZoom);
        // reuse one format across frames (DrawRuler runs every frame while the
        // ruler is on; allocating a CanvasTextFormat per frame was the one spot
        // that missed the cached-format pattern) — only the zoom-dependent size
        // is updated per call.
        _rulerFormat.FontSize = 16f / ViewZoom;
        ds.DrawText(deg, br, Colors.White, _rulerFormat);
    }

    private readonly CanvasTextFormat _rulerFormat = new()
    {
        HorizontalAlignment = CanvasHorizontalAlignment.Center,
        VerticalAlignment = CanvasVerticalAlignment.Center
    };

    /// <summary>17.11a's rotate interface, transcribed from the user's capture:
    /// a red line through the pivot at the current angle, a crosshair whose
    /// centre is EMPTY, a glowing arc crossing the line, and a donut handle where
    /// the two meet. Colour <c>#BF3D38</c>, given directly by the user.
    ///
    /// <para><b>Answering 17.11a's third question: the line is the ANGLE'S
    /// INDICATOR, not a fixed axis.</b> It is the page's own horizontal drawn
    /// through the pivot, so at 0 degrees it is horizontal - which is exactly
    /// what the capture shows and what 17.11a's own wording says ("at the
    /// current rotation angle - horizontal at 0"). It runs the full width
    /// because it is a HORIZON: it says which way the page is lying, and the
    /// screen's own edges are the reference it is read against. That is also why
    /// the whole assembly turns rigidly - line, ticks, arc and handle - rather
    /// than a fixed axis with an arm swinging off it. There is one angle here
    /// and every mark is drawn from it.</para>
    ///
    /// <para><b>Every size is in SCREEN PIXELS over ViewZoom.</b> The assembly is
    /// chrome, so it keeps its physical size at 0.1x and at 16x; see the
    /// constants block beside <see cref="PageRotationDeg"/>.</para>
    ///
    /// <para><b>The session's transform is COMPOSED, never assigned.</b>
    /// <see cref="DrawRegion"/> has already put <paramref name="ds"/> into world
    /// space on top of the CanvasVirtualControl's per-tile pre-translation, and
    /// this method only reads that. Overwriting it is what painted every
    /// non-origin tile displaced and clipped (#inkfix2).</para></summary>
    private void DrawRotateInterface(CanvasDrawingSession ds, ICanvasResourceCreator rc)
    {
        float k = 1f / ViewZoom;                       // screen pixels -> world units
        var pivot = RotatePivotWorld;
        double rad = PageRotationDeg * Math.PI / 180.0;
        var dir = new Vector2((float)Math.Cos(rad), (float)Math.Sin(rad));
        var perp = new Vector2(-dir.Y, dir.X);
        float r = RotateRadiusPx * k;                  // pivot to arc IS the drag radius
        var handle = pivot + dir * r;

        // ---- the line: full width, and BROKEN AT THE PIVOT ------------------
        // 17.11a is specific that the crosshair's centre is empty - "four ticks
        // around a gap, not a plus sign". A line drawn straight through the pivot
        // with the crosshair laid on top would fill that gap, so the gap is cut
        // out of the LINE and the ticks are drawn around it. Half-length is
        // width+height rather than the diagonal: cheaper, always longer, and it
        // only has to leave the viewport at every angle.
        float reach = (float)((ActualWidth + ActualHeight) * k);
        float gap = RotateCrossGapPx * k;
        ds.DrawLine(pivot + dir * gap, pivot + dir * reach, RotateInk, RotateLineWidthPx * k);
        ds.DrawLine(pivot - dir * gap, pivot - dir * reach, RotateInk, RotateLineWidthPx * k);

        // ---- the crosshair: four short strokes pointing outward -------------
        // Heavier than the line and starting where the line stops, so the two
        // along the line read as the innermost SEGMENT of it rather than as more
        // line - which is what makes the mark read as segmented.
        float tip = (RotateCrossGapPx + RotateCrossTickPx) * k;
        float tw = RotateCrossWidthPx * k;
        void Tick(Vector2 d) => ds.DrawLine(pivot + d * gap, pivot + d * tip, RotateInk, tw);
        Tick(dir);
        Tick(-dir);
        Tick(perp);
        Tick(-perp);

        // ---- the arc: the rotation path, convex away from the pivot ---------
        // An arc of the circle centred ON the pivot at the drag radius, centred
        // ON the current angle - so it crosses the line exactly at the handle and
        // its bulge faces outward, both of which fall out of the geometry rather
        // than being arranged for.
        using var pb = new CanvasPathBuilder(rc);
        double half = RotateArcHalfSpanDeg * Math.PI / 180.0;
        pb.BeginFigure(pivot + new Vector2((float)Math.Cos(rad - half), (float)Math.Sin(rad - half)) * r);
        pb.AddArc(pivot, r, r, (float)(rad - half), (float)(2 * half));
        pb.EndFigure(CanvasFigureLoop.Open);
        using var arc = CanvasGeometry.CreatePath(pb);

        // ---- the glow: a SOFT halo, and why it is built here -----------------
        // 17.11a says "a soft halo outside the stroke, not a hard edge", and
        // neither existing piece of glow machinery can supply one HERE. The glow
        // engine of 27e999b is XAML: it animates the stops of the chrome rims'
        // LinearGradientBrush and has no way to reach a Win2D session. This
        // canvas's own DrawStrokeGlow is a single wider translucent pass, which
        // is precisely the hard edge being ruled out. What this does reuse is the
        // effect composition DrawRegionBlurred already proves works inside a
        // CanvasVirtualControl tile - render into an intermediate, blur, then
        // composite - with a CanvasCommandList as the intermediate, since there
        // is nothing on screen to capture and the marks are drawn from scratch.
        //
        // TWO RADII, not one: a tight bright halo hugging the stroke and a wide
        // faint one beyond it. One pass gives a second blurry stroke; two give a
        // falloff, which is what reads as a glow.
        DrawRotateGlow(ds, rc, arc, handle, k, RotateGlowWidePx, RotateGlowWideAlpha);
        DrawRotateGlow(ds, rc, arc, handle, k, RotateGlowTightPx, RotateGlowTightAlpha);

        ds.DrawGeometry(arc, RotateInk, RotateArcWidthPx * k, _roundStyle);

        // ---- the handle: a DONUT, not a dot ---------------------------------
        // The fill stops at the ring's INNER edge (radius minus half the stroke
        // width) so the dark centre meets the red rather than creeping under it
        // and thinning the ring from the inside.
        ds.FillCircle(handle, (RotateHandleRingPx - RotateHandleRingWidthPx / 2) * k, RotateHandleCore);
        ds.DrawCircle(handle, RotateHandleRingPx * k, RotateInk, RotateHandleRingWidthPx * k);
    }

    /// <summary>One blurred pass of the arc and the handle ring. Kept separate so
    /// the two radii differ in nothing but their two arguments - a copied second
    /// pass is how the wide halo ends up a different shape from the tight one
    /// after the next edit.</summary>
    private void DrawRotateGlow(CanvasDrawingSession ds, ICanvasResourceCreator rc,
                                CanvasGeometry arc, Vector2 handle, float k,
                                float radiusPx, byte alpha)
    {
        var ink = Color.FromArgb(alpha, RotateInk.R, RotateInk.G, RotateInk.B);
        using var list = new CanvasCommandList(rc);
        using (var lds = list.CreateDrawingSession())
        {
            lds.DrawGeometry(arc, ink, RotateArcWidthPx * k, _roundStyle);
            lds.DrawCircle(handle, RotateHandleRingPx * k, ink, RotateHandleRingWidthPx * k);
        }
        using var blur = new GaussianBlurEffect
        {
            Source = list,
            // In the command list's own units, which are world units, so the
            // halo is radiusPx SCREEN pixels once ds.Transform has scaled it.
            BlurAmount = radiusPx * k,
            // SOFT, where DrawRegionBlurred uses Hard. That one is suppressing a
            // transparent fringe at a tile edge; here the spread past the
            // source's own extent IS the halo.
            BorderMode = EffectBorderMode.Soft,
            Optimization = EffectOptimization.Quality,
        };
        ds.DrawImage(blur);
    }

    /// <summary>
    /// Cleans a freshly drawn stroke so it doesn't leave a stray dot at either
    /// end: trims points that sit on top of their neighbour (a near-zero-length
    /// end segment paints a full round cap), and replaces the very first/last
    /// pressure with its neighbour's so a hard tap-down or lift doesn't blob.
    /// </summary>
    private static List<StrokePoint> FinalizeStroke(List<StrokePoint> pts)
    {
        while (pts.Count >= 2 && Coincident(pts[^1], pts[^2])) pts.RemoveAt(pts.Count - 1);
        while (pts.Count >= 2 && Coincident(pts[0], pts[1])) pts.RemoveAt(0);
        if (pts.Count >= 3)
        {
            pts[0].Pressure = pts[1].Pressure;
            pts[^1].Pressure = pts[^2].Pressure;
        }
        return pts;
    }

    private static bool Coincident(StrokePoint a, StrokePoint b)
        => Math.Abs(a.X - b.X) < 0.6f && Math.Abs(a.Y - b.Y) < 0.6f;

    // =======================================================================
    // Spatial index
    // =======================================================================
    // A uniform grid over world space. Every element registers in each cell its
    // padded bounds touch, so a query can only over-report, never miss: a hit a
    // linear scan would find is always in the candidate set. Callers use the set
    // purely to skip the per-point distance maths and still walk the page's own
    // lists in order, so the list indices recorded for undo stay exact.
    //
    // Element bounds carry a Size + 8 pad (the widest thickness tolerance any
    // caller adds), so query rects only need the caller's own radius.
    private const float GridCell = 256f;
    // Under this element count a linear scan beats maintaining the grid.
    private const int GridMinElements = 128;

    private sealed class SpatialGrid
    {
        // An element (or query) spanning more cells than this goes to / returns
        // the loose list instead: bounded work, still exact.
        private const int MaxCells = 1024;

        private readonly Dictionary<long, List<PenStroke>> _sCells = new();
        private readonly Dictionary<long, List<ShapeElement>> _hCells = new();
        private readonly List<PenStroke> _sLoose = new();
        private readonly List<ShapeElement> _hLoose = new();
        // Bounds each element was registered with, so removal always hits the
        // same cells even if the element's geometry has since been edited.
        private readonly Dictionary<PenStroke, (float x0, float y0, float x1, float y1)> _sReg = new();
        private readonly Dictionary<ShapeElement, (float x0, float y0, float x1, float y1)> _hReg = new();

        public void Clear()
        {
            _sCells.Clear(); _hCells.Clear();
            _sLoose.Clear(); _hLoose.Clear();
            _sReg.Clear(); _hReg.Clear();
        }

        private static long Key(int cx, int cy) => ((long)cx << 32) | (uint)cy;

        private static bool CellRange(float x0, float y0, float x1, float y1,
                                      out int cx0, out int cy0, out int cx1, out int cy1)
        {
            cx0 = cy0 = cx1 = cy1 = 0;
            if (!float.IsFinite(x0) || !float.IsFinite(y0) || !float.IsFinite(x1) || !float.IsFinite(y1))
                return false;
            const float Limit = 1e7f;
            if (x0 < -Limit || y0 < -Limit || x1 > Limit || y1 > Limit || x1 < x0 || y1 < y0) return false;
            cx0 = (int)Math.Floor(x0 / GridCell); cy0 = (int)Math.Floor(y0 / GridCell);
            cx1 = (int)Math.Floor(x1 / GridCell); cy1 = (int)Math.Floor(y1 / GridCell);
            return ((long)cx1 - cx0 + 1) * ((long)cy1 - cy0 + 1) <= MaxCells;
        }

        public void Add(PenStroke s, float x0, float y0, float x1, float y1)
        {
            if (_sReg.ContainsKey(s)) Remove(s);
            _sReg[s] = (x0, y0, x1, y1);
            if (!CellRange(x0, y0, x1, y1, out int cx0, out int cy0, out int cx1, out int cy1))
            {
                _sLoose.Add(s);
                return;
            }
            for (int cx = cx0; cx <= cx1; cx++)
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    long k = Key(cx, cy);
                    if (!_sCells.TryGetValue(k, out var list)) _sCells[k] = list = new List<PenStroke>();
                    list.Add(s);
                }
        }

        public void Add(ShapeElement s, float x0, float y0, float x1, float y1)
        {
            if (_hReg.ContainsKey(s)) Remove(s);
            _hReg[s] = (x0, y0, x1, y1);
            if (!CellRange(x0, y0, x1, y1, out int cx0, out int cy0, out int cx1, out int cy1))
            {
                _hLoose.Add(s);
                return;
            }
            for (int cx = cx0; cx <= cx1; cx++)
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    long k = Key(cx, cy);
                    if (!_hCells.TryGetValue(k, out var list)) _hCells[k] = list = new List<ShapeElement>();
                    list.Add(s);
                }
        }

        public void Remove(PenStroke s)
        {
            if (!_sReg.TryGetValue(s, out var b)) return;
            _sReg.Remove(s);
            if (!CellRange(b.x0, b.y0, b.x1, b.y1, out int cx0, out int cy0, out int cx1, out int cy1))
            {
                _sLoose.Remove(s);
                return;
            }
            for (int cx = cx0; cx <= cx1; cx++)
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    long k = Key(cx, cy);
                    if (!_sCells.TryGetValue(k, out var list)) continue;
                    list.Remove(s);
                    if (list.Count == 0) _sCells.Remove(k);
                }
        }

        public void Remove(ShapeElement s)
        {
            if (!_hReg.TryGetValue(s, out var b)) return;
            _hReg.Remove(s);
            if (!CellRange(b.x0, b.y0, b.x1, b.y1, out int cx0, out int cy0, out int cx1, out int cy1))
            {
                _hLoose.Remove(s);
                return;
            }
            for (int cx = cx0; cx <= cx1; cx++)
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    long k = Key(cx, cy);
                    if (!_hCells.TryGetValue(k, out var list)) continue;
                    list.Remove(s);
                    if (list.Count == 0) _hCells.Remove(k);
                }
        }

        public HashSet<PenStroke> QueryStrokes(float x0, float y0, float x1, float y1)
        {
            var hit = new HashSet<PenStroke>(_sLoose);
            if (!CellRange(x0, y0, x1, y1, out int cx0, out int cy0, out int cx1, out int cy1))
            {
                foreach (var s in _sReg.Keys) hit.Add(s);   // unbounded query: everything
                return hit;
            }
            for (int cx = cx0; cx <= cx1; cx++)
                for (int cy = cy0; cy <= cy1; cy++)
                    if (_sCells.TryGetValue(Key(cx, cy), out var list))
                        foreach (var s in list) hit.Add(s);
            return hit;
        }

        public HashSet<ShapeElement> QueryShapes(float x0, float y0, float x1, float y1)
        {
            var hit = new HashSet<ShapeElement>(_hLoose);
            if (!CellRange(x0, y0, x1, y1, out int cx0, out int cy0, out int cx1, out int cy1))
            {
                foreach (var s in _hReg.Keys) hit.Add(s);
                return hit;
            }
            for (int cx = cx0; cx <= cx1; cx++)
                for (int cy = cy0; cy <= cy1; cy++)
                    if (_hCells.TryGetValue(Key(cx, cy), out var list))
                        foreach (var s in list) hit.Add(s);
            return hit;
        }
    }

    private readonly SpatialGrid _grid = new();
    private NotePage? _gridPage;
    private bool _gridDirty = true;
    private int _gridStrokeCount, _gridShapeCount;

    /// <summary>Marks the spatial index stale; the rebuild is lazy, on the next
    /// query. Needed after an edit that moves elements without changing the
    /// collection counts (the count check below catches adds and removes).</summary>
    public void InvalidateSpatialIndex() => _gridDirty = true;

    private static void StrokeIndexBounds(PenStroke s, out float x0, out float y0, out float x1, out float y1)
    {
        s.GetBounds(out x0, out y0, out x1, out y1);
        float pad = s.Size + 8f;
        x0 -= pad; y0 -= pad; x1 += pad; y1 += pad;
    }

    private static void ShapeIndexBounds(ShapeElement s, out float x0, out float y0, out float x1, out float y1)
    {
        var r = ShapeBounds(s);
        double hw = r.Width / 2, hh = r.Height / 2;
        double cx = r.X + hw, cy = r.Y + hh;
        // rotation is about the centre, so the bounding circle covers every angle
        if (Math.Abs(s.Rotation) > 0.01) { double d = Math.Sqrt(hw * hw + hh * hh); hw = hh = d; }
        double pad = s.Size + 8;
        x0 = (float)(cx - hw - pad); y0 = (float)(cy - hh - pad);
        x1 = (float)(cx + hw + pad); y1 = (float)(cy + hh + pad);
    }

    private void GridAdd(PenStroke s)
    {
        StrokeIndexBounds(s, out float x0, out float y0, out float x1, out float y1);
        _grid.Add(s, x0, y0, x1, y1);
    }

    private void GridAdd(ShapeElement s)
    {
        ShapeIndexBounds(s, out float x0, out float y0, out float x1, out float y1);
        _grid.Add(s, x0, y0, x1, y1);
    }

    private SpatialGrid? EnsureGrid()
    {
        if (_page == null) return null;
        if (_page.Strokes.Count + _page.Shapes.Count < GridMinElements)
        {
            _gridDirty = true;   // stay cold; build on the first query past the threshold
            return null;
        }
        // The count comparison is the safety net for mutations made outside this
        // control (undo action bodies, sync-log replay): any add or remove shows
        // up as a mismatch and forces a rebuild before the query is answered.
        if (_gridDirty || !ReferenceEquals(_gridPage, _page) ||
            _gridStrokeCount != _page.Strokes.Count || _gridShapeCount != _page.Shapes.Count)
        {
            _grid.Clear();
            foreach (var s in _page.Strokes) GridAdd(s);
            foreach (var sh in _page.Shapes) GridAdd(sh);
            _gridPage = _page;
            _gridStrokeCount = _page.Strokes.Count;
            _gridShapeCount = _page.Shapes.Count;
            _gridDirty = false;
        }
        return _grid;
    }

    /// <summary>Strokes whose padded bounds meet the world rect, or null when the
    /// index is cold — null means "no filter, scan the whole list".</summary>
    private HashSet<PenStroke>? StrokeCandidates(float x0, float y0, float x1, float y1)
        => EnsureGrid()?.QueryStrokes(x0, y0, x1, y1);

    private HashSet<ShapeElement>? ShapeCandidates(float x0, float y0, float x1, float y1)
        => EnsureGrid()?.QueryShapes(x0, y0, x1, y1);

    // ---- centralised element mutation ----
    // Every direct add/remove of the page's Strokes/Shapes goes through these so
    // the grid tracks the page exactly. The tracked counts are stepped, never
    // reassigned, so a mutation made elsewhere still surfaces as a mismatch.
    // Adds performed by undo actions arrive via PushAction instead.

    private void InsertStroke(int index, PenStroke s)
    {
        if (_page == null) return;
        _page.Strokes.Insert(Math.Clamp(index, 0, _page.Strokes.Count), s);
        GridAdd(s);
        _gridStrokeCount++;
    }

    private void RemoveStrokeAt(int index)
    {
        if (_page == null) return;
        var s = _page.Strokes[index];
        _page.Strokes.RemoveAt(index);
        _strokeCache.Remove(s.Id);
        _grid.Remove(s);
        _gridStrokeCount--;
    }

    private void RemoveStroke(PenStroke s)
    {
        if (_page == null || !_page.Strokes.Remove(s)) return;
        _strokeCache.Remove(s.Id);
        _grid.Remove(s);
        _gridStrokeCount--;
    }

    private void PruneStrokeCache()
    {
        if (_strokeCache.EntryCount == 0) return;
        if (_page == null || _page.Strokes.Count == 0)
        {
            _strokeCache.Clear();
            return;
        }
        var live = new HashSet<Guid>(_page.Strokes.Count);
        foreach (var s in _page.Strokes) live.Add(s.Id);
        _strokeCache.Prune(live);
    }

    private void RemoveShapeAt(int index)
    {
        if (_page == null) return;
        var s = _page.Shapes[index];
        _page.Shapes.RemoveAt(index);
        _grid.Remove(s);
        _gridShapeCount--;
    }

    /// <summary>Wraps UndoManager.Push: action Do()/Undo() bodies mutate the page
    /// directly and many move elements without changing counts, so every undoable
    /// edit invalidates the index.</summary>
    private void PushAction(IPageAction action, NotePage page, bool alreadyDone = false)
    {
        UndoManager.Push(action, page, alreadyDone);
        if (!alreadyDone && action is not AddStrokeAction)
            PruneStrokeCache();
        _gridDirty = true;
    }

    // =======================================================================
    // Erasing
    // =======================================================================
    private void EraseAt(Vector2 from, Vector2 to)
    {
        if (_page == null) return;
        // One candidate query for the whole gesture step. The pad is the widest
        // query-side tolerance either mode uses; per-element thickness is already
        // baked into the indexed bounds.
        float qp = Math.Max(EraserRadius, 8f);
        float qx0 = Math.Min(from.X, to.X) - qp, qy0 = Math.Min(from.Y, to.Y) - qp;
        float qx1 = Math.Max(from.X, to.X) + qp, qy1 = Math.Max(from.Y, to.Y) + qp;
        var shCand = ShapeCandidates(qx0, qy0, qx1, qy1);
        var stCand = StrokeCandidates(qx0, qy0, qx1, qy1);
        // §58.11 ruling R3: THE ERASER ERASES ONLY VISIBLE INK. Every element
        // loop below - shapes in both modes, strokes in Object mode, strokes in
        // Point mode under every style (hard, soft, slice, nudge) - skips an
        // element whose layer draws nothing, through LayerPick.Erasable: the
        // plan's IsDrawn, the very fact the eraser PREVIEW (FindStrokeNear,
        // via LayerPick.Topmost) already refuses on. So the preview and the
        // erase agree. Paint is not layered (58.2) and is rubbed as before.
        var plan = CurrentDrawPlan(_page);
        // shapes are erased whole in either mode — but images and tables are never
        // erased (move/delete them with the selection tools instead; owner rulings
        // 2026-11-24 and 2026-12-22, exception to CONCEPTS-REF 58.11.5)
        for (int i = _page.Shapes.Count - 1; i >= 0; i--)
        {
            var sh = _page.Shapes[i];
            if (shCand != null && !shCand.Contains(sh)) continue;
            if (LayerPick.SparedByEraser(sh)) continue;
            if (sh.Kind == ShapeKind.Image) continue;
            if (!LayerPick.Erasable(plan, sh.LayerKey)) continue;
            float tolS = sh.Size + 8f;
            if (DistToShapeOutline(sh, from) <= tolS || DistToShapeOutline(sh, to) <= tolS)
            {
                _eraseRemovedShapes.Add((i, sh));
                RemoveShapeAt(i);
                if (_activeShape == sh) _activeShape = null;
            }
        }
        if (_gestureEraserMode == EraserMode.Object)
        {
            for (int i = _page.Strokes.Count - 1; i >= 0; i--)
            {
                var s = _page.Strokes[i];
                if (stCand != null && !stCand.Contains(s)) continue;
                if (!LayerPick.Erasable(plan, s.LayerKey)) continue;   // §58.11 R3
                float tol = s.Size + 6f;
                bool hit = s.Points.Any(p =>
                    GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to) <= tol);
                if (hit)
                {
                    _eraseRemoved.Add((i, s));
                    RemoveStrokeAt(i);
                }
            }
        }
        else
        {
            float r = EraserRadius;
            // Walk the live list backwards so the index is the stroke's real
            // position (no IndexOf) and freshly inserted fragments — placed at
            // i and above — are never re-examined this pass. Every mutation still
            // routes through RemoveStrokeAt/InsertStroke so the spatial index and
            // the stroke-count net stay correct (CONSTRAINT 5).
            for (int i = _page.Strokes.Count - 1; i >= 0; i--)
            {
                var s = _page.Strokes[i];
                if (stCand != null && !stCand.Contains(s)) continue;
                if (!LayerPick.Erasable(plan, s.LayerKey)) continue;   // §58.11 R3, every style

                bool any = false;
                foreach (var p in s.Points)
                    if (GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to) <= r) { any = true; break; }
                if (!any) continue;

                // The style shapes the surviving geometry; null = leave this stroke
                // untouched this step (e.g. Slice with no true crossing).
                var frags = StrokeFragmenter.Split(s, _gestureEraserStyle, from, to, r);
                if (frags == null) continue;

                RemoveStrokeAt(i);
                // A fragment from earlier in this gesture: its original was
                // already recorded, so only record genuinely original strokes.
                if (!_gestureFragments.Remove(s)) _eraseRemoved.Add((i, s));

                int insertAt = i;
                foreach (var frag in frags)
                {
                    InsertStroke(insertAt++, frag);
                    _gestureFragments.Add(frag);
                }
            }
        }

        // Raster paint is not in the spatial index, so the eraser rubs it away by
        // cutting DestinationOut dabs into the tiles along this step (§6.2). Both
        // eraser modes erase paint the same way — paint has no "object" to slice.
        ErasePaint(from, to);
    }

    /// <summary>Cut the eraser path out of the resident paint tiles, snapshotting
    /// each tile once for undo (§6.2). No-op when the page has no paint.</summary>
    private void ErasePaint(Vector2 from, Vector2 to)
    {
        if (_paint == null || _paintEraseBefore == null) return;
        float r = EraserRadius;
        _paint.EraseSegment(_canvas, from, to, r, tile =>
        {
            var key = (tile.Tx, tile.Ty);
            if (_paintEraseBefore.ContainsKey(key)) return;
            _paintEraseBefore[key] = (true,
                PaintTileCodec.CompressRaw(tile.Colour.GetPixelBytes()),
                PaintTileCodec.CompressRaw(tile.Height.GetPixelBytes()));
        });
    }

    /// <summary>Build the paint-erase undo step for the gesture just finished, or
    /// null if no paint was cut. The after-state is read back here, at pen-up.</summary>
    private IPageAction? BuildPaintEraseAction()
    {
        if (_paint == null || _paintEraseBefore == null || _paintEraseBefore.Count == 0) return null;
        var caps = new List<PaintTileCapture>(_paintEraseBefore.Count);
        foreach (var ((tx, ty), before) in _paintEraseBefore)
        {
            byte[]? ac = null, ah = null;
            if (_paint.TryGet(tx, ty, out var t))
            {
                ac = PaintTileCodec.CompressRaw(t.Colour.GetPixelBytes());
                ah = PaintTileCodec.CompressRaw(t.Height.GetPixelBytes());
            }
            caps.Add(new PaintTileCapture(tx, ty, before.Existed, before.ColourZ, before.HeightZ, ac, ah));
        }
        return new PaintTilesAction(_paint, _canvas, caps, null, "Erase paint");
    }

    // ---- eraser styles (§7.c): moved to Models/StrokeFragmenter.cs so that
    // fragments of stamped strokes keep their stamp sequence (PenStroke.ArcStart).

    // =======================================================================
    // Lasso selection
    // =======================================================================
    /// <summary>17.10's second and third controls, as one predicate: may this
    /// element be caught by a selection right now?
    ///
    /// <para><b>The layer half goes through <see cref="PageLayers.CanSelect"/>
    /// and nowhere else.</b> 18.1 asks for exactly that - "if something needs to
    /// know about layers, it asks PageLayers" - and that predicate is already
    /// scope AND not hidden AND not locked, so there is nothing to reimplement
    /// here. On a page with one implicit layer it answers true for everything,
    /// which is why the All/Active control is real rather than aspirational the
    /// moment it is drawn.</para>
    ///
    /// <para>The lock half is the ELEMENT's own <c>Locked</c> flag, which is a
    /// different thing from a locked layer and is the one the padlock control
    /// switches: open padlock = INCLUDE, closed = IGNORE.</para>
    ///
    /// <para>§58.10 ruling A: the body is <see cref="LayerPick.Catchable"/>
    /// (Win2D-free, run by tools/LayerRoundTrip), and CanSelect now refuses a
    /// layer at 0% as well as a hidden one - <see cref="PageLayers.IsVisible(Layer)"/>.</para></summary>
    private bool CanCatch(int layerKey, bool elementLocked)
    {
        if (_page == null) return true;
        return LayerPick.Catchable(_page, layerKey, elementLocked, IgnoreLocked, SelectScope);
    }

    /// <summary>§49 / 18.8: THE RENDER-TIME LAYER ANSWER, and the only place the
    /// draw path asks for it. 0 means "hidden - draw nothing at all".
    ///
    /// <para>Goes through <see cref="PageLayers.EffectiveOpacity"/> and nowhere
    /// else, for 18.1's reason: the selection path already asks
    /// <see cref="PageLayers.CanSelect"/> through <see cref="CanCatch"/>, and a
    /// second, separately-written idea of "is this layer showing" is how the two
    /// eventually disagree about the same layer.</para>
    ///
    /// <para><b>A read. It cannot write.</b> The multiplier is handed to a LOCAL
    /// in <see cref="DrawStroke"/>/<see cref="DrawShape"/> at the exact point the
    /// element's own opacity is resolved for drawing, which is the shape 16.7
    /// item 1 already uses for the veil: a local in, a local out, no reference to
    /// the element to write back through. 18.8's "applied at DRAW TIME and never
    /// written back" is kept the same way, by the same means.</para></summary>
    private float LayerMultiplier(int layerKey)
        => _page == null ? 1f : PageLayers.EffectiveOpacity(_page, layerKey);

    /// <summary>§49: call after ANY change to a layer's Hidden or Opacity.
    ///
    /// <para><b>The ink cache is the whole reason this exists.</b> #43's cache
    /// holds RENDERED PIXELS of every settled stroke, and it is only rebuilt
    /// when something marks it dirty. Hiding a layer changes what should be in
    /// those pixels without touching a single stroke, so on any page at or over
    /// <c>InkCacheThreshold</c> the layer would go on showing from the cache and
    /// the feature would look broken on exactly the big pages it matters on -
    /// while working perfectly on every small page anyone tested it with. This
    /// is the same hazard 16.7 met and answered by standing the cache down for
    /// the duration of a fade; a fade is per-frame, a layer toggle is discrete,
    /// so a dirty flag is the right form of the same answer.</para>
    ///
    /// <para>The text layer is rebuilt for the reason
    /// <see cref="RebuildTextLayer"/> gives: a hidden layer's boxes must stop
    /// existing, not merely stop being painted.</para>
    ///
    /// <para><paramref name="visibilityChanged"/> false is the OPACITY-SLIDER
    /// path, and it exists to avoid two real costs. A full
    /// <see cref="RebuildTextLayer"/> tears down and rebuilds every
    /// <c>RichEditBox</c> on the page - expensive on a text-heavy page at slider
    /// tick rate - and it CLEARS <see cref="ActiveTextBox"/>, so dragging the
    /// slider while a box had the caret would take the caret away on the first
    /// tick. Nothing appears or disappears when only the multiplier moves, so
    /// the existing containers just take the new value.</para></summary>
    public void LayersChanged(bool visibilityChanged = true)
    {
        _inkCacheDirty = true;
        // §58.11 ruling R2 - first, and on BOTH paths (the switch and the
        // slider): a selection may not hold anything on a layer that no longer
        // draws. This is the one call every visibility change makes.
        DropInvisibleSelection();
        if (visibilityChanged) RebuildTextLayer();
        else if (_page != null)
        {
            // §58.10 ruling A: an opacity slider that reaches 0% HAS changed
            // visibility - 0% is hidden (PageLayers.IsVisible) - so a box whose
            // layer now draws nothing must stop existing, exactly as a hidden
            // layer's does, or it stays focusable and hit-testable at opacity 0.
            // Leaving 0% brings it back. Only a crossing pays for the rebuild;
            // every other slider tick just moves the multiplier.
            bool crossed = false;
            foreach (var t in _page.Texts)
                if (PageLayers.IsVisible(_page, t.LayerKey) != _textUi.ContainsKey(t.Id)) { crossed = true; break; }
            if (crossed) RebuildTextLayer();
            else
                foreach (var t in _page.Texts)
                    if (_textUi.TryGetValue(t.Id, out var ui))
                        ui.Container.Opacity = LayerMultiplier(t.LayerKey);
        }
        _canvas.Invalidate();
    }

    /// <summary>CONCEPTS-REF 18.9 seam 5: THE LAYER NEW INK LANDS ON.
    ///
    /// <para>Resolved through <see cref="PageLayers.Active"/>, so an
    /// <c>ActiveLayer</c> naming a layer somebody deleted comes back as the base
    /// layer rather than stamping new ink with a key that names nothing.</para></summary>
    public int ActiveLayerKey => _page == null ? PageLayers.BaseKey : PageLayers.Active(_page).Key;

    /// <summary>
    /// §58.11 ruling R2: HIDING A LAYER, OR SETTING IT TO 0%, DROPS THE
    /// SELECTION OF ANYTHING ON IT - and only that. Filters the selected
    /// strokes, shapes and text boxes and the active shape through
    /// <see cref="LayerGate.StaysSelected"/> (the one fact, IsVisible), so
    /// the handles, move, scale, delete, copy and copy-as-image - which all act
    /// on these lists - have nothing invisible left to act on. Anything still
    /// on a drawn layer stays selected. Called from <see cref="LayersChanged"/>.
    /// </summary>
    private void DropInvisibleSelection()
    {
        if (_page == null) return;
        int dropped = LayerGate.DropInvisible(_page, _selected, s => s.LayerKey, _selectedSet)
                    + LayerGate.DropInvisible(_page, _selShapes, s => s.LayerKey, _selShapeSet)
                    + LayerGate.DropInvisible(_page, _selTexts, t => t.LayerKey);
        foreach (var t in _textMoveOrig.Keys.ToList())
            if (!LayerGate.StaysSelected(_page, t.LayerKey)) _textMoveOrig.Remove(t);
        if (_activeShape != null && !LayerGate.StaysSelected(_page, _activeShape.LayerKey))
        {
            _activeShape = null;
            dropped++;
        }
        if (dropped == 0) return;
        RecomputeSelectionBounds();   // publishes the smaller selection to the chrome
        _canvas.Invalidate();
    }

    /// <summary>§58.11 R1: raised when a creation path refuses because the
    /// layer it would land on draws nothing. The page, the message (verbatim,
    /// <see cref="LayerGate.RefusalMessage"/>) and the keys of the layers the
    /// one-tap action should show. MainWindow puts it on the status line with
    /// <see cref="LayerGate.ShowActionFor"/> - "Show it" for one layer, "Show
    /// them" for several (58.12).</summary>
    public event Action<NotePage, string, int[]>? CreationRefused;

    /// <summary>
    /// §58.11 ruling R1: THE CREATION GATE. Every path that creates content on
    /// the active layer calls this FIRST and creates nothing when it answers
    /// false. A false answer has already raised <see cref="CreationRefused"/>
    /// (one message). The decision is <see cref="LayerGate.RefusesNewContent"/>
    /// - the one fact, IsVisible - so an implicit one-layer page never
    /// refuses.
    /// </summary>
    public bool CanCreateOnActiveLayer()
    {
        if (_page == null) return true;
        var refused = LayerGate.RefusesNewContent(_page);
        if (refused == null) return true;
        CreationRefused?.Invoke(_page, LayerGate.RefusalMessage(_page, new[] { refused }, paste: false),
                                new[] { refused.Key });
        return false;
    }

    /// <summary>
    /// §58.11 R1's one-tap action: shows each named layer on
    /// <paramref name="page"/> (unhide; lift 0% to 100%, <see cref="LayerGate.Show"/>)
    /// and runs the same tail as the Layers panel's switch. Acts only on the
    /// page the refusal was raised on, and only if it is still the open page:
    /// keys are page-scoped (18), so a stale tap after a page switch must not
    /// unhide a layer on some other page. Returns the message to show, or null
    /// when nothing changed.
    /// </summary>
    public string? ShowLayers(NotePage page, IReadOnlyList<int> keys)
    {
        if (_page == null || !ReferenceEquals(page, _page) || page.Layers is not { Count: > 0 } ls) return null;
        // §58.12: every layer the action showed is named, not only the first.
        var shown = LayerGate.ShowAll(ls, keys);
        if (shown.Count == 0) return null;
        LayersChanged();
        ContentChanged?.Invoke();   // saves, and rebuilds an open Layers panel
        return LayerGate.ShownMessage(page, shown);
    }

    /// <summary>Chooses the layer new ink lands on.
    ///
    /// <para><b>Not undoable, on purpose.</b> This is a tool mode, like the pen
    /// in your hand or 18.1's All/Active scope — <c>SyncLog</c> already refuses
    /// to replicate <c>ActiveLayer</c> for the same reason, calling it "per-user
    /// UI state". Putting a mode switch on the undo stack would bury the drawing
    /// operations the user actually wants back.</para></summary>
    public void SetActiveLayer(NotePage owner, int layerKey)
    {
        if (_page == null || !ReferenceEquals(owner, _page)) return;
        PageWrites.SetActiveLayer(owner, layerKey);
    }

    /// <summary>49.8: runs one of the four structural layer edits — add, rename,
    /// reorder, delete — through the page's own undo stack.
    ///
    /// <para>It exists because <c>PushAction</c> is private and must stay that
    /// way: an action pushed from outside would not invalidate the spatial index,
    /// and <see cref="RemoveLayerAction"/> takes elements off the page. Every
    /// caller therefore gets the whole tail — flush, push, drop a selection that
    /// may now point at removed content, and the ink/text/thumbnail refresh
    /// <see cref="LayersChanged"/> owns — rather than being trusted to remember
    /// four of the five.</para>
    ///
    /// <para><b>FlushTexts runs BEFORE the action, not after.</b> A live
    /// <c>RichEditBox</c> holds characters the model has not seen; if a layer
    /// deletion took its <c>TextElement</c> off the page first, the next flush
    /// would look the id up, miss, and silently drop the edit. Flushing first
    /// means the box that is about to be deleted is deleted with its words in
    /// it — which is what undo then brings back.</para>
    ///
    /// <para><b><paramref name="owner"/> is the page the button was drawn for</b>, and an
    /// action for any other page than the open one is dropped (74.2): layer keys start
    /// again on every page, so a tap landing just after a page switch would otherwise
    /// delete the new page's layer of the same number.</para>
    ///
    /// <para>Adding and renaming change no mark and no text box, so they take none of the
    /// tail: the selection and the caret stay where they are.</para></summary>
    public void ApplyLayerAction(NotePage owner, IPageAction action)
    {
        if (_page == null || !ReferenceEquals(owner, _page)) return;
        if (action is AddLayerAction or RenameLayerAction)
        {
            PushAction(action, _page);
            ContentChanged?.Invoke();
            return;
        }
        StopReplay();
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        PushAction(action, _page);
        // A deleted layer can take the selected element with it, and a selection
        // box drawn around something no longer on the page is the shape of bug
        // Undo/Redo already guard against in exactly this way.
        ClearSelection();
        _activeShape = null;
        LayersChanged();
        ContentChanged?.Invoke();
    }

    /// <summary>CONCEPTS-REF §12.4: a way back for a preset that overwrites an
    /// existing perspective grid (see <c>SetPerspectivePresetAction</c>).
    /// Deliberately the THIN wrapper next to <see cref="ApplyLayerAction"/>'s
    /// thick one — a preset touches no selection, no text layer and no layer
    /// visibility, so routing it through that tail would run three refreshes
    /// this change has no business needing. The action has already mutated
    /// the page by the time its one caller reaches here
    /// (<paramref name="alreadyDone"/> defaults to that), so this only makes
    /// the mutation land on the undo stack instead of nowhere.</summary>
    public void ApplyPageAction(IPageAction action, bool alreadyDone = true)
    {
        if (_page == null) return;
        PushAction(action, _page, alreadyDone);
    }

    // =======================================================================
    // §18.5 / 49.8 / 58.4 — THE DRAW PATH'S LAYER ORDER.
    //
    // "Within a layer, the existing type order is preserved exactly. Across
    // layers, layer order wins." 49.8 made the stroke loop and the shape loop
    // each walk the layers bottom first, but ran ALL shapes before ALL strokes,
    // so across element types type order still beat layer order (58.1). 58.4
    // hands the whole order to DrawPlan (LayerModels.cs, Win2D-free, proved by
    // tools/LayerRoundTrip): paint, then per visible layer shapes then strokes.
    //
    // PageLayers.InOrder ALLOCATES three Lists per layer on every call, which is
    // wrong for a loop that runs at 60 Hz on a page with thousands of strokes.
    // So the draw loops walk the plan's steps and filter the list they already
    // hold by DrawPlan.BucketOf - same sequence out, nothing per element
    // allocated. A page with one layer (every page that exists today) has ONE
    // Shapes step and ONE Strokes step, and the per-element bucket test
    // short-circuits on LayerCount before it looks at anything.
    //
    // The plan itself is small but DrawRegion runs once per invalidated REGION,
    // so it is kept here and rebuilt only when what it depends on - the layer
    // list's keys, in order, and each layer's EffectiveOpacity - changes. The
    // comparison is exact (no hash), and walks the list in place, so a reorder,
    // a hide or an opacity change is seen on the very next region.
    // =======================================================================

    private DrawPlan? _drawPlan;
    private int[] _drawPlanKeys = Array.Empty<int>();
    private float[] _drawPlanMul = Array.Empty<float>();

    /// <summary>§58.4: the paint order for this page, from
    /// <see cref="DrawPlan"/>. Cached; see the block comment above.</summary>
    private DrawPlan CurrentDrawPlan(NotePage page)
    {
        var ls = page.Layers;
        int n = ls?.Count ?? 0;
        bool same = _drawPlan != null && _drawPlanKeys.Length == n;
        for (int i = 0; same && i < n; i++)
            if (ls![i].Key != _drawPlanKeys[i] ||
                PageLayers.EffectiveOpacity(ls[i]) != _drawPlanMul[i]) same = false;
        if (same) return _drawPlan!;

        _drawPlan = new DrawPlan(PageLayers.All(page));
        _drawPlanKeys = new int[n];
        _drawPlanMul = new float[n];
        for (int i = 0; i < n; i++)
        {
            _drawPlanKeys[i] = ls![i].Key;
            _drawPlanMul[i] = PageLayers.EffectiveOpacity(ls[i]);
        }
        return _drawPlan;
    }

    private void SelectWithLasso(List<Vector2> poly)
    {
        if (_page == null) return;
        _selected.Clear();
        _selectedSet.Clear();
        _selShapes.Clear();
        _selShapeSet.Clear();
        _selTexts.Clear();
        // Anything the lasso can select must overlap the lasso's bounding box.
        float lx0 = float.MaxValue, ly0 = float.MaxValue, lx1 = float.MinValue, ly1 = float.MinValue;
        foreach (var v in poly)
        {
            if (v.X < lx0) lx0 = v.X;
            if (v.Y < ly0) ly0 = v.Y;
            if (v.X > lx1) lx1 = v.X;
            if (v.Y > ly1) ly1 = v.Y;
        }
        var lsCand = poly.Count > 0 ? StrokeCandidates(lx0, ly0, lx1, ly1) : null;
        var lhCand = poly.Count > 0 ? ShapeCandidates(lx0, ly0, lx1, ly1) : null;
        // §58.10 ruling A: the element walk and its gate are LayerPick.Lasso
        // (Win2D-free, run by tools/LayerRoundTrip), whose gate is
        // LayerPick.Catchable - the one CanCatch and the click use. Only the
        // geometry is supplied from here; it is the geometry this loop had.
        var caughtStrokes = new List<PenStroke>();
        var caughtShapes = new List<ShapeElement>();
        LayerPick.Lasso(_page, IgnoreLocked, SelectScope,
            lsCand == null ? null : s => lsCand.Contains(s),
            s =>
            {
                int inside = s.Points.Count(p => GeometryUtil.PointInPolygon(new Vector2(p.X, p.Y), poly));
                // Partial: any part of the stroke inside the lasso catches it.
                // Complete: the whole stroke has to be inside (UI-SPEC-V2 1.3).
                return SelectPartial ? inside > 0 : inside == s.Points.Count;
            },
            lhCand == null ? null : sh => lhCand.Contains(sh),
            sh =>
            {
                var r = ShapeBounds(sh);
                var c = new Vector2((float)(r.X + r.Width / 2), (float)(r.Y + r.Height / 2));
                return GeometryUtil.PointInPolygon(c, poly);
            },
            // The CENTRE, which a rotation about that same centre does not move -
            // so this test is already rotation-correct and stays that way.
            t => GeometryUtil.PointInPolygon(TextCentreWorld(t), poly),
            caughtStrokes, caughtShapes, _selTexts);
        foreach (var s in caughtStrokes) { _selected.Add(s); _selectedSet.Add(s); }
        foreach (var sh in caughtShapes) { _selShapes.Add(sh); _selShapeSet.Add(sh); }
        _activeShape = null; // a multi-selection supersedes the single active shape
        RecomputeSelectionBounds();
    }

    private void RecomputeSelectionBounds()
    {
        RecomputeSelectionBoundsCore();
        SyncTextLayerHitTest();
        // Every path that changes the multi-selection ends here, so this is the
        // one place the dial, the pen row and the selection chrome have to be
        // told (16.3 / 16.9). SelectionState drops a publish that says the same
        // thing as the last one, so calling it from a hot path is free.
        PublishSelection();
        // ...and that dropping is exactly why the chrome needs telling
        // separately. The recompute after a DROP publishes the same kind, the
        // same count and the same flags as before the drag, so Changed never
        // fires and nothing would re-place the marks at their new home.
        SubjectMoved?.Invoke();
    }

    private void RecomputeSelectionBoundsCore()
    {
        if (!HasMultiSelection) { _selBounds = Rect.Empty; return; }
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Inc(double x, double y)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }
        foreach (var s in _selected)
            foreach (var p in s.Points) Inc(p.X, p.Y);
        foreach (var sh in _selShapes)
        {
            var r = ShapeBounds(sh);
            Inc(r.Left, r.Top); Inc(r.Right, r.Bottom);
        }
        foreach (var t in _selTexts)
        {
            // 17.11a: a text box TURNS, so its four corners are what bound it and
            // not its stored X/Y/W/H. Taking the unrotated box here drew a
            // marquee that cut the corners off a tilted box and left a gap on its
            // flat sides - and, worse, gave the rotate sweep a centre that was
            // not the centre of what the user could see.
            foreach (var c in TextCornersWorld(t)) Inc(c.X, c.Y);
        }
        if (minX == double.MaxValue) { _selBounds = Rect.Empty; return; }
        _selBounds = new Rect(minX - 8, minY - 8, (maxX - minX) + 16, (maxY - minY) + 16);
    }

    /// <summary>A text box's RENDERED size in world units.
    ///
    /// <para>The height is not in the model - it comes from the wrapped content,
    /// so only the live XAML container knows it. The fallback is the model's own
    /// width and the 40 every other site in this codebase assumes
    /// (<c>MirrorMixedAction</c>, <c>RotateQuarterMixedAction</c>,
    /// <c>ActionBounds.Of</c>), which matters before the first layout pass and
    /// for a page being measured without a text layer at all.</para></summary>
    private (double W, double H) TextBoxSizeWorld(TextElement t)
    {
        double w = Math.Max(60, t.Width), h = 40;
        if (_textUi.TryGetValue(t.Id, out var ui))
        {
            if (ui.Container.ActualWidth > 0) w = ui.Container.ActualWidth;
            if (ui.Container.ActualHeight > 0) h = ui.Container.ActualHeight;
        }
        return (w, h);
    }

    /// <summary>The centre a text box turns about: the container's own centre,
    /// which is what <c>RenderTransformOrigin 0.5,0.5</c> means on the editing
    /// overlay and what the Win2D path mirrors. Rotation does not move it, which
    /// is why the lasso's centre test needs no rotation of its own.</summary>
    private Vector2 TextCentreWorld(TextElement t)
    {
        var (w, h) = TextBoxSizeWorld(t);
        return new Vector2((float)(t.X + w / 2), (float)(t.Y + h / 2));
    }

    /// <summary>The four corners of a text box as they are actually drawn,
    /// turned by its own <see cref="TextElement.Rotation"/>.</summary>
    private Vector2[] TextCornersWorld(TextElement t)
    {
        var (w, h) = TextBoxSizeWorld(t);
        var c = new Vector2((float)(t.X + w / 2), (float)(t.Y + h / 2));
        var box = new[]
        {
            new Vector2((float)t.X, (float)t.Y),
            new Vector2((float)(t.X + w), (float)t.Y),
            new Vector2((float)(t.X + w), (float)(t.Y + h)),
            new Vector2((float)t.X, (float)(t.Y + h)),
        };
        if (Math.Abs(t.Rotation) < 0.01) return box;
        for (int i = 0; i < box.Length; i++) box[i] = RotatePoint(box[i], c, t.Rotation);
        return box;
    }

    // =======================================================================
    // THE SELECTION, PUBLISHED (CONCEPTS-REF 16.3 / 16.9)
    //
    // One description of what is selected and what it SUPPORTS, so the dial, the
    // pen row and the selection chrome all answer the same question the same
    // way. 16.3 is easy to misread as "something is selected, so grey the dial",
    // and 16.9 corrects that: a selected stroke leaves the dial live and reading
    // that stroke's own values. Nothing below ever asks "is anything selected?"
    // - it asks what the selection HAS.
    // =======================================================================

    /// <summary>Reduce-motion, supplied by the host exactly as the dial and the
    /// fullscreen strip take it. Null reads as "animate".</summary>
    public Func<bool>? ReduceMotion { get; set; }

    /// <summary>World bounds of whatever the selection presentation should frame:
    /// the multi-selection if there is one, otherwise the active shape. Empty
    /// when nothing is selected.
    ///
    /// <para><b>A drag in flight is included.</b> A multi-selection being moved
    /// writes nothing until the drop - its strokes, shapes and texts are
    /// TRANSLATED at draw time by <c>_moveDx</c>/<c>_moveDy</c> while
    /// <c>_selBounds</c> stays where the drag began - so the offset has to be
    /// added here or the presentation frames where the selection used to be.
    /// This predates 17.8, but 17.8 is what exposes it: the tinted rectangle it
    /// removed was the only mark that followed a drag, and the corner circles
    /// and the guides were already standing still behind it. The stale GUIDE is
    /// the worse half - alignment is the only thing a guide is for, and one left
    /// on the old bounds points at nothing that is there any more.</para>
    ///
    /// <para><b>The active-shape branch takes no offset, and must not.</b> A
    /// single shape's drag writes straight through to its own X and Y as the
    /// pointer moves (<c>_activeShape.X = _shapeOrig.X + ...</c>), so
    /// <see cref="ShapeBounds"/> already reports where it is now; adding
    /// <c>_moveDx</c> there would count the same movement twice. A live SCALE
    /// needs nothing either - <c>ApplyScaleLive</c> rewrites <c>_selBounds</c>
    /// itself on every step.</para></summary>
    public Rect SubjectBoundsWorld =>
        HasMultiSelection && !_selBounds.IsEmpty
            ? new Rect(_selBounds.X + _moveDx, _selBounds.Y + _moveDy,
                       _selBounds.Width, _selBounds.Height)
        : _activeShape != null ? ShapeBounds(_activeShape)
        : Rect.Empty;

    /// <summary>World -> screen, the exact inverse of <see cref="ToWorld(Vector2)"/>.
    /// The selection chrome is XAML laid over the canvas, so it needs the same
    /// mapping the draw path uses rather than a second one that can drift.</summary>
    public Vector2 WorldToScreen(Vector2 world) => world * ViewZoom + ViewOffset;

    private bool AnyLocked =>
        _selected.Any(s => s.Locked) || _selShapes.Any(s => s.Locked) ||
        _selTexts.Any(t => LayerPick.IsTextLocked(_page, t)) || (_activeShape?.Locked ?? false);

    /// <summary>True while any part of the selection is locked - the padlock
    /// shows its closed state and the move / scale paths refuse to start.</summary>
    public bool SelectionLocked => AnyLocked;

    /// <summary>The selected attachment's file, or null when the subject is not
    /// a single attachment. The bar's paperclip is live only for this case, on
    /// 16.3's own rule: a subject that lacks a capability greys its control.</summary>
    public ShapeElement? SelectedAttachment
    {
        get
        {
            if (_activeShape is { Kind: ShapeKind.Image } a) return a;
            if (_selected.Count == 0 && _selTexts.Count == 0 &&
                _selShapes.Count == 1 && _selShapes[0].Kind == ShapeKind.Image)
                return _selShapes[0];
            return null;
        }
    }

    private static SubjectKind KindOf(bool ink, bool text, bool attach, bool otherShape)
    {
        int kinds = (ink ? 1 : 0) + (text ? 1 : 0) + (attach || otherShape ? 1 : 0);
        if (kinds == 0) return SubjectKind.None;
        if (kinds > 1) return SubjectKind.Mixed;
        if (ink) return SubjectKind.Ink;
        if (text) return SubjectKind.Text;
        return attach ? SubjectKind.Attachment : SubjectKind.Mixed;
    }

    /// <summary>A value shared by every stroke in the selection, or null when
    /// they disagree. Disagreement is a THIRD state, distinct from "the subject
    /// has no such property": the control stays live, it simply has no single
    /// number to print.</summary>
    private static T? Common<T>(IReadOnlyList<PenStroke> src, Func<PenStroke, T> pick) where T : struct
    {
        if (src.Count == 0) return null;
        T first = pick(src[0]);
        for (int i = 1; i < src.Count; i++)
            if (!EqualityComparer<T>.Default.Equals(pick(src[i]), first)) return null;
        return first;
    }

    private void PublishSelection()
    {
        var strokes = _selected;
        bool ink = strokes.Count > 0;
        bool text = _selTexts.Count > 0;
        var attachment = SelectedAttachment;
        bool otherShape = _selShapes.Any(s => s.Kind != ShapeKind.Image) ||
                          (_activeShape != null && _activeShape.Kind != ShapeKind.Image);
        bool attach = attachment != null || _selShapes.Any(s => s.Kind == ShapeKind.Image);

        var kind = KindOf(ink, text, attach, otherShape);
        int count = strokes.Count + _selShapes.Count + _selTexts.Count +
                    (HasMultiSelection ? 0 : _activeShape != null ? 1 : 0);

        if (kind == SubjectKind.None)
        {
            SelectionState.Clear();
            SetVeil(false);
            return;
        }

        // 16.9: a STROKE has pen size, stability, opacity and a colour, so all
        // four stay live and report the stroke's own values. Anything else in
        // the selection takes one of them away - a photograph has no pen size,
        // a text box has no stabiliser - and that is the ONLY thing that greys a
        // control. An attachment keeps opacity, which is why 16.3 lists opacity
        // beside undo and redo as the three marks that stay live.
        bool pureInk = ink && !text && !attach && !otherShape;
        bool anyShapeOrText = text || attach || otherShape;

        var page = _page;
        var frozen = strokes.ToList();     // the closures below outlive this call
        var frozenTexts = _selTexts.ToList();

        // 25.1: A TEXT BOX CAN NOW TAKE A COLOUR, so the thing that greys the
        // colour dot is no longer "anything that is not pure ink". 16.3's rule is
        // unchanged and is now simply being applied to a subject whose
        // capabilities changed: an ATTACHMENT still cannot be recoloured and
        // neither can a drawn shape, so those two keep the white, inert dot. Ink
        // and text together take ONE colour - 25.6 argues why that is the honest
        // answer for a mixed lasso rather than refusing it.
        bool canColour = (ink || text) && !attach && !otherShape;

        // The selection's own colour, across BOTH kinds. A box with no colour of
        // its own reports the ink it is ACTUALLY DRAWN IN, so black strokes plus
        // a default text box on a white page read as one colour rather than as a
        // disagreement the dot would have to blank.
        Color? subjectInk = null;
        if (canColour)
        {
            bool first = true;
            foreach (var c in frozen.Select(s => ColorUtil.Parse(s.Color))
                                    .Concat(frozenTexts.Select(TextInkFor)))
            {
                if (first) { subjectInk = c; first = false; }
                else if (!subjectInk!.Value.Equals(c)) { subjectInk = null; break; }
            }
        }

        var subject = new SelectionSubject
        {
            Kind = kind,
            Count = count,
            HasPenSize = pureInk,
            HasStability = pureInk,
            // Opacity is the one property everything on the page has.
            HasOpacity = pureInk || attach || !anyShapeOrText,
            CanRecolour = canColour,
            Size = pureInk ? Common(frozen, s => s.Size) : null,
            Stability = pureInk ? Common(frozen, s => s.Sens) : null,
            Opacity = pureInk ? Common(frozen, s => s.Opacity ?? 1f) : null,
            Ink = subjectInk,
            SetSize = pureInk && page != null
                ? v => Restyle(frozen, RestyleStrokesAction.Field.Size, v)
                : null,
            SetStability = pureInk && page != null
                ? v => Restyle(frozen, RestyleStrokesAction.Field.Stability, v)
                : null,
            SetOpacity = pureInk && page != null
                ? v => Restyle(frozen, RestyleStrokesAction.Field.Opacity, v)
                : null,
            SetInk = canColour && page != null
                ? c => RecolourSelection(frozen, frozenTexts, c)
                : null,
            // 76.8: the page goes grey behind ANY selection, as it does in Concepts: strokes, shapes and
            // text as well as 16.7's attachment. A shape that was only just drawn is not a selection yet,
            // and a table is typed into, so those two leave the page as it is.
            FadesPage = attach || HasMultiSelection ||
                        (Tool == ToolType.Mouse && _activeShape is { Kind: not ShapeKind.Table }),
            IsLocked = AnyLocked,
        };

        SelectionState.Set(subject);
        SetVeil(subject.FadesPage);
    }

    private void Restyle(List<PenStroke> strokes, RestyleStrokesAction.Field field,
                         float value, string colour = "")
    {
        if (_page == null || strokes.Count == 0) return;
        PushAction(new RestyleStrokesAction(strokes, field, value, colour), _page);
        _inkCacheDirty = true;
        PublishSelection();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    // =======================================================================
    // 25: TEXT COLOUR
    // =======================================================================

    /// <summary>The colour ONE box is drawn in: its own if it has one, the page's
    /// ink convention if it does not. The single answer the editor, the veil, the
    /// raster and both exporters take.</summary>
    /// <para>25.4 puts the page's half of the answer in
    /// <see cref="PageTheme.TextInk"/>, where it can be compiled into a console
    /// harness and measured - see tools/TextColourRoundTrip.</para>
    private Color TextInkFor(TextElement t) =>
        t.TextColor is { Length: > 0 } hex
            ? ColorUtil.Parse(hex)
            : PageTheme.TextInk(_page != null ? ColorUtil.Parse(_page.Background) : Colors.White);

    /// <summary>2.2: PINS THE EDITOR'S OWN GROUND AND MARK AGAINST WinUI'S
    /// VISUAL STATES.
    ///
    /// <para><b>The defect, measured on screen.</b> A box being edited on a
    /// <c>#FCFCFC</c> page drew its words on <c>#606060</c> - a dark grey slab
    /// on white paper, <b>2.93:1</b>, under <see cref="PagePlate.MarkFloor"/>,
    /// and the lowest-contrast text anywhere on the page is the text the user is
    /// currently typing.</para>
    ///
    /// <para><b>Where #606060 comes from - arithmetic, not a guess.</b> The box
    /// below sets <c>Background = Transparent</c> and <c>Foreground = boxInk</c>,
    /// and WinUI's RichEditBox template overrides BOTH from its visual states:
    /// a VisualState setter outranks a local value for as long as the state
    /// holds. <c>TextControlBackgroundFocused</c> resolves to the DARK theme's
    /// <c>ControlFillColorInputActive</c>, <c>#B31E1E1E</c>, and composited over
    /// the paper that is
    /// <code>0x1E * (179/255) + 0xFC * (1 - 179/255) = 96.17 -> #606060</code>
    /// on all three channels. The theme is dark because
    /// <c>MainWindow.ApplyTheme</c> sets <c>RootGrid.RequestedTheme</c> from
    /// <c>PageTheme.IsDark</c> - the SHELL's darkness - and on a default install
    /// the shell is a pinned dark <c>#0F0E10</c> under white paper. §0's split
    /// pair once more, arriving through a WinUI resource rather than through one
    /// of ours.</para>
    ///
    /// <para><b>Why the ground and the mark HAD to move together.</b> Fixing the
    /// ground alone would have shipped a regression, and it was measured before
    /// it was avoided. <c>TextControlForegroundFocused</c> overrides
    /// <c>Foreground</c> the same way, and on a RE-OPENED box it wins: screen
    /// reading <c>#FFFFFF</c> on <c>#606060</c>, 6.29:1. Take the grey away
    /// without taking the white away and that becomes <c>#FFFFFF</c> on
    /// <c>#FCFCFC</c> - <b>1.02:1</b>, invisible, far worse than the defect being
    /// fixed. §0's rule is not a formality here: it is the difference between
    /// this change and a much worse bug.</para>
    ///
    /// <para><b>What is pinned, and what deliberately is not.</b> Background:
    /// all four states, to the Transparent this box already declares - the
    /// editor then stands on the PAGE, where <see cref="PageTheme.TextInk"/>
    /// carries a proven floor of 4.183:1 over the WHOLE sRGB gamut, not merely
    /// over the nine shipped papers. Foreground: <b>only</b> PointerOver and
    /// Focused, the two states that were observed overriding it. The NORMAL
    /// state is left alone on purpose - <c>ApplyTextVeil</c> writes
    /// <c>Foreground</c> on every unfocused box on every frame of a veil fade,
    /// and pinning Normal would freeze the veil solid.</para></summary>
    private static void PinEditorBrushes(RichEditBox box, Color ink)
    {
        try
        {
            var clear = new SolidColorBrush(Colors.Transparent);
            box.Resources["TextControlBackground"] = clear;
            box.Resources["TextControlBackgroundPointerOver"] = clear;
            box.Resources["TextControlBackgroundFocused"] = clear;
            box.Resources["TextControlBackgroundDisabled"] = clear;
            var mark = new SolidColorBrush(ink);
            box.Resources["TextControlForegroundPointerOver"] = mark;
            box.Resources["TextControlForegroundFocused"] = mark;
        }
        catch { }
    }

    /// <summary>25.2: writes a colour ACROSS A WHOLE LIVE BOX - every existing
    /// character, and in an empty box the default character format so the first
    /// character typed takes it. 78.10: the default used to be set in a box with
    /// words too, and that put every word back to it, bold and sizes included.</summary>
    private static void StampTextColour(RichEditBox box, Color ink)
    {
        TextStamp.Colour(box.Document, ink);   // 78.10: and only the colour
        try { box.Foreground = new SolidColorBrush(ink); } catch { }
    }

    /// <summary>78.2: the ink a box with no colour of its own is written in on this page.</summary>
    private string? PageTextInkHex =>
        _page == null ? null : ColorUtil.ToHex(PageTheme.TextInk(ColorUtil.Parse(_page.Background)));

    /// <summary>25.1: ONE colour onto everything in the selection that can take
    /// one - strokes and text boxes together, as a single undo step.
    ///
    /// <para>25.6: a lasso holding both is not refused and is not split. The user
    /// picked one colour with one gesture over one selection; handing the strokes
    /// that colour and leaving the words black would be the same "did nothing"
    /// failure 16.3 exists to prevent, one level down.</para></summary>
    private void RecolourSelection(List<PenStroke> strokes, List<TextElement> texts, Color c)
    {
        if (_page == null || (strokes.Count == 0 && texts.Count == 0)) return;
        string hex = ColorUtil.ToHex(c);
        // RecolourTextsAction captures each box's RTF so undo can put the words
        // back exactly, so the words have to BE in the model first.
        // §56: a RELEASING flush, because RebuildTextLayer below tears every box
        // down whenever texts is non-empty. It has to trim HERE, before the
        // snapshot: if the rebuild's own flush did the trimming, the snapshot
        // would hold the untrimmed document and one Ctrl+Z of this recolour
        // would bring every dropped paragraph back.
        // 56.9: RebuildTextLayer flushes these same boxes a SECOND time, before
        // the latches clear. If the trim here is refused by a post-check, its
        // restore leaves the live box one paragraph longer; _trimRefused keeps
        // that second flush from storing the restored document over the
        // untrimmed edit stored here (TextTrim.FlushBox).
        if (texts.Count > 0 && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(releasing: true, stopOnFail: true))) return;

        var parts = new List<IPageAction>();
        if (strokes.Count > 0)
            parts.Add(new RestyleStrokesAction(strokes, RestyleStrokesAction.Field.Colour, 0f, hex));
        if (texts.Count > 0)
            parts.Add(new RecolourTextsAction(texts, hex, PageTextInkHex));
        PushAction(parts.Count == 1 ? parts[0] : new CompositeAction(parts, "Selection colour"), _page);

        if (texts.Count > 0)
        {
            // 25.5: the wheel is the only place a text colour is ever chosen, so
            // the colour just picked is also the one the NEXT box is created in.
            PendingTextColor = hex;
            try { TextColourChosen?.Invoke(hex); } catch { }
            // The boxes are XAML, not Win2D: only a rebuild re-reads the field,
            // and BuildTextUi's stamp is what puts the colour on the screen.
            RebuildTextLayer();
            // §50: AND THE STAMP STILL REACHES THE FILE. This is the one path
            // that edits a box's document with no focus anywhere in it - a lasso
            // recolour stamps every box in the selection - so the boxes are
            // marked touched AFTER the rebuild, which is what clears the latch.
            // Without this, 25.2's stored RTF would keep the old colour while
            // the field carried the new one. Nothing READS the stale one
            // (ResolveChosenColours hands a field-coloured box's runs back as
            // "take the box's answer"), but a fix for one defect should not
            // quietly introduce a disagreement another section closed.
            foreach (var t in texts) NoteTextTouched(t.Id);
        }
        _inkCacheDirty = true;
        PublishSelection();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    /// <summary>25.3: the format bar's own per-run colour picker hands the box
    /// back to its RTF.
    ///
    /// <para>Without this the two controls fight silently: a box with a whole-box
    /// colour is re-stamped every time it is built, so a word coloured with the
    /// format bar would look right until the next rebuild and then quietly go
    /// back. The rule is "the last control you used wins", and it is the only one
    /// of the two that can be stated in a sentence.</para>
    ///
    /// <para>What the user gives up by reaching for the per-run picker is stated
    /// in 25.3 and is NOT new: per-run colour has never reached the canvas raster
    /// or either exporter. 43 closes that: RtfRunParser reads the colour table
    /// and 43.2 decides which of the colours in it anybody actually chose.</para></summary>
    public void ClearActiveTextColour()
    {
        if (_page == null || ActiveTextBox == null) return;
        foreach (var (k, ui) in _textUi)
        {
            if (!ReferenceEquals(ui.Box, ActiveTextBox)) continue;
            var t = _page.Texts.FirstOrDefault(x => x.Id == k);
            if (t is { TextColor: { Length: > 0 } }) { t.TextColor = null; ContentChanged?.Invoke(); }
            return;
        }
    }

    /// <summary>25.5: the user chose a colour for TYPED WORDS with nothing
    /// selected. It becomes the pending colour for the next box, and - if a box
    /// is open under the caret - that box's colour too, undoably.
    ///
    /// <para>The open box is recoloured IN PLACE rather than through
    /// RebuildTextLayer, because a rebuild clears ActiveTextBox and would take
    /// the caret out from under someone who is mid-sentence.</para></summary>
    public void SetTextColour(Color c)
    {
        string hex = ColorUtil.ToHex(c);
        PendingTextColor = hex;
        try { TextColourChosen?.Invoke(hex); } catch { }

        var box = ActiveTextBox;
        if (_page != null && box != null)
        {
            Guid id = Guid.Empty;
            foreach (var (k, ui) in _textUi)
                if (ReferenceEquals(ui.Box, box)) { id = k; break; }
            var t = id == Guid.Empty ? null : _page.Texts.FirstOrDefault(x => x.Id == id);
            if (t != null)
            {
                if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return; // capture the words as they stand
                PushAction(new RecolourTextsAction(new List<TextElement> { t }, hex, PageTextInkHex), _page);
                StampTextColour(box, c);
                NoteTextTouched(t.Id);                         // §50: the stamp is an edit
                FlushTextsGuarded();                           // and store the stamped RTF
                ContentChanged?.Invoke();
            }
        }
        _canvas.Invalidate();
    }

    // =======================================================================
    // THE TEXT BEING EDITED (CONCEPTS-REF 11.9)
    //
    // 11.9 asks for "quick-action buttons above the text bubble ... a Cancel
    // Editing affordance with a red X, and a row of attach / duplicate / lock /
    // delete marks". THE STATE THAT BELONGS TO IS EDITING, NOT SELECTION, and
    // this block exists because those are two different states in this file:
    //
    //   SELECTED is published through SelectionState by PublishSelection above,
    //   and is reached only by the lasso (SelectInPolygon), a click on a stroke
    //   (SelectSingleStroke, 16.10), a paste, Select All and the table row and
    //   column selectors. NOTHING puts a text box into _selTexts because it was
    //   tapped into, so a box being typed in publishes no selection and
    //   SelectionChrome never appears for it.
    //
    //   EDITING is ActiveTextBox - a RichEditBox with the caret in it. It raises
    //   ActiveTextChanged, and the surface it currently brings up is the pinned
    //   top FormatBar (MainWindow.UpdateFormatBarVisibility).
    //
    // "CANCEL EDITING" IS WHAT SETTLES WHICH OF THE TWO 11.9 MEANS. You cannot
    // cancel editing a box you are not editing; a lasso-selected text box has no
    // caret and no focus. So 11.9 is the editing state's own subject, and
    // SelectionChrome reads it through the members below exactly as it reads
    // SelectionLocked and SelectedAttachment for the selected state - one class,
    // two triggers, so the two bars can never be on screen together.
    //
    // TABLE CELLS ARE NOT SUBJECTS. A cell's bubble has no independent existence
    // to duplicate, lock or delete - its TextElement IS the cell, and this file
    // already records (see the LostFocus guard, #cellfix) that removing one
    // leaves the cell untypeable forever. Every member below reads through
    // EditingPair, which returns null for anything carrying a TableId.
    // =======================================================================

    /// <summary>Raised when the bubble being edited changes SHAPE or POSITION -
    /// it grew a line, or its grip was dragged. The chrome above it has to move
    /// with it, and neither <see cref="ViewChanged"/> (pan and zoom only) nor
    /// <see cref="ActiveTextChanged"/> (which box, not where) fires for either.
    ///
    /// <para>Raised from the container's own SizeChanged rather than from the
    /// TextChanged that caused it, because AutoSizeBubble sets Width and Height
    /// and the container's ActualWidth does not follow until layout has run. A
    /// bar placed from the pre-layout size lags the bubble by one frame on every
    /// keystroke, which is exactly the jitter this event exists to avoid.</para></summary>
    public event Action? EditingTextGeometryChanged;

    private void RaiseEditingGeometry(RichEditBox box)
    {
        if (ReferenceEquals(ActiveTextBox, box)) EditingTextGeometryChanged?.Invoke();
    }

    /// <summary>The model and the container behind <see cref="ActiveTextBox"/>,
    /// or null when nothing is being edited or the box is a table cell.</summary>
    private (TextElement Text, Grid Container)? EditingPair()
    {
        if (_page == null || ActiveTextBox == null) return null;
        foreach (var (id, ui) in _textUi)
        {
            if (!ReferenceEquals(ui.Box, ActiveTextBox)) continue;
            var t = _page.Texts.FirstOrDefault(x => x.Id == id);
            return t is { TableId: null } ? (t, ui.Container) : null;
        }
        return null;
    }

    /// <summary>The free text bubble currently being edited, or null. This is
    /// 11.9's subject.</summary>
    public TextElement? EditingText => EditingPair()?.Text;

    /// <summary>16.2's padlock, asked of the editing subject. Locked greys the
    /// waste bin, on the same rule the selection bar follows: a control the
    /// subject cannot act through says so rather than looking live.</summary>
    public bool EditingTextLocked => EditingText?.Locked ?? false;

    /// <summary>World bounds of the bubble being edited - what 11.9's bar is
    /// placed "above". Read off the CONTAINER rather than off the model, because
    /// the model carries X, Y and Width but no height: a bubble's height is
    /// whatever its text just wrapped to.
    ///
    /// <para>Canvas.Left/Top and ActualWidth/Height here are all in WORLD units.
    /// The text layer carries the pan/zoom as a RenderTransform, so its children
    /// are laid out in world space and painted through it - which is also why
    /// the grip's drag deltas are applied to Canvas.Left directly.</para>
    ///
    /// <para>A ROTATED bubble reports its unrotated box. That is the same
    /// approximation <see cref="SubjectBoundsWorld"/> makes through ShapeBounds
    /// for a rotated attachment, and it keeps the bar horizontal above a
    /// tilted box rather than tilting the controls with it.</para></summary>
    public Rect EditingTextBoundsWorld
    {
        get
        {
            if (EditingPair() is not { } p) return Rect.Empty;
            double w = p.Container.ActualWidth, h = p.Container.ActualHeight;
            if (w <= 0 || h <= 0) return Rect.Empty;
            double x = Canvas.GetLeft(p.Container), y = Canvas.GetTop(p.Container);
            if (double.IsNaN(x) || double.IsNaN(y)) return Rect.Empty;
            return new Rect(x, y, w, h);
        }
    }

    /// <summary>11.9's red X. IT CANCELS EDITING, NOT THE TEXT - the words stay
    /// on the page and the caret leaves. Anything else would make a red X beside
    /// a waste bin mean the same thing twice, and the destructive one is the bin.
    ///
    /// <para>The blur is done by taking focus onto this control, which is
    /// already how <see cref="SetPendingText"/> takes focus off a RichEditBox
    /// when the Text tool taps empty canvas - the same two lines, including
    /// flipping IsTabStop for the call, because this control is not a tab stop
    /// the rest of the time (see the constructor). The box's own LostFocus
    /// handler is then what clears ActiveTextBox and raises ActiveTextChanged,
    /// so cancelling and clicking away leave the app in one state rather than
    /// two.</para>
    ///
    /// <para>An EMPTY box is removed by that same handler, exactly as it is when
    /// the user clicks away from one. Cancelling out of a box you never typed
    /// into leaves nothing behind, which is the existing promise.</para></summary>
    public void CancelTextEditing()
    {
        if (ActiveTextBox == null) return;
        FlushTextsGuarded();          // commit the live RTF into the model first
        bool tab = IsTabStop;
        IsTabStop = true;
        Focus(FocusState.Programmatic);
        IsTabStop = tab;
    }

    /// <summary>11.9's duplicate, on the editing subject. Deliberately NOT
    /// <see cref="DuplicateSelection"/>: that reads _selected / _selShapes /
    /// _selTexts, all of which are empty while a box is merely being typed in.
    /// The 40-unit offset is the same one it uses, so a duplicated bubble lands
    /// where a duplicated anything else does.</summary>
    public void DuplicateEditingText()
    {
        if (_page == null || EditingText is not { } t) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return; // the clone must carry what has just been typed
        const double offset = 40;
        // The sixth clone path, and it dropped the same two things the other five
        // did: the padlock and the LAYER (CONCEPTS-REF 18.10). CloneAsFreeBox
        // rather than Clone because EditingPair never hands back a table cell -
        // so today the two are the same copy, and if that filter ever changes,
        // duplicating mid-type still cannot stack a ghost cell on the original.
        var clone = t.CloneAsFreeBox();
        clone.X += offset;
        clone.Y += offset;
        PushAction(new AddTextAction(clone), _page);
        // Only the new box, never RebuildTextLayer: a full rebuild would steal
        // focus from the box the user is still typing in, which is the same
        // reason SpawnTextBox builds one box rather than the layer (A2).
        BuildTextUi(clone);
        ContentChanged?.Invoke();
    }

    /// <summary>11.9's padlock. One text, but through the SAME LockMixedAction
    /// the selection bar pushes, so a bubble locked from the editing bar and one
    /// locked from the selection bar are one undo step of one kind.</summary>
    public void ToggleEditingTextLock()
    {
        if (_page == null || EditingText is not { } t) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        PushAction(new LockMixedAction(new List<PenStroke>(), new List<ShapeElement>(),
                                       new List<TextElement> { t }, !t.Locked), _page);
        ContentChanged?.Invoke();
    }

    /// <summary>11.9's waste bin. Refuses while locked, which is 16.2's rule -
    /// "a lock that stops a drag but not a delete is not a lock" - and the bar
    /// greys the mark as well, so the refusal is visible before it is attempted.
    ///
    /// <para>The teardown is RemoveTextAction + RebuildTextLayer +
    /// ActiveTextChanged(null), which is exactly what the box's own close button
    /// used to do. That button is gone: see BuildTextUi.</para></summary>
    public void DeleteEditingText()
    {
        if (_page == null || EditingText is not { } t || t.Locked) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        PushAction(new RemoveTextAction(t), _page);
        RebuildTextLayer();           // clears ActiveTextBox
        ActiveTextChanged?.Invoke(null);
        ContentChanged?.Invoke();
    }

    // =======================================================================
    // 16.7: WHILE AN ATTACHMENT IS SELECTED, THE PAGE FADES TO #8E8E8E
    //
    // "make texts the exact shade of grey shown in photo ... make them slowly
    // turn grey not instantly". Everything the user put on the page
    // de-emphasises so the attachment reads as the thing being worked on.
    //
    // THE CONSTRAINT THAT OUTRANKS EVERYTHING ELSE, from 16.7 item 1: this is a
    // RENDER-TIME effect and must never touch stored colour. The whole mechanism
    // is one pure function, Veil(Color) -> Color, applied to a LOCAL variable at
    // the exact point a stored colour string has just been parsed for drawing:
    //
    //     var color = Veil(ColorUtil.Parse(s.Color), exempt);
    //
    // It takes a Color and returns a Color. It has no reference to the stroke,
    // the shape, the text or the page, so there is nothing for it to write to
    // even by accident, and every alpha and grain variant downstream is derived
    // from that one local. A page saved while faded is byte-identical to the
    // same page saved unfaded - see scratchpad/prove_veil.py, which round-trips
    // a library through select -> save -> deselect -> reload and diffs the
    // stored colours against a baseline.
    // =======================================================================

    /// <summary>16.7: "The colour is #8E8E8E, given directly by the user. Not
    /// sampled, not approximated - that exact value."</summary>
    private static readonly Color VeilGrey = Color.FromArgb(0xFF, 0x8E, 0x8E, 0x8E);

    private double _veil;          // 0 = the page's own colours, 1 = fully #8E8E8E
    private bool _veilWant;        // where it is heading
    private bool _veilTicking;
    private long _veilLastTick;

    /// <summary>True while any of the page is de-emphasised.
    ///
    /// <para><b>Never during an export.</b> <see cref="ExportChromeless"/> is
    /// set for the duration of a capture and already means "this frame is the
    /// drawing, never the editor". A page fade is editor state by definition -
    /// it says which object is being worked on - so an export taken while an
    /// attachment happens to be selected must come out in the page's own
    /// colours. This is the same class of promise as 16.7 item 1 (never write
    /// grey into stored colour), one step further out: never write it into a
    /// file the user asked for either.</para></summary>
    private bool Veiling => _veil > 0.0005 && !ExportChromeless && !_ownColours;

    /// <summary>True while the selection is being copied as a picture: the copy has the page's own colours.</summary>
    private bool _ownColours;

    /// <summary>THE WHOLE EFFECT. A pure Color -> Color, called on a local that
    /// has just been parsed out of stored data and is about to be handed to
    /// Win2D. RGB is pulled toward <see cref="VeilGrey"/>; ALPHA IS NOT TOUCHED,
    /// because the stroke's own opacity is applied to it further down and
    /// fading a translucent stroke must not also make it more opaque.</summary>
    private Color Veil(Color c, bool exempt = false)
    {
        if (exempt || !Veiling) return c;
        double t = Motion.FadeEase(_veil);
        static byte Mix(byte a, byte b, double k) => (byte)Math.Clamp(a + (b - a) * k, 0, 255);
        return Color.FromArgb(c.A, Mix(c.R, VeilGrey.R, t), Mix(c.G, VeilGrey.G, t), Mix(c.B, VeilGrey.B, t));
    }

    /// <summary>The elements THIS veil exempts, so they hold full contrast -
    /// 16.7 item 3, "the attachment itself does not fade. It is the subject."
    ///
    /// <para>A SNAPSHOT of the selection rather than a live read of it, for the
    /// reason <see cref="CaptureVeilSubject"/> gives at length (17.13).</para>
    ///
    /// <para>WITH TWO ATTACHMENTS, both selected ones hold contrast and every
    /// unselected one fades with the rest of the page. That falls out of filling
    /// this set from the SELECTION rather than asking "is this element an
    /// image?", and it is the reading that keeps the effect meaning what it says:
    /// the page recedes behind WHAT IS BEING WORKED ON, and if the user has two
    /// attachments in hand then both of them are.</para></summary>
    private readonly HashSet<object> _veilSubject = new(ReferenceEqualityComparer.Instance);

    private bool IsSubject(PenStroke s) => _veilSubject.Contains(s);
    private bool IsSubject(ShapeElement s) => _veilSubject.Contains(s);
    private bool IsSubject(TextElement t) => _veilSubject.Contains(t);

    /// <summary>17.13: TAKE THE EXEMPTION FROM THE SAME INSTANT AS THE VEIL.
    ///
    /// <para>The veil has two halves and they used to be read off two different
    /// clocks. HOW MUCH veil is <c>_veil</c>, an animated double that takes
    /// 190 ms up and 130 ms down and therefore lags the selection on purpose.
    /// WHO is exempt was read from <c>_selectedSet</c>, <c>_selShapeSet</c> and
    /// <c>_selTexts</c>, which turn over in the instant the click lands. One
    /// <c>OnDraw</c> reads both, so on any edge where the two disagree it paints
    /// a veil raised for one selection through an exemption belonging to
    /// another.</para>
    ///
    /// <para><b>Going in, the two agreed by luck.</b> <c>_activeShape</c> assigns
    /// its backing field before it publishes, so the subject was already exempt
    /// on the first frame - and <c>_veil</c> starts from 0 there in any case, so
    /// even a frame of disagreement would have shown nothing. <b>Coming out they
    /// could not agree.</b> <see cref="PublishSelection"/> clears the selection
    /// and only then calls <see cref="SetVeil"/>, which leaves <c>_veil</c>
    /// sitting at 1 with NOTHING exempt: for the 130 ms of the fade-out the
    /// attachment the veil had been raised for was painted with that veil -
    /// fully grey on the first frame, decaying to none over the rest. That is
    /// 17.13's "turns grey for a moment and returns", and it is exactly why
    /// clicking INTO an attachment never showed it and clicking OUT always
    /// did.</para>
    ///
    /// <para><b>Why a snapshot rather than a second exemption.</b> Another clause
    /// on the test above would silence this one edge and leave both clocks
    /// running, so the next thing to change the settle timing would bring it back
    /// somewhere else. Capturing the subject where the veil level is set leaves
    /// ONE clock. While the veil is up or rising the snapshot is refreshed from
    /// the live selection on every publish, so swapping to a second attachment
    /// moves the exemption in the same frame; while it is coming down the
    /// snapshot is HELD, so the subject the veil was raised for keeps full
    /// contrast until that veil is gone, and <see cref="VeilTick"/> releases it
    /// at <c>_veil</c> 0 - the frame on which nothing is veiled anyway. The
    /// selected attachment therefore never fades, not even transiently.</para>
    ///
    /// <para>Reference identity, not value equality: two strokes with identical
    /// points are two subjects, and <see cref="ReferenceEqualityComparer"/> keeps
    /// saying so even if these models ever become records.</para></summary>
    private bool CaptureVeilSubject()
    {
        var before = _veilSubject.ToArray();
        _veilSubject.Clear();
        foreach (var s in _selectedSet) _veilSubject.Add(s);
        foreach (var sh in _selShapeSet) _veilSubject.Add(sh);
        foreach (var t in _selTexts) _veilSubject.Add(t);
        if (_activeShapeBack != null) _veilSubject.Add(_activeShapeBack);
        // A table's words are text boxes of their own, and they are part of it.
        if (_page != null)
            foreach (var t in _page.Texts)
                if (t.TableId is { } table &&
                    (_activeShapeBack?.Id == table || _selShapes.Any(sh => sh.Id == table)))
                    _veilSubject.Add(t);
        bool moved = before.Length != _veilSubject.Count || !_veilSubject.SetEquals(before);
        if (moved) _liveStep++;
        return moved;
    }

    private void SetVeil(bool on)
    {
        // 17.13: refresh WHO is exempt whenever the veil is up or heading up -
        // including when _veilWant is already true and the early return below
        // fires. Selecting a second attachment has to move the exemption in the
        // same frame, and that arrives as a publish, not as a veil edge.
        bool moved = on && CaptureVeilSubject();
        if (_veilWant == on)
        {
            // 76.8: who is exempt may have changed with the fade already all the way up.
            if (moved && !_veilTicking)
            {
                ApplyTextVeil();
                _inkCacheDirty = true;
                _canvas.Invalidate();
            }
            return;
        }
        _veilWant = on;
        if (ReduceMotion?.Invoke() == true)
        {
            StopVeilTick();
            _veil = on ? 1 : 0;
            // No fade to outlive, so the subject is released here instead.
            if (!on) _veilSubject.Clear();
            ApplyTextVeil();
            _inkCacheDirty = true;
            _canvas.Invalidate();
            return;
        }
        // A hand-pumped tween on the same 190 / 130 and the same curve the menus
        // and the fullscreen strip use (Helpers/Motion). Hand-pumped rather than
        // a Storyboard for the reason FullscreenChrome sets out at length: this
        // reverses mid-flight every time a selection is dropped before the fade
        // has finished, and a Storyboard holds its end value and reverts to the
        // BASE value on Stop, so every reversal would jump.
        //
        // 16.7 item 2: "Fade back on deselect too; a one-directional fade would
        // leave the page grey until something forced a repaint." That is why the
        // tween runs on both edges and why the LAST frame of the fade-out still
        // invalidates - the final Invalidate at _veil == 0 is the repaint that
        // puts the page's own colours back.
        PumpVeil();
    }

    private void PumpVeil()
    {
        if (_veilTicking) return;
        _veilTicking = true;
        _veilLastTick = System.Diagnostics.Stopwatch.GetTimestamp();
        // The ink cache holds RENDERED pixels, so it cannot follow a fade. Mark
        // it stale once at the start and again at the end; in between,
        // cacheEligible refuses it outright rather than rebuilding it per frame.
        _inkCacheDirty = true;
        CompositionTarget.Rendering += VeilTick;
    }

    private void StopVeilTick()
    {
        if (!_veilTicking) return;
        _veilTicking = false;
        CompositionTarget.Rendering -= VeilTick;
    }

    private void VeilTick(object? sender, object e)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double ms = (now - _veilLastTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _veilLastTick = now;
        double target = _veilWant ? 1 : 0;
        _veil = Motion.Step(_veil, target, ms, _veilWant ? Motion.OpenMs : Motion.CloseMs);
        ApplyTextVeil();
        _canvas.Invalidate();
        if (_veil != target) return;
        StopVeilTick();
        // 17.13: the veil is fully lifted, so the selection it was raised for
        // stops being exempt HERE rather than back on the deselect that started
        // this fade. Holding it across the fade is the fix; releasing it on the
        // frame where nothing is veiled anyway is what keeps that honest.
        if (!_veilWant) _veilSubject.Clear();
        _inkCacheDirty = true;
        _canvas.Invalidate();       // the repaint that restores the page's colours
    }

    /// <summary>The typed-text half of the fade.
    ///
    /// <para>Text is NOT drawn by the Win2D path - every text element is a live
    /// <c>RichEditBox</c> in the XAML overlay - so the one-line intercept the
    /// strokes and shapes get is not available here. This sets the CONTROL's
    /// <c>Opacity</c>, which is a XAML property and is never serialised:
    /// <c>FlushTexts</c> stores <c>Document.GetText(FormatRtf)</c>, and the
    /// document is not touched by this at all.</para>
    ///
    /// <para><b>Why the opacity and not the colour (76.8).</b> A run carries its
    /// own colour in the RTF - Quill's own boxes do, because the default
    /// character format is written with the page's ink colour - so setting the
    /// box's <c>Foreground</c> left nearly every word as it was. The only way to
    /// move a run's colour is to write the document, and the document is what
    /// <c>FlushTexts</c> serialises: a visual nicety must never become data
    /// loss. So the box lets the page through instead, by the amount that
    /// brings its ink to <see cref="VeilGrey"/> on this page.</para></summary>
    private void ApplyTextVeil()
    {
        if (_page == null) return;
        foreach (var t in _page.Texts)
            if (_textUi.TryGetValue(t.Id, out var ui))
                try { ui.Box.Opacity = TextShare(t); } catch { }
    }

    /// <summary>How opaque one text box is drawn right now: 1, unless the page is
    /// grey behind a selection that this box is not part of. It is the share of
    /// its own ink that lands the box on the grey, between a floor that can
    /// still be read and a ceiling that still recedes.</summary>
    private double TextShare(TextElement t)
    {
        if (_page == null || !Veiling || IsSubject(t)) return 1;
        static double Lum(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
        double paper = Lum(ColorUtil.Parse(_page.Background)), ink = Lum(TextInkFor(t));
        double share = Math.Abs(ink - paper) < 1 ? 0.5 : (VeilGrey.R - paper) / (ink - paper);
        return 1 + (Math.Clamp(share, 0.35, 0.6) - 1) * Motion.FadeEase(_veil);
    }

    // =======================================================================
    // 16.2's bar and bottom row, as operations on the selection
    // =======================================================================

    private (List<PenStroke> S, List<ShapeElement> H, List<TextElement> T) SelectionParts()
    {
        var s = _selected.ToList();
        var h = _selShapes.ToList();
        var t = _selTexts.ToList();
        if (h.Count == 0 && s.Count == 0 && t.Count == 0 && _activeShape != null) h.Add(_activeShape);
        return (s, h, t);
    }

    /// <summary>The text boxes in a selection that a ROTATION may turn: the free
    /// ones. Table cells are dropped.
    ///
    /// <para><b>A cell already turns - with its table, and only with its
    /// table.</b> LayoutTableCells recomputes a cell's X/Y from the table's
    /// geometry and drives its container's transform from the TABLE's Rotation
    /// on every layout pass, so a cell turned on its own is put straight back.
    /// What was NOT put back is the cell's own <see cref="TextElement.Rotation"/>
    /// - it survives in the model, and <c>DrawTextElement</c> reads it, so a
    /// lassoed table that had been rotated came out of "copy as image" and the
    /// exporters with its cell words at twice the angle of its grid while the
    /// live canvas looked correct. Dropping cells here is what makes the stored
    /// angle and the drawn one the same number again.</para>
    ///
    /// <para>Shared by the quarter turn and the free sweep deliberately: two
    /// rotations that disagreed about what a table cell is would be exactly the
    /// kind of second path this codebase keeps saying not to add.</para></summary>
    private static List<TextElement> RotatableTexts(List<TextElement> texts)
    {
        if (texts.Count == 0) return texts;
        var free = texts.Where(t => t.TableId == null).ToList();
        return free.Count == texts.Count ? texts : free;
    }

    /// <summary>16.2's flip-horizontal / flip-vertical. Mirrors about the
    /// selection's own centre line, so the selection lands exactly where it was
    /// and only its contents turn over.</summary>
    public void FlipSelection(bool horizontal)
    {
        if (_page == null || AnyLocked) return;
        var b = SubjectBoundsWorld;
        if (b.IsEmpty) return;
        var (s, h, t) = SelectionParts();
        if (s.Count + h.Count + t.Count == 0) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        PushAction(new MirrorMixedAction(s, h, t, horizontal ? b.Left + b.Width / 2 : b.Top + b.Height / 2,
                                         horizontal), _page);
        AfterSelectionTransform(t.Count > 0);
    }

    /// <summary>16.2's bottom row: Rotate. A quarter turn clockwise about the
    /// selection's centre - four presses return it exactly, which is why the
    /// action swaps and negates coordinates rather than multiplying by a
    /// sine.</summary>
    public void RotateSelectionQuarter(bool clockwise = true)
    {
        if (_page == null || AnyLocked) return;
        var b = SubjectBoundsWorld;
        if (b.IsEmpty) return;
        var (s, h, t) = SelectionParts();
        if (s.Count + h.Count + t.Count == 0) return;
        t = RotatableTexts(t);
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        PushAction(new RotateQuarterMixedAction(s, h, t, b.Left + b.Width / 2, b.Top + b.Height / 2,
                                                clockwise), _page);
        AfterSelectionTransform(t.Count > 0);
    }

    // =======================================================================
    // 17.11 / 17.11a: the rotate tool
    // =======================================================================
    //
    // 17.11a SUPERSEDES 17.11's reading and splits this tool into two halves
    // that share one interface. Only one of them turns anything today, and the
    // whole design of this block is about making that impossible to mistake.
    //
    // THE PAGE HALF (17.11a requirement 1) IS THE INTERFACE AND NOTHING ELSE.
    // "The rotate tool rotates the PAGE, freely." No page-rotation state exists
    // anywhere in this codebase: the view transform is a scale and a translate,
    // and turning it is the roadmap's tilt item - 62 inline screen/world
    // conversions and 51 axis-aligned rectangles that stop being valid the
    // moment the canvas is not square to the screen, audited at 3-5 days plus a
    // full input regression. So PageRotationDeg is STORED, REPORTED, AND
    // APPLIED NOWHERE. It never reaches DrawRegion's transform; it never
    // reaches the top bar's tilt readout, which stays at 0 because the CANVAS
    // is still at 0; and it is not written to the page, because a rotation
    // saved into a document that cannot honour it is a lie with a long
    // half-life. The user asked to see and correct the interface first, and
    // this is that interface with nothing behind it pretending otherwise.
    //
    // THE SELECTION HALF NOW TURNS FREELY - 17.11a requirement 2, delivered.
    //
    // WHAT CHANGED, AND WHY IT COULD. The comment that used to stand here said
    // quarter turns were forced because "a TextElement is an axis-aligned box
    // with a width and a height and takes NONE" of a rotation, so a free drag
    // would turn two subject kinds out of three and leave text square.
    //
    // THAT WAS FALSE, AND THIS COMMENT IS HOW IT SPREAD. It was written in
    // 17.11a from an agent's report, copied down here as prose, and after that
    // every reader of this file met the claim restated as fact directly above
    // the code that disproves it - while the field itself, twelve hundred lines
    // away in NoteModels.cs, was never the thing anyone checked. The full
    // correction, and the reason the wrong version is kept visible rather than
    // deleted, is CONCEPTS-REF 17.11a.1.
    //
    // TextElement has carried Rotation since #20; the Win2D path draws through
    // it (DrawTextElement), the editing overlay applies it as a RenderTransform
    // about the container centre, RotateActiveText drives it, the mirror negates
    // it, the quarter turn adds to it, every clone path carries it, and the
    // box's own grip bar has had a FREE-ANGLE drag handle on it the whole time.
    // The audit for this change found the assumptions that really were left -
    // selection bounds, the click probe and the table cell, all three fixed - and
    // no subject kind that cannot take an angle. Export honours no rotation for
    // ANY kind and still does not; that is 17.11a.1's last bullet, not this
    // tool's business.
    //
    // THE QUARTER TURN SURVIVES, AS A BUTTON AND NOT AS THE SWEEP. The mode
    // bar's Rotate control and 16.2's bottom row both call
    // RotateSelectionQuarter, and they still do: "turn this a quarter" is a
    // different thing to want than "turn this to here", not a degraded version
    // of it, and it is the one turn a hand cannot make exactly. What is gone is
    // the quarter DETENT INSIDE THE DRAG - 17.11a says the user asked for free
    // and that "any snap must be opt-in", so the sweep now commits the angle the
    // hand actually described. RotateSnap, already the tool's opt-in for the
    // page half, is that opt-in here too and steps the same 15 degrees.
    //
    // HOW ONE TOOL CARRIES BOTH WITHOUT A MODE SWITCH: BY WHERE THE PRESS LANDS.
    // The page half owns exactly two objects and they are the two the overlay
    // draws - the donut handle and the pivot crosshair. A press on either is a
    // page gesture; a press anywhere else is the selection sweep this tool has
    // always been. Nothing is hidden behind a toggle, so there is no state in
    // which the user cannot tell which rotation they are about to get: the two
    // things that move the page angle are the two things that are drawn.
    private bool _rotating;
    // How far the live sweep has turned the selection, in degrees. The model is
    // moved AS THE HAND MOVES so the user rotates the drawing rather than a
    // preview of it; this is what the single action pushed on release is for,
    // and what that action is handed back to un-apply before it captures the
    // before-state it will need for undo.
    private double _rotateTurnedDeg;
    private Vector2 _rotateCentre;
    private double _rotateFromDeg;      // pointer bearing when the sweep began
    // The subject, captured ONCE at press. Re-reading the selection mid-drag
    // would be re-reading a selection whose bounds this very drag is changing.
    private List<PenStroke> _rotateInk = new();
    private List<ShapeElement> _rotateShapes = new();
    private List<RotateFreeMixedAction.SizedText> _rotateTexts = new();

    // ---- the page half: state, and the only thing that reads it is a draw --

    /// <summary>17.11a's page rotation, in degrees clockwise from the page's own
    /// horizontal, wrapped into (-180, 180].
    ///
    /// <para><b>NOTHING APPLIES THIS.</b> It is the value the tool's handle
    /// drives and the value the tool's menu reports, and it reaches neither the
    /// view transform nor the saved page. Search this file for the property: the
    /// only readers are the overlay draw and the report. That is deliberate and
    /// it is the whole shape of this change - see the block header.</para></summary>
    public double PageRotationDeg { get; private set; }

    /// <summary>Raised on every change, so the tool's menu can report the number
    /// without polling. Carries the new value rather than making the listener
    /// read it back, which is how a listener ends up one frame stale.</summary>
    public event Action<double>? PageRotationChanged;

    /// <summary>17.11a: <i>"whether rotation snaps at all. The user said free, so
    /// any snap must be opt-in, and 0 should not be sticky unless asked for."</i>
    ///
    /// <para>So this is OFF by default and there is no other detent in the
    /// gesture - not a soft one near 0, not a magnet at the quarters. With it
    /// off, <see cref="SetPageRotation"/> stores whatever bearing the hand gave
    /// it. With it on, every step is a multiple of
    /// <see cref="RotateSnapStepDeg"/> INCLUDING 0, because a snap that skipped
    /// its own zero would be a stranger rule than either choice.</para></summary>
    public bool RotateSnap { get; set; }

    /// <summary>The opt-in snap's step. 15 rather than 45 or 90: the tool is a
    /// free rotation and the snap is an aid inside it, so the step has to be
    /// fine enough that turning it on does not become a different tool.</summary>
    public const double RotateSnapStepDeg = 15;

    // Where the pivot is, and whether the user has put it anywhere. UNPLACED is
    // not "at the origin" - it is "the middle of what you are looking at", which
    // is why the getter derives it rather than storing it. The moment the user
    // drags it, it becomes a point on the PAGE and stops following the view:
    // the tool turns the page about a place on the page, so the pivot is world
    // space as soon as it means anything.
    private Vector2 _rotatePivot;
    private bool _rotatePivotPlaced;

    // 0 until a drag sets it; the getter derives the default from the viewport
    // so a small window does not get a handle off the edge of itself.
    private float _rotateRadiusPx;

    private enum RotateGrab { None, Handle, Pivot }
    private RotateGrab _rotateGrab;

    // Every number the interface is drawn and hit-tested with, in SCREEN PIXELS.
    // Multiplied by 1/ViewZoom at the point of use, so the assembly is the same
    // physical size at 0.1x and at 16x. It is chrome, not content: a handle that
    // shrank with the page would be unusable at exactly the zoom levels where
    // turning the page is most wanted.
    private const float RotateLineWidthPx = 1.6f;
    private const float RotateCrossGapPx = 7f;
    private const float RotateCrossTickPx = 7.5f;
    private const float RotateCrossWidthPx = 2.4f;
    private const float RotateArcWidthPx = 3.2f;
    private const float RotateArcHalfSpanDeg = 17f;
    private const float RotateHandleRingPx = 8.5f;
    private const float RotateHandleRingWidthPx = 3.2f;
    private const float RotateGlowTightPx = 4.5f;
    private const float RotateGlowWidePx = 11f;
    private const byte RotateGlowTightAlpha = 165;
    private const byte RotateGlowWideAlpha = 95;
    private const float RotateHandleReachPx = 20f;
    private const float RotatePivotReachPx = 18f;
    private const float RotateRadiusMinPx = 48f;

    /// <summary>17.11a's colour, given directly by the user: <c>#BF3D38</c>. It
    /// is NOT the app accent and must not follow it - every other overlay on
    /// this canvas is drawn in the accent, and this one being fixed is what
    /// keeps it recognisable as the rotate interface on any theme.</summary>
    private static readonly Color RotateInk = Color.FromArgb(255, 0xBF, 0x3D, 0x38);

    /// <summary>The donut's filled centre. 17.11a says "a filled dark centre
    /// inside a red ring", and dark is taken literally rather than as the page's
    /// ground: on the dark page of the capture it reads as a hole through the
    /// arc, and on a light page it reads as a dark plug. Either way it is a
    /// donut and not a dot, which is the distinction the capture makes.</summary>
    private static readonly Color RotateHandleCore = Color.FromArgb(255, 20, 20, 19);

    /// <summary>Where the pivot is, in world units.
    ///
    /// <para><b>Answering 17.11a's first question: the pivot is PLACED, and it
    /// starts under the middle of the view.</b> Not the selection's centre - the
    /// tool turns the PAGE, and a page pivot that jumped every time the
    /// selection changed would be a pivot nobody could aim. Not a fixed viewport
    /// centre either, because the capture shows it left of centre. Unplaced it
    /// tracks the middle of the viewport, so choosing the tool always shows a
    /// usable interface rather than nothing; dragging the crosshair pins it to a
    /// point on the page, and from then on it pans and zooms with the
    /// drawing.</para></summary>
    public Vector2 RotatePivotWorld =>
        _rotatePivotPlaced
            ? _rotatePivot
            : ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));

    /// <summary>Pivot to arc, in screen pixels - which is to say the drag radius,
    /// and therefore the gesture's angular sensitivity.
    ///
    /// <para><b>Answering 17.11a's second question: THE HAND SETS IT,
    /// CONTINUOUSLY.</b> A handle drag takes its bearing AND its distance from
    /// the pointer, so pulling further out mid-drag makes the rest of that same
    /// drag finer - one degree costs more travel at a longer radius - and the
    /// arc redraws at the radius actually in force, so the sensitivity the user
    /// has is the sensitivity they can see. It persists after the drag, so the
    /// next one starts with the reach they chose. Floored at
    /// <see cref="RotateRadiusMinPx"/>: at a radius near zero a pixel of hand
    /// movement is most of a turn, and no amount of care makes that
    /// usable.</para></summary>
    private float RotateRadiusPx
    {
        get
        {
            if (_rotateRadiusPx > 0) return _rotateRadiusPx;
            double shortSide = Math.Min(ActualWidth, ActualHeight);
            if (shortSide <= 0) shortSide = 640;   // before the first layout pass
            return (float)Math.Max(RotateRadiusMinPx, shortSide * 0.28);
        }
    }

    /// <summary>The donut's centre, in world units: the point on the line, at the
    /// drag radius, in the direction of the current angle. The arc crosses the
    /// line here, which is what makes "where the arc meets the line" a place
    /// rather than a description.</summary>
    private Vector2 RotateHandleWorld()
    {
        double r = PageRotationDeg * Math.PI / 180.0;
        return RotatePivotWorld +
               new Vector2((float)Math.Cos(r), (float)Math.Sin(r)) * (RotateRadiusPx / ViewZoom);
    }

    /// <summary>Store the angle and report it. The ONE place
    /// <see cref="PageRotationDeg"/> is assigned, so the snap cannot be applied
    /// on one route and skipped on another.</summary>
    private void SetPageRotation(double deg)
    {
        if (RotateSnap) deg = Math.Round(deg / RotateSnapStepDeg) * RotateSnapStepDeg;
        deg = WrapDegrees(deg);
        if (Math.Abs(deg - PageRotationDeg) < 1e-6) return;
        PageRotationDeg = deg;
        try { PageRotationChanged?.Invoke(deg); } catch { }
    }

    /// <summary>Into (-180, 180], so a sweep across the -x axis reads as a small
    /// step rather than a 350 degree jump back the other way.</summary>
    private static double WrapDegrees(double deg)
    {
        while (deg > 180) deg -= 360;
        while (deg <= -180) deg += 360;
        return deg;
    }

    /// <summary>Un-place the pivot, putting it back under the middle of the view.
    /// Published for the tool's own bottom menu; there is no second way to move
    /// it, because the crosshair drag is the first.</summary>
    public void ResetRotatePivot()
    {
        _rotatePivotPlaced = false;
        _canvas.Invalidate();
    }

    /// <summary>Put the angle back to 0 - which, since nothing is applied, is
    /// only ever putting the HANDLE back on the horizontal.</summary>
    public void ResetPageRotation()
    {
        SetPageRotation(0);
        _canvas.Invalidate();
    }

    private void BeginRotateGesture(Vector2 pos)
    {
        // The two drawn objects first, and in this order: the handle sits on the
        // line at the drag radius and the pivot sits at its foot, so at the
        // minimum radius their reaches nearly touch and the one the user is
        // more likely to be aiming at has to win.
        _rotateGrab = RotateGrab.None;
        if (Vector2.Distance(pos, RotateHandleWorld()) * ViewZoom <= RotateHandleReachPx)
        {
            _rotateGrab = RotateGrab.Handle;
            _rotating = false;
            return;
        }
        if (Vector2.Distance(pos, RotatePivotWorld) * ViewZoom <= RotatePivotReachPx)
        {
            _rotateGrab = RotateGrab.Pivot;
            // Freeze where it is NOW before the drag moves it: an unplaced pivot
            // is derived from the view, and reading it again mid-drag after
            // marking it placed would read the field it has not been given yet.
            _rotatePivot = RotatePivotWorld;
            _rotatePivotPlaced = true;
            _rotating = false;
            return;
        }

        // A press anywhere else is the selection sweep - free-angle since 17.11a
        // requirement 2, and about the selection's own centre.
        var b = SubjectBoundsWorld;
        if (b.IsEmpty) { _rotating = false; return; }
        if (AnyLocked) { _rotating = false; return; }   // 16.2's padlock, as every other transform honours it
        var (s, h, t) = SelectionParts();
        if (s.Count + h.Count + t.Count == 0) { _rotating = false; return; }
        t = RotatableTexts(t);
        // The typed text has to be in the model before it is turned, or a box
        // still holding unflushed keystrokes rotates and then reverts them.
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) { _rotating = false; return; }
        _rotateInk = s;
        _rotateShapes = h;
        // Measure every box ONCE, here. A text box's height is its wrapped
        // content's, and the drag rebuilds the text layer on every frame - so a
        // size read per frame would be read back off a container that this same
        // gesture had just re-laid-out, and the box would creep.
        _rotateTexts = t.Select(x =>
        {
            var (w, hh) = TextBoxSizeWorld(x);
            return new RotateFreeMixedAction.SizedText(x, w, hh);
        }).ToList();
        _rotating = true;
        _rotateTurnedDeg = 0;
        _rotateCentre = new Vector2((float)(b.Left + b.Width / 2), (float)(b.Top + b.Height / 2));
        _rotateFromDeg = Bearing(pos, _rotateCentre);
    }

    /// <summary>Turns the captured subject by a DELTA, in place and without
    /// touching the undo stack. The sweep's live feedback and the un-apply that
    /// precedes the commit are the same operation in opposite directions, so
    /// they are the same code.</summary>
    private void SpinRotateSubject(double deltaDeg)
    {
        if (_page == null || Math.Abs(deltaDeg) < 1e-9) return;
        new RotateFreeMixedAction(_rotateInk, _rotateShapes, _rotateTexts,
                                  _rotateCentre.X, _rotateCentre.Y, deltaDeg).Do(_page);
        _inkCacheDirty = true;
        _gridDirty = true;
    }

    /// <summary>Degrees clockwise from the +x axis, in the canvas's y-down
    /// frame, so a growing angle is a clockwise sweep on screen.</summary>
    private static double Bearing(Vector2 p, Vector2 centre) =>
        Math.Atan2(p.Y - centre.Y, p.X - centre.X) * 180.0 / Math.PI;

    /// <summary>The handle drag: 17.11a's free page rotation, and the only
    /// gesture in this file that moves <see cref="PageRotationDeg"/>.</summary>
    private void RotateHandleDragTo(Vector2 pos)
    {
        var pivot = RotatePivotWorld;
        float distPx = Vector2.Distance(pos, pivot) * ViewZoom;
        // A pointer sitting on the pivot has no bearing to read. The angle is
        // left where it was rather than taking whatever atan2 returns for a
        // vector that is almost entirely rounding error.
        if (distPx < 1f) return;
        _rotateRadiusPx = Math.Max(RotateRadiusMinPx, distPx);
        SetPageRotation(Bearing(pos, pivot));
    }

    private void RotateDragTo(Vector2 pos)
    {
        switch (_rotateGrab)
        {
            case RotateGrab.Handle: RotateHandleDragTo(pos); return;
            // The pivot follows the pointer exactly. No offset from where it was
            // grabbed: the crosshair is a point, and a point picked up 6 pixels
            // off centre that then trails the finger by 6 pixels is a point that
            // cannot be put anywhere precisely.
            case RotateGrab.Pivot: _rotatePivot = pos; return;
        }
        if (!_rotating) return;
        // Wrapped into (-180, 180] so a sweep across the -x axis reads as a small
        // step rather than a 350 degree jump back the other way. The bearing is
        // re-based every frame, so a sweep can pass any number of full turns and
        // the total accumulates instead of wrapping.
        double d = WrapDegrees(Bearing(pos, _rotateCentre) - _rotateFromDeg);
        if (Math.Abs(d) < 1e-6) return;
        _rotateFromDeg = WrapDegrees(_rotateFromDeg + d);
        // 17.11a: "the user said free, so any snap must be opt-in". Off, the
        // subject sits at whatever angle the hand described. On, it is the same
        // opt-in and the same 15 degree step the page half uses - the snap is a
        // property of the TOOL, so turning it on cannot mean two different
        // things depending on which half of the tool is being dragged.
        double target = _rotateTurnedDeg + d;
        if (RotateSnap) target = Math.Round(target / RotateSnapStepDeg) * RotateSnapStepDeg;
        SpinRotateSubject(target - _rotateTurnedDeg);
        _rotateTurnedDeg = target;
        RecomputeSelectionBoundsFrozen();
    }

    /// <summary>Re-measures the selection marquee mid-sweep WITHOUT moving the
    /// centre the sweep is turning about.
    ///
    /// <para>The bounds of a turning selection change on every frame, so
    /// recomputing the centre from them would walk the pivot away under the
    /// user's hand - the drawing would drift across the page while the hand went
    /// in a circle. <see cref="_rotateCentre"/> is therefore fixed at press and
    /// only the drawn marquee follows.</para></summary>
    private void RecomputeSelectionBoundsFrozen()
    {
        RecomputeSelectionBoundsCore();
        SubjectMoved?.Invoke();
    }

    /// <summary>16.2's padlock. Locking any part of a mixed selection locks all
    /// of it; unlocking restores what each element had, so a stroke that was
    /// already locked before it was lassoed with others stays locked.</summary>
    public void ToggleSelectionLock()
    {
        if (_page == null) return;
        var (s, h, t) = SelectionParts();
        (s, h, t) = TableOps.ResolveLockTargets(_page, s, h, t);
        if (s.Count + h.Count + t.Count == 0) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        PushAction(new LockMixedAction(s, h, t, !AnyLocked), _page);
        PublishSelection();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    private void AfterSelectionTransform(bool touchedText)
    {
        _inkCacheDirty = true;
        RecomputeSelectionBounds();
        if (touchedText) RebuildTextLayer();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    // =======================================================================
    // Copy / paste (canvas objects)
    // =======================================================================
    public bool HasCanvasSelection => HasMultiSelection || _activeShape != null;
    public static bool HasCanvasClipboard =>
        _clipStrokes is { Count: > 0 } || _clipShapes is { Count: > 0 } || _clipTexts is { Count: > 0 };

    /// <summary>§59.19 (older bug): a token made fresh each time the canvas
    /// clipboard is filled. <c>MainWindow</c> puts it beside the PNG it gives
    /// the system clipboard (<see cref="Services.CanvasCopyMark"/>), so a paste
    /// can tell Quill's own CURRENT copy from any other picture. Null until
    /// the first copy.</summary>
    public static string? CanvasClipboardToken { get; private set; }

    private static PenStroke CloneStroke(PenStroke s) => CanvasSubject.CloneStroke(s);

    // The whole element but its Id, table geometry and styling included, so a
    // pasted table keeps its grid rather than collapsing to an empty 0x0 one -
    // and, since the copy goes through the model's own clone, so do the pen, the
    // opacity, the padlock, the LAYER, the equation source and the axis labels
    // that this list used to leave behind.
    private static ShapeElement CloneShape(ShapeElement s) => CanvasSubject.CloneShape(s);

    /// <summary>The clipboard's text copy, DETACHED from its table.
    ///
    /// <para>Everything the box is made of comes along - the words, the width, the
    /// angle, the padlock, the layer, its own fill and border. The one thing that
    /// does not is its cell membership, and that is a decision rather than an
    /// omission: the shape copy beside it is a NEW table with a NEW id, nothing
    /// re-links cells to it, and a bubble that went on naming the table it was
    /// copied FROM would be dragged back into that table's grid by its next
    /// reflow - out of the paste, on top of the cell it came from. Pasting a cell
    /// as a free box is the honest outcome of what the clipboard can carry.</para>
    ///
    /// <para>A copy that keeps its cell identity needs the table copied WITH it and
    /// re-linked, which is <see cref="ElementClone.Duplicate"/>'s job.</para></summary>
    private static TextElement CloneText(TextElement t) => CanvasSubject.CloneText(t);

    /// <summary>Copies the current multi-selection (strokes, shapes, text) or active shape.
    ///
    /// <para>ROUND 11 (59.72): WHAT it copies is decided once, by <see cref="CanvasSubject.Of"/> - the
    /// multi-selection when anything is multi-selected (the active shape is then not part of the copy),
    /// the single active shape otherwise. The subject is kept (<c>_lastCopied</c>) so a cut deletes
    /// exactly it (<see cref="CaptureCutTarget"/>).</para></summary>
    public bool CopySelection()
    {
        CommitActiveSelection();
        _lastCopied = CanvasSubject.None;   // a copy that does not happen leaves no subject for a cut
        // save-flush: a copy that cannot flush its live text boxes copies nothing (the clones would carry a
        // broken box's stale stored text) and says so (false); nothing selected is false as well
        if (!HasMultiSelection && _activeShape == null) return false;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        _lastCopied = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape);
        var held = _lastCopied.Copy(_page?.Texts);   // a whole table is copied with its cells (TODO 8.47)
        if (held == null) return false;
        LayerPaste.StackAsDrawn(_page, held.Strokes, s => s.LayerKey);   // 74.5
        LayerPaste.StackAsDrawn(_page, held.Shapes, s => s.LayerKey);
        LayerPaste.StackAsDrawn(_page, held.Texts, t => t.LayerKey);
        _clipStrokes = held.Strokes;
        _clipShapes = held.Shapes;
        _clipTexts = held.Texts;
        CanvasClipboardToken = Services.CanvasCopyMark.NewToken();
        return true;
    }

    private readonly struct OwnColours : IDisposable
    {
        private readonly InkSurface _s;
        public OwnColours(InkSurface s) { _s = s; s._ownColours = true; }
        public void Dispose() => _s._ownColours = false;
    }

    /// <summary>Renders the current selection into an image buffer so it can be pasted elsewhere as an image.</summary>
    public async Task<(byte[] Pixels, int Width, int Height)?> CaptureSelectionAsync()
    {
        // round 11 (59.72): the same subject as the copy and the cut (CanvasSubject.Of): with a table
        // active AND its row selected the picture is the row, as the copy is, not the whole table
        var subject = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape);
        if (subject.IsEmpty) return null;

        Windows.Foundation.Rect bounds = _selBounds;
        if (subject.Active != null)
        {
            bounds = ShapeBounds(subject.Active);
        }

        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return null;

        double pad = 10;
        bounds.X -= pad; bounds.Y -= pad; bounds.Width += pad * 2; bounds.Height += pad * 2;

        int width = (int)Math.Ceiling(bounds.Width);
        int height = (int)Math.Ceiling(bounds.Height);

        if (width <= 0 || height <= 0 || width > 4000 || height > 4000) return null;

        var device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
        using var rt = new Microsoft.Graphics.Canvas.CanvasRenderTarget(device, width, height, 96);
        using (new OwnColours(this))   // 16.7: the page's fade is the editor's, never the copy's
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            ds.Transform = System.Numerics.Matrix3x2.CreateTranslation((float)-bounds.X, (float)-bounds.Y);

            if (subject.Active != null)
            {
                DrawShape(ds, subject.Active);
                // A single-selected table draws only its grid above; its cell text
                // lives in separate TextElements Win2D never sees, so rasterise those
                // too or "copy as image" silently drops every cell's words.
                if (subject.Active.Kind == ShapeKind.Table && _page != null)
                    foreach (var t in _page.Texts)
                        if (t.TableId == subject.Active.Id) DrawTextElement(ds, t);
            }
            else
            {
                // §58.4: shapes and strokes in the canvas's order - per layer,
                // bottom first - so a copied image stacks the way the page does.
                // One layer: all shapes, then all strokes, as before.
                var plan = _page != null ? CurrentDrawPlan(_page) : null;
                bool multi = plan is { LayerCount: > 1 };
                if (!multi)
                {
                    foreach (var sh in _selShapes) DrawShape(ds, sh);
                    foreach (var s in _selected) DrawStroke(ds, rt, s, System.Numerics.Vector2.Zero, null);
                }
                else
                    foreach (var step in plan!.Steps)
                    {
                        if (step.Kind == DrawStepKind.Shapes)
                        {
                            foreach (var sh in _selShapes)
                                if (plan.BucketOf(sh.LayerKey) == step.Bucket) DrawShape(ds, sh);
                        }
                        else if (step.Kind == DrawStepKind.Strokes)
                        {
                            foreach (var s in _selected)
                                if (plan.BucketOf(s.LayerKey) == step.Bucket)
                                    DrawStroke(ds, rt, s, System.Numerics.Vector2.Zero, null);
                        }
                    }
                // Text boxes and table cells are XAML RichEditBox overlays the
                // drawing session can't reach; draw them last (on top of shapes)
                // so a copied selection keeps its text. _selTexts already holds
                // both free boxes and any lassoed table cells.
                foreach (var t in _selTexts) DrawTextElement(ds, t);
            }
        }
        var pixels = rt.GetPixelBytes();
        return (pixels, width, height);
    }

    /// <summary>Rasterises a text element (free text box or table cell) into the
    /// drawing session so "copy as image" captures its words. The live text is a
    /// XAML RichEditBox overlay Win2D can't render, so this draws the plain text
    /// pulled from the RTF — mirroring the vector PDF exporter's RtfToPlainText
    /// path — honouring position, wrap width, font size and rotation.</summary>
    private void DrawTextElement(CanvasDrawingSession ds, TextElement t)
    {
        var plain = RtfToPlainText(t.Rtf, out float size, out string font);
        if (string.IsNullOrWhiteSpace(plain)) return;

        // 25.4: the box's OWN colour when it has one, and the page's ink
        // convention when it does not - one expression, shared with the editor,
        // the veil and both exporters. It is still the colour every uncoloured
        // run is drawn in; 43.3 adds the coloured ones on top of it.
        var ink = TextInkFor(t);

        using var format = new CanvasTextFormat
        {
            FontFamily = font,
            FontSize = size,
            FontWeight = TableOps.IsHeaderCell(_page, t)
                ? Microsoft.UI.Text.FontWeights.Bold
                : Microsoft.UI.Text.FontWeights.Normal,
            WordWrapping = CanvasWordWrapping.Wrap
        };
        using var layout = new CanvasTextLayout(ds, plain, format, (float)Math.Max(60, t.Width), 0f);

        Matrix3x2 prevT = ds.Transform;
        bool rot = Math.Abs(t.Rotation) > 0.01;
        if (rot)
        {
            // The overlay rotates about its container centre (RenderTransformOrigin
            // 0.5,0.5); mirror that so rotated text lands where the user sees it.
            // One helper for the centre, shared with the selection bounds, the
            // click probe and the free sweep - four sites that have to agree on
            // where a box's middle is or the drawn text and the marquee around it
            // turn about different points.
            //
            // Composed onto prevT, never assigned over it: CanvasVirtualControl
            // hands this session a transform that has already placed the tile.
            var center = TextCentreWorld(t);
            ds.Transform = Matrix3x2.CreateRotation((float)(t.Rotation * Math.PI / 180.0), center) * prevT;
        }

        // +4 inset and +16 below the fixed 16px grip bar match where the RichEditBox
        // renders its text inside the container (same offsets as the PDF exporter).
        // 43.3: THE RASTER'S PER-RUN COLOUR. The layout is drawn with the box's
        // ink as its default and each chosen run is painted over that range.
        // MapColourSpans matches the runs INTO the plain text actually being
        // laid out rather than trusting the two walkers to agree about
        // whitespace, and answers null if any run cannot be placed - in which
        // case nothing below runs and the box is drawn exactly as it was.
        //
        // The veil is applied to each run's colour by the same Veil() the
        // default goes through, so a coloured run fades with its box instead of
        // standing out of a faded one.
        try
        {
            var runLines = TableOps.ParseCellRuns(_page, t, size, font);
            var spans = RtfRunParser.MapColourSpans(plain, runLines);
            if (spans != null)
                foreach (var (start, len, hex) in spans)
                    layout.SetColor(start, len, Veil(ColorUtil.Parse(hex), IsSubject(t)));
        }
        catch { /* an unplaceable run must not sink the capture */ }

        // +4 inset and +16 below the fixed 16px grip bar match where the
        // RichEditBox renders its text inside the container.
        // 16.7's third intercept, for the Win2D text path (table cells, capture).
        ds.DrawTextLayout(layout, (float)t.X + 4, (float)t.Y + 16, Veil(ink, IsSubject(t)));

        if (rot) ds.Transform = prevT;
    }

    public void CommitActiveSelection()
    {
        if (_lasso is { Count: > 2 })
        {
            SelectWithLasso(_lasso);
            _lasso = null;
            _canvas.Invalidate();
        }
    }

    /// <summary>Pastes the canvas clipboard so its top-left lands at <paramref name="world"/>.</summary>
    public bool PasteCanvasAt(Vector2 world)
    {
        if (_page == null) return false;
        bool any = _clipStrokes is { Count: > 0 } || _clipShapes is { Count: > 0 } || _clipTexts is { Count: > 0 };
        if (!any) return false;

        // §58.11 R1 for PASTE, and 74.5: everything pasted lands on the ACTIVE
        // layer. If that layer draws nothing, paste creates nothing (the pasted
        // elements would be invisible, and selected - which R2 forbids) and
        // says which layer, with the one-tap Show.
        int target = ActiveLayerKey;
        var refused = LayerGate.RefusesContentOn(_page, new[] { target });
        if (refused.Count > 0)
        {
            CreationRefused?.Invoke(_page, LayerGate.RefusalMessage(_page, refused, paste: true),
                                    refused.Select(l => l.Key).ToArray());
            return false;
        }

        double minX = double.MaxValue, minY = double.MaxValue;
        if (_clipStrokes != null)
            foreach (var s in _clipStrokes)
                foreach (var p in s.Points) { if (p.X < minX) minX = p.X; if (p.Y < minY) minY = p.Y; }
        if (_clipShapes != null)
            foreach (var s in _clipShapes) { minX = Math.Min(minX, Math.Min(s.X, s.X + s.W)); minY = Math.Min(minY, Math.Min(s.Y, s.Y + s.H)); }
        if (_clipTexts != null)
            foreach (var t in _clipTexts) { minX = Math.Min(minX, t.X); minY = Math.Min(minY, t.Y); }
        if (minX == double.MaxValue) { minX = world.X; minY = world.Y; }
        double dx = world.X - minX, dy = world.Y - minY;

        var ns = (_clipStrokes ?? new()).Select(s =>
        {
            var c = CloneStroke(s);
            foreach (var p in c.Points) { p.X += (float)dx; p.Y += (float)dy; }
            return c;
        }).ToList();
        // TODO 8.47: a pasted table comes back WITH its cells, re-linked to the pasted table (CanvasSubject.ClonePaste)
        var (nsh, nt) = CanvasSubject.ClonePaste(_clipShapes, _clipTexts, dx, dy);
        LayerPaste.LandOn(target, ns, nsh, nt);

        PushAction(new AddMixedAction(ns, nsh, nt), _page);
        foreach (var sh in nsh) if (sh.Kind == ShapeKind.Table) TableOps.SyncTableCellsToGrid(_page, sh);

        _selected.Clear(); _selectedSet.Clear();
        _selShapes.Clear(); _selShapeSet.Clear();
        _selTexts.Clear();
        foreach (var s in ns) { _selected.Add(s); _selectedSet.Add(s); }
        foreach (var s in nsh) { _selShapes.Add(s); _selShapeSet.Add(s); }
        foreach (var t in nt) _selTexts.Add(t);
        _activeShape = null;
        RebuildTextLayer();
        RecomputeSelectionBounds();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }

    /// <summary>Pastes the canvas clipboard near the centre of the visible page
    /// (used by the Ctrl+V keyboard shortcut, which has no click point).</summary>
    public bool PasteCanvasAtViewCenter()
    {
        var c = ToWorld(new Vector2((float)ActualWidth / 2 - 40, (float)ActualHeight / 2 - 40));
        return PasteCanvasAt(c);
    }

    /// <summary>Inserts an image with its top-left at the given world point.
    /// False when §58.11 R1 refused it (the active layer draws nothing).</summary>
    public bool InsertImageAt(string path, double pixelW, double pixelH, Vector2 topLeftWorld)
    {
        if (_page == null) return false;
        if (!CanCreateOnActiveLayer()) return false;   // §58.11 R1
        CancelPendingText();
        double scale = Math.Min(1.0, 520.0 / Math.Max(1, Math.Max(pixelW, pixelH)));
        double w = Math.Max(48, pixelW * scale), h = Math.Max(48, pixelH * scale);
        var s = new ShapeElement
        {
            Kind = ShapeKind.Image, ImagePath = path,
            X = topLeftWorld.X, Y = topLeftWorld.Y, W = w, H = h, Size = 0,
            LayerKey = ActiveLayerKey,   // 18.9 seam 5
        };
        PushAction(new AddShapeAction(s), _page);
        _activeShape = s;
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }

    // =======================================================================
    // Static ink cache (phase 3 #43): on pages with thousands of strokes the
    // settled ink is rendered once into an offscreen bitmap covering ~3x the
    // viewport, then blitted each frame. Rebuilt when content changes, zoom
    // drifts, or the view pans outside the cached area.
    // =======================================================================
    /// <summary>
    /// CONCEPTS-REF 14.5. Captures this page's REFERENCE FRAME - the viewport as
    /// it stands on the page's FIRST FRAME - if it has not got one yet.
    ///
    /// <para>Called from the paint handler because "the first frame" is exactly
    /// what that is, and because it is the first moment the surface is certain to
    /// have been laid out: <c>LoadPage</c> can run before the control has a size
    /// (app start, or a page switch made while the window is being restored), and
    /// a frame captured at zero size would be worse than none.</para>
    ///
    /// <para>Runs once per page and then costs a null test per paint. It writes
    /// to the page, so it raises <see cref="RefFrameCaptured"/> and the host
    /// schedules a save - a frame that is not persisted would be derived again
    /// from a different view next time the page is opened, which is the drifting
    /// grid 14.5 asks to be designed out.</para>
    /// </summary>
    public bool EnsureRefFrame()
    {
        if (_page == null || _page.RefFrame is { IsUsable: true }) return false;
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return false;
        float z = MathF.Max(0.01f, ViewZoom);
        _page.RefFrame = new ViewFrame(-ViewOffset.X / z, -ViewOffset.Y / z, w / z, h / z);
        RefFrameCaptured?.Invoke();
        return true;
    }

    /// <summary>§27: consecutive <see cref="OnRegionsInvalidated"/> passes in
    /// which at least one region threw. Zeroed by the first clean pass.</summary>
    private int _renderFailStreak;

    /// <summary>§27: how many times a failing canvas may answer itself with a
    /// full invalidate before it stops trying.
    ///
    /// <para>The self-heal is worth having - a dropped region is BLANK content
    /// and a repaint usually fixes a transient - but it is a repaint scheduled
    /// BY the failure, so a persistent fault makes it a feedback loop. It has
    /// already run in the field: <c>crash.log</c> holds 472 of these across five
    /// bursts in 29 seconds, ~120 to a burst, which is one burst per pass with
    /// every region failing and every region enqueuing its own full
    /// invalidate.</para>
    ///
    /// <para>Eight is enough for a transient and short enough that a real fault
    /// stops costing frames. Backing off does NOT stop the logging - a dropped
    /// region that goes quiet is strictly worse than one that shouts - and any
    /// later clean pass rearms it, as does any pan, zoom, resize or edit, since
    /// those invalidate on their own account.</para></summary>
    private const int RenderHealAttempts = 8;

    /// <summary>§27: what actually failed, in the terms the failure carries it.
    ///
    /// <para><c>Message</c> alone produced 472 EMPTY log lines. A Win2D device
    /// loss is the obvious suspect for a whole viewport of regions failing at
    /// once, and it arrives as a <c>COMException</c> whose detail is the
    /// HRESULT - <c>0x887A0005 DXGI_ERROR_DEVICE_REMOVED</c>,
    /// <c>0x887A0006 _HUNG</c>, <c>0x887A0007 _RESET</c> - with the message
    /// empty or a generic localisation. So the type and the HRESULT are logged
    /// whatever the exception is, and Win2D is asked directly whether that
    /// HRESULT is a device loss.</para>
    ///
    /// <para>It only REPORTS the device-loss verdict; it does not act on it.
    /// Recovery is already wired, at the <c>CreateResources</c> handler in the
    /// constructor, which is where Win2D delivers a replacement device.</para></summary>
    private string DescribeRenderFailure(Exception ex)
    {
        string message = string.IsNullOrWhiteSpace(ex.Message) ? "(no message)" : ex.Message.Trim();
        string lost = "";
        try
        {
            if (_canvas.Device is { } dev && dev.IsDeviceLost(ex.HResult)) lost = " DEVICE-LOST";
        }
        catch { }
        return $"{ex.GetType().Name} hresult=0x{ex.HResult:X8}{lost}: {message}";
    }

    /// <summary>§58.10 check 1: which draw pass this is. Bumped once per
    /// <see cref="OnRegionsInvalidated"/>, and the ONLY key
    /// <see cref="DrawPlan.InkCacheStep(NotePage, long)"/> memoises on, so every
    /// region of one pass shares one walk of the page and the next pass - after
    /// any edit - walks afresh. DrawRegion has no other caller.</summary>
    private long _drawPass;

    private void OnRegionsInvalidated(CanvasVirtualControl sender, CanvasRegionsInvalidatedEventArgs args)
    {
        _drawPass++;
        EnsureRefFrame();
        float blur = CurrentBlurRadius();
        // §27: counted per PASS, not per region. Every region used to log its own
        // line and enqueue its own full-canvas invalidate, so one bad frame wrote
        // ~120 identical lines and asked for ~120 identical repaints. One line and
        // one repaint say the same thing.
        int failed = 0, total = 0;
        Exception? first = null;
        _inCanvasDraw = !ExportChromeless;
        if (_inCanvasDraw)
        {
            _strokeCache.DisplayScale = _wetStamp.DisplayScale = _canvas.Dpi / 96f;
            _strokeCache.BeginFrame(
                IsViewMoving ? StrokeBitmapCache.PanBakeBudgetMs : StrokeBitmapCache.DefaultBakeBudgetMs,
                IsViewMoving ? StrokeBitmapCache.PanMaxBakesPerFrame : StrokeBitmapCache.DefaultMaxBakesPerFrame);
        }
        _tileStep = PrepareTiles();
        _strokeCache.NoPreview = _tileStep >= 0;
        try
        {
            foreach (var region in args.InvalidatedRegions)
            {
                total++;
                try
                {
                    using var ds = sender.CreateDrawingSession(region);
                    if (blur > 0f) DrawRegionBlurred(sender, ds, region, blur);
                    else DrawRegion(ds, region);
                }
                catch (Exception ex)
                {
                    // A silently dropped region shows BLANK content — the "invisible
                    // ink" failure class (#inkfix3). Nothing here swallows it.
                    failed++;
                    first ??= ex;
                }
            }
        }
        finally
        {
            _inCanvasDraw = false;
        }
        if (_strokeCache.HasPendingBakes || (_tileStep >= 0 && (_tiles.HasPending || (_liveTiled && _liveTiles.HasPending))))
            _animRepaint = true;
        else if (_tileStep >= 0 && _tiles.HasRingWork)
            QueueTileWork();

        // §27.1: every session opened above is closed by here, so the
        // surface can safely be told it wants another frame. Routed through
        // the dispatcher for the same reason the self-heal below is: a
        // repaint requested from INSIDE the handler re-enters it.
        if (_animRepaint)
        {
            _animRepaint = false;
            try { DispatcherQueue.TryEnqueue(() => _canvas.Invalidate()); } catch { }
        }

        if (failed == 0) { _renderFailStreak = 0; return; }

        _renderFailStreak++;
        bool heal = _renderFailStreak <= RenderHealAttempts;
        // ALWAYS logged, including after the self-heal has given up - the point
        // of this log is that the failure class is invisible on screen.
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(LibraryStore.Dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] render region failed: {failed}/{total} regions, " +
                $"pass {_renderFailStreak}, {(heal ? "repainting" : $"NOT repainting (over {RenderHealAttempts})")}; " +
                DescribeRenderFailure(first!) + Environment.NewLine);
        }
        catch { }
        if (heal)
            try { DispatcherQueue.TryEnqueue(() => _canvas.Invalidate()); } catch { }
    }

    // ---- motion blur (#A5) ------------------------------------------------

    // Feed one view-change sample into the velocity estimate. Large jumps
    // (page switch, fit-to-view, restore) are teleports, not motion — reset
    // rather than flash a blur.
    private void TrackViewVelocity()
    {
        if (!MotionBlur) return;
        long now = Environment.TickCount64;
        float dist = (ViewOffset - _blurPrevOffset).Length() +
                     MathF.Abs(ViewZoom - _blurPrevZoom) * 800f;   // zoom as edge travel
        float dt = Math.Clamp(now - _blurPrevMs, 1, 100) / 1000f;
        _blurPrevOffset = ViewOffset;
        _blurPrevZoom = ViewZoom;
        _blurPrevMs = now;
        if (dist > 400f) { _blurVelocity = 0f; return; }
        _blurVelocity = _blurVelocity * 0.6f + (dist / dt) * 0.4f; // low-pass the spikes
        if (_blurVelocity > BlurVelocityMin) _blurDecayTimer.Start();
    }

    private float CurrentBlurRadius()
    {
        // never while a pen/tool gesture is live — the wet stroke must stay crisp
        if (!MotionBlur || _gestureTool != null || _wet != null || _blurVelocity <= BlurVelocityMin)
            return 0f;
        return MathF.Min((_blurVelocity - BlurVelocityMin) / 900f, 5f);
    }

    // =======================================================================
    // Raster paint (OILPAINT §1). Sparse world-aligned 512² tiles, composited
    // between shapes and ink. Paint carries no identity, so it is deliberately
    // NOT in the spatial index — EnsureGrid never sees it (§6.2).
    // =======================================================================
    private PaintTileStore? _paint;

    /// <summary>Number of resident paint tiles and the GPU bytes they hold —
    /// surfaced for the substrate memory measurement.</summary>
    public (int Tiles, long Bytes) PaintMemory => _paint == null ? (0, 0L) : (_paint.TileCount, _paint.ResidentBytes);

    /// <summary>Composites paint tiles over the visible world rect.
    /// <paramref name="what"/> is <see cref="DrawPlan.PaintAt"/>'s answer for the
    /// step being drawn (§58.10 ruling B): the Paint step, below every layer,
    /// asks for the SETTLED tiles only; the WetPaint step, above all ink, asks
    /// for the live gesture's SCRATCH only, and only while the gesture lasts.
    /// Neither step ever asks for both, so the scratch cannot be drawn twice.
    /// Until 58.10 this drew the scratch straight over each settled tile at
    /// paint's own height, so a stroke painted over an opaque image or ink
    /// showed nothing until the lift.</summary>
    private void DrawPaint(CanvasDrawingSession ds, float visMinX, float visMinY, float visMaxX, float visMaxY,
                           PaintSource what)
    {
        bool settled = (what & PaintSource.Settled) != 0 && _paint != null && _paint.TileCount > 0;
        // The scratch does not need a settled tile under it: the FIRST stroke on
        // a page has no committed tile yet, and the old `TileCount == 0` early
        // return hid that stroke's wet paint until the lift (read, not seen).
        bool wet = (what & PaintSource.Wet) != 0 && _oil is { Active: true, ScratchTileCount: > 0 };
        if (!settled && !wet) return;
        // ds.Transform is ALREADY world-space here (scale * translate * regionT).
        // Do not touch it: the tiles draw at their world rects and pan/zoom fall
        // out of the composed transform for free. Clobbering it is exactly what
        // made ink invisible at every non-origin tile (#inkfix2).
        const int ts = PaintTileStore.TileSize;
        int t0x = PaintTileStore.TileIndex(visMinX), t1x = PaintTileStore.TileIndex(visMaxX);
        int t0y = PaintTileStore.TileIndex(visMinY), t1y = PaintTileStore.TileIndex(visMaxY);
        var interp = ViewZoom < 0.9f ? CanvasImageInterpolation.MultiSampleLinear
                                     : CanvasImageInterpolation.Linear;
        for (int ty = t0y; ty <= t1y; ty++)
            for (int tx = t0x; tx <= t1x; tx++)
            {
                var world = new Rect(tx * (double)ts, ty * (double)ts, ts, ts);
                var src = new Rect(0, 0, ts, ts);
                // settled paint comes through the cached lit tile, so steady
                // state is one DrawImage per visible tile (§3.3)
                if (settled && _paint!.TryGet(tx, ty, out var tile))
                    ds.DrawImage(tile.EnsureLit(_canvas), world, src, 1f, interp);
                // the live gesture's scratch - at the WetPaint step, above all
                // ink, so the wet stroke is seen immediately over anything; it
                // is lit and settles below the ink when it commits (§1.3, 58.10)
                if (wet && _oil!.TryGetScratchColour(tx, ty, out var scratch))
                    ds.DrawImage(scratch, world, src, 1f, interp);
            }
    }

    // ---- oil brush (OILPAINT §2) ------------------------------------------
    private OilBrush? _oil;

    private OilBrush EnsureOil(NotePage page)
    {
        var store = EnsurePaintStore(page);
        if (_oil == null || !ReferenceEquals(_oilStore, store))
        {
            _oil?.Dispose();
            _oil = new OilBrush(store);
            _oilStore = store;
        }
        return _oil;
    }
    private PaintTileStore? _oilStore;

    /// <summary>True while an oil gesture owns the pen, so the vector wet-stroke
    /// preview and the committed PenStroke are both suppressed.</summary>
    private bool OilGestureActive => _oil is { Active: true };

    private void BeginOilStroke(Vector2 pos, float pressure)
    {
        if (_page == null) return;
        var brush = EnsureOil(_page);
        brush.ResetBrushCache();     // pick up the current pen colour
        brush.Color = PenColor;
        brush.Diameter = MathF.Max(1f, PenSize);
        brush.Begin(pos, pressure);
    }

    private void ExtendOilStroke(Vector2 pos, float pressure)
    {
        if (_oil == null || !_oil.Active) return;
        _oil.Extend(_canvas, pos, pressure);
        // §1.3: a gesture that spreads past the scratch budget flushes and
        // starts a fresh segment rather than holding 3 MiB per touched tile
        if (_oil.NeedsMidGestureFlush)
        {
            var flushed = _oil.CommitScratch(_canvas);
            if (flushed.HasValue) InvalidateWorldRect(flushed.Value);
        }
    }

    private void EndOilStroke()
    {
        if (_oil == null || !_oil.Active || _page == null) return;
        var bounds = _oil.End(_canvas);         // composites the scratch onto the canvas
        // One undo action for the whole stroke: the tiles it touched, captured
        // before the commit and read back after, share the SAME undo stack as
        // vector ink so Ctrl+Z / the dial removes whichever edit was most recent.
        var caps = _oil.TakeUndoCaptures(_canvas);
        if (caps != null && caps.Count > 0 && _paint != null)
        {
            PushAction(new PaintTilesAction(_paint, _canvas, caps, bounds), _page, alreadyDone: true);
            UndoManager.TrimBottom(PaintUndoCapBytes);
        }
        _page.HasPaint = true;
        if (bounds.HasValue) InvalidateWorldRect(bounds.Value);
        else _canvas.Invalidate();
        ContentChanged?.Invoke();   // persists HasPaint; the spatial index is untouched
    }

    /// <summary>
    /// §58.10 ruling B, made total in §58.11: ENDS a live oil gesture, for
    /// whichever reason <paramref name="why"/> names - every way a gesture can
    /// end has a <see cref="GestureEnd"/>, and every one of them reaches here.
    /// The wet scratch draws ABOVE the ink only while
    /// <see cref="OilGestureActive"/>, so a gesture that ended without its
    /// brush ending would leave the scratch on top, and the next VECTOR stroke
    /// would be painted as oil (ExtendOilStroke runs whenever the brush is
    /// live).
    ///
    /// <para><b>Exactly once:</b> the first call ends the brush and every later
    /// call for the same gesture returns at the <see cref="OilGestureActive"/>
    /// test. What happens to the scratch is <see cref="GestureRules.OilOutcome"/>
    /// (Win2D-free, run by tools/LayerRoundTrip):</para>
    /// <list type="bullet">
    /// <item><see cref="OilEnd.Commit"/> - exactly as a lift
    /// (<see cref="EndOilStroke"/>: into the settled tiles, one undo action).
    /// If that throws, or there is no page, the brush is cancelled, dropping
    /// the scratch: a scratch left on top of a page it does not belong to is
    /// worse than a lost wet stroke.</item>
    /// <item><see cref="OilEnd.Discard"/> - R4's undo/redo mid-stroke:
    /// <see cref="OilBrush.Discard"/>, nothing committed, nothing pushed, a
    /// mid-gesture flush taken back.</item>
    /// <item><see cref="OilEnd.Drop"/> - device loss: the brush is only
    /// cancelled here, and its caller (CreateResources) then disposes it
    /// outright.</item>
    /// </list>
    /// <para>Then, when <see cref="GestureRules.EndsPenGesture"/> says so, the
    /// pen gesture that carried it ends too, and capture is released:
    /// otherwise the rest of the pointer stream, with oil no longer live,
    /// would draw and commit a VECTOR stroke.</para>
    /// </summary>
    private void EndOilGesture(GestureEnd why)
    {
        // GestureRules.EndOil answers Nothing when the brush is not live: every
        // call after the first for one gesture returns here.
        switch (GestureRules.EndOil(OilGestureActive, why))
        {
            case OilEnd.Nothing:
            case OilEnd.KeepPainting:
                return;
            case OilEnd.Commit:
                try { if (_page != null) EndOilStroke(); } catch { }
                break;
            case OilEnd.Discard:
                try { if (_page != null) _oil!.Discard(_canvas, _page); } catch { }
                _canvas.Invalidate();   // the scratch, and any restored tile, repaint
                break;
            case OilEnd.Drop:
                // The device is gone: the scratch can be neither committed nor
                // restored. The caller (CreateResources) disposes the brush.
                break;
        }
        if (_oil is { Active: true }) { try { _oil.Cancel(); } catch { } }
        if (GestureRules.EndsPenGesture(why) && _gestureTool == ToolType.Pen)
        {
            ResetGesture();
            try { _canvas.ReleasePointerCaptures(); } catch { }
        }
    }

    /// <summary>
    /// §58.11: a press that STARTS A GESTURE takes the live one over. Called at
    /// every site that used to assign <c>_activePointer</c> on a press, BEFORE
    /// any of the new gesture's state is set: a live oil brush is ended first
    /// (<see cref="EndOilGesture"/> with the takeover's kind - committed, and
    /// the pen's gesture ended), then the new pointer owns the gesture.
    ///
    /// <para>Before this a second pointer - a middle-mouse pan, a Grab-mode
    /// mouse press, the Pan tool, an eraser - overwrote <c>_activePointer</c>
    /// and left the brush live: the pen's moves and lift were then ignored,
    /// the pan's release returned before ResetGesture, and the stale scratch
    /// stayed on top of all ink and turned the next vector stroke into oil.
    /// An eraser that took over rubbed the settled tiles UNDER the scratch,
    /// which its own release then committed back over the rubbed area.</para>
    ///
    /// <para>A press that starts nothing (the eyedropper, the text caret, the
    /// comment pin, a touch that only pans the view through the manipulation
    /// path, a table "+" button, the ruler bubble) does not come here, so a
    /// palm or a sample taken mid-stroke leaves the brush painting.</para>
    /// </summary>
    private void TakeOverGesture(uint pointerId, GestureEnd how)
    {
        EndOilGesture(how);
        _activePointer = pointerId;
    }

    private void OpenPaintForPage(NotePage page)
    {
        try
        {
            // the outgoing page's pixels must reach disk before its store dies
            _paint?.FlushBlocking();
            _paint?.Dispose();
            _paint = null;
            if (!page.HasPaint && !PaintTileStore.HasStoredPaint(page.Id)) return;
            var store = new PaintTileStore(page.Id);
            // Each landed tile invalidates only its own world rect, so ink is on
            // screen immediately and paint fades in tile by tile (§4.4).
            store.TileLoaded += world => InvalidateWorldRect(world);
            _paint = store;
            store.BeginLoad(_canvas);
        }
        catch { _paint = null; }
    }

    /// <summary>Screen-space invalidation of a world rectangle.</summary>
    private void InvalidateWorldRect(Rect world)
    {
        var tl = world.X * ViewZoom + ViewOffset.X;
        var tp = world.Y * ViewZoom + ViewOffset.Y;
        InvalidateScreenRect(new Rect(tl - 2, tp - 2,
                                      world.Width * ViewZoom + 4, world.Height * ViewZoom + 4));
    }

    /// <summary>App close / explicit save: block briefly so a debounced paint
    /// write cannot be lost with the process. §58.10: a live oil gesture is
    /// settled first, so its wet stroke is committed and written rather than
    /// left in scratch.</summary>
    public void FlushPaint()
    {
        EndOilGesture(GestureEnd.Close);
        _paint?.FlushBlocking();
    }

    /// <summary>Store for the live page, created on first mark.</summary>
    private PaintTileStore EnsurePaintStore(NotePage page)
    {
        if (_paint != null) return _paint;
        var store = new PaintTileStore(page.Id);
        store.TileLoaded += world => InvalidateWorldRect(world);
        _paint = store;
        return store;
    }

    // Renders the region into an intermediate target, then composites it through
    // a GaussianBlurEffect. Only runs while blurred, so the steady-state draw
    // path pays nothing.
    private void DrawRegionBlurred(CanvasVirtualControl sender, CanvasDrawingSession ds, Rect region, float radius)
    {
        float w = (float)region.Width, h = (float)region.Height;
        if (w < 1f || h < 1f) { DrawRegion(ds, region); return; }
        if (_blurScratch == null || _blurScratch.Dpi != sender.Dpi ||
            Math.Abs(_blurScratch.Size.Width - w) > 0.5 || Math.Abs(_blurScratch.Size.Height - h) > 0.5)
        {
            _blurScratch?.Dispose();
            _blurScratch = new CanvasRenderTarget(sender, w, h, sender.Dpi);
        }
        using (var rds = _blurScratch.CreateDrawingSession())
        {
            // mimic the CVC's pre-translated tile session so DrawRegion composes
            // its world transform exactly as in the direct path
            rds.Transform = Matrix3x2.CreateTranslation(-(float)region.X, -(float)region.Y);
            DrawRegion(rds, region);
        }
        using var blur = new GaussianBlurEffect
        {
            Source = _blurScratch,
            BlurAmount = radius,
            BorderMode = EffectBorderMode.Hard,   // no transparent halo at the tile edges
            Optimization = EffectOptimization.Speed,
        };
        ds.DrawImage(blur, (float)region.X, (float)region.Y);
    }

    private void DrawRegion(CanvasDrawingSession ds, Rect region)
    {
        var sender = _canvas;   // resource creator for the draw helpers below
        // CVC hands each tile a session PRE-TRANSLATED so control-space
        // coordinates land inside the tile. Overwriting that transform painted
        // every non-origin tile displaced and clipped — strokes drew in the
        // wrong place and looked invisible (#inkfix2). Compose, don't clobber.
        var regionT = ds.Transform;
        if (_page == null)
        {
            ds.Clear(Colors.Transparent);
            return;
        }

        // §7.3: the page's EFFECTIVE ground — a paper texture with a ground of its
        // own (Blueprint / Darkprint / Brown) owns the colour; everything else,
        // including a null Paper (i.e. every existing page), keeps the page's own
        // plain colour. This is the same colour the theme derivation reads.
        var bg = PaperTextures.Ground(_page.Paper, ColorUtil.Parse(_page.Background));
        // "Include Background" off exports onto transparency rather than onto a
        // white lie: the frame is cleared to nothing and the paper is skipped.
        ds.Clear(ExportOmitBackground ? Colors.Transparent : bg);

        ds.Transform = Matrix3x2.CreateScale(ViewZoom) *
                       Matrix3x2.CreateTranslation(ViewOffset.X, ViewOffset.Y) *
                       regionT;

        if (!ExportOmitBackground) DrawPaper(ds, region, bg);
        if (!ExportOmitGrid) DrawGrid(ds, bg, region);
        DrawPerspective(ds, bg);
        DrawArtboard(ds, bg);
        DrawPageTitle(ds, bg);

        // World rectangle of THIS REGION — anything fully outside it is skipped,
        // so a small invalidation only pays for the strokes it actually touches.
        var vTL = ToWorld(new Vector2((float)region.X, (float)region.Y));
        var vBR = ToWorld(new Vector2((float)region.Right, (float)region.Bottom));
        float visMinX = vTL.X, visMinY = vTL.Y, visMaxX = vBR.X, visMaxY = vBR.Y;

        // §58.4: THE PAINT ORDER ACROSS ELEMENT TYPES IS DrawPlan's, and this
        // loop only walks it: oil paint once, below every layer; then each
        // visible layer bottom first, its shapes then its strokes; text is XAML
        // above the canvas (the plan's Texts steps draw nothing here). Until
        // 58.4 this ran every layer's shapes, then paint, then every layer's
        // strokes, so a top-layer shape drew UNDER a bottom-layer stroke (58.1).
        // The per-element bodies below are unchanged; only the loops moved.
        var plan = CurrentDrawPlan(_page);
        bool multiLayer = plan.LayerCount > 1;

        // 80: finished ink comes from its tiles. Anything that moves or hides strokes one by one (replay, free
        // space, a playing recording) and every export draws the strokes themselves, as does a page whose layers
        // have shapes between their strokes. PrepareTiles decided it once for all regions of this pass.
        int cacheStep = _tileStep;
        bool cacheDrawn = false;

        PenStroke? activeStroke = null;
        if (AudioPlayheadPosition != null && RecordingStartTicks != null)
        {
            long elapsedTicks = AudioPlayheadPosition.Value.Ticks;
            long bestDiff = long.MaxValue;
            foreach (var s in _page.Strokes)
            {
                long offsetTicks = AudioOffsetOf(s);
                if (offsetTicks >= 0 && offsetTicks <= elapsedTicks)
                {
                    long diff = elapsedTicks - offsetTicks;
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        activeStroke = s;
                    }
                }
            }
        }

        var steps = plan.Steps;
        for (int si = 0; si < steps.Count; si++)
        {
            var step = steps[si];
            if (step.Kind is DrawStepKind.Paint or DrawStepKind.WetPaint)
            {
                // Settled raster paint (OILPAINT §1.2) sits BELOW EVERY LAYER,
                // just above the paper and grid (58.2 item 2). §53 keeps it
                // outside the layer model, so it has this one height. It leaves
                // the ink cache below completely untouched.
                // §58.10 ruling B: the LIVE gesture's scratch is the WetPaint
                // step, after every layer's ink, and only while the gesture is
                // live - DrawPlan.PaintAt decides both, Win2D-free.
                var what = DrawPlan.PaintAt(step.Kind, OilGestureActive);
                if (what != PaintSource.None) DrawPaint(ds, visMinX, visMinY, visMaxX, visMaxY, what);
                continue;
            }
            if (step.Kind == DrawStepKind.Texts) continue;   // XAML, above the canvas (58.2 item 3)

            if (step.Kind == DrawStepKind.Strokes)
            {
                // REPLAY draws the strokes after every Shapes step, in LIST
                // order (below): `idx` is a position in _page.Strokes and the
                // replay cursor counts in that order. A replay is an animation
                // of how the page was DRAWN, not how it is stacked.
                if (_replaying) continue;
                if (cacheStep >= 0)
                {
                    // Steps below cacheStep hold no strokes by InkCacheStep's
                    // definition; steps above it are already in the tiles.
                    if (si < cacheStep || cacheDrawn) continue;
                    cacheDrawn = true;
                    ShowTiles(ds, region, regionT);
                    if (!_liveTiled) foreach (var s in _liveInk) DrawPageStroke(s);
                    continue;
                }
                DrawStrokeStep(step.Bucket);
                continue;
            }

            foreach (var sh in _page.Shapes)
            {
                if (multiLayer && plan.BucketOf(sh.LayerKey) != step.Bucket) continue;
                var sb = ShapeBounds(sh);
                if (sb.Right < visMinX - 8 || sb.Left > visMaxX + 8 ||
                    sb.Bottom < visMinY - 8 || sb.Top > visMaxY + 8) continue;
                bool veilShape = !IsSubject(sh);
                if (_movingSel && _selShapeSet.Contains(sh))
                {
                    var prev = ds.Transform;
                    ds.Transform = Matrix3x2.CreateTranslation(_moveDx, _moveDy) * prev;
                    DrawShape(ds, sh, veilShape);
                    ds.Transform = prev;
                }
                else
                {
                    DrawShape(ds, sh, veilShape);
                }
            }
        }

        // REPLAY: every stroke after every layer's shapes, in list order - the
        // order the page was drawn in, which is what the replay cursor counts.
        // A hidden layer's strokes still draw nothing here: DrawStroke asks
        // LayerMultiplier, and 0 means hidden (§49.1).
        if (_replaying)
        {
            int idx = 0;
            foreach (var s in _page.Strokes)
            {
                var off = Vector2.Zero;
                if (_movingSel && _selectedSet.Contains(s)) off = new Vector2(_moveDx, _moveDy);
                else if (_spacing && s.Points.Count > 0 && s.MinY >= _spaceY) off = new Vector2(0, (float)_spaceDelta);

                if (AudioPlayheadPosition != null && RecordingStartTicks != null)
                {
                    long strokeOffsetTicks = AudioOffsetOf(s);
                    if (strokeOffsetTicks > AudioPlayheadPosition.Value.Ticks) continue;
                }

                if (idx > _replayStroke) break;
                int? limit = idx == _replayStroke ? _replayPoint : null;
                DrawStroke(ds, sender, s, off, limit);
                idx++;
            }
        }

        // One layer's strokes, per stroke: the body the loop has always had.
        void DrawStrokeStep(int bucket)
        {
            foreach (var s in _page!.Strokes)
            {
                if (multiLayer && plan.BucketOf(s.LayerKey) != bucket) continue;
                DrawPageStroke(s);
            }
        }

        void DrawPageStroke(PenStroke s)
        {
            var off = Vector2.Zero;
            if (_movingSel && _selectedSet.Contains(s)) off = new Vector2(_moveDx, _moveDy);
            else if (_spacing && s.Points.Count > 0 && s.MinY >= _spaceY) off = new Vector2(0, (float)_spaceDelta);

            if (AudioPlayheadPosition != null && RecordingStartTicks != null)
            {
                long strokeOffsetTicks = AudioOffsetOf(s);
                if (strokeOffsetTicks > AudioPlayheadPosition.Value.Ticks) return;
            }

            s.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
            float pad = InkPad(s);
            if (bx1 + off.X >= visMinX - pad && bx0 + off.X <= visMaxX + pad &&
                by1 + off.Y >= visMinY - pad && by0 + off.Y <= visMaxY + pad)
            {
                if (s == activeStroke)
                {
                    DrawStrokeGlow(ds, sender, s, off);
                }
                DrawStroke(ds, sender, s, off, null, veil: !IsSubject(s));
            }
        }

        // Oil's wet stroke is the scratch buffer drawn in DrawPaint, not a
        // vector preview — drawing both would double the mark.
        if (_gestureTool == ToolType.Pen && !OilGestureActive)
        {
            var (wetRv, wetSeed, wetArcStart) = PenRenderVersion.ResolveStrokeStampMeta(Pen, _resumedStroke, _wetSeed);
            var temp = new PenStroke
            {
                Pen = Pen,
                Color = ColorUtil.ToHex(PenColor),
                Size = PenSize,
                Sens = PenSensitivity,
                Opacity = PenOpacity >= 0.999f ? (float?)null : PenOpacity,
                Points = RulerMode ? BuildRulerPoints(_wetStart, _wetEnd) : (_wet ?? new List<StrokePoint>()),
                PressureCurve = EffectivePressureCurve(),
                Rv = wetRv,
                Seed = wetSeed,
                ArcStart = wetArcStart,
            };
            // 16.7, THE MID-STROKE CASE. Ink under the nib is not yet part of
            // the page, so it never fades - a stroke begun while an attachment
            // is selected stays in the pen's own colour under the tip, and joins
            // the faded page only once it is committed and the selection that
            // caused the fade is still standing.
            // §49: layerMul 1 for the same reason veil is false. `temp` is the
            // gesture, not the page - it carries no LayerKey, so a lookup would
            // judge it against the BASE layer and hide the ink under the nib the
            // moment the base layer happened to be hidden.
            _rulerLive = RulerMode ? temp : null;
            DrawStroke(ds, sender, temp, Vector2.Zero, null, veil: false, layerMul: 1f);
            _rulerLive = null;
        }

        var accent = Accent;   // follows the app accent (#6-batch3)
        float uiScale = 1.5f / ViewZoom;

        if (_shapeAdjust && _adjustShape != null)
        {
            DrawShape(ds, _adjustShape);
            var bb = ShapeBounds(_adjustShape);
            ds.DrawRectangle(bb, accent, uiScale, _dashStyle);
        }

        if (_activeShape != null && !_replaying && !ExportChromeless)
        {
            DrawShapeSelection(ds, _activeShape, accent, uiScale);

            // Word-like "+" adders for tables: top = column, left = row (#49)
            if (_activeShape.Kind == ShapeKind.Table)
            {
                var (cb, rb) = TablePlusCentres(_activeShape);
                float r = 11f / ViewZoom;
                foreach (var centre in new[] { cb, rb })
                {
                    ds.FillCircle(centre, r, Colors.White);
                    ds.DrawCircle(centre, r, accent, uiScale);
                    float a = r * 0.5f;
                    ds.DrawLine(centre.X - a, centre.Y, centre.X + a, centre.Y, accent, uiScale * 1.4f);
                    ds.DrawLine(centre.X, centre.Y - a, centre.X, centre.Y + a, accent, uiScale * 1.4f);
                }
            }
        }

        if (_lasso is { Count: > 1 })
        {
            for (int i = 1; i < _lasso.Count; i++)
                ds.DrawLine(_lasso[i - 1], _lasso[i], accent, uiScale, _dashStyle);
        }

        if (_rectSelect)
        {
            var r = new Rect(
                Math.Min(_rectStart.X, _rectCur.X), Math.Min(_rectStart.Y, _rectCur.Y),
                Math.Abs(_rectCur.X - _rectStart.X), Math.Abs(_rectCur.Y - _rectStart.Y));
            ds.FillRectangle(r, Color.FromArgb(18, Accent.R, Accent.G, Accent.B));
            ds.DrawRectangle(r, accent, uiScale, _dashStyle);
        }

        // 17.8: THE SELECTION TINT IS GONE, and nothing replaces it here.
        //
        // A committed selection used to be drawn on this canvas as a 26-alpha
        // accent wash, a dashed rectangle on its bounds, and four white corner
        // squares. All three are removed: "only the edges remain - the corner
        // circles and the full-canvas guides of 16.2. No tinted rectangle, no
        // dashed box." This was the suppression offered when the selection
        // chrome landed and deferred until the user had seen it.
        //
        // The marks that remain are SelectionChrome's, which is XAML over this
        // canvas rather than Win2D in it: four hollow Ellipses on the same four
        // corners and four full-canvas guide lines projected from the same
        // bounds (SubjectBoundsWorld reads _selBounds for a multi-selection, so
        // the two framed exactly the same rectangle - the squares were a second
        // set of corner marks sitting on top of the circles that 16.2 replaced).
        //
        // Only the DRAWING went. #54's scale drag is untouched: TryBeginScale
        // still hit-tests SelCorners(), and those corners are still marked -
        // by a circle now instead of a square. The RUBBER BANDS above are also
        // untouched, and deliberately so: the lasso and the in-flight rectangle
        // are a gesture in progress, not a selection, and 17.8 is about what a
        // settled selection looks like.
        //
        // AND THE SAME NOW GOES FOR THE SINGLE ACTIVE SHAPE, which this comment
        // used to speak for without covering. DrawShapeSelection above kept its
        // dashed box and its white squares long after this paragraph was
        // written, so an attachment wore both chromes at once and a visual pass
        // saw exactly that. The box is gone from there too, and the squares are
        // gone wherever the chrome's circles already mark the same four points;
        // DrawShapeSelection carries the reasoning and the one case that keeps
        // them, and it is the same reasoning as the paragraph above - a mark is
        // removed when something else already makes it, never when it is the
        // only sign that a grip is there.

        if (!_replaying) DrawRuler(ds, bg);

        // 17.11a's rotate interface. Chrome, so it is gated exactly as the shape
        // selection above is - out of a replay, out of a chromeless export - and
        // drawn after the ink so the assembly sits over the page it turns.
        if (Tool == ToolType.Rotate && !_replaying && !ExportChromeless)
            DrawRotateInterface(ds, sender);

        // Eraser cursor: shown for the Eraser tool, while a pen hovers with its
        // eraser button held, and during an active erase gesture.
        bool eraserCursor = Tool == ToolType.Eraser || _penEraserHover || _gestureTool == ToolType.Eraser;
        if (eraserCursor && _hover.HasValue && !_replaying)
        {
            var ring = ColorUtil.IsDark(bg) ? Colors.White : Color.FromArgb(255, 70, 70, 70);
            ds.DrawCircle(_hover.Value, EraserRadius, ring, uiScale, _dashStyle);
            // a small centre dot so the cursor clearly reads as "erase"
            ds.FillCircle(_hover.Value, Math.Max(1.5f, 2f / ViewZoom), ring);

            // object-eraser preview: tint the stroke that would be removed (#53)
            if (EraserMode == EraserMode.Object && _gestureTool != ToolType.Eraser)
            {
                var victim = FindStrokeNear(_hover.Value, EraserRadius);
                if (victim != null)
                {
                    victim.GetBounds(out float vx0, out float vy0, out float vx1, out float vy1);
                    var vr = new Rect(vx0 - 4, vy0 - 4, vx1 - vx0 + 8, vy1 - vy0 + 8);
                    ds.FillRectangle(vr, Color.FromArgb(34, 220, 70, 60));
                    ds.DrawRectangle(vr, Color.FromArgb(150, 220, 70, 60), uiScale, _dashStyle);
                }
            }
        }

        // Blinking text caret: where a Text-tool tap will start a box once typed.
        if (_pendingTextPos is { } caret && _caretOn && !_replaying)
        {
            var caretColor = ColorUtil.IsDark(bg) ? Colors.White : Color.FromArgb(255, 20, 20, 19);
            ds.DrawLine(new Vector2(caret.X, caret.Y - 13), new Vector2(caret.X, caret.Y + 13),
                        caretColor, Math.Max(1.4f, 1.6f / ViewZoom));
        }

        if (_spacing)
        {
            var tl = ToWorld(new Vector2(0, 0));
            var br = ToWorld(new Vector2((float)ActualWidth, (float)ActualHeight));
            ds.DrawLine(new Vector2(tl.X, (float)_spaceY), new Vector2(br.X, (float)_spaceY), accent, uiScale, _dashStyle);
            float y2 = (float)(_spaceY + _spaceDelta);
            ds.DrawLine(new Vector2(tl.X, y2), new Vector2(br.X, y2), accent, uiScale, _dashStyle);
        }

        // Comment pins: a numbered accent dot per comment, greyed when resolved.
        if (_page != null && _page.Comments.Count > 0 && (CommentMode || ShowCommentsAlways))
        {
            float pr = 11f / ViewZoom;
            for (int i = 0; i < _page.Comments.Count; i++)
            {
                var c = _page.Comments[i];
                if (c.Resolved && !ShowResolvedComments) continue;
                var ctr = new Vector2((float)c.X, (float)c.Y);
                var baseCol = c.Resolved ? Color.FromArgb(255, 150, 150, 150) : Accent;
                byte a = c.Resolved ? (byte)165 : (byte)255;
                ds.FillCircle(ctr, pr, Color.FromArgb(a, baseCol.R, baseCol.G, baseCol.B));
                ds.DrawCircle(ctr, pr, Color.FromArgb(a, 255, 255, 255), Math.Max(1f, 1.4f / ViewZoom));
                using var cf = new CanvasTextFormat
                {
                    FontSize = 12.5f / ViewZoom,
                    HorizontalAlignment = CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Center,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                };
                ds.DrawText((i + 1).ToString(), new Rect(ctr.X - pr, ctr.Y - pr, pr * 2, pr * 2), Colors.White, cf);
            }
        }

        // Undo / redo flash highlight over the affected element (#roadmap).
        if (_flashRect is { } fr)
        {
            double ft = (Environment.TickCount64 - _flashStartMs) / 500.0;
            if (ft >= 1) _flashRect = null;
            else
            {
                float pad = 5f / ViewZoom;
                var rr = new Rect(fr.X - pad, fr.Y - pad, fr.Width + 2 * pad, fr.Height + 2 * pad);
                ds.FillRectangle(rr, Color.FromArgb((byte)(70 * (1 - ft)), Accent.R, Accent.G, Accent.B));
                ds.DrawRectangle(rr, Color.FromArgb((byte)(210 * (1 - ft)), Accent.R, Accent.G, Accent.B),
                                 Math.Max(1.4f, 1.6f / ViewZoom));
                _animRepaint = true;   // NOT Invalidate() - see _animRepaint
            }
        }
    }

    // Procedural paper texture (§7.3). Called with the session ALREADY composed
    // into world space by DrawRegion — this method only READS ds.Transform's
    // effect, it never assigns to it, so the CVC's per-tile pre-translation
    // survives (overwriting it is what made ink vanish in #inkfix2).
    //
    // The fill rectangle is the visible world rect and the brush wraps every
    // PaperTextures.TileSize WORLD units, so the texture is glued to the page:
    // it pans and zooms with the drawing instead of swimming across it.
    private void DrawPaper(CanvasDrawingSession ds, Rect region, Color ground)
    {
        var paper = _page?.Paper;
        if (string.IsNullOrEmpty(paper)) return;   // plain colour: byte-for-byte today's path
        // Zoomed far enough out that the grain is sub-pixel: it would alias into
        // noise, and the flat ground already reads correctly on its own. The tile
        // is 512 world units, so this cuts in when it covers ~90 screen pixels.
        if (ViewZoom < 0.18f) return;
        var brush = PaperTextures.Brush(_canvas, paper, ground);
        if (brush == null) return;
        var tl = ToWorld(new Vector2((float)region.X, (float)region.Y));
        var br = ToWorld(new Vector2((float)region.Right, (float)region.Bottom));
        float w = br.X - tl.X, h = br.Y - tl.Y;
        if (w <= 0 || h <= 0) return;
        ds.FillRectangle(new Rect(tl.X, tl.Y, w, h), brush);
    }

    private void DrawGrid(CanvasDrawingSession ds, Color bg, Rect region)
    {
        if (_page == null || _page.Grid == GridType.None) return;
        float spacing = (float)Math.Max(8, _page.GridSpacing);

        var tl = ToWorld(new Vector2(0, 0));
        var br = ToWorld(new Vector2((float)ActualWidth, (float)ActualHeight));

        // keep the cell count sane when zoomed far out
        while ((br.X - tl.X) / spacing * ((br.Y - tl.Y) / spacing) > 25000) spacing *= 2;

        float startX = MathF.Floor(tl.X / spacing) * spacing;
        float startY = MathF.Floor(tl.Y / spacing) * spacing;

        var gridColor = GridArt.AutoInk(ColorUtil.IsDark(bg), _page.Grid == GridType.Dotted);
        if (!string.IsNullOrEmpty(_page.GridColor))
        {
            // custom colour keeps the subtle automatic alpha so the grid stays unobtrusive
            try { var c = ColorUtil.Parse(_page.GridColor); gridColor = Color.FromArgb(gridColor.A, c.R, c.G, c.B); }
            catch { }
        }
        // Grid opacity (UI-SPEC-V3 C) is a MULTIPLIER over the automatic alpha
        // above, never a replacement for it: 1 is exactly the grid this build
        // has always drawn, and the setting can only ever fade it out.
        double gridOpacity = Math.Clamp(_page.GridOpacity, 0, 1);
        if (gridOpacity < 1)
            gridColor = Color.FromArgb((byte)Math.Round(gridColor.A * gridOpacity),
                                       gridColor.R, gridColor.G, gridColor.B);
        if (gridColor.A == 0) return;
        // CONCEPTS-REF 12.2's "1 pts" box. Divided by the zoom so the weight is a
        // SCREEN weight: a 1 pt guide stays a hairline at 800%, which is what a
        // construction line is for.
        float lw = (float)Math.Clamp(_page.GridWeight > 0 ? _page.GridWeight : 1, 0.25, 8) / ViewZoom;

        // 12.2: "Only show the grid lines inside the artboard." Nothing to
        // confine on an infinite page, so the flag is simply inert there.
        var confine = _page.GridConfine && PageSizes.TryResolve(_page, out double aw, out double ah)
                      && aw > 0 && ah > 0
            ? new Rect(0, 0, aw, ah)
            : (Rect?)null;
        if (confine is Rect box)
        {
            tl = new Vector2(MathF.Max(tl.X, (float)box.X), MathF.Max(tl.Y, (float)box.Y));
            br = new Vector2(MathF.Min(br.X, (float)box.Right), MathF.Min(br.Y, (float)box.Bottom));
            if (br.X <= tl.X || br.Y <= tl.Y) return;
        }
        // 80: only what this part of the screen shows, and a little past its edge. The spacing above is still the
        // whole view's, so every part draws the same grid.
        var full = (Tl: tl, Br: br);
        float past = 4f / ViewZoom;
        var rtl = ToWorld(new Vector2((float)region.X, (float)region.Y));
        var rbr = ToWorld(new Vector2((float)region.Right, (float)region.Bottom));
        tl = new Vector2(MathF.Max(tl.X, rtl.X - past), MathF.Max(tl.Y, rtl.Y - past));
        br = new Vector2(MathF.Min(br.X, rbr.X + past), MathF.Min(br.Y, rbr.Y + past));
        if (br.X <= tl.X || br.Y <= tl.Y) return;
        startX = MathF.Floor(tl.X / spacing) * spacing;
        startY = MathF.Floor(tl.Y / spacing) * spacing;

        // 12.2's Orientation circles. Read ONLY by the kinds 12.3 gives the
        // control to - a square grid and a dot grid are unchanged by a 90 degree
        // turn, so the flag can never reach them.
        bool portrait = _page.GridPortrait &&
                        _page.Grid is GridType.Lines or GridType.Isometric or GridType.Triangle;

        // 12.3's Divisions: minor lines between the main ones, in a fainter ink
        // so the main lines still read as the main lines.
        int div = Math.Clamp(_page.GridDivisions > 0 ? _page.GridDivisions : 1, 1, 64);
        var minorColor = Color.FromArgb((byte)Math.Round(gridColor.A * 0.45),
                                        gridColor.R, gridColor.G, gridColor.B);
        float minorStep = spacing / div;

        switch (_page.Grid)
        {
            case GridType.Dotted:
                if (confine == null && !ExportChromeless && (br.X - tl.X) / spacing * ((br.Y - tl.Y) / spacing) > 600)
                {
                    DrawManyDots(ds, startX, startY, br, spacing, MathF.Max(1.0f, lw * 1.4f * ViewZoom), gridColor);
                    break;
                }
                for (float y = startY; y < br.Y; y += spacing)
                    for (float x = startX; x < br.X; x += spacing)
                        ds.FillCircle(new Vector2(x, y), MathF.Max(1.0f, lw * 1.4f * ViewZoom) / ViewZoom, gridColor);
                break;
            case GridType.Square:
                if (div > 1 && minorStep * ViewZoom > 3f)
                {
                    for (float x = startX; x < br.X; x += minorStep)
                        ds.DrawLine(new Vector2(x, tl.Y), new Vector2(x, br.Y), minorColor, lw * 0.75f);
                    for (float y = startY; y < br.Y; y += minorStep)
                        ds.DrawLine(new Vector2(tl.X, y), new Vector2(br.X, y), minorColor, lw * 0.75f);
                }
                for (float x = startX; x < br.X; x += spacing)
                    ds.DrawLine(new Vector2(x, tl.Y), new Vector2(x, br.Y), gridColor, lw);
                for (float y = startY; y < br.Y; y += spacing)
                    ds.DrawLine(new Vector2(tl.X, y), new Vector2(br.X, y), gridColor, lw);
                break;
            case GridType.Lines:
                if (portrait)
                    for (float x = startX; x < br.X; x += spacing)
                        ds.DrawLine(new Vector2(x, tl.Y), new Vector2(x, br.Y), gridColor, lw);
                else
                    for (float y = startY; y < br.Y; y += spacing)
                        ds.DrawLine(new Vector2(tl.X, y), new Vector2(br.X, y), gridColor, lw);
                break;
            // CONCEPTS-REF 12.11: the angle is the inclination of the DIAGONAL
            // families and nothing else. Isometric's verticals and the triangle
            // grid's horizontals stay exactly where they are at every value, so
            // moving it restretches each cell rather than turning the whole
            // field - which is what the user reported, and what Orientation
            // (still a rigid 90 degrees, still independent) already does.
            case GridType.Isometric:
            case GridType.Triangle:
                {
                    var kind = _page.Grid == GridType.Triangle ? GridKind.Triangle
                                                               : GridKind.Isometric;
                    // Zero means unset, and unset means the kind's OWN default -
                    // 30 for isometric, 60 for the equilateral triangle case.
                    double angle = _page.GridAngle > 0 ? _page.GridAngle
                                                       : GridSpec.DefaultAngle(kind);
                    // The guard above counted cells at the straight family's
                    // spacing; the diagonals can be several times finer, so the
                    // zoomed-out count is re-taken against the finest of them.
                    float sp = spacing;
                    float fine = (float)GridLattice.FinestPerp(kind, angle, sp);
                    while (fine >= 0.01f &&
                           (full.Br.X - full.Tl.X) / fine * ((full.Br.Y - full.Tl.Y) / fine) > 25000)
                    { sp *= 2; fine *= 2; }

                    // The first family is the straight one, drawn fainter (GridArt.StraightShare).
                    var lineColor = GridArt.Fade(gridColor, GridArt.StraightShare);
                    foreach (var fam in GridLattice.Families(kind, angle, sp, portrait))
                    {
                        foreach (var ln in GridLattice.Lines(fam, tl, br))
                            ds.DrawLine(ln.A, ln.B, lineColor, lw);
                        lineColor = gridColor;
                    }
                }
                break;
        }
    }

    private const int DotsPerSide = 16;
    private CanvasCachedGeometry? _dots;
    private (float Step, float Radius, float Dpi) _dotsMade;
    private CanvasDevice? _dotsDevice;

    /// <summary>80: zoomed far out a dot grid is up to 25,000 dots, which took longer to draw one by one than all the
    /// ink. They are drawn 256 at a time from one prepared shape, made at the size the screen shows.</summary>
    private void DrawManyDots(CanvasDrawingSession ds, float startX, float startY, Vector2 br, float spacing, float radius, Color color)
    {
        var made = (spacing * ViewZoom, radius, ds.Dpi);
        if (_dots == null || made != _dotsMade || !ReferenceEquals(_dotsDevice, ds.Device))
        {
            using var path = new CanvasPathBuilder(ds);
            for (int j = 0; j < DotsPerSide; j++)
                for (int i = 0; i < DotsPerSide; i++)
                {
                    var c = new Vector2(i * made.Item1, j * made.Item1);
                    path.BeginFigure(c + new Vector2(radius, 0));
                    path.AddArc(c, radius, radius, 0, MathF.Tau);
                    path.EndFigure(CanvasFigureLoop.Closed);
                }
            using var shape = CanvasGeometry.CreatePath(path);
            _dots?.Dispose();
            _dots = CanvasCachedGeometry.CreateFill(shape, CanvasGeometry.ComputeFlatteningTolerance(ds.Dpi, 1f));
            _dotsMade = made;
            _dotsDevice = ds.Device;
        }
        var world = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale(1f / ViewZoom) * world;
        for (float y = startY; y < br.Y; y += spacing * DotsPerSide)
            for (float x = startX; x < br.X; x += spacing * DotsPerSide)
                ds.DrawCachedGeometry(_dots, x * ViewZoom, y * ViewZoom, color);
        ds.Transform = world;
    }

    // One parallel family of construction lines: direction angleDeg, adjacent
    // lines perpDist apart, clipped to the visible world rect. Generated in
    // world space so the view transform keeps them stable under pan and zoom,
    // and generated by GridLattice so the canvas and the editor's preview strip
    // are running the same arithmetic rather than two copies of it.
    private static void DrawLineFamily(CanvasDrawingSession ds, Vector2 tl, Vector2 br,
                                       float angleDeg, float perpDist, Color color, float lw)
    {
        foreach (var ln in GridLattice.Lines(new GridFamily(angleDeg, perpDist), tl, br))
            ds.DrawLine(ln.A, ln.B, color, lw);
    }

    // Perspective construction overlay (CONCEPTS-DIRECTION 7.4). Not a GridType:
    // it coexists with any grid and draws when the page carries a PerspectiveDef.
    // Guides are on-screen construction aids and deliberately do not export.
    private void DrawPerspective(CanvasDrawingSession ds, Color bg)
    {
        var def = _page?.Perspective;
        if (def == null || def.Vps.Count == 0) return;

        var tl = ToWorld(new Vector2(0, 0));
        var br = ToWorld(new Vector2((float)ActualWidth, (float)ActualHeight));
        // CONCEPTS-REF 12.5: the guides must read as a fine, low-contrast wash of
        // BLUE-GREY, never as heavy black lines. The bias is applied to the
        // contrast ink rather than to a named slate, so a brown page's guides
        // stay a cool brown instead of every page getting the same grey.
        bool darkBg = ColorUtil.IsDark(bg);
        var col = darkBg
            ? Color.FromArgb(56, 226, 241, 255)
            : Color.FromArgb(40, 0, 16, 38);
        if (!string.IsNullOrEmpty(_page!.GridColor))
        {
            try { var c = ColorUtil.Parse(_page.GridColor!); col = Color.FromArgb(col.A, c.R, c.G, c.B); }
            catch { }
        }
        double pOpacity = Math.Clamp(_page.GridOpacity, 0, 1);
        if (pOpacity < 1)
            col = Color.FromArgb((byte)Math.Round(col.A * pOpacity), col.R, col.G, col.B);
        if (col.A == 0) return;
        float lw = (float)Math.Clamp(_page.GridWeight > 0 ? _page.GridWeight : 1, 0.25, 8) / ViewZoom;
        float spacing = (float)Math.Max(8, _page!.GridSpacing);
        int vpCount = Math.Min(def.Vps.Count, 3);

        // CONCEPTS-REF 12.8: the horizon TILTS. It is not a fixed horizontal -
        // it is the LINE THROUGH the two on-horizon points, so dragging either
        // one rotates it and the whole grid re-solves under the new geometry.
        // 12.9: the angle is STORED, not derived. The points are constrained to
        // this line and slide along it; only the rotation grip on the cone
        // circle's rim turns it.
        float tiltDeg = (float)def.HorizonAngle;

        // The horizon, drawn through the points rather than at a stored height.
        // A 3-point set has nothing straight left, so it keeps none.
        if (vpCount < 3)
        {
            var a = vpCount >= 2
                ? new Vector2((float)def.Vps[0].X, (float)def.Vps[0].Y)
                : new Vector2(tl.X, (float)def.HorizonY);
            float slope = MathF.Tan(tiltDeg * MathF.PI / 180f);
            var p0 = new Vector2(tl.X, a.Y + (tl.X - a.X) * slope);
            var p1 = new Vector2(br.X, a.Y + (br.X - a.X) * slope);
            ds.DrawLine(p0, p1, col, lw * 1.6f);
        }

        // 14.4: a 1-POINT GRID CARRIES NO LATTICE. It is a fan from its single
        // vanishing point plus the horizon, and nothing else - the square grid
        // that used to be laid over it is not in the reference and was reading as
        // a graph page with a fan on top. 2-point keeps its verticals, which are
        // a true family of that configuration rather than an overlay.
        if (vpCount == 2)
        {
            // The verticals stay perpendicular to the horizon, so they turn with
            // it - that IS the grid re-solving under the tilt.
            DrawLineFamily(ds, tl, br, 90f + tiltDeg, spacing, col, lw);
        }

        int rays = Math.Clamp(def.RayCount, 4, 96);
        // The viewport corners do not change across the VP loop - tl/br are fixed
        // for the frame - so the buffer is filled once here rather than re-made on
        // each pass. Same four points either way; it just keeps the stackalloc off
        // a repeated path (CA2014).
        Span<Vector2> corners = stackalloc Vector2[4] { tl, new(br.X, tl.Y), br, new(tl.X, br.Y) };
        for (int i = 0; i < vpCount; i++)
        {
            var vp = new Vector2((float)def.Vps[i].X, (float)def.Vps[i].Y);
            bool inside = vp.X >= tl.X && vp.X <= br.X && vp.Y >= tl.Y && vp.Y <= br.Y;

            // angular window the viewport subtends from this VP (full circle when
            // the VP is on screen)
            float a0 = 0f, a1 = MathF.PI * 2f;
            if (!inside)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                float baseA = MathF.Atan2(((tl.Y + br.Y) * 0.5f) - vp.Y, ((tl.X + br.X) * 0.5f) - vp.X);
                foreach (var corner in corners)
                {
                    float rel = MathF.Atan2(corner.Y - vp.Y, corner.X - vp.X) - baseA;
                    while (rel > MathF.PI) rel -= MathF.PI * 2f;
                    while (rel < -MathF.PI) rel += MathF.PI * 2f;
                    lo = MathF.Min(lo, rel); hi = MathF.Max(hi, rel);
                }
                a0 = baseA + lo; a1 = baseA + hi;
            }

            for (int r = 0; r < rays; r++)
            {
                float ang = a0 + (a1 - a0) * (rays == 1 ? 0.5f : r / (float)(rays - 1));
                var d = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                if (ClipRay(vp, d, tl, br, out var q0, out var q1))
                    ds.DrawLine(q0, q1, col, lw);
            }
        }
    }

    // Clips the ray origin + t*dir (t >= 0) to a rect; false when it misses.
    private static bool ClipRay(Vector2 o, Vector2 d, Vector2 tl, Vector2 br,
                                out Vector2 p0, out Vector2 p1)
    {
        float t0 = 0f, t1 = float.MaxValue;
        p0 = p1 = o;
        Span<float> pp = stackalloc float[4] { -d.X, d.X, -d.Y, d.Y };
        Span<float> qq = stackalloc float[4] { o.X - tl.X, br.X - o.X, o.Y - tl.Y, br.Y - o.Y };
        for (int i = 0; i < 4; i++)
        {
            if (MathF.Abs(pp[i]) < 1e-9f) { if (qq[i] < 0) return false; continue; }
            float t = qq[i] / pp[i];
            if (pp[i] < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
        }
        if (t1 == float.MaxValue) return false;
        p0 = o + d * t0; p1 = o + d * t1;
        return true;
    }

    // Eyedropper (U2 wires the tool): returns the colour under a SCREEN point.
    // Sampling is logical rather than a GPU readback - it hit-tests the top-most
    // element and returns its true authored colour, which is what a picker wants
    // (a pixel read would return antialiased blends at stroke edges). Draw order
    // is shapes below ink, so strokes win; within each list, later = on top.
    public Color? SampleColorAt(Vector2 screenPt) => SampleColorAt(screenPt, out _);

    /// <summary>As above, and additionally reports whether the tap fell through
    /// to BARE PAPER - nothing drawn under it - which 10.8's Mix tool needs in
    /// order to tell "thin this ink" from "blend this ink with that one".
    ///
    /// <para>The returned colour is unchanged on that path: it is still
    /// <c>NotePage.Background</c>, exactly as before, so the existing eyedropper
    /// behaves identically. A caller that needs the ground the READER sees - the
    /// texture's own colour on a Brown Paper or Blueprint page - resolves it
    /// through <c>PaperTextures.Ground</c> off the back of this flag.</para></summary>
    public Color? SampleColorAt(Vector2 screenPt, out bool bareGround)
    {
        bareGround = false;
        if (_page == null) return null;
        var w = ToWorld(screenPt);
        float slop = 3f / ViewZoom;   // small screen-constant tolerance

        // §58.5: the colour UNDER THE EYE is the topmost drawn element by the
        // draw plan. With one layer every stroke's step is above every shape's,
        // so this is the old "strokes first, then shapes, each from the back".
        // §58.10 ruling A: both walks are LayerPick.Topmost, so a layer that
        // draws nothing (hidden or 0%) gives no colour, on any page.
        var plan = CurrentDrawPlan(_page);
        var stCand = StrokeCandidates(w.X - 24, w.Y - 24, w.X + 24, w.Y + 24);
        var topStroke = LayerPick.Topmost(plan, _page.Strokes, DrawStepKind.Strokes,
            st => st.LayerKey,
            stCand == null ? null : st => stCand.Contains(st),
            st =>
            {
                float r = st.Size * 0.5f + slop;
                var pts = st.Points;
                for (int j = 0; j + 1 < pts.Count; j++)
                {
                    var a = new Vector2(pts[j].X, pts[j].Y);
                    var b = new Vector2(pts[j + 1].X, pts[j + 1].Y);
                    var ab = b - a;
                    float len2 = ab.LengthSquared();
                    float t = len2 < 1e-6f ? 0f : Math.Clamp(Vector2.Dot(w - a, ab) / len2, 0f, 1f);
                    if (Vector2.DistanceSquared(w, a + ab * t) <= r * r) return true;
                }
                return false;
            });
        int topStrokeStep = topStroke == null ? -1 : plan.StepOf(DrawStepKind.Strokes, topStroke.LayerKey);

        // The old shape walk skipped a shape whose colour did not parse and
        // tried the next one down; TopmostShape keeps that by asking for it.
        var shCand = ShapeCandidates(w.X - 24, w.Y - 24, w.X + 24, w.Y + 24);
        var topShape = TopmostShape(sh =>
        {
            if (shCand != null && !shCand.Contains(sh)) return false;
            var b = ShapeBounds(sh);
            if (w.X < b.Left - slop || w.X > b.Right + slop ||
                w.Y < b.Top - slop || w.Y > b.Bottom + slop) return false;
            try { ColorUtil.Parse(sh.Color); return true; } catch { return false; }
        });
        int topShapeStep = topShape == null ? -1 : plan.StepOf(DrawStepKind.Shapes, topShape.LayerKey);

        if (topStroke != null && topStrokeStep > topShapeStep)
        {
            try { return ColorUtil.Parse(topStroke.Color); } catch { return null; }
        }
        if (topShape != null) return ColorUtil.Parse(topShape.Color);

        bareGround = true;
        try { return ColorUtil.Parse(_page.Background); } catch { return null; }
    }

    // Finite pages draw their artboard: a boundary plus a scrim over everything
    // outside it. The canvas stays fully usable beyond the edge - the scrim only
    // signals what an export will include (CONCEPTS-DIRECTION 7.1).
    private void DrawArtboard(CanvasDrawingSession ds, Color bg)
    {
        var ab = _page == null ? null : PageSizes.ResolveArtboard(_page);
        if (ab == null) return;

        var tl = ToWorld(new Vector2(0, 0));
        var br = ToWorld(new Vector2((float)ActualWidth, (float)ActualHeight));
        float w = (float)ab.W, h = (float)ab.H;

        var scrim = ColorUtil.IsDark(bg)
            ? Color.FromArgb(96, 0, 0, 0)
            : Color.FromArgb(34, 40, 38, 34);
        // four side rects rather than a clipped layer: cheaper, and tile-safe
        if (tl.Y < 0) ds.FillRectangle(tl.X, tl.Y, br.X - tl.X, MathF.Min(0, br.Y) - tl.Y, scrim);
        if (br.Y > h) ds.FillRectangle(tl.X, MathF.Max(h, tl.Y), br.X - tl.X, br.Y - MathF.Max(h, tl.Y), scrim);
        float bandT = MathF.Max(0, tl.Y), bandB = MathF.Min(h, br.Y);
        if (bandB > bandT)
        {
            if (tl.X < 0) ds.FillRectangle(tl.X, bandT, MathF.Min(0, br.X) - tl.X, bandB - bandT, scrim);
            if (br.X > w) ds.FillRectangle(MathF.Max(w, tl.X), bandT, br.X - MathF.Max(w, tl.X), bandB - bandT, scrim);
        }

        var edge = ColorUtil.IsDark(bg)
            ? Color.FromArgb(120, 255, 255, 255)
            : Color.FromArgb(110, 0, 0, 0);
        ds.DrawRectangle(0, 0, w, h, edge, 1f / ViewZoom);
    }

    private void DrawPageTitle(CanvasDrawingSession ds, Color bg)
    {
        if (_page == null) return;
        // The floating bar carries the title now, and an export is the drawing
        // rather than the editor - either one silences the header entirely.
        if (!ShowPageHeader || ExportChromeless) return;
        bool dark = ColorUtil.IsDark(bg);
        var ink = dark ? Color.FromArgb(255, 250, 249, 245) : Color.FromArgb(255, 20, 20, 19);
        var sub = dark ? Color.FromArgb(170, 250, 249, 245) : Color.FromArgb(170, 20, 20, 19);
        var hairline = dark ? Color.FromArgb(90, 250, 249, 245) : Color.FromArgb(70, 20, 20, 19);

        ds.DrawText(_page.Name, new Vector2(44, 22), ink, _titleFormat);
        var created = new DateTime(_page.CreatedTicks, DateTimeKind.Utc).ToLocalTime();
        ds.DrawText(created.ToString("dd MMMM yyyy") + "      " + created.ToString("HH:mm"),
            new Vector2(46, 64), sub, _subtitleFormat);
        ds.DrawLine(new Vector2(44, 88), new Vector2(460, 88), hairline, 1.2f);
    }

    private void DrawStrokeGlow(CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s, Vector2 offset)
    {
        var pts = s.Points;
        int n = pts.Count;
        if (n == 0) return;

        var color = Color.FromArgb(80, Accent.R, Accent.G, Accent.B); // semi-translucent accent highlight
        float hw = s.Size * 3.5f;

        if (n == 1)
        {
            ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, hw / 2, color);
            return;
        }
        DrawPolyline(ds, rc, pts, n, offset, color, hw, _roundStyle);
    }

    /// <param name="veil">16.7's page fade. False for the WET stroke - ink under
    /// the nib is not yet part of the page and must never grey mid-gesture - and
    /// for anything that is itself the selection subject.</param>
    /// <param name="layerMul">§49. Null asks <see cref="LayerMultiplier"/> for
    /// this stroke's layer, which is what every page-render path wants. Pass 1
    /// for a stroke that is NOT page content and must draw regardless: the wet
    /// stroke under the nib, which belongs to the gesture rather than to the
    /// page yet.</param>
    private void DrawStroke(CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s, Vector2 offset,
                            int? pointLimit, bool veil = true, float? layerMul = null)
    {
        var pts = s.Points;
        int n = Math.Min(pointLimit ?? pts.Count, pts.Count);
        if (n == 0) return;

        // §49: a hidden layer draws NOTHING, and that has to be a return rather
        // than a multiply-by-zero. The `op` clamp below has a 0.02 floor - it is
        // there so a fully transparent pen still leaves a findable hairline
        // instead of invisible geometry - and a hidden layer pushed through it
        // would come out as a 2% ghost of the drawing rather than as nothing.
        float lm = layerMul ?? LayerMultiplier(s.LayerKey);
        if (lm <= 0f) return;

        // 16.7, THE ONE INTERCEPT. This is the only place a stroke's stored
        // colour string becomes a draw colour; every alpha and grain variant
        // below is derived from this local, so fading the page is one call on
        // one local variable and cannot reach `s.Color`.
        var own = ColorUtil.Parse(s.Color);
        var color = Veil(own, !veil);
        if (PenRenderVersion.UsesStampEngine(s))
        {
            // 75: lines and patterns are drawn as they are, sharp at any zoom. So is a line still being pulled along
            // the ruler: it is a new stroke every frame, and keeping a picture of each would push the page's own out.
            if (_inCanvasDraw && pointLimit == null && !DrawnAsShapes(s) && !ReferenceEquals(s, _rulerLive))
            {
                if (!RulerMode && _wet != null && ReferenceEquals(s.Points, _wet) && offset == Vector2.Zero)
                    _wetStamp.DrawIncremental(ds, rc, s, color, _penQualityLevel, ViewZoom);
                else
                    _strokeCache.DrawCached(ds, rc, s, offset, own, lm, _penQualityLevel, ViewZoom, IsViewMoving,
                        fade: veil && Veiling ? (float)Motion.FadeEase(_veil) : 0f, fadeTo: VeilGrey);
            }
            else
            {
                StampRenderer.DrawDirect(ds, rc, s, offset, n, color, lm, _penQualityLevel);
            }
            return;
        }
        LegacyStrokeRenderer.Draw(ds, rc, s, offset, n, color, lm, _roundStyle, _flatStyle);
    }

    private static bool DrawnAsShapes(PenStroke s) =>
        PenRenderVersion.IsLinePen(s.Pen) || PenRenderVersion.IsPatternPen(s.Pen);


    // =======================================================================
    // Preview rendering (UI-SPEC-V2 1.1) — the radial dial's live scrub preview
    // =======================================================================

    /// <summary>Draws <paramref name="s"/> through the REAL stroke renderer onto
    /// any session. The dial's preview circle goes through here, so what the user
    /// sees while scrubbing is produced by the same code that lays ink on the
    /// page — never a UI ellipse standing in for it.
    ///
    /// <para>§49: <c>layerMul: 1</c>. Every caller hands this a SYNTHETIC stroke
    /// built to show a pen setting, not an element off the page, so it carries
    /// LayerKey 0 by construction - and looking that up would blank the dial's
    /// preview whenever the base layer happened to be hidden.</para></summary>
    /// <remarks>Stage 1 fix round: <paramref name="veil"/> is for a caller that keeps what it draws. The
    /// default (true) is what every caller had; the dial's pen previews are baked ONCE into a cached
    /// bitmap and pass false, or whatever page fade was running at that moment (16.7: an attachment is
    /// selected and the page is going grey) would be frozen into the preview for good.</remarks>
    public void RenderStrokeTo(CanvasDrawingSession ds, ICanvasResourceCreator rc,
        PenStroke s, Vector2 offset = default, bool veil = true) => DrawStroke(ds, rc, s, offset, null, veil: veil, layerMul: 1f);

    /// <summary>The widest this stroke will actually be drawn, in DIP.
    ///
    /// <para>Reference 11.1 item 2. The dial's preview has to choose its radius
    /// BEFORE it draws, and "a hollow circle stroked with the selected pen" is
    /// only hollow if that radius is chosen against the width the renderer is
    /// going to produce. That width is not the pen's size: every pen type maps
    /// size, pressure and stroke DIRECTION to a width differently - a
    /// calligraphy nib swings between 0.2x and 1.95x of it, a brush reaches
    /// 3.3x - so the only honest answer comes from the same function that lays
    /// the ink down.</para></summary>
    public float MaxStrokeWidth(PenStroke s)
    {
        int n = s.Points.Count;
        if (n == 0) return 0f;
        if (PenRenderVersion.UsesStampEngine(s)) return PenRenderVersion.MaxStampWidth(s);
        if (s.Pen == PenType.Highlighter) return s.Size * 2.4f;
        if (s.Pen == PenType.Monoline) return Math.Max(0.6f, s.Size);
        if (s.Pen == PenType.Watercolor)
        {
            float ww = Math.Max(1.5f, s.Size * 2.2f);
            return n == 1 ? ww : ww * 1.5f;
        }
        if (s.Pen == PenType.Pencil || s.Pen == PenType.Crayon)
        {
            float prAvg = 0f;
            for (int i = 0; i < n; i++) prAvg += s.Points[i].Pressure;
            prAvg /= n;
            if (prAvg <= 0.01f) prAvg = 0.5f;
            float sens = s.Sens <= 0.01f ? 1f : s.Sens;
            return s.Pen == PenType.Pencil
                ? Math.Max(0.6f, s.Size * (0.45f + 0.7f * sens * prAvg))
                : Math.Max(1.2f, s.Size * (0.9f + 0.7f * sens * prAvg));
        }
        if (n == 1) return Math.Max(1.2f, SegmentWidth(s, s.Points[0], s.Points[0], 0));
        float max = 0f;
        for (int i = 1; i < n; i++)
            max = Math.Max(max, SegmentWidth(s, s.Points[i - 1], s.Points[i], i));
        return max;
    }

    /// <summary>A perfect circle as a real stroke carrying the LIVE tool state:
    /// pen type, colour, size, opacity and pressure response. Pressure sweeps one
    /// full lobe so the pen's dynamics show, and the points run through the very
    /// same one-pole stabiliser the wet-ink path applies — so dragging Smoothness
    /// changes the preview for the real reason rather than a mimicked one.</summary>
    public PenStroke PreviewCircle(Vector2 centre, float radius, int segments = 200)
    {
        int rv = PenRenderVersion.LatestRv(Pen);
        var s = new PenStroke
        {
            Pen = Pen,
            Color = ColorUtil.ToHex(PenColor),
            Size = PenSize,
            Sens = PenSensitivity,
            Opacity = PenOpacity >= 0.999f ? (float?)null : PenOpacity,
            PressureCurve = EffectivePressureCurve(),
            Rv = rv,
            Seed = rv > 0 ? PenRenderVersion.PreviewSeed : 0,
        };
        var pts = s.Points;
        var smooth = centre + new Vector2(0, -radius);
        float factor = PenStabiliser > 0 ? 1f - PenStabiliser * 0.85f : 1f;
        for (int i = 0; i <= segments; i++)
        {
            double t = i / (double)segments;
            double th = t * Math.PI * 2 - Math.PI / 2;          // start at the top
            var v = centre + new Vector2((float)(radius * Math.Cos(th)), (float)(radius * Math.Sin(th)));
            if (factor < 1f) { smooth += (v - smooth) * factor; v = smooth; }
            float pr = 0.28f + 0.72f * (float)Math.Sin(t * Math.PI);
            pts.Add(new StrokePoint(v.X, v.Y, pr));
        }
        return s;
    }

    // Strokes a single continuous polyline through the points (used for pens that
    // should read as one smooth line rather than a chain of round-capped dots).
    private static void DrawPolyline(CanvasDrawingSession ds, ICanvasResourceCreator rc,
        List<StrokePoint> pts, int n, Vector2 offset, Color color, float width, CanvasStrokeStyle style)
        => LegacyStrokeRenderer.DrawPolyline(ds, rc, pts, n, offset, color, width, style);

    /// <summary>The pressure curve a freshly committed or wet stroke should carry:
    /// the two-control-point response baked to the 6-float form SegmentWidth already
    /// interprets when one is set, otherwise a copy of the raw PenPressureCurve. The
    /// bake keeps per-stroke JSON the same size (library.json is 53 MB).</summary>
    private List<float>? EffectivePressureCurve()
    {
        if (PenPressureResponse != null) return PenPressureResponse.ToLegacyPoints();
        return PenPressureCurve != null ? new List<float>(PenPressureCurve) : null;
    }

    private static float SegmentWidth(PenStroke s, StrokePoint a, StrokePoint b, int index)
        => LegacyStrokeRenderer.SegmentWidth(s, a, b, index);


    // =======================================================================
    // Shapes: recognition, hit-testing, drawing
    // =======================================================================
    private void HoldTick(object? sender, object e)
    {
        // §58.11: the decision is GestureRules.HoldMaySnap (Win2D-free, run by
        // tools/LayerRoundTrip). It IGNORES an oil gesture entirely: an oil
        // stroke is never snapped into a vector shape. Before this, holding
        // still mid-oil-stroke turned _wet into a shape while the brush stayed
        // live, and the lift then committed BOTH the shape and the painted
        // raster (paint v2 design finding O2).
        if (!GestureRules.HoldMaySnap(ShapeRecognition, _gestureTool == ToolType.Pen, _shapeAdjust,
                                      RulerMode, _wet != null && _page != null, OilGestureActive)) return;
        if (Environment.TickCount64 - _lastMoveMs < 620) return;

        var rec = RecognizeShape(_wet!);   // HoldMaySnap required hasWet
        if (rec == null)
        {
            _lastMoveMs = Environment.TickCount64; // don't retry every tick
            return;
        }
        _adjustShape = rec.Value.Shape;
        _adjustConstrain = rec.Value.Constrain;
        _adjustAnchor = FarthestAnchor(_adjustShape, _stablePos);
        _shapeAdjust = true;
        _wet = null;
        // brief settle pulse so the squiggle->shape snap is visibly confirmed
        // instead of an instant silent swap (#anim-roadmap)
        _settleShape = _adjustShape;
        _settleStartMs = Environment.TickCount64;
        _canvas.Invalidate();
    }

    // shape-recognition settle pulse state (drawn on the Win2D canvas, so it's a
    // per-frame ease rather than a XAML Storyboard)
    private ShapeElement? _settleShape;
    private long _settleStartMs;

    private (ShapeElement Shape, bool Constrain)? RecognizeShape(List<StrokePoint> pts)
    {
        if (pts.Count < 8) return null;
        float plen = 0;
        for (int i = 1; i < pts.Count; i++)
            plen += MathF.Sqrt((pts[i].X - pts[i - 1].X) * (pts[i].X - pts[i - 1].X) +
                               (pts[i].Y - pts[i - 1].Y) * (pts[i].Y - pts[i - 1].Y));
        if (plen < 40) return null;

        var a = new Vector2(pts[0].X, pts[0].Y);
        var b = new Vector2(pts[^1].X, pts[^1].Y);

        // ---- straight line ----
        float lineLen = Vector2.Distance(a, b);
        if (lineLen > 30)
        {
            float maxDev = 0;
            foreach (var p in pts)
                maxDev = Math.Max(maxDev, GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), a, b));
            if (maxDev < Math.Max(5f, lineLen * 0.05f))
            {
                var end = b;
                double ang = Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
                double mod = Math.Abs(ang) % 90;
                if (mod < 6 || mod > 84) // snap near-horizontal/vertical
                {
                    if (Math.Abs(b.X - a.X) > Math.Abs(b.Y - a.Y)) end = new Vector2(b.X, a.Y);
                    else end = new Vector2(a.X, b.Y);
                }
                var line = MakeShape(ShapeKind.Line, a.X, a.Y, end.X - a.X, end.Y - a.Y);
                return (line, false);
            }
        }

        // ---- closed shapes ----
        if (Vector2.Distance(a, b) > Math.Max(25f, plen * 0.22f)) return null;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in pts)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        float w = maxX - minX, h = maxY - minY;
        if (w < 22 || h < 22) return null;
        float cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
        float rx = w / 2, ry = h / 2;

        // average radial error from a perfect ellipse (used as the smooth fallback)
        double ellErr = 0;
        foreach (var p in pts)
        {
            float dx = (p.X - cx) / rx, dy = (p.Y - cy) / ry;
            ellErr += Math.Abs(Math.Sqrt(dx * dx + dy * dy) - 1);
        }
        ellErr /= pts.Count;

        // Corner-based classification: distil the stroke to its dominant vertices,
        // then decide by corner count + geometry. This recognises triangles,
        // right-triangles and diamonds, and stops squares becoming circles.
        var poly = new List<Vector2>(pts.Count);
        foreach (var p in pts) poly.Add(new Vector2(p.X, p.Y));
        var corners = DominantCorners(poly, Math.Max(w, h));
        int n = corners.Count;
        bool nearEqual = Math.Abs(w - h) <= 0.18f * Math.Max(w, h);

        void Eq() { if (nearEqual) { float m = Math.Max(w, h); cx = (minX + maxX) / 2; cy = (minY + maxY) / 2; w = h = m; } }

        if (n == 3)
        {
            var kind = HasRightAngle(corners) ? ShapeKind.RightTriangle : ShapeKind.Triangle;
            return (MakeShape(kind, cx - w / 2, cy - h / 2, w, h), false);
        }
        if (n == 4)
        {
            if (IsDiamond(corners, minX, minY, maxX, maxY))
            {
                Eq();
                return (MakeShape(ShapeKind.Diamond, cx - w / 2, cy - h / 2, w, h), nearEqual);
            }
            if (IsAxisRect(corners, minX, minY, maxX, maxY))
            {
                Eq();
                return (MakeShape(ShapeKind.Rect, cx - w / 2, cy - h / 2, w, h), nearEqual);
            }
            // a quad that's neither axis-aligned nor a diamond: treat as ellipse if
            // the outline is smooth, otherwise a rectangle.
            if (ellErr < 0.16) { Eq(); return (MakeShape(ShapeKind.Ellipse, cx - w / 2, cy - h / 2, w, h), nearEqual); }
            Eq();
            return (MakeShape(ShapeKind.Rect, cx - w / 2, cy - h / 2, w, h), nearEqual);
        }
        if (n == 5)
        {
            Eq();
            return (MakeShape(ShapeKind.Pentagon, cx - w / 2, cy - h / 2, w, h), nearEqual);
        }
        if (n == 6)
        {
            Eq();
            return (MakeShape(ShapeKind.Hexagon, cx - w / 2, cy - h / 2, w, h), nearEqual);
        }
        // smooth, many small corners -> ellipse
        if (ellErr < 0.22)
        {
            Eq();
            return (MakeShape(ShapeKind.Ellipse, cx - w / 2, cy - h / 2, w, h), nearEqual);
        }
        return null;
    }

    // ---- corner detection helpers (shape recognition) ----
    private static List<Vector2> DominantCorners(List<Vector2> poly, float size)
    {
        if (poly.Count < 3) return new List<Vector2>(poly);
        Vector2 c = Vector2.Zero;
        foreach (var p in poly) c += p;
        c /= poly.Count;
        // rotate so the path starts at the point farthest from the centroid (a
        // likely true corner) — RDP keeps its endpoints, so this avoids cutting a
        // real corner at the seam.
        int start = 0; float bd = -1;
        for (int i = 0; i < poly.Count; i++)
        {
            float d = Vector2.Distance(poly[i], c);
            if (d > bd) { bd = d; start = i; }
        }
        var rot = new List<Vector2>(poly.Count + 1);
        for (int i = 0; i < poly.Count; i++) rot.Add(poly[(start + i) % poly.Count]);
        rot.Add(rot[0]);

        float eps = Math.Max(7f, size * 0.075f);
        var simp = Rdp(rot, eps);
        if (simp.Count > 1 && Vector2.Distance(simp[0], simp[^1]) < eps) simp.RemoveAt(simp.Count - 1);

        float mergeDist = size * 0.16f;
        var merged = new List<Vector2>();
        foreach (var p in simp)
            if (merged.Count == 0 || Vector2.Distance(merged[^1], p) > mergeDist) merged.Add(p);
        if (merged.Count >= 2 && Vector2.Distance(merged[0], merged[^1]) < mergeDist)
            merged.RemoveAt(merged.Count - 1);
        return merged;
    }

    private static List<Vector2> Rdp(List<Vector2> pts, float eps)
    {
        if (pts.Count < 3) return new List<Vector2>(pts);
        int idx = 0; float dmax = 0;
        for (int i = 1; i < pts.Count - 1; i++)
        {
            float d = GeometryUtil.DistToSegment(pts[i], pts[0], pts[^1]);
            if (d > dmax) { dmax = d; idx = i; }
        }
        if (dmax > eps)
        {
            var left = Rdp(pts.GetRange(0, idx + 1), eps);
            var right = Rdp(pts.GetRange(idx, pts.Count - idx), eps);
            left.RemoveAt(left.Count - 1);
            left.AddRange(right);
            return left;
        }
        return new List<Vector2> { pts[0], pts[^1] };
    }

    private static float AngleDeg(Vector2 a, Vector2 b, Vector2 c)
    {
        var u = a - b; var w = c - b;
        if (u.LengthSquared() < 1e-3f || w.LengthSquared() < 1e-3f) return 180f;
        float dot = Math.Clamp(Vector2.Dot(Vector2.Normalize(u), Vector2.Normalize(w)), -1f, 1f);
        return MathF.Acos(dot) * 180f / MathF.PI;
    }

    private static bool HasRightAngle(List<Vector2> v)
    {
        int n = v.Count;
        for (int i = 0; i < n; i++)
        {
            float ang = AngleDeg(v[(i - 1 + n) % n], v[i], v[(i + 1) % n]);
            if (ang >= 74 && ang <= 106) return true;
        }
        return false;
    }

    private static bool IsDiamond(List<Vector2> v, float minX, float minY, float maxX, float maxY)
    {
        float w = maxX - minX, h = maxY - minY;
        float cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
        float tol = 0.2f * Math.Max(w, h);
        var mids = new[]
        {
            new Vector2(cx, minY), new Vector2(maxX, cy),
            new Vector2(cx, maxY), new Vector2(minX, cy)
        };
        foreach (var m in mids)
            if (!v.Any(p => Vector2.Distance(p, m) <= tol)) return false;
        return true;
    }

    private static bool IsAxisRect(List<Vector2> v, float minX, float minY, float maxX, float maxY)
    {
        float w = maxX - minX, h = maxY - minY;
        float tol = 0.22f * Math.Max(w, h);
        var cor = new[]
        {
            new Vector2(minX, minY), new Vector2(maxX, minY),
            new Vector2(maxX, maxY), new Vector2(minX, maxY)
        };
        foreach (var k in cor)
            if (!v.Any(p => Vector2.Distance(p, k) <= tol)) return false;
        return true;
    }

    private ShapeElement MakeShape(ShapeKind kind, double x, double y, double w, double h) => new()
    {
        Kind = kind,
        X = x, Y = y, W = w, H = h,
        Color = ColorUtil.ToHex(PenColor),
        Size = Math.Max(1.5f, PenSize)
    };

    private static void ResizeShape(ShapeElement s, Vector2 anchor, Vector2 pos, bool constrain, double aspect = 0)
    {
        if (s.Kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            s.X = anchor.X; s.Y = anchor.Y;
            s.W = pos.X - anchor.X; s.H = pos.Y - anchor.Y;
            return;
        }
        double dx = pos.X - anchor.X, dy = pos.Y - anchor.Y;
        if (aspect > 0)
        {
            // images keep their aspect ratio
            double w = Math.Abs(dx);
            double h = w / aspect;
            dx = Math.Sign(dx == 0 ? 1 : dx) * w;
            dy = Math.Sign(dy == 0 ? 1 : dy) * h;
        }
        else if (constrain)
        {
            double m = Math.Max(Math.Abs(dx), Math.Abs(dy));
            dx = Math.Sign(dx == 0 ? 1 : dx) * m;
            dy = Math.Sign(dy == 0 ? 1 : dy) * m;
        }
        s.X = Math.Min(anchor.X, anchor.X + dx);
        s.Y = Math.Min(anchor.Y, anchor.Y + dy);
        s.W = Math.Max(4, Math.Abs(dx));
        s.H = Math.Max(4, Math.Abs(dy));
    }

    private static Vector2 FarthestAnchor(ShapeElement s, Vector2 pos)
    {
        if (s.Kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            var p1 = new Vector2((float)s.X, (float)s.Y);
            var p2 = new Vector2((float)(s.X + s.W), (float)(s.Y + s.H));
            return Vector2.Distance(p1, pos) >= Vector2.Distance(p2, pos) ? p1 : p2;
        }
        var corners = ShapeCorners(s);
        Vector2 best = corners[0];
        float bd = -1;
        foreach (var c in corners)
        {
            float d = Vector2.Distance(c, pos);
            if (d > bd) { bd = d; best = c; }
        }
        return best;
    }

    private static (double X, double Y, double W, double H) Snapshot(ShapeElement s) => (s.X, s.Y, s.W, s.H);

    private static Vector2[] ShapeCorners(ShapeElement s)
    {
        if (s.Kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            return new[]
            {
                new Vector2((float)s.X, (float)s.Y),
                new Vector2((float)(s.X + s.W), (float)(s.Y + s.H))
            };
        }
        return new[]
        {
            new Vector2((float)s.X, (float)s.Y),
            new Vector2((float)(s.X + s.W), (float)s.Y),
            new Vector2((float)s.X, (float)(s.Y + s.H)),
            new Vector2((float)(s.X + s.W), (float)(s.Y + s.H))
        };
    }

    private static Rect ShapeBounds(ShapeElement s)
    {
        double x = Math.Min(s.X, s.X + s.W), y = Math.Min(s.Y, s.Y + s.H);
        double w = Math.Abs(s.W), h = Math.Abs(s.H);
        return new Rect(x - 4, y - 4, w + 8, h + 8);
    }

    // ---- rotation helpers (#20) ----
    private static Vector2 ShapeCenter(ShapeElement s)
    {
        double x = Math.Min(s.X, s.X + s.W), y = Math.Min(s.Y, s.Y + s.H);
        return new Vector2((float)(x + Math.Abs(s.W) / 2), (float)(y + Math.Abs(s.H) / 2));
    }

    private static Vector2 RotatePoint(Vector2 p, Vector2 c, double deg)
    {
        if (Math.Abs(deg) < 0.001) return p;
        double r = deg * Math.PI / 180.0;
        float cos = (float)Math.Cos(r), sin = (float)Math.Sin(r);
        var d = p - c;
        return new Vector2(c.X + d.X * cos - d.Y * sin, c.Y + d.X * sin + d.Y * cos);
    }

    // Same, but about an explicitly frozen centre (used while resizing, #17-batch2).
    private static Vector2 ToShapeLocalAt(ShapeElement s, Vector2 p, Vector2 center)
        => Math.Abs(s.Rotation) < 0.001 ? p : RotatePoint(p, center, -s.Rotation);

    // World point -> the shape's un-rotated local frame (for hit-testing).
    private static Vector2 ToShapeLocal(ShapeElement s, Vector2 p)
        => Math.Abs(s.Rotation) < 0.001 ? p : RotatePoint(p, ShapeCenter(s), -s.Rotation);

    // World position of the rotation handle (above the shape, in rotated space).
    private Vector2 RotateHandlePos(ShapeElement s)
    {
        var bb = ShapeBounds(s);
        var top = new Vector2((float)(bb.Left + bb.Width / 2), (float)bb.Top - 26f / ViewZoom);
        return RotatePoint(top, ShapeCenter(s), s.Rotation);
    }

    private bool HitRotateHandle(ShapeElement s, Vector2 pos, float tol)
        => s.Kind != ShapeKind.Table && Vector2.Distance(RotateHandlePos(s), pos) <= tol + 8f / ViewZoom;

    private static bool OnShapeBody(ShapeElement s, Vector2 pos, float tol)
    {
        var lp = ToShapeLocal(s, pos);
        return ShapeBounds(s).Contains(new Point(lp.X, lp.Y)) || DistToShapeOutline(s, pos) < tol;
    }

    private void BeginRotate(ShapeElement s, Vector2 pos)
    {
        _rotatingShape = true;
        _rotateCenter = ShapeCenter(s);
        _rotateStartShapeDeg = s.Rotation;
        _rotateStartPointerDeg = Math.Atan2(pos.Y - _rotateCenter.Y, pos.X - _rotateCenter.X) * 180.0 / Math.PI;
    }

    // True outline vertices of a polygon shape (used for drawing, hit-testing and
    // vertex resize handles). Bounds are normalised so negative W/H still work.
    private static Vector2[] PolygonVertices(ShapeElement s)
    {
        float x = (float)Math.Min(s.X, s.X + s.W), y = (float)Math.Min(s.Y, s.Y + s.H);
        float w = (float)Math.Abs(s.W), h = (float)Math.Abs(s.H);
        float cx = x + w / 2, cy = y + h / 2;
        switch (s.Kind)
        {
            case ShapeKind.Triangle:
                return new[] { new Vector2(cx, y), new Vector2(x, y + h), new Vector2(x + w, y + h) };
            case ShapeKind.RightTriangle:
                return new[] { new Vector2(x, y), new Vector2(x, y + h), new Vector2(x + w, y + h) };
            case ShapeKind.Diamond:
                return new[] { new Vector2(cx, y), new Vector2(x + w, cy), new Vector2(cx, y + h), new Vector2(x, cy) };
            case ShapeKind.Parallelogram:
            {
                float sx = w * 0.25f;
                return new[] { new Vector2(x + sx, y), new Vector2(x + w, y), new Vector2(x + w - sx, y + h), new Vector2(x, y + h) };
            }
            case ShapeKind.Trapezoid:
            {
                float sx = w * 0.22f;
                return new[] { new Vector2(x + sx, y), new Vector2(x + w - sx, y), new Vector2(x + w, y + h), new Vector2(x, y + h) };
            }
            case ShapeKind.Pentagon: return RegularPoly(cx, cy, w / 2, h / 2, 5, -MathF.PI / 2);
            case ShapeKind.Hexagon: return RegularPoly(cx, cy, w / 2, h / 2, 6, -MathF.PI / 2);
            case ShapeKind.Star: return StarPoly(cx, cy, w / 2, h / 2, 5, -MathF.PI / 2);
            default: // Rect and any bbox-based kind
                return new[] { new Vector2(x, y), new Vector2(x + w, y), new Vector2(x + w, y + h), new Vector2(x, y + h) };
        }
    }

    private static bool IsPolygonKind(ShapeKind k) =>
        k is ShapeKind.Rect or ShapeKind.Triangle or ShapeKind.RightTriangle or ShapeKind.Diamond
          or ShapeKind.Pentagon or ShapeKind.Hexagon or ShapeKind.Star
          or ShapeKind.Parallelogram or ShapeKind.Trapezoid;

    private static Vector2[] RegularPoly(float cx, float cy, float rx, float ry, int n, float start)
    {
        var v = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            float ang = start + i * MathF.PI * 2 / n;
            v[i] = new Vector2(cx + rx * MathF.Cos(ang), cy + ry * MathF.Sin(ang));
        }
        return v;
    }

    private static Vector2[] StarPoly(float cx, float cy, float rx, float ry, int points, float start)
    {
        int n = points * 2;
        var v = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            float ang = start + i * MathF.PI / points;
            float f = (i % 2 == 0) ? 1f : 0.42f;
            v[i] = new Vector2(cx + rx * f * MathF.Cos(ang), cy + ry * f * MathF.Sin(ang));
        }
        return v;
    }

    // Vertices where resize handles are shown (#11): true polygon corners for
    // polygons, the bbox corners for ellipse/image/axes, endpoints for lines.
    private static Vector2[] HandleVertices(ShapeElement s)
    {
        if (s.Kind is ShapeKind.Line or ShapeKind.Arrow) return ShapeCorners(s);
        if (IsPolygonKind(s.Kind)) return PolygonVertices(s);
        return ShapeCorners(s); // ellipse / image / axes -> bbox corners
    }

    private static float PolyOutlineDist(Vector2[] v, Vector2 p)
    {
        float best = float.MaxValue;
        for (int i = 0; i < v.Length; i++)
            best = Math.Min(best, GeometryUtil.DistToSegment(p, v[i], v[(i + 1) % v.Length]));
        return best;
    }

    private static float DistToShapeOutline(ShapeElement s, Vector2 p)
    {
        p = ToShapeLocal(s, p); // hit-test in the shape's un-rotated frame (#20)
        if (IsPolygonKind(s.Kind)) return PolyOutlineDist(PolygonVertices(s), p);
        switch (s.Kind)
        {
            case ShapeKind.Line:
            case ShapeKind.Arrow:
                return GeometryUtil.DistToSegment(p,
                    new Vector2((float)s.X, (float)s.Y),
                    new Vector2((float)(s.X + s.W), (float)(s.Y + s.H)));
            case ShapeKind.Image:
            {
                float rx = (float)Math.Min(s.X, s.X + s.W);
                float ry = (float)Math.Min(s.Y, s.Y + s.H);
                float rw = (float)Math.Abs(s.W);
                float rh = (float)Math.Abs(s.H);
                if (p.X >= rx && p.X <= rx + rw && p.Y >= ry && p.Y <= ry + rh)
                    return 0f;
                var i1 = new Vector2(rx, ry);
                var i2 = new Vector2(rx + rw, ry);
                var i3 = new Vector2(rx + rw, ry + rh);
                var i4 = new Vector2(rx, ry + rh);
                return Math.Min(Math.Min(GeometryUtil.DistToSegment(p, i1, i2), GeometryUtil.DistToSegment(p, i2, i3)),
                                Math.Min(GeometryUtil.DistToSegment(p, i3, i4), GeometryUtil.DistToSegment(p, i4, i1)));
            }
            case ShapeKind.Ellipse:
            {
                float rx = (float)Math.Abs(s.W) / 2, ry = (float)Math.Abs(s.H) / 2;
                if (rx < 1 || ry < 1) return float.MaxValue;
                var c = new Vector2((float)(s.X + s.W / 2), (float)(s.Y + s.H / 2));
                var v = p - c;
                float val = MathF.Sqrt((v.X / rx) * (v.X / rx) + (v.Y / ry) * (v.Y / ry));
                return Math.Abs(val - 1) * Math.Min(rx, ry);
            }
            case ShapeKind.AxesXY:
            {
                var o = new Vector2((float)s.X, (float)(s.Y + s.H));
                return Math.Min(
                    GeometryUtil.DistToSegment(p, o, new Vector2((float)(s.X + s.W), o.Y)),
                    GeometryUtil.DistToSegment(p, o, new Vector2(o.X, (float)s.Y)));
            }
            case ShapeKind.AxesXYZ:
            {
                var o = new Vector2((float)(s.X + s.W / 2), (float)(s.Y + s.H / 2));
                float d1 = GeometryUtil.DistToSegment(p, o, new Vector2((float)(s.X + s.W), o.Y));
                float d2 = GeometryUtil.DistToSegment(p, o, new Vector2(o.X, (float)s.Y));
                float d3 = GeometryUtil.DistToSegment(p, o, new Vector2((float)s.X, (float)(s.Y + s.H)));
                return Math.Min(d1, Math.Min(d2, d3));
            }
            default: // Rect
            {
                var c1 = new Vector2((float)s.X, (float)s.Y);
                var c2 = new Vector2((float)(s.X + s.W), (float)s.Y);
                var c3 = new Vector2((float)(s.X + s.W), (float)(s.Y + s.H));
                var c4 = new Vector2((float)s.X, (float)(s.Y + s.H));
                return Math.Min(Math.Min(GeometryUtil.DistToSegment(p, c1, c2), GeometryUtil.DistToSegment(p, c2, c3)),
                                Math.Min(GeometryUtil.DistToSegment(p, c3, c4), GeometryUtil.DistToSegment(p, c4, c1)));
            }
        }
    }

    private ShapeElement? HitShape(Vector2 pos, float tol)
    {
        if (_page == null) return null;
        var cand = ShapeCandidates(pos.X - tol, pos.Y - tol, pos.X + tol, pos.Y + tol);
        return TopmostShape(s => (cand == null || cand.Contains(s)) &&
                                 DistToShapeOutline(s, pos) <= tol + s.Size);
    }

    // =======================================================================
    // §58.5 — "TOPMOST" IS THE DRAW PLAN READ BACKWARDS.
    //
    // Every pick that answers with ONE element under the pointer asks the same
    // DrawPlan the canvas paints with: of two hits, the one whose step is later
    // is on top, and within one step the later list index is
    // (DrawPlan.IsAbove). A layer the plan does not draw (hidden or 0%, §49.1)
    // has no step, so nothing on it can be picked - it is not on top of
    // anything, it is not there. With one layer every hit of a type shares one
    // step, so the pick is "the last in the list", exactly the backwards walk
    // these loops always made, and they still stop at the first hit.
    // =======================================================================

    /// <summary>The topmost drawn shape satisfying <paramref name="hit"/>:
    /// <see cref="LayerPick.Topmost{T}"/>, so a shape on a layer that draws
    /// nothing is never the answer (§58.10 ruling A). Serves the press grab
    /// (<see cref="HitShape"/>), <see cref="AxesShapeAt"/>,
    /// <see cref="EquationShapeAt"/> and the eyedropper.</summary>
    private ShapeElement? TopmostShape(Func<ShapeElement, bool> hit)
    {
        if (_page == null) return null;
        return LayerPick.Topmost(CurrentDrawPlan(_page), _page.Shapes, DrawStepKind.Shapes,
                                 s => s.LayerKey, null, hit);
    }

    /// <summary>§58.5: true when <paramref name="stroke"/> is painted above
    /// <paramref name="shape"/> BECAUSE ITS LAYER IS HIGHER. Within one layer a
    /// press on a shape has always grabbed the shape even where that layer's own
    /// strokes are drawn over it (shapes then strokes), and 18.5 keeps a layer's
    /// internal behaviour exactly as it was - so only the layer order can hand
    /// the press to the stroke. False on a one-layer page, always.</summary>
    private bool StrokeLayerAbove(PenStroke stroke, ShapeElement shape)
    {
        if (_page == null) return false;
        var plan = CurrentDrawPlan(_page);
        if (plan.LayerCount <= 1) return false;
        return plan.IsDrawn(stroke.LayerKey) &&
               plan.BucketOf(stroke.LayerKey) > plan.BucketOf(shape.LayerKey);
    }

    /// <summary>The shape counterpart of <see cref="StrokeLayerAbove"/>.</summary>
    private bool ShapeLayerAbove(ShapeElement shape, PenStroke stroke)
    {
        if (_page == null) return false;
        var plan = CurrentDrawPlan(_page);
        if (plan.LayerCount <= 1) return false;
        return plan.IsDrawn(shape.LayerKey) &&
               plan.BucketOf(shape.LayerKey) > plan.BucketOf(stroke.LayerKey);
    }

    /// <summary>Returns the resize ANCHOR (opposite corner / other endpoint) if a handle was hit.</summary>
    private static Vector2? HitHandle(ShapeElement s, Vector2 pos, float tol)
    {
        var lp = ToShapeLocal(s, pos); // test handles in the un-rotated frame (#20)
        if (s.Kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            var ep = ShapeCorners(s);
            if (Vector2.Distance(ep[0], lp) <= tol) return ep[1];
            if (Vector2.Distance(ep[1], lp) <= tol) return ep[0];
            return null;
        }
        var bbox = ShapeCorners(s);            // [TL, TR, BL, BR]
        foreach (var hpt in HandleVertices(s)) // true vertices (#11)
        {
            if (Vector2.Distance(hpt, lp) <= tol)
            {
                // resize anchored at the bbox corner farthest from the grabbed
                // vertex — robust for true polygon vertices, not just bbox corners
                int far = 0; float bd = -1;
                for (int i = 0; i < bbox.Length; i++)
                {
                    float d = Vector2.Distance(bbox[i], hpt);
                    if (d > bd) { bd = d; far = i; }
                }
                return bbox[far];
            }
        }
        return null;
    }

    /// <param name="veil">16.7 again — false for the subject and for the grain
    /// passes, which re-enter carrying the already-veiled colour.</param>
    /// <param name="layerMul">§49, and it has the same clone hazard `veil` has.
    /// Null looks the shape's layer up. The GRAIN PASSES below re-enter this
    /// method as clones that carry the multiplier ALREADY BAKED INTO their own
    /// Opacity, so they pass 1 — looking it up again would square the multiplier
    /// on every grainy pen, and a clone's LayerKey would be the base layer's in
    /// any case.</param>
    private void DrawShape(CanvasDrawingSession ds, ShapeElement s, bool veil = true, float? layerMul = null)
    {
        // §49: hidden means nothing is drawn, not a 2% ghost - see DrawStroke.
        float lm = layerMul ?? LayerMultiplier(s.LayerKey);
        if (lm <= 0f) return;

        Matrix3x2 prevT = ds.Transform;
        bool rot = Math.Abs(s.Rotation) > 0.01;
        if (rot)
            ds.Transform = Matrix3x2.CreateRotation((float)(s.Rotation * Math.PI / 180.0), ShapeCenter(s)) * prevT;
        // settle pulse: a freshly recognised shape eases in from a 6% overshoot
        bool settling = ReferenceEquals(s, _settleShape);
        if (settling)
        {
            float t = (Environment.TickCount64 - _settleStartMs) / 200f;
            if (t >= 1f) _settleShape = null;
            else
            {
                float ease = 1f - (1f - t) * (1f - t);           // quad ease-out
                float sc = 1.06f - 0.06f * ease;
                ds.Transform = Matrix3x2.CreateScale(sc, sc, ShapeCenter(s)) * ds.Transform;
                _animRepaint = true;                             // keep animating
            }
        }
        // 11.20 item 16: the shape takes the STYLE of the pen that placed it, not
        // a flat line at its nominal size. Helpers/PenStyle evaluates the stroke
        // renderer's own per-pen treatment at neutral pressure - the same
        // arithmetic solved at a point, because a shape has no pressure samples
        // and no direction to take a nib angle from.
        //
        // Images and tables are exempt: a photograph has no ink of its own, and a
        // table's rules are structure rather than a mark - a highlighter would
        // render one unreadable.
        bool inked = s.Kind is not (ShapeKind.Image or ShapeKind.Table);
        // 16.7's second intercept — the only place a shape's stored colour is
        // parsed for drawing. Same shape as the stroke's: a local in, a local out.
        var color = Veil(ColorUtil.Parse(s.Color), !veil);
        float w = Math.Max(1f, s.Size);
        // The faint offset passes the grainy pens lay beside their core. Held
        // until the core has been drawn, because that is the order the stroke
        // renderer lays them in; the wash's single WIDE pass goes underneath and
        // is drawn immediately.
        List<ShapeElement>? overGrain = null;
        if (inked)
        {
            // §49: the layer's multiplier composes on this local, exactly as it
            // does in DrawStroke, and is therefore already inside every grain
            // pass's Opacity below.
            float op = Math.Clamp((s.Opacity <= 0f ? 1f : s.Opacity) * lm, 0.02f, 1f);
            color.A = (byte)Math.Clamp(PenStyle.Alpha(s.Pen) * op, 1, 255);
            w = PenStyle.Width(s.Pen, Math.Max(1f, s.Size));
            foreach (var g in PenStyle.Grain(s.Pen))
            {
                // Each pass re-enters this method as a MONOLINE clone: monoline's
                // alpha is opaque and PenStyle.Width(Monoline, x) == x, so the
                // pass's own opacity carries the grain's faintness and its size
                // lands exactly on the width factor. Standard-to-monoline means
                // the clone has no grain of its own and cannot recurse twice.
                var pass = new ShapeElement
                {
                    Kind = s.Kind, X = s.X + g.Dx, Y = s.Y + g.Dy, W = s.W, H = s.H,
                    Color = s.Color, Rotation = s.Rotation,
                    Size = Math.Max(0.6f, w * g.WidthK),
                    Pen = PenType.Monoline,
                    Opacity = (g.Alpha / 255f) * op,
                };
                // `veil` has to ride along: the pass is a CLONE and so is not in
                // the selection sets, so it would fade under an exempt subject.
                // §49: layerMul does NOT ride along - `op` above already carries
                // it into pass.Opacity, so looking it up again would square it.
                if (PenStyle.GrainUnderneath(s.Pen)) DrawShape(ds, pass, veil, layerMul: 1f);
                else (overGrain ??= new List<ShapeElement>()).Add(pass);
            }
        }
        else if (lm < 1f)
        {
            // §49: Image and Table are exempt from the pen treatment above, so
            // the multiplier has nowhere to compose into for them. A table's
            // rules are a mark like any other and take it on their alpha; the
            // image cases below take it as a draw opacity, because a photograph
            // has no stored colour to scale.
            color.A = (byte)Math.Clamp(color.A * lm, 0, 255);
        }
        // 75: Dotted and Dashed break the outline up; every other pen draws it whole, as before
        var broken = inked ? ShapePens.OutlineStyle(s.Pen) : null;
        switch (s.Kind)
        {
            case ShapeKind.Line:
                ds.DrawLine((float)s.X, (float)s.Y, (float)(s.X + s.W), (float)(s.Y + s.H), color, w, broken ?? _roundStyle);
                break;
            case ShapeKind.Arrow:
                DrawArrow(ds, new Vector2((float)s.X, (float)s.Y),
                          new Vector2((float)(s.X + s.W), (float)(s.Y + s.H)), color, w, broken);
                break;
            case ShapeKind.Rect when broken != null:
                ds.DrawRectangle(new Rect(s.X, s.Y, Math.Max(1, s.W), Math.Max(1, s.H)), color, w, broken);
                break;
            case ShapeKind.Rect:
                ds.DrawRectangle(new Rect(s.X, s.Y, Math.Max(1, s.W), Math.Max(1, s.H)), color, w);
                break;
            case ShapeKind.Ellipse when broken != null:
                ds.DrawEllipse(
                    new Vector2((float)(s.X + s.W / 2), (float)(s.Y + s.H / 2)),
                    (float)Math.Max(1, s.W) / 2, (float)Math.Max(1, s.H) / 2, color, w, broken);
                break;
            case ShapeKind.Ellipse:
                ds.DrawEllipse(
                    new Vector2((float)(s.X + s.W / 2), (float)(s.Y + s.H / 2)),
                    (float)Math.Max(1, s.W) / 2, (float)Math.Max(1, s.H) / 2, color, w);
                break;
            case ShapeKind.Triangle:
            case ShapeKind.RightTriangle:
            case ShapeKind.Diamond:
            case ShapeKind.Pentagon:
            case ShapeKind.Hexagon:
            case ShapeKind.Star:
            case ShapeKind.Parallelogram:
            case ShapeKind.Trapezoid:
                DrawPolygon(ds, PolygonVertices(s), color, w, broken);
                break;
            case ShapeKind.Image:
            {
                var r = new Rect(s.X, s.Y, Math.Max(1, s.W), Math.Max(1, s.H));
                if (s.ImagePath != null && _bitmaps.TryGetValue(s.ImagePath, out var bmp) && bmp != null)
                {
                    // equations stay readable when the page flips light/dark:
                    // if the equation ink matches the page brightness, invert
                    // RGB at draw time — alpha (transparent bg) untouched (#eq)
                    if (s.EquationLatex != null && _page != null &&
                        ColorUtil.IsDark(ColorUtil.Parse(_page.Background)) == EquationInkIsDark(s.ImagePath, bmp))
                    {
                        using var inv = new Microsoft.Graphics.Canvas.Effects.ColorMatrixEffect
                        {
                            Source = bmp,
                            ColorMatrix = new Microsoft.Graphics.Canvas.Effects.Matrix5x4
                            {
                                M11 = -1, M22 = -1, M33 = -1, M44 = 1,
                                M51 = 1, M52 = 1, M53 = 1, M54 = 0
                            }
                        };
                        // §49: the layer multiplier as a DRAW opacity. The
                        // bitmap is not touched - this is the same promise the
                        // veil's composite below makes, one frame only.
                        ds.DrawImage(inv, r, new Rect(0, 0, bmp.Size.Width, bmp.Size.Height), lm);
                    }
                    else
                    {
                        ds.DrawImage(bmp, r, new Rect(0, 0, bmp.Size.Width, bmp.Size.Height), lm);
                    }
                }
                else
                {
                    ds.DrawRectangle(r, Color.FromArgb((byte)Math.Clamp(130 * lm, 0, 255), 128, 128, 128),
                                     1.5f, _dashStyle);
                    if (s.ImagePath != null) RequestBitmap(s.ImagePath);
                }
                // 16.7 for an attachment that is NOT the subject. A photograph
                // has no stored colour to intercept, so the fade is composited
                // over the pixels instead - which is the same lerp toward
                // #8E8E8E the other two intercepts perform, done after the fact
                // because an opaque image fills its own rectangle exactly. The
                // bitmap is untouched; only this frame is.
                if (veil && Veiling)
                    ds.FillRectangle(r, Color.FromArgb(
                        (byte)Math.Clamp(255 * Motion.FadeEase(_veil), 0, 255),
                        VeilGrey.R, VeilGrey.G, VeilGrey.B));
                break;
            }
            case ShapeKind.Table:
            {
                var r = new Rect(s.X, s.Y, Math.Max(1, s.W), Math.Max(1, s.H));
                ds.DrawRectangle(r, color, w);
                float inner = Math.Max(1f, w * 0.75f);
                var cw = TableColWidths(s);
                var rh = TableRowHeights(s);

                double[] px = new double[cw.Length + 1];
                for (int i = 0; i < cw.Length; i++) px[i + 1] = px[i] + cw[i];
                double[] py = new double[rh.Length + 1];
                for (int i = 0; i < rh.Length; i++) py[i + 1] = py[i] + rh[i];

                var cellMap = new TextElement[rh.Length, cw.Length];
                if (_page == null) break;   // draw is only reachable with a page, but be safe
                foreach (var t in _page.Texts)
                {
                    if (t.TableId != s.Id) continue;
                    int col = Math.Clamp(t.TableCol, 0, cw.Length - 1);
                    int row = Math.Clamp(t.TableRow, 0, rh.Length - 1);
                    int colSpan = Math.Clamp(t.CellColSpan, 1, cw.Length - col);
                    int rowSpan = Math.Clamp(t.CellRowSpan, 1, rh.Length - row);

                    for (int dr = 0; dr < rowSpan; dr++)
                        for (int dc = 0; dc < colSpan; dc++)
                            cellMap[row + dr, col + dc] = t;
                }

                for (int row = 0; row < rh.Length; row++)
                {
                    for (int col = 0; col < cw.Length; col++)
                    {
                        var t = cellMap[row, col];
                        if (t != null && (t.TableRow != row || t.TableCol != col)) continue;

                        int colSpan = t != null ? Math.Clamp(t.CellColSpan, 1, cw.Length - col) : 1;
                        int rowSpan = t != null ? Math.Clamp(t.CellRowSpan, 1, rh.Length - row) : 1;

                        double cellX = s.X + px[col];
                        double cellY = s.Y + py[row];
                        double cellW = px[col + colSpan] - px[col];
                        double cellH = py[row + rowSpan] - py[row];
                        var cellRect = new Rect(cellX, cellY, cellW, cellH);

                        if (t != null && !string.IsNullOrEmpty(t.FillColor))
                        {
                            ds.FillRectangle(cellRect, ColorUtil.Parse(t.FillColor));
                        }
                        else if (s.HeaderRow && row == 0)
                        {
                            ds.FillRectangle(cellRect, Color.FromArgb(40, Accent.R, Accent.G, Accent.B));
                        }
                        if (t != null && _selTexts.Contains(t))
                        {
                            ds.FillRectangle(cellRect, Color.FromArgb(55, Accent.R, Accent.G, Accent.B));
                        }

                        var bColor = (t != null && !string.IsNullOrEmpty(t.BorderColor)) ? ColorUtil.Parse(t.BorderColor) : color;
                        var bWidth = (t != null && t.BorderWidth.HasValue) ? t.BorderWidth.Value : inner;

                        if (col + colSpan < cw.Length)
                        {
                            ds.DrawLine((float)(cellX + cellW), (float)cellY, (float)(cellX + cellW), (float)(cellY + cellH), bColor, bWidth);
                        }
                        if (row + rowSpan < rh.Length)
                        {
                            ds.DrawLine((float)cellX, (float)(cellY + cellH), (float)(cellX + cellW), (float)(cellY + cellH), bColor, bWidth);
                        }
                    }
                }
                break;
            }
            case ShapeKind.AxesXY:
            {
                var o = new Vector2((float)s.X, (float)(s.Y + s.H));
                DrawArrow(ds, o, new Vector2((float)(s.X + s.W), o.Y), color, w);
                DrawArrow(ds, o, new Vector2(o.X, (float)s.Y), color, w);
                ds.DrawText(s.AxisLabelX ?? "x", new Vector2((float)(s.X + s.W) - 4, o.Y + 6), color, _labelFormat);
                ds.DrawText(s.AxisLabelY ?? "y", new Vector2(o.X - 18, (float)s.Y - 4), color, _labelFormat);
                break;
            }
            case ShapeKind.AxesXYZ:
            {
                var o = new Vector2((float)(s.X + s.W / 2), (float)(s.Y + s.H / 2));
                DrawArrow(ds, o, new Vector2((float)(s.X + s.W), o.Y), color, w);
                DrawArrow(ds, o, new Vector2(o.X, (float)s.Y), color, w);
                DrawArrow(ds, o, new Vector2((float)s.X, (float)(s.Y + s.H)), color, w);
                ds.DrawText(s.AxisLabelX ?? "x", new Vector2((float)(s.X + s.W) - 2, o.Y + 4), color, _labelFormat);
                ds.DrawText(s.AxisLabelY ?? "y", new Vector2(o.X + 8, (float)s.Y - 4), color, _labelFormat);
                ds.DrawText(s.AxisLabelZ ?? "z", new Vector2((float)s.X - 2, (float)(s.Y + s.H) + 2), color, _labelFormat);
                break;
            }
        }
        // The pencil's and the crayon's grain, laid over the core exactly as the
        // stroke renderer lays it. Inside the rotate/settle transform, so a
        // rotated shape's grain rotates with it.
        if (overGrain != null)
            foreach (var pass in overGrain) DrawShape(ds, pass, veil, layerMul: 1f);   // §49: already baked in
        if (rot || settling) ds.Transform = prevT;   // settle pulse also bends the transform
    }

    private void DrawPolygon(CanvasDrawingSession ds, Vector2[] v, Color color, float w, CanvasStrokeStyle? broken = null)
    {
        if (v.Length < 2) return;
        if (broken != null)
        {
            // one outline, so that the dashes run round the corners
            using var outline = CanvasGeometry.CreatePolygon(ds, v);
            ds.DrawGeometry(outline, color, w, broken);
            return;
        }
        for (int i = 0; i < v.Length; i++)
            ds.DrawLine(v[i], v[(i + 1) % v.Length], color, w, _roundStyle);
    }

    private void DrawArrow(CanvasDrawingSession ds, Vector2 a, Vector2 b, Color color, float w, CanvasStrokeStyle? broken = null)
    {
        ds.DrawLine(a, b, color, w, broken ?? _roundStyle);
        var dir = b - a;
        float len = dir.Length();
        if (len < 1) return;
        dir /= len;
        float hs = Math.Max(9f, w * 3.2f);
        var perp = new Vector2(-dir.Y, dir.X);
        ds.DrawLine(b, b - dir * hs + perp * hs * 0.5f, color, w, _roundStyle);
        ds.DrawLine(b, b - dir * hs - perp * hs * 0.5f, color, w, _roundStyle);
    }

    /// <summary>17.8, asked of ONE shape: has <see cref="SelectionChrome"/>
    /// already put a mark on every point this shape's square handles mark?
    ///
    /// <para>This is the question that decides whether removing the squares is a
    /// de-duplication or a deletion, and it is asked geometrically rather than
    /// assumed. The chrome draws four hollow circles on the four corners of
    /// <see cref="SubjectBoundsWorld"/>, which for a single active shape is
    /// <see cref="ShapeBounds"/>. So the squares are redundant exactly when
    /// <see cref="HandleVertices"/> IS those four corners:</para>
    ///
    /// <list type="bullet">
    /// <item>an image, an ellipse, a rectangle, axes - handles are the bbox
    /// corners, so every square has a circle on it. REDUNDANT.</item>
    /// <item>a line or an arrow - two handles, at the two ENDPOINTS. A circle on
    /// the bounding box's corners does not mark either of them.</item>
    /// <item>a polygon - handles are the true vertices (#11). A triangle's apex
    /// is not a corner of its bounding box.</item>
    /// <item>ANY rotated shape - the handles turn with it and the chrome's
    /// rectangle does not, so the circles land somewhere the grips are not.</item>
    /// </list>
    ///
    /// <para>In the first case the square is a second mark on a marked point and
    /// 17.8 removes it. In the others it is the ONLY mark on a live grip, and
    /// removing it would hide a gesture rather than tidy a duplicate.</para></summary>
    private static bool ChromeAlreadyMarksHandles(ShapeElement s)
    {
        if (Math.Abs(s.Rotation) > 0.001) return false;
        var handles = HandleVertices(s);
        var corners = ShapeCorners(s);
        if (handles.Length != corners.Length) return false;
        for (int i = 0; i < handles.Length; i++)
            if (Vector2.Distance(handles[i], corners[i]) > 0.001f) return false;
        // Line and Arrow report two "corners" that are the endpoints, not a box.
        return s.Kind is not (ShapeKind.Line or ShapeKind.Arrow);
    }

    private void DrawShapeSelection(CanvasDrawingSession ds, ShapeElement s, Color accent, float uiScale)
    {
        var c = ShapeCenter(s);
        var bb = ShapeBounds(s);

        // 17.8 ON THE SINGLE-ACTIVE-SHAPE PATH, which it had reached in comment
        // only. The multi-selection lost its tint, its dashed box and its white
        // corner squares; this path kept all of the second two, and a visual pass
        // on the built app found an attachment wearing BOTH chromes at once -
        // squares sitting on SelectionChrome's circles, a dashed box drawn on
        // ShapeBounds while the chrome framed the very same rectangle. That is
        // the doubling 17.8's own comment claims to have removed.
        //
        // THE DASHED BOX GOES, unconditionally: SubjectBoundsWorld for an active
        // shape IS ShapeBounds(s), so this line was tracing the chrome's own
        // rectangle. 17.8: "only the edges remain - the corner circles and the
        // full-canvas guides. No tinted rectangle, no dashed box."
        //
        // THE SQUARES GO WHERE THE CIRCLES STAND ON THEM, and only there - see
        // ChromeAlreadyMarksHandles. This is the one place care is owed, because
        // the squares are NOT decoration: HitHandle hit-tests HandleVertices(s)
        // to start a resize, so they are the visible affordance for a real
        // gesture.
        //
        // The HIT REGION IS UNTOUCHED EITHER WAY. HitHandle computes from the
        // model and never consults a draw call, so nothing below can widen or
        // narrow it. (The corner-drag the earlier note pointed at,
        // TryBeginSelectionScale over SelCorners(), is a different gesture on a
        // different path - it returns immediately unless HasMultiSelection, so it
        // never sees an active shape at all and is not in question here.)
        if (!ChromeAlreadyMarksHandles(s))
        {
            float hs = 5.5f / ViewZoom;
            foreach (var v in HandleVertices(s))
            {
                var p = RotatePoint(v, c, s.Rotation);
                ds.FillRectangle(new Rect(p.X - hs, p.Y - hs, hs * 2, hs * 2), Colors.White);
                ds.DrawRectangle(new Rect(p.X - hs, p.Y - hs, hs * 2, hs * 2), accent, uiScale);
            }
        }

        if (s.Kind != ShapeKind.Table)
        {
            // rotation handle (small circle on a stem above the shape)
            var topMid = RotatePoint(new Vector2((float)(bb.Left + bb.Width / 2), (float)bb.Top), c, s.Rotation);
            var rh = RotateHandlePos(s);
            ds.DrawLine(topMid, rh, accent, uiScale);
            ds.FillCircle(rh, 6f / ViewZoom, Colors.White);
            ds.DrawCircle(rh, 6f / ViewZoom, accent, uiScale);
        }
    }

    /// <summary>§59.6: the control has a device and is in the tree - the
    /// only state in which a bitmap can be made for it or a repaint asked of it.</summary>
    private bool CanvasReady
    {
        get
        {
            try { return _canvas.IsLoaded && _canvas.Device != null; }
            catch { return false; }
        }
    }

    /// <summary>§59.6 (TODO 8.23): loads an image the draw found missing. The
    /// decisions are <see cref="BitmapLoadGate"/>'s. The old version called
    /// <c>_canvas.Invalidate()</c> outside its try, in an <c>async void</c>:
    /// when that threw at launch (run 26, <c>crash.log</c>) the exception went
    /// to <c>App.UnhandledException</c> and the repaint that would have drawn
    /// the just-loaded image was lost. Now nothing can leave this method, and
    /// the repaint is owed until it goes through.</summary>
    private async void RequestBitmap(string path)
    {
        int generation = _deviceGeneration;
        // Called from INSIDE the draw handler, so nothing here may Invalidate
        // synchronously (§27.1: that re-enters the handler). WaitForDevice's
        // repaint is paid by OnCanvasDeviceReady.
        if (_bitmapGate.Request(path, _bitmaps.ContainsKey(path), CanvasReady, generation)
            != BitmapLoadGate.Start.Load)
            return;
        CanvasBitmap? b = null;
        bool ok = false;
        try
        {
            b = await CanvasBitmap.LoadAsync(_canvas, path);
            ok = true;
        }
        catch { }
        try
        {
            switch (_bitmapGate.Finished(path, ok, CanvasReady, _deviceGeneration))
            {
                case BitmapLoadGate.Outcome.Keep:
                    _bitmaps[path] = b;
                    break;
                case BitmapLoadGate.Outcome.KeepFailure:
                    _bitmaps[path] = null;   // the FILE failed on a live device
                    break;
                default:
                    b?.Dispose();            // made on a device that is gone: ask again later
                    break;
            }
        }
        catch { }
        // Through the dispatcher, never inline: if the load completed
        // synchronously this continuation is still inside the draw handler,
        // and an Invalidate there re-enters it (§27.1) - one candidate for the
        // E_FAIL run 26 logged, not an established one (§59.6).
        try { DispatcherQueue.TryEnqueue(RepaintIfOwed); } catch { }
    }

    /// <summary>§59.6 / §59.14: pays an owed repaint if the control can take
    /// one now, and never throws. A failed Invalidate is retried until it goes
    /// through - every 100 ms for the first 20 attempts, then every second
    /// (<see cref="BitmapLoadGate.RetryDelayMs"/>) - and the next ready moment
    /// (a new device, the control loading; both call this) pays it too. Round 1
    /// gave up after about 2 s and logged every attempt; now a run of failures
    /// writes ONE crash.log line, at its first failure.</summary>
    private void RepaintIfOwed()
    {
        // Not ready: the debt stands, and the next ready moment (CreateResources
        // or Loaded, through OnCanvasDeviceReady) pays it - no timer runs
        // against a control that is out of the tree or has no device.
        if (!_bitmapGate.TakeRepaint(CanvasReady)) return;
        try
        {
            _canvas.Invalidate();
            _bitmapGate.RepaintDone();
        }
        catch (Exception ex)
        {
            if (_bitmapGate.RepaintFailed())
            {
                try
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(LibraryStore.Dir, "crash.log"),
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] image repaint deferred (retrying until drawn; " +
                        $"logged once): {DescribeRenderFailure(ex)}" + Environment.NewLine);
                }
                catch { }
            }
            ScheduleRepaintRetry();
        }
    }

    /// <summary>§59.14: one retry of an owed repaint after the gate's current
    /// delay. The timer is one-shot and re-armed by each failure.</summary>
    private void ScheduleRepaintRetry()
    {
        try
        {
            if (_repaintRetry == null)
            {
                _repaintRetry = DispatcherQueue.CreateTimer();
                _repaintRetry.IsRepeating = false;
                _repaintRetry.Tick += (_, _) => RepaintIfOwed();
            }
            _repaintRetry.Stop();
            _repaintRetry.Interval = TimeSpan.FromMilliseconds(_bitmapGate.RetryDelayMs);
            _repaintRetry.Start();
        }
        catch { }
    }

    /// <summary>§59.6: the control has (or has again) a device. A device other
    /// than the one the cached bitmaps were made on - Win2D's NewDevice after a
    /// loss, or a fresh device after the control was taken out of the tree and
    /// put back - makes every cached bitmap unusable: they are dropped and
    /// reloaded by the next draw, which this asks for.</summary>
    private void OnCanvasDeviceReady()
    {
        CanvasDevice? now = null;
        try { now = _canvas.Device; } catch { }
        if (now != null && _lastDevice != null && !ReferenceEquals(now, _lastDevice))
        {
            _deviceGeneration++;
            StampAtlas.Invalidate(_lastDevice);
            _strokeCache.Clear();
            _wetStamp.Dispose();
            GrainField.Invalidate(_lastDevice);
            ShapePens.Invalidate(_lastDevice);
            foreach (var bmp in _bitmaps.Values)
            {
                try { bmp?.Dispose(); } catch { }
            }
            _bitmaps.Clear();
            _bitmapGate.DeviceReplaced();
        }
        if (now != null) _lastDevice = now;
        try { DispatcherQueue.TryEnqueue(RepaintIfOwed); } catch { }
        WarmPen();
    }

    /// <summary>80: a grain pen that is still the one in hand a moment later has its grain made ready.</summary>
    private async void WarmPen()
    {
        try
        {
            var pen = _pen;
            if (PenLooks.Default(pen)?.Grain is not { } grain) return;
            await Task.Delay(300);
            if (_pen == pen && _canvas.Device is { } device) await GrainField.WarmUp(device, grain);
        }
        catch { }
    }

    /// <summary>False when §58.11 R1 refused it (the active layer draws
    /// nothing); a pending caret is then left where it was.</summary>
    public bool InsertImage(string path, double pixelW, double pixelH, string? equationLatex = null)
    {
        if (_page == null) return false;
        if (!CanCreateOnActiveLayer()) return false;   // §58.11 R1: images and equations
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        double scale = Math.Min(1.0, 520.0 / Math.Max(1, Math.Max(pixelW, pixelH)));
        double w = Math.Max(48, pixelW * scale), h = Math.Max(48, pixelH * scale);
        // With a blinking caret: the image's TOP-LEFT sits on the caret.
        // Otherwise it lands centred on the screen.
        bool atCaret = _pendingTextPos.HasValue;
        var c = _pendingTextPos ?? ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));
        CancelPendingText();
        var s = new ShapeElement
        {
            Kind = ShapeKind.Image,
            ImagePath = path,
            EquationLatex = equationLatex,
            // An image lands where it was dropped, negative coordinates included.
            // It used to be clamped to (44, 104) to stay out of
            // NormalizeContent's trigger zone; with 16.1's infinite canvas that
            // migration is gone, and the clamp with it - it would otherwise fling
            // an image across the page whenever the user was panned above or left
            // of the origin, which is now somewhere they can be.
            X = atCaret ? c.X : c.X - w / 2,
            Y = atCaret ? c.Y : c.Y - h / 2,
            W = w,
            H = h,
            Size = 0,
            LayerKey = ActiveLayerKey,   // 18.9 seam 5
        };
        PushAction(new AddShapeAction(s), _page);
        _activeShape = s;
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }

    /// <summary>[[Note Name]] links found in the text box under the world point,
    /// in document order (#31-batch2). Empty when there is no text box there.</summary>
    public IReadOnlyList<string> TextLinksAt(Vector2 pos)
    {
        if (_page == null) return Array.Empty<string>();
        FlushTextsGuarded();
        foreach (var (id, ui) in _textUi)
        {
            double l = Canvas.GetLeft(ui.Container), tp = Canvas.GetTop(ui.Container);
            double w = ui.Container.ActualWidth, h = ui.Container.ActualHeight;
            if (pos.X < l || pos.X > l + w || pos.Y < tp || pos.Y > tp + h) continue;
            var model = _page.Texts.FirstOrDefault(t => t.Id == id);
            if (model == null || string.IsNullOrEmpty(model.Rtf)) continue;
            var plain = RtfToPlainText(model.Rtf, out _, out _);
            return System.Text.RegularExpressions.Regex
                .Matches(plain, @"\[\[([^\[\]\r\n]{1,64})\]\]")
                .Select(m => m.Groups[1].Value.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        return Array.Empty<string>();
    }

    /// <summary>Topmost axes shape whose bounds contain the world point (#28-batch2).</summary>
    public ShapeElement? AxesShapeAt(Vector2 pos)
    {
        // §58.5: topmost by the draw plan.
        return TopmostShape(s =>
        {
            if (s.Kind is not (ShapeKind.AxesXY or ShapeKind.AxesXYZ)) return false;
            var b = ShapeBounds(s);
            return pos.X >= b.Left && pos.X <= b.Right && pos.Y >= b.Top && pos.Y <= b.Bottom;
        });
    }

    /// <summary>Topmost equation image whose bounds contain the world point (#27-batch2).</summary>
    public ShapeElement? EquationShapeAt(Vector2 pos)
    {
        // §58.5: topmost by the draw plan.
        return TopmostShape(s =>
        {
            if (s.Kind != ShapeKind.Image || s.EquationLatex == null) return false;
            var b = ShapeBounds(s);
            return pos.X >= b.Left && pos.X <= b.Right && pos.Y >= b.Top && pos.Y <= b.Bottom;
        });
    }

    /// <summary>Swaps an equation image for a re-rendered one in place, keeping
    /// its position and on-page width (#27-batch2).</summary>
    /// <summary>CONCEPTS-REF 16.2's paperclip: point the selected attachment at
    /// a different file.
    ///
    /// <para>The rectangle the user placed is kept - same X, Y and W - and only
    /// the height follows the new file's aspect, so a replacement lands where the
    /// old picture was rather than being re-inserted centred and re-fitted.</para>
    ///
    /// <para>Refuses on a LOCKED attachment, on the same rule the waste bin and
    /// the flips follow: a lock that stops a drag but not a swap is not a
    /// lock.</para></summary>
    public void ReplaceAttachmentImage(ShapeElement s, string path, double pixelW, double pixelH)
    {
        if (_page == null || !_page.Shapes.Contains(s) || s.Kind != ShapeKind.Image) return;
        if (s.Locked || string.IsNullOrEmpty(path)) return;
        double h = Math.Max(24, Math.Abs(s.W) * (pixelH / Math.Max(1, pixelW)));
        PushAction(new ReplaceImageAction(s, path, s.H < 0 ? -h : h), _page);
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        // The bounds moved, so the guides, the corner circles and both plates have
        // to be told - and that is one call, because every route into the selection
        // presentation goes through the same publish.
        PublishSelection();
    }

    public bool UpdateEquationImage(ShapeElement s, string path, double pixW, double pixH, string latex)
    {
        if (_page == null || !_page.Shapes.Contains(s)) return false;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        s.ImagePath = path;
        s.EquationLatex = latex;
        s.H = Math.Max(24, Math.Abs(s.W) * (pixH / Math.Max(1, pixW)));
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }

    private bool FocusTextAt(Vector2 pos)
    {
        foreach (var (id, ui) in _textUi)
        {
            double l = Canvas.GetLeft(ui.Container), tp = Canvas.GetTop(ui.Container);
            double w = ui.Container.ActualWidth, h = ui.Container.ActualHeight;
            // 17.11a: Canvas.Left/Top and ActualWidth/Height describe the box
            // BEFORE its RenderTransform, so a rotated box was tested against a
            // rectangle it is no longer sitting in - a tap inside a tilted box
            // fell through to the canvas and started a lasso. Bring the probe
            // into the box's own frame instead of trying to turn the box.
            var probe = pos;
            double rot = _page?.Texts.FirstOrDefault(x => x.Id == id)?.Rotation ?? 0;
            if (Math.Abs(rot) > 0.01)
                probe = RotatePoint(pos, new Vector2((float)(l + w / 2), (float)(tp + h / 2)), -rot);
            if (probe.X >= l && probe.X <= l + w && probe.Y >= tp && probe.Y <= tp + h)
            {
                ui.Box.Focus(FocusState.Pointer);
                // 78.1: this box becomes the one the format bar edits whether or not the focus
                // took, so it is reached HERE. Leaving that to GotFocus meant a box whose focus
                // failed had no baseline, and FlushTexts passes over a box nothing has reached.
                NoteTextReached(id, ui.Box);
                ActiveTextBox = ui.Box;
                ActiveTextChanged?.Invoke(ui.Box);
                // caret lands at the TAP, not at position 0 (B4) — matters most
                // for tall table cells whose empty lower half is now tappable
                var cellT = _page?.Texts.FirstOrDefault(x => x.Id == id);
                // (skip rotated tables: the world→box-local mapping below assumes no rotation)
                if (cellT?.TableId is Guid tid &&
                    Math.Abs(_page?.Shapes.FirstOrDefault(sh => sh.Id == tid)?.Rotation ?? 0) < 0.01)
                {
                    var box = ui.Box;
                    // box-local coordinates: the container sits at (l, tp) in the
                    // text layer (world space) and the cell grip has zero height
                    var local = new Point(pos.X - l, pos.Y - tp);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        try
                        {
                            box.Document.Selection.SetPoint(local, PointOptions.ClientCoordinates, false);
                        }
                        catch
                        {
                            try
                            {
                                var rng = box.Document.GetRangeFromPoint(local, PointOptions.ClientCoordinates);
                                box.Document.Selection.SetRange(rng.StartPosition, rng.StartPosition);
                            }
                            catch { }
                        }
                    });
                }
                return true;
            }
        }
        return false;
    }

    /// <summary>False when §58.11 R1 refused it (the active layer draws
    /// nothing).</summary>
    public bool InsertShape(ShapeKind kind, bool equalDims)
    {
        if (_page == null) return false;
        if (!CanCreateOnActiveLayer()) return false;   // §58.11 R1: every shape kind, axes included
        var c = ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));
        double w = 240, h = 160;
        switch (kind)
        {
            case ShapeKind.Line: w = 240; h = 0; break;
            case ShapeKind.Arrow: w = 240; h = 0; break;
            case ShapeKind.Rect: if (equalDims) { w = h = 170; } break;
            case ShapeKind.Ellipse: if (equalDims) { w = h = 170; } break;
            case ShapeKind.Triangle: w = 210; h = 180; break;
            case ShapeKind.RightTriangle: w = 200; h = 190; break;
            case ShapeKind.Diamond: w = h = 190; break;
            case ShapeKind.Pentagon: w = h = 200; break;
            case ShapeKind.Hexagon: w = h = 200; break;
            case ShapeKind.Star: w = h = 210; break;
            case ShapeKind.Parallelogram: w = 250; h = 150; break;
            case ShapeKind.Trapezoid: w = 250; h = 150; break;
            case ShapeKind.AxesXY: w = 280; h = 210; break;
            case ShapeKind.AxesXYZ: w = 240; h = 240; break;
        }
        // CONCEPTS-REF 11.20 item 16 - a placed shape is drawn WITH THE ACTIVE
        // PEN: its colour and size, as before, and now its STYLE and OPACITY too,
        // so putting a shape down looks like the user drew it with whatever pen
        // is in their hand.
        var s = new ShapeElement
        {
            Kind = kind,
            Color = ColorUtil.ToHex(PenColor),
            Size = Math.Max(2f, PenSize * 0.9f),
            Pen = Pen,
            Opacity = PenOpacity,
            LayerKey = ActiveLayerKey,   // 18.9 seam 5
        };
        if (kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            s.X = c.X - w / 2; s.Y = c.Y; s.W = w; s.H = 0;
        }
        else
        {
            s.X = c.X - w / 2; s.Y = c.Y - h / 2; s.W = w; s.H = h;
        }
        PushAction(new AddShapeAction(s), _page);
        _activeShape = s;
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }

    // =======================================================================
    // Text elements
    // =======================================================================

    /// <summary>Tap with the Text tool: blink a caret here; the box is created
    /// lazily once the user types (or an image is pasted onto it).</summary>
    private void SetPendingText(Vector2 worldPos)
    {
        if (_page == null) return;
        _pendingTextPos = worldPos;
        _caretOn = true;
        _caretTimer.Start();
        IsTabStop = true;                  // so we receive the first character
        Focus(FocusState.Programmatic);
        _canvas.Invalidate();
    }

    private void CancelPendingText()
    {
        if (_pendingTextPos == null) return;
        _pendingTextPos = null;
        _caretOn = false;
        _caretTimer.Stop();
        IsTabStop = false;
        _canvas.Invalidate();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_pendingTextPos != null && e.Key == Windows.System.VirtualKey.Escape)
        {
            CancelPendingText();
            e.Handled = true;
        }
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
    {
        if (_pendingTextPos == null || _page == null) return;
        char c = args.Character;
        if (char.IsControl(c)) return;     // ignore Enter / Tab / Backspace etc.
        var at = _pendingTextPos.Value;
        CancelPendingText();
        SpawnTextBox(at, c.ToString());
        args.Handled = true;
    }

    private RichEditBox? SpawnTextBox(Vector2 worldPos, string? initial)
    {
        if (_page == null) return null;
        // §58.11 R1: typing after a caret (OnCharacterReceived) and
        // MaterializePendingText (dictation, paste into a caret) both come
        // here. Until now a visible, focused, typeable box appeared on a layer
        // that draws nothing. Refused: no box, no action, one message.
        if (!CanCreateOnActiveLayer()) return null;
        FlushTextsGuarded(); // save other boxes' live edits before adding a new one
        // 25.5: a new box is created in the remembered text colour. Null leaves
        // it following the page's ink, which is what every box did before 25.
        var t = new TextElement
        {
            X = worldPos.X - 4, Y = worldPos.Y - 10, AutoWidth = true,
            TextColor = PendingTextColor,
            LayerKey = ActiveLayerKey,   // 18.9 seam 5
        };
        PushAction(new AddTextAction(t), _page);
        _textMadeThisVisit.Add(t.Id);   // round 8 (59.61): a release may discard it if it ends empty
        BuildTextUi(t); // add ONLY the new box so existing boxes keep their formatting
        if (_textUi.TryGetValue(t.Id, out var ui))
        {
            ui.Box.Focus(FocusState.Programmatic);
            // Honour the chosen default font + size for the first characters typed.
            try { var cf = ui.Box.Document.Selection.CharacterFormat; cf.Name = PendingFontFamily; cf.Size = PendingFontSize; } catch { }
            if (!string.IsNullOrEmpty(initial))
                try { ui.Box.Document.Selection.TypeText(initial); } catch { }
            ContentChanged?.Invoke();
            return ui.Box;
        }
        ContentChanged?.Invoke();
        return null;
    }

    // Per-bubble width-growth scratch state: cached max-run font size (C1),
    // keystroke counter for cache refresh, and the shrink-debounce timer (C3).
    // Lives in the BuildTextUi closure alongside the box it sizes.
    private sealed class BubbleSizeState
    {
        public float MaxRunPx;                 // cached max run font size, PIXELS
        public int Keystrokes;                 // keystrokes since last cache refresh
        public int LastLen = -1;               // doc length at the previous TextChanged
        public Microsoft.UI.Dispatching.DispatcherQueueTimer? ShrinkTimer;
        public double PendingShrinkW = -1;     // width the debounced shrink will apply
    }

    // Sizes a free bubble to its content: width phase (auto-width boxes only,
    // #15 contract) then height phase (ALL free bubbles, including pinned and
    // legacy fixed-width boxes). Table cells never come through here — their
    // rows grow instead (AutoGrowCellRow).
    private void AutoSizeBubble(TextElement t, RichEditBox box, BubbleSizeState st)
    {
        if (t.TableId != null) return;   // cells: rows grow, boxes don't (spec D)
        if (!t.WidthPinned && t.AutoWidth) AutoSizeBubbleWidth(t, box, st);
        AutoSizeBubbleHeight(t, box);
        // persist the derived width so selection bounds / export see the real
        // size, not the stale construction default (no undo push — derived).
        if (!double.IsNaN(box.Width) && box.Width > 0) t.Width = box.Width;
    }

    // Width phase: measures each LINE at the document's max run size and sets
    // the width explicitly — grow immediately, shrink debounced 400 ms (C3),
    // hard-capped at the box's snapshotted ceiling (#15).
    private void AutoSizeBubbleWidth(TextElement t, RichEditBox box, BubbleSizeState st)
    {
        try
        {
            // a degenerate saved cap (pre-floor-change notes) starves MinWidth —
            // re-snapshot it (C4)
            if (t.MaxWidth > 0 && t.MaxWidth < 200)
            {
                t.MaxWidth = ComputeBubbleMaxWidth(t.X);
                box.MaxWidth = t.MaxWidth;
            }
            box.Document.GetText(Microsoft.UI.Text.TextGetOptions.None, out string txt);
            txt = txt.TrimEnd('\r', '\n');
            // Max run size, cached (C1): Selection.CharacterFormat.Size is the
            // caret's font — wrong the moment sizes are mixed. Recompute on
            // paste/format change (length delta ≠ ±1) or every 10th keystroke.
            int len = txt.Length;
            if (st.MaxRunPx <= 0 || st.LastLen < 0 || Math.Abs(len - st.LastLen) != 1 || ++st.Keystrokes >= 10)
            {
                st.MaxRunPx = MaxRunFontSizePx(box);
                st.Keystrokes = 0;
            }
            st.LastLen = len;
            float fs = st.MaxRunPx;
            // Per-line natural width (C2): a long first line + short second must
            // let the box shrink back — measure lines separately, take the max.
            double natural = 0;
            if (txt.Length > 0)
            {
                using var fmt = new CanvasTextFormat { FontSize = fs, FontFamily = box.FontFamily?.Source ?? "Segoe UI" };
                var dev = CanvasDevice.GetSharedDevice();
                foreach (var line in txt.Split('\r'))
                {
                    if (line.Length == 0) continue;
                    using var tl = new CanvasTextLayout(dev, line, fmt, float.MaxValue, float.MaxValue);
                    natural = Math.Max(natural, tl.LayoutBounds.Width);
                }
            }
            // one-character lookahead so the box widens BEFORE the next
            // keystroke would wrap, not after; floor 200 aligns with MinWidth (C4)
            double needed = Math.Clamp(natural + fs * 0.75 + box.Padding.Left + box.Padding.Right + 18, 200, Math.Max(200, t.MaxWidth));
            double cur = double.IsNaN(box.Width) ? box.ActualWidth : box.Width;
            if (double.IsNaN(box.Width) || cur <= 0 || needed > cur - 2)
            {
                // grow NOW — wrap must never beat the widen
                st.PendingShrinkW = -1;
                st.ShrinkTimer?.Stop();
                if (double.IsNaN(box.Width) || Math.Abs(cur - needed) > 1.5) box.Width = needed;
            }
            else if (needed < cur - 32)
            {
                // shrink after the typing pause, not per keystroke (C3)
                if (st.ShrinkTimer == null)
                {
                    var timer = DispatcherQueue.CreateTimer();
                    timer.Interval = TimeSpan.FromMilliseconds(400);
                    timer.IsRepeating = false;
                    timer.Tick += (_, _) =>
                    {
                        if (st.PendingShrinkW <= 0) return;
                        box.Width = st.PendingShrinkW;
                        st.PendingShrinkW = -1;
                        AutoSizeBubbleHeight(t, box);   // narrower box may wrap taller
                        if (!double.IsNaN(box.Width) && box.Width > 0) t.Width = box.Width;
                    };
                    st.ShrinkTimer = timer;
                }
                st.PendingShrinkW = needed;
                st.ShrinkTimer.Stop();
                st.ShrinkTimer.Start();
            }
            else
            {
                // inside the hysteresis band — cancel any pending shrink
                st.PendingShrinkW = -1;
                st.ShrinkTimer?.Stop();
            }
        }
        catch { }
    }

    // Height phase (A1): the wrapped content height comes from the RichEdit
    // document itself — mixed fonts/sizes make a single-format Win2D
    // measurement wrong vertically. Explicit height means the disabled inner
    // ScrollViewer can never clip or scroll; content is always fully visible.
    private static void AutoSizeBubbleHeight(TextElement t, RichEditBox box)
    {
        try
        {
            box.Document.GetText(Microsoft.UI.Text.TextGetOptions.None, out string plain);
            if (string.IsNullOrEmpty(plain.TrimEnd('\r', '\n')))
            {
                box.ClearValue(FrameworkElement.HeightProperty);   // empty: MinHeight rules
                return;
            }
            double contentH = MeasureContentHeight(box);
            if (contentH <= 0) return;   // measurement failed — never clip by guessing
            float fs;
            try { fs = box.Document.Selection.CharacterFormat.Size * 96f / 72f; } catch { fs = (float)box.FontSize; }
            if (fs <= 1 || float.IsNaN(fs)) fs = (float)box.FontSize;
            // descender/swash headroom — same motive as the 1.25 line-spacing fix (#17-batch3)
            double h = Math.Max(40, contentH + box.Padding.Top + box.Padding.Bottom + fs * 0.35);
            if (double.IsNaN(box.Height) || Math.Abs(box.Height - h) > 1.5) box.Height = h;
        }
        catch { }
    }

    // Wrapped content height straight from the RichEdit engine: bottom of the
    // last char minus top of the first (A1/B1). Falls back to a XAML measure
    // when GetPoint is unavailable (box not realised yet).
    private static double MeasureContentHeight(RichEditBox box)
    {
        double targetW = !double.IsNaN(box.Width) && box.Width > 0 ? box.Width
                       : box.ActualWidth > 0 ? box.ActualWidth : 280;
        if (!double.IsNaN(box.Width) && box.Width > 0 && Math.Abs(box.ActualWidth - box.Width) > 0.5)
        {
            double savedMinH = box.MinHeight, savedMaxH = box.MaxHeight;
            box.MinHeight = 0;
            box.MaxHeight = double.PositiveInfinity;
            try { box.Measure(new Size(targetW, double.PositiveInfinity)); }
            catch { }
            finally
            {
                box.MinHeight = savedMinH;
                box.MaxHeight = savedMaxH;
            }
        }
        try
        {
            var full = box.Document.GetRange(0, int.MaxValue);
            int end = full.EndPosition;
            var topR = box.Document.GetRange(0, 0);
            topR.GetPoint(Microsoft.UI.Text.HorizontalCharacterAlignment.Left,
                          Microsoft.UI.Text.VerticalCharacterAlignment.Top,
                          Microsoft.UI.Text.PointOptions.NoHorizontalScroll | Microsoft.UI.Text.PointOptions.AllowOffClient,
                          out Point pTop);
            var botR = box.Document.GetRange(end, end);
            botR.GetPoint(Microsoft.UI.Text.HorizontalCharacterAlignment.Left,
                          Microsoft.UI.Text.VerticalCharacterAlignment.Bottom,
                          Microsoft.UI.Text.PointOptions.NoHorizontalScroll | Microsoft.UI.Text.PointOptions.AllowOffClient,
                          out Point pBot);
            double h = pBot.Y - pTop.Y;
            if (h > 0.5 && h < 100000) return h;
        }
        catch { }
        try
        {
            double savedMinH = box.MinHeight, savedMaxH = box.MaxHeight;
            box.MinHeight = 0;
            box.MaxHeight = double.PositiveInfinity;
            try
            {
                box.Measure(new Size(targetW, double.PositiveInfinity));
                return Math.Max(0, box.DesiredSize.Height - box.Padding.Top - box.Padding.Bottom);
            }
            finally
            {
                box.MinHeight = savedMinH;
                box.MaxHeight = savedMaxH;
            }
        }
        catch { return 0; }
    }

    // Largest font size across the document's format runs, in PIXELS (C1).
    // O(#runs), capped at 64 runs; points→pixels because Win2D measures pixels
    // while CharacterFormat.Size is points (#15 fix).
    private static float MaxRunFontSizePx(RichEditBox box)
    {
        float maxPt = 0;
        try
        {
            var doc = box.Document;
            int len = doc.GetRange(0, int.MaxValue).EndPosition;
            int pos = 0, guard = 0;
            while (pos < len && guard++ < 64)
            {
                var run = doc.GetRange(pos, pos);
                run.Expand(Microsoft.UI.Text.TextRangeUnit.CharacterFormat);
                float sz = run.CharacterFormat.Size;
                if (sz > maxPt && sz < 1000 && !float.IsNaN(sz)) maxPt = sz;
                if (run.EndPosition <= pos) break;   // no forward progress — bail
                pos = run.EndPosition;
            }
        }
        catch { }
        if (maxPt <= 1 || float.IsNaN(maxPt))
        {
            try { maxPt = box.Document.Selection.CharacterFormat.Size; } catch { }
        }
        if (maxPt <= 1 || float.IsNaN(maxPt)) maxPt = (float)(box.FontSize * 72.0 / 96.0);
        return maxPt * 96f / 72f;
    }

    // Ceiling for an auto-growing text box, in world units (#15): half the real
    // screen, but clamped so the box never spills past the app-window's right
    // edge. Snapshotted per box at first build; a later window resize won't move
    // it (only new boxes pick up the new measurements).
    private double ComputeBubbleMaxWidth(double worldLeft)
    {
        double zoom = Math.Max(0.1, ViewZoom);
        double windowDip = ActualWidth > 40 ? ActualWidth : 1280;
        double screenDip = ScreenWidthDip > 40 ? ScreenWidthDip : windowDip;
        double halfScreenDip = screenDip * 0.5;
        double boxScreenLeft = worldLeft * zoom + ViewOffset.X;   // text layer maps world->screen
        double capDip = halfScreenDip;
        // clamp to the window edge only for boxes actually visible right now —
        // a box built while scrolled far away must not inherit a nonsense cap
        if (boxScreenLeft >= 0 && boxScreenLeft < windowDip - 60)
            capDip = Math.Min(capDip, windowDip - boxScreenLeft - 24);
        return Math.Max(260, capDip / zoom);
    }

    public bool HasPendingText => _pendingTextPos != null;

    /// <summary>§59.35: the pointer's place on the page, in world coordinates;
    /// null while the pointer is off the canvas.</summary>
    public Vector2? PointerWorld => _hover;

    /// <summary>§59.35: the centre of the visible page, in world coordinates.</summary>
    public Vector2 ViewCentreWorld => ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));

    /// <summary>§59.35 (owner's "Stale canvas copy" ruling): a new, empty,
    /// focused text box with its caret at <paramref name="world"/> - made by
    /// the same <c>SpawnTextBox</c> a Text-tool tap and a first typed
    /// character use, so it has the box's default format and its creation is
    /// one history step. Null when §58.11 R1 refused it (the layer draws
    /// nothing; the refusal is already said). A pending caret is dropped.</summary>
    public RichEditBox? SpawnTextBoxAt(Vector2 world)
    {
        if (_page == null) return null;
        CancelPendingText();
        return SpawnTextBox(world, null);
    }

    /// <summary>§59.4 (TODO 8.20): a text box's own <c>Paste</c> event, raised
    /// before anything is inserted. MainWindow decides with
    /// <see cref="Quill.Services.PasteRoute.ForBoxPasteEvent"/> and sets
    /// <c>Handled</c> only when it does the paste itself.</summary>
    public event Action<RichEditBox, TextControlPasteEventArgs>? TextBoxPasting;

    /// <summary>Turns a pending Text-tool caret into a real empty box so
    /// dictation and paste land at the tapped spot without needing a typed
    /// character first (#5-batch4). A bare tap alone still creates nothing.</summary>
    public RichEditBox? MaterializePendingText()
    {
        if (_page == null || _pendingTextPos == null) return null;
        var at = _pendingTextPos.Value;
        CancelPendingText();
        return SpawnTextBox(at, null);
    }

    // =======================================================================
    // 59.42: a box that a PASTE made
    // =======================================================================

    /// <summary>The box a paste made (a new box at the pointer or the click
    /// point, or a pending Text caret materialised for the paste), the model it
    /// belongs to, and its RTF as the paste left it - what Redo has to bring
    /// back, because the control's own undo has emptied the live box by the
    /// time the box is taken off the page.</summary>
    private sealed record PasteBorn(TextElement Text, RichEditBox Box, string PastedRtf)
    {
        public bool SawEmpty { get; set; }
    }

    private PasteBorn? _pasteBorn;

    /// <summary>One-shot, set only around <see cref="RemovePastedBoxIfUndone"/>'s
    /// call of <see cref="Undo"/>: run after the flush, before the history pop,
    /// so the model holds the pasted text when the page history takes the box
    /// off - the flush itself would have stored the emptied box.</summary>
    private Action? _afterUndoFlush;

    /// <summary>59.42: the text a paste put in <paramref name="box"/> is in; the
    /// box is the one that paste made. From now until it is undone away, the
    /// control's undo back to empty takes the whole box off the page.</summary>
    public void NotePastedNewBox(RichEditBox box)
    {
        if (_page == null) return;
        foreach (var (id, ui) in _textUi)
        {
            if (!ReferenceEquals(ui.Box, box)) continue;
            var t = _page.Texts.FirstOrDefault(x => x.Id == id);
            if (t == null) return;
            try
            {
                box.Document.GetText(TextGetOptions.FormatRtf, out string rtf);
                _pasteBorn = new PasteBorn(t, box, rtf);
            }
            catch { _pasteBorn = null; }
            return;
        }
    }

    /// <summary>Tracks whether a paste-born box was emptied and clears
    /// <see cref="_pasteBorn"/> once it holds typed text that is not a redo.
    /// Returns false when <see cref="_pasteBorn"/> is no longer active so the
    /// queued removal check does not run.</summary>
    private bool NotePastedBoxTextChanged(PasteBorn pb)
    {
        if (!ReferenceEquals(_pasteBorn, pb) || _page == null) return false;
        if (!IsLiveTextBox(pb.Box)) { _pasteBorn = null; return false; }
        bool empty;
        try
        {
            pb.Box.Document.GetText(TextGetOptions.None, out string plain);
            empty = PasteRoute.StoryIsEmpty(plain);
        }
        catch { return true; }
        if (empty) { pb.SawEmpty = true; return true; }
        if (!pb.SawEmpty) return true;
        try
        {
            bool canRedo = pb.Box.Document.CanRedo();
            pb.Box.Document.GetText(TextGetOptions.FormatRtf, out string liveRtf);
            bool matchesPasted = string.Equals(liveRtf, pb.PastedRtf, StringComparison.Ordinal);
            if (PasteRoute.ClearPasteBorn(pb.SawEmpty, empty, canRedo, matchesPasted))
            {
                _pasteBorn = null;
                return false;
            }
            if (matchesPasted) pb.SawEmpty = false;
        }
        catch { }
        return true;
    }

    /// <summary>When a paste-born box still has focus after an earlier failed
    /// guarded flush left it empty with <c>CanUndo() == false</c>, Ctrl+Z would
    /// be swallowed by RichEdit while Dial Undo runs <see cref="Undo"/>. Routes
    /// that Ctrl+Z through <see cref="RemovePastedBoxIfUndone"/> so both paths
    /// produce the same result.</summary>
    public bool TryUndoFocusedPastedBox()
    {
        if (_pasteBorn is not { } pb || _page == null) return false;
        if (!IsLiveTextBox(pb.Box)) { _pasteBorn = null; return false; }
        if (pb.Box.FocusState == FocusState.Unfocused) return false;
        try
        {
            if (XamlRoot != null && !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), pb.Box))
                return false;
        }
        catch { }
        bool empty, canUndo, canRedo;
        try
        {
            pb.Box.Document.GetText(TextGetOptions.None, out string plain);
            empty = PasteRoute.StoryIsEmpty(plain);
            canUndo = pb.Box.Document.CanUndo();
            canRedo = pb.Box.Document.CanRedo();
        }
        catch { return false; }
        bool creationOnTop = UndoManager.PeekUndo is AddTextAction a && ReferenceEquals(a.Text, pb.Text);
        if (!PasteRoute.RouteFocusedPastedBoxUndo(empty, canUndo, canRedo, creationOnTop)) return false;
        RemovePastedBoxIfUndone(pb);
        return true;
    }

    /// <summary>Handles <see cref="_pasteBorn"/> on direct <see cref="Undo"/>
    /// calls (Dial, toolbar, History panel, menu) after the guarded flush has
    /// passed and before <see cref="UndoRedoManager.Undo"/> pops the action, so
    /// a second Undo after a failed flush restores <c>PastedRtf</c> and takes
    /// keyboard focus just like Ctrl+Z.</summary>
    private bool RestorePastedBoxBeforeUndo(IPageAction? act)
    {
        if (_pasteBorn is not { } pb || _page == null) return false;
        bool creationOnTop = act is AddTextAction a && ReferenceEquals(a.Text, pb.Text);
        if (!creationOnTop) return false;
        bool isLive = IsLiveTextBox(pb.Box);
        bool empty = false, canRedo = false;
        if (isLive)
        {
            try
            {
                pb.Box.Document.GetText(TextGetOptions.None, out string plain);
                empty = PasteRoute.StoryIsEmpty(plain);
                canRedo = pb.Box.Document.CanRedo();
            }
            catch { isLive = false; }
        }
        switch (PasteRoute.OnUndoAfterFlush(creationOnTop, isLive, empty, canRedo))
        {
            case PasteRoute.PastedBoxUndoEffect.RestorePastedAndClear:
                _pasteBorn = null;
                pb.Text.Rtf = pb.PastedRtf;
                return true;
            case PasteRoute.PastedBoxUndoEffect.ClearOnly:
                _pasteBorn = null;
                return false;
            default:
                return false;
        }
    }

    /// <summary>59.42: the box's own undo has run (its <c>TextChanged</c>). If it
    /// left the box empty with the undone paste still to redo, and the box's
    /// creation is the last page action, the box goes through page history -
    /// <see cref="Undo"/> - as if the paste had never happened; the next Ctrl+Z
    /// then undoes what came before. The decision is
    /// <see cref="PasteRoute.PastedBoxUndone"/>.</summary>
    private void RemovePastedBoxIfUndone(PasteBorn pb)
    {
        if (!ReferenceEquals(_pasteBorn, pb) || _page == null) return;
        if (!IsLiveTextBox(pb.Box)) { _pasteBorn = null; return; }
        bool empty, canRedo;
        try
        {
            pb.Box.Document.GetText(TextGetOptions.None, out string plain);
            empty = PasteRoute.StoryIsEmpty(plain);
            canRedo = pb.Box.Document.CanRedo();
        }
        catch { return; }
        bool creationOnTop = UndoManager.PeekUndo is AddTextAction a && ReferenceEquals(a.Text, pb.Text);
        if (pb.SawEmpty && !empty)
        {
            try
            {
                pb.Box.Document.GetText(TextGetOptions.FormatRtf, out string liveRtf);
                bool matchesPasted = string.Equals(liveRtf, pb.PastedRtf, StringComparison.Ordinal);
                if (PasteRoute.ClearPasteBorn(pb.SawEmpty, empty, canRedo, matchesPasted))
                {
                    _pasteBorn = null;
                    return;
                }
                if (matchesPasted) pb.SawEmpty = false;
            }
            catch { }
        }
        else if (empty) pb.SawEmpty = true;
        if (!PasteRoute.PastedBoxUndone(empty, canRedo, creationOnTop)) return;
        bool undid = false;
        try
        {
            _afterUndoFlush = () =>
            {
                undid = true;
                _pasteBorn = null;
                pb.Text.Rtf = pb.PastedRtf;
            };
            Undo();
        }
        finally { _afterUndoFlush = null; }
        if (!undid) return;
        // The box had the keyboard and is gone: the surface takes it, so the
        // next Ctrl+Z / Ctrl+Y reach the page history (the ruling's second
        // press) and not a rebuilt box WinUI focused (MainWindow's accelerators
        // hand the key to ActiveTextBox whenever one has focus).
        if (!TakeKeyboardForSurface())
        {
            // Not taken: try once more when the focus move the removal started
            // has settled, and say so if that fails too (the screen run reads it).
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!TakeKeyboardForSurface() && GeometryProbe.On)
                    GeometryProbe.Write("[8.7]", "pasted box removed: the surface could not take the keyboard");
            });
        }
    }

    /// <summary>Round 7 (the round 6 review's finding 1): puts the keyboard on
    /// this surface and says whether it took. The surface is NOT a tab stop
    /// except while a Text caret is pending (constructor, SetPendingText), and a
    /// control that is not a tab stop cannot take focus - <c>Focus</c> returns
    /// false and does nothing, which is what round 6's bare call did. So the flip
    /// around the call is the whole of it, the same two lines
    /// <see cref="CancelTextEditing"/> and <see cref="SetPendingText"/> run, and
    /// the returned value is what a caller has to look at.</summary>
    private bool TakeKeyboardForSurface()
    {
        bool tab = IsTabStop;
        IsTabStop = true;
        bool took = false;
        try { took = Focus(FocusState.Programmatic); } catch { }
        IsTabStop = tab;
        return took;
    }

    /// <summary>59.42 (run 29 step 16: a markdown heading pasted as a NEW box was
    /// 12 pt bold, 20 pt inside an existing box): completes once the box has been
    /// through its template - its <c>Loaded</c> - or after
    /// <see cref="BoxLoadWaitMs"/>. A box built a moment ago has not had its
    /// template applied, and 40.5 and 46.1 measured what the template does to a
    /// document at that point (<c>Foreground</c> pushed in, run colours
    /// flattened, already done by the first <c>Loaded</c>); text inserted before
    /// that is formatted by the flatten, not by the paste. Waiting is what an
    /// existing box has already done.</summary>
    public async Task WhenBoxLoadedAsync(RichEditBox box)
    {
        if (box.IsLoaded) return;
        var loaded = new TaskCompletionSource();
        RoutedEventHandler? h = null;
        h = (_, _) => { box.Loaded -= h; loaded.TrySetResult(); };
        box.Loaded += h;
        await Task.WhenAny(loaded.Task, Task.Delay(BoxLoadWaitMs));
        box.Loaded -= h;
        // ...and one idle tick more, so layout after Loaded has run too (46.2
        // read the document at a Low-priority tick for the same reason).
        var settled = new TaskCompletionSource();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => settled.TrySetResult());
        await Task.WhenAny(settled.Task, Task.Delay(BoxLoadWaitMs));
    }

    /// <summary>How long <see cref="WhenBoxLoadedAsync"/> waits for a box that
    /// never loads (a hidden layer): the paste then goes in anyway.</summary>
    public const int BoxLoadWaitMs = 750;

    /// <summary>Rotates the focused text box by the given delta in degrees (#20).</summary>
    public void RotateActiveText(double deltaDeg)
    {
        if (_page == null || ActiveTextBox == null) return;
        foreach (var (id, ui) in _textUi)
        {
            if (!ReferenceEquals(ui.Box, ActiveTextBox)) continue;
            var t = _page.Texts.FirstOrDefault(x => x.Id == id);
            if (t == null) return;
            t.Rotation = (t.Rotation + deltaDeg) % 360;
            ui.Container.RenderTransformOrigin = new Point(0.5, 0.5);
            ui.Container.RenderTransform = new RotateTransform { Angle = t.Rotation };
            ContentChanged?.Invoke();
            return;
        }
    }

    // =======================================================================
    // Programmatic content (phase 2): handwriting→text, tables, vector export
    // =======================================================================
    public IReadOnlyList<PenStroke> SelectedStrokes => _selected;
    public Rect SelectionBoundsWorld => _selBounds;

    /// <summary>Adds a text box with pre-built RTF (undoable). False when
    /// §58.11 R1 refused it (the active layer draws nothing): dictation, the
    /// handwriting and maths converters, the equation-as-text fallback, the AI
    /// chat's and the calculator's "insert onto the page".</summary>
    public bool AddTextElement(double x, double y, double width, string rtf)
    {
        if (_page == null) return false;
        if (!CanCreateOnActiveLayer()) return false;   // §58.11 R1
        FlushTextsGuarded();
        var t = new TextElement { X = x, Y = y, Width = Math.Max(60, width), Rtf = rtf,
                                 LayerKey = ActiveLayerKey };   // 18.9 seam 5
        PushAction(new AddTextAction(t), _page);
        BuildTextUi(t);
        ContentChanged?.Invoke();
        return true;
    }

    /// <summary>Inserts an empty rows×cols table centred in the view: ONE table
    /// shape plus a linked text bubble per cell, as a single undo step (#40).
    /// False when §58.11 R1 refused it.</summary>
    public bool InsertTable(int rows, int cols, double cellW, double cellH)
    {
        if (_page == null) return false;
        if (!CanCreateOnActiveLayer()) return false;   // §58.11 R1: the table and its cells
        rows = Math.Clamp(rows, 1, 20);
        cols = Math.Clamp(cols, 1, 12);
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        var centre = ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));
        double x0 = centre.X - cols * cellW / 2, y0 = centre.Y - rows * cellH / 2;

        var table = new ShapeElement
        {
            Kind = ShapeKind.Table, X = x0, Y = y0,
            W = cols * cellW, H = rows * cellH,
            Color = "#8A8884", Size = 1.6f, TRows = rows, TCols = cols,
            TColW = Enumerable.Repeat(cellW, cols).ToList(),
            TRowH = Enumerable.Repeat(cellH, rows).ToList(),
            LayerKey = ActiveLayerKey,   // 18.9 seam 5
        };
        var texts = new List<TextElement>();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                texts.Add(new TextElement
                {
                    X = x0 + c * cellW + 6, Y = y0 + r * cellH + 2, Width = cellW - 28,
                    TableId = table.Id, TableRow = r, TableCol = c,
                    // 18.10: a table and its cells must share a layer. The
                    // TABLE's key, not the active one - the two are the same
                    // here and would part company the moment a table is moved
                    // between layers.
                    LayerKey = table.LayerKey,
                });

        PushAction(new AddMixedAction(new List<PenStroke>(), new List<ShapeElement> { table }, texts), _page);
        _activeShape = table;
        PublishSelection();
        RebuildTextLayer();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }

    public ShapeElement? ActiveShape => _activeShape;

    // ---- Word-like table geometry (#49): per-column widths / per-row heights ----
    private static double[] TableColWidths(ShapeElement t) => TableOps.TableColWidths(t);

    private static double[] TableRowHeights(ShapeElement t) => TableOps.TableRowHeights(t);

    /// <summary>Which cell of the table the world point is in, if any.</summary>
    public (int Row, int Col)? TableCellAt(ShapeElement table, Vector2 world)
        => TableOps.TableCellAt(table, world.X, world.Y);

    /// <summary>Snaps a table's cell bubbles back onto its grid after the
    /// table shape has been moved, resized or restructured (#40/#49).</summary>
    public void ReflowTableCells(ShapeElement table)
    {
        if (_page == null || table.Kind != ShapeKind.Table) return;
        TableOps.SyncTableCellsToGrid(_page, table);
        RebuildTextLayer();
    }

    /// <summary>Word model: a cell's stored row height is a MINIMUM — typing
    /// past it grows the row (never shrinks; row-fit is the divider
    /// double-tap). Reflows in place so the focused cell keeps focus and
    /// caret (B1). Undo is coalesced per focus session in BuildTextUi.</summary>
    private void AutoGrowCellRow(TextElement t, RichEditBox box)
    {
        if (_page == null || t.TableId == null) return;
        var table = _page.Shapes.FirstOrDefault(s => s.Id == t.TableId && s.Kind == ShapeKind.Table);
        if (table == null) return;
        try
        {
            var rh = TableRowHeights(table);
            int r0 = Math.Clamp(t.TableRow, 0, rh.Length - 1);
            int span = Math.Clamp(Math.Max(1, t.CellRowSpan), 1, rh.Length - r0);
            double sum = 0;
            for (int i = 0; i < span; i++) sum += rh[r0 + i];

            double contentH = MeasureContentHeight(box);
            if (contentH <= 0) return;
            double needed = contentH + box.Padding.Top + box.Padding.Bottom + 4;
            if (needed <= sum + 0.5) return;   // never auto-shrink while typing

            double deficit = needed - sum;
            // materialize TRowH so the growth lands on a real per-row list
            if (table.TRowH == null || table.TRowH.Count != rh.Length) table.TRowH = rh.ToList();
            table.TRowH[r0 + span - 1] += deficit;   // a row-span merge grows its LAST row
            table.H += deficit;
            ReflowTableCellsInPlace(table);
            _canvas.Invalidate();
        }
        catch { }
    }

    /// <summary>Same geometry as ReflowTableCells but mutates the LIVE UI —
    /// no undo push, no rebuild — so typing in a cell never loses focus or
    /// caret when the table reflows (B2). Structural ops (insert/delete row,
    /// merge/split, drag-resize, LoadPage heal) keep the rebuild variant.</summary>
    public void ReflowTableCellsInPlace(ShapeElement table)
    {
        if (_page == null || table.Kind != ShapeKind.Table) return;
        var cw = TableColWidths(table);
        var rh = TableRowHeights(table);
        double[] px = new double[cw.Length + 1];
        for (int i = 0; i < cw.Length; i++) px[i + 1] = px[i] + cw[i];
        double[] py = new double[rh.Length + 1];
        for (int i = 0; i < rh.Length; i++) py[i + 1] = py[i] + rh[i];

        foreach (var t in _page.Texts)
        {
            if (t.TableId != table.Id) continue;
            int c = Math.Clamp(t.TableCol, 0, cw.Length - 1);
            int r = Math.Clamp(t.TableRow, 0, rh.Length - 1);
            int colSpan = Math.Clamp(t.CellColSpan, 1, cw.Length - c);
            int rowSpan = Math.Clamp(Math.Max(1, t.CellRowSpan), 1, rh.Length - r);

            double widthSum = 0;
            for (int i = 0; i < colSpan; i++) widthSum += cw[c + i];
            double heightSum = 0;
            for (int i = 0; i < rowSpan; i++) heightSum += rh[r + i];

            t.X = table.X + px[c] + 6;
            t.Y = table.Y + py[r] + 2;
            t.Width = Math.Max(48, widthSum - 16);

            if (!_textUi.TryGetValue(t.Id, out var ui)) continue;
            Canvas.SetLeft(ui.Container, t.X);
            Canvas.SetTop(ui.Container, t.Y);
            ui.Box.Width = t.Width;
            ui.Box.MaxHeight = TableOps.CellBoxHeight(heightSum);   // span-aware (B3)
            ui.Box.MinHeight = TableOps.CellBoxHeight(heightSum);   // hit target fills the row (B3)
            if (Math.Abs(table.Rotation) > 0.01)
            {
                // recompute the ride-along rotation (#tablerot) at the new origin
                double ang = table.Rotation * Math.PI / 180.0;
                double tcx = table.X + table.W / 2, tcy = table.Y + table.H / 2;
                double dxr = t.X - tcx, dyr = t.Y - tcy;
                double rx = tcx + dxr * Math.Cos(ang) - dyr * Math.Sin(ang);
                double ry = tcy + dxr * Math.Sin(ang) + dyr * Math.Cos(ang);
                ui.Container.RenderTransformOrigin = new Point(0, 0);
                ui.Container.RenderTransform = new CompositeTransform
                { Rotation = table.Rotation, TranslateX = rx - t.X, TranslateY = ry - t.Y };
            }
            else
            {
                ui.Container.RenderTransform = null;
            }
        }
        _canvas.Invalidate();
    }

    public List<TextElement> GetSelectedTableCells(ShapeElement table)
    {
        TextElement? activeText = null;
        if (ActiveTextBox != null && _textUi.FirstOrDefault(x => x.Value.Box == ActiveTextBox) is var pair && pair.Value.Box != null)
            activeText = _page?.Texts.FirstOrDefault(x => x.Id == pair.Key);
        return TableOps.ResolveSelectedTableCells(table, _selTexts, activeText);
    }

    public void TableMergeSelectedCells(ShapeElement table)
    {
        if (_page == null) return;
        var selected = GetSelectedTableCells(table);
        if (!TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts))
            return;
        _gridDirty = true;
        ReflowTableCells(table);
        RefitTableRowsGrowOnly(table);
        ClearSelection();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void TableSplitSelectedCell(ShapeElement table)
    {
        if (_page == null) return;
        var selected = GetSelectedTableCells(table);
        if (!TableOps.SplitCell(_page, table, selected, UndoManager, FlushAndDisarmTexts))
            return;
        _gridDirty = true;
        ReflowTableCells(table);
        RefitTableRowsGrowOnly(table);
        ClearSelection();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void TableSetSelectedCellsFill(ShapeElement table, string? fillHex)
    {
        if (_page == null) return;
        var page = _page;
        if (!TableOps.SetSelectedCellsFill(() => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)), () => GetSelectedTableCells(table), fillHex, a => PushAction(a, page)))
            return;
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void TableSetSelectedCellsBorder(ShapeElement table, string? borderHex, float? borderWidth)
    {
        if (_page == null) return;
        var page = _page;
        if (!TableOps.SetSelectedCellsBorder(() => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)), () => GetSelectedTableCells(table), borderHex, borderWidth, a => PushAction(a, page)))
            return;
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void TableToggleHeaderRow(ShapeElement table)
    {
        if (_page == null) return;
        if (!TableOps.ToggleHeaderRow(_page, table, UndoManager, FlushAndDisarmTexts))
            return;
        _gridDirty = true;
        _canvas.Invalidate();
        RebuildTextLayer();
        RefitTableRowsGrowOnly(table);
        ContentChanged?.Invoke();
    }

    /// <summary>Inserts a column at the given index (0 = far left).</summary>
    public void TableInsertColumn(ShapeElement table, int at)
    {
        if (_page == null || table.Kind != ShapeKind.Table) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        int rows = Math.Max(1, table.TRows), cols = Math.Max(1, table.TCols);
        at = Math.Clamp(at, 0, cols);
        var colW = TableColWidths(table).ToList();
        var rowH = TableRowHeights(table).ToList();
        double newW = colW.Average();

        var shifted = _page.Texts.Where(t => t.TableId == table.Id && t.TableCol >= at).ToList();
        var newCells = new List<TextElement>();
        for (int r = 0; r < rows; r++)
            newCells.Add(new TextElement { TableId = table.Id, TableRow = r, TableCol = at,
                                          Width = Math.Max(48, newW - 16),
                                          LayerKey = table.LayerKey });   // 18.10

        var newColW = colW.ToList();
        newColW.Insert(at, newW);
        var acts = new IPageAction[]
        {
            new ShiftTableCellsAction(shifted, 0, +1),
            new TableGridAction(table, rows, cols, rows, cols + 1),
            new TableLayoutAction(table, colW, rowH, table.W, table.H, newColW, rowH, table.W + newW, table.H),
            new AddMixedAction(new List<PenStroke>(), new List<ShapeElement>(), newCells)
        };
        PushAction(new CompositeAction(acts, "Add table column"), _page);
        ReflowTableCells(table);
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    /// <summary>Inserts a row at the given index (0 = top).</summary>
    public void TableInsertRow(ShapeElement table, int at)
    {
        if (_page == null || table.Kind != ShapeKind.Table) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        int rows = Math.Max(1, table.TRows), cols = Math.Max(1, table.TCols);
        at = Math.Clamp(at, 0, rows);
        var colW = TableColWidths(table).ToList();
        var rowH = TableRowHeights(table).ToList();
        double newH = TableOps.NewRowHeight(PendingFontSize);

        var shifted = _page.Texts.Where(t => t.TableId == table.Id && t.TableRow >= at).ToList();
        var newCells = new List<TextElement>();
        for (int c = 0; c < cols; c++)
            newCells.Add(new TextElement { TableId = table.Id, TableRow = at, TableCol = c,
                                          Width = Math.Max(48, colW[c] - 16),
                                          LayerKey = table.LayerKey });   // 18.10

        var newRowH = rowH.ToList();
        newRowH.Insert(at, newH);
        var acts = new IPageAction[]
        {
            new ShiftTableCellsAction(shifted, +1, 0),
            new TableGridAction(table, rows, cols, rows + 1, cols),
            new TableLayoutAction(table, colW, rowH, table.W, table.H, colW, newRowH, table.W, table.H + newH),
            new AddMixedAction(new List<PenStroke>(), new List<ShapeElement>(), newCells)
        };
        PushAction(new CompositeAction(acts, "Add table row"), _page);
        ReflowTableCells(table);
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void TableDeleteRow(ShapeElement table, int row)
    {
        if (_page == null || table.Kind != ShapeKind.Table || table.Locked || table.TRows <= 1) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        int rows = Math.Max(1, table.TRows), cols = Math.Max(1, table.TCols);
        row = Math.Clamp(row, 0, rows - 1);
        var colW = TableColWidths(table).ToList();
        var rowH = TableRowHeights(table).ToList();
        var doomed = _page.Texts.Where(t => t.TableId == table.Id && t.TableRow == row).ToList();
        var shifted = _page.Texts.Where(t => t.TableId == table.Id && t.TableRow > row).ToList();
        var newRowH = rowH.ToList();
        double gone = newRowH[row];
        newRowH.RemoveAt(row);
        var acts = new IPageAction[]
        {
            new RemoveMixedAction(new List<PenStroke>(), new List<ShapeElement>(), doomed),
            new ShiftTableCellsAction(shifted, -1, 0),
            new TableGridAction(table, rows, cols, rows - 1, cols),
            new TableLayoutAction(table, colW, rowH, table.W, table.H, colW, newRowH, table.W, table.H - gone)
        };
        PushAction(new CompositeAction(acts, "Delete table row"), _page);
        ReflowTableCells(table);
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void TableDeleteColumn(ShapeElement table, int col)
    {
        if (_page == null || table.Kind != ShapeKind.Table || table.Locked || table.TCols <= 1) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
        int rows = Math.Max(1, table.TRows), cols = Math.Max(1, table.TCols);
        col = Math.Clamp(col, 0, cols - 1);
        var colW = TableColWidths(table).ToList();
        var rowH = TableRowHeights(table).ToList();
        var doomed = _page.Texts.Where(t => t.TableId == table.Id && t.TableCol == col).ToList();
        var shifted = _page.Texts.Where(t => t.TableId == table.Id && t.TableCol > col).ToList();
        var newColW = colW.ToList();
        double gone = newColW[col];
        newColW.RemoveAt(col);
        var acts = new IPageAction[]
        {
            new RemoveMixedAction(new List<PenStroke>(), new List<ShapeElement>(), doomed),
            new ShiftTableCellsAction(shifted, 0, -1),
            new TableGridAction(table, rows, cols, rows, cols - 1),
            new TableLayoutAction(table, colW, rowH, table.W, table.H, newColW, rowH, table.W - gone, table.H)
        };
        PushAction(new CompositeAction(acts, "Delete table column"), _page);
        ReflowTableCells(table);
        RefitTableRowsGrowOnly(table);
        _canvas.Invalidate();
        ContentChanged?.Invoke();
    }

    public void SelectTableRow(ShapeElement table, int row)
    {
        if (_page == null) return;
        _activeShape = null;
        ClearSelection();
        TableOps.SelectTableRowCells(_page, table, row, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });
        RecomputeSelectionBounds();
        _canvas.Invalidate();
    }

    public void SelectTableColumn(ShapeElement table, int col)
    {
        if (_page == null) return;
        _activeShape = null;
        ClearSelection();
        TableOps.SelectTableColumnCells(_page, table, col, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });
        RecomputeSelectionBounds();
        _canvas.Invalidate();
    }

    // ---- multi-cell selection & context-menu routing ----
    private bool _tableCellDrag;
    private ShapeElement? _tableCellDragTable;
    private (int Row, int Col) _tableCellDragStart;
    private (int Row, int Col) _tableCellDragCur;
    private bool _tableCellDragMoved;
    private (Guid TableId, int Row, int Col)? _tableCellAnchor;

    private bool HasMultiCellSelection => _selTexts.Count > 1 && _selTexts.Any(t => t.TableId != null);

    private void SyncTextLayerHitTest()
    {
        _textLayer.IsHitTestVisible = Tool == ToolType.Text && !HasMultiCellSelection;
    }

    private void ClearActiveTextForCellSelection()
    {
        ActiveTextBox = null;
        ActiveTextChanged?.Invoke(null);
    }

    private bool IsPointOverSelectedTableCells(Vector2 world)
        => TableOps.IsPointInSelectedCells(_page, _selTexts, world.X, world.Y);

    public ShapeElement? TableForContextMenu(Vector2 world)
    {
        TextElement? activeText = null;
        if (ActiveTextBox != null && _textUi.FirstOrDefault(x => x.Value.Box == ActiveTextBox) is var pair && pair.Value.Box != null)
            activeText = _page?.Texts.FirstOrDefault(x => x.Id == pair.Key);
        return TableOps.ResolveContextMenuTable(_page, _activeShape, _selTexts, _selShapes, activeText);
    }

    /// <summary>True when keyboard focus is currently inside any live canvas
    /// <see cref="RichEditBox"/> — checked from real XAML focus and live box
    /// focus state, not only from <see cref="ActiveTextBox"/>.</summary>
    public bool HasFocusedTextBox
    {
        get
        {
            if (ActiveTextBox != null && ActiveTextBox.FocusState != FocusState.Unfocused)
                return true;
            try
            {
                if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is RichEditBox focused && IsLiveTextBox(focused))
                    return true;
            }
            catch { }
            foreach (var ui in _textUi.Values)
                if (ui.Box.FocusState != FocusState.Unfocused)
                    return true;
            return false;
        }
    }

    private bool TryBeginTableCellSelection(Vector2 pos, float tol, Windows.System.VirtualKeyModifiers modifiers)
    {
        if (_page == null) return false;
        ShapeElement? targetTable = TopmostShape(s =>
            s.Kind == ShapeKind.Table &&
            PageLayers.CanSelect(_page, s.LayerKey, SelectScope) &&
            TableOps.TableCellAt(s, pos.X, pos.Y) != null);
        if (targetTable == null) return false;
        var plan = CurrentDrawPlan(_page);
        if (_page.Layers is { Count: > 1 } &&
            HitStrokeForClick(pos) is { } overStroke &&
            StrokeLayerAbove(overStroke, targetTable))
            return false;
        if (_activeShape != null &&
            TableOps.IsShapeAbove(_page, plan, _activeShape, targetTable) &&
            (HitRotateHandle(_activeShape, pos, tol) || HitHandle(_activeShape, pos, tol) != null || OnShapeBody(_activeShape, pos, tol)))
            return false;
        if (HitShape(pos, tol) is { } overShape && TableOps.IsShapeAbove(_page, plan, overShape, targetTable))
            return false;
        if (HasMultiSelection &&
            modifiers == Windows.System.VirtualKeyModifiers.None &&
            (_selected.Count > 0 || _selShapes.Count > 0 || _selTexts.Any(t => t.TableId != targetTable.Id)) &&
            !_selBounds.IsEmpty && _selBounds.Contains(new Point(pos.X, pos.Y)))
            return false;

        // Corner handles, inner dividers (on active table), and outer border keep their own gestures.
        if (HitHandle(targetTable, pos, tol) != null) return false;
        if (ReferenceEquals(_activeShape, targetTable) &&
            HitTableDivider(targetTable, pos, Math.Max(tol, 6f / ViewZoom), out _, out _))
            return false;
        if (DistToShapeOutline(targetTable, pos) <= tol + targetTable.Size) return false;

        var cellCoords = TableOps.TableCellAt(targetTable, pos.X, pos.Y);
        if (cellCoords is not (int r0, int c0)) return false;
        var cell = TableOps.CellCovering(_page, targetTable, r0, c0);
        if (cell == null) return false;

        if (modifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control))
        {
            _selected.Clear();
            _selectedSet.Clear();
            _selShapes.Clear();
            _selShapeSet.Clear();
            _activeShape = null;
            TableOps.ToggleTableCellSelection(targetTable, cell, _selTexts, ClearActiveTextForCellSelection);
            _tableCellAnchor = (targetTable.Id, r0, c0);
            RecomputeSelectionBounds();
            return true;
        }
        if (modifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift))
        {
            int ar = r0, ac = c0;
            if (_tableCellAnchor is (Guid aid, int tr, int tc) && aid == targetTable.Id)
            {
                ar = tr;
                ac = tc;
            }
            else if (_selTexts.FirstOrDefault(x => x.TableId == targetTable.Id) is { } first)
            {
                ar = first.TableRow;
                ac = first.TableCol;
            }
            _selected.Clear();
            _selectedSet.Clear();
            _selShapes.Clear();
            _selShapeSet.Clear();
            _activeShape = null;
            TableOps.SelectTableCellRange(_page, targetTable, ar, ac, r0, c0, _selTexts, ClearActiveTextForCellSelection);
            _tableCellAnchor = (targetTable.Id, ar, ac);
            RecomputeSelectionBounds();
            return true;
        }

        _tableCellDrag = true;
        _tableCellDragTable = targetTable;
        _tableCellDragStart = (r0, c0);
        _tableCellDragCur = (r0, c0);
        _tableCellDragMoved = false;
        _tableCellAnchor = (targetTable.Id, r0, c0);
        return true;
    }

    private readonly HashSet<Guid> _tablesPendingLoadedRefit = new();

    private void BeginShapeResize(ShapeElement shape, Vector2 anchor)
    {
        _resizingShape = true;
        _resizeAnchor = anchor;
        _resizeCenter = ShapeCenter(shape);
        _shapeOrig = Snapshot(shape);
        _adjustConstrain = false;
        _resizeAspect = shape.Kind == ShapeKind.Image && Math.Abs(_shapeOrig.H) > 1
            ? Math.Abs(_shapeOrig.W) / Math.Abs(_shapeOrig.H)
            : 0;
        if (shape.Kind == ShapeKind.Table)
        {
            _tableOrigColW = TableColWidths(shape).ToList();
            _tableOrigRowH = TableRowHeights(shape).ToList();
            _tableResizeMinH = TableResizeMinHeight(shape);
        }
        else
        {
            _tableOrigColW = null;
            _tableOrigRowH = null;
            _tableResizeMinH = 0;
        }
    }

    private double CellRequiredHeight(TextElement text)
    {
        if (_textUi.TryGetValue(text.Id, out var ui))
        {
            double contentH = MeasureContentHeight(ui.Box);
            if (contentH > 0)
                return contentH + ui.Box.Padding.Top + ui.Box.Padding.Bottom + TableOps.CellGridVerticalInset;
            if (string.IsNullOrEmpty(text.Rtf))
                return TableOps.NewRowHeight(ui.Box.FontSize, ui.Box.Padding.Top + ui.Box.Padding.Bottom + TableOps.CellGridVerticalInset);
        }
        string txt = TableOps.RtfToPlainText(text.Rtf, out float fs, out string ff);
        if (fs <= 0 || float.IsNaN(fs)) fs = PendingFontSize;
        if (!string.IsNullOrEmpty(txt))
        {
            try
            {
                float wrapW = (float)Math.Max(16, text.Width - TableOps.CellBoxPaddingHorizontal);
                using var layout = new CanvasTextLayout(_canvas, txt,
                    new CanvasTextFormat { FontSize = fs, FontFamily = string.IsNullOrEmpty(ff) ? PendingFontFamily : ff },
                    wrapW, 10000);
                if (layout.LayoutBounds.Height > 0)
                    return layout.LayoutBounds.Height + TableOps.DefaultCellVerticalPadding;
            }
            catch { }
        }
        return TableOps.NewRowHeight(fs);
    }

    private double CellRequiredHeightForRefit(TextElement text)
    {
        string? livePlain = null;
        if (_textUi.TryGetValue(text.Id, out var ui))
        {
            try
            {
                var st = ui.Box.Document.GetRange(0, 0);
                st.Expand(Microsoft.UI.Text.TextRangeUnit.Story);
                st.GetText(Microsoft.UI.Text.TextGetOptions.None, out livePlain);
            }
            catch { }
        }
        if (!TableOps.CellHasContentForRowRefit(text.Rtf, livePlain))
            return 0;
        return CellRequiredHeight(text);
    }

    /// <summary>Grows any row of <paramref name="table"/> whose wrapped text
    /// after a layout change is taller than the row. Rows never shrink here.</summary>
    private bool RefitTableRowsGrowOnly(ShapeElement table)
    {
        if (_page == null || table.Kind != ShapeKind.Table) return false;
        _tablesPendingLoadedRefit.Add(table.Id);
        var rh = TableRowHeights(table);
        var cellReqs = new List<(int Row, int RowSpan, double RequiredHeight)>();
        foreach (var text in _page.Texts)
        {
            if (text.TableId != table.Id) continue;
            double req = CellRequiredHeightForRefit(text);
            if (req > 0)
                cellReqs.Add((text.TableRow, Math.Max(1, text.CellRowSpan), req));
        }
        if (!TableOps.GrowRowsToFitCells(rh, cellReqs, out var grown))
            return false;
        table.TRowH = grown.ToList();
        table.H = grown.Sum();
        ReflowTableCellsInPlace(table);
        return true;
    }

    private void RefitTablesForLayoutAction(IPageAction? action)
    {
        if (_page == null || action == null) return;
        foreach (var table in TableOps.CollectLayoutAffectedTables(_page, action))
            RefitTableRowsGrowOnly(table);
    }

    private double TableRowMinHeight(ShapeElement table, int targetRow)
    {
        if (_page == null || table.Kind != ShapeKind.Table) return 0;
        var rh = TableRowHeights(table);
        var cellReqs = new List<(int Row, int RowSpan, double RequiredHeight)>();
        foreach (var text in _page.Texts)
        {
            if (text.TableId != table.Id) continue;
            cellReqs.Add((text.TableRow, Math.Max(1, text.CellRowSpan), CellRequiredHeight(text)));
        }
        double minH = TableOps.MinRowHeightForCells(rh, targetRow, cellReqs);
        return minH > 0 ? minH : TableOps.NewRowHeight(PendingFontSize);
    }

    private double TableResizeMinHeight(ShapeElement table)
    {
        if (_page == null || table.Kind != ShapeKind.Table) return 0;
        var rh = TableRowHeights(table);
        var cellReqs = new List<(int Row, int RowSpan, double RequiredHeight)>();
        foreach (var text in _page.Texts)
        {
            if (text.TableId != table.Id) continue;
            cellReqs.Add((text.TableRow, Math.Max(1, text.CellRowSpan), CellRequiredHeight(text)));
        }
        double emptyFloor = TableOps.NewRowHeight(PendingFontSize);
        var mins = new double[rh.Length];
        for (int r = 0; r < rh.Length; r++)
        {
            double minH = TableOps.MinRowHeightForCells(rh, r, cellReqs);
            mins[r] = minH > 0 ? minH : emptyFloor;
        }
        return TableOps.MinTableHeightForProportionalResize(rh, mins, cellReqs);
    }

    // ---- divider dragging (#49): grab an inner grid line to resize its column/row ----
    private bool _tableDividerDrag;
    private int _tableDivCol = -1, _tableDivRow = -1;
    private List<double>? _tableOrigColW, _tableOrigRowH;
    private double _tableOrigW, _tableOrigH;
    private double _tableDivRowMinH;
    private double _tableResizeMinH;

    private bool HitTableDivider(ShapeElement t, Vector2 pos, float tol, out int col, out int row)
    {
        col = row = -1;
        double lx = pos.X - t.X, ly = pos.Y - t.Y;
        if (lx < -tol || ly < -tol || lx > t.W + tol || ly > t.H + tol) return false;
        var cw = TableColWidths(t);
        double acc = 0;
        for (int i = 0; i < cw.Length - 1; i++)
        {
            acc += cw[i];
            if (Math.Abs(lx - acc) <= tol && ly >= 0 && ly <= t.H) { col = i + 1; return true; }
        }
        var rh = TableRowHeights(t);
        acc = 0;
        for (int i = 0; i < rh.Length - 1; i++)
        {
            acc += rh[i];
            if (Math.Abs(ly - acc) <= tol && lx >= 0 && lx <= t.W) { row = i + 1; return true; }
        }
        return false;
    }

    // ---- floating "+" buttons (#49): top = add column, left = add row ----
    private (Vector2 ColBtn, Vector2 RowBtn) TablePlusCentres(ShapeElement t)
    {
        float d = 26f / ViewZoom;
        return (new Vector2((float)(t.X + t.W / 2), (float)t.Y - d),
                new Vector2((float)t.X - d, (float)(t.Y + t.H / 2)));
    }

    private bool HitTablePlus(ShapeElement t, Vector2 pos, out bool column)
    {
        var (cb, rb) = TablePlusCentres(t);
        float r = 15f / ViewZoom;
        column = Vector2.Distance(pos, cb) <= r;
        if (column) return true;
        return Vector2.Distance(pos, rb) <= r;
    }

    private void ShowTablePlusMenu(ShapeElement table, bool column, Vector2 screen)
    {
        var fly = new MenuFlyout();
        void Add(string txt, Action act)
        {
            var it = new MenuFlyoutItem { Text = txt };
            it.Click += (_, _) => act();
            fly.Items.Add(it);
        }
        if (column)
        {
            Add("Add column left", () => TableInsertColumn(table, 0));
            Add("Add column right", () => TableInsertColumn(table, Math.Max(1, table.TCols)));
        }
        else
        {
            Add("Add row above", () => TableInsertRow(table, 0));
            Add("Add row below", () => TableInsertRow(table, Math.Max(1, table.TRows)));
        }
        fly.ShowAt(_canvas, new Point(screen.X, screen.Y));
    }

    /// <summary>Flattens the current page's ink, shapes, grid, images and text
    /// into vector primitives for the vector PDF exporter (#41).</summary>
    public async Task<PdfVectorPage?> BuildVectorPageAsync(double marginPx)
    {
        if (_page == null) return null;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, FlushTextsGuarded(stopOnFail: true))) return null;
        var content = ContentBoundsWorld() ?? new Rect(0, 0, 800, 600);
        // 74.6: the file follows the screen's own plan. A hidden layer is not in it, a layer's
        // opacity is, and across layers the layer order wins. A page with one layer at 100% takes
        // the path it always took, byte for byte.
        var plan = DrawPlan.For(_page);
        bool layered = plan.LayerCount > 1 || LayerMultiplier(PageLayers.BaseKey) != 1f;
        var placed = new Dictionary<ShapeElement, PdfVectorImage>();
        // make sure text boxes are inside the exported area too
        foreach (var t in _page.Texts)
        {
            if (!plan.IsDrawn(t.LayerKey)) continue;
            var est = new Rect(t.X, t.Y, Math.Max(60, t.Width), 60);
            content = content.IsEmpty ? est : RectUnion(content, est);
        }
        double minX = content.X - marginPx, minY = content.Y - marginPx;
        double w = Math.Max(64, content.Width + marginPx * 2);
        double h = Math.Max(64, content.Height + marginPx * 2);

        var paths = new List<PdfVectorPath>();
        var dots = new List<PdfVectorDot>();
        var images = new List<PdfVectorImage>();
        var texts = new List<PdfVectorText>();
        var bgCol = ColorUtil.Parse(_page.Background);

        // ---- images, decoded to pixels for embedding ----
        foreach (var sh in _page.Shapes)
        {
            if (sh.Kind != ShapeKind.Image || sh.ImagePath == null || !plan.IsDrawn(sh.LayerKey)) continue;
            try
            {
                CanvasBitmap? bmp = _bitmaps.TryGetValue(sh.ImagePath, out var cached) ? cached : null;
                bmp ??= await CanvasBitmap.LoadAsync(_canvas, sh.ImagePath);
                // An image is the one shape kind FlattenShape cannot pre-turn — it
                // has no points to turn — so it carries its angle instead. The
                // centre comes from ShapeCenter, the same helper DrawShape rotates
                // about, so the export agrees with the canvas by construction.
                var ic = ShapeCenter(sh);
                var pixels = bmp.GetPixelBytes();
                var image = new PdfVectorImage(sh.X, sh.Y, Math.Max(1, sh.W), Math.Max(1, sh.H),
                    (int)bmp.SizeInPixels.Width, (int)bmp.SizeInPixels.Height,
                    layered ? StampRenderer.StraightAlpha(pixels, LayerMultiplier(sh.LayerKey)) : pixels,
                    sh.Rotation, ic.X, ic.Y);
                if (layered) placed[sh] = image; else images.Add(image);
            }
            catch { /* unreadable image: skip, ink still exports */ }
        }

        // ---- text boxes as selectable PDF text ----
        foreach (var t in PageLayers.TextsInPaintOrder(_page))
        {
            if (!plan.IsDrawn(t.LayerKey)) continue;
            // 25: THE EXPORTER TAKES THE SAME ANSWER THE SCREEN TOOK. It used to
            // compute one hardcoded black-or-white for the whole PAGE, outside
            // this loop, so every box on it exported the same colour whatever was
            // on the screen. TextInkFor is the one function the editor, the veil
            // and the Win2D raster also ask, so the file cannot disagree with the
            // canvas without the canvas being wrong too.
            string boxHex = ColorUtil.ToHex(TextInkFor(t));
            var logical = TableOps.ParseCellRuns(_page, t, 16f, "Lora");
            // wrap at the box width less the 4px inset DrawTextElement lays out with
            var visual = WrapRunLines(logical, Math.Max(60, t.Width) - 8);
            float prevSize = 16f;
            double baseline = t.Y + 16;
            // ONCE, outside the line loop. TextCentreWorld is the single answer the
            // renderer, the selection bounds, the click probe and the rotate sweep
            // all take for where a box's middle is; the exporter takes it too
            // rather than becoming a fifth. Taking it per line would give each line
            // its own pivot and fan the box open instead of turning it.
            var tc = TextCentreWorld(t);
            for (int li = 0; li < visual.Count; li++)
            {
                var line = visual[li];
                // a mixed-size line sits on the baseline its tallest run needs
                float size = line.Count > 0 ? line.Max(r => r.Size) : prevSize;
                prevSize = size;
                baseline += li == 0 ? size : size * 1.35;
                if (line.Count == 0) continue;
                // 25: THE COLOUR REACHES THE FILE. inkHex was one hardcoded
                // black-or-white for every box on the page, so a recoloured box
                // was perfect on screen and black in the PDF and the SVG both.
                // PdfVectorText.Color is what BOTH emitters read - PdfExporter
                // sets it as the rg/RG operand and HtmlSvgExporter as the text
                // element's fill - so this one substitution covers them both.
                texts.Add(new PdfVectorText(
                    (float)(t.X + 4), (float)baseline,
                    size, boxHex, string.Concat(line.Select(r => r.Text)), line[0].Font, line,
                    t.Rotation, tc.X, tc.Y, LayerMultiplier(t.LayerKey)));
            }
        }

        // ---- grid, pre-blended against the background ----
        if (_page.Grid != GridType.None)
        {
            float spacing = (float)Math.Max(8, _page.GridSpacing);
            while (w / spacing * (h / spacing) > 25000) spacing *= 2;
            var over = ColorUtil.IsDark(bgCol) ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(46, 0, 0, 0);
            var blended = Color.FromArgb(255,
                (byte)((over.R * over.A + bgCol.R * (255 - over.A)) / 255),
                (byte)((over.G * over.A + bgCol.G * (255 - over.A)) / 255),
                (byte)((over.B * over.A + bgCol.B * (255 - over.A)) / 255));
            string gHex = ColorUtil.ToHex(blended);
            double sx = Math.Floor(minX / spacing) * spacing;
            double sy = Math.Floor(minY / spacing) * spacing;
            switch (_page.Grid)
            {
                case GridType.Dotted:
                    for (double y = sy; y < minY + h; y += spacing)
                        for (double x = sx; x < minX + w; x += spacing)
                            dots.Add(new PdfVectorDot((float)x, (float)y, 1.4f, gHex));
                    break;
                case GridType.Square:
                    for (double x = sx; x < minX + w; x += spacing)
                        paths.Add(LinePath(x, minY, x, minY + h, gHex, 1f));
                    for (double y = sy; y < minY + h; y += spacing)
                        paths.Add(LinePath(minX, y, minX + w, y, gHex, 1f));
                    break;
                case GridType.Lines:
                    for (double y = sy; y < minY + h; y += spacing)
                        paths.Add(LinePath(minX, y, minX + w, y, gHex, 1f));
                    break;
            }
        }

        // ---- shapes, then ink strokes, one layer at a time, bottom first ----
        var inkImages = new List<PdfVectorImage>();
        foreach (var step in plan.Steps)
        {
            float lm = step.Multiplier;
            if (step.Kind == DrawStepKind.Shapes)
                foreach (var sh in _page.Shapes)
                {
                    if (plan.BucketOf(sh.LayerKey) != step.Bucket) continue;
                    if (placed.TryGetValue(sh, out var image)) inkImages.Add(image with { InsertBeforePath = paths.Count });
                    else FlattenShape(sh, paths, lm);
                }
            if (step.Kind != DrawStepKind.Strokes) continue;
            foreach (var s in _page.Strokes)
            {
                if (s.Points.Count == 0 || plan.BucketOf(s.LayerKey) != step.Bucket) continue;
                if (PenRenderVersion.UsesStampEngine(s))
                {
                    // 75: line pens stay lines in the file. A see-through one has to fade as a whole, which only a picture can.
                    if (PenLooks.Default(s.Pen) is LineLook line && (s.Opacity ?? 1f) * lm >= 0.999f)
                    {
                        paths.AddRange(ShapePens.ExportPaths(s, line, 1f));
                        continue;
                    }
                    if (StampRenderer.RenderExportImage(_canvas, s, ColorUtil.Parse(s.Color), lm, _penQualityLevel) is { } inkImg)
                        inkImages.Add(inkImg with { InsertBeforePath = paths.Count });
                    continue;
                }
                var pts = new List<(float X, float Y)>(s.Points.Count);
                foreach (var p in s.Points) pts.Add((p.X, p.Y));
                if (pts.Count == 1) pts.Add((pts[0].X + 0.2f, pts[0].Y + 0.2f)); // dot taps
                bool hl = s.Pen == PenType.Highlighter;
                paths.Add(new PdfVectorPath(pts, s.Color, s.Size * (hl ? 1.6f : 1f), false, (hl ? 0.35f : 1f) * lm));
            }
        }

        return new PdfVectorPage(w, h, minX, minY, _page.Background, paths, dots, images, texts,
                                 inkImages.Count > 0 ? inkImages : null);
    }

    /// <summary>Greedy word wrap that respects run boundaries: each token measures
    /// with its own run's font, size and weight, so a heading-sized word and a
    /// body-sized word on one line both count for what they actually occupy.
    /// An empty inner list is a blank line and still consumes a baseline.</summary>
    private List<List<PdfVectorTextRun>> WrapRunLines(List<List<PdfVectorTextRun>> logical, double maxWidth)
    {
        var cache = new Dictionary<(string, float, string, bool, bool), float>();
        float Measure(string s, PdfVectorTextRun r)
        {
            if (string.IsNullOrEmpty(s)) return 0f;
            var key = (s, r.Size, r.Font, r.Bold, r.Italic);
            if (cache.TryGetValue(key, out float hit)) return hit;
            float w;
            try
            {
                using var fmt = new CanvasTextFormat
                {
                    FontFamily = string.IsNullOrEmpty(r.Font) ? "Lora" : r.Font,
                    FontSize = r.Size,
                    FontWeight = r.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                    FontStyle = r.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal
                };
                using var tl = new CanvasTextLayout(_canvas, s, fmt, float.MaxValue, float.MaxValue);
                w = (float)tl.LayoutBounds.Width;
            }
            catch { w = s.Length * r.Size * 0.5f; }   // unresolvable family: rough advance
            cache[key] = w;
            return w;
        }

        var outLines = new List<List<PdfVectorTextRun>>();
        foreach (var line in logical)
        {
            if (line.Count == 0) { outLines.Add(new List<PdfVectorTextRun>()); continue; }
            var visual = new List<PdfVectorTextRun>();
            var chunk = new System.Text.StringBuilder();
            double x = 0;
            foreach (var run in line)
            {
                chunk.Clear();
                foreach (var tok in WrapTokens(run.Text))
                {
                    float tw = Measure(tok, run);
                    // x > 0 guards a single over-long word from looping on empty lines
                    if (x + tw > maxWidth && x > 0)
                    {
                        if (chunk.Length > 0)
                        {
                            visual.Add(run with { Text = chunk.ToString().TrimEnd() });
                            chunk.Clear();
                        }
                        outLines.Add(visual);
                        visual = new List<PdfVectorTextRun>();
                        var head = tok.TrimStart();
                        chunk.Append(head);
                        x = Measure(head, run);
                    }
                    else
                    {
                        chunk.Append(tok);
                        x += tw;
                    }
                }
                if (chunk.Length > 0) visual.Add(run with { Text = chunk.ToString() });
            }
            outLines.Add(visual);
        }
        return outLines;
    }

    // word plus the whitespace that trails it, so breaks land between words
    private static IEnumerable<string> WrapTokens(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            yield return s[start..i];
        }
    }

    private static Rect RectUnion(Rect a, Rect b)
    {
        double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Rect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    // Best-effort RTF -> plain text with \par as newlines; also pulls the first
    // \fsN font size. Skips the fonttbl/colortbl header groups.
    private static string RtfToPlainText(string rtf, out float fontSize, out string fontFamily)
        => TableOps.RtfToPlainText(rtf, out fontSize, out fontFamily);

    private static PdfVectorPath LinePath(double x0, double y0, double x1, double y1, string color, float width)
        => new(new List<(float X, float Y)> { ((float)x0, (float)y0), ((float)x1, (float)y1) }, color, width, false, 1f);

    private void FlattenShape(ShapeElement s, List<PdfVectorPath> paths, float alpha)
    {
        void Add(List<(float X, float Y)> pts, bool closed, bool breakUp = true)
        {
            if (Math.Abs(s.Rotation) > 0.01)
            {
                var c = ShapeCenter(s);
                for (int i = 0; i < pts.Count; i++)
                {
                    var rp = RotatePoint(new Vector2(pts[i].X, pts[i].Y), c, s.Rotation);
                    pts[i] = (rp.X, rp.Y);
                }
            }
            if (breakUp && s.Kind != ShapeKind.Table && ShapePens.OutlineStyle(s.Pen) != null)
            {
                float width = PenStyle.Width(s.Pen, Math.Max(1f, s.Size));
                foreach (var piece in ShapePens.BreakOutline(pts, closed, s.Pen, width))
                    paths.Add(new PdfVectorPath(piece, s.Color, width, false, alpha));
                return;
            }
            paths.Add(new PdfVectorPath(pts, s.Color, Math.Max(1f, s.Size), closed, alpha));
        }
        void AddLine(double x0, double y0, double x1, double y1, bool breakUp = false)
            => Add(new List<(float X, float Y)> { ((float)x0, (float)y0), ((float)x1, (float)y1) }, false, breakUp);
        void AddArrow(Vector2 a, Vector2 b)
        {
            AddLine(a.X, a.Y, b.X, b.Y, s.Kind == ShapeKind.Arrow);
            var dir = b - a;
            float len = dir.Length();
            if (len < 1) return;
            dir /= len;
            float hs = Math.Max(9f, Math.Max(1f, s.Size) * 3.2f);
            var perp = new Vector2(-dir.Y, dir.X);
            var h1 = b - dir * hs + perp * hs * 0.5f;
            var h2 = b - dir * hs - perp * hs * 0.5f;
            AddLine(b.X, b.Y, h1.X, h1.Y);
            AddLine(b.X, b.Y, h2.X, h2.Y);
        }

        switch (s.Kind)
        {
            case ShapeKind.Line:
                AddLine(s.X, s.Y, s.X + s.W, s.Y + s.H, true);
                break;
            case ShapeKind.Arrow:
                AddArrow(new Vector2((float)s.X, (float)s.Y), new Vector2((float)(s.X + s.W), (float)(s.Y + s.H)));
                break;
            case ShapeKind.Rect:
                Add(new List<(float X, float Y)>
                {
                    ((float)s.X, (float)s.Y), ((float)(s.X + s.W), (float)s.Y),
                    ((float)(s.X + s.W), (float)(s.Y + s.H)), ((float)s.X, (float)(s.Y + s.H))
                }, true);
                break;
            case ShapeKind.Ellipse:
            {
                var pts = new List<(float X, float Y)>();
                double cx = s.X + s.W / 2, cy = s.Y + s.H / 2, rx = Math.Max(1, s.W) / 2, ry = Math.Max(1, s.H) / 2;
                for (int i = 0; i < 48; i++)
                {
                    double a = i * Math.PI * 2 / 48;
                    pts.Add(((float)(cx + Math.Cos(a) * rx), (float)(cy + Math.Sin(a) * ry)));
                }
                Add(pts, true);
                break;
            }
            case ShapeKind.Triangle:
            case ShapeKind.RightTriangle:
            case ShapeKind.Diamond:
            case ShapeKind.Pentagon:
            case ShapeKind.Hexagon:
            case ShapeKind.Star:
            case ShapeKind.Parallelogram:
            case ShapeKind.Trapezoid:
            {
                var v = PolygonVertices(s);
                var pts = new List<(float X, float Y)>(v.Length);
                foreach (var p in v) pts.Add((p.X, p.Y));
                Add(pts, true);
                break;
            }
            case ShapeKind.Table:
            {
                Add(new List<(float X, float Y)>
                {
                    ((float)s.X, (float)s.Y), ((float)(s.X + s.W), (float)s.Y),
                    ((float)(s.X + s.W), (float)(s.Y + s.H)), ((float)s.X, (float)(s.Y + s.H))
                }, true);
                var cw = TableColWidths(s);
                var rh = TableRowHeights(s);
                double acc = 0;
                for (int i = 0; i < rh.Length - 1; i++) { acc += rh[i]; AddLine(s.X, s.Y + acc, s.X + s.W, s.Y + acc); }
                acc = 0;
                for (int i = 0; i < cw.Length - 1; i++) { acc += cw[i]; AddLine(s.X + acc, s.Y, s.X + acc, s.Y + s.H); }
                break;
            }
            case ShapeKind.AxesXY:
            {
                var o = new Vector2((float)s.X, (float)(s.Y + s.H));
                AddArrow(o, new Vector2((float)(s.X + s.W), o.Y));
                AddArrow(o, new Vector2(o.X, (float)s.Y));
                break;
            }
            case ShapeKind.AxesXYZ:
            {
                var o = new Vector2((float)(s.X + s.W / 2), (float)(s.Y + s.H / 2));
                AddArrow(o, new Vector2((float)(s.X + s.W), o.Y));
                AddArrow(o, new Vector2(o.X, (float)s.Y));
                AddArrow(o, new Vector2((float)s.X, (float)(s.Y + s.H)));
                break;
            }
            // Image shapes are skipped — vector export covers ink, shapes, grid.
        }
    }

    /// <summary>The discard of an empty text box, as a box's own <c>LostFocus</c>
    /// has always done it (moved here unchanged in round 8, 59.61, so a release
    /// discards a box EXACTLY the way leaving it does): the element leaves the
    /// page, its creation is retired from the undo history if it is still the
    /// latest action (the discarded box leaves no dead undo step), the active
    /// and last box are forgotten, and only this box's UI is torn down - a full
    /// <see cref="RebuildTextLayer"/> here would steal the focus from the box the
    /// user just tapped into (A2).</summary>
    private void DiscardEmptyTextBox(TextElement t, RichEditBox box, UIElement container, bool raiseChanged)
    {
        if (_page == null) return;
        _page.Texts.Remove(t);
        // If creating this box is still the latest action, retire it so
        // the discarded empty box leaves no dead undo step.
        UndoManager.TryDiscardTop(a => a is AddTextAction ata && ReferenceEquals(ata.Text, t));
        if (ActiveTextBox == box)
        {
            ActiveTextBox = null;
            ActiveTextChanged?.Invoke(null);
        }
        if (ReferenceEquals(LastTextBox, box)) LastTextBox = null;
        // targeted teardown (A2): a full RebuildTextLayer here steals
        // focus from the box the user just tapped into
        _textLayer.Children.Remove(container);
        _textUi.Remove(t.Id);
        _textReached.Remove(t.Id);   // §50: the box is gone with its baseline
        _textTouched.Remove(t.Id);
        _trimRefused.Remove(t.Id);
        _textStoredBeforeEdit.Remove(t.Id);   // 59.41
        _textMadeThisVisit.Remove(t.Id);      // round 8 (59.61)
        if (_pasteBorn is { } pb && ReferenceEquals(pb.Box, box)) _pasteBorn = null;
        if (raiseChanged) ContentChanged?.Invoke();
    }

    /// <summary>ROUND 8 (59.61, screen run 30 step 1 h2): called by a RELEASE - the
    /// window closing, a page switch (<c>MainWindow.SaveNow(releasing: true)</c>),
    /// before the releasing flush - to discard the empty boxes a box's
    /// <c>LostFocus</c> would have discarded, which a release never raises it for.
    /// A Text-tool box emptied by one Ctrl+Z (the engine grouped the first
    /// character with the typing after it) and closed while focused used to be
    /// saved as an empty text element, invisible and counted (Texts 2 -> 3), and
    /// restored on every reopen. WHICH boxes is <see cref="PasteRoute.DiscardEmptyOnRelease"/>:
    /// empty now AND made by this page visit's Text tool or paste; a pre-existing
    /// box the user emptied is kept. A box that cannot be read or torn down is left
    /// as it was (saved as before) - a release must never fail to save. Returns how
    /// many were discarded.</summary>
    public int DiscardEmptyBoxesOnRelease()
    {
        if (_page == null) return 0;
        int discarded = 0;
        foreach (var (id, ui) in _textUi.ToList())
        {
            try
            {
                var t = _page.Texts.FirstOrDefault(x => x.Id == id);
                if (t == null) continue;
                string? live = null;
                try { ui.Box.Document.GetText(TextGetOptions.None, out string plain); live = plain; } catch { }
                if (!PasteRoute.DiscardEmptyOnRelease(t.TableId != null, _textMadeThisVisit.Contains(id), live)) continue;
                DiscardEmptyTextBox(t, ui.Box, ui.Container, raiseChanged: false);
                discarded++;
            }
            catch { }
        }
        if (discarded > 0) HasUnsavedFlushChange = true;
        return discarded;
    }

    public void RebuildTextLayer() => RebuildTextLayer(notifyFlushOutcome: true, forceTeardown: false);

    private void RebuildTextLayer(bool notifyFlushOutcome, bool forceTeardown)
    {
        // persist any live edits before tearing boxes down (prevents resets).
        // §56: RELEASING - every box below is destroyed on the next line, so an
        // edited box may have its trailing empty paragraphs dropped here.
        // Audit 20.10: on an in-page rebuild, stop BEFORE clearing _textLayer/_textUi
        // when a box cannot flush so its live typed text stays on screen; only LoadPage
        // (forceTeardown: true) tears down unconditionally for a new or merged page.
        var op = forceTeardown ? TextFlushOp.SaveOrForcedReload : TextFlushOp.InPageRebuildOrSnapshot;
        if (!TextFlushSafety.ShouldProceed(op, FlushTextsGuarded(releasing: true, notify: notifyFlushOutcome, stopOnFail: !forceTeardown))) return;
        _textLayer.Children.Clear();
        _textUi.Clear();
        // §50: the reach baselines and the touch latches belong to the boxes
        // that are being destroyed. FlushTexts above has already had its last
        // look at them, so clearing here cannot lose an edit - and carrying a
        // stale baseline into a freshly built box would compare the new
        // document against an old one.
        _textReached.Clear();
        _textTouched.Clear();
        _trimRefused.Clear();   // 56.9: the release is over
        _textStoredBeforeEdit.Clear();   // 59.41
        ActiveTextBox = null;
        LastTextBox = null;
        if (_page == null) return;
        TableOps.HealDuplicateTextIds(_page);
        foreach (var t in PageLayers.TextsInPaintOrder(_page))
        {
            // §49: a text box is a XAML overlay, not a Win2D mark, so the layer
            // answer lands here instead of in a draw call. A hidden layer's box
            // is NOT BUILT AT ALL rather than built and collapsed - a
            // RichEditBox that exists is focusable, hit-testable and Tab-
            // reachable, so a collapsed one would still be a way to type into
            // a layer the user cannot see.
            // §58.10 ruling A: the one fact, PageLayers.IsVisible (hidden OR 0%).
            if (!PageLayers.IsVisible(_page, t.LayerKey)) continue;
            float lm = LayerMultiplier(t.LayerKey);
            BuildTextUi(t);
            // The multiplier rides on the CONTAINER's render opacity, which is a
            // property of this frame's visual and not of the element. 18.8's
            // "never written back" is kept because there is nothing here that
            // could write: t is only read.
            if (lm < 1f && _textUi.TryGetValue(t.Id, out var ui)) ui.Container.Opacity = lm;
        }
    }

    // Turns bare URLs into real, Ctrl+Click-able links (#20-batch3). 78.4: TextLinks decides
    // which; a box nobody changed since it was reached keeps the links it was opened with.
    private bool LinkifyBox(Guid id, RichEditBox box)
    {
        bool changed = true;
        try
        {
            if (!_textTouched.Contains(id) && _textReached.TryGetValue(id, out string? baseline) && baseline != null)
            {
                box.Document.GetText(TextGetOptions.FormatRtf, out string live);
                changed = !string.Equals(live, baseline, StringComparison.Ordinal);
            }
        }
        catch { }
        return TextLinks.Linkify(box.Document, changed);
    }

    private void RaiseTextContentChanged()
    {
        _inkCacheTextOnly = true;
        try { ContentChanged?.Invoke(); } finally { _inkCacheTextOnly = false; }
    }

    private void NoteBoxChangedSinceReach(Guid id, RichEditBox box, string? storedRtf)
    {
        try
        {
            if (!_textReached.TryGetValue(id, out string? baseline) || baseline == null) return;
            box.Document.GetText(TextGetOptions.FormatRtf, out string live);
            string stored = storedRtf ?? "";
            bool changedFromBaseline = !string.Equals(live, baseline, StringComparison.Ordinal) &&
                                       !string.Equals(live, stored, StringComparison.Ordinal);
            bool undoneAfterAutosave = string.Equals(live, baseline, StringComparison.Ordinal) &&
                                       _textStoredBeforeEdit.ContainsKey(id) &&
                                       !string.Equals(live, stored, StringComparison.Ordinal);
            if (changedFromBaseline || undoneAfterAutosave)
                RaiseTextContentChanged();
        }
        catch { }
    }

    private void BuildTextUi(TextElement t)
    {
        // §50: this box is about to be rebuilt from t.Rtf, so whatever was known
        // about the last incarnation is gone with it. BuildTextUi is called on
        // its own - SpawnTextBox, the clone path, MaterializePendingText - and
        // not only from RebuildTextLayer, so the reset belongs here as well.
        _textReached.Remove(t.Id);
        _textTouched.Remove(t.Id);
        _trimRefused.Remove(t.Id);
        _textStoredBeforeEdit.Remove(t.Id);   // 59.41

        var container = new Grid();
        container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The grip bar stays transparent (but still draggable) until the box is
        // focused, so an unselected text box shows only its text — no chrome (#3).
        var gripBrush = new SolidColorBrush(Colors.Transparent);
        var grip = new Grid
        {
            Height = 16,
            Background = gripBrush,
            CornerRadius = new CornerRadius(5, 5, 0, 0)
        };
        var dots = new TextBlock
        {
            Text = "⋮⋮",
            FontSize = 9,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.7,
            Visibility = Visibility.Collapsed
        };
        // THE GRIP'S ✕ IS GONE (11.9). It was a 22 x 16 close button that
        // DELETED the box, revealed on GotFocus and hidden on LostFocus - which
        // is the exact visibility condition 11.9's quick-action bar now runs
        // under, and that bar carries a waste bin for the same command with a
        // mark that says so. Two affordances, one condition, one job.
        //
        // Keeping it would have been actively worse than redundant. The new bar
        // teaches red-X = "Cancel Editing", which keeps the text; a ✕ four DIP
        // away that throws the box away is a trap built by this change.
        //
        // And on a TABLE CELL it was already wrong: it pushed RemoveTextAction
        // on the cell's own TextElement, and the LostFocus guard a few lines
        // below records what that costs - "an empty TABLE CELL is normal -
        // discarding it deletes the cell's TextElement and leaves the cell
        // untypeable forever (#cellfix)". The cell is where the bar deliberately
        // does not appear, so nothing replaces it there; nothing should.

        // rotate handle: drag left/right to spin the box, like image rotation (#38).
        // A real-sized hit target (the old bare 11px glyph was nearly impossible
        // to grab — misses fell through to the grip and moved the box, #11-batch2).
        var rotate = new TextBlock
        {
            Text = "⟳",
            FontSize = 11,
            Width = 34,
            Height = 16,
            TextAlignment = TextAlignment.Center,
            // Was 24, which was the width of the ✕ this rotate handle used to sit
            // to the left of. That button is gone (see above), so the reservation
            // went with it - a 24 DIP gap held open for a control that no longer
            // exists is exactly the stale artefact a removal leaves behind.
            Margin = new Thickness(0, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.75,
            Visibility = Visibility.Collapsed
        };
        ToolTipService.SetToolTip(rotate, "Drag to rotate around the centre (double-tap to reset)");
        // Rotation tracks the pointer's absolute angle around the box centre in
        // the (non-rotating) layer space — no feedback loop, no barrel rolls.
        bool rotating = false;
        double rotStartAngle = 0, rotStartDeg = 0;
        Point RotCentre() => new(
            Canvas.GetLeft(container) + container.ActualWidth / 2,
            Canvas.GetTop(container) + container.ActualHeight / 2);
        rotate.PointerPressed += (s2, e) =>
        {
            rotating = true;
            var c = RotCentre();
            var p = e.GetCurrentPoint(_textLayer).Position;
            rotStartAngle = Math.Atan2(p.Y - c.Y, p.X - c.X);
            rotStartDeg = t.Rotation;
            ((UIElement)s2).CapturePointer(e.Pointer);
            e.Handled = true;
        };
        rotate.PointerMoved += (_, e) =>
        {
            if (!rotating) return;
            var c = RotCentre();
            var p = e.GetCurrentPoint(_textLayer).Position;
            double angle = Math.Atan2(p.Y - c.Y, p.X - c.X);
            t.Rotation = (rotStartDeg + (angle - rotStartAngle) * 180.0 / Math.PI) % 360;
            container.RenderTransformOrigin = new Point(0.5, 0.5);
            container.RenderTransform = new RotateTransform { Angle = t.Rotation };
            e.Handled = true;
        };
        rotate.PointerReleased += (s2, e) =>
        {
            if (!rotating) return;
            rotating = false;
            ((UIElement)s2).ReleasePointerCaptures();
            ContentChanged?.Invoke();
            e.Handled = true;
        };
        rotate.DoubleTapped += (_, _) =>
        {
            t.Rotation = 0;
            container.RenderTransform = null;
            ContentChanged?.Invoke();
        };

        grip.Children.Add(dots);
        grip.Children.Add(rotate);
        Grid.SetRow(grip, 0);

        var box = new RichEditBox
        {
            MinWidth = 160,
            MinHeight = 40,
            FontSize = PendingFontSize,
            FontFamily = new FontFamily(PendingFontFamily),
            TextWrapping = TextWrapping.Wrap,
            IsSpellCheckEnabled = true,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        // Ink colour follows the PAGE background, not the app theme, so flipping
        // light/dark mode no longer recolours notes and new text is readable on
        // any page (#8/#16-batch3).
        // 25.4: the box's OWN colour when it has one; otherwise the page's ink
        // convention, through the one shared helper. Named boxInk rather than
        // pageInk since 25 - it is no longer always the page's answer, and a
        // name that says otherwise is how the next reader gets it wrong.
        var boxInk = TextInkFor(t);
        box.Foreground = new SolidColorBrush(boxInk);
        // 2.2: and make that Foreground, and the Transparent Background above,
        // survive WinUI's own visual states. Without this the editor paints
        // #606060 under #141413 on white paper (2.93:1) and #FFFFFF on re-open.
        PinEditorBrushes(box, boxInk);
        try
        {
            var dcf = box.Document.GetDefaultCharacterFormat();
            dcf.ForegroundColor = boxInk;
            box.Document.SetDefaultCharacterFormat(dcf);
            // headroom for script fonts whose swashes overshoot the em box —
            // Amsterdam-style faces were getting clipped (#17-batch3)
            var dpf = box.Document.GetDefaultParagraphFormat();
            dpf.SetLineSpacing(Microsoft.UI.Text.LineSpacingRule.Multiple, 1.25f);
            box.Document.SetDefaultParagraphFormat(dpf);
        }
        catch { }
        box.Padding = new Thickness(6, TableOps.CellBoxPaddingTop, 6, TableOps.CellBoxPaddingBottom);

        // 43.1: CAPTURED BEFORE THE TEMPLATE CAN TOUCH IT. The restore below
        // reads THIS string and not t.Rtf, because FlushTexts may run in the
        // window between here and Loaded and would then have written the
        // already-flattened document over the model - leaving the restore
        // comparing a flattened copy against itself and finding nothing wrong.
        string builtFrom = t.Rtf ?? "";
        if (!string.IsNullOrEmpty(t.Rtf))
        {
            try
            {
                if (t.TableId != null) TextTrim.LoadCellDocument(box.Document, t.Rtf);
                else box.Document.SetText(TextSetOptions.FormatRtf, t.Rtf);
            }
            catch { }
        }
        // 25.2: THE FIELD WINS OVER THE RTF, AND THIS IS WHERE THAT IS DECIDED.
        // The RTF carries a colour of its own - Quill writes the page ink into
        // the default character format, so it comes back as a colortbl plus cf1 -
        // and SetText above has just restored it. A box that has been given a
        // colour therefore has to be stamped AFTER the words are in, or the RTF's
        // stale colour would beat the field on screen while the canvas and both
        // exporters used the field. That split is the whole defect 25 closes.
        //
        // Only when the box HAS a colour. A box that has never been given one is
        // left exactly as it was, so the per-run colours the format bar's own
        // picker can set still show, and no existing note changes.
        bool isHeaderCell = TableOps.IsHeaderCell(_page, t);
        if (t.TextColor is { Length: > 0 }) StampTextColour(box, boxInk);
        box.FontWeight = isHeaderCell ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;

        // 43.1: AND PUT THE RUN COLOURS BACK ONCE THE TEMPLATE HAS APPLIED.
        //
        // 40.5 measured the destruction and this is the answer to it.
        // box.Foreground is set above on a RichEditBox that is not yet in the
        // tree; when the template applies, WinUI pushes that brush into the
        // RichEdit document and flattens every run colour SetText has just
        // restored. FlushTexts then serialises the flattened document over the
        // model. The colour is not merely unexported - it is destroyed, and the
        // destruction is saved, which is why 3.3's four emitters would
        // otherwise be reading a value that no longer exists by the time any of
        // them is asked.
        //
        // Loaded is the first moment the template is guaranteed to have
        // applied - 40.5's own probe read the flattened document there - so
        // this is where the built-from document goes back in.
        //
        // THREE GUARDS, each closing a way this could do harm:
        //
        //   ONCE. Loaded fires again on re-parenting, and a second restore
        //   would throw away every edit made since the first.
        //
        //   ONLY ON AN ACTUAL LOSS OF A CHOSEN COLOUR. RunColoursLost answers
        //   false for a box whose only run colours came from the machinery -
        //   106 of the 106 stored notes 43.2 sampled. Those go on being
        //   flattened to the CURRENT page's ink, which is the USEFUL half of
        //   the very mechanism 40.5 describes and the half that must not be
        //   taken away: it is what repaints a note when its page is recoloured.
        //
        //   78.10: OR OF A SIZE, BOLD OR ITALIC. The template also puts every word
        //   at box.FontSize, which is the size the NEXT box will have and not this
        //   one's, so a heading came back the size of its body and an edit then
        //   stored it that way. Such a box takes the current ink after the words go
        //   back, so the useful half above still happens.
        //
        //   ONLY ON UNTOUCHED TEXT. RunColoursLost requires the CHARACTERS to
        //   be identical, so a box the user has already typed into answers
        //   false and is left alone. A restore cannot overwrite a keystroke.
        bool coloursRestored = false;
        bool restoringColours = false;
        int probeLoadedCount = 0;
        box.Loaded += (_, _) =>
        {
            probeLoadedCount++;
            if (coloursRestored || builtFrom.Length == 0)
            {
                if (GeometryProbe.On)
                    GeometryProbe.Write("[3.3]", $"id={t.Id} loaded#{probeLoadedCount} SKIPPED latched={coloursRestored} builtFromLen={builtFrom.Length}");
                return;
            }
            coloursRestored = true;
            try
            {
                box.Document.GetText(TextGetOptions.FormatRtf, out string live);
                bool lost = RtfRunParser.RunColoursLost(builtFrom, live);
                // §46.2: the ONE reading that separates §44.3's two candidates.
                // lost=false here means the document is NOT yet flattened at
                // Loaded, so the flatten arrives afterwards - and the latch
                // above has already disarmed this handler for good.
                if (GeometryProbe.On)
                    GeometryProbe.Write("[3.3]", $"id={t.Id} loaded#{probeLoadedCount} lost={lost} live={ProbeCtbl(live)} built={ProbeCtbl(builtFrom)}"
                        + $"{System.Environment.NewLine}      why: {RtfRunParser.RunColoursLostWhy(builtFrom, live)}");
                if (!lost && !RtfRunParser.RunFormatLost(builtFrom, live)) return;
                restoringColours = true;
                try
                {
                    // 25.2's order, repeated: the field still wins over the RTF, so
                    // a box that has a whole-box colour is re-stamped after the
                    // words go back in exactly as it was on the way through above.
                    bool ownColour = t.TextColor is { Length: > 0 };
                    TextStamp.PutBack(box.Document, builtFrom, t.TableId != null,
                        ownColour || !RtfRunParser.HasChosenRunColour(builtFrom) ? boxInk : null, isHeaderCell);
                }
                finally { restoringColours = false; }
                if (GeometryProbe.On)
                    GeometryProbe.Write("[3.3]", $"id={t.Id} RESTORED");
            }
            catch (System.Exception ex)
            {
                if (GeometryProbe.On)
                    GeometryProbe.Write("[3.3]", $"id={t.Id} THREW {ex.GetType().Name}: {ex.Message}");
            }
        };
        // §46.2 probe only: read the document back once layout has settled. If
        // this shows a flattened colour table on a box whose Loaded reported
        // lost=false, the ordering is established rather than inferred.
        if (GeometryProbe.On)
        {
            box.Loaded += (_, _) => box.DispatcherQueue?.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try
                    {
                        box.Document.GetText(TextGetOptions.FormatRtf, out string later);
                        GeometryProbe.Write("[3.3]", $"id={t.Id} afterLayout={ProbeCtbl(later)}");
                    }
                    catch { }
                });
        }

        // table cells: no drag grip, and the box must not spill past its row (#24-batch3)
        bool isCell = t.TableId != null;
        if (isCell)
        {
            box.MinWidth = 0;
            box.Width = t.Width;
            grip.Height = 0;
            box.MinHeight = 0;
            var cellTable = _page?.Shapes.FirstOrDefault(sh => sh.Id == t.TableId);
            if (cellTable != null)
            {
                var rhs = TableRowHeights(cellTable);
                int rr = Math.Clamp(t.TableRow, 0, rhs.Length - 1);
                int rspan = Math.Clamp(Math.Max(1, t.CellRowSpan), 1, rhs.Length - rr);
                double spanH = 0;
                for (int i = 0; i < rspan; i++) spanH += rhs[rr + i];
                double cellBoxH = TableOps.CellBoxHeight(spanH);
                box.MaxHeight = cellBoxH;   // span-aware: merged cells cap at ALL spanned rows (B3)
                box.MinHeight = cellBoxH;   // empty cell's hit target fills the row (B3)
                if (Math.Abs(cellTable.Rotation) > 0.01)
                {
                    // ride the table's rotation (#tablerot): rotate the cell
                    // origin about the table centre, then spin the box itself
                    double ang = cellTable.Rotation * Math.PI / 180.0;
                    double tcx = cellTable.X + cellTable.W / 2, tcy = cellTable.Y + cellTable.H / 2;
                    double dxr = t.X - tcx, dyr = t.Y - tcy;
                    double rx = tcx + dxr * Math.Cos(ang) - dyr * Math.Sin(ang);
                    double ry = tcy + dxr * Math.Sin(ang) + dyr * Math.Cos(ang);
                    container.RenderTransformOrigin = new Point(0, 0);
                    container.RenderTransform = new CompositeTransform
                    { Rotation = cellTable.Rotation, TranslateX = rx - t.X, TranslateY = ry - t.Y };
                }
            }
            box.ContextRequested += (_, ce) =>
            {
                if (ce.TryGetPosition(this, out var pt))
                {
                    ce.Handled = true;
                    ContextMenuRequested?.Invoke(pt);
                }
            };
            // rows grow with the content, Word-style (B1)
            box.TextChanged += (_, _) => AutoGrowCellRow(t, box);
            box.Loaded += (_, _) =>
            {
                if (cellTable == null || !_tablesPendingLoadedRefit.Contains(cellTable.Id)) return;
                if (CellRequiredHeightForRefit(t) > 0)
                    AutoGrowCellRow(t, box);
                if (_page != null && _page.Texts.Where(x => x.TableId == cellTable.Id)
                    .All(x => !_textUi.TryGetValue(x.Id, out var u) || u.Box.IsLoaded))
                    _tablesPendingLoadedRefit.Remove(cellTable.Id);
            };
            // Undo: one coalesced TableLayoutAction per focus session, not one
            // per keystroke (B1). Snapshot on GotFocus, push the delta on
            // LostFocus — this handler is attached BEFORE any FlushTexts-
            // triggered rebuild can run in the same LostFocus chain (spec D).
            List<double>? rowSnap = null;
            double hSnap = 0;
            box.GotFocus += (_, _) =>
            {
                if (cellTable != null) { rowSnap = TableRowHeights(cellTable).ToList(); hSnap = cellTable.H; }
            };
            box.LostFocus += (_, _) =>
            {
                if (cellTable == null || rowSnap == null || _page == null) return;
                var snap = rowSnap;
                rowSnap = null;
                var cur = TableRowHeights(cellTable).ToList();
                bool grew = Math.Abs(cellTable.H - hSnap) > 0.5;
                if (!grew)
                    for (int i = 0; i < cur.Count && i < snap.Count; i++)
                        if (Math.Abs(cur[i] - snap[i]) > 0.5) { grew = true; break; }
                if (!grew) return;
                var colW = TableColWidths(cellTable).ToList();
                PushAction(new TableLayoutAction(cellTable,
                    colW, snap, cellTable.W, hSnap,
                    colW, cur, cellTable.W, cellTable.H), _page, alreadyDone: true);
            };
            // an overflowing cell may still scroll internally while edited —
            // safety net for content that outruns a mid-typing measurement (B3)
            box.GotFocus += (_, _) => ScrollViewer.SetVerticalScrollMode(box, ScrollMode.Enabled);
            box.LostFocus += (_, _) => ScrollViewer.SetVerticalScrollMode(box, ScrollMode.Disabled);
        }
        else
        {
            // Free bubbles start at the familiar width and GROW WITH THE TEXT,
            // up to a ceiling of half the physical screen but never past the
            // app-window edge. The ceiling is snapshotted once per box, so a
            // later window resize only affects NEW boxes (#15). RichEditBox
            // does not reliably auto-size horizontally in wrap mode, so the
            // width is measured explicitly from the text on every change.
            // Height auto-sizes for EVERY free bubble — pinned and legacy
            // fixed-width boxes included (A1); their width phase is skipped
            // inside AutoSizeBubble.
            var sizeState = new BubbleSizeState();
            if (t.WidthPinned)
            {
                box.Width = t.Width;   // the user dragged the width grip — keep it
            }
            else if (t.AutoWidth)
            {
                if (t.MaxWidth <= 0 || t.MaxWidth < 200) t.MaxWidth = ComputeBubbleMaxWidth(t.X);
                box.MaxWidth = t.MaxWidth;
                box.MinWidth = Math.Min(t.MaxWidth, 200);
            }
            else
            {
                box.Width = t.Width;   // pre-feature boxes never re-wrap (#15)
            }
            AutoSizeBubble(t, box, sizeState);                     // size to current content
            box.TextChanged += (_, _) => AutoSizeBubble(t, box, sizeState);
            box.Loaded += (_, _) => AutoSizeBubble(t, box, sizeState);   // re-measure once real layout exists
        }

        // The RichEditBox's inner ScrollViewer grabbed the wheel through direct
        // manipulation, so the routed event never surfaced: bubbles dead-ended
        // scrolling entirely, and text mode paid DManip's ~1 s scroll-chaining
        // delay (#13-batch4). Free bubbles auto-grow and never scroll inside —
        // disable the inner ScrollViewer and hand every wheel to the canvas.
        ScrollViewer.SetVerticalScrollMode(box, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollMode(box, ScrollMode.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Hidden);
        ScrollViewer.SetZoomMode(box, ZoomMode.Disabled);
        container.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, we) =>
        {
            OnPointerWheel(_canvas, we);
            we.Handled = true;
        }), true);

        // Ctrl+Click opens links (#20-batch3)
        box.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, pe) =>
        {
            if (!pe.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) return;
            try
            {
                var pt = pe.GetCurrentPoint(box).Position;
                var link = TextLinks.TargetAt(box.Document.GetRangeFromPoint(pt, Microsoft.UI.Text.PointOptions.ClientCoordinates));
                if (!string.IsNullOrEmpty(link))
                {
                    _ = Windows.System.Launcher.LaunchUriAsync(new Uri(link));
                    pe.Handled = true;
                }
            }
            catch { }
        }), true);

        Grid.SetRow(box, 1);

        container.Children.Add(grip);
        container.Children.Add(box);
        Canvas.SetLeft(container, t.X);
        Canvas.SetTop(container, t.Y);
        if (Math.Abs(t.Rotation) > 0.01)
        {
            container.RenderTransformOrigin = new Point(0.5, 0.5);
            container.RenderTransform = new RotateTransform { Angle = t.Rotation };
        }

        bool selFlyoutHooked = false;
        bool ctxFlyoutHooked = false;
        box.GotFocus += (_, _) =>
        {
            // §50: THE MOMENT THIS BOX WAS REACHED. Every edit path in the app
            // arrives through ActiveTextBox or LastTextBox, and both are
            // assigned here and nowhere else, so this is the one gate every
            // change has to pass - typing, paste, dictation, the AI rewrite, the
            // symbol picker, and all of the format bar. Recording the document
            // as it stands NOW is what lets FlushTexts tell an edit from a
            // click that changed nothing.
            TableOps.ClearStaleTextSelectionOnFocus(_selTexts, t);
            NoteTextReached(t.Id, box);
            if (!selFlyoutHooked && box.SelectionFlyout != null)
            {
                selFlyoutHooked = true;
                box.SelectionFlyout.Closed += (_, _) => NoteBoxChangedSinceReach(t.Id, box, t.Rtf);
            }
            if (!ctxFlyoutHooked && box.ContextFlyout != null)
            {
                ctxFlyoutHooked = true;
                box.ContextFlyout.Closed += (_, _) => NoteBoxChangedSinceReach(t.Id, box, t.Rtf);
            }
            ActiveTextBox = box;
            LastTextBox = box;
            ActiveTextChanged?.Invoke(box);
        };
        // §59.4 (TODO 8.20): the box's own Paste event goes to MainWindow, which
        // is the one owner of a paste into a focused box.
        box.Paste += (_, e) => TextBoxPasting?.Invoke(box, e);
        box.AddHandler(UIElement.DropEvent, new DragEventHandler((_, _) => NoteTextTouched(t.Id)), true);
        bool ctrlCheckQueued = false;
        box.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, ke) =>
        {
            if (restoringColours || ctrlCheckQueued) return;
            if (ke.Key is Windows.System.VirtualKey.Control
                or Windows.System.VirtualKey.LeftControl
                or Windows.System.VirtualKey.RightControl
                or Windows.System.VirtualKey.Shift
                or Windows.System.VirtualKey.LeftShift
                or Windows.System.VirtualKey.RightShift) return;
            var down = Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool ctrl = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control) & down) == down;
            bool alt = (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu) & down) == down;
            if (!ctrl || alt) return;
            ctrlCheckQueued = true;
            if (DispatcherQueue?.TryEnqueue(() =>
            {
                ctrlCheckQueued = false;
                if (!restoringColours && IsLiveTextBox(box))
                    NoteBoxChangedSinceReach(t.Id, box, t.Rtf);
            }) != true)
                ctrlCheckQueued = false;
        }), true);
        box.TextChanged += (_, _) =>
        {
            if (!restoringColours && t.TableId != null && string.IsNullOrEmpty(t.Rtf))
            {
                try
                {
                    var st = box.Document.GetRange(0, 0);
                    st.Expand(Microsoft.UI.Text.TextRangeUnit.Story);
                    st.GetText(TextGetOptions.None, out string storyPlain);
                    if (storyPlain.Length > 1) NoteTextTouched(t.Id);
                }
                catch { NoteTextTouched(t.Id); }
            }
            // typing never moves ink: raise the change without nuking the
            // ink cache, which stuttered text entry on big pages (#13-batch4)
            _inkCacheTextOnly = true;
            try { ContentChanged?.Invoke(); } finally { _inkCacheTextOnly = false; }
            // 59.42: a box a paste made, undone back to empty, goes whole. Only
            // that box, and only after the control's own undo has run.
            if (_pasteBorn is { } pb && ReferenceEquals(pb.Box, box))
            {
                if (NotePastedBoxTextChanged(pb))
                    DispatcherQueue.TryEnqueue(() => RemovePastedBoxIfUndone(pb));
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (_page == null) return;
            // an empty TABLE CELL is normal — discarding it deletes the cell's
            // TextElement and leaves the cell untypeable forever (#cellfix)
            if (t.TableId != null) return;
            box.Document.GetText(TextGetOptions.None, out string plain);
            if (string.IsNullOrWhiteSpace(plain))
                DiscardEmptyTextBox(t, box, container, raiseChanged: true);   // round 8: the one discard, shared with a release
        };

        var rGrip = new Border
        {
            Width = 11,
            Background = new SolidColorBrush(Color.FromArgb(110, Accent.R, Accent.G, Accent.B)),
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 4, -13, 4),
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(rGrip, 1);
        ToolTipService.SetToolTip(rGrip, "Drag to change the text box width");

        // Reveal the grip / close / resize handle only while this box is focused.
        box.GotFocus += (_, _) =>
        {
            gripBrush.Color = Color.FromArgb(60, Accent.R, Accent.G, Accent.B);
            dots.Visibility = Visibility.Visible;
            rotate.Visibility = Visibility.Visible;
            rGrip.Visibility = t.TableId == null ? Visibility.Visible : Visibility.Collapsed;
        };
        box.LostFocus += (_, _) =>
        {
            gripBrush.Color = Colors.Transparent;
            dots.Visibility = Visibility.Collapsed;
            rotate.Visibility = Visibility.Collapsed;
            rGrip.Visibility = Visibility.Collapsed;
            if (LinkifyBox(t.Id, box)) RaiseTextContentChanged();   // bare URLs become real links on commit (#20-batch3)
            NoteBoxChangedSinceReach(t.Id, box, t.Rtf);
            // release active status once focus has truly left, so the format
            // bar stops lingering (#19-batch3). Format-bar buttons don't steal
            // focus, so this only fires for real focus moves.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(ActiveTextBox, box) && box.FocusState == FocusState.Unfocused)
                {
                    ActiveTextBox = null;
                    ActiveTextChanged?.Invoke(null);
                }
            });
        };
        rGrip.ManipulationMode = ManipulationModes.TranslateX;
        rGrip.ManipulationDelta += (_, e) =>
        {
            double cur = double.IsNaN(box.Width) ? box.ActualWidth : box.Width;
            box.Width = Math.Max(120, cur + e.Delta.Translation.X);
            // wrap changes must be visible DURING the drag (spec D)
            if (t.TableId == null) AutoSizeBubbleHeight(t, box);
        };
        rGrip.ManipulationCompleted += (_, _) =>
        {
            // box.Width is NaN (auto) until a drag has set it - a plain tap on the
            // grip used to store that NaN, which the serialiser refuses. Same guard
            // as the notebook-panel grip: the measured width, and nothing non-finite.
            double gw = double.IsFinite(box.Width) ? box.Width : box.ActualWidth;
            if (double.IsFinite(gw) && gw > 0) t.Width = gw;
            t.WidthPinned = true;   // an explicit drag opts out of auto-sizing (#15-batch4)
            t.AutoWidth = false;
            ContentChanged?.Invoke();
        };
        container.Children.Add(rGrip);

        double startX = 0, startY = 0;
        grip.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateY;
        grip.ManipulationStarted += (_, e) =>
        {
            if (rotating) { e.Complete(); return; }   // rotate wins; never also move (#11-batch2)
            startX = Canvas.GetLeft(container);
            startY = Canvas.GetTop(container);
        };
        grip.ManipulationDelta += (_, e) =>
        {
            if (rotating) return;
            // deltas are reported in the grip's local space, which is already
            // world units (the text layer's RenderTransform maps screen->world)
            Canvas.SetLeft(container, Canvas.GetLeft(container) + e.Delta.Translation.X);
            Canvas.SetTop(container, Canvas.GetTop(container) + e.Delta.Translation.Y);
            // 11.9: the quick actions ride above this box. A Canvas.Left change
            // fires no SizeChanged, so the drag says so itself. The position is
            // already set above, so the bounds this reads are the new ones.
            RaiseEditingGeometry(box);
        };
        grip.ManipulationCompleted += (_, _) =>
        {
            if (rotating || _page == null) return;
            double nx = Canvas.GetLeft(container), ny = Canvas.GetTop(container);
            if (Math.Abs(nx - startX) > 0.5 || Math.Abs(ny - startY) > 0.5)
            {
                PushAction(new MoveTextAction(t, startX, startY, nx, ny), _page);
                ContentChanged?.Invoke();
            }
        };

        // 11.9: the quick-action bar is placed off this container's world rect,
        // so it has to move when the container does. SizeChanged rather than the
        // box's TextChanged, because AutoSizeBubble sets Width and Height and
        // ActualWidth does not follow until layout has run - a bar placed from
        // the pre-layout size lags the bubble by a frame on every keystroke.
        container.SizeChanged += (_, _) => RaiseEditingGeometry(box);

        _textLayer.Children.Add(container);
        _textUi[t.Id] = (container, box);
        box.Opacity = TextShare(t);   // 76.8: a box built while something else is selected is grey from the start
    }

    // Whether an equation bitmap's ink is dark — sampled once per image and
    // cached, so the draw-time invert knows when the page and ink clash (#eq).
    private readonly Dictionary<string, bool> _eqInkDark = new();
    private bool EquationInkIsDark(string path, CanvasBitmap bmp)
    {
        if (_eqInkDark.TryGetValue(path, out bool dark)) return dark;
        try
        {
            var px = bmp.GetPixelColors();
            long lum = 0, n = 0;
            for (int i = 0; i < px.Length; i += 7)   // sparse sample is plenty
            {
                if (px[i].A < 128) continue;
                lum += (px[i].R * 3 + px[i].G * 6 + px[i].B) / 10;
                n++;
            }
            dark = n == 0 || lum / Math.Max(1, n) < 128;
        }
        catch { dark = true; }
        _eqInkDark[path] = dark;
        return dark;
    }

    public PenStroke? HitStroke(Vector2 pos, float tol)
    {
        if (_page == null) return null;
        var cand = StrokeCandidates(pos.X - tol, pos.Y - tol, pos.X + tol, pos.Y + tol);
        // §58.5: on a page with layers, the topmost DRAWN stroke by the plan; a
        // hidden layer's ink is not there to tap. A one-layer page keeps this
        // method's historical answer - the FIRST hit in list order - except that
        // a hidden layer's ink no longer answers there either.
        var plan = CurrentDrawPlan(_page);
        bool multi = plan.LayerCount > 1;
        PenStroke? best = null;
        int bestStep = -1, bestIdx = -1;
        for (int k = 0; k < _page.Strokes.Count; k++)
        {
            var s = _page.Strokes[k];
            if (cand != null && !cand.Contains(s)) continue;
            // §58.10 ruling A: the plan's drawn fact, asked first on every page.
            // Kept as a forward walk (not LayerPick.Topmost) only because a
            // one-layer page answers with the FIRST hit in list order here.
            if (!plan.IsDrawn(s.LayerKey)) continue;
            int step = plan.StepOf(DrawStepKind.Strokes, s.LayerKey);
            if (multi && best != null && !DrawPlan.IsAbove(step, k, bestStep, bestIdx)) continue;
            // cheap bbox reject before the per-point scan (FindStrokeNear has
            // always done this; HitStroke was the one path that didn't)
            s.GetBounds(out float mnX, out float mnY, out float mxX, out float mxY);
            if (pos.X < mnX - tol || pos.X > mxX + tol || pos.Y < mnY - tol || pos.Y > mxY + tol) continue;
            bool hit = false;
            for (int i = 0; i < s.Points.Count - 1 && !hit; i++)
            {
                var from = new Vector2(s.Points[i].X, s.Points[i].Y);
                var to = new Vector2(s.Points[i + 1].X, s.Points[i + 1].Y);
                hit = GeometryUtil.DistToSegment(pos, from, to) <= tol;
            }
            if (!hit) continue;
            if (!multi) return s;
            best = s; bestStep = step; bestIdx = k;
        }
        return best;
    }

    private void OnCanvasTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_page == null || _replaying) return;
        var pos = ToWorld(e.GetPosition(_canvas));
        float tol = 10f / ViewZoom;

        var hitStroke = HitStroke(pos, tol);
        // §58.5: a touch tap that lands where a shape on a HIGHER layer covers
        // the stroke is the shape's, so it goes to the shape branch below.
        bool touchShape = e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch && !HandDrawMode;
        if (hitStroke != null && touchShape && _page.Layers is { Count: > 1 } &&
            HitShape(pos, tol) is { } overShape && ShapeLayerAbove(overShape, hitStroke))
            hitStroke = null;
        if (hitStroke != null)
        {
            StrokeTapped?.Invoke(hitStroke);
            e.Handled = true;
            return;
        }

        if (e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch && !HandDrawMode)
        {
            var hitShape = HitShape(pos, tol);
            if (hitShape != null)
            {
                if (_activeShape != hitShape)
                {
                    _activeShape = hitShape;
                    ClearSelection();
                    _canvas.Invalidate();
                }
                e.Handled = true;
            }
            else if (hitShape == null)
            {
                if (_activeShape != null)
                {
                    _activeShape = null;
                    _canvas.Invalidate();
                }
            }
        }
    }

    // §59.5 (TODO 8.22): the words on one line. This walker used to keep every
    // character that was not a brace or a control word, so the font table, the
    // colour table and the generator string came out as words - the gallery
    // card run 26 saw, the table fit's measure and the cell merge's text.
    private static string StripRtf(string rtf) => RtfPlainText.OneLine(rtf);

    private void OnCanvasDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_page == null || _replaying) return;
        var screen = e.GetPosition(_canvas);
        var pos = ToWorld(new Vector2((float)screen.X, (float)screen.Y));

        // §58.10 ruling A: a table on a layer that draws nothing has no divider
        // to double-tap - the same drawn fact every pick reads.
        var tapPlan = CurrentDrawPlan(_page);
        foreach (var shape in _page.Shapes)
        {
            if (shape.Kind == ShapeKind.Table && !shape.Locked && tapPlan.IsDrawn(shape.LayerKey) &&
                !IsUnderAnotherShape(shape, pos, 10f / ViewZoom) &&
                HitTableDivider(shape, pos, Math.Max(12f, 8f / ViewZoom), out int col, out int row))
            {
                if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;
                if (col > 0)
                {
                    int targetCol = col - 1; // Double tap divider col -> resizes column col-1
                    double maxTextWidth = 0;
                    foreach (var text in _page.Texts)
                    {
                        if (text.TableId == shape.Id && text.TableCol == targetCol)
                        {
                            string txt = StripRtf(text.Rtf);
                            if (string.IsNullOrEmpty(txt)) continue;

                            using var layout = new CanvasTextLayout(_canvas, txt, new CanvasTextFormat { FontSize = 16f }, 1000, 1000);
                            maxTextWidth = Math.Max(maxTextWidth, layout.LayoutBounds.Width);
                        }
                    }

                    double newColW = Math.Clamp(maxTextWidth + 32, 60, 800);
                    var colW = TableColWidths(shape).ToList();
                    var rowH = TableRowHeights(shape).ToList();
                    var oldColW = colW.ToList();
                    double oldW = shape.W, oldH = shape.H;

                    double diff = newColW - colW[targetCol];
                    colW[targetCol] = newColW;
                    double newW = shape.W + diff;
                    shape.TColW = colW.ToList();
                    shape.TRowH = rowH.ToList();
                    shape.W = newW;
                    TableOps.SyncTableCellsToGrid(_page, shape);
                    RebuildTextLayer();
                    RefitTableRowsGrowOnly(shape);

                    PushAction(new TableLayoutAction(shape, oldColW, rowH, oldW, oldH,
                        TableColWidths(shape).ToList(), TableRowHeights(shape).ToList(), shape.W, shape.H), _page, alreadyDone: true);
                    _canvas.Invalidate();
                    ContentChanged?.Invoke();
                    e.Handled = true;
                    return;
                }
                if (row > 0)
                {
                    // row-fit, mirroring the column-fit above (B1): shrink/grow
                    // row row-1 to the exact height its cells' text needs (no fixed floor)
                    int targetRow = row - 1;
                    double minRowH = TableRowMinHeight(shape, targetRow);
                    double newRowH = TableOps.ClampRowHeight(minRowH, minRowH);
                    var colW2 = TableColWidths(shape).ToList();
                    var rowH2 = TableRowHeights(shape).ToList();
                    var oldRowH = rowH2.ToList();

                    double diff = newRowH - rowH2[targetRow];
                    if (Math.Abs(diff) < 0.5) { e.Handled = true; return; }
                    rowH2[targetRow] = newRowH;
                    double newH = shape.H + diff;

                    PushAction(new TableLayoutAction(shape, colW2, oldRowH, shape.W, shape.H, colW2, rowH2, shape.W, newH), _page);
                    ReflowTableCells(shape);
                    _canvas.Invalidate();
                    ContentChanged?.Invoke();
                    e.Handled = true;
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Flattens a page to PNG bytes off the UI thread. <paramref name="cropToContent"/>
    /// frames the drawn content instead of the page origin — what a gallery cover
    /// wants, since a wide cover strip of an empty page corner shows nothing.
    /// Returns null when there is nothing to draw, so callers can fall back.
    /// </summary>
    public static byte[]? RenderPageThumbnail(NotePage page, int targetWidth, int targetHeight, bool cropToContent = false, Color? backgroundOverride = null)
    {
        var device = CanvasDevice.GetSharedDevice();
        if (device == null) return null;
        try
        {
            double srcX = 0, srcY = 0, srcW = 1200, srcH = 900;
            if (cropToContent && !TryContentBounds(page, targetWidth, targetHeight,
                                                   out srcX, out srcY, out srcW, out srcH))
                return null;

            using var rt = new CanvasRenderTarget(device, targetWidth, targetHeight, 96);
            using (var ds = rt.CreateDrawingSession())
            {
                // A cover thumbnail composites the ink OVER the notebook's identity
                // colour, not the page's own (usually dark) background, so the card
                // reads as "notebook colour with a preview of ink on it" (#coverfix).
                var bg = backgroundOverride ?? PaperTextures.Ground(page.Paper, ColorUtil.Parse(page.Background));
                ds.Clear(bg);

                // With an override the page's ink can vanish against the notebook
                // colour, so pick ONE contrast ink from the fill's luminance and
                // draw the whole preview in it; the true page keeps its own colours.
                Color? forceInk = backgroundOverride is Color ob
                    ? ((0.299 * ob.R + 0.587 * ob.G + 0.114 * ob.B) / 255.0 > 0.5
                        ? Color.FromArgb(255, 0x1B, 0x1A, 0x18)
                        : Color.FromArgb(255, 0xF4, 0xF2, 0xEC))
                    : (Color?)null;

                // content framing fits exactly; the origin framing letterboxes
                float scale = cropToContent
                    ? (float)(targetWidth / srcW)
                    : Math.Min((float)(targetWidth / srcW), (float)(targetHeight / srcH));
                ds.Transform = Matrix3x2.CreateTranslation((float)-srcX, (float)-srcY) *
                               Matrix3x2.CreateScale(scale);

                // Text carries no colour of its own here — the RTF run colours are
                // dropped by StripRtf — so contrast against the page background.
                double lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
                var textCol = forceInk ?? (lum > 0.5
                    ? Color.FromArgb(255, 0x1B, 0x1A, 0x18)
                    : Color.FromArgb(255, 0xF4, 0xF2, 0xEC));

                // §49.8: BOTTOM LAYER FIRST, and within a layer the page's own
                // type order. 49.6 taught this path the layer MULTIPLIER and left
                // it walking the three lists flat, so a REORDERED page and its
                // gallery card disagreed about what was on top - 49.1's hazard,
                // one cache further out, exactly where 49.6 found the last one.
                //
                // Unlike the live draw loop this renders ONCE, so it can afford
                // PageLayers.InOrder: the same seam the panel reads and PSD
                // export will iterate. A page with one layer yields ONE bucket
                // holding these three lists in this order, so every cached PNG
                // stays bit-identical and nothing is invalidated.
                //
                // §58.4: now through DrawPlan.Sequence, the SAME order the
                // canvas walks - InOrder's buckets, with every layer's text
                // after all ink as it is on the glass (58.2 item 3). The
                // thumbnail has never drawn oil paint, so the Paint step is
                // skipped. With one layer the sequence is shapes, strokes,
                // texts in list order, exactly the old walk.
                foreach (var (step, element) in DrawPlan.For(page).Sequence(page))
                {
                    float lm = step.Multiplier;
                    switch (element)
                    {
                        case ShapeElement sh:
                        {
                            var color = ThumbFade(forceInk ?? ColorUtil.Parse(sh.Color), lm);
                            ds.DrawRectangle(new Rect(sh.X, sh.Y, Math.Max(1, sh.W), Math.Max(1, sh.H)), color, Math.Max(1f, sh.Size));
                            break;
                        }
                        case PenStroke s:
                        {
                            var color = ThumbFade(forceInk ?? ColorUtil.Parse(s.Color), lm);
                            if (PenRenderVersion.UsesStampEngine(s))
                            {
                                StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, color, 1f, PenQualityLevel.Fast);
                            }
                            else
                            {
                                for (int i = 1; i < s.Points.Count; i++)
                                {
                                    ds.DrawLine(new Vector2(s.Points[i - 1].X, s.Points[i - 1].Y), new Vector2(s.Points[i].X, s.Points[i].Y), color, s.Size);
                                }
                            }
                            break;
                        }
                        case TextElement t:
                        {
                            // §59.5: the box's words, one line per paragraph
                            // as on the page - never its RTF (TODO 8.22).
                            string txt = RtfPlainText.Extract(t.Rtf);
                            if (string.IsNullOrEmpty(txt)) continue;
                            using var layout = new CanvasTextLayout(device, txt,
                                new CanvasTextFormat
                                {
                                    FontSize = 16f,
                                    FontWeight = TableOps.IsHeaderCell(page, t)
                                        ? Microsoft.UI.Text.FontWeights.Bold
                                        : Microsoft.UI.Text.FontWeights.Normal
                                },
                                (float)Math.Max(24, t.Width), 4000);
                            ds.DrawTextLayout(layout, (float)t.X, (float)t.Y, ThumbFade(textCol, lm));
                            break;
                        }
                    }
                }
            }

            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var task = rt.SaveAsync(stream, CanvasBitmapFileFormat.Png).AsTask();
            task.Wait();
            var bytes = new byte[stream.Size];
            using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
            {
                var loadTask = reader.LoadAsync((uint)stream.Size).AsTask();
                loadTask.Wait();
                reader.ReadBytes(bytes);
            }
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>§49.6: the thumbnail's layer answer, and it is the SAME
    /// question <see cref="LayerMultiplier"/> asks - <see cref="PageLayers.EffectiveOpacity"/>
    /// - because §49.1's whole point is that a hidden layer and a zero-opacity
    /// layer are one fact with one answer.
    ///
    /// <para>Static, because the thumbnail render is: it has a page and no
    /// surface. That is exactly why this path missed layers in the first place -
    /// it is the one draw loop in this file that cannot reach the instance
    /// method, and so it quietly went on drawing everything.</para>
    ///
    /// <para>A page with no Layers array answers 1 for every key, so every
    /// thumbnail ever rendered stays bit-identical and no cached PNG is
    /// invalidated by this existing.</para></summary>
    private static float ThumbLayerMul(NotePage page, int layerKey)
        => PageLayers.EffectiveOpacity(page, layerKey);

    /// <summary>Applies a layer multiplier to a thumbnail mark's ALPHA. The
    /// thumbnail has always drawn flat colour and dropped each element's own
    /// opacity; this does not change that, it only lets a faded LAYER read as
    /// faded on the card. At a multiplier of 1 the colour is returned
    /// untouched, so nothing that has no layers changes by a single byte.</summary>
    private static Color ThumbFade(Color c, float mul)
        => mul >= 1f ? c : Color.FromArgb((byte)Math.Round(c.A * Math.Clamp(mul, 0f, 1f)), c.R, c.G, c.B);

    // Union of everything drawn on the page, padded and then grown to the
    // target's aspect ratio so the fit is exact without cropping. Growing in
    // height anchors the top: notes read downward, so the top is what matters.
    //
    // §49.6: hidden layers are left OUT of the union. A cover thumbnail that
    // cropped to content would otherwise frame the empty space where a hidden
    // layer's ink used to be, which is the same defect one step removed.
    private static bool TryContentBounds(NotePage page, int targetWidth, int targetHeight,
                                         out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        void Add(double ax, double ay, double bx, double by)
        {
            if (ax < x0) x0 = ax;
            if (ay < y0) y0 = ay;
            if (bx > x1) x1 = bx;
            if (by > y1) y1 = by;
        }

        foreach (var s in page.Strokes)
        {
            if (s.Points.Count == 0) continue;
            if (ThumbLayerMul(page, s.LayerKey) <= 0f) continue;
            s.GetBounds(out float a, out float b, out float c, out float d);
            float pad = PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : s.Size * 0.5f;
            Add(a - pad, b - pad, c + pad, d + pad);
        }
        foreach (var sh in page.Shapes)
        {
            if (ThumbLayerMul(page, sh.LayerKey) <= 0f) continue;
            Add(Math.Min(sh.X, sh.X + sh.W), Math.Min(sh.Y, sh.Y + sh.H),
                Math.Max(sh.X, sh.X + sh.W), Math.Max(sh.Y, sh.Y + sh.H));
        }
        foreach (var t in page.Texts)
        {
            if (ThumbLayerMul(page, t.LayerKey) <= 0f) continue;
            if (string.IsNullOrEmpty(StripRtf(t.Rtf))) continue;
            Add(t.X, t.Y, t.X + Math.Max(24, t.Width), t.Y + 48);
        }

        if (x1 <= x0 || y1 <= y0) return false;

        double bw = x1 - x0, bh = y1 - y0;
        double pad2 = Math.Max(12, Math.Max(bw, bh) * 0.03);
        x0 -= pad2; y0 -= pad2; bw += pad2 * 2; bh += pad2 * 2;

        double ta = (double)targetWidth / Math.Max(1, targetHeight);
        if (bw / bh < ta) { double nw = bh * ta; x0 -= (nw - bw) / 2; bw = nw; }
        else bh = bw / ta;

        x = x0; y = y0; w = bw; h = bh;
        return true;
    }

    // =======================================================================
    // 80: finished ink, kept as pictures
    // =======================================================================

    /// <summary>How far a stroke's ink can reach past its points.</summary>
    private static float InkPad(PenStroke s) =>
        PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : s.Size * 2.5f + 6f;

    /// <summary>Gets the tiles ready for this draw, before any part of the screen is drawn. The answer is where in
    /// the paint order they go (<see cref="DrawPlan.InkCacheStep(NotePage, long)"/>), or -1: draw every stroke.</summary>
    private int PrepareTiles()
    {
        _liveInk.Clear();
        _liveTiled = false;
        if (_page == null || ExportChromeless || _replaying || _spacing || AudioPlayheadPosition != null) return -1;
        double dip = _canvas.Dpi / 96.0, w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1 || Math.Abs(ViewOffset.X) > 1e7f || Math.Abs(ViewOffset.Y) > 1e7f) return -1;
        var plan = CurrentDrawPlan(_page);
        int at = plan.InkCacheStep(_page, _drawPass);
        if (at < 0) return -1;

        FindLiveInk();
        _tileInk.Clear();
        bool layered = plan.LayerCount > 1;
        foreach (var step in plan.Steps)
        {
            if (step.Kind != DrawStepKind.Strokes) continue;
            foreach (var s in _page.Strokes)
            {
                if (layered && plan.BucketOf(s.LayerKey) != step.Bucket) continue;
                if (s.Points.Count == 0) continue;
                if (_liveSet.Count > 0 && _liveSet.Contains(s)) { _liveInk.Add(s); continue; }
                float mul = LayerMultiplier(s.LayerKey);
                if (mul > 0f) _tileInk.Add(new InkTiles.Ink(s, mul, InkPad(s)));
            }
            if (!layered) break;
        }

        bool before = _inCanvasDraw;
        _inCanvasDraw = false;   // into a tile a stroke is drawn as itself, never from another picture
        try
        {
            _tiles.Sync(_page, _canvas.Device, _tileInk, deep: _inkCacheDirty);
            PrepareLiveTiles(dip, w, h);
            _inkCacheDirty = false;
            _tiles.Prepare(_canvas, ViewZoom * dip, ViewOffset.X * dip, ViewOffset.Y * dip,
                           (int)Math.Ceiling(w * dip), (int)Math.Ceiling(h * dip), dip, DrawIntoTile);
            return at;
        }
        catch
        {
            _tiles.Clear();
            _liveTiles.Clear();
            _inkCacheDirty = true;
            _liveInk.Clear();
            _liveTiled = false;
            return -1;           // every stroke by itself: slower, and nothing is missing
        }
        finally { _inCanvasDraw = before; }
    }

    private void DrawIntoTile(CanvasDrawingSession ds, in InkTiles.Ink ink) =>
        DrawStroke(ds, _canvas, ink.Stroke, Vector2.Zero, null, veil: false, layerMul: ink.Mul);

    /// <summary>The strokes that a selection keeps out of the page's tiles get tiles of their own, or a large
    /// selection would be drawn stroke by stroke for every frame of a pan. Not while they fade, or change from one
    /// draw to the next, as under a turning or stretching handle.</summary>
    private void PrepareLiveTiles(double dip, double w, double h)
    {
        if (_liveInk.Count == 0) { if (_liveTileInk.Count > 0) { _liveTileInk.Clear(); _liveTiles.Clear(); } return; }
        if (Veiling && (_veil < 1 || _veilTicking)) return;
        _liveTileInk.Clear();
        bool veil = Veiling;
        foreach (var s in _liveInk)
        {
            float mul = LayerMultiplier(s.LayerKey);
            if (mul > 0f) _liveTileInk.Add(new InkTiles.Ink(s, mul, InkPad(s), veil && !IsSubject(s) ? 1 : 0));
        }
        _liveTiles.Sync(_page!, _canvas.Device, _liveTileInk, deep: true);   // few, and a handle changes them without a word
        bool again = _liveTiles.Changes > 0 && _liveChanged;
        _liveChanged = _liveTiles.Changes > 0;
        if (again) return;
        _liveOff = _movingSel ? new Vector2(_moveDx, _moveDy) : Vector2.Zero;
        double scale = ViewZoom * dip;
        _liveTiles.Prepare(_canvas, scale, ViewOffset.X * dip + _liveOff.X * scale, ViewOffset.Y * dip + _liveOff.Y * scale,
                           (int)Math.Ceiling(w * dip), (int)Math.Ceiling(h * dip), dip, DrawIntoLiveTile, ahead: false);
        _liveTiled = true;
    }

    private void DrawIntoLiveTile(CanvasDrawingSession ds, in InkTiles.Ink ink) =>
        DrawStroke(ds, _canvas, ink.Stroke, Vector2.Zero, null, veil: ink.Mark == 1, layerMul: ink.Mul);

    private void ShowTiles(CanvasDrawingSession ds, Rect region, Matrix3x2 regionT)
    {
        var world = ds.Transform;
        bool before = _inCanvasDraw;
        ds.Transform = regionT;
        _inCanvasDraw = false;
        try
        {
            _tiles.Show(ds, region, _canvas.Dpi / 96.0, world, DrawIntoTile,
                        Veiling ? (float)Motion.FadeEase(_veil) : 0f, VeilGrey);
            if (_liveTiled)
                _liveTiles.Show(ds, region, _canvas.Dpi / 96.0, Matrix3x2.CreateTranslation(_liveOff) * world, DrawIntoLiveTile);
        }
        finally
        {
            _inCanvasDraw = before;
            ds.Transform = world;
        }
    }

    /// <summary>Chooses the strokes that are drawn by themselves over the tiles: the ones a selection keeps in
    /// their own colours, with every later stroke that lies on one of them, so that what was on top stays on top;
    /// or the ones being carried along, which float over the page until they are let go. Each stroke is either in the
    /// tiles or here, never in both and never in neither.</summary>
    private void FindLiveInk()
    {
        bool veil = Veiling;
        if (!veil && !_movingSel) { _liveSet.Clear(); _liveKey = default; return; }
        var key = (_liveStep, _page!.Strokes.Count, _veilSubject.Count * 8191 + _selectedSet.Count, veil, _movingSel);
        if (key == _liveKey && !_inkCacheDirty) return;
        _liveKey = key;
        _liveSet.Clear();
        var over = new List<(float X0, float Y0, float X1, float Y1)>();
        const int most = 400;   // a selection under a whole page of ink: let it come to the top instead
        foreach (var s in _page.Strokes)
        {
            bool subject = _movingSel ? _selectedSet.Contains(s) : IsSubject(s);
            if (!subject && (_movingSel || over.Count == 0 || over.Count > most)) continue;
            s.GetBounds(out float x0, out float y0, out float x1, out float y1);
            float pad = InkPad(s);
            x0 -= pad; y0 -= pad; x1 += pad; y1 += pad;
            if (!subject)
            {
                bool lies = false;
                foreach (var o in over)
                    if (x1 >= o.X0 && x0 <= o.X1 && y1 >= o.Y0 && y0 <= o.Y1) { lies = true; break; }
                if (!lies) continue;
            }
            _liveSet.Add(s);
            if (over.Count <= most) over.Add((x0, y0, x1, y1));
        }
    }

    /// <summary>The tiles that a pan or a zoom out would need next are made between other work, a few milliseconds
    /// at a time.</summary>
    private void QueueTileWork()
    {
        if (_tileWorkQueued) return;
        try
        {
            _tileWorkQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _tileWorkQueued = false;
                if (_page == null || _inCanvasDraw || _gestureTool != null) return;
                try { if (_tiles.WorkAhead(_canvas, DrawIntoTile, still: !IsViewMoving)) QueueTileWork(); }
                catch { _tiles.Clear(); _canvas.Invalidate(); }
            });
        }
        catch { }
    }

    private bool _inkCacheTextOnly;
}
