using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Quill.Controls;

/// <summary>
/// The one implementation of a HORIZONTALLY SCROLLING STRIP, shared by every
/// surface that has one: the settings swatch and unit rows, the Brushes panel's
/// Basics and Tools strips, and the Objects library's per-pack bands.
///
/// <para><b>Why it exists.</b> CONCEPTS-REF-2026-08-07 §10.5 item 25 — "a
/// vertical mouse wheel over a horizontally-scrolling strip must scroll it
/// horizontally ... swatches, units, brushes, objects" — is one behaviour asked
/// for on four surfaces, and item 24's "Objects library glitches when scrolled
/// sideways" is a second. Both are properties of the STRIP, not of any one
/// panel, so they are fixed once here rather than four times badly.</para>
///
/// <para><b>What a bare ScrollViewer gets wrong.</b> Three things, all of which
/// bite only when the strip is nested inside the floating window's own vertical
/// scroller, which is exactly where all four of these live:</para>
/// <list type="number">
/// <item><b>The wheel is not reliably the strip's.</b> WinUI maps a plain wheel to
/// the VERTICAL axis. Round 1 assumed that a scroller whose vertical axis is
/// disabled passes such a notch to its parent; screen run 27 showed it does NOT -
/// it turns the notch sideways itself and the parent never sees it (so a notch
/// meant for the panel moved the strip instead, which is why a plain notch over a
/// Settings carousel is stood aside for, <see cref="StandAside"/>). The handler
/// below re-aims the notches that ARE the strip's (Shift+wheel, a tilt wheel, a
/// strip that takes the plain wheel) with <c>ChangeView</c>, and only claims the
/// event while the strip actually has somewhere to go, so a strip that fits keeps
/// scrolling the panel behind it. WheelRoute decides who owns a notch.</item>
/// <item><b>Scroll chaining.</b> With chaining left on, a horizontal fling that
/// reaches the end of the strip is handed to the ancestor scroller, which lurches
/// the whole panel sideways-then-vertically. Horizontal chaining is turned off;
/// vertical chaining stays ON, so a vertical drag STARTED on the strip still
/// scrolls the panel, which is what a reader expects.</item>
/// <item><b>No rail.</b> Without one, a drag a few degrees off the horizontal is
/// read as a two-axis manipulation and the strip judders.</item>
/// </list>
/// </summary>
internal static class StripScroll
{
    /// <summary>Wheel notches are 120 units; a notch should move a strip by about
    /// one cell rather than by one pixel or by a whole viewport.</summary>
    private const double PerNotch = 88;

