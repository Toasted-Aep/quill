using Quill.Helpers;
using Quill.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Quill.Controls;

/// <summary>
/// The Concepts-style widget vocabulary shared by the two floating bars
/// (<see cref="ChromeBars"/>) and the export pane (<see cref="ExportWindow"/>):
/// the liquid-glass bar shell, the icon button, the pill chip, the circular
/// format button with its sub-label, and the <c>#78a19c</c> toggle slider the
/// spec names by hex (UI-SPEC-V3 C / J).
///
/// <para>It exists so the two surfaces cannot drift: a chip in the export pane
/// and a chip in the precision panel are the same code, and every mark comes
/// from <see cref="Icons"/> — never a glyph font, never an emoji.</para>
///
/// <para>Colours are captured at BUILD time, exactly like the rest of Quill's
/// code-built surfaces, and every repaint replaces the brush rather than poking
/// a live one (WinUI caches GradientStop mutations).</para>
/// </summary>
internal static class ChromeUi
{
    // =====================================================================
    // PALETTE. Every colour the bars and the export pane use is named here so
    // the measured-reference pass (docs/CONCEPTS-UI-REFERENCE.md) has exactly
    // one place to true them up.
    // =====================================================================

    /// <summary>The toggle-slider "on" colour, named by the spec.</summary>
    public static readonly Color ToggleOn = Color.FromArgb(0xFF, 0x78, 0xA1, 0x9C);
    /// <summary>76.5: the same colour as Concepts draws it on a dark page.</summary>
    public static readonly Color ToggleOnDark = Color.FromArgb(0xFF, 0x49, 0x6C, 0x6E);
    /// <summary>The primary action colour, named by the spec.</summary>
    public static readonly Color Primary = Color.FromArgb(0xFF, 0x32, 0x82, 0xAA);

    /// <summary>Alpha of a floating bar's plate. The bars float over the PAGE,
    /// not over the app's own surface, and the app's ink colour follows the APP
    /// theme - so a dark-themed Quill showing a light ivory page paints
    /// near-white marks onto near-white paper. The plate therefore has to be
    /// opaque enough to establish its own ground, exactly as the radial dial's
    /// plate does (the dial uses 0xF2 for the same reason). Anything much below
    /// this and the bar's contents stop being legible on a light page.</summary>
    private const byte PlateAlpha = 0xEE;

    /// <summary>The status bar's one rule: 1 x 16 DIP between the gallery icon
    /// and the page name, LEFT CLUSTER ONLY. Twice the weight of a plain
    /// hairline, so it still reads as a deliberate rule rather than a seam.</summary>
    public static Color BarDivider => PageTheme.WithAlpha(Ink, 0x66);

    // =====================================================================
    // Theme reads — ONE source, and it is the PAGE.
    //
    // This used to be a FrameworkElement whose ActualTheme answered every
    // question, i.e. a two-state light/dark switch. That cannot express the
    // thing the reference actually does (CONCEPTS-REF §0/§6/§7): a blue page
    // gives BLUE chrome and a kraft page gives BROWN chrome, and light/dark is
    // only a consequence of the ground's luminance. So every colour below is
    // now a view onto PageTheme, which MainWindow points at the active page.
    //
    // Widgets built from these still capture their colours at BUILD time, so a
    // surface that wants to follow the page subscribes to PageTheme.Changed and
    // rebuilds - exactly as it used to subscribe to ActualThemeChanged.
    // =====================================================================

    public static bool IsDark => OnBare ? PageTheme.BareIsDark : OnPane ? PageTheme.PaneIsDark : PageTheme.IsDark;

