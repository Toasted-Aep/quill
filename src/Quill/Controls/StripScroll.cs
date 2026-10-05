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
/// <item><b>The wheel does nothing.</b> WinUI maps a plain wheel to the VERTICAL
/// axis. On a scroller whose vertical axis is disabled the event is simply
/// passed to the parent, so the page scrolls away underneath a strip the user
/// was trying to move. The handler below re-aims it — and only claims the event
/// while the strip actually has somewhere to go, so a strip that fits keeps
/// scrolling the panel behind it.</item>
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
    /// <see cref="WheelRoute"/>.</para></summary>
    public static ScrollViewer Horizontal(UIElement content, bool verticalWheelMovesStrip = true)
    {
        // §59.13 (TODO 8.24, screen run 27): with verticalWheelMovesStrip false
        // the content rides in a hit-testable catcher. A wheel event starts at
        // the element under the pointer and bubbles up, so the catcher sees a
        // notch BEFORE the strip's own ScrollViewer does - and a plain notch is
        // taken there and given to the panel, before the ScrollViewer can turn
        // it sideways (which is what it did on screen when round 1 merely left
        // the notch unhandled).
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
        var seen = new PlainWheelSeen();
        Attach(sv, verticalWheelMovesStrip, seen);
        catcher?.AddHandler(UIElement.PointerWheelChangedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnPlainWheel(sv, e, seen)),
            handledEventsToo: true);
        return sv;
    }

    /// <summary>§59.13: the timestamp of the last plain notch already given to
    /// the panel by the catcher, so the ScrollViewer-level handler (which runs
    /// after it for the same event) does not scroll the panel a second time.</summary>
    private sealed class PlainWheelSeen { public ulong Stamp = ulong.MaxValue; }

    /// <summary>§59.13: a plain notch over a Settings strip scrolls the panel
    /// the strip sits in, and is marked handled so the strip's ScrollViewer
    /// does not also move sideways. Shift+wheel and a tilt wheel are left alone
    /// for <see cref="OnWheel"/>.</summary>
    private static void OnPlainWheel(ScrollViewer strip, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e, PlainWheelSeen seen)
    {
        try
        {
            var pt = e.GetCurrentPoint(strip);
            var p = pt.Properties;
            bool shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;
            if (!WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip: false)) return;
            seen.Stamp = pt.Timestamp;
            ScrollPanel(strip, p.MouseWheelDelta);
            e.Handled = true;   // the strip never moves on a plain notch, even at the panel's end
        }
        catch { }
    }

    /// <summary>§59.13: scrolls the nearest ancestor ScrollViewer that scrolls
    /// vertically - Settings' own panel scroller - by one wheel delta.
    ///
    /// <para>§59.28: measured from the target of the scroll still in flight
    /// (<see cref="WheelRoute.PanelFrom"/>), not from the live offset, so fast
    /// notches add up instead of re-asking for the target the panel is already
    /// animating to. §59.43 (run 29): the target is forgotten only when the
    /// panel settles AT it (<see cref="WheelRoute.ForgetPending"/>), not on the
    /// final event of an animation this very call interrupted, and a notch is
    /// the panel's own step, <see cref="WheelRoute.PanelStep"/>.</para></summary>
    private static void ScrollPanel(ScrollViewer strip, int wheelDelta)
    {
        DependencyObject? at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(strip);
        while (at != null)
        {
            if (at is ScrollViewer panel && panel.VerticalScrollMode != ScrollMode.Disabled)
            {
                var flight = InFlight(panel);
                double from = WheelRoute.PanelFrom(panel.VerticalOffset, flight.Live());
                double? y = WheelRoute.PanelTarget(panel.ScrollableHeight, from,
                                                    wheelDelta, WheelRoute.PanelStep(panel.ViewportHeight));
                if (y is { } to && panel.ChangeView(null, to, null, false)) flight.Set(to);
                return;
            }
            at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at);
        }
    }

    /// <summary>§59.28: the vertical target a panel is animating to on the
    /// wheel's behalf, or none. One per panel ScrollViewer, made the first time
    /// a notch scrolls it.</summary>
    private sealed class PanelFlight
    {
        private double? _target;
        private long _at;
        public void Set(double target) { _target = target; _at = Environment.TickCount64; }
        public void Clear() => _target = null;
        /// <summary>The target, trusted or not (<see cref="Live"/> adds the age limit).</summary>
        public double? Target => _target;
        /// <summary>Milliseconds since Quill's last <c>ChangeView</c> for it.</summary>
        public long AgeMs => Environment.TickCount64 - _at;
        /// <summary>The target, while it is still trusted.</summary>
        public double? Live() =>
            _target is { } t && Environment.TickCount64 - _at <= WheelRoute.PendingLifetimeMs ? t : null;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, PanelFlight> _flights = new();

    private static PanelFlight InFlight(ScrollViewer panel)
    {
        if (_flights.TryGetValue(panel, out var f)) return f;
        f = new PanelFlight();
        _flights.Add(panel, f);
        // §59.43 (run 29): a final ViewChanged is NOT always the panel settling.
        // ChangeView on a panel that is already animating ends the old animation
        // with a final event of its own, offset mid-way, so clearing on every
        // final event forgot the target on every fast notch. It is forgotten
        // when the panel is AT it, or when the event comes well after Quill's
        // own call with the panel elsewhere (a scrollbar drag, a key).
        panel.ViewChanged += (_, e) =>
        {
            if (e.IsIntermediate || f.Target is not { } target) return;
            if (WheelRoute.ForgetPending(panel.VerticalOffset, target, f.AgeMs)) f.Clear();
        };
        return f;
    }

    /// <summary>Gives an existing scroller the strip behaviour. Idempotent in the
    /// only sense that matters — calling it twice would double the wheel step, so
    /// callers hand it a scroller they own.</summary>
    public static void Attach(ScrollViewer sv, bool verticalWheelMovesStrip = true)
        => Attach(sv, verticalWheelMovesStrip, new PlainWheelSeen());

    private static void Attach(ScrollViewer sv, bool verticalWheelMovesStrip, PlainWheelSeen seen)
    {
        sv.IsHorizontalRailEnabled = true;
        sv.IsVerticalRailEnabled = true;
        sv.IsHorizontalScrollChainingEnabled = false;
        sv.IsVerticalScrollChainingEnabled = true;

        // handledEventsToo: the ScrollViewer template marks the wheel handled on
        // its way past in some states, and a handler that never runs is worse
        // than no handler at all because it looks wired up.
        sv.AddHandler(UIElement.PointerWheelChangedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnWheel(sv, e, verticalWheelMovesStrip, seen)),
            handledEventsToo: true);
    }

    private static void OnWheel(ScrollViewer sv, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e,
                                bool verticalWheelMovesStrip, PlainWheelSeen seen)
    {
        try
        {
            var pt = e.GetCurrentPoint(sv);
            var p = pt.Properties;
            bool shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;
            // §59.13: a plain notch the catcher did NOT see (the pointer was on
            // the ScrollViewer's own template, outside its content) still
            // scrolls the panel from here - after the ScrollViewer has had it,
            // so the strip may have moved too; a notch the catcher saw has
            // already scrolled the panel and is not scrolled twice.
            if (WheelRoute.PanelTakes(p.IsHorizontalMouseWheel, shift, verticalWheelMovesStrip))
            {
                if (pt.Timestamp != seen.Stamp) ScrollPanel(sv, p.MouseWheelDelta);
                e.Handled = true;
                return;
            }
            // §59.3: the decision is WheelRoute's, a pure function the harness
            // links. Null means the notch is not the strip's (the strip fits, or
            // is at that end) and the event is left unhandled. Round 1 relied on
            // that for Settings' plain wheel too; screen run 27 showed the
            // strip's ScrollViewer turns such a notch sideways by itself, which
            // is why a plain notch in Settings is now taken above (§59.13).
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
