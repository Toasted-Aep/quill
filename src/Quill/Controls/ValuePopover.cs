using Quill.Helpers;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Quill.Controls;

/// <summary>
/// The value popover — CONCEPTS-REF-2026-08-07 §1.7, which closes UI-SPEC-V3 §K
/// item 4, redrawn in §76 to look like Concepts' own.
///
/// Tapping or scrubbing size / opacity / smoothness opens it. Three rows, top to
/// bottom:
///
///   1. PRESET CHIPS  — four, in equal columns. The active one is black on a white
///      chip; the rest are bare text. One tap is the fast path.
///   2. SLIDER        — a thin track, thicker up to the value, a hairline tick at
///      every preset and a small hollow knob. Draggable directly.
///   3. LABEL ROW     — the property's name in plain caps, with the property's own
///      mark and a minus at the left, and the mark and a plus at the right.
///
/// <para><b>On the dial it grows out of the centre disc.</b> The card is the disc's
/// own colour and as tall as the disc, and its near side is cut to the disc's edge
/// (<see cref="Dock"/>), so the two read as one shape. The cut is real: a press on
/// the disc reaches the dial, a press anywhere on the card stays on the card.</para>
///
/// It is deliberately NOT a Flyout: a Flyout is modal-ish, takes focus, and
/// closes on the first pointer press anywhere — all three of which make it
/// useless as something you scrub against while watching the ink preview. This
/// is a plain element the host parks in its own overlay, and the host decides
/// when it goes away.
///
/// Both tool surfaces use this one control: the dial docks it to its centre disc
/// and the pen bar opens it from a row of its attached settings popover (§2.1), so
/// the two can never drift apart.
/// </summary>
public sealed class ValuePopover
{
    /// <summary>The free-standing card (the pen bar's), and the least height of a
    /// docked one.</summary>
    public const double W = 344, H = 112;
    /// <summary>How far a docked card runs past the edge of the disc it grows from.</summary>
    public const double Reach = 257;
    private const double MaxH = 160;
    private const double Corner = 2;
    private const double NearPad = 19, FarPad = 15;   // content to the disc's edge, and to the card's far edge
    private const double RowPitch = 27;               // between the centres of the three rows
    private const double TrackThin = 1, TrackThick = 2.5;
    private const double KnobR = 4.75;
    private const double TickH = 9;
    private const double Lap = 0.75;                  // the cut runs this far inside the disc's edge, so no seam shows
    private const byte PlateAlpha = 0xF2;             // Concepts' card lets a trace of the ring through
    private const double InMs = 130, OutMs = 100;

    /// <summary>What the popover is editing. The caller owns the value; this
    /// control only reads and writes it through the delegates.</summary>
    public sealed class Spec
    {
        /// <summary>Caption for the label row — shown in caps.</summary>
        public required string Name { get; init; }
        /// <summary>The property's own mark (<see cref="Icons"/>), beside the minus and the plus.</summary>
        public required string Glyph { get; init; }
        public bool GlyphStroked { get; init; }
        /// <summary>Current value, normalised 0..1.</summary>
        public required Func<double> Get { get; init; }
        /// <summary>Commit a normalised 0..1 value. Fires live while dragging.</summary>
        public required Action<double> Set { get; init; }
        /// <summary>Formats a normalised value, with its unit, for the chips.</summary>
        public required Func<double, string> Format { get; init; }
        /// <summary>Preset stops, normalised. §1.7's reference set is
        /// 0 / 0.5 / 0.7 / 1; a size property supplies its own.</summary>
        public required double[] Presets { get; init; }
        /// <summary>One nudge from the +/- marks, in normalised units.</summary>
        public double Step { get; init; } = 0.05;
    }

    /// <summary>The page the card stands on, for a card that takes the dial's centre
    /// colour. Null (the pen bar) keeps the shell's surface.</summary>
    public Func<Color>? Ground { get; set; }

    /// <summary>True when the card should appear and go at once.</summary>
    public Func<bool>? ReduceMotion { get; set; }

