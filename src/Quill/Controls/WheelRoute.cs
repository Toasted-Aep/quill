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

    /// <summary>§59.43 (round 6, screen run 29 step 2): THE PANEL'S OWN WHEEL
    /// STEP, as a fraction of its viewport's height. Rounds 2 and 3 scrolled 48
    /// DIP a notch - "three lines of about 16 DIP, not measured against WinUI's
    /// own step". Run 29 measured the panel's own wheel (the pointer over its left
    /// margin, no carousel): five notches moved it 324.0 DIP and 324.0 DIP at
    /// 20 ms gaps and 321.9 at 400 ms, 64.8 a notch, at a viewport of 648 DIP
    /// (1296 px at 200 %) - one tenth of the viewport. So a notch that starts over
    /// a carousel now moves the panel as far as one that does not. (Round 6
    /// wrote that run 29's slow trials, 268 to 307 DIP, were a mixture of 48 and
    /// 64.8 notches because the panel scrolls out from under a pointer that
    /// started on a carousel. CORRECTED, round 7: no mixture gives 278.3, which
    /// run 29 saw three times - five notches mixed from 48 and 64.8 end at 240,
    /// 256.8, 273.6, 290.4, 307.2 or 324.0 - and 268 was the rect cross-check of
    /// one of those trials; only 307.4 fits one. What explains the slow trials
    /// is not established.) "One tenth" is an inference from that one viewport
    /// size, not a statement from WinUI; the screen run records the panel's own
    /// step again.</summary>
    public const double PanelNotchFraction = 0.10;

    /// <summary>DIPs one notch moves a panel whose viewport is
    /// <paramref name="viewportHeight"/> tall - <see cref="PanelNotchFraction"/>
    /// of it.</summary>
    public static double PanelStep(double viewportHeight) => viewportHeight * PanelNotchFraction;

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
    /// settle event cannot make a later, unrelated notch jump. Counted from the
    /// LAST notch, which refreshes it.</summary>
    public const long PendingLifetimeMs = 1000;

    // =====================================================================
    // §59.43 (round 6, screen run 29 step 2): ROUND 3's MODEL WAS WRONG ON
    // WINUI. It forgot the pending target on EVERY final ViewChanged, on the
    // reading that a final event means "the panel settled at the target". A
    // ChangeView that supersedes a running animation raises the final
    // ViewChanged of the view it interrupted, with the offset still
    // mid-animation: with notches 20 ms apart every notch's own call made the
    // previous animation end, the pending target was forgotten, and the next
    // notch was measured from the live offset again - five notches moved the
    // panel 134 to 260 DIP where the panel's own wheel moves it 324.0 (run 29).
    // =====================================================================

    /// <summary>How long after Quill's own <c>ChangeView</c> a final
    /// <c>ViewChanged</c> that is NOT at the target is still taken to be the
    /// interrupted animation's own end - a frame or two - rather than someone
    /// else (a scrollbar drag, a key) having moved the panel. <b>NOT MEASURED</b>
    /// (round 7): 120 ms is a margin chosen above "a frame or two", not a figure
    /// from run 29. <c>tools/PlacementProof</c> holds it only between the longest
    /// lag it assumes for the interrupted event (80 ms, an assumption) and the
    /// age of a scrollbar drag's event (140 ms); the screen run records the
    /// events' timing.</summary>
    public const long InterruptEventMs = 120;

    /// <summary>Whether a FINAL <c>ViewChanged</c> forgets the pending target:
    /// when the panel is at it (settled where Quill sent it), or when the event
    /// comes later than <see cref="InterruptEventMs"/> after Quill's last
    /// <c>ChangeView</c> and the panel is somewhere else (the user moved it). A
    /// final event right after Quill's own call, with the panel elsewhere, is
    /// the interrupted animation ending and forgets nothing.</summary>
    public static bool ForgetPending(double liveOffset, double pendingTarget, long msSinceOurChangeView)
        => System.Math.Abs(liveOffset - pendingTarget) < 0.5 || msSinceOurChangeView > InterruptEventMs;
}
