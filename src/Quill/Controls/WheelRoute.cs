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
/// item 25 named them. (Round 8, 59.59: the plain notch over a Settings carousel
/// is then handled by the PANEL's own ScrollViewer; Quill scrolls nothing for it.)</para>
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
    // ROUND 8 (CONCEPTS-REF 59.59, screen run 30 step 4): THE PANEL TAKES A
    // PLAIN NOTCH ITSELF. Rounds 2 to 7 took the notch over the carousel and
    // scrolled the panel FOR it (a Quill-made animated ChangeView, with the
    // target in flight remembered between notches). Three rounds modelled
    // WinUI's animation to make that add up and were wrong three times: run 30
    // (the round 7 build) still lost 40 to 45 per cent of five fast notches
    // (178.6 to 179.7 DIP at 10 ms, 219 to 225 at 20 ms, 267 at 35 ms) where
    // the panel's own wheel gave 324.0 at every gap. Quill no longer scrolls
    // the panel at all. The strip stands aside for a plain notch
    // (StripScroll.StandAside: its horizontal scroll mode is switched off for
    // the notch, so its ScrollViewer does not take the notch and turn it
    // sideways) and the notch reaches the panel's own ScrollViewer - the code
    // that gave 324.0 - unhandled. What this file still decides is only WHO
    // the notch belongs to (PanelTakes) and where a notch that belongs to the
    // strip moves it (StripTarget). Removed with the forwarding: PanelStep,
    // PanelTarget, PanelFrom, ForgetPending and their constants.
    // =====================================================================

    /// <summary>Whether a notch over a strip belongs to the panel behind it: a
    /// plain vertical wheel over a strip that does not take it (Settings). For
    /// such a notch Quill does NOTHING to the panel - the strip stands aside and
    /// the panel's own ScrollViewer scrolls (ROUND 8, 59.59). A Shift+wheel or a
    /// tilt (horizontal) wheel is the strip's: <see cref="StripTarget"/>.</summary>
    public static bool PanelTakes(bool horizontalWheel, bool shift, bool verticalWheelMovesStrip)
        => !verticalWheelMovesStrip && !horizontalWheel && !shift;
}