    // =====================================================================
    // §59.27: THE PANE SCOPE (it was 2.1's ON-PAGE scope).
    //
    // Every factory below inks itself from Ink / Dim / Hairline / Wash, and for
    // the floating bars those are right: a bar's plate is PageTheme.Surface at
    // PlateAlpha, so its marks stand on a shell-derived ground and take a
    // shell-derived ink. §27 checked exactly that and left them alone.
    //
    // CanvasPane is the consumer that needs different ones. 2.1 built it BARE -
    // no background, on a measured reference - so its marks stood on the PAPER
    // and this scope handed out the page's ink (PageTheme.OnPage). That left
    // the page's own drawing running through the pane's words, and on
    // Blueprint and Brown Paper no chrome ink reaches 4.5:1 bare. The owner's
    // ruling of 2026-09-28 gives every pane an OPAQUE plate in the panel colour,
    // so the scope now hands out the PANE's tokens (PageTheme.PaneInk /
    // PaneCaption / PaneRule / PaneIsDark), each resolved against
    // PageTheme.PaneFill and held to 4.5:1 (tools/PanelProof section 15).
    //
    // A SCOPE rather than a parameter on sixty factories, and rather than a
    // second copy of ChromeUi: these widgets already capture their colours at
    // BUILD time (see the note above), so "which ground is this being built
    // over" is answerable exactly when it is needed and nowhere else. The scope
    // is opened around a pane's build and closed after it; nothing else in the
    // app sees a different colour than it did before.
    //
    // Depth-counted, not a bool: a pane's build calls factories that call
    // factories, and a nested scope that closed the outer one on exit would
    // hand the rest of the panel the shell's ink again.
    // =====================================================================
    private static int _onPaneDepth;
    private static int _onBareDepth;

    /// <summary>True while a pane (on its plate) is being built.</summary>
    public static bool OnPane => _onPaneDepth > 0;

    /// <summary>Opens the pane scope for the duration of a build. Always use it
    /// with <c>using</c>: an exception inside a panel's build is caught by
    /// <see cref="Quill.Controls.CanvasPane.Rebuild"/>, and a scope leaked past
    /// it would re-ink the whole app.</summary>
    public static IDisposable PaneInk() => new PaneInkScope();

    /// <summary>§76.4: the pane scope of a column with no plate: the same factories,
    /// inked for the page's own colour.</summary>
    public static IDisposable BareInk() => new PaneInkScope(bare: true);

    private static bool OnBare => _onBareDepth > 0;

    private sealed class PaneInkScope : IDisposable
    {
        private readonly bool _bare;
        public PaneInkScope(bool bare = false) { _bare = bare; _onPaneDepth++; if (bare) _onBareDepth++; }
        public void Dispose()
        {
            if (_onPaneDepth > 0) _onPaneDepth--;
            if (_bare && _onBareDepth > 0) _onBareDepth--;
        }
    }

    public static Color Ink => OnBare ? PageTheme.BareInk : OnPane ? PageTheme.PaneInk : PageTheme.OnSurface;

    public static Color Dim => OnBare ? PageTheme.BareCaption : OnPane ? PageTheme.PaneCaption : PageTheme.OnSurfaceMuted;

    public static Color Hairline => OnBare ? PageTheme.BareRule : OnPane ? PageTheme.PaneRule : PageTheme.Outline;

    /// <summary>A mark that is there and not in use.</summary>
    public static Color Muted => OnBare ? PageTheme.BareMuted : OnPane ? PageTheme.PaneMuted : PageTheme.OnSurfaceMuted;

    /// <summary>What a pane's marks stand on: its plate, or the page's own colour.</summary>
    public static Color Ground => OnBare ? PageTheme.BareFill : PageTheme.PaneFill;

    /// <summary>A translucent wash of the ink, for chip and swatch fills that
    /// have to sit on whatever the page happens to be. Alpha, not a mixed
    /// colour, so it works on a blue ground and a kraft one alike.</summary>
    public static Color Wash(byte alpha) => OnBare ? PageTheme.PaneWash(PageTheme.BareInk, PageTheme.BareFill, alpha, PageTheme.TextFloor)
        : OnPane ? PageTheme.PaneWash(alpha) : PageTheme.WithAlpha(Ink, alpha);

    public static Color Accent => PageTheme.Accent;