    private readonly Path _plate = new();
    private readonly Grid _rows = new();
    private readonly Grid _chips = new() { Height = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _sliderArea = new() { Height = 26, VerticalAlignment = VerticalAlignment.Center };
    private readonly Rectangle _track = new() { Height = TrackThin,
                                                HorizontalAlignment = HorizontalAlignment.Left,
                                                VerticalAlignment = VerticalAlignment.Center };
    private readonly Rectangle _filled = new() { Height = TrackThick,
                                                 HorizontalAlignment = HorizontalAlignment.Left,
                                                 VerticalAlignment = VerticalAlignment.Center };
    private readonly Canvas _ticks = new() { IsHitTestVisible = false };
    private readonly Ellipse _knob = new() { Width = KnobR * 2, Height = KnobR * 2, StrokeThickness = 1,
                                             HorizontalAlignment = HorizontalAlignment.Left,
                                             VerticalAlignment = VerticalAlignment.Center,
                                             IsHitTestVisible = false };
    private readonly TextBlock _caption = new();
    private readonly Border _minus = new(), _plus = new();
    private readonly Grid _root;
    private Storyboard? _fade;

    private Spec? _spec;
    private bool _open;
    private bool _dragging;
    private uint? _pointer;
    private Color _ink, _plateFill;

    /// <summary>The element the host parks in its overlay. One instance, one
    /// parent, for the life of the control — WinUI allows an element exactly one
    /// parent and re-adding a live one throws.</summary>
    public FrameworkElement Element => _root;

    /// <summary>False from the moment it is told to close, while it still fades.</summary>
    public bool IsOpen => _open;

    /// <summary>The property currently open, or null. The host uses this to keep
    /// its own highlight in step.</summary>
    public string? OpenProperty { get; private set; }

    /// <summary>Raised whenever the value changes from inside the popover, so
    /// the host can repaint the surface behind it.</summary>
    public event Action? ValueChanged;

    /// <summary>Raised once the card goes down, however it went down. Reference
    /// 10.2 item 9 hangs the dial's pen preview off "is the card open", and the
    /// card is closed from half a dozen places that do not otherwise tell the
    /// surface anything.</summary>
    public event Action? Closed;

    public ValuePopover()
    {
        for (int i = 0; i < 4; i++)
            _chips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // A hand-built slider rather than the WinUI one: tick marks at the presets, a
        // hairline track and a hollow knob cost more to restyle into Slider than the
        // forty lines below.
        _sliderArea.Background = new SolidColorBrush(Colors.Transparent);   // hit-testable
        _sliderArea.Children.Add(_track);
        _sliderArea.Children.Add(_filled);
        _sliderArea.Children.Add(_ticks);
        _sliderArea.Children.Add(_knob);
        _sliderArea.PointerPressed += OnTrackPressed;
        _sliderArea.PointerMoved += OnTrackMoved;
        _sliderArea.PointerReleased += OnTrackReleased;
        _sliderArea.PointerCaptureLost += (_, _) => { _dragging = false; _pointer = null; };
        _sliderArea.SizeChanged += (_, _) => Sync();

        _caption.FontSize = 11.5;
        _caption.HorizontalAlignment = HorizontalAlignment.Center;
        _caption.VerticalAlignment = VerticalAlignment.Center;
        _minus.HorizontalAlignment = HorizontalAlignment.Left;
        _plus.HorizontalAlignment = HorizontalAlignment.Right;
        Nudge(_minus, -1);
        Nudge(_plus, +1);
        var labelRow = new Grid { Height = 26, VerticalAlignment = VerticalAlignment.Center };
        labelRow.Children.Add(_minus);
        labelRow.Children.Add(_caption);
        labelRow.Children.Add(_plus);

        // Three rows on one centre line, however tall the card is.
        _chips.Margin = new Thickness(0, 0, 0, RowPitch * 2);
        labelRow.Margin = new Thickness(0, RowPitch * 2, 0, 0);
        _rows.Children.Add(_chips);
        _rows.Children.Add(_sliderArea);
        _rows.Children.Add(labelRow);

        _root = new Grid
        {
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _root.Children.Add(_plate);
        _root.Children.Add(_rows);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_root, "ValuePopover");
        Canvas.SetZIndex(_root, 80);
        Shape(W, H, 0, false);

        PageTheme.Changed += Paint;
    }

    // ===================================================================
    // Open / close / place
    // ===================================================================

    /// <summary>Show the popover for <paramref name="spec"/> at
    /// <paramref name="topLeft"/> in the host's coordinates. Re-opening on a
    /// different property while it is up simply re-targets it. A dial calls
    /// <see cref="Dock"/> straight after.</summary>
    public void Open(Spec spec, string property, Point topLeft, double hostW, double hostH)
    {
        bool was = _open;
        _spec = spec;
        OpenProperty = property;
        _open = true;
        _root.IsHitTestVisible = true;
        _root.Visibility = Visibility.Visible;
        Place(topLeft, hostW, hostH);
        Rebuild();
        Paint();
        if (!was) Fade(true);
    }

    public void Close()
    {
        if (!_open) return;
        _open = false;
        _root.IsHitTestVisible = false;
        _dragging = false;
        _pointer = null;
        _spec = null;
        OpenProperty = null;
        Fade(false);
        Closed?.Invoke();
    }

    /// <summary>In over 130 ms and out over 100, as Concepts' card. The end state is
    /// written first and the animation holds nothing, so a storyboard that never runs
    /// costs only the motion.</summary>
    private void Fade(bool show)
    {
        try { _fade?.Stop(); } catch { }
        _fade = null;
        _root.Opacity = 1;
        if (ReduceMotion?.Invoke() == true || !_root.IsLoaded)
        {
            if (!show) _root.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            var anim = new DoubleAnimation
            {
                From = show ? 0 : 1,
                To = show ? 1 : 0,
                Duration = TimeSpan.FromMilliseconds(show ? InMs : OutMs),
                FillBehavior = FillBehavior.Stop,
            };
            Storyboard.SetTarget(anim, _root);
            Storyboard.SetTargetProperty(anim, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            sb.Completed += (_, _) => { if (!_open) _root.Visibility = Visibility.Collapsed; };
            _fade = sb;
            sb.Begin();
        }
        catch { if (!show) _root.Visibility = Visibility.Collapsed; }
    }

    /// <summary>Re-park a free-standing card without changing what is shown — for a
    /// host resize.</summary>
    public void Place(Point topLeft, double hostW, double hostH)
    {
        Shape(W, H, 0, false);
        double x = Math.Clamp(topLeft.X, 8, Math.Max(8, hostW - W - 8));
        double y = Math.Clamp(topLeft.Y, 8, Math.Max(8, hostH - H - 8));
        _root.Margin = new Thickness(x, y, 0, 0);
    }

    /// <summary>§76: grow the card out of a disc of <paramref name="radius"/> round
    /// <paramref name="centre"/>, to its right, or to its left on a dial docked at the
    /// right. It is as tall as the disc, within limits, and gives up reach rather than
    /// leave a narrow window.</summary>
    public void Dock(Point centre, double radius, bool mirrored, double hostW)
    {
        double room = (mirrored ? centre.X : hostW - centre.X) - 8;
        double w = Math.Max(radius + 200, Math.Min(radius + Reach, room));
        double h = Math.Clamp(radius * 2, H, MaxH);
        Shape(w, h, radius, mirrored);
        _root.Margin = new Thickness(mirrored ? centre.X - w : centre.X, centre.Y - h / 2, 0, 0);
    }

    private (double W, double H, double R, bool Mirrored) _shape;

    /// <summary>The card's outline: a rectangle with 2 DIP corners, whose near side is
    /// cut by the disc it grows from. The disc's centre is on that side, half way down.</summary>
    private void Shape(double w, double h, double r, bool mirrored)
    {
        if (_shape == (w, h, r, mirrored)) return;
        _shape = (w, h, r, mirrored);
        _root.Width = w;
        _root.Height = h;
        double near = r > 0 ? r + NearPad : FarPad;
        _rows.Margin = mirrored ? new Thickness(FarPad, 0, near, 0) : new Thickness(near, 0, FarPad, 0);

        Point P(double x, double y) => new(mirrored ? w - x : x, y);
        var turn = mirrored ? SweepDirection.Counterclockwise : SweepDirection.Clockwise;
        var back = mirrored ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
        var corner = new Size(Corner, Corner);
        double cut = Math.Max(0, r - Lap), half = h / 2;
        bool whole = cut <= 0;
        // Where the disc leaves the card: at its near side when the disc is the
        // shorter, on its top and bottom edges when it is the taller.
        double x0 = cut > half ? Math.Sqrt(cut * cut - half * half) : 0;
        double dy = Math.Min(cut, half);
        var fig = new PathFigure { IsClosed = true, IsFilled = true, StartPoint = P(whole ? Corner : x0, 0) };
        fig.Segments.Add(new LineSegment { Point = P(w - Corner, 0) });
        fig.Segments.Add(new ArcSegment { Point = P(w, Corner), Size = corner, SweepDirection = turn });
        fig.Segments.Add(new LineSegment { Point = P(w, h - Corner) });
        fig.Segments.Add(new ArcSegment { Point = P(w - Corner, h), Size = corner, SweepDirection = turn });
        if (whole)
        {
            fig.Segments.Add(new LineSegment { Point = P(Corner, h) });
            fig.Segments.Add(new ArcSegment { Point = P(0, h - Corner), Size = corner, SweepDirection = turn });
            fig.Segments.Add(new LineSegment { Point = P(0, Corner) });
            fig.Segments.Add(new ArcSegment { Point = P(Corner, 0), Size = corner, SweepDirection = turn });
        }
        else
        {
            fig.Segments.Add(new LineSegment { Point = P(x0, h) });
            fig.Segments.Add(new LineSegment { Point = P(x0, half + dy) });
            fig.Segments.Add(new ArcSegment { Point = P(x0, half - dy), Size = new Size(cut, cut), SweepDirection = back });
        }
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        _plate.Data = geo;
    }

    /// <summary>Pull the readout back in line with the value the host holds —
    /// called when the sector scrub, not the popover, moved it.</summary>
    public void Sync()
    {
        if (_spec == null) return;
        double t = Math.Clamp(_spec.Get(), 0, 1);
        double w = Math.Max(KnobR * 2 + 1, _sliderArea.ActualWidth);
        double at = KnobR + t * (w - KnobR * 2);
        _track.Width = w;
        _filled.Width = Math.Max(0, at - KnobR);
        _knob.Margin = new Thickness(at - KnobR, 0, 0, 0);
        BuildTicks(w);
        for (int i = 0; i < _chips.Children.Count; i++)
            if (_chips.Children[i] is Border b && b.Tag is double preset)
                PaintChip(b, Math.Abs(preset - t) < 0.005);
    }

    // ===================================================================
    // Content
    // ===================================================================
    private void Rebuild()
    {
        if (_spec == null) return;
        _caption.Text = _spec.Name.ToUpperInvariant();

        _chips.Children.Clear();
        int column = 0;
        foreach (double preset in _spec.Presets)
        {
            double p = preset;
            var text = new TextBlock
            {
                Text = _spec.Format(p),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var chip = new Border
            {
                Child = text,
                Tag = p,
                MinWidth = 50,
                Height = 20,
                Padding = new Thickness(5, 0, 5, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                // Transparent, not null: a null background does not hit-test and
                // the bare chips would be unclickable.
                Background = new SolidColorBrush(Colors.Transparent),
            };
            chip.PointerPressed += (_, e) => { Commit(p); e.Handled = true; };
            Grid.SetColumn(chip, Math.Min(column++, _chips.ColumnDefinitions.Count - 1));
            _chips.Children.Add(chip);
        }
        Sync();
    }

    private void BuildTicks(double w)
    {
        _ticks.Children.Clear();
        if (_spec == null) return;
        _ticks.Width = w;
        _ticks.Height = _sliderArea.ActualHeight;
        double mid = _ticks.Height / 2;
        foreach (double p in _spec.Presets)
        {
            var t = new Rectangle { Width = 1, Height = TickH, Fill = new SolidColorBrush(_ink) };
            Canvas.SetLeft(t, KnobR + p * (w - KnobR * 2) - 0.5);
            Canvas.SetTop(t, mid - TickH / 2);
            _ticks.Children.Add(t);
        }
    }

    private void Nudge(Border host, int dir)
    {
        host.Background = new SolidColorBrush(Colors.Transparent);
        host.Padding = new Thickness(dir < 0 ? 3 : 10, 0, dir < 0 ? 10 : 3, 0);
        host.PointerPressed += (_, e) =>
        {
            if (_spec == null) return;
            Commit(Math.Clamp(_spec.Get() + dir * _spec.Step, 0, 1));
            e.Handled = true;
        };
    }

    private void Commit(double t)
    {
        if (_spec == null) return;
        _spec.Set(Math.Clamp(t, 0, 1));
        Sync();
        ValueChanged?.Invoke();
    }

    // ===================================================================
    // Slider input
    // ===================================================================
    private double At(Point p)
    {
        double w = Math.Max(1, _sliderArea.ActualWidth - KnobR * 2);
        return Math.Clamp((p.X - KnobR) / w, 0, 1);
    }

    private void OnTrackPressed(object sender, PointerRoutedEventArgs e)
    {
        // Capture can throw when the pointer already belongs to somebody else;
        // arm only once it has actually landed, or the control goes deaf on a
        // pointer id it does not own.
        bool got;
        try { got = _sliderArea.CapturePointer(e.Pointer); } catch (ArgumentException) { got = false; }
        if (!got) return;
        _dragging = true;
        _pointer = e.Pointer.PointerId;
        Commit(At(e.GetCurrentPoint(_sliderArea).Position));
        e.Handled = true;
    }

    private void OnTrackMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _pointer) return;
        Commit(At(e.GetCurrentPoint(_sliderArea).Position));
        e.Handled = true;
    }

    private void OnTrackReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pointer != null && e.Pointer.PointerId != _pointer) return;
        _dragging = false;
        _pointer = null;
        try { _sliderArea.ReleasePointerCapture(e.Pointer); } catch { }
        e.Handled = true;
    }

