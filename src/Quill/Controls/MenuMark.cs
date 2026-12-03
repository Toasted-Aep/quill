using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Quill.Services;
using Windows.Foundation;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// §60.8: THE MENU TRIANGLE, drawn. A small right triangle in the bottom-right
/// corner of a square button that opens a dropdown (CONCEPTS-REF §60.8; the
/// size, shape and visibility rule are <see cref="MenuMarkModel"/>, the colour is
/// <see cref="PageTheme.MenuMark"/>).
///
/// <para><b>Drawn geometry, never a glyph, and never in the way of a click.</b>
/// The mark is a <see cref="Polygon"/> of three points with
/// <c>IsHitTestVisible = false</c>: a press on it lands on the button under it.
/// It carries no automation name and no tooltip.</para>
///
/// <para><b>How it gets onto a button without touching what the button is.</b>
/// <see cref="Attach"/> wraps the button's content in a one-cell Grid that holds
/// the content (given the button's own padding as a margin, centred as the
/// button centres it) and the triangle, and sets the button's padding to zero so
/// the Grid reaches the button's corner. The button keeps its template, its
/// flyout, its click handlers, its tooltip, its name and its size rule: auto
/// size is still content plus the same padding. The wrap happens once per
/// button; a second <see cref="Attach"/> only replaces the colour source.</para>
///
/// <para><b>What decides whether it shows.</b> The button's MEASURED size, on
/// every layout (<see cref="MenuMarkModel.Qualifies"/>): touch mode growing a
/// button to 44 x 42 keeps it, a wide or tiny one never has it, and the leg
/// follows the size. <see cref="PageTheme.Changed"/> re-tints every live mark.
/// A pin in tools/MenuMarkProof catches a site that stops calling this; it
/// proves nothing about the corner being drawn where it should - the maximized
/// screen run is the wiring gate.</para>
/// </summary>
internal static class MenuMark
{
    private sealed class Mark
    {
        public required Polygon Shape;
        public required Func<(Color Plate, Color Ink)> Grounds;
        public bool OnPane;
        public void Tint()
        {
            try
            {
                var (plate, ink) = Grounds();
                Shape.Fill = new SolidColorBrush(OnPane ? PageTheme.PaneMenuMark(plate, ink) : PageTheme.MenuMark(plate, ink));
            }
            catch { }
        }
    }

    private static readonly ConditionalWeakTable<Button, Mark> _marks = new();
    private static readonly List<WeakReference<Mark>> _live = new();
    private static bool _hooked;

    /// <summary>Puts the triangle on <paramref name="b"/>, coloured from
    /// <paramref name="grounds"/> (the plate and the ink the button is drawn on
    /// and with; <paramref name="onPane"/> selects <see cref="PageTheme.PaneMenuMark"/>
    /// for a button standing on <see cref="PageTheme.PaneFill"/>). Returns false,
    /// leaving the button untouched, when its content is not an element (every
    /// menu button in the app has an icon or a glyph). Safe to call again on the
    /// same button: it only swaps the colour source.</summary>
    public static bool Attach(Button b, Func<(Color Plate, Color Ink)> grounds, bool onPane = false)
    {
        if (_marks.TryGetValue(b, out var again))
        {
            again.Grounds = grounds;
            again.OnPane = onPane;
            again.Tint();
            return true;
        }
        if (b.Content is not UIElement) return false;

        var tri = Triangle(MenuMarkModel.MinLeg);
        tri.HorizontalAlignment = HorizontalAlignment.Right;
        tri.VerticalAlignment = VerticalAlignment.Bottom;
        tri.Margin = new Thickness(0, 0, MenuMarkModel.Inset, MenuMarkModel.Inset);
        tri.Visibility = Visibility.Collapsed;
        var mark = new Mark { Shape = tri, Grounds = grounds, OnPane = onPane };
        _marks.Add(b, mark);
        _live.Add(new WeakReference<Mark>(mark));
        Hook();
        mark.Tint();

        // The wrap waits for the button to be LOADED: the top bar's implicit
        // Button style (Padding 5,0,5,0, a 30 DIP box) is only certain to have
        // landed then, and the padding moved onto the content below is the
        // STYLED one. A zero padding set earlier would beat the style's setter
        // (a local value outranks a style) and widen every top bar button by
        // the difference.
        if (b.IsLoaded) Wrap(b, mark);
        else
        {
            RoutedEventHandler? once = null;
            once = (_, _) => { b.Loaded -= once; Wrap(b, mark); };
            b.Loaded += once;
        }
        return true;
    }

