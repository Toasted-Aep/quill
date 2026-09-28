namespace Quill.Controls;

/// <summary>
/// §59.3 (TODO 8.24): WHO A MOUSE-WHEEL NOTCH OVER A HORIZONTAL STRIP BELONGS
/// TO - the strip, or the panel the strip sits in.
///
/// <para><b>Pure on purpose.</b> No WinUI, no Win2D: <see cref="StripScroll"/>
/// reads the pointer and calls this, and <c>tools/PlacementProof</c> links this
/// file and checks the same decision the app makes.</para>
///
/// <para><b>The two rulings it carries.</b> §10.5 item 25 asked that "a vertical
/// mouse wheel over a horizontally-scrolling strip must scroll it horizontally",
/// and <see cref="StripScroll"/> did that for every strip. Screen run 26 then
/// found the cost in Settings &gt; Workspace: the Background and Grid carousels
/// cover most of the panel, so over most of it the wheel moved a carousel and
/// the panel could not be wheeled down to Restore Defaults. TODO 8.24's answer
/// is that <b>the wheel scrolls the panel unless the carousel itself is being
/// scrolled sideways</b> - a horizontal (tilt / trackpad) wheel, or Shift with
/// the wheel. That is <paramref name="verticalWheelMovesStrip"/> = false, and
/// Settings is the only caller that passes it. The Brushes and Objects strips
/// keep item 25's behaviour, because nothing has been reported against them and
/// item 25 named them.</para>
/// </summary>
public static class WheelRoute
{
    /// <summary>Wheel notches are 120 units.</summary>
    public const double NotchUnits = 120;

    /// <summary>The horizontal offset the strip should move to for this notch,
    /// or null when the notch is not the strip's - in which case the caller
    /// must leave the event unhandled so the panel behind scrolls.</summary>
    /// <param name="span">ExtentWidth - ViewportWidth: how far the strip can travel.</param>
    /// <param name="offset">The strip's current HorizontalOffset.</param>
    /// <param name="wheelDelta">MouseWheelDelta, in wheel units (120 per notch).</param>
    /// <param name="horizontalWheel">True for a tilt wheel or a trackpad's sideways swipe.</param>
    /// <param name="shift">True while Shift is held.</param>
    /// <param name="verticalWheelMovesStrip">§10.5 item 25's behaviour (true) or
    /// TODO 8.24's (false).</param>
    /// <param name="perNotch">DIPs one notch moves the strip.</param>
    public static double? StripTarget(double span, double offset, int wheelDelta, bool horizontalWheel,
                                      bool shift, bool verticalWheelMovesStrip, double perNotch)
    {
        if (span <= 0.5) return null;                    // nothing to scroll: the panel's
        bool sideways = horizontalWheel || shift || verticalWheelMovesStrip;
        if (!sideways) return null;                      // 8.24: a plain wheel is the panel's

        double notches = wheelDelta / NotchUnits;
        // A horizontal wheel already means sideways and keeps its own sign; a
        // vertical one (plain under item 25, or with Shift) is re-aimed so that
        // wheel-down moves the strip toward its end.
        double target = offset + (horizontalWheel ? notches : -notches) * perNotch;
        target = System.Math.Clamp(target, 0, span);
        if (System.Math.Abs(target - offset) < 0.5) return null;   // at the end: let it go
        return target;
    }

    // =====================================================================
    // §59.13 (TODO 8.24, screen run 27): "leave it unhandled" was not enough.
    // Round 1 left a plain wheel unhandled over a Settings carousel and relied
    // on it reaching the panel. On screen it never did: the carousel is itself
    // a ScrollViewer, and a ScrollViewer that can only scroll sideways takes a
    // vertical wheel and scrolls sideways with it (5 notches: carousel 0 ->
    // 56.5, panel 0 -> 0, on all three papers). So the notch is now TAKEN
    // before the carousel's own ScrollViewer sees it - on the strip's content,
    // which the event reaches first - and the PANEL is scrolled by it here.
    // =====================================================================

    /// <summary>DIPs one wheel notch scrolls the Settings panel when Quill
    /// scrolls it on the carousel's behalf. Three lines of about 16 DIP, the
    /// Windows default; not measured against WinUI's own step.</summary>
    public const double PanelPerNotch = 48;

    /// <summary>Whether a notch over a strip belongs to the panel behind it: a
    /// plain vertical wheel over a strip that does not take it (Settings).</summary>
    public static bool PanelTakes(bool horizontalWheel, bool shift, bool verticalWheelMovesStrip)
        => !verticalWheelMovesStrip && !horizontalWheel && !shift;

    /// <summary>The panel's new vertical offset for this notch, or null when it
    /// cannot move (nothing to scroll, or already at that end). Wheel down
    /// (negative delta) scrolls toward the end.</summary>
    /// <param name="scrollable">The panel's ScrollableHeight.</param>
    /// <param name="offset">The panel's VerticalOffset.</param>
    public static double? PanelTarget(double scrollable, double offset, int wheelDelta, double perNotch)
    {
        if (scrollable <= 0.5) return null;
        double target = System.Math.Clamp(offset - wheelDelta / NotchUnits * perNotch, 0, scrollable);
        if (System.Math.Abs(target - offset) < 0.5) return null;
        return target;
    }

    // =====================================================================
    // §59.28 (TODO 8.24, round 2 review): FAST NOTCHES MUST ADD UP.
    // Round 2 computed each notch from the panel's LIVE VerticalOffset and
    // handed the answer to an ANIMATED ChangeView. A notch that lands while
    // that animation is still running reads an offset the panel has not
    // finished moving from, so it asks for (nearly) the same target again,
    // and five fast notches scroll the panel about one notch. Each notch now
    // starts from the target still in flight, if there is one.
    // =====================================================================

    /// <summary>Where the next notch is measured from: the target of the
    /// animated scroll still in flight, if there is one, else the live offset.
    /// <see cref="StripScroll"/> forgets the pending target when the panel
    /// settles (the ScrollViewer's final <c>ViewChanged</c>) or after
    /// <see cref="PendingLifetimeMs"/>, whichever is first.</summary>
    public static double PanelFrom(double liveOffset, double? pendingTarget) => pendingTarget ?? liveOffset;

    /// <summary>How long a pending target is trusted with no settle event -
    /// far longer than an animated ChangeView takes, short enough that a lost
    /// settle event cannot make a later, unrelated notch jump.</summary>
    public const long PendingLifetimeMs = 1000;
}