    // ===================================================================
    // Colour: the dial's centre disc, or the shell's surface
    // ===================================================================

    /// <summary>Take the colours again: the page under the dial changed.</summary>
    public void Repaint() => Paint();

    private void Paint()
    {
        if (_spec == null) return;
        if (Ground?.Invoke() is { } page)
        {
            var look = DialRing.Ring(page);
            _plateFill = look.Hub;
            _ink = look.HubInk;
        }
        else
        {
            _plateFill = PageTheme.Surface;
            _ink = PageTheme.OnSurface;
        }
        var ink = new SolidColorBrush(_ink);
        _plate.Fill = new SolidColorBrush(PageTheme.WithAlpha(_plateFill, PlateAlpha));
        _caption.Foreground = ink;
        _track.Fill = ink;
        _filled.Fill = ink;
        _knob.Stroke = ink;
        _knob.Fill = new SolidColorBrush(_plateFill);
        _minus.Child = Mark(_spec, Icons.Minus);
        _plus.Child = Mark(_spec, Icons.Plus);
        Sync();
    }

    private FrameworkElement Mark(Spec spec, string sign)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Icons.Mark(spec.Glyph, _ink, 14, stroked: spec.GlyphStroked, thickness: 2.9));
        var s = Icons.Mark(sign, _ink, 8, stroked: true, thickness: 3.6);
        s.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(s);
        return row;
    }

    private void PaintChip(Border chip, bool active)
    {
        chip.Background = new SolidColorBrush(active ? Colors.White : Colors.Transparent);
        if (chip.Child is TextBlock t)
            t.Foreground = new SolidColorBrush(active ? Colors.Black : _ink);
    }
}
