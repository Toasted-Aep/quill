using System;

namespace Quill.Controls;

/// <summary>
/// Where things that hang off the DIAL go, at the dial's live size - the pure
/// half, with no WinUI in it, so that <c>tools/DialProof</c> links this file and
/// checks the very arithmetic <see cref="ToolWheel"/> anchors its flyouts, its
/// shield, its bounds, its colour-wheel clearance and its scrub preview with.
///
/// <para><b>The defect this closes</b> (the reviewer's MAJOR finding on the
/// first §60 round). The dial is drawn by a <c>ScaleTransform</c> about its own
/// centre at the live scale (<c>_scale</c>: 70% to 160%, times touch mode's
/// 1.1), and its hit surface, the <c>_shield</c>, is an ellipse laid out at
/// <c>2 x PopOut x _scale</c> - NOT transformed. Two anchors were still written
/// for scale 1.0: <c>ShieldAt()</c> returned <c>(PopOut, PopOut)</c>, the
/// shield's centre only at 100%, and the slot-assignment flyout used
/// <c>at - (Half - PopOut)</c>, the wheel-to-shield offset only at 100%. At 160%
/// the Mouse-mode menu, the Shape and extra-command flyouts, the colour-picker
/// fallback and the assignment list therefore opened about 70 DIP up and to the
/// left of the dial, and at 70% about 35 DIP down and to the right. (At touch's
/// 1.1 they were already about 12 DIP out.)</para>
///
/// <para><b>The one rule.</b> Anything measured out from the dial's centre scales
/// with the dial: the shield's radius (<see cref="Rim"/>), the point a flyout
/// opens at (<see cref="ShieldCentre"/>, <see cref="ShieldPoint"/>), and the
/// scrub preview's box (<see cref="PreviewBox"/>). The wheel's own coordinates
/// (the <c>Half</c>-based canvas the marks are laid out in) are the UNSCALED
/// ones; <see cref="ShieldPoint"/> is the only place that turns one into the
/// other.</para>
/// </summary>
public static class DialReach
{
    /// <summary>The popped rim's radius at this scale, in host DIP: the shield's
    /// radius, <c>ToolWheel.Bounds</c>' half-width, and the clearance the colour
    /// wheel keeps its hub chrome outside.</summary>
    public static double Rim(double popOut, double scale) => popOut * scale;

    /// <summary>The shield's centre in the SHIELD's own coordinates (its origin is
    /// its top-left corner, and it is <c>2 x Rim</c> across): where a flyout
    /// aimed at the dial's middle opens.</summary>
    public static (double X, double Y) ShieldCentre(double popOut, double scale)
    {
        double r = Rim(popOut, scale);
        return (r, r);
    }

    /// <summary>A point in the WHEEL's unscaled canvas (origin at its top-left,
    /// the dial's centre at <paramref name="half"/>, <paramref name="half"/>) in
    /// the SHIELD's coordinates. The wheel is drawn scaled about its centre, so a
    /// mark that is <c>d</c> from the centre in the canvas is <c>d x scale</c>
    /// from it on screen; the shield's centre is <c>popOut x scale</c> from its
    /// corner.</summary>
    public static (double X, double Y) ShieldPoint(double popOut, double half, double scale, double wheelX, double wheelY) =>
        (scale * (wheelX - (half - popOut)), scale * (wheelY - (half - popOut)));

    /// <summary>The same point in HOST coordinates, derived the other way round:
    /// from the dial's centre and the wheel's own render transform (a scale about
    /// its centre). This is what is seen on screen; <see cref="ShieldPoint"/> laid
    /// from the shield's corner (<c>centre - Rim</c>) must land exactly here.</summary>
    public static (double X, double Y) HostPoint(double centreX, double centreY, double half, double scale, double wheelX, double wheelY) =>
        (centreX + (wheelX - half) * scale, centreY + (wheelY - half) * scale);

    /// <summary>A7 (screen run, d321298): where a flyout aimed at the dial's dot is anchored, given the
    /// point the layout maths puts the dot at (<paramref name="mx"/>, <paramref name="my"/>) and the point the
    /// dot's own element is drawn at (<paramref name="ex"/>, <paramref name="ey"/>), both in root DIP. The
    /// drawn dot wins whenever the two differ by at least <see cref="DotAgree"/> and by less than
    /// <see cref="DotStale"/> (further apart than that is a layout pass that has not run yet, not the
    /// dot); within <see cref="DotAgree"/> the maths stays, so a dial that already agrees is not touched.</summary>
    public static (double X, double Y) DotAnchor(double mx, double my, double ex, double ey)
    {
        double d = Math.Sqrt((ex - mx) * (ex - mx) + (ey - my) * (ey - my));
        return (d >= DotAgree && d < DotStale) ? (ex, ey) : (mx, my);
    }
    public const double DotAgree = 0.25;
    public const double DotStale = 40;

    /// <summary>A7 (screen run, d321298): how far a MenuFlyout that opened with its
    /// top-left corner on the dial's centre (<c>ShowAt(shield, point)</c> is a
    /// context-menu anchor and ignores Placement) must move sideways to hang
    /// CENTRED on it. <paramref name="left"/> and <paramref name="width"/> are the
    /// menu's measured left edge and width, <paramref name="centreX"/> the dial's
    /// centre, all in the same (root) coordinates; the result keeps the menu inside
    /// the window (<paramref name="windowW"/>, infinity for none) - a menu that
    /// cannot be centred without leaving the window is held against its edge. The
    /// screen run measured the Mouse-mode and Shape menus 81 and 86 DIP right of the
    /// dot at every size; the spec is 12.</summary>
    public static double MenuShift(double left, double width, double centreX, double windowW)
    {
        double want = centreX - width / 2;
        if (windowW > width) want = Math.Clamp(want, 0, windowW - width);
        return want - left;
    }

    /// <summary>The scrub preview's box at this scale: the 420 DIP square the
    /// hollow circle is drawn in, kept the same proportion to the dial it hoops.
    /// (The pen's own width inside it stays life size.)</summary>
    public static double PreviewBox(double box, double scale) => box * scale;
}
