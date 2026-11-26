using System;

namespace Quill.Controls;

/// <summary>
/// §60.8 (the owner's ruling of 2026-09-29, "Dial, menus, pen row"): THE MENU
/// TRIANGLE - the pure half, with no WinUI in it, so that
/// <c>tools/MenuMarkProof</c> links this file and checks the very size, shape and
/// visibility rule <see cref="MenuMark"/> draws with.
///
/// <para><b>The ruling.</b> "Every SQUARE button that opens a dropdown menu gets
/// a small right triangle in its bottom-right corner, less saturated /
/// grey-ish (owner's reference pictures: #CBCCCD on white, #26282A on black -
/// about 20% from the button's plate toward its ink, slightly cool). Buttons
/// with no menu get none." Round buttons are out of scope.</para>
///
/// <para><b>What was measured off the two reference pictures</b>
/// (<c>images/1.png</c>, light, 96 x 84 px; <c>2.png</c>, dark, 101 x 83 px; the
/// scripts are <c>scratchpad/ui29/meas2.py</c> and <c>meas4.py</c>). Both show a
/// download glyph (31 x 28 px light, 31 x 27 px dark - the same zoom) with a
/// right triangle below and to its right: the right angle in the BOTTOM-RIGHT,
/// the long edge running from the top-right to the bottom-left, filled flat
/// <c>#CBCCCD</c> on white and <c>#262829</c> on black, 16 x 16 px light and 15 x
/// 15 px dark - so the triangle's leg is 0.5 of the glyph's width in both. The
/// right angle stands 27 to 28 px (a little under one glyph width) beyond the
/// glyph's ink corner each way. Neither picture shows the BUTTON'S edge (the
/// plate is the same colour as the page around it), so the inset and the leg
/// against the button are not measurable from them and are this file's own
/// numbers: see <see cref="LegFraction"/> and <see cref="Inset"/>.</para>
///
/// <para><b>Which buttons.</b> "Square" is decided on the MEASURED size of the
/// live button (<see cref="Qualifies"/>), not on a list of names: a button
/// that opens a menu and is wide (the Zoom drop-down, a text button) gets no
/// triangle, and touch mode's 44 x 42 minimum is still square. *The first round
/// also withheld it from a button under 24 DIP (the notebook panel's Search and
/// Order, about 21 x 20 by arithmetic): that floor was the builders' own. The
/// orchestrator's default 3 (2026-10-07, owner may overrule) gives such a
/// button a SMALLER triangle (<see cref="SmallLeg"/>, <see cref="SmallInset"/>)
/// so every square menu button carries the cue; only a button under
/// <see cref="MinSide"/> has none.* The list
/// of buttons that CARRY the mark is <c>MainWindow.AttachMenuMarks</c> plus the
/// two code-built bars; <c>tools/MenuMarkProof</c> section 3 enumerates every
/// flyout-owning button in the source and fails on one that is neither marked
/// nor excluded with a reason.</para>
/// </summary>
public static class MenuMarkModel
{
    /// <summary>A button whose shorter side is under this carries no triangle.
    /// *Was 16: the screen run (d321298) measured the notebook panel's Search and
    /// Order at 19 x 15 DIP, under it, and they showed none. Orchestrator default
    /// 12 (2026-10-29, owner may overrule): every button that opens a menu
    /// carries the cue unless it is round; the leg is sized to the button and to
    /// its glyph (<see cref="LegFor"/>), so 12 only keeps the model from drawing
    /// into a button that cannot hold even a <see cref="MinShownLeg"/> triangle.*</summary>
    public const double MinSide = 12;

    /// <summary>A button whose shorter side is under this is "small": it gets
    /// <see cref="SmallLeg"/> and <see cref="SmallInset"/> instead of the
    /// proportional leg (<see cref="LegFraction"/>, at least
    /// <see cref="MinLeg"/>). 24 is where a 6 DIP leg and a 2 DIP inset stop
    /// meeting a 14 DIP glyph.</summary>
    public const double FullSide = 24;