    /// <summary>§59.44 (round 6, screen run 29 E3): puts the pane's own track
    /// brushes on a stock Slider that stands on a pane's plate, through the
    /// control's own resources (the template's <c>SliderTrackFill</c> and
    /// <c>SliderTrackValueFill</c> and their pointer states, and the thumb).
    /// The empty part is <see cref="PageTheme.PaneSliderRail"/> and the filled
    /// part and thumb <see cref="PageTheme.PaneSliderFill"/>, each at least 3:1
    /// on the plate; a disabled slider keeps the stock disabled brushes. Call it
    /// on every Slider a pane builds.</summary>
    public static Slider PaneSlider(Slider slider)
    {
        foreach (var key in new[] { "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed" })
            slider.Resources[key] = new SolidColorBrush(OnBare ? PageTheme.BareSliderRail : PageTheme.PaneSliderRail);
        foreach (var key in new[]
                 {
                     "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                     "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
                 })
            slider.Resources[key] = new SolidColorBrush(OnBare ? PageTheme.BareSliderFill : PageTheme.PaneSliderFill);
        return slider;
    }

    /// <summary>Fetches a theme brush by key, or null. Same lookup the settings
    /// window does, kept here so both surfaces read one implementation.</summary>
    public static Brush? Res(string key, bool themed = true)
    {
        try
        {
            if (themed &&
                Application.Current.Resources.ThemeDictionaries.TryGetValue(FloatingWindow.ThemeDictionaryKey, out var d) &&
                d is ResourceDictionary rd && rd.TryGetValue(key, out var v) && v is Brush tb) return tb;
            if (Application.Current.Resources.TryGetValue(key, out var g) && g is Brush gb) return gb;
        }
        catch { }
        return null;
    }

    // =====================================================================
    // Shells
    // =====================================================================

