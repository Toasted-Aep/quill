using System.Numerics;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
// ImplicitUsings pulls in System.IO, whose Path would otherwise collide with the shape.
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Quill.Controls;

/// <summary>
/// The radial tool dial (docs/CONCEPTS-REF-2026-08-07.md §1, which supersedes
/// UI-SPEC-V2 §1; §60.18 is the revamp's stage 1 and supersedes §1's pop-out, §7's
/// shell-keyed ring and the 2026-10-29 discs).
///
/// ── THE SHAPE ────────────────────────────────────────────────────────────
/// Let R be the ring's outer radius (nominally 98 DIP). Everything is a ratio
/// of R, so the whole dial scales from one number:
///
///     ring outer edge         1.00 R    one hairline: the only edge
///     ring inner              0.58 R    where the colour band sits
///     centre colour dot       0.195 R   the active pen's colour
///     the rim                 1.19 R    the drag band
///
/// TEN equal segments of 36 degrees (edges at 180 +/- 36k horizon degrees = 270 +/- 36k
/// compass bearings): EIGHT tool slots plus Undo and Redo (owner ruling 2026-11-25).
/// Angles are COMPASS BEARINGS - 0 at twelve o'clock, positive clockwise - and
/// every public number in this file is stated that way, because mixing the two
/// conventions is what put the old build's sectors 45 degrees out.
/// <see cref="Pt"/> is the single place a bearing becomes a screen point.
///
/// ── §60.18 / §60.20: ONE FACE, PENS BY THEMSELVES, LIGHT UP, UNDO/REDO IN RING ──
/// The WHOLE dial - ring and centre - is one face in the page's EXACT colour
/// with the page's fine grain over it (<see cref="DialRing"/>), no drop shadow.
/// There is no disc, circle or plate under any pen or tool. A pen is its
/// PREVIEW, the mark that pen makes, in the pen's own colour, drawn straight on
/// the face (white ink on a white page is invisible, on purpose). Selecting a
/// slot LIGHTS IT UP - the slice fills with the selected pen's colour and the
/// preview turns black or white, whichever contrasts more - and nothing moves:
/// no pop-out, no bigger sector. Undo and redo occupy the two 36-degree ring
/// segments meeting at 9 o'clock (mirrored to 3 o'clock on a right-column dock),
/// at the tools' icon radius, transparent, dimmed when unavailable, never lit up.
///
/// ── THEME ────────────────────────────────────────────────────────────────
/// Nothing here reads the app theme. The theme colours the top bar only; the dial
/// follows the PAGE'S colour on every paper (<see cref="PageGround"/>).
///
/// ── INPUT ────────────────────────────────────────────────────────────────
/// Everything arrives on <see cref="_shield"/>, one transparent circle exactly
/// the size of the rim. That keeps the three shipped input defects fixed: no
/// phantom hover (events only exist inside the shield), slots can be picked (the
/// press never reaches InkSurface, so InkSurface never captures and never drops
/// the pointer mid-gesture), and the dial is still not modal - one pixel beyond
/// the shield belongs to the canvas.
///
/// Rendering is code-built <see cref="Path"/> geometry, never Win2D and never
/// inside InkSurface, so the ink renderer pays nothing for the chrome. The one
/// exception is the live scrub preview, which must go through the real stroke
/// renderer to be worth anything.
/// </summary>
public sealed class ToolWheel
{
    // ===================================================================
    // Geometry - every length a ratio of R, per §1.1
    // ===================================================================
    private const double R = 98;                   // §1.1 nominal outer radius
    // 11.2 items 3 and 4. The user is explicit that the OVERALL DIAL SIZE and
    // the COLOUR CIRCLE SIZE are both already correct, so R and DotR do not
    // move: what was wrong is the SPLIT between the two rings. The inner disc
    // comes in from 0.70 R to 0.58 R and the tools ring takes every DIP of it,
    // going from a 29.4 DIP band to 41.2 - forty percent more - which is what
    // pays for item 5's larger marks and item 8's colour bar.
    private const double RingIn = 0.60 * R;        // 58.8  ring inner = disc edge
    private const double RingOut = 1.00 * R;       // 98.0  ring outer edge
    private const double PopOut = 1.19 * R;        // 116.6 the rim: the drag band's outer edge
    private const double DotR = 0.20 * R;          // 19.6  centre colour dot

    // OWNER RULING 2026-11-25 (CONCEPTS-REF §60.20, superseding 2026-11-02 outer-rim
    // satellites): Undo and Redo sit INSIDE THE RING as two of its 10 equal 36-degree
    // segments, at MarkR with transparent backgrounds, dimmed (DialRing.UnavailableOpacity)
    // when unavailable. The dividing line between Undo (above) and Redo (below) is at
    // 180 degrees horizon (9 o'clock, bearing 270), mirrored to 0 degrees horizon
    // (3 o'clock, bearing 90) on right-column docks. The outer rim (RingOut..PopOut)
    // is plain grip again all the way round.
    private const double Half = PopOut + 16;       // 132.6
    private const double Footprint = Half * 2;

    // 10.2 item 6 SUPERSEDES §1.3's stacking order. The SIZE LABEL takes the
    // OUTER part of the cell and the STROKE SILHOUETTE the INNER part.
    //
    // "The size text is currently cut off" is the same defect stated from the
    // other side: the label sat at 0.735 R = 72, whose line box reached inward
    // to r = 65 - four DIP INSIDE the disc, which is a different fill with the
    // §1.5 colour arc painted across it, so the digits were swallowed. Nothing
    // may leave the 68.6 -> 98 band now, and the budget is spent explicitly:
    //
    //     1.4 pad | 15.0 mark box | 1.2 gap | 10.5 label line | 1.3 pad = 29.4
    //
    // which is the band exactly. The MARK is what gives, as §1.3 already said -
    // there is no arrangement of a 26 DIP silhouette and an 11 DIP label that
    // fits in 29.4 DIP, and the label is the half the user asked to be able to
    // read. LabelLine is set as an explicit LineHeight because a TextBlock's
    // default line box at 9.5 DIP is ~12.7 - taller than the glyphs need and
    // enough on its own to push the label back over the ring edge.
    // 11.2 items 5, 7, 8 and 9, as one radial budget across the 41.2 DIP band.
    // Read outward from the disc edge:
    //
    //     2.6 colour bar | 1.2 | 23.0 mark | 1.4 | 11.5 label line | 1.5 pad
    //
    // which is 41.2 exactly. The mark goes 15 -> 23 (item 5, "tool icons and
    // stroke previews are too small"), the label keeps 10 item 7's order -
    // size text OUTER, silhouette INNER - and gains a DIP of type back, and the
    // per-pen colour preview arrives at the very inner edge (item 8, "into the
    // TOOLS ring, at that ring's innermost edge, nearest the dial centre").
    // Nothing crosses 56.8 inward or 96.5 outward, which is what keeps item 7's
    // "no label may be cut off" true at every angle.
    // §76: Concepts' numbers are larger and stand at 0.925 R; its colour band is 2 DIP.
    private const double ArcStroke = 2;
    private const double ArcR = RingIn + ArcStroke / 2;                   // 59.8
    private const double MarkBox = 23;
    private const double MarkR = RingIn + ArcStroke + 1.2 + MarkBox / 2;  // 73.5
    private const double ActionR = 0.81 * R;       // undo and redo stand by themselves, a little further out
    private const double LabelSize = 12;
    private const double LabelLine = 12.5;
    private const double LabelR = 0.925 * R;                              // 90.7
    // Wide enough for "4352", the widest string the reference lists, and well
    // inside the 70 DIP chord a 45 degree sector spans at that radius - so a
    // long label cannot reach its neighbour's separator.
    private const double LabelW = 46;

    // §60.18: the marks stand BY THEMSELVES on the face - the 26 DIP seat under each
    // of them (17.4, 17.19, 60.15) is gone, so the MarkBox below is the only size
    // a mark has. A pen's preview is scaled inside it by the pen's size
    // (DialRing.PreviewScale).

    // §1.4 inner disc, all offsets in units of r = RingIn.
    private const double DiscR = RingIn;
    // §76 SUPERSEDES 14.1 and 16.5: the places are Concepts', measured. The size row
    // stands high, the two glyphs a little under the midline at the outer side, and
    // their numbers low and drawn in towards the middle. 16.5 had lifted both pairs to
    // clear undo and redo, which stood inside the disc then; they are in the ring now.
    private const double Row1Y = -0.65 * DiscR;    // size glyph + readout
    private const double ColX = 0.63 * DiscR;      // stability left / opacity right
    private const double ColY = 0.13 * DiscR;
    private const double ValueX = 0.42 * DiscR;
    private const double ValueY = 0.54 * DiscR;
    // The value TextBlock's fixed width. It is far wider than any string it
    // holds - the box is a centring device, not a bound - so every clearance
    // above is measured on the INK, not on this.
    private const double ValueW = 56;
    //
    // 16.4: "when one is unavailable, its glyph and value move to the middle of
    // that section". The section is the same annular quadrant HoverGeometry
    // draws and Aim resolves - see the quadrant table below - so its middle is
    // the mid-radius point on the quadrant's own midline.
    //
    // 17.14 SETTLES WHAT SITS THERE. 16.4's centring "is right and the user said
    // so"; what was still wrong is that the readout showed "-". With the dash
    // gone the disabled state has NO value at all, so there is no stack to
    // centre - the two offsets that balanced a 16.8 glyph over a 12.0 value line
    // (-7.00 and +9.25) described a block that no longer exists, and keeping the
    // glyph at -7 would leave it sitting 7 DIP high in its own section. THE
    // GLYPH IS THE WHOLE MARK NOW, and it centres on the section's middle.
    private const double SectionR = (DotR + DiscR) / 2;             // 37.97
    // The gap between a mark and its number, wherever the two are a row.
    private const double SetGap = 3;
    // Icons.Mark draws at the authored 24-grid scale instead of stretching the
    // geometry to the box - that stretch WAS the K.5 defect - so a mark that
    // does not fill its grid now comes out at its true size. The boxes grow to
    // compensate, rather than the marks being re-authored to touch the edges.
    // 9.1: the readouts and marks were about 1.5x the reference. The RING
    // geometry above is unchanged - that part was right - but this cluster comes
    // down by the same ~0.72 the Bar palette does.
    // 11.20 item 10. The user: "even if you press outside of the hover outline
    // but in their arc area it registers, so you just need to fix the hover
    // outline." Aim and HoverGeometry are written against the SAME quadrant
    // table (11.22 item 1) now, so the outline IS the hit region by
    // construction rather than by a second, independent measurement.
    //
    // §76: THREE equal sections, as in Concepts, and no dead quarter at the bottom.
    // BEARINGS (0 at twelve o'clock, clockwise), each the section's own end:
    //
    //      size      300..60    (top)
    //      opacity    60..180   (right)
    //      stability 180..300   (left)
    private const double EndSize = 60, EndOpacity = 180, EndSmooth = 300;

    // 11.22 item 2: "icons for opacity, size and stability grow 20%." 14 -> 16.8.
    private const double SetBox = 16.8;            // the three property glyphs
    private const double ValueSize = 11.5;
    private const double ReadoutSize = 11.5;

    // 11.2 item 9 had the colour arc cover the middle 58% of its cell, with round
    // caps, so a pen's colour read as that cell's chip. OWNER RULING 2026-10-29
    // (60.15, U2) SUPERSEDES IT: "each pen's colour arc fills its WHOLE slice edge
    // to edge with SQUARE (flat) caps, so neighbouring pens' colours meet in one
    // continuous band; tools without a colour leave their slice empty."
    // ArcSpanFrac is 1.0 (the whole 36 degree slice); the caps are flat; and each
    // arc runs ArcOverlapDeg past its slice edge on both sides, which is half a
    // pixel of the band at the rim, so two flat ends that meet on a radius never
    // leave an anti-aliased seam of the shell between them. The slice's own
    // separator starts OUTSIDE the band (RingIn + ArcStroke) so it never crosses
    // it, and the arcs are painted over the slices (the lit one included) so the
    // band is one stripe all the way round. The band sits at r 56.8..59.4 and the
    // size digits' line box starts at 85.0: 25 DIP of ring between them, and a
    // digit is centred on its slice's midline - the band cannot touch one.
    private const double ArcSpanFrac = 1.0;
    private const double ArcOverlapDeg = 0.3;

    // OWNER RULING 2026-11-25 (§60.20, superseding 11.2 item 11): 10 equal segments
    // of 36 degrees, 8 tool slots + Undo + Redo. Segment edges fall at horizon 180 +/- 36k
    // (compass bearings 270 +/- 36k), putting the Undo/Redo boundary on 180 degrees (9 o'clock)
    // and, mirrored on right-column docks, on 0 degrees (3 o'clock).
    public const int Segments = 10;                // 10 equal ring segments, 36° each
    public const int Slots = 8;                    // 8 customisable tool slots (the other 2 are Undo and Redo)
    private const double Span = 360.0 / Segments;
    private const double Sector0 = 324;            // segment 0 midline bearing (edges 306..342 = horizon 108..144)
    // 9.2: NO gap. The sectors used to be inset by a hairline each side, which
    // rendered as eight detached wedges with dead page showing between them. The
    // reference ring is a continuous annulus DIVIDED BY LINES: neighbours share
    // an exact edge, and the separator drawn over it is the only thing between
    // them.
    private const double Seam = 0;               // hairline gap so wedges read apart

    private const int TapMs = 400;
    private const double TapSlop = 8;
    private const int AssignMs = 550;
    private const double PreviewBox = 596;         // §76: a hoop of 290 DIP, 2.96 R as Concepts'

    // §76: the raised slice. It is this much wider than its neighbours on each side,
    // its two outer corners are a little round, and on a light page it is shaded.
    private const double LiftDeg = 2.5;
    private const double LiftCorner = 2.5;

    private enum Zone { None, Dot, Size, Opacity, Smooth, Sector, Undo, Redo, Grip }

    /// <summary>The three scrubable properties, in the order §1.4 lays them out.</summary>
    private enum Prop { Size = 0, Opacity = 1, Smooth = 2 }

    /// <summary>Everything the dial needs from MainWindow, as delegates, so it
    /// never takes a dependency on the window itself.</summary>
    public sealed class Host
    {
        public required Func<Library> Library { get; init; }
        public required Func<Guid?> ActivePreset { get; init; }
        public required Func<string> ToolTag { get; init; }
        public required Action<PenPreset> ApplyPreset { get; init; }
        public required Action<string> SelectTool { get; init; }
        /// <summary>PenChipData: the two-tone chip geometry for a pen type.</summary>
        public required Func<PenType, (string Body, string Colour)> ChipData { get; init; }
        /// <summary>BuildTwoToneChip: the exact visual the linear row draws.</summary>
        public required Func<string, string, Color, FrameworkElement> TwoTone { get; init; }
        public required Action<string> SetMouseMode { get; init; }
        public required Func<bool> ReduceMotion { get; init; }
        public required Action Save { get; init; }
        public Action? SyncPenStrip { get; init; }
    }

    /// <summary>The COPIC wheel. MainWindow points this straight at
    /// ColorPickerService.Open (rootPoint, current, onChanged, onClosed).</summary>
    /// <para>The last argument is the radius THIS control occupies around that
    /// point: 9.3 opens the wheel on the dial's colour dot and leaves the dial
    /// where it is, so the wheel must hold its own hub chrome outside the dial
    /// rather than laying it on top.</para>
    public Action<Point, Color, Action<Color>, Action?, double>? ColourPickerHook { get; set; }

    /// <summary>Raised whenever the occupied slots change (and when the dial is
    /// shown or hidden), carrying the top-bar element keys the dial has taken
    /// over, so a tool that lives in the dial is not also offered on the bar.</summary>
    public event Action<IReadOnlySet<string>>? SlotsChanged;

    /// <summary>Raised whenever the dial's dock changes - by a rim drag landing
    /// (§17.17) or by <see cref="SetDock"/> - carrying the anchor it landed on.
    /// The Settings dock picker (§21) subscribes to this so a drag updates the
    /// picker live; that is the other half of the round trip <see cref="SetDock"/>
    /// completes in the opposite direction.</summary>
    public event Action<DialAnchor>? DockChanged;

    /// <summary>§60.21 (owner decision 2026-11-02, superseding 11.22 item 4's
    /// hold exclusion): holding a pen or tool slot, right-clicking it, or tapping
    /// an empty + cell opens the Brushes window aimed at that slot. Returning
    /// false falls back to <c>ShowAssign</c>, and <see cref="ShowSlotMenu"/>
    /// gives the Brushes window's "More..." action a route back to the flyout.</summary>
    public Func<int, bool>? BrushPickerHook { get; set; }

    private const string KindPen = "pen:", KindTool = "tool:", KindCmd = "cmd:";
    // 11.4 items 28/29 and 10.8 add the last three. The assignment flyout and
    // the Brushes library both read this list, so a tool named here is placeable
    // in any of the ten sectors - including 11.2 item 11's two empty + cells,
    // which 11.11 rules must stay unassigned until the user fills them.
    private static readonly string[] ToolKinds =
        { "Eraser", "Select", "Text", "FreeSpace", "Fill", "Eyedropper", "Ruler", "Mix" };
    private static readonly string[] BuiltInCmds = { "Undo", "Redo", "MouseMode" };

    /// <summary>The same eight, for the LEGACY PEN ROW (CONCEPTS-REF 17.21).
    ///
    /// <para>The row gets tool cells because in fullscreen it was the only
    /// surface on screen and it had none. It takes THIS list, in THIS order,
    /// rather than a copy: two orders for one set of tools is exactly the kind
    /// of drift 17.20 was told to avoid on the other side of the same task, and
    /// the eraser being first here is why the row's existing eraser chip is
    /// already in the right place and does not move.</para>
    ///
    /// <para>Read-only on purpose - the array itself stays private so no caller
    /// can reorder the dial's sectors by writing through it.</para></summary>
    public static IReadOnlyList<string> ToolOrder => ToolKinds;

