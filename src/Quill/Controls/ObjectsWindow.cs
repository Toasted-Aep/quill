using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Quill.Controls;

/// <summary>
/// THE OBJECTS LIBRARY (UI-SPEC-V3 L) — the third tenant of
/// <see cref="FloatingWindow"/>, after Settings (since retired to a dock) and
/// the export pane, and the one the user asked to keep the old resizable
/// "iPad-like" window: drag bar top-centre, close upper-left, info upper-right,
/// eight resize grips. It opens on the LEFT, which is where Concepts puts it.
///
/// <para><b>Layout</b>, top to bottom: the window's own tab row —
/// <i>Favorites · My Packs · Object Market · Pexels</i> — then a search field,
/// then one titled row per CATEGORY carrying a favourite star and an
/// installed/shown check on the right, and beneath each title the objects
/// themselves in a horizontally scrolling strip on a subtly tinted band.</para>
///
/// <para><b>Nothing here is fake.</b> Quill has no object-pack format, no store
/// and no network client, so:</para>
/// <list type="bullet">
/// <item><b>Basic Shapes</b> and <b>Axes &amp; Charts</b> are REAL. Their
/// objects are the shape kinds Quill's own shape engine already draws, the
/// preview IS the shape (generated from the same definition, not a picture of
/// it), and tapping one inserts it on the page in the selected state exactly as
/// the shape menu does.</item>
/// <item><b>Object Market</b> and <b>Pexels</b> are built, and say plainly that
/// there is nothing behind them. They do not show placeholder packs, they do not
/// pretend to load, and they make no network call.</item>
/// <item><b>My Packs</b> lists the built-ins and explains that user-made packs
/// need the object model Quill has not got yet.</item>
/// </list>
/// </summary>
public sealed class ObjectsWindow
{
    public sealed class Host
    {
        public required Func<Library> Library { get; init; }
        public required Action Save { get; init; }
        /// <summary>Insert a shape on the page, exactly as the shape menu does —
        /// same call, so the two can never place different geometry. False when
        /// §58.11 R1 refused it (the active layer draws nothing).</summary>
        public required Func<ShapeKind, bool, bool> InsertShape { get; init; }
        /// <summary>Open the insert-table dialog and insert a table — the same
        /// shared path as the shape menu's Table… item.</summary>
        public required Action InsertTable { get; init; }
        /// <summary>Open the insert-equation dialog and insert a typed equation —
        /// the same shared path as the shape menu's Equation (typed)… item.</summary>
        public required Action InsertEquation { get; init; }
        public required Action<string> Status { get; init; }
        /// <summary>CONCEPTS-REF 11.20 item 16 - the pen that is in the user's
        /// hand right now. The preview tiles are drawn WITH IT, so a tile shows
        /// what the tap is actually going to put on the page rather than a fixed
        /// hairline. Null-tolerant: a host that predates this hook gets the old
        /// flat outline instead of a crash.</summary>
        public Func<PenPreset?>? ActivePen { get; init; }
    }

    private enum SpecialTile { None, Table, Equation }

    // =====================================================================
    // The packs. Code, never data: an object is a shape kind (or a
    // SpecialTile marker for special insert flows such as Table/Equation)
    // plus a name.
    // =====================================================================
    private sealed record Obj(string Name, ShapeKind? Kind, bool Regular, SpecialTile Special = SpecialTile.None);

    private sealed record Pack(string Id, string Name, string Desc, Obj[] Items, bool Builtin = true);