    private static void Wrap(Button b, Mark mark)
    {
        var tri = mark.Shape;
        if (b.Content is not UIElement inner) return;
        var pad = b.Padding;
        b.Content = null;
        var host = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        if (inner is FrameworkElement fe)
        {
            fe.Margin = new Thickness(fe.Margin.Left + pad.Left, fe.Margin.Top + pad.Top,
                                      fe.Margin.Right + pad.Right, fe.Margin.Bottom + pad.Bottom);
            if (fe.HorizontalAlignment == HorizontalAlignment.Stretch) fe.HorizontalAlignment = HorizontalAlignment.Center;
            if (fe.VerticalAlignment == VerticalAlignment.Stretch) fe.VerticalAlignment = VerticalAlignment.Center;
        }
        host.Children.Add(inner);
        b.Padding = new Thickness(0);
        host.Children.Add(tri);
        // B1(b), the screen run (d321298): the button's ContentPresenter centres its content by
        // HorizontalContentAlignment / VerticalContentAlignment (Center), which overrode the host's
        // Stretch - the host shrank to the content and the triangle landed in the CONTENT box's corner,
        // 4 to 12 DIP in from the button's own and on the glyph. Stretch lets the host fill the button.
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Stretch;
        b.Content = host;

        void Fit()
        {
            double w = b.ActualWidth, h = b.ActualHeight;
            bool show = MenuMarkModel.Qualifies(w, h);
            double leg = 0;
            if (show)
            {
                var (inkR, inkB) = InkCorner(b, inner);
                leg = MenuMarkModel.LegFor(w, h, inkR, inkB);
                show = leg > 0;
            }
            if (show)
            {
                double inset = MenuMarkModel.InsetOf(w, h);
                if (tri.Width != leg) { Resize(tri, leg); }
                tri.Margin = new Thickness(0, 0, MenuMarkModel.MarginFor(inset, b.BorderThickness.Right), MenuMarkModel.MarginFor(inset, b.BorderThickness.Bottom));
            }
            tri.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        b.SizeChanged += (_, _) => Fit();
        // the glyph is laid out after the button is sized (a font icon's box arrives with its font): re-fit
        // when it does, or a triangle cut to an unmeasured glyph would keep the size's leg for ever
        if (inner is FrameworkElement glyph) glyph.SizeChanged += (_, _) => Fit();
        b.Loaded += (_, _) => { Fit(); mark.Tint(); };
        Fit();
        // the wrap leaves the size alone, so SizeChanged will not fire for it:
        // ask again once the new content has been through a layout pass
        try { b.DispatcherQueue.TryEnqueue(Fit); } catch { }
    }

    /// <summary>Where the glyph's ink box ends, in the button's own coordinates (the
    /// model's <see cref="MenuMarkModel.InkCorner"/> on the content element's measured
    /// box), or NaN when the content has not been laid out.</summary>
    private static (double Right, double Bottom) InkCorner(Button b, UIElement inner)
    {
        try
        {
            if (inner is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
            {
                var tl = fe.TransformToVisual(b).TransformPoint(new Point(0, 0));
                return MenuMarkModel.InkCorner(tl.X, tl.Y, fe.ActualWidth, fe.ActualHeight, fe is TextBlock or FontIcon);
            }
        }
        catch { }
        return (double.NaN, double.NaN);
    }

    /// <summary>The triangle for the two code-built chrome bars, whose square is
    /// a 34 DIP plate inside a 42 DIP hit target: a fixed-size mark, placed
    /// <see cref="MenuMarkModel.Inset"/> inside the PLATE's corner, coloured
    /// <paramref name="colour"/> (the bar re-resolves it each time it is rebuilt).
    /// Add it to the cell the plate and glyph stand in, AFTER the glyph.</summary>
    public static Polygon OnPlate(double target, double plate, Color colour)
    {
        var tri = Triangle(MenuMarkModel.Leg(plate, plate));
        tri.HorizontalAlignment = HorizontalAlignment.Right;
        tri.VerticalAlignment = VerticalAlignment.Bottom;
        double m = MenuMarkModel.PlateMargin(target, plate);
        tri.Margin = new Thickness(0, 0, m, m);
        tri.Fill = new SolidColorBrush(colour);
        return tri;
    }

    private static Polygon Triangle(double leg)
    {
        var tri = new Polygon { IsHitTestVisible = false, Width = leg, Height = leg };
        Resize(tri, leg);
        return tri;
    }

    private static void Resize(Polygon tri, double leg)
    {
        var pts = new PointCollection();
        foreach (var (x, y) in MenuMarkModel.Corners(leg)) pts.Add(new Point(x, y));
        tri.Points = pts;
        tri.Width = leg;
        tri.Height = leg;
    }

    private static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        PageTheme.Changed += () =>
        {
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                if (_live[i].TryGetTarget(out var m)) m.Tint();
                else _live.RemoveAt(i);
            }
        };
    }
}