    /// <summary>A horizontal strip carrying <paramref name="content"/>.
    ///
    /// <para><paramref name="verticalWheelMovesStrip"/> false is §59.3 / TODO
    /// 8.24's behaviour: a plain vertical wheel is left for the panel behind the
    /// strip, and only a horizontal wheel or Shift+wheel moves the strip. See
    /// <see cref="WheelRoute"/>.</para>
    ///
    /// <para><b>Round 8 (59.59): the panel scrolls the notch, not Quill.</b> With
    /// <paramref name="verticalWheelMovesStrip"/> false the content rides in a
    /// hit-testable catcher. A wheel event starts at the element under the pointer
    /// and bubbles up, so the catcher sees a plain notch BEFORE the strip's own
    /// ScrollViewer does, and stands the strip aside for it
    /// (<see cref="StandAside"/>): the ScrollViewer then has nothing to scroll for
    /// that notch and leaves it unhandled, and it reaches the panel's own
    /// ScrollViewer. Rounds 2 to 7 handled the notch here and scrolled the panel by
    /// a Quill-made animated <c>ChangeView</c>; run 30 showed that still lost
    /// fast notches (178.6 to 267 DIP of the panel's own 324.0). Nothing here
    /// scrolls the panel any more.</para></summary>
    public static ScrollViewer Horizontal(UIElement content, bool verticalWheelMovesStrip = true)
    {
        UIElement inner = content;
        Border? catcher = null;
        if (!verticalWheelMovesStrip)
        {
            catcher = new Border
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = content,
            };
            inner = catcher;
        }
        var sv = new ScrollViewer
        {
            Content = inner,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Attach(sv, verticalWheelMovesStrip);
        catcher?.AddHandler(UIElement.PointerWheelChangedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnPlainWheel(sv, e)),
            handledEventsToo: true);
        return sv;
    }

    /// <summary>Round 8 (59.59): a plain notch over a Settings strip is the
    /// panel's. The catcher sees it before the strip's ScrollViewer and stands
    /// the strip aside for it; the event is NOT marked handled, so it goes on to
    /// the ScrollViewer (which has nothing to scroll now) and the panel's own
    /// ScrollViewer. Shift+wheel and a tilt wheel are left alone for
    /// <see cref="OnWheel"/>.</summary>
    private static void OnPlainWheel(ScrollViewer strip, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        try
        {
            var p = e.GetCurrentPoint(strip).Properties;
            bool shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;
            if (!WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip: false)) return;
            StandAside(strip);
        }
        catch { }
    }

    /// <summary>Round 8 (59.59): the strip's ScrollViewer can only scroll
    /// sideways (its vertical axis is disabled), and run 27 showed that such a
    /// ScrollViewer takes a vertical wheel and turns it sideways instead of
    /// leaving it to its parent. Its horizontal scroll mode is switched off for
    /// the notch and restored on the next dispatcher turn: with no axis to
    /// scroll it leaves the notch unhandled for the panel. A touch or pen drag
    /// of the strip is a manipulation, not a notch, and is back to normal
    /// before one can start. Shift+wheel and tilt never come here
    /// (<see cref="OnWheel"/> moves the strip itself with <c>ChangeView</c>).
    /// WHETHER the ScrollViewer really leaves the notch alone with its mode off,
    /// and whether the panel's own wheel then scrolls it as far as it does
    /// without a carousel, is the screen's to confirm (59.62).</summary>
    private static void StandAside(ScrollViewer strip)
    {
        strip.HorizontalScrollMode = ScrollMode.Disabled;
        strip.DispatcherQueue.TryEnqueue(() => strip.HorizontalScrollMode = ScrollMode.Auto);
    }

    /// <summary>Gives an existing scroller the strip behaviour. Idempotent in the
    /// only sense that matters — calling it twice would double the wheel step, so
    /// callers hand it a scroller they own.</summary>
    public static void Attach(ScrollViewer sv, bool verticalWheelMovesStrip = true)
    {
        sv.IsHorizontalRailEnabled = true;
        sv.IsVerticalRailEnabled = true;
        sv.IsHorizontalScrollChainingEnabled = false;
        sv.IsVerticalScrollChainingEnabled = true;

        // handledEventsToo: the ScrollViewer template marks the wheel handled on
        // its way past in some states, and a handler that never runs is worse
        // than no handler at all because it looks wired up.
        sv.AddHandler(UIElement.PointerWheelChangedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnWheel(sv, e, verticalWheelMovesStrip)),
            handledEventsToo: true);
    }

    private static void OnWheel(ScrollViewer sv, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e,
                                bool verticalWheelMovesStrip)
    {
        try
        {
            var p = e.GetCurrentPoint(sv).Properties;
            bool shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;
            // Round 8 (59.59): a plain notch over a Settings strip is the PANEL's
            // and is not touched here - the catcher stood the strip aside for it
            // (OnPlainWheel) and the panel's own ScrollViewer scrolls. Quill no
            // longer scrolls the panel for it, and does not mark it handled.
            if (WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip)) return;
            // §59.3: the decision is WheelRoute's, a pure function the harness
            // links. Null means the notch is not the strip's (the strip fits, or
            // is at that end) and the event is left unhandled.
            double? target = WheelRoute.StripTarget(
                sv.ExtentWidth - sv.ViewportWidth, sv.HorizontalOffset, p.MouseWheelDelta,
                p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip, PerNotch);
            if (target is not { } x) return;

            sv.ChangeView(x, null, null, false);
            e.Handled = true;
        }
        catch { }
    }

    /// <summary>A bare, accessible hit target: a Button stripped of every visual
    /// a Button normally brings, so it still reads as the plain circle / cell the
    /// reference draws.
    ///
    /// <para><b>Why a Button and not a Tapped handler.</b> The option circles in
    /// Settings and the brush cells in the Brushes panel are the panels' primary
    /// controls, and as bare StackPanels with Tapped handlers they had no
    /// keyboard focus, no invoke pattern and no accessible role — unreachable for
    /// a screen reader, and impossible to drive from a test. A Button also gets
    /// the drag-safety for free: when the strip beneath it starts a manipulation
    /// the ScrollViewer takes the pointer capture, the Button loses it, and no
    /// Click is raised — which is the behaviour <see cref="Tap"/> has to
    /// hand-roll for elements that are not Buttons.</para></summary>
    public static Button Bare(UIElement content, string name, Action click, bool enabled = true)
    {
        var b = new Button
        {
            Content = content,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(10),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalAlignment = VerticalAlignment.Top,
            IsEnabled = enabled,
        };
        // bare when it is switched off too: the stock button puts a grey plate behind the circle then
        b.Resources["ButtonBackgroundDisabled"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        b.Click += (_, _) => { try { click(); } catch { } };
        return b;
    }

    /// <summary>A tap that a SCROLL cannot trigger.
    ///
    /// <para>The strips are dragged sideways with a finger or a pen, and a
    /// <c>Tapped</c> handler on a cell inside one fires at the end of a slow drag
    /// — which in the Objects library means a shape lands on the page because the
    /// user scrolled the row (§10.5 item 24). Pointer press/release with a
    /// movement threshold cannot: past the slop it is a scroll and nothing
    /// else.</para></summary>
    public static void Tap(FrameworkElement el, Action action, double slop = 8)
    {
        Point at = default;
        bool armed = false;
        el.PointerPressed += (s, e) =>
        {
            at = e.GetCurrentPoint((UIElement)s).Position;
            armed = true;
        };
        el.PointerCanceled += (_, _) => armed = false;
        el.PointerCaptureLost += (_, _) => armed = false;
        el.PointerReleased += (s, e) =>
        {
            if (!armed) return;
            armed = false;
            var p = e.GetCurrentPoint((UIElement)s).Position;
            double dx = p.X - at.X, dy = p.Y - at.Y;
            if (dx * dx + dy * dy > slop * slop) return;
            try { action(); } catch { }
        };
    }
}