    private static readonly Pack[] Packs =
    {
        new("basic", "Basic Shapes",
            "The shapes Quill draws natively — tap one to place it, then drag a handle to size it.",
            new[]
            {
                new Obj("Line", ShapeKind.Line, false),
                new Obj("Arrow", ShapeKind.Arrow, false),
                new Obj("Rectangle", ShapeKind.Rect, false),
                new Obj("Square", ShapeKind.Rect, true),
                new Obj("Ellipse", ShapeKind.Ellipse, false),
                new Obj("Circle", ShapeKind.Ellipse, true),
                new Obj("Triangle", ShapeKind.Triangle, false),
                new Obj("Right triangle", ShapeKind.RightTriangle, false),
                new Obj("Diamond", ShapeKind.Diamond, false),
                new Obj("Parallelogram", ShapeKind.Parallelogram, false),
                new Obj("Trapezoid", ShapeKind.Trapezoid, false),
                new Obj("Pentagon", ShapeKind.Pentagon, false),
                new Obj("Hexagon", ShapeKind.Hexagon, false),
                new Obj("Star", ShapeKind.Star, false),
            }),
        new("axes", "Axes & Charts",
            "Ready-made reference frames for a sketch or a derivation.",
            new[]
            {
                new Obj("x-y plane", ShapeKind.AxesXY, false),
                new Obj("x-y-z axes", ShapeKind.AxesXYZ, false),
            }),
        new("tables", "Tables",
            "Insert a grid of editable text cells.",
            new[]
            {
                new Obj("Table", null, false, SpecialTile.Table),
            }),
        new("equations", "Equations",
            "Insert a typed maths equation.",
            new[]
            {
                new Obj("Equation", null, false, SpecialTile.Equation),
            }),
    };

    // 76.5: Concepts' numbers: a drawing 64 across every 100, on a band 110 high.
    private const double Tile = 100;
    private const double Art = 64;
    private const double Band = 110;
    private const double Pad = 20;
    private static double T(double size) => PanelFonts.Size("Objects", size);

    private readonly Host _h;
    private readonly FloatingWindow _win;
    private string _query = "";

    public static ObjectsWindow Attach(Panel host, Host h) => new(host, h);

    private ObjectsWindow(Panel host, Host h)
    {
        _h = h;
        _win = FloatingWindow.Attach(host, 375, 620);
        _win.Title = "Objects";
        _win.Tall = true;
        _win.ContentPadding = new Thickness(0, 0, 0, 14);
        _win.OpenOn = FloatingWindow.Side.Left;
        _win.InfoRequested = () => _h.Status(
            "Tap an object to drop it on the page. Star a pack to add it to Favorites; the check folds it away. The packs are built in: you cannot make your own yet.");
        _win.SetTabs(new (string, Func<FrameworkElement>)[] { ("Objects", BuildLibrary) });
    }

    // =====================================================================
    // 76.5: one list instead of four tabs. Its parts fold, as Concepts' do,
    // and the words at the top show one part alone.
    // =====================================================================
    private static readonly string[] Parts = { "Favorites", "My Packs", "Object Market", "Pexels" };
    private readonly HashSet<string> _open = new() { "Favorites", "My Packs" };
    private string? _only;
    private StackPanel _list = new();

    public bool IsOpen => _win.IsOpen;
    /// <summary>Its rectangle in canvas coordinates, for the panel solver.</summary>
    public Rect? Bounds => _win.Bounds;
    public Action? Closed { get => _win.Closed; set => _win.Closed = value; }
    public void Toggle() => _win.Toggle();
    public void Show() => _win.Show();
    public void Hide() => _win.Hide();
    public void Refresh() { if (_win.IsOpen) _win.RefreshContent(); }

    // =====================================================================
    // The library view
    // =====================================================================
    private FrameworkElement BuildLibrary()
    {
        var root = new StackPanel();
        root.Children.Add(PartWords());
        root.Children.Add(SearchField());
        _list = new StackPanel();
        root.Children.Add(_list);
        FillList();
        return root;
    }