    /// <summary>The small triangle: a 4 DIP leg, its right angle 1 DIP in. *The
    /// builders' own numbers (default 3 asks only for "a smaller triangle"),
    /// sized so that a 19 x 19 button with a centred 11 DIP glyph - the least
    /// Search and Order can be - still clears the glyph's ink box by 2 DIP of
    /// summed offset; the screen run measures the real button.*</summary>
    public const double SmallLeg = 4;
    public const double SmallInset = 1;

    /// <summary>"Square" is a button no more than this much longer than it is
    /// high (or the other way round). The app's own icon buttons run from 1.00
    /// (30 x 30, the 34 DIP plate) through 1.13 (the 34 x 30 Shape button) and
    /// 1.19 (the 38 x 32 gallery buttons and Settings' ellipsis) - all square
    /// as the owner means it; the Zoom drop-down (about 2.4) and the text
    /// buttons are not.</summary>
    public const double MaxAspect = 1.6;

    /// <summary>The least leg that is drawn at all, and the room kept between the
    /// triangle and the glyph's ink box, both in DIP (the room as a sum of the two
    /// offsets, 0.7 DIP as a plain distance). *The builders' own numbers.* A
    /// button whose glyph leaves less room than <see cref="MinShownLeg"/> plus
    /// <see cref="GlyphGap"/> shows no triangle rather than one on the glyph.</summary>
    public const double MinShownLeg = 3;
    public const double GlyphGap = 1;

    /// <summary>The leg as a fraction of the button's shorter side, then held to
    /// <see cref="MinLeg"/>..<see cref="MaxLeg"/>: 7 DIP on the top bar's 30 DIP
    /// button, 8 on the 34 DIP plate, 10 on a 42 DIP touch target. In the
    /// reference the leg is half the glyph's width; against a 16 DIP glyph that
    /// is 8, and 7 is the largest leg that still leaves the 30 DIP button's
    /// FontIcons (ink 14 DIP) 5 DIP of clearance (<see cref="GlyphClearance"/>,
    /// tools/MenuMarkProof section 2).</summary>
    public const double LegFraction = 0.23;
    public const double MinLeg = 6;
    public const double MaxLeg = 10;

    /// <summary>The right angle's distance from the button's own edges, both
    /// ways. The top bar's buttons have a 6 DIP corner radius, whose centre is 6
    /// DIP in from both edges; a point 2 DIP in from both edges is 5.66 DIP from
    /// that centre, inside the arc by 0.34, so the right angle never pokes past
    /// the rounded corner.</summary>
    public const double Inset = 2;

    /// <summary>Is a button of this measured size one that carries the
    /// triangle? Square-ish and not tiny. A zero or unmeasured size (a button
    /// not laid out yet) is not.</summary>
    public static bool Qualifies(double w, double h)
    {
        if (double.IsNaN(w) || double.IsNaN(h) || double.IsInfinity(w) || double.IsInfinity(h)) return false;
        if (w <= 0 || h <= 0) return false;
        double lo = Math.Min(w, h), hi = Math.Max(w, h);
        return lo >= MinSide && hi / lo <= MaxAspect;
    }

    /// <summary>The triangle's leg, in DIP, for a button of this measured size:
    /// <see cref="SmallLeg"/> on a small button, otherwise the proportional leg.</summary>
    public static double Leg(double w, double h) =>
        Math.Min(w, h) < FullSide
            ? SmallLeg
            : Math.Clamp(Math.Round(Math.Min(w, h) * LegFraction, MidpointRounding.AwayFromZero), MinLeg, MaxLeg);

    /// <summary>How far in from the button's edges the right angle stands:
    /// <see cref="SmallInset"/> on a small button, otherwise <see cref="Inset"/>.</summary>
    public static double InsetOf(double w, double h) => Math.Min(w, h) < FullSide ? SmallInset : Inset;