    /// <summary>One liquid-glass panel of a floating bar. The bars are built
    /// from SEVERAL of these with real gaps between them, because the spec's
    /// "transparent divider" is exactly that: the glass stops, the page shows
    /// through, and the glass starts again.</summary>
    public static Border GlassPanel(UIElement content, double radius = 17)
    {
        // A brush-level assignment, never a mutation of a shared one: WinUI
        // caches GradientStop changes, and CardBrushFloat is a SHARED acrylic
        // that ApplyLiquidness re-tints for the whole app.
        // §5: the cluster's plate is Surface - the page's own colour raised one
        // step - not a fixed near-white/near-black. On a Blueprint page it is a
        // pale blue plate, on kraft a pale tan one.
        var plate = PageTheme.WithAlpha(PageTheme.Surface, PlateAlpha);
        return new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(6, 4, 6, 4),
            Background = new SolidColorBrush(plate),
            BorderBrush = Res("GlassEdgeBrush", themed: false) ?? new SolidColorBrush(Hairline),
        };
    }

    /// <summary>A horizontal row for a glass panel.</summary>
    public static StackPanel Row(double spacing = 2) =>
        new() { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };

    // =====================================================================
    // Buttons
    // =====================================================================

    /// <summary>A bar button: an authored vector mark in a transparent square.
    /// <paramref name="stroked"/> picks the stroked factory for the marks that
    /// genuinely ARE a line (the tilt protractor, the chevrons).</summary>
    public static Button IconButton(string geometry, string tip, Action click,
                                    bool stroked = false, double size = 19, double box = 34)
    {
        var art = stroked ? Icons.Stroked(geometry, Ink, size, 1.7) : Icons.Filled(geometry, Ink, size);
        var b = new Button
        {
            Content = art,
            Width = box,
            Height = box,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(box / 2),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(b, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>An icon button that carries a flyout instead of a click.</summary>
    public static Button IconMenuButton(string geometry, string tip, Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase flyout,
                                        bool stroked = false, double size = 19, double box = 34)
    {
        var b = IconButton(geometry, tip, () => { }, stroked, size, box);
        b.Flyout = flyout;
        return b;
    }

    /// <summary>A pill chip — the Region row, the Scale row, the precision
    /// options. Disabled chips keep their place and carry a tooltip saying
    /// why, rather than vanishing or lying.</summary>
    public static Button Chip(string label, bool selected, Action onTap,
                              bool enabled = true, string? tip = null)
    {
        var text = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(enabled ? Ink : Dim),
        };
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(12, 5, 12, 5),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(selected ? 1.4 : 1),
            IsEnabled = enabled,
            Background = new SolidColorBrush(selected ? Wash(0x24) : Colors.Transparent),
            BorderBrush = new SolidColorBrush(selected ? Accent : Hairline),
        };
        if (tip != null) ToolTipService.SetToolTip(b, tip);
        ToolTipService.SetToolTip(b, tip ?? label);
        b.Click += (_, _) => onTap();
        return b;
    }

    /// <summary>76.5: one round option of a window's row, at Concepts' size: 70 DIP on a wash, its
    /// name under it, a ring of the ink when chosen. <paramref name="face"/> stands inside it, and
    /// <paramref name="label"/> is what a screen reader says. A Button, so it takes the keyboard
    /// and a sideways drag of the row never presses it.</summary>
    public static Button CircleOption(FrameworkElement face, string label, string sub, double subSize, bool selected, bool enabled,
                                      string tip, Action onTap)
    {
        const double d = 70;
        face.HorizontalAlignment = HorizontalAlignment.Center;
        face.VerticalAlignment = VerticalAlignment.Center;
        var disc = new Grid { Width = d, Height = d, HorizontalAlignment = HorizontalAlignment.Center };
        disc.Children.Add(new Ellipse
        {
            Fill = new SolidColorBrush(Wash(0x1A)),
            Stroke = new SolidColorBrush(selected ? Ink : Hairline),
            StrokeThickness = selected ? 2 : 1,
        });
        disc.Children.Add(face);
        const double bleed = 6;   // the name may be wider than the circle, into half the gap on each side
        var stack = new StackPanel { Width = d + 2 * bleed, Opacity = enabled ? 1 : 0.35 };
        stack.Children.Add(disc);
        stack.Children.Add(new TextBlock
        {
            Text = sub,
            FontSize = subSize,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            FontWeight = selected ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(selected ? Ink : Dim),
        });
        // the tip hangs on what stays enabled, or an option that cannot be used could not say why
        var b = StripScroll.Bare(stack, selected ? label + ", chosen" : label, () => { if (enabled) onTap(); });
        b.Margin = new Thickness(-bleed, 0, -bleed, 0);
        ToolTipService.SetToolTip(b, tip);
        if (!enabled) b.IsTabStop = false;
        return b;
    }

    // =====================================================================
    // Toggle slider — #78a19c when on (UI-SPEC-V3 C)
    // =====================================================================

    /// <summary>A labelled toggle row: caption on the left, slider on the right.
    /// The slider is authored rather than a ToggleSwitch because the spec pins
    /// its colour, and restyling ToggleSwitch's template for one hex is a far
    /// bigger surface than drawing the pill.</summary>
    public static FrameworkElement ToggleRow(string label, bool on, Action<bool> changed,
                                             bool enabled = true, string? tip = null, double size = 13)
    {
        var grid = new Grid { Padding = new Thickness(0, 5, 0, 5), Background = new SolidColorBrush(Colors.Transparent) };
        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 54, 0),
            Foreground = new SolidColorBrush(enabled ? Dim : Muted),
        });

        // The label rides onto the toggle itself, not only onto this row's Grid.
        // A Grid's own automation peer offers no pattern and is not a Tab stop,
        // so a screen reader lands on the toggle directly - and the toggle is the
        // thing that has to say what it is.
        var slider = Toggle(on, changed, enabled, name: label);
        slider.HorizontalAlignment = HorizontalAlignment.Right;
        grid.Children.Add(slider);
        if (tip != null) ToolTipService.SetToolTip(grid, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, label);
        return grid;
    }

    /// <summary>The bare pill.
    ///
    /// <para><b>Built on a real <see cref="Microsoft.UI.Xaml.Controls.Primitives.ToggleButton"/>
    /// now, not a bare <see cref="Grid"/> with a <c>Tapped</c> handler.</b> A
    /// Grid's automation peer is a plain <c>FrameworkElementAutomationPeer</c>: it
    /// offers no pattern at all, so UIA could read whatever ambient Name this
    /// control carried and had nothing to call to change it and nothing to ask
    /// for its state. That was every row built from this method - the layers
    /// panel, Precision, Comments, the export pane's two checkboxes - not one
    /// panel's defect. (Settings draws a visually similar pill from its own,
    /// separately authored toggle in <c>SettingsWindow.cs</c> — see the note left
    /// there. That copy is NOT touched by this fix and carries the identical
    /// gap.)</para>
    ///
    /// <para><b>One path flips it, not two.</b> <c>ToggleButtonAutomationPeer</c>'s
    /// <c>IToggleProvider.Toggle()</c> calls the control's own <c>OnToggle()</c> -
    /// the exact method a pointer click or a Space/Enter key press already runs -
    /// so an assistive client and the mouse share one code path to the same
    /// <c>IsChecked</c> flip. That is the same discipline §49.1 puts on the
    /// layer-visibility answer this control most often drives: one fact, asked
    /// once, never two ideas of it that could disagree. Because
    /// <c>Checked</c>/<c>Unchecked</c> fire from that one flip regardless of which
    /// of the two reached it, <paramref name="changed"/> below is invoked exactly
    /// where the old <c>Tapped</c> handler used to invoke it - once, with the
    /// state actually reached - and now automation reaches the same call.</para>
    ///
    /// <para><b>The state is real, not shadowed.</b> The old bare pill kept its
    /// own local <c>bool state</c> that WinUI never heard about; a hidden field is
    /// not something automation can read. <c>IsChecked</c> IS the state now, and
    /// <c>ToggleButtonAutomationPeer</c> already raises UIA's
    /// <c>ToggleState</c>-changed event whenever it moves - nothing here raises it
    /// by hand, and nothing here needs to.</para>
    ///
    /// <para>Chrome stays bare: <see cref="ClearToggleChrome"/> neutralises the
    /// stock template's own backgrounds and borders on this one instance -
    /// the same technique <c>MeasurementMenu.StripToggleChrome</c> uses for the
    /// padlock, kept as its own copy here rather than shared so this fix touches
    /// one file - leaving the authored track-and-knob as the only thing drawn.
    /// The template itself is left alone, so the hit-testing, keyboard focus and
    /// automation peer it brings all stay real; only its paint is silenced.
    /// <c>MinWidth</c>/<c>MinHeight</c> are zeroed for the same reason
    /// <c>MeasurementMenu.LockButton</c> zeroes them on its padlock: the stock
    /// style's own minimums are bigger than this 44x24 pill, and <c>Width</c>
    /// alone does not override a minimum.</para>
    ///
    /// <para><b>Not established here:</b> that a real screen reader announces this
    /// correctly. WinUI files cannot be linked into this repo's console harnesses
    /// (see e.g. <c>tools/HandleProof/HandleProof.csproj</c>'s own note on
    /// <c>SelectionChrome.cs</c>), and instantiating a live
    /// <c>ToggleButton</c>/<c>AutomationPeer</c> needs a running WinUI window,
    /// which this fix does not launch. What is established is the framework
    /// contract a real <c>ToggleButton</c> carries, and that this control now
    /// uses one.</para></summary>
    public static FrameworkElement Toggle(bool on, Action<bool> changed, bool enabled = true, string? name = null)
    {
        const double w = 40, h = 28, knob = 23;   // 76.5: Concepts' switch
        const double inset = (h - knob) / 2;
        // taken now: the switch is painted again later, outside the scope it was built in
        Color lit = IsDark ? ToggleOnDark : ToggleOn, off = Over(Muted, Ground, 0x8C);

        var track = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(h / 2),
            IsHitTestVisible = false,
        };
        var dot = new Border
        {
            Width = knob,
            Height = knob,
            CornerRadius = new CornerRadius(knob / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(inset, 0, 0, 0),
            Background = new SolidColorBrush(Colors.White),
            IsHitTestVisible = false,
        };
        var slide = new TranslateTransform();
        dot.RenderTransform = slide;

        // Purely visual - the ToggleButton below is what is hittable, focusable
        // and automatable; this Grid only carries the authored pixels.
        var pill = new Grid { Width = w, Height = h, IsHitTestVisible = false };
        pill.Children.Add(track);
        pill.Children.Add(dot);

        var host = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
        {
            Content = pill,
            Width = w,
            Height = h,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(h / 2),
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsTabStop = true,
            IsEnabled = enabled,
            Opacity = enabled ? 1 : 0.5,
            IsChecked = on,
        };
        ClearToggleChrome(host);
        if (name != null) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(host, name);

        bool moved = false;
        void Paint()
        {
            // brush-level writes only
            bool state = host.IsChecked == true;
            track.Background = new SolidColorBrush(state ? lit : off);
            Slide(slide, state ? w - knob - 2 * inset : 0, moved);
        }
        Paint();
        moved = true;

        // Checked/Unchecked fire from the one place IsChecked actually changes -
        // ToggleButton.OnToggle - so this runs once whether a pointer, a Space
        // key, or an assistive client's IToggleProvider.Toggle() call is what
        // got there. Nothing else in this method ever assigns IsChecked after
        // construction, so there is no external-sync case to guard against here
        // the way MeasurementMenu.PaintLock has to for its padlock.
        host.Checked += (_, _) => { Paint(); changed(true); };
        host.Unchecked += (_, _) => { Paint(); changed(false); };

        return host;
    }

    private static Color Over(Color mark, Color ground, byte alpha) => PageTheme.Over(PageTheme.WithAlpha(mark, alpha), ground);

    /// <summary>The knob's way across: 120 ms, or at once when the switch is first drawn.</summary>
    private static void Slide(TranslateTransform t, double to, bool animate)
    {
        if (!animate) { t.X = to; return; }
        try
        {
            var a = new DoubleAnimation
            {
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(120)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(a, t);
            Storyboard.SetTargetProperty(a, "X");
            var run = new Storyboard();
            run.Children.Add(a);
            run.Completed += (_, _) => { run.Stop(); t.X = to; };
            run.Begin();
        }
        catch { t.X = to; }
    }

    /// <summary>A real ToggleButton (see <see cref="Toggle"/> for why) with nothing of its
    /// own drawn: <paramref name="paint"/> says what it looks like in each state.</summary>
    private static Microsoft.UI.Xaml.Controls.Primitives.ToggleButton Quiet(FrameworkElement face, bool on, bool enabled,
                                                                             Action<bool>? changed, Action<bool> paint, string name)
    {
        var b = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
        {
            Content = face,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            IsEnabled = enabled,
            IsChecked = on,
        };
        ClearToggleChrome(b);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
        paint(on);
        b.Checked += (_, _) => { paint(true); changed?.Invoke(true); };
        b.Unchecked += (_, _) => { paint(false); changed?.Invoke(false); };
        return b;
    }

    /// <summary>§76.4: a mark that is on or off, like a layer's eye. Off, it is struck
    /// through as well as faded, so it never rests on colour alone.</summary>
    public static FrameworkElement MarkToggle(string geometry, bool on, Action<bool> changed, string name, double width, double height)
    {
        var face = new Grid { Width = width, Height = height, Background = new SolidColorBrush(Colors.Transparent) };
        var mark = Icons.Mark(geometry, Muted, 16);
        var strike = Icons.Mark("M5 4 L19 20", Muted, 16, stroked: true, thickness: 1.8);
        foreach (var m in new[] { mark, strike })
        {
            m.HorizontalAlignment = HorizontalAlignment.Center;
            m.VerticalAlignment = VerticalAlignment.Center;
            face.Children.Add(m);
        }
        return Quiet(face, on, true, changed,
            v => { mark.Opacity = v ? 1 : 0.6; strike.Visibility = v ? Visibility.Collapsed : Visibility.Visible; }, name);
    }

    /// <summary>§76.4: Concepts' checkbox line: a small rounded square, filled when on, and a
    /// bold name. <paramref name="on"/> null draws the name alone, in the same place;
    /// <paramref name="changed"/> null is a box that cannot be used.</summary>
    public static FrameworkElement CheckLine(string label, bool? on, Action<bool>? changed, string tip)
    {
        var ink = new SolidColorBrush(on != null && changed == null ? Muted : Ink);
        var face = Row(7);
        face.Height = 32;
        face.Padding = new Thickness(8, 0, 9, 0);
        face.Background = new SolidColorBrush(Colors.Transparent);
        var box = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(3.5),
            BorderThickness = new Thickness(1.6),
            BorderBrush = ink,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = on == null ? 0 : 1,
        };
        face.Children.Add(box);
        var words = Label(label, strong: true);
        words.FontSize = 14;
        words.Foreground = ink;
        face.Children.Add(words);
        FrameworkElement line = on is not { } state ? face
            : Quiet(face, state, changed != null, changed, v => box.Background = v ? ink : null, label);
        ToolTipService.SetToolTip(line, tip);
        return line;
    }

    /// <summary>§76.4: a round picture with its name under it, ringed when chosen.
    /// <paramref name="mark"/> moves the ring: the row it stands in is not rebuilt, because
    /// that takes the focus away and with it the small window the row is in.</summary>
    public static FrameworkElement PictureOption(ImageSource? art, string label, bool on, Action tap, double diameter, out Action<bool> mark)
    {
        var stack = new StackPanel { Spacing = 6 };
        var disc = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Fill = art != null ? new ImageBrush { ImageSource = art, Stretch = Stretch.Fill } : new SolidColorBrush(Wash(0x1E)),
        };
        stack.Children.Add(disc);
        var name = Label(label);
        name.FontSize = 12;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(name);
        Color ink = Ink, dim = Dim, line = Hairline;
        var b = new Button
        {
            Content = stack,
            Padding = new Thickness(2),
            MinWidth = diameter + 4,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        mark = chosen =>
        {
            disc.Stroke = new SolidColorBrush(chosen ? ink : line);
            disc.StrokeThickness = chosen ? 2 : 1;
            name.Foreground = new SolidColorBrush(chosen ? ink : dim);
            name.FontWeight = chosen ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, chosen ? label + ", chosen" : label);
        };
        mark(on);
        b.Click += (_, _) => tap();
        return b;
    }

    /// <summary>§76.4: the presenter of a small window a value opens: the pane's own colour,
    /// square, no edge.</summary>
    public static Style WindowPresenter()
    {
        var s = new Style { TargetType = typeof(FlyoutPresenter) };
        s.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(PageTheme.PaneFill)));
        s.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        s.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(4)));
        s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(20, 16, 20, 20)));
        s.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 640.0));
        s.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, PageTheme.PaneIsDark ? ElementTheme.Dark : ElementTheme.Light));
        return s;
    }

    /// <summary>Neutralises the stock <c>ToggleButton</c>'s own backgrounds and
    /// borders on ONE instance, so the authored track-and-knob pill stays the
    /// only thing drawn while the template - and the hit-testing, keyboard focus
    /// and automation peer it comes with - stays real. Written as resource
    /// overrides rather than a replacement <c>ControlTemplate</c> for the same
    /// reason <c>MeasurementMenu.StripToggleChrome</c> is: a hand-rolled template
    /// would have to re-declare the visual states and the automation surface,
    /// which is exactly the part that must not be got wrong again.</summary>
    private static void ClearToggleChrome(Microsoft.UI.Xaml.Controls.Primitives.ToggleButton b)
    {
        var clear = new SolidColorBrush(Colors.Transparent);
        foreach (var key in new[]
        {
            "ToggleButtonBackground", "ToggleButtonBackgroundPointerOver", "ToggleButtonBackgroundPressed",
            "ToggleButtonBackgroundDisabled", "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver",
            "ToggleButtonBackgroundCheckedPressed", "ToggleButtonBackgroundCheckedDisabled",
            "ToggleButtonBorderBrush", "ToggleButtonBorderBrushPointerOver", "ToggleButtonBorderBrushPressed",
            "ToggleButtonBorderBrushDisabled", "ToggleButtonBorderBrushChecked", "ToggleButtonBorderBrushCheckedPointerOver",
            "ToggleButtonBorderBrushCheckedPressed", "ToggleButtonBorderBrushCheckedDisabled",
        })
        {
            b.Resources[key] = clear;
        }
    }

    // =====================================================================
    // Type + rules
    // =====================================================================
    public static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Ink),
        Margin = new Thickness(0, 10, 0, 0),
    };

    public static TextBlock Caption(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Dim),
        Margin = new Thickness(0, 1, 0, 5),
    };

    public static TextBlock Label(string text, bool strong = false) => new()
    {
        Text = text,
        FontSize = 13,
        FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(Ink),
    };

    public static Border Rule() => new()
    {
        Height = 1,
        Margin = new Thickness(0, 8, 0, 4),
        Background = new SolidColorBrush(Hairline),
    };

    /// <summary>A horizontal strip. Routed through <see cref="StripScroll"/> so
    /// the wheel, the rail and the scroll chaining behave the same here as in the
    /// settings rows, the brush strips and the Objects bands (§10.5 items 24-25).</summary>
    public static ScrollViewer HScroll(UIElement content) => StripScroll.Horizontal(content);

    /// <summary>The blue primary action button the spec pins to #3282aa. 76.5: small, in the corner.
    /// Concepts' own blue is lighter (#389cce), but white words on it reach only 3.1:1.</summary>
    public static Button PrimaryButton(string label, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
            },
            Height = 35,
            MinWidth = 110,
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Primary),
        };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A FlyoutPresenter style with NO background, border, shadow or
    /// padding. The measured reference is unambiguous: Concepts' Layers,
    /// Precision and Objects surfaces are bare text and controls sitting
    /// directly on the canvas - only the title bar and Settings carry chrome.
    /// So the panels these bars open must not be wrapped in a card.</summary>
    public static Style BarePresenter()
    {
        var s = new Style { TargetType = typeof(FlyoutPresenter) };
        s.Setters.Add(new Setter(FlyoutPresenter.BackgroundProperty, new SolidColorBrush(Colors.Transparent)));
        s.Setters.Add(new Setter(FlyoutPresenter.BorderThicknessProperty, new Thickness(0)));
        s.Setters.Add(new Setter(FlyoutPresenter.BorderBrushProperty, new SolidColorBrush(Colors.Transparent)));
        s.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, new Thickness(0)));
        s.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(0)));
        s.Setters.Add(new Setter(Control.IsTabStopProperty, false));
        s.Setters.Add(new Setter(ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled));
        return s;
    }

    /// <summary>A small vector mark for use inside menus and rows.</summary>
    public static FrameworkElement? Mark(string geometry, double size = 16, bool stroked = false) =>
        stroked ? Icons.Stroked(geometry, Ink, size, 1.7) : Icons.Filled(geometry, Ink, size);

    /// <summary>A menu item that carries an authored mark instead of a glyph.</summary>
    public static MenuFlyoutItem MenuItem(string text, string geometry, Action click, bool enabled = true, string? tip = null)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        // §76.2: a PathIcon, as the old app menu's named items had. The IconSourceElement
        // that stood here never showed: a menu row drew no mark at all.
        try { item.Icon = new PathIcon { Data = Icons.Geo(geometry), Width = 24, Height = 24 }; } catch { }
        if (tip != null) ToolTipService.SetToolTip(item, tip);
        item.Click += (_, _) => click();
        return item;
    }
}