    /// <summary>The list alone: a search types into a box that stays where it is, so it keeps the keyboard.</summary>
    private void FillList()
    {
        using var scope = ChromeUi.PaneInk();
        _list.Children.Clear();
        if (_query.Length > 0)
        {
            var hits = Packs.Select(p => (Pack: p, Items: Match(p))).Where(x => x.Items.Count > 0).ToList();
            foreach (var (pack, items) in hits) _list.Children.Add(PackRow(pack, items, always: true));
            if (hits.Count == 0) _list.Children.Add(Empty($"Nothing matches “{_query}”."));
            return;
        }
        foreach (var part in Parts)
        {
            if (_only != null && _only != part) continue;
            bool open = _only != null || _open.Contains(part);
            _list.Children.Add(PartHead(part, open));
            if (open) FillPart(part);
        }
    }

    private void FillPart(string part)
    {
        var lib = _h.Library();
        switch (part)
        {
            case "Favorites":
                var fav = Packs.Where(p => lib.FavoriteObjectPacks.Contains(p.Id)).ToList();
                foreach (var p in fav) _list.Children.Add(PackRow(p, p.Items.ToList()));
                if (fav.Count == 0) _list.Children.Add(Empty("Tap the star beside a pack and it appears here."));
                break;
            case "My Packs":
                foreach (var p in Packs) _list.Children.Add(PackRow(p, p.Items.ToList()));
                break;
            case "Object Market":
                _list.Children.Add(Empty("Quill has no market: there are no packs to buy or download."));
                break;
            default:
                _list.Children.Add(Empty("Quill cannot search Pexels: it never goes online for pictures. Import places a picture you already have."));
                break;
        }
    }

    /// <summary>One part's heading, 24 DIP bold, with the arrow that folds it.</summary>
    private FrameworkElement PartHead(string part, bool open)
    {
        var row = new Grid { Height = 48, Padding = new Thickness(Pad, 0, Pad, 0) };
        row.Children.Add(new TextBlock
        {
            Text = part,
            FontSize = T(PanelFonts.Head),
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(ChromeUi.Ink),
        });
        var arrow = Icons.Mark(open ? Icons.ChevronDown : ChevronRight, ChromeUi.Ink, 22, stroked: true, thickness: 2);
        arrow.HorizontalAlignment = HorizontalAlignment.Right;
        arrow.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(arrow);
        var b = StripScroll.Bare(row, part + (open ? ", open" : ", folded"), () =>
        {
            if (_only != null) _only = null;
            else if (!_open.Remove(part)) _open.Add(part);
            Refresh();
        });
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.CornerRadius = new CornerRadius(0);
        b.Margin = new Thickness(0, 4, 0, 0);
        return b;
    }