    /// <summary>B1(c), the screen run (d321298): the leg for a button whose glyph's
    /// ink box ends at (<paramref name="inkRight"/>, <paramref name="inkBottom"/>),
    /// in the button's own coordinates: the size's leg (<see cref="Leg"/>), cut
    /// back to the room the glyph leaves (to half a DIP, keeping
    /// <see cref="GlyphGap"/>), or 0 when that is under <see cref="MinShownLeg"/>.
    /// An unmeasured glyph (NaN: not laid out yet) keeps the size's leg. The
    /// triangle can therefore never touch the glyph the run found it touching
    /// (0.5 DIP on Export, Page settings and the ellipsis).</summary>
    public static double LegFor(double w, double h, double inkRight, double inkBottom)
    {
        double leg = Leg(w, h);
        if (double.IsNaN(inkRight) || double.IsNaN(inkBottom)) return leg;
        double inset = InsetOf(w, h);
        double room = (w - inset - inkRight) + (h - inset - inkBottom) - GlyphGap;
        double fit = Math.Min(leg, Math.Floor(room * 2) / 2);
        return fit >= MinShownLeg ? fit : 0;
    }

    /// <summary>The bottom-right of a glyph's ink box from the box its element
    /// occupies (<paramref name="left"/>, <paramref name="top"/>,
    /// <paramref name="w"/> x <paramref name="h"/>, in the button's coordinates).
    /// A text glyph or font icon draws a square about as wide as its box is wide,
    /// centred in a taller line box (<paramref name="glyphInBox"/>); a picture, a
    /// path or a coloured plate fills its box.</summary>
    public static (double Right, double Bottom) InkCorner(double left, double top, double w, double h, bool glyphInBox)
    {
        if (!glyphInBox) return (left + w, top + h);
        double side = Math.Min(w, h);
        return (left + (w + side) / 2, top + (h + side) / 2);
    }

    /// <summary>How far in from the button's OUTER corner the right angle stands,
    /// given the border that is already between that corner and the content
    /// the triangle is laid out in (never negative).</summary>
    public static double MarginFor(double inset, double border) => Math.Max(0, inset - border);

    /// <summary>The three corners in the triangle's own leg x leg box, origin
    /// top-left: the right angle is at the BOTTOM-RIGHT (<c>leg, leg</c>), the
    /// long edge runs from the top-right to the bottom-left. This is the shape
    /// in both reference pictures.</summary>
    public static (double X, double Y)[] Corners(double leg) =>
        new[] { (leg, 0.0), (leg, leg), (0.0, leg) };

    /// <summary>How clear of the triangle the glyph's INK box is, in DIP of
    /// leg: the triangle covers every point whose summed distance to its right
    /// angle's two edges is at most <c>leg</c>, so for the ink box's bottom-right
    /// corner (<paramref name="inkRight"/>, <paramref name="inkBottom"/>, in the
    /// button's own coordinates; <paramref name="w"/> x <paramref name="h"/> is
    /// the button) this returns that corner's summed distance minus the leg.
    /// Positive means the triangle and the ink box do not meet; divide by the
    /// square root of two for the plain distance from the long edge.</summary>
    public static double GlyphClearance(double w, double h, double inkRight, double inkBottom)
    {
        double leg = Leg(w, h), inset = InsetOf(w, h);
        // the right angle sits at (w - inset, h - inset); a point (x, y) is inside
        // the triangle when (w-inset-x) + (h-inset-y) <= leg, x and y both inside it
        double sum = (w - inset - inkRight) + (h - inset - inkBottom);
        return sum - leg;
    }

    /// <summary>The triangle inside a 34 DIP square plate that stands in a
    /// 42 DIP hit target (the two code-built chrome bars, §17.2 / §17.18.2): the
    /// margin from the TARGET's right and bottom edges, so the right angle lands
    /// <see cref="Inset"/> inside the PLATE's corner and not the target's.</summary>
    public static double PlateMargin(double target, double plate) => (target - plate) / 2 + Inset;
}