    /// <summary>A top-bar command donated to the dial. The host owns the
    /// behaviour; the dial owns the sector, the mark and the top-bar hand-back.</summary>
    public sealed class ExtraCommand
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        /// <summary>Geometry from <see cref="Icons"/>, never a glyph or an emoji.</summary>
        public required string Icon { get; init; }
        public bool Stroked { get; init; }
        public string? TopBarKey { get; init; }
        public Func<bool>? IsActive { get; init; }
        public Func<bool>? IsAvailable { get; init; }
        public Action? Run { get; init; }
        public Func<FlyoutBase?>? Flyout { get; init; }
    }

    public IReadOnlyList<ExtraCommand> ExtraCommands
    {
        get => _extras;
        set { _extras = value ?? Array.Empty<ExtraCommand>(); if (_on) Refresh(); }
    }
    private IReadOnlyList<ExtraCommand> _extras = Array.Empty<ExtraCommand>();

    private ExtraCommand? Extra(string cmd)
    {
        foreach (var x in _extras) if (string.Equals(x.Id, cmd, StringComparison.Ordinal)) return x;
        return null;
    }

    private IEnumerable<string> CmdIds()
    {
        foreach (var c in BuiltInCmds) yield return c;
        foreach (var x in _extras) yield return x.Id;
    }

    private string CmdLabel(string cmd) => Extra(cmd)?.Label ?? Loc.T("Wheel.Cmd." + cmd);

    /// <summary>Where the ring's top edge sits below the host's top edge with no
    /// inset applied. ChromeBars converts its measured bar height into a
    /// <see cref="TopInset"/> against this, rather than hard-coding the dock.</summary>
    public static double RestingRimTop => Half + DialSize.DockPad - RingOut;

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

    /// <summary>§76.4: how far below its top-left dock the dial stands while columns are
    /// open above it. Set by the bars before every reflow; the dock itself, and what the
    /// library says, do not change.</summary>
    public double ColumnDrop
    {
        get => _drop;
        set
        {
            if (_dragging || Math.Abs(_drop - value) < 0.5) return;
            _drop = value;
            if (_on) Place();
        }
    }
    private double _drop;

    /// <summary>The dial's centre, radius and lowest centre while it is docked top left and
    /// on screen, for <see cref="PanelPlacement.DialDrop"/>; null anywhere else.</summary>
    public (double RestY, double Rim, double LowestY)? TopLeftSeat
    {
        get
        {
            if (!_on || IsFreePlacement() || CurrentAnchor != DialAnchor.TopLeft) return null;
            double rim = DialReach.Rim(PopOut, _scale);
            return (AnchorPoint(DialAnchor.TopLeft).Y - _drop, rim, _host.ActualHeight - rim - PanelPlacement.DialMargin);
        }
    }

    private readonly Grid _host;
    private readonly InkSurface _surface;
    private readonly Host _h;

    private readonly Grid _layer;
    private readonly Ellipse _shield;          // the ring's hit surface, radius PopOut
    private readonly Canvas _wheel;
    private readonly CanvasControl _preview;
    private readonly Border _bottom;
    private readonly StackPanel _bottomRow;
    private readonly ValuePopover _popover = new();

    // ---- painted parts -------------------------------------------------
    // 60.18: ONE face (the page's exact colour) under the whole dial, one grain image
    // over it, and nothing else behind a pen or a tool: no disc, no plate, no shadow,
    // no popped sector. The grain is baked ONCE per (page colour, size) at one texel
    // per physical pixel and cached; see DialRing for why it is an overlay and not a
    // brush.
    private readonly Path _face = new();
    private readonly Image _grain = new();
    private readonly List<(uint Colour, int Px, WriteableBitmap Bmp)> _grains = new();
    private (uint Colour, int Px) _grainNow;
    private bool _rootChangedHooked;
    // The ten slices: transparent at rest, the hover wash under the pointer on a tool
    // slot, the LIGHT-UP (the selected pen's colour) on the selected tool slot; Undo
    // and Redo stay transparent and never light up. Nothing ever moves.
    private readonly Path[] _sector = new Path[Segments];
    private readonly Path[] _sep = new Path[Segments];
    // §76: the chosen slot stands out as a wider slice in the pen's colour, over the
    // separators and the colour band; the centre is a filled disc.
    private readonly Path _lift = new();
    private readonly Path[] _liftShade = new Path[3];
    private (int Seg, uint Argb, bool Shaded)? _liftNow;
    private Color _liftEdge;
    private readonly Ellipse _hub = new();
    private bool? _faceOnRight;
    private readonly Canvas[] _mark = new Canvas[Segments];
    private readonly TextBlock[] _label = new TextBlock[Segments];
    // 11.2 item 13: ONE plate, moved to whichever of the five inner controls is
    // under the pointer. One element rather than five because only one can be
    // hovered at a time, and five would each need their own theme sync.
    // 11.20 item 10: it is a PATH now, not a rectangle - see HoverGeometry.
    private readonly Path _hoverPlate = new();
    private readonly Path[] _rimArc = new Path[Segments];
    private readonly Path[] _rimEdge = new Path[Segments];
    private readonly Ellipse _dot = new();
    private readonly Canvas _sizeGlyph = new(), _smoothGlyph = new(), _opacGlyph = new();
    private readonly TextBlock _sizeText = new(), _smoothText = new(), _opacText = new();
    // Stage 1 fix round (60.19): each pen's preview is RENDERED BY ITS OWN BRUSH ENGINE once, into a cached
    // bitmap (DialPenPreview.Cache, keyed on every input of the drawing), and a repaint only looks it up.
    private readonly DialPenPreview.Cache<WriteableBitmap> _penPreviews = new();
    private readonly Image?[] _penImage = new Image?[Slots];
    private int _penPx;
    // Speed round 2, step 3 (F4 part 2): per-segment and per-centre-glyph
    // signatures so Refresh touches a segment's children or a centre glyph only
    // when its visual inputs changed.
    private readonly DialRefreshSignature.Segment?[] _segSig = new DialRefreshSignature.Segment?[Segments];
    private readonly DialRefreshSignature.CenterGlyph?[] _glyphSig = new DialRefreshSignature.CenterGlyph?[3];
    private uint? _lastFaceArgb;
    private readonly uint?[] _lastReadoutFg = new uint?[3];
    private PenQualityLevel _lastPenQuality = PenQualityLevel.Normal;

    private bool _on;
    private bool _mirrored;
    private bool _onRight;         // Undo and Redo mirrored to 3 o'clock when docked in the right column
    private double _scale = 1;
    private Point _centre;
    private int _hoverSlot = -1;
    private Zone _hoverZone = Zone.None;
    private Prop? _dragProp;
    private bool _scrubbing;
    // 17.17: a grip drag. _dragMoved is separate from _dragging because a press
    // on the rim that never travels must land nowhere and write nothing.
    private bool _dragging;
    private bool _dragMoved;
    private Point _dragFrom;
    private bool _pressed;
    private uint? _pointer;
    private Point _pressPt;
    private long _pressMs;
    private Zone _pressZone = Zone.None;
    private int _assignSlot = -1;
    private readonly DispatcherTimer _assign = new() { Interval = TimeSpan.FromMilliseconds(AssignMs) };
    private bool _dragArmed;
    private readonly DispatcherTimer _dragHoldTimer = new() { Interval = TimeSpan.FromMilliseconds(DialDrag.DefaultHoldMs) };
    private Storyboard? _liftSb;
    private UIElement? _keyTarget;
    private HashSet<string> _taken = new(StringComparer.Ordinal);

    // ---- visibility, as a REQUEST plus a set of vetoes -------------------
    // V3 K.1 was a REPEAT regression: the dial came back over the notebook
    // gallery. The first fix put a SetVisible(false) in ShowGallery, which is
    // fragile by construction - visibility is recomputed from the dial SETTING
    // in a dozen places (tool change, page load, minimal-UI toggle, surface
    // switch...), so the very next one of those puts the dial straight back on
    // top of the gallery.
    //
    // The request and the reasons to overrule it are separate here, and -
    // this is the part that cannot silently regress - EVERY path that could put
    // the layer on screen runs through Enforce(), including Refresh() and
    // Place(). There is no code path that shows the dial without re-consulting
    // the vetoes, so a future caller cannot reintroduce the defect by adding
    // one more SetVisible(true).
    private bool _want;
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal);

    /// <summary>A host predicate that vetoes the dial - the notebook gallery and
    /// the floating Notebooks window (V3 K.1, K.6). Evaluated on every request
    /// AND on every repaint.</summary>
    public Func<bool>? IsBlocked { get; set; }

    // ===================================================================
    // Attach
    // ===================================================================
    public static ToolWheel Attach(Grid host, InkSurface surface, Host h) => new(host, surface, h);

    private ToolWheel(Grid host, InkSurface surface, Host h)
    {
        _host = host; _surface = surface; _h = h;

        _layer = new Grid { Visibility = Visibility.Collapsed };
        Canvas.SetZIndex(_layer, 60);

        _shield = HitCircle(PopOut * 2);
        _layer.Children.Add(_shield);
        // 10.2 item 5: undo and redo are inside the ring now, so they are inside
        // the shield too and Aim() resolves them like every other zone. The two
        // satellite hit circles that used to float outside are gone with them.

        _wheel = new Canvas
        {
            Width = Footprint, Height = Footprint, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform()
        };
        _preview = new CanvasControl
        {
            Width = PreviewBox, Height = PreviewBox, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, ClearColor = Colors.Transparent
        };
        _preview.Draw += DrawPreview;
        _layer.Children.Add(_preview);

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_wheel, "Tool dial");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_wheel, "ToolWheel");
        BuildWheel();
        _layer.Children.Add(_wheel);

        _bottomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _bottom = new Border
        {
            Child = _bottomRow, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 18)
        };
        _layer.Children.Add(_bottom);

        // §1.7 - the value popover. One instance for the life of the dial: WinUI
        // allows an element exactly one parent, and re-adding a live one throws.
        _popover.ValueChanged += () => { AutosavePolicy.NoteInput(); Refresh(); };
        // 10.2 item 9: the card can go down without the dial asking, so the
        // preview is driven off the card rather than off the gesture.
        _popover.Closed += () => { SyncPreview(); if (_on) PlaceHover(); };
        _popover.Ground = () => PageGround;
        _popover.ReduceMotion = () => _h.ReduceMotion();
        _layer.Children.Add(_popover.Element);

        _host.Children.Add(_layer);

        _host.SizeChanged += (_, _) => { if (_on) Place(); };
        // The whole shell follows the PAGE GROUND now, so a ground change is what
        // repaints the dial - not ActualThemeChanged, which no longer decides
        // anything here.
        PageTheme.Changed += OnThemeChanged;
        _surface.UndoManager.Changed += Refresh;
        ToolSurfaceService.Changed += _ => Apply();
        // 16.3 / 16.9: which marks are live, and what the readouts say, are now a
        // function of the SELECTION as well as of the active tool, so the dial
        // re-renders when the selection changes exactly as it does when the tool
        // does. Refresh is a dumb re-render of shared state and never writes it,
        // so this cannot loop.
        SelectionState.Changed += Refresh;

        // 11.22 item 3: "clicking outside the opacity / size / stability panel
        // closes it." On the ROOT, as a handled-events-too handler, and it never
        // marks the press handled - so the dismissing press still reaches
        // whatever is underneath. Explicitly NOT a full-screen scrim: 11.19
        // removed that pattern and the user does not want page-covering
        // overlays. Hooked on Loaded because XamlRoot is null in the ctor.
        _layer.Loaded += (_, _) => HookRootPress();

        _shield.PointerPressed += OnPressed;
        _shield.PointerMoved += OnMoved;
        _shield.PointerReleased += OnReleased;
        _shield.PointerCanceled += OnLost;
        _shield.PointerCaptureLost += OnLost;
        _shield.PointerWheelChanged += (_, _) => { if (_on) AutosavePolicy.NoteInput(); };
        _shield.PointerExited += (_, _) => { if (!_pressed) ClearHover(); };
        _shield.RightTapped += (_, e) =>
        {
            var (z, idx) = Aim(e.GetPosition(_host));
            if (z == Zone.Undo || z == Zone.Redo) { e.Handled = true; return; }
            if (z != Zone.Sector) return;
            PickForSlot(idx);
            e.Handled = true;
        };
        _assign.Tick += (_, _) =>
        {
            _assign.Stop();
            if (_assignSlot < 0) return;
            int s = _assignSlot; _assignSlot = -1;
            // Disarm the active press before opening the floating Brushes window so
            // lifting the finger afterwards does not also Commit(s) and change tools.
            _pressed = false;
            _pointer = null;
            _pressZone = Zone.None;
            try { _shield.ReleasePointerCaptures(); } catch { }
            ClearHover();
            PickForSlot(s);
        };
        _dragHoldTimer.Tick += (_, _) =>
        {
            _dragHoldTimer.Stop();
            if (!_dragArmed || !_pressed || !_on || !_h.Library().DialDragEnabled)
            {
                _dragArmed = false;
                return;
            }
            _dragArmed = false;
            _assign.Stop();
            _assignSlot = -1;
            _dragProp = null;
            _scrubbing = false;
            _popover.Close();
            if (ColorPickerService.IsOpen) ColorPickerService.Close();
            SyncPreview();
            _dragging = true;
            _dragMoved = false;
            _dragFrom = _centre;
            LiftPulse();
        };
        _host.Loaded += (_, _) => { Place(); HookKeys(); if (_on) Refresh(); };      // Refresh: the previews need the display's scale, known only once rooted
        if (_host.IsLoaded) { Place(); HookKeys(); }
    }

    private static Ellipse HitCircle(double d) => new()
    {
        Width = d,
        Height = d,
        // Transparent still hit-tests; a null Fill would not. An Ellipse
        // hit-tests to its actual ellipse, so the square's corners stay with the
        // canvas and drawing works right beside the dial.
        Fill = new SolidColorBrush(Colors.Transparent),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };

    private void OnThemeChanged() { if (_on) Refresh(); }

    private void HookKeys()
    {
        if (_keyTarget != null) return;
        if (_host.XamlRoot?.Content is not UIElement top) return;
        _keyTarget = top;
        // handledEventsToo is DELIBERATELY false. With it true this ran even
        // after a text box had consumed the key, so typing a year into a note
        // fired sectors - and a number with the wrong digits in it silently
        // rewrote the page. The focus guard below is the belt to that brace.
        top.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), false);
    }

    /// <summary>True while a text surface owns the keyboard, so every keyboard
    /// shortcut in the app defers to typing in exactly the same way.</summary>
    private bool Typing()
    {
        try
        {
            var root = _host.XamlRoot;
            if (root == null) return false;
            return Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root)
                   is TextBox or RichEditBox or PasswordBox or AutoSuggestBox;
        }
        catch { return false; }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_on || e.Handled || Typing()) return;
        int n = (int)e.Key - (int)Windows.System.VirtualKey.Number1;
        if (n is >= 0 and < Slots) { Commit(n); e.Handled = true; }
    }

    // ===================================================================
    // Public API
    // ===================================================================

    /// <summary>Show or hide the dial. Takes effect immediately, both ways - but
    /// a request is only ever a request: the vetoes win (V3 K.1, K.6).</summary>
    public void SetVisible(bool on)
    {
        _want = on;
        Apply();
    }

    /// <summary>Veto the dial for a named reason, and lift it again. The dial
    /// stays down while ANY reason is outstanding, whatever the host asked for.</summary>
    public void Block(string reason, bool on)
    {
        if (on ? !_blocks.Add(reason) : !_blocks.Remove(reason)) return;
        Apply();
    }

    /// <summary>The single predicate. The dial is on screen if and only if this
    /// is true, and it is re-evaluated by every path that paints.</summary>
    private bool Wanted =>
        _want
        && ToolSurfaceService.IsWheel                     // the Bar is the other surface
        && _blocks.Count == 0
        && !(IsBlocked?.Invoke() ?? false);

    /// <summary>Reconciles what is on screen with <see cref="Wanted"/>. Safe to
    /// call at any time; the host calls it whenever a veto's condition may have
    /// changed without <see cref="Block"/> being used.</summary>
    public void Apply()
    {
        bool on = Wanted;
        if (_on == on) { if (on) { Place(); Refresh(); } return; }
        _on = on;
        if (!on)
        {
            Shut();
            return;
        }
        _layer.Visibility = Visibility.Visible;
        // Force the next Refresh to re-announce the slots even if the set is
        // unchanged, so the top bar is always re-trimmed on the way back in.
        _taken = new HashSet<string>(StringComparer.Ordinal) { "\0" };
        Place();
        Refresh();
        Drop();
    }

    private void Shut()
    {
        _dragHoldTimer.Stop();
        _dragArmed = false;
        _assign.Stop();
        _assignSlot = -1;
        StopLiftPulse();
        _popover.Close();
        ClearHover();
        _dragging = false;
        _dragMoved = false;
        _dragProp = null;
        _scrubbing = false;
        _pressed = false;
        _pointer = null;
        _pressZone = Zone.None;
        try { _shield.ReleasePointerCaptures(); } catch { }
        // §60: a pinch cannot outlive the dial - drop it unsaved, as a lost
        // pointer would, and forget every finger.
        _pinch.Reset(); _pinchUser = null;
        _preview.Visibility = Visibility.Collapsed;
        _bottom.Visibility = Visibility.Collapsed;
        _taken = new HashSet<string>(StringComparer.Ordinal);
        SlotsChanged?.Invoke(_taken);      // the top bar takes its buttons back
        // Collapse NOW rather than on an animation's Completed: a storyboard that
        // never runs would otherwise leave the dial floating over the gallery,
        // which is the very defect this exists to prevent.
        _layer.Visibility = Visibility.Collapsed;
        // §59.2: panels that made way for the dial may have their room back.
        AnnounceDisc();
    }

    /// <summary>The last line of defence for K.1/K.6. Called at the top of every
    /// painting entry point, so there is no way to end up visible while a veto
    /// stands - not by adding a SetVisible(true), not by calling Refresh
    /// directly, not by a repaint arriving from the theme or the undo stack.
    /// Returns false when the caller should stop.</summary>
    private bool Enforce()
    {
        if (!_on) return false;
        if (Wanted) return true;
        _on = false;
        Shut();
        return false;
    }

    /// <summary>The "radial gravity drop": scale 0.5 -> 1 with opacity over
    /// 160 ms. WinUI's easing functions cannot express an arbitrary cubic bezier,
    /// so the curve is a spline key frame, which can. The dial always LANDS at
    /// its resting state first, so a storyboard that never runs costs nothing but
    /// the motion.</summary>
    private void Drop()
    {
        var st = (ScaleTransform)_wheel.RenderTransform;
        st.ScaleX = st.ScaleY = _scale;
        _wheel.Opacity = 1;
        if (_h.ReduceMotion()) return;
        try
        {
            var span = TimeSpan.FromMilliseconds(160);
            var sb = new Storyboard();
            void Track(DependencyObject target, string prop, double a, double b)
            {
                // FillBehavior.Stop: the end value is NOT held over later writes - the
                // transform's own value (SyncScale keeps it at the live size) shows
                // once the 160 ms are over (A5).
                var anim = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true, FillBehavior = FillBehavior.Stop };
                anim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = a });
                anim.KeyFrames.Add(new SplineDoubleKeyFrame
                {
                    KeyTime = span,
                    Value = b,
                    KeySpline = new KeySpline { ControlPoint1 = new Point(0.16, 1), ControlPoint2 = new Point(0.3, 1) }
                });
                Storyboard.SetTarget(anim, target);
                Storyboard.SetTargetProperty(anim, prop);
                sb.Children.Add(anim);
            }
            Track(st, "ScaleX", _scale * 0.5, _scale);
            Track(st, "ScaleY", _scale * 0.5, _scale);
            Track(_wheel, "Opacity", 0, 1);
            sb.Begin();
        }
        catch { }
    }

    /// <summary>§60.21 (owner decision 2026-11-02): when the hold completes, a 3%
    /// grow pulse on the whole dial shows it is lifted to move. No elevation
    /// shadow, and no slice or selection ever pops; FillBehavior.Stop ensures the
    /// transform returns cleanly to <see cref="_scale"/> afterwards.</summary>
    private void LiftPulse()
    {
        StopLiftPulse();
        var st = (ScaleTransform)_wheel.RenderTransform;
        st.ScaleX = st.ScaleY = _scale;
        if (_h.ReduceMotion()) return;
        try
        {
            double peak = DialDrag.LiftScale(_scale);
            var peakTime = TimeSpan.FromMilliseconds(DialDrag.LiftPeakMs);
            var endTime = TimeSpan.FromMilliseconds(DialDrag.LiftTotalMs);
            var sb = new Storyboard();
            void PulseAxis(string prop)
            {
                var anim = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true, FillBehavior = FillBehavior.Stop };
                anim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = _scale });
                anim.KeyFrames.Add(new SplineDoubleKeyFrame
                {
                    KeyTime = peakTime,
                    Value = peak,
                    KeySpline = new KeySpline { ControlPoint1 = new Point(0.2, 0.9), ControlPoint2 = new Point(0.3, 1) }
                });
                anim.KeyFrames.Add(new SplineDoubleKeyFrame
                {
                    KeyTime = endTime,
                    Value = _scale,
                    KeySpline = new KeySpline { ControlPoint1 = new Point(0.4, 0), ControlPoint2 = new Point(0.2, 1) }
                });
                Storyboard.SetTarget(anim, st);
                Storyboard.SetTargetProperty(anim, prop);
                sb.Children.Add(anim);
            }
            PulseAxis("ScaleX");
            PulseAxis("ScaleY");
            _liftSb = sb;
            sb.Begin();
        }
        catch { }
    }

    private void StopLiftPulse()
    {
        if (_liftSb == null) return;
        try { _liftSb.Stop(); } catch { }
        _liftSb = null;
        SyncScale();
    }

    // ===================================================================
    // §17.17 - the eight docks
    // ===================================================================

    /// <summary>Clearance kept at the BOTTOM edge, the counterpart of
    /// <see cref="TopInset"/> at the top.
    ///
    /// <para>Read straight off <see cref="BottomMenu.Metrics"/> rather than
    /// pushed in by a host, because those are compile-time constants and a
    /// second plumbing route would be a second thing to keep in step. The mode
    /// bar is 56 DIP of plate standing 14 DIP clear of the window's edge; 10 DIP
    /// of air above it is the same gap the top dock leaves under the chrome bar.
    ///
    /// <para><b>Reserved unconditionally, even when the bar is down.</b> The
    /// mode bar comes and goes with the TOOL - it is up for Select and for a
    /// live selection and down otherwise - so a dial that only cleared it while
    /// it was showing would hop 80 DIP up the screen every time the user picked
    /// the lasso, and back down when they picked the pen. A dock that moves on
    /// its own is worse than one parked slightly high.</para></summary>
    private static double BottomReserve =>
        BottomMenu.Metrics.BottomInset + BottomMenu.Metrics.CellHeight + 10;

    /// <summary>The dock the library says, or the pre-17.17 default when it says
    /// nothing. An unrecognised name is the default too: a tool palette is not
    /// worth failing over, which is the same reading
    /// <see cref="ToolSurfaceService.Parse"/> takes.</summary>
    private DialAnchor CurrentAnchor
    {
        get
        {
            var raw = _h.Library().DialAnchor;
            if (DialDrag.IsFree(raw)) return DialAnchor.TopLeft;
            if (!string.IsNullOrWhiteSpace(raw)
                && Enum.TryParse<DialAnchor>(raw.Trim(), ignoreCase: true, out var v)
                && Enum.IsDefined(typeof(DialAnchor), v))
                return v;
            // Never dragged: the dock the dial has always had, on the pen hand's
            // side. Reading PenDock here and NOWHERE ELSE is deliberate - once
            // the user drags, the dial's position is its own setting and moving
            // the pen row must not shove it.
            return string.Equals(_h.Library().PenDock, "Right", StringComparison.OrdinalIgnoreCase)
                ? DialAnchor.TopRight : DialAnchor.TopLeft;
        }
    }

    /// <summary>Public face of <see cref="CurrentAnchor"/> (§21, §60.21). Returns
    /// <c>(DialAnchor)(-1)</c> when the dial sits at an un-snapped free position
    /// so the Settings dock picker leaves all eight dock markers unlit.</summary>
    public DialAnchor Dock => IsFreePlacement() ? (DialAnchor)(-1) : CurrentAnchor;

    private bool IsFreePlacement() => DialDrag.IsFree(_h.Library().DialAnchor);

    private Point FreePoint()
    {
        var lib = _h.Library();
        var (cx, cy) = DialDrag.FromRelative(lib.DialRelX, lib.DialRelY,
                                             _host.ActualWidth, _host.ActualHeight,
                                             Half * _scale, _topInset, BottomReserve);
        return new Point(cx, cy);
    }

    /// <summary>The column of a dock: -1 left, 0 centre, 1 right (the same split AnchorPoint hands to
    /// PanelPlacement.DialDockCentre).</summary>
    private static int DockColumn(DialAnchor a) => a switch
    {
        DialAnchor.TopLeft or DialAnchor.LeftCentre or DialAnchor.BottomLeft => -1,
        DialAnchor.TopRight or DialAnchor.RightCentre or DialAnchor.BottomRight => 1,
        _ => 0,
    };

    /// <summary>Where a dock puts the dial's CENTRE, in host coordinates.
    ///
    /// <para>The four "centre" docks take the window's own midline; the corners
    /// take the same padded inset the dial has always had. Both are clamped so
    /// the rim stays on screen in a window too small to hold the dial
    /// twice over - a clamp, not a fallback, so the eight docks collapse toward
    /// each other rather than one of them vanishing.</para></summary>
    private Point AnchorPoint(DialAnchor a)
    {
        double w = _host.ActualWidth, h = _host.ActualHeight;
        int col = a switch
        {
            DialAnchor.TopLeft or DialAnchor.LeftCentre or DialAnchor.BottomLeft => -1,
            DialAnchor.TopRight or DialAnchor.RightCentre or DialAnchor.BottomRight => 1,
            _ => 0,
        };
        int row = a switch
        {
            DialAnchor.TopLeft or DialAnchor.TopCentre or DialAnchor.TopRight => -1,
            DialAnchor.BottomLeft or DialAnchor.BottomCentre or DialAnchor.BottomRight => 1,
            _ => 0,
        };
        // §59.2: the arithmetic moved, unchanged, into the pure PanelPlacement so
        // tools/PlacementProof puts the dial where the app does.
        var (cx, cy) = PanelPlacement.DialDockCentre(col, row, w, h, Half * _scale, _topInset, BottomReserve);
        if (a == DialAnchor.TopLeft) cy += _drop;
        return new Point(cx, cy);
    }

    /// <summary>Which of the eight a loose centre lands on. Straight nearest
    /// neighbour over the eight resting POINTS, not a quadrant test on the
    /// window: the docks are not evenly spread - the bottom row is 80 DIP up to
    /// clear the mode bar - and a geometric shortcut would disagree with where
    /// the dial actually goes.</summary>
    private DialAnchor NearestAnchor(Point p)
    {
        var best = DialAnchor.TopLeft;
        double bestD = double.MaxValue;
        foreach (DialAnchor a in Enum.GetValues<DialAnchor>())
        {
            var q = AnchorPoint(a);
            double dx = q.X - p.X, dy = q.Y - p.Y;
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = a; }
        }
        return best;
    }

    /// <summary>Land on a dock and remember it. Idempotent, and it writes only
    /// when the name actually moves - so a drag that comes back to where it
    /// started costs no save, and a first drag that lands on the dial's original
    /// corner still records it, because from then on it is the user's choice and
    /// not a reading of <c>PenDock</c>.</summary>
    private void SetAnchor(DialAnchor a)
    {
        var lib = _h.Library();
        string name = a.ToString();
        if (!string.Equals(lib.DialAnchor, name, StringComparison.Ordinal) || lib.DialRelX != -1 || lib.DialRelY != -1)
        {
            lib.DialAnchor = name;
            lib.DialRelX = -1;
            lib.DialRelY = -1;
            try { _h.Save(); } catch { }
        }
        Place();
        Refresh();
        // Fired on every landing, changed or not - a rim drag that returns to
        // its own dock still tells a listening picker the gesture is over, the
        // same way Refresh() above always repaints regardless of whether
        // anything moved.
        DockChanged?.Invoke(a);
    }

    private void SetFreePosition(double relX, double relY)
    {
        var lib = _h.Library();
        bool changed = !string.Equals(lib.DialAnchor, DialDrag.FreeAnchor, StringComparison.Ordinal)
                       || Math.Abs(lib.DialRelX - relX) > 1e-6
                       || Math.Abs(lib.DialRelY - relY) > 1e-6;
        if (changed)
        {
            lib.DialAnchor = DialDrag.FreeAnchor;
            lib.DialRelX = relX;
            lib.DialRelY = relY;
            try { _h.Save(); } catch { }
        }
        Place();
        Refresh();
        DockChanged?.Invoke((DialAnchor)(-1));
    }

    /// <summary>§60.21 (owner decision 2026-11-02): snaps to a corner or side dock
    /// when released within 48 DIP of one; anywhere else stays where it was left
    /// (clamped inside the host's safe area).</summary>
    private void SetDialPosition(Point droppedCentre)
    {
        // §76.4: put back where it stands under the columns, it is still docked there.
        if (_drop > 0 && Dist(droppedCentre, AnchorPoint(DialAnchor.TopLeft)) <= DialDrag.SnapDistance) { SetAnchor(DialAnchor.TopLeft); return; }
        var (snapped, _, _, relX, relY) = DialDrag.ResolveDrop(
            droppedCentre.X, droppedCentre.Y,
            _host.ActualWidth, _host.ActualHeight,
            Half * _scale, _topInset, BottomReserve);
        if (snapped is { } dock) SetAnchor(dock);
        else SetFreePosition(relX, relY);
    }

    /// <summary>Public face of <see cref="SetAnchor"/> (§21): the SAME semantics
    /// a rim drag gets, for a caller outside the dial - the Settings dock
    /// picker. Writes <c>Library.DialAnchor</c> only when it actually changes,
    /// then places and refreshes. Never write <c>Library.DialAnchor</c>
    /// directly from outside the dial; that desyncs the picker from the drag.</summary>
    public void SetDock(DialAnchor a) => SetAnchor(a);

    /// <summary>Restore Default Settings: back to the never-dragged dock
    /// (DialAnchor "", DialRelX/Y -1). Saves, places at once and tells the
    /// Settings dock picker, which lights the default dot.</summary>
    public void ResetDock()
    {
        var lib = _h.Library();
        lib.DialAnchor = "";
        lib.DialRelX = -1;
        lib.DialRelY = -1;
        try { _h.Save(); } catch { }
        Place();
        Refresh();
        DockChanged?.Invoke(CurrentAnchor);
    }

    private void Place()
    {
        SyncScale();
        if (IsFreePlacement()) PlaceAt(FreePoint());
        else PlaceAt(AnchorPoint(CurrentAnchor));
        AnnounceDisc();
    }

    /// <summary>§59.2 (TODO 8.21): the dial as the panel solver needs it - its
    /// centre and the radius of its outermost painted part (the rim,
    /// <c>PopOut</c>, at the live touch scale) in HOST coordinates, which are
    /// <see cref="PanelLayout"/>'s coordinates too (both are hosted on
    /// CanvasArea). Null while the dial is off screen.
    ///
    /// <para>"Panels open clear of the dial" is the owner's ruling: the panels
    /// move, this never does.</para></summary>
    public PanelPlacement.Disc? Disc =>
        _on && _layer.Visibility == Visibility.Visible
            ? new PanelPlacement.Disc(_centre.X, _centre.Y, DialReach.Rim(PopOut, _scale))
            : null;

    /// <summary>§59.2: raised when <see cref="Disc"/> changes - the dial came on
    /// or went off, landed on a new dock, or changed scale. Deliberately NOT
    /// raised mid-drag (that is <see cref="PlaceAt"/>, not <see cref="Place"/>),
    /// so panels move once when the dial lands rather than chasing it.</summary>
    public event Action? DiscChanged;
    private PanelPlacement.Disc? _announcedDisc;

    /// <summary>The dial's painted canvas (automation id "ToolWheel") - what
    /// 12.6's picker dimming fades. It used to be reached through the panel
    /// solver's registry; §59.2 took the dial out of that registry as an
    /// element, so it is handed out here instead.</summary>
    public FrameworkElement DialCanvas => _wheel;

    private void AnnounceDisc()
    {
        var d = Disc;
        if (d == _announcedDisc) return;
        _announcedDisc = d;
        DiscChanged?.Invoke();
    }

    // ===================================================================
    // §60 - the dial's size, and the ring's grain
    // ===================================================================

    /// <summary>A size in flight: a pinch's live value, which is NOT yet the
    /// library's. Null otherwise.</summary>
    private double? _pinchUser;

    // ---- the pinch (§60) ------------------------------------------------
    // The decisions about each finger are DialPinch's (pure, run by
    // tools/DialProof); this class does what they say with the pointers, the
    // capture and the layout. The shield only ever sees a press that starts on
    // the dial, so a pinch that starts on the page never gets here and
    // InkSurface zooms the page exactly as it always did.
    private readonly DialPinch _pinch = new();
    private bool _firstTouch;           // the armed press (_pointer) is a finger

    /// <summary>A finger lands on the shield. Returns true when DialPinch took it -
    /// as the second finger of a pinch, or swallowed (a third finger, a second
    /// finger after the first began scrubbing or dragging, a finger while a
    /// pinch's leftover finger is still down) - and false when the ordinary
    /// press logic should run. A swallowed finger does NOT re-arm the
    /// one-pointer machine on its own pointer, which is what a second press used
    /// to do and which orphaned the first finger's gesture.</summary>
    private void CancelActiveDrag()
    {
        _dragHoldTimer.Stop();
        _dragArmed = false;
        StopLiftPulse();
        _assign.Stop();
        _assignSlot = -1;
        _dragProp = null;
        _scrubbing = false;
        bool wasDragging = _dragging;
        _dragging = false;
        _dragMoved = false;
        _pressed = false;
        _pointer = null;
        _pressZone = Zone.None;
        _pinch.Reset();
        try { _shield.ReleasePointerCaptures(); } catch { }
        if (wasDragging)
        {
            Place();
            Refresh();
        }
    }

    private bool TryPinch(PointerRoutedEventArgs e, Point at)
    {
        uint id = e.Pointer.PointerId;
        // §60.21 (stage 2): a second finger during an active drag cancels the drag
        // and reverts the dial to its resting place (not during pre-drag dwell,
        // where a second finger still starts a two-finger resize pinch).
        if (_dragging && _pointer != null && id != _pointer)
        {
            CancelActiveDrag();
            e.Handled = true;
            return true;
        }
        bool resting = DialPinch.FirstResting(_firstTouch, _dragMoved, _scrubbing);
        var take = _pinch.Down(id, at.X, at.Y, _pressed ? _pointer : null, resting,
                               DialSize.FromStored(_h.Library().DialScale));
        if (take == PinchTake.Ordinary) return false;
        e.Handled = true;
        if (take == PinchTake.Swallowed) return true;

        // Started: keep the second finger's moves coming here, or give up on it.
        bool captured;
        try { captured = _shield.CapturePointer(e.Pointer); }
        catch (ArgumentException) { captured = false; }
        if (!captured) { _pinch.Cancel(id); return true; }

        // The first finger's own gesture ends here: no tap, no scrub, no drag, no
        // press-and-hold menu, no open value card.
        _dragHoldTimer.Stop(); _dragArmed = false;
        StopLiftPulse();
        _assign.Stop(); _assignSlot = -1;
        _dragProp = null; _scrubbing = false;
        _dragging = false; _dragMoved = false;
        _popover.Close();
        _hoverSlot = -1; _hoverZone = Zone.None;
        _pinchUser = _pinch.Scale;
        return true;
    }

    /// <summary>The fingers moved: the size follows them, proportionally, at
    /// once. Only the render scale, the shield and the dock move - no Refresh, no
    /// grain bake, and no DiscChanged, so panes move once when the fingers
    /// lift rather than chasing the dial.</summary>
    private void UpdatePinch(double scale)
    {
        _pinchUser = scale;
        if (SyncScale()) PlaceAt(IsFreePlacement() ? FreePoint() : AnchorPoint(CurrentAnchor));
    }

    /// <summary>A finger of the pinch lifted (or its pointer was lost): the size
    /// the fingers reached is remembered - one whole percent, written only when
    /// it changed - and the dial is laid out, painted and announced ONCE at it.
    /// Reentrancy: ReleasePointerCapture raises PointerCaptureLost
    /// synchronously, so DialPinch has already closed the pinch BEFORE the
    /// release below.</summary>
    private void EndPinch(double scale, PointerRoutedEventArgs? e)
    {
        _pressed = false; _pointer = null;
        if (e != null)
        {
            e.Handled = true;
            try { _shield.ReleasePointerCapture(e.Pointer); } catch { }
        }

        var lib = _h.Library();
        var (v, changed) = DialSize.Commit(lib.DialScale, scale);
        _pinchUser = null;
        if (changed)
        {
            lib.DialScale = v;
            try { _h.Save(); } catch { }
        }
        SyncScale();
        Place();
        Refresh();                  // bakes the grain at the settled size
        if (changed) ScaleChanged?.Invoke(v);
    }

    /// <summary>The size the dial is saved at (70%..160%, 100% when absent).</summary>
    public double UserScale => DialSize.FromStored(_h.Library().DialScale);

    /// <summary>Raised when a PINCH lands a new size, carrying it, so an open
    /// Settings slider can show it. Not raised by <see cref="SetUserScale"/>:
    /// the slider that called it already shows it.</summary>
    public event Action<double>? ScaleChanged;

    /// <summary>§60.21: whether hold-to-drag is enabled on the dial.</summary>
    public bool DragEnabled => _h.Library().DialDragEnabled;

    /// <summary>§60.21: turns hold-to-drag on or off; switching off mid-drag or
    /// mid-hold immediately cancels the gesture and restores the dial's position.</summary>
    public void SetDragEnabled(bool on)
    {
        var lib = _h.Library();
        if (lib.DialDragEnabled != on)
        {
            lib.DialDragEnabled = on;
            try { _h.Save(); } catch { }
        }
        if (!on && (_dragging || _dragArmed)) CancelActiveDrag();
    }

    /// <summary>§60.21: hold duration in ms (clamped to 200..1200).</summary>
    public int HoldTime => DialDrag.ClampHoldMs(_h.Library().DialHoldTime);

    /// <summary>§60.21: sets the hold duration in ms, writing only when changed.</summary>
    public void SetHoldTime(int ms)
    {
        var lib = _h.Library();
        var (v, changed) = DialDrag.CommitHoldMs(lib.DialHoldTime, ms);
        if (changed)
        {
            lib.DialHoldTime = v;
            try { _h.Save(); } catch { }
        }
        _dragHoldTimer.Interval = TimeSpan.FromMilliseconds(v);
    }

    /// <summary>The size from Settings' slider and its reset: written to the
    /// library only when it changes, then the dial is re-laid out live - the same
    /// Place() a pinch and a window resize get.</summary>
    public void SetUserScale(double scale)
    {
        var lib = _h.Library();
        var (v, changed) = DialSize.Commit(lib.DialScale, scale);
        if (changed)
        {
            lib.DialScale = v;
            try { _h.Save(); } catch { }
        }
        if (_on) { Place(); Refresh(); }
    }

    /// <summary>Works out the scale the dial is DRAWN at and, when it moved, puts
    /// it on the render transform. The user's size times touch mode's 1.1, held to
    /// what the window fits and never below today's size unless the user asked
    /// for smaller (<see cref="DialSize.Effective"/>). Everything that reads the
    /// dial's radius reads <c>_scale</c>, so this is the one place the size
    /// enters: docking, the disc panes keep clear of, the value popover, the
    /// shield and the colour wheel's clearance.</summary>
    private bool SyncScale()
    {
        var lib = _h.Library();
        double user = _pinchUser ?? DialSize.FromStored(lib.DialScale);
        double was = _scale;
        _scale = DialSize.Effective(user, lib.TouchMode, Half,
                                    _host.ActualWidth, _host.ActualHeight, _topInset, BottomReserve);
        // A5 (screen run, d321298): after a relaunch the stored 135% moved the slider
        // and the dial's PLACEMENT but the dial was DRAWN at 100%, because the
        // transform was only written when _scale CHANGED, and _scale can already be
        // the size while the transform is not (it is 1.0 until something writes
        // it, and Drop's animation used to hold its own end value over a later
        // write). The transform is therefore compared to the size ITSELF, on every
        // call, and written whenever it is off (DialSize.NeedsDraw).
        var st = (ScaleTransform)_wheel.RenderTransform;
        if (DialSize.NeedsDraw(st.ScaleX, _scale) || DialSize.NeedsDraw(st.ScaleY, _scale))
            st.ScaleX = st.ScaleY = _scale;
        return DialSize.NeedsDraw(was, _scale);
    }

    /// <summary>60.18: keeps the dial's grain the right one for the page colour and the
    /// size on screen. ONE bitmap, the dial's own circle, baked at ONE TEXEL PER
    /// PHYSICAL PIXEL (the dial's diameter times the dial's scale times the display's
    /// rasterization scale), so at 200% a 196 DIP dial is 392 px across and crisp; it
    /// is cached by (colour, size) and a repaint that changes neither costs a
    /// comparison. It is never regenerated per frame, and not at all while a pinch is
    /// in flight - the old bitmap is simply scaled with the dial for those moments and
    /// the right one is baked when the fingers lift. A ground that takes no grain
    /// (black and the near-blacks, DialRing.GrainFlatBelow) shows the face alone.
    ///
    /// <para><b>D2 (screen run, d321298): never before the scale is known.</b> The
    /// first bake used to run from the first Refresh, when the host has no
    /// XamlRoot yet and the scale read as 1.0 - one texel per DIP, stretched 2x on
    /// a 200% display, which is the soft grain the run measured at launch (a
    /// later bake was crisp). Now a null XamlRoot bakes NOTHING (the dial shows
    /// its exact page colour, with no grain, for those few milliseconds), the
    /// root's Changed event is hooked once it exists, and a change of
    /// rasterization scale re-bakes (the size in pixels is in the cache key).</para></summary>
    private void SyncGrain(Color ground, bool grain)
    {
        if (_pinchUser != null) return;
        var root = _host.XamlRoot;
        if (root == null) return;
        if (!_rootChangedHooked)
        {
            _rootChangedHooked = true;
            try { root.Changed += (_, _) => { if (_on) { Place(); var g = PageGround; int wasPx = _penPx; SyncGrain(g, DialRing.HasGrain(g)); if (PreviewPx() != wasPx) Refresh(); } }; } catch { }
        }
        if (!grain) { _grain.Visibility = Visibility.Collapsed; return; }
        double rs = 1.0;
        try { rs = root.RasterizationScale; } catch { return; }
        int px = (int)Math.Round(RingOut * 2 * _scale * rs);
        if (px < 8) return;
        uint colour = ((uint)ground.R << 16) | ((uint)ground.G << 8) | ground.B;
        if (_grainNow == (colour, px) && _grain.Source != null) { _grain.Visibility = Visibility.Visible; return; }

        WriteableBitmap? bmp = null;
        foreach (var g in _grains) if (g.Colour == colour && g.Px == px) { bmp = g.Bmp; break; }
        if (bmp == null)
        {
            try
            {
                var bytes = DialRing.BakeFace(ground, px);
                bmp = new WriteableBitmap(px, px);
                using (var st = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bmp.PixelBuffer))
                    st.Write(bytes, 0, bytes.Length);
                bmp.Invalidate();
                _grains.Add((colour, px, bmp));
                if (_grains.Count > 4) _grains.RemoveAt(0);
            }
            catch { _grain.Visibility = Visibility.Collapsed; return; }
        }
        _grain.Source = bmp;
        _grainNow = (colour, px);
        _grain.Visibility = Visibility.Visible;
    }

    /// <summary>The one place the wheel's parts are laid out against a centre.
    /// Taken as a parameter rather than read from <see cref="_centre"/> so a drag
    /// can move the dial without first having to write its resting anchor - the
    /// snap only happens on release, and a half-finished drag must never be what
    /// the library records.</summary>
    private void PlaceAt(Point centre)
    {
        if (!Enforce()) return;
        double w = _host.ActualWidth, h = _host.ActualHeight;
        if (w <= 0 || h <= 0) return;
        // Which way the popover and the colour wheel's chrome lean. It used to be
        // the pen dock; it is now WHICH HALF OF THE WINDOW THE DIAL IS IN, which
        // is the question that was always being asked - the pen dock was just the
        // only answer available while the dial could not move. A top-centre dial
        // takes the left-hand reading, matching its resting dock.
        _mirrored = centre.X > w / 2;
        // Undo and redo follow the DOCK, not the live centre, so a drag across the window's middle does
        // not flip them mid-gesture: they mirror to 3 o'clock when the dial lands on a right-hand dock.
        _onRight = DialRing.PairOnRight(DockColumn(CurrentAnchor));
        double cx = centre.X, cy = centre.Y;
        _centre = new Point(cx, cy);

        // Margin, not Canvas.Left: this layer is a GRID, and a Grid ignores the
        // Canvas attached properties - which parked the whole wheel at (0,0)
        // while the hit maths believed it sat at the pad.
        _wheel.Margin = new Thickness(cx - Half, cy - Half, 0, 0);

        // The shield has to be the size the wheel is actually PAINTED at, or the
        // outer band of every sector is drawn and cannot be pressed.
        double rim = DialReach.Rim(PopOut, _scale);
        _shield.Width = _shield.Height = rim * 2;
        _shield.Margin = new Thickness(cx - rim, cy - rim, 0, 0);
        // default 9 (orchestrator, owner may overrule): the scrub preview's box follows the dial, so the
        // hoop keeps its place around the ring at 70% and 160% (it was a fixed 420 DIP: 25 DIP clear of
        // a 160% rim and 120 DIP clear of a 70% one)
        double box = PreviewSide;
        _preview.Width = _preview.Height = box;
        _preview.Margin = new Thickness(cx - box / 2, cy - box / 2, 0, 0);
        PlacePopover();
    }

    /// <summary>§76: the popover grows out of the centre disc, over the ring, to the
    /// RIGHT. On a right-hand dock it goes to the left instead, or it would hang off
    /// the window it is docked against.</summary>
    private void PlacePopover()
    {
        if (!_popover.IsOpen) return;
        _popover.Dock(_centre, DiscR * _scale, _mirrored, _host.ActualWidth);
    }

    /// <summary>The ToolUiChanged subscriber: a dumb re-render of whatever the
    /// shared state now says. Never writes state.</summary>
    public void Refresh()
    {
        if (!Enforce()) return;
        var lib = _h.Library();
        // §60: the size is the user's (Library.DialScale, or a pinch in flight)
        // times touch mode's 1.1, held to what the window fits - DialSize.
        if (SyncScale()) Place();

        // Stage 1 fix round (review minor 4): NOTHING on the dial reads a shell token any
        // more - not the centre dot of a colourless tool, not its hover ring, not the
        // tool-options strip under the dial, not the scrub hoop. Every colour below comes
        // from DialRing.Ring(page ground).

        // ---- §60.18: THE WHOLE DIAL IS THE PAGE'S EXACT COLOUR -----------
        //
        // Everything that is painted ON the dial - the face, the hover wash, the
        // separators, the outer hairline, the labels, the readouts and the glyphs -
        // comes from DialRing, keyed to the PAGE's ground (the paper the user is
        // drawing on) and to nothing in the shell or the app theme: the theme
        // colours the top bar only. The face is the page's colour BYTE FOR BYTE, ring
        // and centre alike, so a totally black page gives a totally black dial; the
        // page's grain lies over it as a still bitmap (SyncGrain), except on a ground
        // too dark to carry one.
        //
        // §76 (the user, 2026-12-24: "exactly as concepts") changes three things in
        // that: the centre is a filled disc, a step off the page (DialRing.Hub); the
        // chosen slot is a RAISED slice, wider than its neighbours; and nothing at all
        // is painted behind undo and redo, so the page shows there.
        var pg = PageGround;
        var ring = DialRing.Ring(pg);
        uint pgArgb = DialRefreshSignature.PackArgb(pg.A, pg.R, pg.G, pg.B);
        if (_lastFaceArgb != pgArgb)
        {
            _lastFaceArgb = pgArgb;
            _face.Fill = new SolidColorBrush(ring.Face);
            _face.Stroke = new SolidColorBrush(ring.Edge);
            _hub.Fill = new SolidColorBrush(ring.Hub);
            _popover.Repaint();
        }

        var penQuality = PenRenderVersion.ParseQuality(lib.PenQuality);
        if (penQuality != _lastPenQuality)
        {
            _lastPenQuality = penQuality;
            _penPreviews.Clear();
        }

        _onRight = DialRing.PairOnRight(DockColumn(CurrentAnchor));
        ShapeFace();
        var ids = ResolveSlots();
        int active = -1;
        for (int i = 0; i < Slots; i++) if (IsActive(ids[i])) { active = i; break; }

        var taken = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Slots; i++)
        {
            string? bar = TopBarKey(ids[i]);
            if (bar != null) taken.Add(bar);
        }

        for (int s = 0; s < Segments; s++)
        {
            var role = DialRing.RoleOfSegment(s, _onRight);
            FrameworkElement? art;
            double markOpacity;
            if (role.Kind != DialRing.SegmentKind.Tool)
            {
                // OWNER RULING 2026-11-25 (§60.20): Undo and Redo sit in the ring at
                // MarkR with no disc, no background of their own, and never light up;
                // dimmed to DialRing.UnavailableOpacity when unavailable.
                bool canAct = role.Kind == DialRing.SegmentKind.Undo
                    ? _surface.UndoManager.CanUndo
                    : _surface.UndoManager.CanRedo;
                var segSig = DialRefreshSignature.ForAction(role.Kind, pgArgb, canAct);
                if (!DialRefreshSignature.NeedsSegmentUpdate(_segSig[s], segSig)) continue;
                _segSig[s] = segSig;

                // §1.1: separators are hairlines between the slices. §60.18: about 30% as
                // opaque as they were, held to a floor on every paper (DialRing.Ring).
                _sep[s].Stroke = new SolidColorBrush(ring.Separator);
                _mark[s].Children.Clear();
                _sector[s].Fill = new SolidColorBrush(Colors.Transparent);
                _sector[s].Opacity = 1;
                art = Icons.Mark(Icons.UndoBent, ring.GlyphInk, MarkBox, stroked: true,
                    mirror: role.Kind == DialRing.SegmentKind.Redo);
                markOpacity = canAct ? 1 : DialRing.UnavailableOpacity;
                Turn(_mark[s], 0);
                PlaceMark(s, ActionR);
                _label[s].Text = "";
                _label[s].Opacity = 0;
                _rimArc[s].Opacity = 0;
                _rimEdge[s].Opacity = 0;
            }
            else
            {
                int i = role.Slot;
                string id = ids[i];
                bool live = Available(id);
                bool act = i == active;
                bool empty = id.Length == 0;
                bool hover = DialRing.HoverWash(_hoverSlot == i, act, live, empty);
                var pen = PenOf(id);
                var arc = SlotColour(id);
                int px = pen != null ? PreviewPx() : 0;
                string? extraIcon = null;
                bool extraStroked = false;
                if (pen == null && id.StartsWith(KindCmd, StringComparison.Ordinal) && Extra(id[KindCmd.Length..]) is { } x)
                {
                    extraIcon = x.Icon;
                    extraStroked = x.Stroked;
                }
                var segSig = DialRefreshSignature.ForTool(
                    i, id, pgArgb, act, hover, live,
                    arc.HasValue, arc is { } ac ? DialRefreshSignature.PackArgb(ac.A, ac.R, ac.G, ac.B) : 0u,
                    px, pen, penQuality, extraIcon, extraStroked);
                if (!DialRefreshSignature.NeedsSegmentUpdate(_segSig[s], segSig)) continue;
                _segSig[s] = segSig;

                // §1.1: separators are hairlines between the slices. §60.18: about 30% as
                // opaque as they were, held to a floor on every paper (DialRing.Ring).
                _sep[s].Stroke = new SolidColorBrush(ring.Separator);
                _mark[s].Children.Clear();

                // ---- §76: the chosen slot's colour is painted by SyncLift, over the
                // separators; this path is only the hover wash. ------------------------
                Color lit = act ? DialRing.LightUp(pg, arc) : default;
                _sector[s].Fill = new SolidColorBrush(hover ? ring.Hover : Colors.Transparent);
                _sector[s].Opacity = 1;

                // ---- §60.18 (D1, D2, D6): WHAT STANDS ON THE FACE ----------------------
                Color fg = act ? DialRing.OnLit(lit) : ring.GlyphInk;
                Color rim = default;
                if (pen != null && arc is { } penColour)
                {
                    fg = DialRing.PreviewInk(penColour, act);
                    if (!act) rim = DialRing.PreviewEdge(pg, penColour);
                }
                art = SlotArt(id, fg, pen != null ? DialRing.PreviewScale(pen.Size) : 1, i, act, rim);
                // §76: a mark leans with its slice, as in Concepts. Letters are the one
                // mark that must never be upside down, so the text tool leans as the
                // numbers do.
                double lean = SegmentMid(s);
                Turn(_mark[s], id == KindTool + "Text" ? ReadingAngle(lean) : lean);
                PlaceMark(s, MarkR);

                _label[s].Text = pen != null ? SizeLabel(pen.Size) : "";
                _label[s].Foreground = new SolidColorBrush(act ? DialRing.OnLit(lit) : ring.Ink);

                markOpacity = DialRing.MarkOpacity(empty, live, ring.PlusOpacity);
                _label[s].Opacity = live ? 1 : 0;

                // §1.5: a band along the ring's inner edge, in the pen's colour, filling
                // the slice edge to edge. Neutral tools paint nothing at all.
                if (live && arc is { } c)
                {
                    _rimArc[s].Stroke = new SolidColorBrush(c);
                    _rimArc[s].Opacity = 1;
                }
                else _rimArc[s].Opacity = 0;
                _rimEdge[s].Stroke = new SolidColorBrush(rim);
                _rimEdge[s].Opacity = live && rim.A > 0 ? 1 : 0;
            }

            if (art != null && art.Parent is Panel oldHost && !ReferenceEquals(oldHost, _mark[s]))
                oldHost.Children.Remove(art);
            if (art != null) _mark[s].Children.Add(art);
            _mark[s].Opacity = markOpacity;
        }
        SyncLift(active < 0 ? -1 : DialRing.SlotSegment(active, _onRight),
                 active < 0 ? default : DialRing.LightUp(pg, SlotColour(ids[active])), ring.Shaded);
        if (!taken.SetEquals(_taken)) { _taken = taken; SlotsChanged?.Invoke(_taken); }

        SyncGrain(pg, ring.Grain);

        // ---- §1.4 the inner disc ----------------------------------------
        var ap = ToolPen();
        bool eraser = _h.ToolTag() == "Eraser";
        bool[] enabled = { Enabled(Prop.Size), Enabled(Prop.Opacity), Enabled(Prop.Smooth) };
        // 16.9: with a stroke selected the disc reports THAT STROKE's values, not
        // the active pen's - in the reference capture a selected stroke reads
        // size, stability 0% and opacity 100% while the Select tool is in hand,
        // which the pen-only path below cannot produce. A selection that
        // disagrees with itself prints an em dash: the control is still live
        // (the subject HAS the property) but there is no single number to show,
        // which is a different state from having none.
        var sel = SelectionState.Current;
        string Read(Prop p, float? v, string suffix, float scale)
        {
            if (sel.Any) return v is { } n ? $"{n * scale:0.#}{suffix}" : "—";
            return "";
        }
        // 17.14: A DISABLED READOUT SHOWS NOTHING, NOT A DASH. The guard is
        // enabled[] - the array Refresh has ALREADY read out of the one disabled
        // predicate - and it is also load-bearing: ap is null whenever the active
        // tool is not a pen, and the pen fallbacks below dereference it.
        // Short-circuiting on enabled[] is what keeps them from being evaluated.
        string[] read =
        {
            !enabled[0] ? ""
                : Read(Prop.Size, sel.Size, " px", 1f) is { Length: > 0 } a0 ? a0
                : eraser ? (lib.EraserSize <= 0 ? Loc.T("Wheel.Auto") : $"{lib.EraserSize:0} px")
                : $"{ap!.Size:0.#} px",
            !enabled[1] ? ""
                : Read(Prop.Opacity, sel.Opacity, "%", 100f) is { Length: > 0 } a1 ? a1
                : $"{ap!.Opacity * 100:0}%",
            !enabled[2] ? ""
                : Read(Prop.Smooth, sel.Stability, "%", 100f) is { Length: > 0 } a2 ? a2
                : $"{ap!.Stabiliser * 100:0}%",
        };

        // §76: the readouts and glyphs stand on the centre disc, in its own ink (4.5:1
        // on it); one that has nothing to report is dimmed to 40%, and the dot has no
        // outline but a hairline on a light page.
        var ink = ring.HubInk;
        var muted = PageTheme.WithAlpha(ink, 102);
        var dotOutline = PageTheme.WithAlpha(ink, ring.Shaded ? (byte)30 : (byte)0);
        SyncCenterGlyph(0, _sizeGlyph, Icons.Size, enabled[0] ? ink : muted, stroked: false, enabled[0]);
        SyncCenterGlyph(1, _opacGlyph, Icons.Opacity, enabled[1] ? ink : muted, stroked: false, enabled[1]);
        SyncCenterGlyph(2, _smoothGlyph, Icons.Smoothness, enabled[2] ? ink : muted, stroked: true, enabled[2]);
        TextBlock[] readTexts = { _sizeText, _opacText, _smoothText };
        for (int ri = 0; ri < 3; ri++)
        {
            var t = readTexts[ri];
            if (t.Text != read[ri]) t.Text = read[ri];
            var col = enabled[ri] ? ink : muted;
            uint colArgb = DialRefreshSignature.PackArgb(col.A, col.R, col.G, col.B);
            if (_lastReadoutFg[ri] != colArgb)
            {
                _lastReadoutFg[ri] = colArgb;
                t.Foreground = new SolidColorBrush(col);
            }
            double op = enabled[ri] ? 1 : 0.6;
            if (t.Opacity != op) t.Opacity = op;
        }
        // 16.5 / 16.4. Placement is state-dependent, so it happens here rather
        // than once in BuildWheel.
        LayoutSizeRow(enabled[0]);
        LayoutReadouts(_opacGlyph, _opacText, Prop.Opacity, enabled[1], +1);
        LayoutReadouts(_smoothGlyph, _smoothText, Prop.Smooth, enabled[2], -1);

        // 16.3: "The colour circle goes WHITE and becomes unusable" for a subject
        // that cannot be recoloured. Not muted, not dimmed - white, which is the
        // one fill that cannot be mistaken for a colour the subject carries.
        // 16.9 keeps it live for a stroke and fills it with THAT STROKE's colour.
        //
        // NOTE what is NOT touched here: the per-pen colour bands on the ring,
        // painted above as _rimArc. 16.3 is explicit that they must not grey. They
        // REPORT which colour each pen carries, and that stays true whatever is
        // selected.
        bool colourDead = ColourInert;
        _dot.Fill = new SolidColorBrush(colourDead ? Colors.White : SelectionColour() ?? ActiveColour());
        _dot.Stroke = new SolidColorBrush(
            colourDead ? dotOutline : _hoverZone == Zone.Dot ? ring.HubInk : dotOutline);
        _dot.StrokeThickness = !colourDead && _hoverZone == Zone.Dot ? 2 : 1;

        // ---- 11.2 item 13: hover indicators ------------------------------
        PlaceHover();

        BuildToolOptions(ring.OptionsInk, ring.OptionsEdge, ring.OptionsPlate);
        _popover.Sync();
        // 10.2 item 9: the preview follows the POPOVER, not the drag.
        SyncPreview();
    }

    /// <summary>11.2 item 13: "hover indicators on opacity, size and stability." A
    /// soft plate behind whichever of the three the pointer is over. The colour dot
    /// keeps its own accent ring, which it already had and which reads better on a
    /// filled circle than a plate behind it would. (§60.20: undo and redo are ring
    /// segments with no plate and no hover wash; they stay transparent.)
    ///
    /// <para>11.20 item 10: the plate is now the HIT REGION, drawn exactly.
    /// Rebuilt each paint rather than cached - WinUI's one-parent rule covers
    /// Geometry, and a shared instance throws mid-Refresh. Twenty segments cost
    /// nothing next to that risk.</para></summary>
    private void PlaceHover()
    {
        // §76: with nothing under the pointer, the section whose card is open keeps
        // its wash, so the card is seen to belong to it.
        bool hovered = PropOf(_hoverZone) is not null;
        var zone = hovered ? _hoverZone
                 : _popover.IsOpen && Enum.TryParse<Prop>(_popover.OpenProperty, out var open) ? ZoneOf(open)
                 : Zone.None;
        if (HoverGeometry(zone) is not { } geo)
        {
            _hoverPlate.Visibility = Visibility.Collapsed;
            return;
        }
        _hoverPlate.Data = geo;
        var wash = DialRing.Ring(PageGround).HubHover;
        _hoverPlate.Fill = new SolidColorBrush(hovered ? wash : PageTheme.WithAlpha(wash, (byte)(wash.A * 2 / 5)));
        _hoverPlate.Visibility = Visibility.Visible;
    }

    /// <summary>11.20 item 10 / 11.22 item 1: the exact region Aim resolves to
    /// <paramref name="z"/>.
    ///
    /// <para>One annular sector per control, from the colour dot's edge to the
    /// disc's, built by the SAME <see cref="Sector"/> the tools ring is drawn
    /// with - so the arcs cannot acquire their own flag bugs. Read the bearings
    /// off the quadrant table beside the constants; they are the only place the
    /// outline's shape is stated, and Aim's degrees are derived from the same
    /// table, so the two cannot drift apart.</para>
    ///
    /// <para>Rebuilt each paint rather than cached: WinUI's one-parent rule
    /// covers Geometry, and a shared instance throws mid-Refresh.</para></summary>
    private static Geometry? HoverGeometry(Zone z) => z switch
    {
        Zone.Size => Sector(EndSmooth, EndSize, DotR, DiscR),
        Zone.Opacity => Sector(EndSize, EndOpacity, DotR, DiscR),
        Zone.Smooth => Sector(EndOpacity, EndSmooth, DotR, DiscR),
        _ => null,
    };

    private static Zone ZoneOf(Prop p) => p switch
    {
        Prop.Size => Zone.Size,
        Prop.Opacity => Zone.Opacity,
        _ => Zone.Smooth,
    };

    /// <summary>§76: the ring's face is the eight tool slices and nothing else; the
    /// page shows behind undo and redo. The gap follows the pair when the dial moves
    /// to the right-hand side, and the lines beside the pair go with it (the face's own
    /// edge draws them).</summary>
    private void ShapeFace()
    {
        if (_faceOnRight == _onRight) return;
        _faceOnRight = _onRight;
        int a = DialRing.UndoSegment(_onRight), b = DialRing.RedoSegment(_onRight);
        int first = Math.Min(a, b), last = Math.Max(a, b);
        _face.Data = Sector(SegmentMid(last) + Span / 2, SegmentMid(first) - Span / 2, RingIn, RingOut);
        for (int s = 0; s < Segments; s++)
            _sep[s].Visibility = s == first || s == last || s == (last + 1) % Segments
                ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>§76: the chosen slot, raised: its slice in the pen's own colour
    /// (white for a tool that has none), a little wider than its neighbours and over
    /// their lines and the colour band. On a light page three faint rims under it make
    /// its soft shade; they are plain strokes, so they cost no effect layer.</summary>
    private void SyncLift(int seg, Color lit, bool shaded)
    {
        // a dark pen raised on a dark page: the same faint edge as its mark takes
        var edge = seg < 0 || shaded ? default : DialRing.PreviewEdge(PageGround, lit);
        if (_liftEdge != edge) _lift.Stroke = new SolidColorBrush(_liftEdge = edge);
        var want = (seg, DialRefreshSignature.PackArgb(lit.A, lit.R, lit.G, lit.B), shaded);
        if (_liftNow == want) return;
        bool moved = _liftNow?.Seg != seg;
        _liftNow = want;
        _lift.Visibility = seg < 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var p in _liftShade)
        {
            p.Visibility = seg >= 0 && shaded ? Visibility.Visible : Visibility.Collapsed;
            if (moved && seg >= 0) p.Data = Raised(SegmentMid(seg));
        }
        if (seg < 0) return;
        if (moved) _lift.Data = Raised(SegmentMid(seg));
        _lift.Fill = new SolidColorBrush(lit);
    }

    /// <summary>The raised slice's outline round the midline <paramref name="mid"/>.</summary>
    private static Geometry Raised(double mid)
    {
        double b0 = mid - Span / 2 - LiftDeg, b1 = mid + Span / 2 + LiftDeg;
        double turn = LiftCorner / RingOut * 180 / Math.PI;
        var fig = new PathFigure { StartPoint = Pt(b0, RingIn), IsClosed = true, IsFilled = true };
        fig.Segments.Add(new LineSegment { Point = Pt(b0, RingOut - LiftCorner) });
        fig.Segments.Add(new QuadraticBezierSegment { Point1 = Pt(b0, RingOut), Point2 = Pt(b0 + turn, RingOut) });
        fig.Segments.Add(new ArcSegment { Point = Pt(b1 - turn, RingOut), Size = new Size(RingOut, RingOut),
                                          SweepDirection = SweepDirection.Clockwise });
        fig.Segments.Add(new QuadraticBezierSegment { Point1 = Pt(b1, RingOut), Point2 = Pt(b1, RingOut - LiftCorner) });
        fig.Segments.Add(new LineSegment { Point = Pt(b1, RingIn) });
        fig.Segments.Add(new ArcSegment { Point = Pt(b0, RingIn), Size = new Size(RingIn, RingIn),
                                          SweepDirection = SweepDirection.Counterclockwise });
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return geo;
    }

    /// <summary>§76: a number leans with its slice, turned over in the lower half so
    /// that none is upside down.</summary>
    private static double ReadingAngle(double bearing) => bearing > 90 && bearing < 270 ? bearing - 180 : bearing;

    /// <summary>Centre a segment's mark on its midline, <paramref name="r"/> from the
    /// middle.</summary>
    private void PlaceMark(int seg, double r)
    {
        var at = Pt(SegmentMid(seg), r);
        Canvas.SetLeft(_mark[seg], at.X - MarkBox / 2);
        Canvas.SetTop(_mark[seg], at.Y - MarkBox / 2);
    }

    private static void Turn(UIElement e, double angle)
    {
        if (e.RenderTransform is RotateTransform r && r.Angle != angle) r.Angle = angle;
    }

    private void SyncCenterGlyph(int idx, Canvas host, string data, Color fg, bool stroked, bool enabled)
    {
        var sig = DialRefreshSignature.ForCenterGlyph(
            data, DialRefreshSignature.PackArgb(fg.A, fg.R, fg.G, fg.B), stroked, enabled);
        if (!DialRefreshSignature.NeedsCenterGlyphUpdate(_glyphSig[idx], sig)) return;
        _glyphSig[idx] = sig;
        Glyph(host, data, fg, stroked);
    }

    private static void Glyph(Canvas host, string data, Color fg, bool stroked)
    {
        host.Children.Clear();
        // A stroked mark scales its pen with the box, so at 14 DIP a 2.1-unit
        // pen lands under a pixel and the wave greys out. It keeps its weight.
        host.Children.Add(Icons.Mark(data, fg, SetBox, stroked: stroked, thickness: 2.9));
    }

    /// <summary>§1.4 row 1: the size glyph and its readout are a PAIR, centred
    /// together on the disc's midline - so the pair has to be measured before it
    /// can be placed, unlike everything else here.
    ///
    /// <para>16.4: the size row is already a centred pair, so being unavailable
    /// costs it no rearrangement - only the 2.73 DIP that separates 14.1's
    /// Row1Y from the middle of the top section.</para>
    ///
    /// <para>17.14: and the readout is EMPTY by then, not "-", so the pair is
    /// the glyph and nothing else. The 5 DIP that separates a mark from its
    /// number has to go with the number, or the glyph would centre 2.5 DIP left
    /// of the midline - the gap holding a place for a readout that is not
    /// there.</para></summary>
    private void LayoutSizeRow(bool enabled)
    {
        _sizeText.Measure(new Size(200, 40));
        double tw = _sizeText.DesiredSize.Width;
        double total = SetBox + (tw > 0 ? SetGap + tw : 0);
        double x = Half - total / 2;
        double y = enabled ? Row1Y : SectionMid(Prop.Size).Y;
        Canvas.SetLeft(_sizeGlyph, x);
        Canvas.SetTop(_sizeGlyph, Half + y - SetBox / 2);
        Canvas.SetLeft(_sizeText, x + SetBox + SetGap);
        Canvas.SetTop(_sizeText, Half + y - ReadoutSize * 0.72);
    }

    // ===================================================================
    // Geometry helpers. BEARINGS: 0 at twelve o'clock, positive clockwise -
    // the reference's own convention, and the only one used in this file.
    // ===================================================================
    private static Point Polar(double bearing, double r)
    {
        double t = (bearing - 90) * Math.PI / 180;
        return new Point(r * Math.Cos(t), r * Math.Sin(t));
    }

    /// <summary>A bearing and a radius to a point in the wheel canvas.</summary>
    private static Point Pt(double bearing, double r)
    {
        var p = Polar(bearing, r);
        return new Point(Half + p.X, Half + p.Y);
    }

    private static double Norm360(double d) => ((d % 360) + 360) % 360;
    private static double Norm01(double v, double lo, double hi) => Math.Clamp((v - lo) / (hi - lo), 0, 1);

    /// <summary>The bearing of ring segment <paramref name="seg"/>'s midline (0..9).</summary>
    private static double SegmentMid(int seg) => Norm360(Sector0 + Span * seg);

    /// <summary>The bearing of tool <paramref name="slot"/>'s midline (0..7) on the current dock.</summary>
    private double SlotMid(int slot) => SegmentMid(DialRing.SlotSegment(slot, _onRight));

    /// <summary>A true annular sector, bearings sweeping clockwise from
    /// <paramref name="b0"/> to <paramref name="b1"/>.</summary>
    private static Geometry Sector(double b0, double b1, double rIn, double rOut)
    {
        bool large = Norm360(b1 - b0) > 180;
        var fig = new PathFigure { StartPoint = Pt(b0, rOut), IsClosed = true, IsFilled = true };
        fig.Segments.Add(new ArcSegment { Point = Pt(b1, rOut), Size = new Size(rOut, rOut),
                                          SweepDirection = SweepDirection.Clockwise, IsLargeArc = large });
        fig.Segments.Add(new LineSegment { Point = Pt(b1, rIn) });
        fig.Segments.Add(new ArcSegment { Point = Pt(b0, rIn), Size = new Size(rIn, rIn),
                                          SweepDirection = SweepDirection.Counterclockwise, IsLargeArc = large });
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return geo;
    }

    /// <summary>An open arc, for §1.5's rim colours.</summary>
    private static Geometry Arc(double b0, double b1, double r)
    {
        var geo = new PathGeometry();
        var fig = new PathFigure { StartPoint = Pt(b0, r), IsClosed = false, IsFilled = false };
        fig.Segments.Add(new ArcSegment { Point = Pt(b1, r), Size = new Size(r, r),
                                          SweepDirection = SweepDirection.Clockwise,
                                          IsLargeArc = Norm360(b1 - b0) > 180 });
        geo.Figures.Add(fig);
        return geo;
    }

    private void BuildWheel()
    {
        // §60.18: THE FACE - the whole dial, ring and centre, in the page's exact colour
        // (Refresh fills it) - goes in FIRST, and the page's grain over it. There is no
        // drop shadow behind it (the owner's test: "remove the dial's shadow"), no disc
        // under any pen or tool, and no popped sector above the ring.
        _face.StrokeThickness = 1;
        _face.IsHitTestVisible = false;
        _wheel.Children.Add(_face);

        _grain.Width = _grain.Height = RingOut * 2;
        _grain.Stretch = Stretch.Fill;
        _grain.IsHitTestVisible = false;
        _grain.Visibility = Visibility.Collapsed;
        Canvas.SetLeft(_grain, Half - RingOut);
        Canvas.SetTop(_grain, Half - RingOut);
        _wheel.Children.Add(_grain);

        // The ten slices, over the face and its grain: transparent at rest, the hover
        // wash under the pointer on a tool slot, the light-up on the selected one (Refresh).
        for (int s = 0; s < Segments; s++)
        {
            double mid = SegmentMid(s);
            var p = new Path
            {
                Data = Sector(mid - Span / 2 + Seam, mid + Span / 2 - Seam, RingIn, RingOut),
                IsHitTestVisible = false
            };
            _sector[s] = p;
            _wheel.Children.Add(p);
        }

        // Separators AFTER the slices, so they show over a lit one too.
        for (int s = 0; s < Segments; s++)
        {
            double edge = SegmentMid(s) - Span / 2;
            // 60.15 (U2): starts OUTSIDE the colour band, so a separator never cuts it.
            var fig = new PathFigure { StartPoint = Pt(edge, RingIn + ArcStroke), IsClosed = false, IsFilled = false };
            fig.Segments.Add(new LineSegment { Point = Pt(edge, RingOut) });
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            var l = new Path { Data = geo, StrokeThickness = 1, IsHitTestVisible = false };
            _sep[s] = l;
            _wheel.Children.Add(l);
        }

        // 60.15 (U2): the colour bands, over the slices and under the marks. The whole
        // slice, edge to edge, FLAT caps, a hair of overlap each side. Under each, the
        // hairline that shows only for a pen that all but matches the page.
        for (int s = 0; s < Segments; s++)
        {
            double mid = SegmentMid(s);
            double half = Span * ArcSpanFrac / 2 + ArcOverlapDeg / 2;
            _rimEdge[s] = new Path
            {
                Data = Arc(mid - Span / 2, mid + Span / 2, ArcR + ArcStroke / 2 + 0.5),
                StrokeThickness = 1,
                Opacity = 0,
                IsHitTestVisible = false
            };
            _wheel.Children.Add(_rimEdge[s]);
            var p = new Path
            {
                Data = Arc(mid - half, mid + half, ArcR),
                StrokeThickness = ArcStroke,
                StrokeStartLineCap = PenLineCap.Flat,
                StrokeEndLineCap = PenLineCap.Flat,
                IsHitTestVisible = false
            };
            _rimArc[s] = p;
            _wheel.Children.Add(p);
        }

        // §76: the raised slice over the lines and the bands, its shade under it.
        for (int k = 0; k < _liftShade.Length; k++)
        {
            var shade = new Path
            {
                Stroke = new SolidColorBrush(Color.FromArgb(13, 0, 0, 0)),
                StrokeThickness = 2 + 3 * k,
                StrokeLineJoin = PenLineJoin.Round,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            _liftShade[k] = shade;
            _wheel.Children.Add(shade);
        }
        _lift.Visibility = Visibility.Collapsed;
        _lift.IsHitTestVisible = false;
        _wheel.Children.Add(_lift);

        // The MARK takes the inner part of the cell and the LABEL the outer part. §76:
        // both lean with their slice, as in Concepts (10.2 item 6 had kept the marks
        // upright), and a number in the lower half is turned over to read upright.
        for (int s = 0; s < Segments; s++)
        {
            double mid = SegmentMid(s);

            var g = new Canvas
            {
                Width = MarkBox, Height = MarkBox, IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform()
            };
            _mark[s] = g;
            PlaceMark(s, MarkR);
            _wheel.Children.Add(g);

            var lp = Pt(mid, LabelR);
            var t = new TextBlock
            {
                Width = LabelW,
                FontSize = LabelSize,
                // An explicit line box. The default one is ~1.33 em, which at
                // this size is 12.7 DIP against a 10.5 DIP budget, and that
                // overflow alone is enough to push the label back over the rim.
                LineHeight = LabelLine,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = ReadingAngle(mid) }
            };
            Canvas.SetLeft(t, lp.X - LabelW / 2);
            Canvas.SetTop(t, lp.Y - LabelLine / 2);
            _label[s] = t;
            _wheel.Children.Add(t);
        }

        // §76: the centre disc, filled.
        _hub.Width = _hub.Height = DiscR * 2;
        _hub.IsHitTestVisible = false;
        Canvas.SetLeft(_hub, Half - DiscR);
        Canvas.SetTop(_hub, Half - DiscR);
        _wheel.Children.Add(_hub);

        // 11.2 item 13's hover plate, under everything the disc carries so the
        // glyph and its value read on top of it rather than through it.
        _hoverPlate.IsHitTestVisible = false;
        _hoverPlate.Visibility = Visibility.Collapsed;
        _wheel.Children.Add(_hoverPlate);

        // §1.4 inner disc. Row 1 is laid out at paint time (the glyph and its
        // readout are centred as a pair); rows 2 and 3 are fixed by the ratios.
        _sizeText.FontSize = ReadoutSize;                       // §1.4 "size readout 13 DIP semibold"
        _sizeText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _sizeText.IsHitTestVisible = false;
        _sizeGlyph.Width = _sizeGlyph.Height = SetBox;
        _sizeGlyph.IsHitTestVisible = false;
        _wheel.Children.Add(_sizeGlyph);
        _wheel.Children.Add(_sizeText);

        // 16.4 moved these two pairs off the constants and onto the enabled
        // state, so Put/PutValue only add and configure them here; every frame's
        // POSITION comes from LayoutReadouts, which Refresh calls.
        Put(_smoothGlyph, -ColX, ColY, SetBox);
        Put(_opacGlyph, +ColX, ColY, SetBox);
        PutValue(_smoothText, -ValueX, ValueY);
        PutValue(_opacText, +ValueX, ValueY);

        _dot.Width = _dot.Height = DotR * 2;
        _dot.StrokeThickness = 2;

        _dot.IsHitTestVisible = false;
        Canvas.SetLeft(_dot, Half - DotR);
        Canvas.SetTop(_dot, Half - DotR);
        _wheel.Children.Add(_dot);

        void Put(Canvas c, double dx, double dy, double box)
        {
            c.Width = c.Height = box;
            c.IsHitTestVisible = false;
            PlaceBox(c, dx, dy, box);
            _wheel.Children.Add(c);
        }
        void PutValue(TextBlock t, double dx, double dy)
        {
            t.FontSize = ValueSize;                            // §1.4 "values 12 DIP semibold"
            t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            t.TextAlignment = TextAlignment.Center;
            t.Width = ValueW;
            t.IsHitTestVisible = false;
            PlaceValue(t, dx, dy);
            _wheel.Children.Add(t);
        }
    }

    /// <summary>A square box centred at (dx, dy) from the wheel's centre.</summary>
    private static void PlaceBox(UIElement e, double dx, double dy, double box)
    {
        Canvas.SetLeft(e, Half + dx - box / 2);
        Canvas.SetTop(e, Half + dy - box / 2);
    }

    /// <summary>A value TextBlock: a fixed-width centring box whose top sits at
    /// dy - 0.65 * ValueSize, so dy tracks the digits rather than the box.</summary>
    private static void PlaceValue(TextBlock t, double dx, double dy)
    {
        Canvas.SetLeft(t, Half + dx - ValueW / 2);
        Canvas.SetTop(t, Half + dy - ValueSize * 0.65);
    }

    /// <summary>16.4: the middle of a property's SECTION - the mid-radius point
    /// on the quadrant's own midline.
    ///
    /// <para>The bearings are read straight off the quadrant table beside the
    /// constants, the same one HoverGeometry and Aim use, so a section's centre
    /// cannot drift away from the region the pointer resolves to.</para></summary>
    private static Point SectionMid(Prop p) => Polar(
        p switch
        {
            Prop.Size => 0,          // top,   EndSmooth 300 .. EndSize 60
            Prop.Opacity => 120,     // right, EndSize 60 .. EndOpacity 180
            _ => 240,                // left,  EndOpacity 180 .. EndSmooth 300
        }, SectionR);

    /// <summary>16.5 and 16.4, as one placement pass: where stability and
    /// opacity put their glyph and their value this frame.
    ///
    /// <para>Position depends on the ENABLED state now, so it cannot stay in
    /// BuildWheel where it used to live - Refresh calls this every paint.</para>
    ///
    /// <para>16.4 owns the layout of the disabled case only. WHICH conditions
    /// disable a readout is <see cref="Enabled"/>'s business, and 16.3's
    /// attachment rule belongs there rather than here - see the note on
    /// Enabled.</para></summary>
    private static void LayoutReadouts(Canvas glyph, TextBlock value, Prop p,
                                       bool enabled, int side)
    {
        if (enabled)
        {
            // 16.5: up and outward, the value following its glyph.
            PlaceBox(glyph, side * ColX, ColY, SetBox);
            PlaceValue(value, side * ValueX, ValueY);
            return;
        }
        // 16.4 as 17.14 leaves it: the GLYPH centres in its section. The value
        // is empty, so it is parked on the same point rather than under it - a
        // TextBlock holding "" paints nothing, and leaving it at its enabled
        // position would strand an invisible box out on the rim.
        var c = SectionMid(p);
        PlaceBox(glyph, c.X, c.Y, SetBox);
        PlaceValue(value, c.X, c.Y);
    }

    private static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t),
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    // ===================================================================
    // Slot bindings + persistence
    // ===================================================================

    /// <summary>The eight slot ids. An empty persisted list means "use the spec
    /// defaults", so an existing library.json costs nothing until the user
    /// actually customises the dial. Saved 10-slot settings load as 8 (slots 0..7
    /// kept in order; anything saved in the two removed 9 o'clock slots is dropped
    /// without error, owner ruling 2026-11-25).</summary>
    private string[] ResolveSlots()
    {
        var lib = _h.Library();
        var stored = lib.WheelSlots;
        var outp = stored.Count == 0
            ? DefaultSlots(lib)
            : DialRing.ResolveStoredSlots(stored, stored.Count < Slots ? DefaultSlots(lib) : Array.Empty<string>());
        // A deleted preset empties its slot - it never reflows, because muscle
        // memory is the whole payoff.
        for (int i = 0; i < Slots; i++)
            if (outp[i].StartsWith(KindPen, StringComparison.Ordinal) && PenOf(outp[i]) == null)
                outp[i] = "";
        return outp;
    }

    /// <summary>§1.3's reference order, clockwise from slot 0 (up-and-left):
    /// pen, smudge (pencil), eraser, selection, pen, pen, text, marker. The two
    /// 9 o'clock segments are Undo and Redo (owner ruling 2026-11-25).</summary>
    private string[] DefaultSlots(Library lib)
    {
        var s = new string[Slots];
        s[0] = KindPen + EnsurePen(lib, PenType.Standard, "Ink", "#141413", 3.5f);
        s[1] = KindPen + EnsurePen(lib, PenType.Pencil, "Pencil", "#3A3A38", 4f);
        s[2] = KindTool + "Eraser";
        s[3] = KindTool + "Select";
        s[4] = KindPen + EnsurePen(lib, PenType.Fountain, "Fountain", "#2F6D4F", 5f);
        s[5] = KindPen + EnsurePen(lib, PenType.FeltTip, "Felt-tip", "#D97757", 5f);
        s[6] = KindTool + "Text";
        s[7] = KindPen + EnsurePen(lib, PenType.Marker, "Marker", "#141413", 8f);
        return s;
    }

    private static Guid EnsurePen(Library lib, PenType type, string name, string colour, float size)
    {
        var hit = lib.Pens.FirstOrDefault(p => p.Pen == type);
        if (hit != null) return hit.Id;
        var made = new PenPreset { Name = name, Pen = type, Color = colour, Size = size, Sens = 1f };
        lib.Pens.Add(made);
        return made.Id;
    }

    private void AssignSlot(int i, string id)
    {
        var lib = _h.Library();
        // Materialise whatever is on screen before writing one cell of it, or the
        // migration above would be re-derived from the stale ten-slot list every
        // time and quietly undo the user's edit.
        var now = ResolveSlots();
        lib.WheelSlots.Clear();
        lib.WheelSlots.AddRange(now);
        lib.WheelSlots[i] = id;
        _h.Save();
        Refresh();
        SlotsEdited?.Invoke();
    }

    private PenPreset? PenOf(string id)
    {
        if (!id.StartsWith(KindPen, StringComparison.Ordinal)) return null;
        return Guid.TryParse(id.AsSpan(KindPen.Length), out var g)
            ? _h.Library().Pens.FirstOrDefault(x => x.Id == g) : null;
    }

    private bool IsActive(string id)
    {
        if (id.Length == 0) return false;
        if (PenOf(id) is { } pen) return _h.ToolTag() == "Pen" && _h.ActivePreset() == pen.Id;
        if (id.StartsWith(KindTool, StringComparison.Ordinal)) return _h.ToolTag() == id[KindTool.Length..];
        if (id.StartsWith(KindCmd, StringComparison.Ordinal))
            return Extra(id[KindCmd.Length..])?.IsActive?.Invoke() ?? false;
        return false;
    }

    private bool Available(string id)
    {
        if (id.Length == 0) return false;
        if (id.StartsWith(KindPen, StringComparison.Ordinal)) return PenOf(id) != null;
        if (id.StartsWith(KindTool, StringComparison.Ordinal)) return id[KindTool.Length..] != "Fill";
        if (!id.StartsWith(KindCmd, StringComparison.Ordinal)) return false;
        string cmd = id[KindCmd.Length..];
        return cmd switch
        {
            "Undo" => _surface.UndoManager.CanUndo,
            "Redo" => _surface.UndoManager.CanRedo,
            "MouseMode" => true,
            _ => Extra(cmd) is { } x && (x.IsAvailable?.Invoke() ?? true),
        };
    }

    /// <summary>§1.5: the colour a sector contributes to the disc rim, or null
    /// for a neutral tool - which paints nothing at all.</summary>
    private Color? SlotColour(string id)
    {
        if (PenOf(id) is not { } pen) return null;
        return SafeInk(pen.Color);
    }

    /// <summary>The top-bar element a slot supersedes, or null.</summary>
    private string? TopBarKey(string id)
    {
        if (id.StartsWith(KindPen, StringComparison.Ordinal)) return "ToolPen";
        if (id.StartsWith(KindTool, StringComparison.Ordinal))
            return id[KindTool.Length..] switch
            {
                "Text" => "ToolText",
                "Select" => "ToolSelect",
                "FreeSpace" => "ToolSpace",
                _ => null,
            };
        if (id.StartsWith(KindCmd, StringComparison.Ordinal))
            return id[KindCmd.Length..] switch
            {
                "Undo" => "BtnUndo",
                "Redo" => "BtnRedo",
                "MouseMode" => "MouseModeBtn",
                var c => Extra(c)?.TopBarKey,
            };
        return null;
    }

    // ===================================================================
    // Hit-testing - one atan2 plus a radius test, never a per-Path hit test.
    // Every zone is BOUNDED, which is what killed the phantom hover: the old
    // build's sector test had no ceiling, so a pointer anywhere on the page
    // resolved to a sector by angle alone and lit it up.
    // ===================================================================
    private (Zone Z, int Index) Aim(Point p)
    {
        double dx = (p.X - _centre.X) / _scale, dy = (p.Y - _centre.Y) / _scale;
        double r = Math.Sqrt(dx * dx + dy * dy);
        // Screen y is down, so a bearing is atan2(dx, -dy).
        double b = Norm360(Math.Atan2(dx, -dy) * 180 / Math.PI);

        if (r <= DotR) return (Zone.Dot, -1);
        if (r < DiscR)
        {
            // §76: three equal sections, the ones HoverGeometry draws.
            if (b < EndSize || b >= EndSmooth) return (Zone.Size, -1);
            return (b < EndOpacity ? Zone.Opacity : Zone.Smooth, -1);
        }

        if (r <= RingOut + 2)
        {
            var hit = DialRing.RingHit(b, _onRight);
            return hit.Kind switch
            {
                DialRing.SegmentKind.Undo => (Zone.Undo, -1),
                DialRing.SegmentKind.Redo => (Zone.Redo, -1),
                _ => (Zone.Sector, hit.Slot),
            };
        }
        // Beyond the ring is the RIM, 18.6 DIP deep: plain grip all the way round
        // (owner ruling 2026-11-25: Undo and Redo moved into the ring; outer-rim
        // satellites and pressable rim arcs are gone).
        if (r <= PopOut + 2) return (Zone.Grip, -1);
        return (Zone.None, -1);
    }

    /// <summary>11.22 item 3. Attached once, to the XamlRoot's content, so a
    /// press anywhere in the window is seen whether or not something nearer the
    /// pointer already handled it.</summary>
    private UIElement? _rootHooked;

    private void HookRootPress()
    {
        if (_host.XamlRoot?.Content is not UIElement root) return;
        if (ReferenceEquals(root, _rootHooked)) return;
        _rootHooked = root;
        try { root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnAnyPress), true); }
        catch { _rootHooked = null; }
    }

    private void OnAnyPress(object sender, PointerRoutedEventArgs e)
    {
        if (!_popover.IsOpen) return;
        Point p;
        try { p = e.GetCurrentPoint(_host).Position; }
        catch { return; }

        // Inside the card: its chips, slider and arrows deal with it themselves.
        try
        {
            var b = _popover.Element.TransformToVisual(_host)
                            .TransformBounds(new Rect(0, 0, _popover.Element.ActualWidth, _popover.Element.ActualHeight));
            if (b.Contains(p)) return;
        }
        catch { }

        // The control the card belongs to. This handler runs AFTER the shield's,
        // so without this the press that opens a card would close it again in
        // the same gesture.
        if (_on && PropOf(Aim(p).Z) is not null) return;

        _popover.Close();       // deliberately not Handled
    }

    private void ClearHover()
    {
        if (_hoverSlot < 0 && _hoverZone == Zone.None) return;
        _hoverSlot = -1; _hoverZone = Zone.None;
        Refresh();
    }

    // ===================================================================
    // Pointer state machine - all of it on the shield, none on the host
    // ===================================================================
    private static DialZoneKind ToZoneKind(Zone z) => z switch
    {
        Zone.Dot => DialZoneKind.Dot,
        Zone.Size => DialZoneKind.Size,
        Zone.Opacity => DialZoneKind.Opacity,
        Zone.Smooth => DialZoneKind.Smooth,
        Zone.Sector => DialZoneKind.Sector,
        Zone.Undo => DialZoneKind.Undo,
        Zone.Redo => DialZoneKind.Redo,
        Zone.Grip => DialZoneKind.Grip,
        _ => DialZoneKind.None,
    };

    private static DialPointerKind ToPointerKind(Microsoft.UI.Input.PointerDeviceType t) => t switch
    {
        Microsoft.UI.Input.PointerDeviceType.Touch => DialPointerKind.Touch,
        Microsoft.UI.Input.PointerDeviceType.Mouse => DialPointerKind.Mouse,
        Microsoft.UI.Input.PointerDeviceType.Pen => DialPointerKind.Pen,
        _ => DialPointerKind.Other,
    };

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_on || e.Handled) return;
        AutosavePolicy.NoteInput();
        var pt = e.GetCurrentPoint(_host);
        var (z, idx) = Aim(pt.Position);
        if (z == Zone.None) return;                 // the empty band: never claim it

        // §60: a second finger on the dial is a pinch, not a second gesture.
        bool finger = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch;
        if (finger && TryPinch(e, pt.Position)) return;

        // CAPTURE FIRST, THEN ARM. CapturePointer throws when the pointer already
        // belongs to another element or is no longer in contact; the old order
        // armed on a pointer id it did not own, and every later pointer was then
        // ignored for the rest of the session.
        bool got;
        try { got = _shield.CapturePointer(e.Pointer); }
        catch (ArgumentException) { got = false; }
        if (!got) { _pressed = false; _pointer = null; ClearHover(); return; }

        _pointer = e.Pointer.PointerId;
        _pressed = true;
        _firstTouch = finger;
        if (finger) _pinch.Register(_pointer.Value, pt.Position.X, pt.Position.Y);
        _pressPt = pt.Position;
        _pressMs = Environment.TickCount64;
        _pressZone = z;

        _dragHoldTimer.Stop();
        _dragArmed = false;

        _hoverSlot = z == Zone.Sector ? idx : -1;
        _hoverZone = z;

        // §60.20 (owner ruling 2026-11-25): Undo and Redo are tap-only ring segments;
        // holding or right-clicking them opens nothing and starts no drag.
        if ((z == Zone.Undo || z == Zone.Redo) && pt.Properties.IsRightButtonPressed)
        {
            _pressed = false; _pointer = null; _pressZone = Zone.None;
            try { _shield.ReleasePointerCapture(e.Pointer); } catch { }
            Refresh();
            e.Handled = true;
            return;
        }

        if (z == Zone.Sector && pt.Properties.IsRightButtonPressed)
        {
            _pressed = false; _pointer = null; _pressZone = Zone.None;
            try { _shield.ReleasePointerCapture(e.Pointer); } catch { }
            Refresh();
            PickForSlot(idx);
            e.Handled = true;
            return;
        }
        if (z == Zone.Sector) { _assignSlot = idx; _assign.Stop(); _assign.Start(); }

        // §60.21 (stage 2, owner decisions 2026-11-02): holding the rim or centre
        // with one finger or left mouse button arms a dial drag; the pen never drags.
        var lib = _h.Library();
        bool leftMouse = pt.Properties.IsLeftButtonPressed;
        bool otherMouse = pt.Properties.IsRightButtonPressed || pt.Properties.IsMiddleButtonPressed
                          || pt.Properties.IsXButton1Pressed || pt.Properties.IsXButton2Pressed;
        if (DialDrag.CanArmDrag(lib.DialDragEnabled, ToZoneKind(z),
                                ToPointerKind(e.Pointer.PointerDeviceType), leftMouse, otherMouse))
        {
            _dragArmed = true;
            _dragHoldTimer.Interval = TimeSpan.FromMilliseconds(DialDrag.ClampHoldMs(lib.DialHoldTime));
            _dragHoldTimer.Start();
        }

        var prop = PropOf(z);
        if (prop is { } pr && Enabled(pr) && !pt.Properties.IsRightButtonPressed)
        {
            // A TAP OPENS THE POPOVER AND CHANGES NOTHING; a DRAG scrubs; a HOLD
            // on the centre lifts the dial. When hold-to-drag is armed, defer
            // opening the card until either a tap completes or a scrub moves past
            // TapSlop so holding the centre never flashes a popover before lifting.
            _dragProp = pr;
            _scrubbing = false;
            if (!_dragArmed)
            {
                OpenPopover(pr);
                SyncPreview();
            }
            else Refresh();
        }
        else { Refresh(); }
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_on) return;
        AutosavePolicy.NoteInput();
        uint movedId = e.Pointer.PointerId;
        var at = e.GetCurrentPoint(_host).Position;
        var pinched = _pinch.Move(movedId, at.X, at.Y);
        if (_pinch.Active)
        {
            if (pinched is { } scale) UpdatePinch(scale);
            e.Handled = true;
            return;
        }
        if (_pinch.IsRest(movedId)) return;
        if (_pointer != null && e.Pointer.PointerId != _pointer) return;
        var p = e.GetCurrentPoint(_host).Position;
        if (_pressed && _assignSlot >= 0 && Dist(p, _pressPt) > TapSlop) { _assign.Stop(); _assignSlot = -1; }
        if (_dragArmed && !_dragging && Dist(p, _pressPt) > TapSlop) { _dragHoldTimer.Stop(); _dragArmed = false; }
        if ((_dragArmed || _dragging) && !_h.Library().DialDragEnabled)
        {
            if (_dragging) { CancelActiveDrag(); e.Handled = true; return; }
            _dragHoldTimer.Stop();
            _dragArmed = false;
        }

        // §60.21 (stage 2): once the hold completes, the dial follows the finger or
        // left mouse freely inside the host's safe bounds without inking, changing
        // tools or opening menus.
        if (_dragging)
        {
            if (!_dragMoved && Dist(p, _pressPt) > TapSlop) _dragMoved = true;
            if (_dragMoved)
            {
                var (cx, cy) = DialDrag.ClampCentre(
                    _dragFrom.X + (p.X - _pressPt.X),
                    _dragFrom.Y + (p.Y - _pressPt.Y),
                    _host.ActualWidth, _host.ActualHeight, Half * _scale, _topInset, BottomReserve);
                PlaceAt(new Point(cx, cy));
            }
            e.Handled = true;
            return;
        }

        var (z, idx) = Aim(p);
        if (_dragProp is { } pr)
        {
            if (!_scrubbing && Dist(p, _pressPt) > TapSlop)
            {
                _scrubbing = true;
                OpenPopover(pr);
                SyncPreview();
            }
            // The scrub is a straight horizontal drag now, not an angular one:
            // the three properties live in the inner DISC in §1.4, not on arcs,
            // so there is no arc to sweep. It tracks the popover's own slider
            // 1:1, which is the surface the user is looking at.
            if (_scrubbing) Scrub(pr, p);
            return;
        }

        int slot = z == Zone.Sector ? idx : -1;
        if (slot == _hoverSlot && z == _hoverZone) return;
        if (slot != _hoverSlot) { _assign.Stop(); _assignSlot = -1; }
        _hoverSlot = slot; _hoverZone = z;
        Refresh();
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_on) return;
        AutosavePolicy.NoteInput();
        double pinchScale = _pinch.Scale;
        switch (_pinch.Up(e.Pointer.PointerId))
        {
            case PinchLift.Ended: EndPinch(pinchScale, e); return;
            case PinchLift.RestLifted:
                e.Handled = true;
                try { _shield.ReleasePointerCapture(e.Pointer); } catch { }
                return;
        }
        _dragHoldTimer.Stop(); _dragArmed = false;
        _assign.Stop(); _assignSlot = -1;
        if (_pointer != null && e.Pointer.PointerId != _pointer) return;
        var p = e.GetCurrentPoint(_host).Position;
        bool wasPressed = _pressed;

        // 17.17: TAKE THE GESTURE OFF THE FIELDS BEFORE GIVING UP THE CAPTURE.
        bool wasDragging = _dragging;
        bool wasDragMoved = _dragMoved;
        var wasProp = _dragProp;
        bool wasScrubbing = _scrubbing;
        Zone wasZone = _pressZone;
        _dragging = false;
        _dragMoved = false;
        _dragProp = null;
        _scrubbing = false;
        _pressed = false;
        _pointer = null;
        _pressZone = Zone.None;
        try { _shield.ReleasePointerCapture(e.Pointer); } catch { }
        e.Handled = true;

        if (wasDragging)
        {
            if (!_h.Library().DialDragEnabled) { Place(); Refresh(); return; }
            if (wasDragMoved || Dist(p, _pressPt) > TapSlop)
            {
                var dropPt = new Point(_dragFrom.X + (p.X - _pressPt.X), _dragFrom.Y + (p.Y - _pressPt.Y));
                SetDialPosition(dropPt);
            }
            else Refresh();
            return;
        }

        if (wasProp is { } wpr)
        {
            // A scrub's popover closes when the finger lifts; a TAP's stays up
            // (or opens now if it was deferred while hold-to-drag was armed).
            if (wasScrubbing) _popover.Close();
            else if (Dist(p, _pressPt) <= TapSlop) { OpenPopover(wpr); SyncPreview(); }
            Refresh();
            return;
        }
        if (!wasPressed) return;

        var (z, idx) = Aim(p);
        bool tap = Environment.TickCount64 - _pressMs < TapMs && Dist(p, _pressPt) <= TapSlop;
        // 16.3: white AND UNUSABLE. A dot that still opened the picker would be
        // the "live-looking colour control that silently does nothing" the
        // section calls worse than one that says so.
        if (z == Zone.Dot && ColourInert) return;
        if (z == Zone.Dot && tap && wasZone == Zone.Dot) { ShowColourPicker(); return; }
        if (z == Zone.Undo && tap) { _surface.Undo(); Refresh(); return; }
        if (z == Zone.Redo && tap) { _surface.Redo(); Refresh(); return; }
        if (z == Zone.Sector && wasZone == Zone.Sector) { Commit(idx); return; }
        Refresh();
    }

    private void OnLost(object sender, PointerRoutedEventArgs e)
    {
        double lostScale = _pinch.Scale;
        switch (_pinch.Up(e.Pointer.PointerId))
        {
            case PinchLift.Ended: EndPinch(lostScale, null); return;
            case PinchLift.RestLifted: return;
        }
        _dragHoldTimer.Stop(); _dragArmed = false;
        _assign.Stop(); _assignSlot = -1;
        if (_pointer != null && e.Pointer.PointerId != _pointer) return;
        StopLiftPulse();
        _pressed = false;
        _pointer = null;
        _pressZone = Zone.None;
        // A LOST grip is a CANCELLED move, not a landing: the dial goes back to
        // the dock or free spot it started from and nothing is written.
        if (_dragging) { _dragging = false; _dragMoved = false; Place(); }
        if (_dragProp != null) { _dragProp = null; _scrubbing = false; SyncPreview(); }
        ClearHover();
    }

    private static double Dist(Point a, Point b) { double dx = a.X - b.X, dy = a.Y - b.Y; return Math.Sqrt(dx * dx + dy * dy); }

    // ===================================================================
    // Commit - every write goes through the host, so the pen bar sees it too
    // ===================================================================
    private void Commit(int slot)
    {
        if (slot < 0 || slot >= Slots) return;
        string id = ResolveSlots()[slot];
        // 11.2 item 11: tapping an empty cell offers the tool list.
        // 11.2 item 11 + 11.22 item 4: the + cell offers the Brushes library
        // aimed at itself, and falls back to the flyout when there is none.
        if (id.Length == 0) { ClearHover(); PickForSlot(slot); return; }
        if (!Available(id)) { Refresh(); return; }
        // A value card belongs to the tool that was live when it opened, so
        // changing tool closes it rather than silently re-pointing it.
        _popover.Close();
        ClearHover();
        if (PenOf(id) is { } pen) { _h.ApplyPreset(pen); return; }
        if (id.StartsWith(KindTool, StringComparison.Ordinal)) { _h.SelectTool(id[KindTool.Length..]); return; }
        if (!id.StartsWith(KindCmd, StringComparison.Ordinal)) return;
        switch (id[KindCmd.Length..])
        {
            case "Undo": _surface.Undo(); break;
            case "Redo": _surface.Redo(); break;
            case "MouseMode": ShowMouseModes(slot); break;
            case var c when Extra(c) is { } x:
                if (x.Flyout != null) { try { if (x.Flyout() is { } xf) ShowOnDial(xf, slot); } catch { } }
                else x.Run?.Invoke();
                break;
        }
        Refresh();
    }

    // ---- the three properties -------------------------------------------
    private static Prop? PropOf(Zone z) => z switch
    {
        Zone.Size => Prop.Size,
        Zone.Opacity => Prop.Opacity,
        Zone.Smooth => Prop.Smooth,
        _ => null,
    };

    /// <summary>Whether a readout has anything to report. THE dial's disabled
    /// flag - there is not a second one, and there must not become one.
    ///
    /// <para>CONCEPTS-REF 16.3, and the sentence it is easy to get wrong: the
    /// rule is NOT "something is selected, so grey the dial". It is <b>a subject
    /// that LACKS a property greys that property's control</b>. An attachment
    /// has no pen size and no stabiliser, so those two grey while opacity stays
    /// live; a STROKE has all three (16.9), so nothing greys and the readouts
    /// show that stroke's own values. Ask the subject what it HAS, never whether
    /// it exists - the two questions agree on an attachment and diverge the
    /// moment a stroke is selected.</para>
    ///
    /// <para>With nothing selected this falls through to the older question -
    /// what does the active TOOL have - which is the same rule applied to a
    /// different subject. A non-pen tool has no opacity and no stabiliser, so
    /// text disables all three and the eraser disables two.</para>
    ///
    /// <para>16.4's centred layout hangs off this one predicate, as do the muted
    /// brush and the BLANK readout 17.14 replaced the dash with: Refresh reads it
    /// once into <c>enabled[]</c> and every consequence follows from that array.
    /// A parallel notion of "disabled" would give the dial two disagreeing
    /// answers, and 16.4's layout would follow only one of them.</para></summary>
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
        bool eraser = _h.ToolTag() == "Eraser";
        return p switch
        {
            Prop.Size => ap != null || eraser,   // size applies to pens and the eraser
            _ => ap != null,                     // opacity and smoothness are pen-only
        };
    }

    /// <summary>The subject's own value for a property, normalised to 0..1 on the
    /// same scales <see cref="Value"/> uses, or null when there is no subject or
    /// the selection disagrees with itself.</summary>
    private double? SubjectValue(Prop p)
    {
        var sel = SelectionState.Current;
        if (!sel.Any) return null;
        return p switch
        {
            Prop.Size => sel.Size is { } v ? Norm01(v, 1, 24) : null,
            Prop.Opacity => sel.Opacity is { } v ? Math.Clamp(v, 0, 1) : null,
            _ => sel.Stability is { } v ? Math.Clamp(v, 0, 1) : (double?)null,
        };
    }

    private double Value(Prop p)
    {
        // 16.9: a scrub that starts on a selection starts from the SELECTION's
        // value, or the first nudge would jump it to the active pen's.
        if (SubjectValue(p) is { } sv) return sv;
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

    /// <summary>A horizontal scrub across the popover's own width. One setter
    /// behind the scrub, the popover's slider and its chips, so the three can
    /// never disagree.</summary>
    private void Scrub(Prop p, Point at)
    {
        double reach = ValuePopover.W - 40;
        double t = Value(p) + (at.X - _pressPt.X) / reach;
        _pressPt = at;
        ApplySetting(p, Math.Clamp(t, 0, 1));
    }

    private void ApplySetting(Prop p, double t)
    {
        if (!Enabled(p)) return;
        // 16.9: "the controls stay usable and EDITING THEM EDITS THE SELECTION."
        // A subject that offers a setter takes the write; the active pen is left
        // alone, because the user is adjusting the stroke in front of them, not
        // choosing what the next one will look like.
        if (SelectionState.Current is { Any: true } sel)
        {
            switch (p)
            {
                case Prop.Size when sel.SetSize != null:
                    sel.SetSize((float)Math.Round(1 + t * 23, 1));
                    Refresh();
                    return;
                case Prop.Opacity when sel.SetOpacity != null:
                    sel.SetOpacity((float)Math.Round(Math.Max(0.05, t), 2));
                    Refresh();
                    return;
                case Prop.Smooth when sel.SetStability != null:
                    sel.SetStability((float)Math.Round(t, 2));
                    Refresh();
                    return;
            }
            // A subject with no setter for this property still blocks the write:
            // the control is live because the subject HAS the property, and
            // silently redirecting the edit to the active pen would move a
            // number the user is not looking at.
            if (sel.Kind != SubjectKind.None) return;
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

    /// <summary>§1.7. Both surfaces open the same control, so the dial and the
    /// pen bar cannot drift.</summary>
    private void OpenPopover(Prop p)
    {
        _popover.Open(SpecFor(p), p.ToString(), _centre, _host.ActualWidth, _host.ActualHeight);
        PlacePopover();
        PlaceHover();
    }

    /// <summary>The popover's contract for one property. Shared with the pen bar
    /// through <see cref="PenBar"/>, which builds the identical thing from the
    /// same numbers.</summary>
    private ValuePopover.Spec SpecFor(Prop p)
    {
        bool eraser = _h.ToolTag() == "Eraser";
        return p switch
        {
            Prop.Size => new ValuePopover.Spec
            {
                Name = Loc.T("Wheel.Set.Size"),
                Glyph = Icons.Size,
                Get = () => Value(Prop.Size),
                Set = t => ApplySetting(Prop.Size, t),
                // Size is not a percentage, so its chips carry real sizes - the
                // reference's own 0/50/70/100 set is meaningless for a nib.
                Format = t => eraser ? $"{t * 80:0} px" : $"{1 + t * 23:0.#} px",
                Presets = eraser
                    ? new[] { 0.10, 0.25, 0.50, 1.00 }
                    : new[] { Norm01(1, 1, 24), Norm01(3, 1, 24), Norm01(8, 1, 24), Norm01(16, 1, 24) },
                Step = 1.0 / 46,
            },
            Prop.Opacity => Percent(Loc.T("Wheel.Set.Opacity"), Prop.Opacity),
            _ => Percent(Loc.T("Wheel.Set.Smoothness"), Prop.Smooth),
        };

        ValuePopover.Spec Percent(string name, Prop pr) => new()
        {
            Name = name,
            Glyph = pr == Prop.Opacity ? Icons.Opacity : Icons.Smoothness,
            GlyphStroked = pr == Prop.Smooth,
            Get = () => Value(pr),
            Set = t => ApplySetting(pr, t),
            Format = t => $"{t * 100:0}%",
            Presets = new[] { 0.0, 0.5, 0.7, 1.0 },   // §1.7's own chip set
            Step = 0.05,
        };
    }

    /// <summary>§1.3's size label. The reference's own numbers (`1280`, `13K`)
    /// are Concepts' brush units; Quill's pen size is in DIP, so the label is the
    /// size itself - the typography, the rotation and the placement are what the
    /// spec is actually describing.</summary>
    internal static string SizeLabel(double size) =>
        size >= 1000 ? $"{size / 1000:0.#}K" : size.ToString("0.#");

    // ===================================================================
    // The live scrub preview - a REAL circle through the REAL stroke
    // renderer, never a UI ellipse.
    // ===================================================================
    /// <summary>10.2 item 9: "the pen preview must show whenever the size /
    /// opacity / smoothness popover is OPEN", not only while a value is being
    /// dragged. One predicate, called from every path that can change either
    /// condition - including the popover's own Closed event, since the card can
    /// be dismissed without the dial being told.</summary>
    private void SyncPreview()
    {
        bool on = _popover.IsOpen || (_dragProp != null && !_dragArmed);
        _preview.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) _preview.Invalidate();
    }

    /// <summary>The preview box's side at the live scale (DialReach.PreviewBox):
    /// 596 DIP at 100%, 417 at 70%, 954 at 160%.</summary>
    private double PreviewSide => DialReach.PreviewBox(PreviewBox, _scale);

    private void DrawPreview(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        double side = PreviewSide;
        var centre = new Vector2((float)side / 2, (float)side / 2);

        if (_h.ToolTag() == "Eraser")
        {
            double er = _h.Library().EraserSize > 0 ? _h.Library().EraserSize / 2 : _surface.PenSize * 1.5;
            float rr = (float)Math.Clamp(er, 8, side / 2 - 12);
            var ring = new PenStroke { Pen = PenType.Monoline, Color = ColorUtil.ToHex(DialRing.Ring(PageGround).HoopInk), Size = 1.6f, Sens = 1f };
            for (int i = 0; i <= 180; i++)
            {
                double th = i / 180.0 * Math.PI * 2;
                ring.Points.Add(new StrokePoint(centre.X + (float)(rr * Math.Cos(th)),
                                                centre.Y + (float)(rr * Math.Sin(th)), 0.5f));
            }
            _surface.RenderStrokeTo(ds, sender, ring);
            return;
        }

        // 11.1 item 2. Build the stroke first, ask the renderer how wide it
        // will really be, and only then choose the radius - the reverse of the
        // old order, which fixed the radius at a floor of PopOut + 22 and let
        // the pen's width decide whether any hole survived.
        //
        // The ring is laid out from the OUTSIDE in. Its outer edge sits just
        // inside the control, so nothing is ever clipped into a square; its
        // inner edge is then whatever is left, and if that is less than a
        // readable hole the whole stroke is drawn TO SCALE instead. Drawing to
        // scale is honest for a preview - it still mimics the pen's style,
        // its taper and its nib contrast - and it is the only option that
        // survives a pen size the rest of the app never expected.
        const float Edge = 8f;                    // breathing room in the box
        const float MinHole = 26f;                // the "hollow" in hollow circle
        float outer = (float)side / 2 - Edge;   // 290 at 100%
        var stroke = _surface.PreviewCircle(centre, outer * 0.5f);
        float w = Math.Max(0.5f, _surface.MaxStrokeWidth(stroke));
        // The widest ring that leaves MinHole of clear middle.
        float maxW = outer - MinHole / 2f;
        if (w > maxW)
        {
            // Too fat to draw life-size. Scale the stroke down rather than
            // clipping it - the clip IS the square the user reported.
            float k = maxW / w;
            stroke.Size *= k;
            w = maxW;
        }
        float radius = Math.Max(MinHole / 2f + w / 2f, outer - w / 2f);
        // Re-lay the points at the radius the width just decided.
        var hoop = _surface.PreviewCircle(centre, radius);
        hoop.Size = stroke.Size;
        _surface.RenderStrokeTo(ds, sender, hoop);

        if (GeometryProbe.On)
            GeometryProbe.Write("PREVIEW",
                $"tool={_h.ToolTag()} penSize={_surface.PenSize:F2} drawnSize={hoop.Size:F2} " +
                $"maxWidth={w:F2} radius={radius:F2} hole={radius - w / 2:F2} box={side / 2:F0}");
    }

    // ===================================================================
    // Tool-specific options strip
    // ===================================================================
    private void BuildToolOptions(Color ink, Color edge, Color plate)
    {
        string tool = _h.ToolTag();
        if (tool is not ("Select" or "Eraser")) { _bottom.Visibility = Visibility.Collapsed; return; }

        _bottom.Visibility = Visibility.Visible;
        _bottom.Background = new SolidColorBrush(plate);
        _bottom.BorderBrush = new SolidColorBrush(edge);
        _bottomRow.Children.Clear();

        void Toggle(string label, bool on, bool enabled, Action click)
        {
            var fg = !enabled ? PageTheme.WithAlpha(ink, 0x66)
                   : on ? plate
                   : ink;
            var b = new Button
            {
                Content = new TextBlock { Text = label, FontSize = 12, Foreground = new SolidColorBrush(fg) },
                Background = new SolidColorBrush(on ? ink : Colors.Transparent),
                BorderBrush = new SolidColorBrush(edge),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 4, 10, 4),
                IsEnabled = enabled,
            };
            b.Click += (_, _) => click();
            _bottomRow.Children.Add(b);
        }

        if (tool == "Select")
        {
            Toggle(Loc.T(_surface.LassoSquare ? "Wheel.Sel.Square" : "Wheel.Sel.Freeform"), _surface.LassoSquare, true,
                   () => { _surface.LassoSquare = !_surface.LassoSquare; Refresh(); });
            Toggle(Loc.T(_surface.SelectPartial ? "Wheel.Sel.Partial" : "Wheel.Sel.Complete"), !_surface.SelectPartial, true,
                   () => { _surface.SelectPartial = !_surface.SelectPartial; Refresh(); });
            Toggle(Loc.T("Wheel.Sel.Layer"), false, false, () => { });
            return;
        }

        void Style(EraserStyle s, string key) =>
            Toggle(Loc.T(key), _surface.EraserMode == EraserMode.Point && _surface.EraserStyle == s, true,
                   () => { _surface.EraserMode = EraserMode.Point; _surface.EraserStyle = s; _h.SyncPenStrip?.Invoke(); Refresh(); });
        Style(EraserStyle.Nudge, "Wheel.Erase.Nudge");
        Style(EraserStyle.Slice, "Wheel.Erase.Slice");
        Style(EraserStyle.HardMask, "Wheel.Erase.Hard");
        Style(EraserStyle.SoftMask, "Wheel.Erase.Soft");
        Toggle(Loc.T("Wheel.Erase.Object"), _surface.EraserMode == EraserMode.Object, true,
               () => { _surface.EraserMode = EraserMode.Object; _h.SyncPenStrip?.Invoke(); Refresh(); });
    }

    // ---- flyouts -------------------------------------------------------

    /// <summary>§1.8: the COPIC wheel opens CENTRED ON THE DIAL'S CENTRE. It
    /// falls back to the first pen in the library when nothing is active, which
    /// is most of the time right after launch - the disc used to look dead.</summary>
    private void ShowColourPicker()
    {
        // The popover is about the pen's NUMBERS; the wheel is about its colour.
        // Leaving the card up underneath the ring just buried it.
        _popover.Close();
        if (ColourInert) return;                    // 16.3, belt and braces
        // 16.9: with a recolourable subject in hand the wheel recolours THE
        // SELECTION. The pen keeps its own colour - the user is changing the
        // stroke in front of them, not the next one they will draw.
        var subject = SelectionState.Current;
        var ap = ActivePen() ?? _h.Library().Pens.FirstOrDefault();
        if (subject is { Any: true, CanRecolour: true, SetInk: not null })
        {
            var from = subject.Ink ?? (ap != null ? ColorUtil.Parse(ap.Color) : DialRing.Ring(PageGround).Ink);
            void ApplyToSelection(Color c) => subject.SetInk!(c);
            if (ColourPickerHook != null)
            {
                ColourPickerHook(DotRootPoint(), from, ApplyToSelection, Refresh, DialReach.Rim(PopOut, _scale));
                return;
            }
        }
        // 25.5: TEXT TOOL, NOTHING SELECTED. The wheel is then about the words
        // the user is about to type rather than about a pen they are not drawing
        // with, and a box already open under the caret takes the colour too. This
        // is the other half of what was asked for: the colour SELECTED text
        // takes, and the colour NEW text is created in.
        if (_h.ToolTag() == "Text")
        {
            void ApplyToText(Color c) { _surface.SetTextColour(c); Refresh(); }
            if (ColourPickerHook != null)
            {
                ColourPickerHook(DotRootPoint(), _surface.TextColourNow, ApplyToText,
                                 Refresh, DialReach.Rim(PopOut, _scale));
                return;
            }
        }
        if (ap == null) return;
        var start = ColorUtil.Parse(ap.Color);
        void Apply(Color c)
        {
            ap.Color = ColorUtil.ToHex(c);
            _h.ApplyPreset(ap);
            _h.Save();
        }
        if (ColourPickerHook != null)
        {
            // 9.3, which supersedes 1.8 and the judgement call made when the dial
            // was rebuilt. Relocating the dial to the middle of the viewport did
            // put the whole ring on screen, but the user asked for the opposite -
            // "centred in the middle of the radial dial / centred where the
            // colour circle is" - so the dial stays exactly where it is, and the
            // overhang is handled by the wheel shrinking and by the panels giving
            // way. The dot IS the dial's centre (1.4 row 2, x = 0), so the mount
            // point and the clearance come from the same place.
            ColourPickerHook(DotRootPoint(), start, Apply, Refresh, DialReach.Rim(PopOut, _scale));
            return;
        }

        var picker = new ColorPicker { Color = start, IsAlphaEnabled = false, IsMoreButtonVisible = true,
                                       IsColorSliderVisible = true, IsHexInputVisible = true, Width = 288 };
        picker.ColorChanged += (_, e) => Apply(e.NewColor);
        new Flyout { Content = picker }.ShowAt(_shield, ShieldAt());
    }

    /// <summary>The dial's own centre in XamlRoot coordinates - §1.8's mount
    /// point for the COPIC wheel, not a hint.
    ///
    /// <para>Derived from <c>_centre</c> and the HOST's transform rather than
    /// from the shield's. The shield's own transform is only correct after a
    /// layout pass, and this is called immediately after
    /// <see cref="FocusCentre"/> has moved the dial - at which point the new
    /// margin is set but not yet arranged, so asking the shield would mount the
    /// colour wheel on the dial's OLD position.</para></summary>
    public Point DotRootPoint()
    {
        try
        {
            var t = _host.TransformToVisual((UIElement?)_host.XamlRoot?.Content ?? _host);
            var p = t.TransformPoint(_centre);
            // A7 (screen run, d321298): the colour wheel's ring stood 5.5 to 6.1 DIP off the dot at
            // 70% and 110% (and within 0.3 at 100% and 160%). The anchor is the dot AS IT IS DRAWN:
            // when the dot's own element is laid out, its centre through the same root transform is
            // what the user sees and what the ring must be centred on, so DialReach.DotAnchor takes
            // it over the maths wherever the two disagree by more than a hair - but only while they
            // are within a layout pass of each other (a stale arrangement mid-move is not the dot).
            // Where they agree, as at 100%, nothing changes.
            try
            {
                if (_dot.IsLoaded && _dot.ActualWidth > 0)
                {
                    var q = _dot.TransformToVisual((UIElement?)_host.XamlRoot?.Content ?? _host)
                                .TransformPoint(new Point(_dot.ActualWidth / 2, _dot.ActualHeight / 2));
                    var (ax, ay) = DialReach.DotAnchor(p.X, p.Y, q.X, q.Y);
                    p = new Point(ax, ay);
                }
            }
            catch { }
            // 10.2 item 8. The dot's own element, not the maths, so a future
            // change to _centre or to the disc layout that moved the dot
            // without moving this point would show up as a mismatch here
            // rather than as a fourth report from the user.
            if (GeometryProbe.On)
            {
                GeometryProbe.Point("DIAL-DOT", p, $"centre={_centre.X:F2},{_centre.Y:F2} scale={_scale:F2} clearance={DialReach.Rim(PopOut, _scale):F2}");
                try
                {
                    var dt = _dot.TransformToVisual((UIElement?)_host.XamlRoot?.Content ?? _host);
                    GeometryProbe.Point("DIAL-DOT-ELEMENT",
                        dt.TransformPoint(new Point(_dot.Width / 2, _dot.Height / 2)),
                        $"r={_dot.Width / 2:F2}");
                }
                catch { }
            }
            return p;
        }
        catch { return _centre; }
    }

    /// <summary>The dial's bounds in host coordinates, for the shared panel
    /// overlap system - it asks rather than the dial hard-coding a dodge. The
    /// rim's radius, since that is the furthest the dial ever reaches.</summary>
    public Rect Bounds
    {
        get
        {
            if (!_on) return new Rect(0, 0, 0, 0);
            double rim = DialReach.Rim(PopOut, _scale);
            return new Rect(_centre.X - rim, _centre.Y - rim, rim * 2, rim * 2);
        }
    }

    /// <summary>Where a flyout aimed at the dial's middle opens: the SHIELD's
    /// centre, which is <c>PopOut x _scale</c> from its corner - not <c>PopOut</c>,
    /// which is its centre only at 100% (DialReach). At 160% the unscaled anchor
    /// was about 70 DIP up and to the left of the dial; at 70%, 35 DIP down and
    /// to the right.</summary>
    private FlyoutShowOptions ShieldAt()
    {
        var (x, y) = DialReach.ShieldCentre(PopOut, _scale);
        return new() { Position = new Point(x, y), Placement = FlyoutPlacementMode.Bottom };
    }

    private void ShowMouseModes(int slot)
    {
        var menu = new MenuFlyout();
        foreach (var mode in new[] { "Auto", "Grab", "Select", "Move" })
        {
            var m = mode;
            var item = new MenuFlyoutItem { Text = Loc.T("Wheel.Mouse." + m) };
            item.Click += (_, _) => _h.SetMouseMode(m);
            menu.Items.Add(item);
        }
        ShowOnDial(menu, slot);
    }

    /// <summary>Opens a flyout on the dial. A <see cref="Flyout"/> centres itself on
    /// the point (Placement Bottom) and always did; a <see cref="MenuFlyout"/> does
    /// not - <c>ShowAt(element, FlyoutShowOptions.Position)</c> is a context-menu
    /// anchor, its top-left corner lands ON the point and Placement is ignored, so
    /// the Mouse-mode and Shape menus hung 81 and 86 DIP to the right of the dot at
    /// every size (A7). The menu is therefore measured once it is open and moved
    /// sideways to be centred (<see cref="DialReach.MenuShift"/>), exactly as the
    /// assignment list already is; its top edge stays on the dial's centre. The
    /// move is undone when the menu closes, because the Shape menu's presenter is
    /// the same one the top bar's button opens.</summary>
    private void ShowOnDial(FlyoutBase fly, int slot)
    {
        if (ShowBeside(fly, slot)) return;
        if (fly is MenuFlyout menu)
        {
            void Opened(object? s, object e)
            {
                menu.Opened -= Opened;
                CentreMenu(menu);
            }
            menu.Opened += Opened;
            menu.ShowAt(_shield, ShieldAt());
            return;
        }
        fly.ShowAt(_shield, ShieldAt());
    }

    /// <summary>76.6: with the bar up there is no dial to open on, so a menu opens beside the
    /// slot's cell.</summary>
    private bool ShowBeside(FlyoutBase fly, int slot)
    {
        if (_on || SlotStand?.Invoke(slot) is not { } cell) return false;
        fly.ShowAt(cell, new FlyoutShowOptions { Placement = FlyoutPlacementMode.RightEdgeAlignedTop });
        return true;
    }

    private void CentreMenu(MenuFlyout menu)
    {
        _host.DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                DependencyObject? n = menu.Items.Count > 0 ? menu.Items[0] : null;
                while (n != null && n is not MenuFlyoutPresenter) n = VisualTreeHelper.GetParent(n);
                if (n is not MenuFlyoutPresenter p || p.ActualWidth <= 0) return;
                var root = (UIElement?)_host.XamlRoot?.Content ?? _host;
                double left = p.TransformToVisual(root).TransformPoint(new Point(0, 0)).X;
                double dx = DialReach.MenuShift(left, p.ActualWidth, DotRootPoint().X,
                                                (root as FrameworkElement)?.ActualWidth ?? double.PositiveInfinity);
                if (Math.Abs(dx) < 0.5) return;
                double was = (p.RenderTransform as TranslateTransform)?.X ?? 0;
                p.RenderTransform = new TranslateTransform { X = was + dx };
                void Closed(object? s, object e) { menu.Closed -= Closed; try { p.RenderTransform = null; } catch { } }
                menu.Closed += Closed;
            }
            catch { }
        });
    }

    /// <summary>11.22 item 4's entry: the Brushes library, aimed at this slot.
    /// Falls through to the flyout when the host has no library to offer, so a
    /// sector is never left with no way to be assigned.</summary>
    private void PickForSlot(int slot)
    {
        if (slot < 0 || slot >= Slots) return;
        bool taken = false;
        try { taken = BrushPickerHook?.Invoke(slot) == true; } catch { taken = false; }
        if (!taken) ShowAssign(slot);
    }

    /// <summary>The full assignment flyout, for the Brushes library's "More..."
    /// - pens by name, tools, commands and Empty. This is the guarantee that
    /// pointing right-click at the library costs the + cells nothing.</summary>
    public void ShowSlotMenu(int slot) { if (slot >= 0 && slot < Slots) ShowAssign(slot); }

    /// <summary>What a slot holds, when it holds a pen. The library previews the
    /// SLOT rather than the live tool while it is aimed at one.</summary>
    public PenPreset? SlotPen(int slot) =>
        slot >= 0 && slot < Slots ? PenOf(ResolveSlots()[slot]) : null;

    // ---- the pen bar shows these same eight slots (76.6) -----------------------
    /// <summary>What is in the slots now.</summary>
    public string[] SlotIds() => ResolveSlots();
    public bool SlotActive(string id) => IsActive(id);
    public bool SlotLive(string id) => Available(id);
    /// <summary>A slot's name, for its tooltip.</summary>
    public string SlotName(string id) =>
        id.Length == 0 ? Loc.T("Wheel.Assign.Empty")
        : PenOf(id) is { } pen ? pen.Name
        : id.StartsWith(KindTool, StringComparison.Ordinal) ? Loc.T("Wheel.Tool." + id[KindTool.Length..])
        : CmdLabel(id[KindCmd.Length..]);
    /// <summary>Use a slot from the bar, exactly as a tap on the dial does.</summary>
    public void UseSlot(int slot) => Commit(slot);
    /// <summary>Choose what is in a slot from the bar.</summary>
    public void ChooseSlot(int slot) => PickForSlot(slot);
    /// <summary>Raised when what is in a slot changed.</summary>
    public event Action? SlotsEdited;
    /// <summary>While the bar is up a slot's menus open beside its cell there.</summary>
    public Func<int, FrameworkElement?>? SlotStand { get; set; }

    /// <summary>Put a pen in a slot (11.24 item 1's targeted assignment).</summary>
    public void SetSlotPen(int slot, PenPreset pen)
    {
        if (slot >= 0 && slot < Slots) AssignSlot(slot, KindPen + pen.Id);
    }

    /// <summary>Put a tool in a slot.</summary>
    public void SetSlotTool(int slot, string tag)
    {
        if (slot >= 0 && slot < Slots) AssignSlot(slot, KindTool + tag);
    }

    /// <summary>Empty a slot.</summary>
    public void ClearSlot(int slot) { if (slot >= 0 && slot < Slots) AssignSlot(slot, ""); }

    /// <summary>The slot-assignment flyout: press-hold a sector, or "More..." in
    /// the Brushes library. This is how the user chooses which tools occupy the
    /// dial, and it is the only surface that can put a COMMAND in one.</summary>
    private void ShowAssign(int slot)
    {
        _assignSlot = -1;
        var lib = _h.Library();
        var panel = new StackPanel { Spacing = 2, Width = 244 };
        var fly = new Flyout { Content = new ScrollViewer { MaxHeight = 440, Content = panel } };

        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Wheel.Assign.Header", slot + 1), FontSize = 12, Opacity = 0.7,
            Margin = new Thickness(4, 2, 4, 6), TextWrapping = TextWrapping.Wrap
        });

        void Row(string id, FrameworkElement? art, string label)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (art != null) line.Children.Add(art);
            line.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
            var b = new Button
            {
                Content = line, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 3, 6, 3)
            };
            b.Click += (_, _) => { fly.Hide(); AssignSlot(slot, id); };
            panel.Children.Add(b);
        }

        foreach (var preset in lib.Pens) Row(KindPen + preset.Id, PenChip(preset, 22), preset.Name);
        foreach (var t in ToolKinds) Row(KindTool + t, Icons.Mark(Icons.Tool(t), PageTheme.OnSurface, 20), Loc.T("Wheel.Tool." + t));
        foreach (var c in CmdIds()) Row(KindCmd + c, CmdArt(c, PageTheme.OnSurface, 20), CmdLabel(c));
        Row("", null, Loc.T("Wheel.Assign.Empty"));

        // The sector's mark in the wheel's UNSCALED canvas, turned into the
        // shield's coordinates at the live scale (DialReach.ShieldPoint): the
        // flyout opens on the sector the user pressed at 70% and 160% alike.
        if (ShowBeside(fly, slot)) return;
        var at = Pt(SlotMid(slot), MarkR);
        var (ax, ay) = DialReach.ShieldPoint(PopOut, Half, _scale, at.X, at.Y);
        fly.ShowAt(_shield, new FlyoutShowOptions
        {
            Position = new Point(ax, ay),
            Placement = FlyoutPlacementMode.Bottom
        });
    }

    // ===================================================================
    // State reads
    // ===================================================================
    private PenPreset? ActivePen()
    {
        var id = _h.ActivePreset();
        return id == null ? null : _h.Library().Pens.FirstOrDefault(x => x.Id == id);
    }

    /// <summary>The preset the ACTIVE TOOL is actually using, or null when the
    /// active tool is not a pen - so the three properties grey out rather than
    /// reporting a pen nobody is drawing with.</summary>
    private PenPreset? ToolPen() => _h.ToolTag() == "Pen" ? ActivePen() : null;

    /// <summary>The centre dot shows the live ink colour; a tool with no colour
    /// of its own shows <see cref="DialRing.RingLook.ToolDot"/> - the step of the PAGE'S
    /// ink its slice lights in, 15 L* off the face (it was the app theme's
    /// SurfaceAlt: a dark-grey disc in a white dial under the dark theme) - not
    /// white, which is a page colour on a blue page and the dot would vanish.</summary>
    private Color ActiveColour() =>
        _h.ToolTag() == "Pen" && ActivePen() is { } p ? ColorUtil.Parse(p.Color)
        // 25.5: the Text tool HAS a colour of its own now - the one the next box
        // will be created in - so the dot reports it rather than falling through
        // to the "this tool has no colour" fill.
        : _h.ToolTag() == "Text" ? _surface.TextColourNow
        : DialRing.Ring(PageGround).ToolDot;

    /// <summary>16.3 / 16.9: whether the colour circle is white and inert. True
    /// exactly when there is a subject and that subject cannot be recoloured -
    /// never merely because something is selected.</summary>
    private static bool ColourInert => SelectionState.Current is { Any: true, CanRecolour: false };

    /// <summary>The selection's own ink, when it has one. Null falls through to
    /// the active pen's colour, which is what the dot has always shown.</summary>
    private static Color? SelectionColour() =>
        SelectionState.Current is { Any: true, CanRecolour: true } s ? s.Ink : null;

    // ===================================================================
    // Art - every mark comes from Helpers/Icons, the same source the top bar
    // binds to, so the two surfaces can never drift again.
    // ===================================================================

    /// <summary>The live page's ground - the paper the user is drawing on.
    ///
    /// <para>Deliberately not <see cref="PageTheme.Ground"/>: that is the SHELL's
    /// ground, which under the default <c>ThemeSource = "Manual"</c> is one fixed
    /// colour that knows nothing about the paper. The dial is the PAGE's colour on
    /// every paper (§60.18) and the theme colours the top bar only. The judgment made
    /// on it lives in <see cref="PagePlate.BaseIsDark"/> and is gamma-correct.
    /// <c>MainWindow.PushGround</c> refreshes the dial so a paper change repaints it
    /// even when the shell's own ground did not move.</para></summary>
    /// <summary>The page the library starts with (#FAF9F5), for the instant no page can be read: the dial
    /// stays page-coloured, never shell-coloured.</summary>
    private static readonly Color DefaultPageGround = Color.FromArgb(255, 0xFA, 0xF9, 0xF5);

    private Color PageGround
    {
        get
        {
            try { return PagePlate.Ground(_surface.Page); }
            catch { return DefaultPageGround; }
        }
    }

    private static Color SafeInk(string hex)
    {
        try { var c = ColorUtil.Parse(hex); c.A = 255; return c; }
        catch { return Colors.Gray; }
    }

    /// <summary>§1.3's mark for a slot. A pen is its PREVIEW (§60.18, D1; 60.19): the mark
    /// that pen makes, drawn by that pen's own brush engine (<see cref="PenPreviewMark"/>) in
    /// <paramref name="fg"/>, the pen's own colour, with no seat under it, and with a faint
    /// <paramref name="edge"/> only when that colour all but matches the page. The
    /// hand-authored silhouette (<see cref="PenStrokeMark"/>, <paramref name="previewScale"/> of the
    /// mark box) is only the fallback for a pen that cannot be rendered offscreen.</summary>
    private FrameworkElement? SlotArt(string id, Color fg, double previewScale, int slot, bool selected, Color edge)
    {
        // 11.2 item 11's unassigned cell.
        if (id.Length == 0)
            return Icons.Mark(Icons.Plus, fg, MarkBox * 0.62, stroked: true, thickness: 2.2);
        // 60.19: the pen's REAL mark, drawn by its own engine; the silhouette stands in only where it cannot be.
        if (PenOf(id) is { } pen) return PenPreviewMark(pen, fg, selected, slot, edge) ?? PenStrokeMark(pen, fg, previewScale);
        if (id.StartsWith(KindTool, StringComparison.Ordinal))
            return Icons.Mark(Icons.Tool(id[KindTool.Length..]), fg, MarkBox);
        if (id.StartsWith(KindCmd, StringComparison.Ordinal)) return CmdArt(id[KindCmd.Length..], fg, MarkBox);
        return null;
    }

    /// <summary>The slot's pixel size for a baked preview: the mark box at the dial's live scale and the
    /// display's rasterization scale (the dial's own DPI, as the grain is baked), or 0 while the scale is not
    /// known (no XamlRoot yet - those few milliseconds show the silhouette, never a soft bitmap at 1 texel per
    /// DIP stretched). During a pinch the last size stands, so a pinch bakes nothing.</summary>
    private int PreviewPx()
    {
        if (_pinchUser != null && _penPx > 0) return _penPx;
        var root = _host.XamlRoot;
        if (root == null) return 0;
        double rs = 1.0;
        try { rs = root.RasterizationScale; } catch { return 0; }
        return _penPx = Math.Clamp((int)Math.Round(DialPenPreview.Box * _scale * rs), 8, 256);
    }

    /// <summary>A pen's picture as an Image over its cached bitmap: the pen's own engine's mark
    /// (DialPenPreview), in <paramref name="ink"/>. A repaint that changes nothing is one dictionary
    /// lookup; the bitmap is drawn again only when something it shows changed (the pen's type or opacity,
    /// the ink, the edge, the pixel size). Null when it cannot be drawn.</summary>
    private FrameworkElement? PenPreviewMark(PenPreset pen, Color ink, bool selected, int slot, Color edge)
    {
        int px = PreviewPx();
        if (px <= 0) return null;
        var key = DialPenPreview.KeyOf(pen, ink, selected, px, edge);
        var bmp = _penPreviews.Get(key, () => BakePenPreview(pen, ink, selected, px, edge));
        if (bmp == null) return null;
        if (_penImage[slot] is not { } img)
        {
            img = _penImage[slot] = new Image { Width = DialPenPreview.Box, Height = DialPenPreview.Box, Stretch = Stretch.Fill, IsHitTestVisible = false };
            Canvas.SetLeft(img, (MarkBox - DialPenPreview.Box) / 2);
            Canvas.SetTop(img, (MarkBox - DialPenPreview.Box) / 2);
        }
        img.Source = bmp;
        return img;
    }

    /// <summary>Draws the preview ONCE through the real stroke renderer (the call the Brushes window makes),
    /// into an offscreen target <paramref name="px"/> square, and keeps the pixels in a WriteableBitmap - a
    /// bitmap with no device behind it, so a lost device cannot blank the dial. Never called from a paint
    /// path except on a cache miss. The page's fade is switched off (veil: false): it is not page content.</summary>
    private WriteableBitmap? BakePenPreview(PenPreset pen, Color ink, bool selected, int px, Color edge)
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
            DialPenPreview.Finish(bytes, px, selected ? 1 : pen.Opacity, edge);
            var bmp = new WriteableBitmap(px, px);
            using (var st = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bmp.PixelBuffer))
                st.Write(bytes, 0, bytes.Length);
            bmp.Invalidate();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>A pen's silhouette preview: its silhouette in <paramref name="fg"/>, scaled about
    /// the middle of the mark box. Painted in <paramref name="fg"/>, full stop - the
    /// caller resolved it (the pen's own colour, or black or white on the lit slice),
    /// and there is no contrast test and no outline to get wrong here.</summary>
    private static FrameworkElement? PenStrokeMark(PenPreset p, Color fg, double previewScale)
    {
        try
        {
            double size = MarkBox * previewScale;
            var mark = Icons.Mark(Icons.PenStroke(p.Pen), fg, size);
            Canvas.SetLeft(mark, (MarkBox - size) / 2);
            Canvas.SetTop(mark, (MarkBox - size) / 2);
            return mark;
        }
        catch { return null; }
    }

    private FrameworkElement? PenChip(PenPreset p, double size)
    {
        try
        {
            var (body, col) = _h.ChipData(p.Pen);
            var art = _h.TwoTone(body, col, ColorUtil.Parse(p.Color));
            art.Width = size * 0.72;
            art.Height = size;
            art.HorizontalAlignment = HorizontalAlignment.Center;
            art.VerticalAlignment = VerticalAlignment.Center;
            return art;
        }
        catch { return null; }
    }

    private FrameworkElement? CmdArt(string cmd, Color fg, double size) => cmd switch
    {
        "Undo" => Icons.Mark(Icons.UndoRound, fg, size),
        "Redo" => Icons.Mark(Icons.UndoRound, fg, size, mirror: true),
        "MouseMode" => Icons.Mark(Icons.Mouse, fg, size),
        _ => Extra(cmd) is { } x
             ? Icons.Mark(x.Icon, fg, size, stroked: x.Stroked, thickness: 1.9)
             : Icons.Mark(Icons.Mouse, fg, size),
    };
}