    /// <summary>The words above the search: one part alone, and all of them again with a second press.</summary>
    private FrameworkElement PartWords()
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(Pad, 0, Pad, 0) };
        foreach (var part in Parts)
        {
            string p = part;
            bool on = _only == p;
            var t = new TextBlock
            {
                Text = p,
                FontSize = T(PanelFonts.Text),
                Foreground = new SolidColorBrush(on ? ChromeUi.Ink : ChromeUi.Dim),
                FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            };
            var b = StripScroll.Bare(new Border
            {
                Child = t,
                Padding = new Thickness(8, 7, 8, 8),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(ChromeUi.Wash(on ? (byte)0x30 : (byte)0x1A)),
            }, on ? p + ", shown alone" : p, () => { _only = on ? null : p; Refresh(); });
            b.CornerRadius = new CornerRadius(4);
            strip.Children.Add(b);
        }
        var row = StripScroll.Horizontal(strip);
        row.Margin = new Thickness(0, 16, 0, 10);
        return row;
    }

    private const string ChevronRight = "M9 5.5 L15.5 12 L9 18.5";

    private List<Obj> Match(Pack p)
    {
        if (_query.Length == 0) return p.Items.ToList();
        if (p.Name.Contains(_query, StringComparison.OrdinalIgnoreCase)) return p.Items.ToList();
        return p.Items
            .Where(o => o.Name.Contains(_query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private FrameworkElement SearchField()
    {
        var box = new TextBox
        {
            PlaceholderText = "Search",
            Text = _query,
            FontSize = T(PanelFonts.Text),
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(Pad, 0, Pad, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Search packs and objects");
        box.TextChanged += (_, _) =>
        {
            if (_query == box.Text.Trim()) return;
            _query = box.Text.Trim();
            FillList();
        };
        return box;
    }

    /// <summary>One CATEGORY: the title with its star and check on the right,
    /// then the objects on a tinted band beneath it.</summary>
    /// <param name="always">A search shows what it found, also from a pack that is folded away.</param>
    private FrameworkElement PackRow(Pack pack, List<Obj> items, bool always = false)
    {
        var lib = _h.Library();
        bool fav = lib.FavoriteObjectPacks.Contains(pack.Id);
        bool shown = always || !lib.HiddenObjectPacks.Contains(pack.Id);

        var head = new Grid { Height = 40, Background = new SolidColorBrush(Colors.Transparent) };
        head.Children.Add(new TextBlock
        {
            Text = pack.Name,
            FontSize = T(PanelFonts.Text),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(ChromeUi.Ink),
        });
        ToolTipService.SetToolTip(head, pack.Desc);

        var marks = ChromeUi.Row(2);
        marks.HorizontalAlignment = HorizontalAlignment.Right;
        marks.VerticalAlignment = VerticalAlignment.Center;
        marks.Children.Add(MarkButton(StarGeometry, fav,
            fav ? "Remove from favourites" : "Add to favourites",
            () =>
            {
                if (fav) lib.FavoriteObjectPacks.Remove(pack.Id);
                else lib.FavoriteObjectPacks.Add(pack.Id);
                _h.Save();
                Refresh();
            }));
        if (!always) marks.Children.Add(MarkButton(CheckGeometry, shown,
            shown ? "Shown: tap to fold this pack away" : "Folded away: tap to show it",
            () =>
            {
                if (shown) lib.HiddenObjectPacks.Add(pack.Id);
                else lib.HiddenObjectPacks.Remove(pack.Id);
                _h.Save();
                Refresh();
            }));
        head.Children.Add(marks);

        var box = new StackPanel { Margin = new Thickness(Pad, 0, Pad, shown ? 12 : 0) };
        box.Children.Add(head);

        if (!shown) return box;

        // The tinted band the strip sits on: a hair of contrast against the
        // window's own plate, never a card.
        var band = BandFor(_h.ActivePen?.Invoke());
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var o in items) strip.Children.Add(ObjectTile(o));

        // §10.5 item 24 — "the Objects library glitches when scrolled sideways".
        // Two causes, both in this one construction: a bare ScrollViewer nested
        // in the window's vertical scroller chains its horizontal fling into the
        // parent and lurches the whole panel, and the band's corner radius did
        // not clip the scroller inside it so tiles bled over the rounded corners.
        var scroller = StripScroll.Horizontal(strip);
        scroller.Height = Band;
        scroller.CornerRadius = new CornerRadius(3);

        // 11.20 item 16 follow-on. The tiles are drawn in the PEN's colour now,
        // so the band they sit on cannot be a fixed wash any more: a near-black
        // pen on this panel's near-black plate is an invisible preview - the same
        // failure the item is complaining about, reached from the other side.
        //
        // THE BAND MOVES, THE INK DOES NOT. The pen's colour is the thing the
        // user asked to see, so it is never lifted or tinted to make it legible;
        // the decoration behind it gives way instead. First choice is the page's
        // own ground, which makes the tile a true preview of what the shape will
        // look like where it is going. When the pen would vanish against that,
        // the band flips to the far end of the scale and the pen still reads at
        // its exact colour. Section 4 does the same job with a checkerboard.
        box.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(3),
            // 76.5: no outline. A band of the panel's own colour gets a breath of the ink instead.
            Background = new SolidColorBrush(band.Equals(PageTheme.PaneFill) ? PageTheme.Over(PageTheme.PaneWash(0x10), band) : band),
            Child = scroller,
        });
        return box;
    }

    /// <summary>The ground the preview tiles sit on: the page's own, unless the
    /// pen would disappear against it.
    ///
    /// <para>WCAG's own ratio, at a deliberately low bar. This is not text - it
    /// is a 2 DIP outline whose job is to be recognisable as a rectangle, and a
    /// 3:1 bar would flip the band on a mid-grey pen that reads perfectly well.
    /// 1.7:1 is the point at which a hairline stops being findable, measured
    /// against the near-black-on-near-black case that prompted it.</para></summary>
    private static Color BandFor(PenPreset? pen)
    {
        var ground = PageTheme.PageGround;
        if (pen == null) return ground;
        var ink = ColorUtil.Parse(pen.Color);
        if (Contrast(ink, ground) >= 1.7) return ground;
        // Flip to the far end, keeping a hair of the page's own hue so the band
        // still belongs to this page rather than being a slab of white.
        return PageTheme.Luminance(ink) < 0.5
            ? Color.FromArgb(0xFF, 0xF4, 0xF3, 0xF0)
            : Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1C);
    }

    private static double Contrast(Color a, Color b)
    {
        double la = PageTheme.Luminance(a), lb = PageTheme.Luminance(b);
        double hi = Math.Max(la, lb), lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    /// <summary>One object: its own geometry drawn at tile size, and a tap that places it. Its name
    /// is what the pointer and a screen reader get: Concepts writes none under the drawing (76.5).</summary>
    private FrameworkElement ObjectTile(Obj o)
    {
        var art = Preview(o, _h.ActivePen?.Invoke());
        var stack = new Grid
        {
            Width = Tile,
            Height = Band,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        if (art != null)
            stack.Children.Add(new Viewbox
            {
                Width = Art,
                Height = Art,
                Child = new Grid { Width = 40, Height = 40, Children = { art } },
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        ToolTipService.SetToolTip(stack, o.Name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stack, o.Name);
        // Slop-guarded, not Tapped: a slow sideways drag over the band used to
        // end in a Tapped on whichever tile the pointer came to rest on, so
        // scrolling the row dropped a shape on the page (§10.5 item 24).
        StripScroll.Tap(stack, () =>
        {
            if (o.Kind is { } kind)
            {
                // §58.11 R1: a refused shape has its own message up; do not cover it.
                if (_h.InsertShape(kind, o.Regular))
                    _h.Status($"{o.Name} placed — drag it to move, drag a corner to resize.");
            }
            else if (o.Special == SpecialTile.Table)
            {
                Hide();
                _h.InsertTable();
            }
            else if (o.Special == SpecialTile.Equation)
            {
                Hide();
                _h.InsertEquation();
            }
        });
        return stack;
    }

    private static FrameworkElement Empty(string words)
    {
        var t = ChromeUi.Caption(words);
        t.FontSize = T(PanelFonts.Text);
        t.Margin = new Thickness(Pad, 2, Pad, 14);
        return t;
    }

    // =====================================================================
    // Marks. Authored vector geometry — never a glyph font, never an emoji.
    // =====================================================================
    private const string StarGeometry =
        "M12 2.4 L14.9 9.1 L22.1 9.7 L16.6 14.4 L18.3 21.5 L12 17.7 L5.7 21.5 L7.4 14.4 L1.9 9.7 L9.1 9.1 Z";
    private const string CheckGeometry = "M4 12.8 L9.6 18.2 L20.4 6.2";

    /// <summary>A star, filled when the pack is a favourite, or a check, bright when the pack is
    /// shown; a thin mark when not, so the row reads at a glance.</summary>
    private static Button MarkButton(string geometry, bool on, string tip, Action click)
    {
        var art = !on ? Icons.Stroked(geometry, PageTheme.PaneMuted, 17, 1.3)
            : geometry == CheckGeometry ? Icons.Stroked(geometry, ChromeUi.Ink, 17, 2.2)
            : Icons.Filled(geometry, ChromeUi.Ink, 17);
        var b = new Button
        {
            Content = art,
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(15),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>The object's own outline, GENERATED FROM ITS DEFINITION rather
    /// than drawn by hand — so a preview can never show something the insert
    /// does not place.</summary>
    private static FrameworkElement? Preview(Obj o, PenPreset? pen)
    {
        // 11.20 item 16: "shapes in the objects library are drawn with the current
        // pen style and pen colour, rather than a fixed preview style". The colour
        // is the pen's own; the WEIGHT, the ALPHA and the CAPS come from
        // Helpers/PenStyle, the same helper the shape renderer uses - so a
        // highlighter tile is a fat translucent band, a pencil tile is a thin soft
        // one, and both look like what the tap is about to place.
        //
        // The tile is a 40 DIP box and a pen may be 40 px wide, so the stroke is
        // scaled into the box rather than shown at page scale: the RATIOS between
        // the pens survive, which is what makes the row readable, while no tile can
        // swallow its own geometry.
        var (ink, weight, dashed) = PreviewInk(pen);
        const double s = 40, c = s / 2, r = 17;

        Shape shape;
        if (o.Special == SpecialTile.Table)
        {
            // Outer frame with 2 inner lines each way, drawn in the current pen's stroke.
            shape = new Path
            {
                Data = Icons.Geo("M3.5 8 H36.5 V32 H3.5 Z M14.5 8 V32 M25.5 8 V32 M3.5 16 H36.5 M3.5 24 H36.5"),
                Width = s,
                Height = s,
                Stretch = Stretch.None,
            };
        }
        else if (o.Special == SpecialTile.Equation)
        {
            // Square-root sign with x, drawn in the current pen's stroke.
            shape = new Path
            {
                Data = Icons.Geo("M4 22 L8 22 L13 32 L20 9 L36 9 M23 17 L33 27 M33 17 L23 27"),
                Width = s,
                Height = s,
                Stretch = Stretch.None,
            };
        }
        else switch (o.Kind)
        {
            case ShapeKind.Line:
                shape = new Line { X1 = 3, Y1 = s - 5, X2 = s - 3, Y2 = 5 };
                break;
            case ShapeKind.Arrow:
                return Vector("M3 34 L33 8 M33 8 L24 9.5 M33 8 L31.5 17", s, ink, weight);
            case ShapeKind.Rect:
                shape = o.Regular
                    ? new Rectangle { Width = 30, Height = 30 }
                    : new Rectangle { Width = 34, Height = 23 };
                break;
            case ShapeKind.Ellipse:
                shape = o.Regular
                    ? new Ellipse { Width = 32, Height = 32 }
                    : new Ellipse { Width = 36, Height = 24 };
                break;
            case ShapeKind.Triangle:
                shape = Poly(Regular(3, c, r, -90));
                break;
            case ShapeKind.RightTriangle:
                shape = Poly(new[] { new Point(4, s - 4), new Point(s - 4, s - 4), new Point(4, 5) });
                break;
            case ShapeKind.Diamond:
                shape = Poly(new[] { new Point(c, 3), new Point(s - 4, c), new Point(c, s - 3), new Point(4, c) });
                break;
            case ShapeKind.Parallelogram:
                shape = Poly(new[] { new Point(10, 7), new Point(s - 2, 7), new Point(s - 10, s - 7), new Point(2, s - 7) });
                break;
            case ShapeKind.Trapezoid:
                shape = Poly(new[] { new Point(11, 8), new Point(s - 11, 8), new Point(s - 3, s - 8), new Point(3, s - 8) });
                break;
            case ShapeKind.Pentagon:
                shape = Poly(Regular(5, c, r, -90));
                break;
            case ShapeKind.Hexagon:
                shape = Poly(Regular(6, c, r, -90));
                break;
            case ShapeKind.Star:
                shape = Poly(Star(c, r, r * 0.45));
                break;
            case ShapeKind.AxesXY:
                return Vector("M6 34 L6 5 M6 34 L35 34 M6 5 L4 9 M6 5 L8 9 M35 34 L31 32 M35 34 L31 36", s, ink, weight);
            case ShapeKind.AxesXYZ:
                return Vector("M8 32 L8 5 M8 32 L35 32 M8 32 L2 38", s, ink, weight);
            default:
                shape = new Rectangle { Width = 30, Height = 22 };
                break;
        }

        shape.Stroke = ink;
        shape.StrokeThickness = weight;
        shape.StrokeLineJoin = PenLineJoin.Round;
        shape.StrokeStartLineCap = dashed ? PenLineCap.Flat : PenLineCap.Round;
        shape.StrokeEndLineCap = shape.StrokeStartLineCap;
        shape.HorizontalAlignment = HorizontalAlignment.Center;
        shape.VerticalAlignment = VerticalAlignment.Center;
        return shape;

        static Point[] Regular(int n, double cx, double rr, double startDeg)
        {
            var pts = new Point[n];
            for (int i = 0; i < n; i++)
            {
                double a = (startDeg + i * 360.0 / n) * Math.PI / 180;
                pts[i] = new Point(cx + rr * Math.Cos(a), cx + rr * Math.Sin(a));
            }
            return pts;
        }

        static Point[] Star(double cx, double outer, double inner)
        {
            var pts = new Point[10];
            for (int i = 0; i < 10; i++)
            {
                double a = (-90 + i * 36.0) * Math.PI / 180;
                double rr = (i & 1) == 0 ? outer : inner;
                pts[i] = new Point(cx + rr * Math.Cos(a), cx + rr * Math.Sin(a));
            }
            return pts;
        }

        static Polygon Poly(Point[] pts)
        {
            var p = new Polygon();
            foreach (var pt in pts) p.Points.Add(pt);
            return p;
        }
    }

    private static FrameworkElement? Vector(string data, double size, Brush ink, double weight)
    {
        var p = Icons.Stroked(data, ChromeUi.Ink, size, weight);
        if (p != null) p.Stroke = ink;
        return p;
    }

    /// <summary>The pen's ink for a 40 DIP preview tile: its colour at its own
    /// alpha, the weight its style would draw a shape at scaled into the tile, and
    /// whether its ends are cut square.
    ///
    /// <para>The scale is the ONE liberty taken. A pen may be 40 px wide, which at
    /// page scale would fill the tile entirely; dividing by a fixed factor and
    /// clamping keeps every pen distinguishable from every other while no tile
    /// swallows its own geometry. Everything else - hue, alpha, the relative
    /// weights, the flat caps - is the pen's own.</para></summary>
    private static (Brush Ink, double Weight, bool Flat) PreviewInk(PenPreset? pen)
    {
        if (pen == null) return (new SolidColorBrush(ChromeUi.Ink), 1.7, false);

        var c = ColorUtil.Parse(pen.Color);
        float op = pen.Opacity <= 0f ? 1f : Math.Clamp(pen.Opacity, 0.02f, 1f);
        c.A = (byte)Math.Clamp(PenStyle.Alpha(pen.Pen) * op, 26, 255);

        // The pen's real shape weight, brought into the tile's 40 DIP box.
        double w = PenStyle.Width(pen.Pen, Math.Max(1f, pen.Size)) / 2.6;
        w = Math.Clamp(w, 1.0, 7.0) * 40 / Art;   // the tile is shown larger than the 40 DIP box (76.5)

        return (new SolidColorBrush(c), w, PenStyle.FlatCaps(pen.Pen));
    }
}
