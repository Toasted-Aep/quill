using System;
using Windows.UI;

namespace Quill.Services;

/// <summary>
/// The one place the shell's colours come from.
///
/// Quill's chrome does not have a light theme and a dark theme. It has a theme
/// derived from the PAGE BACKGROUND: a blue page produces blue chrome, a kraft
/// page produces brown chrome, a near-black page produces slate chrome. Light
/// and dark fall out of that as a consequence of the ground's luminance, not as
/// a setting the user picks.
///
/// Every new surface reads these statics. Nothing in new chrome reads
/// Settings.Theme directly - that flag now only chooses whether the derivation
/// runs from the page (ThemeSource = "Page") or from a fixed ground the user
/// pinned (ThemeSource = "Manual").
///
/// Derivation is documented in docs/CONCEPTS-REF-2026-08-07.md section 6, with
/// the five observed Concepts proof points in section 7. Those five cases are
/// the acceptance test: change the maths and they must still come out right.
/// </summary>
public static class PageTheme
{
    /// <summary>The page's ground colour - the paper base, or the flat colour
    /// for Blueprint / Brown Paper / Darkprint. Everything else derives from it.</summary>
    public static Color Ground { get; private set; } = Color.FromArgb(255, 0xFA, 0xFA, 0xFA);

    /// <summary>§27: THE PAGE THE USER IS ACTUALLY DRAWING ON, which is NOT
    /// <see cref="Ground"/>.
    ///
    /// <para>The two are the same colour only when <c>ThemeSource == "Page"</c>,
    /// and that field defaults to <c>"Manual"</c> - so on a default install
    /// <see cref="Ground"/> is a pinned shell colour that knows nothing about
    /// the paper. §24 fixed that for the chrome by reading the page directly at
    /// each call site. <see cref="Panel"/> could not do the same, because a
    /// panel's ground is read from static factories with no page in reach
    /// (<c>BottomMenu.Plate</c> is the plainest case), so the page is published
    /// here instead - once, by <c>MainWindow.PushGround</c>, through
    /// <see cref="SetGrounds"/>.</para>
    ///
    /// <para>Falls back to the shell's ground with no page: the gallery and
    /// startup, where there is no paper to read.</para></summary>
    public static Color PageGround { get; private set; } = Color.FromArgb(255, 0xFA, 0xFA, 0xFA);

    /// <summary>True when the ground is dark enough that chrome must invert.
    /// Threshold is relative luminance 0.5, which puts Blueprint (0.21) and
    /// Brown Paper (0.20) on the dark side exactly as the reference shows.</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Fill for the dial's inner disc, the pen row, chips and any
    /// raised element sitting directly on the page. Carries the ground's hue.
    ///
    /// <para><b>Keyed to the SHELL's ground</b>, like <see cref="OnSurface"/> and
    /// for the same reason - it is the raise a surface takes off the ground the
    /// rest of the shell is derived from. A raised element whose ground is the
    /// PAPER rather than the shell wants <see cref="PageSurface"/>; the two are
    /// the same colour whenever <c>ThemeSource == "Page"</c> and part company on
    /// the default install, which is the whole of §0's split-pair rule.</para></summary>
    public static Color Surface { get; private set; }

    /// <summary>One step further from the ground than <see cref="Surface"/>.
    /// Section heading bands, selected chips, popover backdrops.</summary>
    public static Color SurfaceAlt { get; private set; }

    /// <summary>Primary text and icons on <see cref="Surface"/>.</summary>
    public static Color OnSurface { get; private set; }

    /// <summary>Secondary text - captions, subtitles, inactive labels.</summary>
    public static Color OnSurfaceMuted { get; private set; }

    /// <summary>Hairline dividers, sector separators, unselected swatch rings.</summary>
    public static Color Outline { get; private set; }

    /// <summary>Floating window fill: Settings, Export, Brushes, Objects, the
    /// bottom mode bar, the grid editor's bar and the selection pill.
    ///
    /// <para><b>§27: DERIVED FROM <see cref="PageGround"/>, not from
    /// <see cref="Ground"/>.</b> It used to be a ramp off the shell's ground,
    /// which is how a default install came to show a BLACK Settings panel on
    /// white graph paper - the user's report, verbatim: <i>"the app theme is
    /// black in a white page what is this?"</i>. The ruling was <i>"Follow the
    /// page, but stay heavier"</i>, and that is
    /// <see cref="Quill.Controls.PagePlate.Panel(Color)"/>: §24's one formula at
    /// a third endpoint, with a separation floor so a mid-tone paper cannot
    /// swallow it.</para>
    ///
    /// <para>What was lost with the old ramp, said plainly: it carried 0.85 of
    /// the page's a/b and sat in an L* 95..97.5 band, so a warm paper's panel
    /// was cream. The mix runs toward a neutral grey, so the new panel carries
    /// 0.30 of the cast and is a tinted grey instead. That is the price of
    /// "heavier" and it is one constant - see <c>PagePlate.PanelT</c>.</para></summary>
    public static Color Panel { get; private set; }

    /// <summary>§0/§24.6: the mark for <see cref="Panel"/>, judged against
    /// <see cref="Panel"/>.
    ///
    /// <para>NOT <see cref="OnSurface"/>. That one is selected by
    /// <see cref="IsDark"/>, i.e. keyed to the SHELL's ground - the ground the
    /// panel has just stopped using. A panel-standing mark that keeps it is
    /// §17.4's defect wearing a new name, and on the default install it is the
    /// worst case there is: white ink on a light panel.</para></summary>
    public static Color OnPanel { get; private set; }

    /// <summary>Secondary ink on a panel - the same relation
    /// <see cref="OnSurfaceMuted"/> has to <see cref="OnSurface"/>.</summary>
    public static Color OnPanelMuted { get; private set; }

    /// <summary>Hairlines and dividers on a panel.</summary>
    public static Color PanelOutline { get; private set; }

    /// <summary>Which side of the line <see cref="Panel"/> is on, for the stock
    /// WinUI controls inside a panel (TextBox, Slider, ComboBox) which resolve
    /// their own brushes from <c>ElementTheme</c> and not from this class.
    ///
    /// <para>Defined as "<see cref="OnPanel"/> is the light ink" rather than as
    /// a second luminance test, so the element theme and the ink this class
    /// hands out can never disagree about one panel near the crossover.</para></summary>
    public static bool PanelIsDark { get; private set; }

    /// <summary>2.1: THE MARK FOR A SURFACE WITH NO PLATE AT ALL, judged
    /// against <see cref="PageGround"/>.
    ///
    /// <para>§27 gave every mark on a <see cref="Panel"/> a panel-keyed token and
    /// left <c>ChromeUi.Ink</c> on <see cref="OnSurface"/> with a reason that was
    /// true of every consumer it checked: <i>"their plate is PageTheme.Surface,
    /// not Panel - shell ground, shell ink, internally consistent"</i>. It is not
    /// true of <see cref="Quill.Controls.CanvasPane"/>. That surface is
    /// deliberately BARE - no background, no border, no shadow, on a measured
    /// reference (docs/CONCEPTS-UI-REFERENCE.md §1.1: sampling behind Layers and
    /// Precision returns pure canvas) - so its marks stand on the PAPER, and a
    /// shell-keyed ink there is §0's split pair again. On the default install it
    /// put <c>#F2F2F2</c> on <c>#FCFCFC</c>: <b>1.091:1</b>, the whole Precision
    /// panel invisible.</para>
    ///
    /// <para>This is <see cref="Quill.Controls.PagePlate.Ink"/> - the same rule
    /// <see cref="OnSurface"/> uses, re-keyed to the page - and NOT a best-of
    /// like <see cref="OnPanel"/>. A bare pane's marks ARE chrome standing on the
    /// paper, which is the case §7's white-chrome ruling is about; a best-of
    /// would flip Blueprint and Brown Paper to black ink and contradict it.
    /// Measured over the nine shipped papers it runs 3.66:1 to 17.96:1.</para></summary>
    public static Color OnPage { get; private set; }

    /// <summary>Secondary ink on the bare page - the same 140 alpha
    /// <see cref="OnSurfaceMuted"/> takes off <see cref="OnSurface"/>.</summary>
    public static Color OnPageMuted { get; private set; }

    /// <summary>Hairlines and rules on the bare page.</summary>
    public static Color PageOutline { get; private set; }

    /// <summary>Which side of the line the PAGE is on, for the stock WinUI
    /// controls a bare pane hosts (the Precision panel's two Sliders), which
    /// resolve their own brushes from <c>ElementTheme</c> and not from this
    /// class. Defined as "<see cref="OnPage"/> is the light ink" for the same
    /// reason <see cref="PanelIsDark"/> is: the element theme and the ink this
    /// class hands out must not disagree about one page.</summary>
    public static bool PageIsDark { get; private set; }

    /// <summary>§39.8: A RAISED ELEMENT WHOSE GROUND IS THE PAPER -
    /// <see cref="Surface"/>'s own rule, re-keyed to <see cref="PageGround"/>.
    ///
    /// <para>2.1 gave the bare page an INK (<see cref="OnPage"/>) and left it
    /// without a FILL, because the consumer it was written for - a bare
    /// <c>CanvasPane</c> - has no fill by design. <c>SelectionChrome</c>'s corner
    /// circles do: they are hollow discs drawn straight onto the canvas over the
    /// subject, "the page's own surface inside, a rule around it", and that
    /// sentence names a page-keyed surface this class did not have. They were
    /// therefore painted <see cref="Surface"/> + <see cref="OnSurface"/> - a pair
    /// that is internally consistent with each other and keyed to a ground the
    /// handles are not standing on.</para>
    ///
    /// <para><b>Both halves had to move, and the measurement is why.</b> Re-keying
    /// only the ink to <see cref="OnPage"/> does not fix the pair, it relocates
    /// the break: a dark shell's <see cref="Surface"/> under a Plain White page
    /// then carries the page's own DARK ink, and the rule falls to 1.194:1
    /// against the disc it is drawn on. A mark and the fill under it have to be
    /// keyed to the same ground; that is the whole of §0.</para>
    ///
    /// <para><b>Deliberately the same formula rather than a new one.</b> It is
    /// <see cref="Surface"/>'s L* raise at 0.55 chroma, evaluated on the page -
    /// exactly the relation <see cref="Quill.Controls.PagePlate.Ink"/> has to
    /// <see cref="OnSurface"/> - so under <c>ThemeSource == "Page"</c> this is
    /// BYTE-IDENTICAL to <see cref="Surface"/> and nothing that ships in Page
    /// mode changes colour. Not <see cref="Panel"/>: a panel is §27's HEAVIER
    /// endpoint with a separation floor, meant for a floating window that
    /// establishes its own ground, and a 9-DIP corner circle repainted in it
    /// would change on every paper including the ones that are already
    /// right.</para></summary>
    public static Color PageSurface { get; private set; }

    /// <summary>§59: WCAG AA's floor for body TEXT, where
    /// <see cref="Quill.Controls.PagePlate.MarkFloor"/> is the floor for a
    /// non-text mark. The status line, a link and the caption under it are
    /// words someone has to read, so they are held to this one.</summary>
    public const double TextFloor = 4.5;

    /// <summary>§59.1: THE STATUS LINE'S PLATE - the ground its words are drawn
    /// on, and the one every colour below is resolved against.
    ///
    /// <para>The status line used to be bare text on the canvas in the XAML
    /// <c>InkBrush</c> - the APP THEME's ink - so on a light page under the
    /// dark app theme it was <c>#F4F2EC</c> on <c>#FAF9F5</c>, 1.06:1 (TODO
    /// 8.19). Re-keying it to the page's own chrome ink (<see cref="OnPage"/>)
    /// is not enough: §7 rules that Blueprint and Brown Paper carry WHITE
    /// chrome, and white on those two is 3.76:1 and 3.66:1 - and NO chrome ink
    /// reaches 4.5:1 bare on Blueprint (#141414 gives 4.37:1). Bare text over
    /// a page also sits over whatever the user has drawn there. So the line
    /// stands on a plate of its own: <see cref="Panel"/>, the page-derived
    /// floating fill the mode bar and Settings already use.</para></summary>
    public static Color StatusPlate => Panel;

    /// <summary>§59.1: the status text, resolved against
    /// <see cref="StatusPlate"/> and held to <see cref="TextFloor"/>.</summary>
    public static Color StatusInk => LegibleOn(OnPanel, TextFloor, StatusPlate);

    /// <summary>§59.1: the status line's action ("Show it"). The user's accent,
    /// moved along L* only as far as it has to go to clear
    /// <see cref="TextFloor"/> on the plate AND on the plate under the
    /// button's own pointer-over fill.</summary>
    public static Color StatusAction =>
        LegibleOn(Accent, TextFloor, StatusPlate, HoverOver(StatusPlate, OnPanel));

    /// <summary>§59.3: a LINK standing on a <see cref="Panel"/> - Settings'
    /// Restore Default Settings. The accent measured 1.75:1 there; this is the
    /// accent moved along L* until it clears <see cref="TextFloor"/> on the
    /// panel and on the panel under the link's pointer-over fill.</summary>
    public static Color PanelLink =>
        LegibleOn(Accent, TextFloor, Panel, HoverOver(Panel, OnPanel));

    /// <summary>§59.3: a caption on a <see cref="Panel"/> that has to be READ,
    /// not skimmed - <see cref="OnPanelMuted"/>'s ink with its alpha raised
    /// until it clears <see cref="TextFloor"/>. OnPanelMuted measured 3.63:1
    /// under Restore Default Settings.</summary>
    public static Color OnPanelCaption => MutedWithFloor(OnPanel, Panel, 143, TextFloor);

    // =====================================================================
    // §59.27 (2026-09-28: "Panes get a solid panel colour") and §63 (owner
    // ruling, 2026-11-29: "Pane colours follow the page", superseding §27
    // for every floating panel and canvas pane).
    //
    // FloatingWindow (Settings, Export, Brushes, Objects, History) and
    // CanvasPane (Layers, Precision, Comments) stand on PaneGround / PaneFill:
    // the page's own colour nudged PagePlate.PaneStep (4 L*) away from
    // BaseSplit (50), clamped to 0..100, with a slight soft shadow on light
    // pages only (PaneHasShadow). Non-pane bars and pills (BottomMenu,
    // SelectionChrome, GridPointEditor, StatusPlate) stay on Panel / OnPanel
    // above so their look does not change. Every word and mark on a pane is
    // resolved against PaneFill and held to its legibility floor.
    // =====================================================================

    /// <summary>§63 (owner ruling, 2026-11-29): the ground of every floating
    /// panel (<c>FloatingWindow</c>) and canvas pane (<c>CanvasPane</c>) -
    /// <see cref="Quill.Controls.PagePlate.Pane(Color)"/> of
    /// <see cref="PageGround"/>.</summary>
    public static Color PaneGround { get; private set; }

    /// <summary>§59.27/§63: a pane's opaque plate (<see cref="PaneGround"/> at
    /// alpha 255), so nothing drawn on the page shows through it. The five floating
    /// windows are glass drawn towards it instead (§81).</summary>
    public static Color PaneFill => WithAlpha(PaneGround, 255);

    /// <summary>§63: whether floating panels and canvas panes cast a slight
    /// soft shadow on the current page - true on light pages (<c>L* &gt;= 50</c>),
    /// false on dark pages.</summary>
    public static bool PaneHasShadow { get; private set; }

    /// <summary>§59.27/§63: a pane's primary ink - headings, labels, switch
    /// labels, chip labels, titles and corner marks - resolved against
    /// <see cref="PaneFill"/> (and pointer-over hover) and held to
    /// <see cref="TextFloor"/>.</summary>
    public static Color PaneInk { get; private set; }

    /// <summary>§59.27/§63: a pane's caption and off-state text -
    /// <see cref="PaneInk"/> muted from alpha 143 and walked only as far as
    /// <see cref="TextFloor"/> requires on <see cref="PaneFill"/>.</summary>
    public static Color PaneCaption
    {
        get
        {
            Color a = MutedWithFloor(PaneInk, PaneFill, 143, TextFloor), b = MutedWithFloor(PaneInk, GlassLimit, 143, TextFloor);
            return a.A >= b.A ? a : b;   // §81: read on the plate and on the darkest or lightest glass
        }
    }

    /// <summary>§63: secondary mark / disabled-adjacent muted ink on a pane -
    /// <see cref="PaneInk"/> from alpha 143 held to
    /// <see cref="Quill.Controls.PagePlate.MarkFloor"/> (3:1) on
    /// <see cref="PaneFill"/>.</summary>
    public static Color PaneMuted => MutedWithFloor(PaneInk, PaneFill, 143, Quill.Controls.PagePlate.MarkFloor);

    /// <summary>§59.27/§63: a link on a pane - <see cref="Accent"/> held to
    /// <see cref="TextFloor"/> on <see cref="PaneFill"/> at rest and under
    /// pointer-over hover.</summary>
    public static Color PaneLink
    {
        get
        {
            var link = LegibleOn(LinkBlue, TextFloor, PaneFill, HoverOver(PaneFill, PaneInk));
            // §81: over solid black behind the glass a link keeps 3:1; the words around it keep 4.5
            return Glass ? LegibleOn(link, Quill.Controls.PagePlate.MarkFloor, GlassLimit) : link;
        }
    }

    /// <summary>76.5: links are Concepts' light blue, held to the same floor. The accent was the
    /// owner's 39,0,255, which on a black page had to be bent far before it could be read.</summary>
    public static readonly Color LinkBlue = Color.FromArgb(255, 0x38, 0x9C, 0xCE);

    /// <summary>§59.27/§63: thin outline and hairlines on a pane - keeps a
    /// visible edge even when an OLED black pane sits on an OLED black page.</summary>
    public static Color PaneRule => WithAlpha(PaneInk, 36);

    /// <summary>§59.27/§63: which side of the line <see cref="PaneFill"/> is on,
    /// for the stock WinUI controls a pane hosts.</summary>
    public static bool PaneIsDark { get; private set; }

    /// <summary>§63: a translucent wash of <see cref="PaneInk"/> up to
    /// <paramref name="maxAlpha"/> on <see cref="PaneFill"/>, stepped down on
    /// mid-tone plates only as far as needed to keep <see cref="PaneInk"/> at
    /// <see cref="TextFloor"/> over the washed chip or band.</summary>
    public static Color PaneWash(byte maxAlpha)
    {
        var w = PaneWash(PaneInk, PaneFill, maxAlpha, TextFloor);
        return Glass ? PaneWash(PaneInk, GlassLimit, w.A, TextFloor) : w;
    }

    /// <inheritdoc cref="PaneWash(byte)"/>
    public static Color PaneWash(Color ink, Color ground, byte maxAlpha, double floor)
    {
        for (int a = maxAlpha; a > 0; a--)
        {
            var w = WithAlpha(ink, (byte)a);
            if (Contrast(ink, Over(w, ground)) >= floor) return w;
        }
        return WithAlpha(ink, 0);
    }

    // =====================================================================
    // §81: GLASS. A floating window is see-through: the page behind it, softened,
    // is drawn towards PaneFill and stopped at GlassLimit. Blank paper behind the
    // glass comes out as exactly PaneFill, so every rule above still holds there,
    // and GlassLimit is the furthest any ink can take it, so the words are held
    // to their floor on that too. Off (Windows' transparency effects, a contrast
    // theme, the energy saver: Helpers.GlassPolicy) every value is what it was.
    // =====================================================================

    /// <summary>§81: whether the floating windows are glass now.</summary>
    public static bool Glass { get; private set; }

    /// <summary>§81: how much of the ink's light and dark comes through.</summary>
    public const double GlassClear = 0.45;
    /// <summary>§81: how much of its colour does. The rest, 0.22, is the light tint of the paper
    /// the owner chose (2026-10-25: 0.20 to 0.25).</summary>
    public const double GlassHue = 0.78;
    /// <summary>§81: how far from <see cref="PaneFill"/> the glass may go, in L*, on a light and on
    /// a dark window; less where the words need it.</summary>
    public const double GlassReachLight = 20, GlassReachDark = 24;

    /// <summary>§81: the furthest from <see cref="PaneFill"/> the glass can look, channel by channel:
    /// never darker than this under dark words, never lighter under light ones. Without glass it is
    /// <see cref="PaneFill"/>.</summary>
    public static Color GlassLimit { get; private set; }

    /// <summary>§81: three rows (red, green, blue out) of red, green, blue in and a constant.</summary>
    public static float[] GlassLook { get; private set; } = new float[12];

    /// <summary>§81: what stands behind a tenant's own rows: nothing on glass, the plate without it.</summary>
    public static Color PanePlate => Glass ? WithAlpha(PaneFill, 0) : PaneFill;

    /// <summary>§81: a wash as a fill: the wash itself on glass, laid on the plate without it.</summary>
    public static Color PaneBand(Color wash) => Glass ? wash : Over(wash, PaneFill);

    /// <summary>§81: turns the glass on or off and repaints. Returns whether anything changed.</summary>
    public static bool SetGlass(bool on)
    {
        if (Glass == on) return false;
        Glass = on;
        Apply(Ground);
        Changed?.Invoke();
        return true;
    }

    /// <summary>§81: what <paramref name="behind"/> looks like through the glass, by the same steps
    /// the screen's effect takes.</summary>
    public static Color ThroughGlass(Color behind)
    {
        var m = GlassLook;
        byte Row(int r, byte limit)
        {
            double v = m[r] * behind.R + m[r + 1] * behind.G + m[r + 2] * behind.B + m[r + 3] * 255;
            byte b = (byte)Math.Clamp(Math.Round(v), 0, 255);
            return PaneIsDark ? Math.Min(b, limit) : Math.Max(b, limit);
        }
        return Color.FromArgb(255, Row(0, GlassLimit.R), Row(4, GlassLimit.G), Row(8, GlassLimit.B));
    }

    private static void ApplyGlass()
    {
        GlassLimit = PaneFill;
        if (!Glass) return;
        double l0 = Lightness(PaneFill), lo = 0, hi = PaneIsDark ? GlassReachDark : GlassReachLight;
        Color At(double reach) => WithLightness(PaneFill, Math.Clamp(l0 + (PaneIsDark ? reach : -reach), 0, 100));
        bool Reads(Color c) => Contrast(PaneInk, c) >= TextFloor && Contrast(PaneInk, HoverOver(c, PaneInk)) >= TextFloor;
        if (Reads(At(hi))) lo = hi;
        else for (int i = 0; i < 16; i++) { double mid = (lo + hi) / 2; if (Reads(At(mid))) lo = mid; else hi = mid; }
        if (lo > 0.05) GlassLimit = WithAlpha(At(lo), 255);

        double[] w = { 0.2126, 0.7152, 0.0722 },
                 page = { PageGround.R / 255.0, PageGround.G / 255.0, PageGround.B / 255.0 },
                 pane = { PaneFill.R / 255.0, PaneFill.G / 255.0, PaneFill.B / 255.0 };
        var m = new float[12];
        for (int r = 0; r < 3; r++)
        {
            double rest = pane[r];
            for (int c = 0; c < 3; c++)
            {
                double k = (GlassClear - GlassHue) * w[c] + (r == c ? GlassHue : 0);
                m[r * 4 + c] = (float)k;
                rest -= k * page[c];
            }
            m[r * 4 + 3] = (float)rest;
        }
        GlassLook = m;
    }

    // =====================================================================
    // §76.4: THE BARE COLUMNS (Layers and Precision). No plate: each line stands
    // on a patch of the page's own colour, so these are the pane's rules resolved
    // against the page itself instead of a colour four steps from it.
    // =====================================================================

    /// <summary>The patch: the page's own colour, opaque.</summary>
    public static Color BareFill => WithAlpha(PageGround, 255);
    /// <summary><see cref="OnPage"/>, moved only as far as <see cref="TextFloor"/> asks.</summary>
    public static Color BareInk { get; private set; }
    public static Color BareCaption => MutedWithFloor(BareInk, BareFill, 143, TextFloor);
    public static Color BareMuted => MutedWithFloor(BareInk, BareFill, 143, Quill.Controls.PagePlate.MarkFloor);
    public static Color BareRule => WithAlpha(BareInk, 36);
    public static bool BareIsDark { get; private set; }
    public static Color BareSliderRail => Over(MutedWithFloor(BareInk, BareFill, 140, TrackTarget), BareFill);
    public static Color BareSliderFill => LegibleOn(Accent, TrackTarget, BareFill);

    // =====================================================================
    // §59.44 (round 6, screen run 29 E3): SLIDER TRACKS ON THE PANE PLATE.
    // The stock WinUI Slider in Layers (Opacity) and Precision (Grid spacing,
    // Units per inch) draws its track from the element theme: the empty part in
    // ControlStrongFill (the ink at about 45 % light, 54 % dark) and the filled
    // part in the system accent's own shade (#BE684C for Quill's #D97757 on a
    // light plate). Measured on the plate: the filled part 2.43:1 on Plain White
    // and 1.54:1 on Blueprint, the empty part 2.70:1 on Blueprint - under the
    // 3:1 WCAG 1.4.11 asks of a part of a control. The brushes below are what
    // ChromeUi.PaneSlider puts on every pane slider.
    // =====================================================================

    /// <summary>§59.44: the 3:1 floor for a non-text part of a control - the
    /// same number as <see cref="Quill.Controls.PagePlate.MarkFloor"/>, named
    /// for what it is held to here.</summary>
    public const double TrackFloor = Quill.Controls.PagePlate.MarkFloor;

    /// <summary>§59.44, round 7: what the slider brushes are SEARCHED to - the
    /// floor plus 0.05. Round 6 searched to exactly <see cref="TrackFloor"/>, and
    /// the worst accent on every shipped paper came out at 3.000:1 (PanelProof
    /// section 16, round 6's table): an accent moved TO the floor sits on it, and
    /// the 8-bit rounding of a channel can put the colour that is drawn a hair
    /// under 3. Every pane slider pair is now at least <c>TrackFloor + 0.05</c> =
    /// 3.05:1 on the plate, and an accent is moved only when it is under
    /// THAT.</summary>
    public const double TrackTarget = TrackFloor + 0.05;

    /// <summary>§59.44: the EMPTY part of a pane slider's track, as drawn - the
    /// pane's ink at the stock strength (alpha 140, what a muted ink is) with the
    /// alpha raised only as far as the plate needs to reach
    /// <see cref="TrackTarget"/> (<c>MutedWithFloor</c>), composited onto the
    /// plate so it is an opaque brush.</summary>
    public static Color PaneSliderRail => Over(MutedWithFloor(PaneInk, PaneFill, 140, TrackTarget), PaneFill);

    /// <summary>§59.44: the FILLED part of a pane slider's track and its thumb -
    /// the user's accent, moved along L* only as far as it has to go to reach
    /// <see cref="TrackTarget"/> on the plate, the way <see cref="StatusAction"/>
    /// moves it to reach <see cref="TextFloor"/>; untouched when it already
    /// clears.</summary>
    public static Color PaneSliderFill => LegibleOn(Accent, TrackTarget, PaneFill);

    /// <summary>The fill a stock WinUI button lays over its ground under the
    /// pointer (SubtleFillColorSecondary: 3.5% black on a light theme, 6% white
    /// on a dark one), approximated generously as 6.3% of the ink that stands
    /// on that ground - the element theme follows the ink, so the fill does
    /// too. Measured on screen: the Settings link's ground went from
    /// (201,201,200) to (194,194,193) under the pointer.</summary>
    public static Color HoverOver(Color ground, Color ink) => Over(WithAlpha(ink, 16), ground);

    // =====================================================================
    // §60.8 (the owner's ruling of 2026-09-29, "Dial, menus, pen row"): THE
    // MENU TRIANGLE'S COLOUR. Every square button that opens a dropdown gets a
    // small right triangle in its bottom-right corner, "less saturated /
    // grey-ish ... about 20% from the button's plate toward its ink, slightly
    // cool" (the owner's two pictures: #CBCCCD on white, #26282A on black).
    // =====================================================================

    /// <summary>§60.8: how far the menu triangle goes from a LIGHT plate toward the
    /// ink, in CIE L* - the owner's "about 20%". Measured off the two pictures it
    /// is 20.5% on white (L* 100 to 82 on an ink at L* 12) and 16% on black (L* 0
    /// to 16 on a white ink). *The first round took 0.20 for both and landed 9
    /// levels paler than the black picture; the orchestrator's default of
    /// 2026-10-07 (default 2, owner may overrule) is 0.20 on a light plate and
    /// <see cref="MenuMarkMixDark"/> on a dark one, so each lands within two
    /// levels of its picture (tools/MenuMarkProof section 1).*</summary>
    public const double MenuMarkMix = 0.20;

    /// <summary>§60.8 (orchestrator default 2, 2026-10-07): the same walk on a DARK
    /// plate - one whose L* is under <see cref="MenuMarkDarkBelow"/> - as the black
    /// picture's own 16%.</summary>
    public const double MenuMarkMixDark = 0.16;

    /// <summary>The L* under which a plate counts as dark for the menu triangle.</summary>
    public const double MenuMarkDarkBelow = 50;

    /// <summary>The walk this plate gets: <see cref="MenuMarkMixDark"/> under
    /// <see cref="MenuMarkDarkBelow"/>, <see cref="MenuMarkMix"/> otherwise.</summary>
    public static double MenuMarkMixOf(Color plate) => Lightness(WithAlpha(plate, 255)) < MenuMarkDarkBelow ? MenuMarkMixDark : MenuMarkMix;

    /// <summary>§60.8: the least the triangle may differ from its plate, as a
    /// contrast ratio. *This floor is the builders' own choice, not the owner's
    /// (overrulable).* The owner's pictures are 1.59:1 and 1.42:1 against their
    /// plates (the black one was measured as 1.42; a plain 20% on a MID-TONE
    /// plate with a white ink - Blueprint's and Brown Paper's shell under
    /// ThemeSource Page - is 1.16:1 and 1.17:1, which is a mark nobody sees).
    /// Below this the walk goes further (never less than the plate's own mix,
    /// <see cref="MenuMarkMixOf"/>) until it clears it; tools/MenuMarkProof
    /// section 3 measures every ground.</summary>
    public const double MenuMarkFloor = 1.25;

    /// <summary>§60.8: THE ONE TOKEN FOR A MENU TRIANGLE on the shell, accent
    /// and page-keyed bars, as a rule of the button it sits on: the plate's own
    /// colour, its lightness moved <see cref="MenuMarkMixOf"/> of the way to the
    /// ink's (16% on a dark plate, 20% on a light one; further, only as far as
    /// it takes to reach <see cref="MenuMarkFloor"/> against the plate) via
    /// <see cref="WithLightness"/> (holding the plate's own CIELAB <c>a*/b*</c>),
    /// then one level cooler (red down one, blue up one - "slightly cool").
    ///
    /// <para>Hue and chroma are the PLATE's (<see cref="WithLightness"/> keeps
    /// <c>a*</c> and <c>b*</c> unchanged), so on a grey shell plate it is a cool
    /// grey, on the accent button it keeps the accent's cast, and on the
    /// page-keyed bars it keeps the bar's cast. (A pane button standing on a
    /// full-chroma <see cref="PaneFill"/> such as Blueprint's <c>#3D8ACD</c>
    /// uses <see cref="PaneMenuMark"/> instead so stepping <c>L*</c> downward
    /// toward dark ink does not widen RGB spread past the plate's.) It is
    /// deliberately NOT held to a 3:1 floor: the owner's pictures are 1.59:1 and
    /// 1.42:1 against their plates, and a mark that clears 3:1 would not be the
    /// quiet corner cue the owner drew. What is gated is that it is neither lost
    /// (<c>MenuMarkProof</c>: at least <see cref="MenuMarkFloor"/> on every
    /// plate) nor a second glyph (at most 2.5:1).</para>
    ///
    /// <para>The caller passes the plate and the ink the button is really drawn
    /// with: the shell (<see cref="ShellPlate"/> / <see cref="ShellInk"/>), the
    /// accent (<see cref="Accent"/> / white), and the page-keyed bars
    /// (<c>PagePlate.Of(ground, Full)</c> / <c>PagePlate.Ink(ground)</c>).</para></summary>
    public static Color MenuMark(Color plate, Color ink)
    {
        plate = WithAlpha(plate, 255);
        double lp = Lightness(plate), li = Lightness(WithAlpha(ink, 255));
        static Color Cool(Color m) => Color.FromArgb(255, (byte)Math.Max(0, m.R - 1), m.G, (byte)Math.Min(255, m.B + 1));
        double mix = MenuMarkMixOf(plate);
        var mark = Cool(WithLightness(plate, lp + (li - lp) * mix));
        for (double t = mix + 0.01; t < 0.95 && Contrast(mark, plate) < MenuMarkFloor; t += 0.01)
            mark = Cool(WithLightness(plate, lp + (li - lp) * t));
        return mark;
    }

    /// <summary>§63: the menu triangle for a button standing on a pane
    /// (<see cref="PaneFill"/> / <see cref="PaneInk"/>; Settings' page-size
    /// ellipsis). Interpolates CIELAB <c>(L*, a*, b*)</c> toward the ink rather
    /// than holding 100% of the plate's <c>(a*, b*)</c>, so stepping downward
    /// toward dark ink on a saturated light pane (Blueprint <c>#3D8ACD</c>)
    /// never widens RGB channel spread past the plate's own while leaving
    /// <see cref="MenuMark"/> byte-identical to main for the shell, accent and
    /// bars.</summary>
    public static Color PaneMenuMark(Color plate, Color ink)
    {
        plate = WithAlpha(plate, 255);
        var (lp, ap, bp) = ToLab(plate);
        var (li, ai, bi) = ToLab(WithAlpha(ink, 255));
        static Color Cool(Color m) => Color.FromArgb(255, (byte)Math.Max(0, m.R - 1), m.G, (byte)Math.Min(255, m.B + 1));
        Color Step(double f) => Cool(FromLab(lp + (li - lp) * f, ap + (ai - ap) * f, bp + (bi - bp) * f));
        double mix = MenuMarkMixOf(plate);
        var mark = Step(mix);
        for (double t = mix + 0.01; t < 0.95 && Contrast(mark, plate) < MenuMarkFloor; t += 0.01)
            mark = Step(t);
        return mark;
    }

    /// <summary>B1(a), the screen run (d321298): THE PLATE A SHELL BUTTON ACTUALLY
    /// STANDS ON. The top bar, writing bar, notebook panel and gallery are all
    /// <c>CardBrush</c> (App.xaml), an acrylic keyed to the APP'S element theme
    /// (<see cref="IsDark"/>) and not to <see cref="Surface"/>, which under
    /// <c>ThemeSource = "Page"</c> is the PAGE's tone: the first round measured the
    /// triangle against <see cref="Surface"/>, and on the real bar it came out at
    /// 1.96:1 (dark), 2.49:1 (light) and 8.6 to 8.8:1 on Blueprint and Brown Paper
    /// under Page. What the screen run read off the real bars (a pixel mode, over
    /// the window's backdrop at the app's default liquidness) is #242225 under the
    /// dark theme and #FCFCFB under the light one; these are those two, and the
    /// glyph ink is the stock button foreground over them (white; #E4000000 over
    /// the light plate). They are measurements, not a derivation: the acrylic shows
    /// what is behind the window, so the harness holds the mark inside its band for
    /// a plate several L* either side of them too.</summary>
    public static Color ShellPlate(bool dark) =>
        dark ? Color.FromArgb(255, 0x24, 0x22, 0x25) : Color.FromArgb(255, 0xFC, 0xFC, 0xFB);

    /// <summary>B1(a): the glyph ink on <see cref="ShellPlate"/> (see there).</summary>
    public static Color ShellInk(bool dark) =>
        dark ? Color.FromArgb(255, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x1B, 0x1B, 0x1A);

    /// <summary>§59: A MARK HELD TO A FLOOR AGAINST EVERY GROUND IT CAN STAND
    /// ON. Returns <paramref name="mark"/> untouched when it already clears
    /// <paramref name="floor"/> on all of them; otherwise moves it along L*
    /// only (hue and chroma kept, the way §27 and §34 move a plate) - away from
    /// the first ground first, then the other way - by the smallest step that
    /// clears. If neither direction can, it returns whichever of black and
    /// white does best, which is the most any colour can do.
    ///
    /// <para>The guarantee is a property of the search, not a hope: the far
    /// end is MEASURED before the bisection starts and the bisection only ever
    /// keeps a value measured to clear, so a returned colour that is not the
    /// last-resort black/white always clears the floor.</para></summary>
    public static Color LegibleOn(Color mark, double floor, params Color[] grounds)
    {
        mark = WithAlpha(mark, 255);
        if (grounds.Length == 0 || Clears(mark)) return mark;

        double l0 = Lightness(mark);
        double dir = Lightness(grounds[0]) >= 50 ? -1 : 1;
        var hit = Search(dir) ?? Search(-dir);
        if (hit is { } found) return found;

        var black = Color.FromArgb(255, 0, 0, 0);
        var white = Color.FromArgb(255, 255, 255, 255);
        return Worst(black) >= Worst(white) ? black : white;

        double Worst(Color c)
        {
            double w = double.MaxValue;
            foreach (var g in grounds) w = Math.Min(w, Contrast(c, g));
            return w;
        }
        bool Clears(Color c) => Worst(c) >= floor;
        Color? Search(double d)
        {
            double lo = l0, hi = d > 0 ? 100 : 0;
            var far = WithLightness(mark, hi);
            if (!Clears(far)) return null;
            var best = far;
            for (int i = 0; i < 32; i++)
            {
                double mid = (lo + hi) / 2;
                var c = WithLightness(mark, mid);
                if (Clears(c)) { hi = mid; best = c; }
                else lo = mid;
            }
            return best;
        }
    }

    /// <summary>Links and primary buttons. The user's accent, untouched by the
    /// page - it is their choice, not the paper's.</summary>
    public static Color Accent { get; set; } = Color.FromArgb(255, 0xD9, 0x77, 0x57);

    /// <summary>The two marks <see cref="OnSurface"/> chooses between, named so
    /// that a surface which has to make the SAME choice against a DIFFERENT
    /// ground can make it out of the same two colours.
    ///
    /// <para>§24 needs exactly that: the two floating bars stand on the PAGE,
    /// not on the shell's ground, and those two part company the moment
    /// ThemeSource is "Manual" - which is the default. A mark keyed to the wrong
    /// one of the two is §17.4's defect, and re-deriving the pair at the call
    /// site would be a second copy of them that could drift.</para></summary>
    public static readonly Color InkOnDark = Color.FromArgb(255, 0xF2, 0xF2, 0xF2);

    /// <inheritdoc cref="InkOnDark"/>
    public static readonly Color InkOnLight = Color.FromArgb(255, 0x14, 0x14, 0x14);

    /// <summary>The ink TYPED WORDS take on a light page. Not the same pair as
    /// <see cref="InkOnLight"/>/<see cref="InkOnDark"/>, and deliberately so:
    /// those two are the CHROME's marks, these two are the page's own writing
    /// ink and have been #141413 / #FAF9F5 since the first text box. Named here
    /// so that the four surfaces which draw a text box - the XAML editor, the
    /// 16.7 veil, the Win2D raster and the vector exporter - stop carrying four
    /// copies of one ternary between them (CONCEPTS-REF 25.4).</summary>
    public static readonly Color TextInkOnLight = Color.FromArgb(255, 0x14, 0x14, 0x13);

    /// <inheritdoc cref="TextInkOnLight"/>
    public static readonly Color TextInkOnDark = Color.FromArgb(255, 0xFA, 0xF9, 0xF5);

    /// <summary>WCAG 2.x contrast ratio, 1..21, off <see cref="Luminance"/>.
    /// Here rather than at a call site because this file already owns the
    /// gamma-correct luminance the whole shell decides light from dark on, and a
    /// ratio computed from a second one is how two surfaces come to disagree
    /// about one page.</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>CONCEPTS-REF 25.4: WHICH INK A TEXT BOX WITH NO COLOUR OF ITS
    /// OWN IS DRAWN IN - whichever of the two writing inks contrasts BETTER with
    /// the page behind it. Ties go to the dark ink, which is the ink a page with
    /// no opinion has always had.
    ///
    /// <para><b>A best-of, not a threshold, and the threshold proposed instead
    /// was tested and rejected.</b> The change that brought this here was asked
    /// whether <c>ColorUtil.IsDark</c> should become <c>Luminance &lt; 0.5</c>
    /// on the ground that IsDark averages raw bytes and puts Brown Paper on the
    /// wrong side. That is true of the judgement <c>PagePlate.BaseIsDark</c>
    /// makes and it is NOT true of this one, because this one is about contrast
    /// against two specific inks rather than about whether a ground is blackish.
    /// Swept over sRGB at a step of 5 - 140,608 colours - and scored against the
    /// better of the two inks by the ratio above:</para>
    ///
    /// <list type="bullet">
    /// <item><c>ColorUtil.IsDark</c> (weighted byte average, threshold 100)
    /// picks the WORSE ink on 8.25% of the gamut, worst case losing 2.97 ratio
    /// points - at #00AA00, 5.93:1 available and 2.95:1 chosen.</item>
    /// <item><c>Luminance &lt; 0.5</c> picks the worse ink on <b>40.06%</b>,
    /// worst case losing 7.84 - at #BEC30A, 9.66:1 available and 1.81:1 chosen.
    /// It would flip a Blueprint page (4.37 -&gt; 4.00) and a Brown Paper page
    /// (4.50 -&gt; 3.89) to the LOWER-contrast ink, which is the opposite of the
    /// improvement it was proposed as. The suggestion was right about
    /// <c>PagePlate</c> and wrong about here.</item>
    /// <item>Best-of is right by construction, and it agrees with the shipped
    /// IsDark on all nine paper grounds and on Quill's own page backgrounds - so
    /// NO EXISTING NOTE CHANGES COLOUR. Its floor over the whole gamut is where
    /// the two curves cross, at Y = 0.18827, where both inks give
    /// <b>4.183:1</b>. That clears WCAG's 3:1 everywhere and falls short of
    /// 4.5:1 only for backgrounds inside a narrow band around that crossing -
    /// stated rather than hidden, and better than either threshold manages.</item>
    /// </list>
    ///
    /// <para>Deliberately NOT <see cref="Quill.Controls.PagePlate.Ink"/>, which
    /// is a luminance threshold ON PURPOSE: that one keeps 7's ruling that
    /// Blueprint, Brown Paper and Darkprint carry WHITE CHROME. Chrome is a
    /// different question from the legibility of the user's own prose, and 25.4
    /// is the second question.</para></summary>
    public static Color TextInk(Color background) =>
        Contrast(TextInkOnLight, background) >= Contrast(TextInkOnDark, background)
            ? TextInkOnLight
            : TextInkOnDark;

    // §27 REMOVED THE PANEL RAMP that used to live here: LightPanelChroma 0.85 /
    // DarkPanelChroma 0.35, and the two L* bands 95..97.5 and 13..29. Those
    // numbers were the user's and they are not withdrawn on their merits - they
    // are withdrawn because they were applied to `Ground`, the SHELL's colour,
    // and a panel that follows the shell is the defect §27 exists to fix. The
    // ruling that replaces them - "follow the page, but stay heavier" - is one
    // formula with two constants, and both live in PagePlate beside §24's.

    /// <summary>Raised whenever either ground changes and every surface must repaint.</summary>
    public static event Action? Changed;

    static PageTheme() => Apply(Ground);

    /// <summary>Point every surface at a new shell ground, leaving
    /// <see cref="PageGround"/> where it is. Cheap and idempotent;
    /// <see cref="Changed"/> only fires when the ground actually moved.</summary>
    public static void SetGround(Color ground) => SetGrounds(ground, PageGround);

    /// <summary>§27: BOTH GROUNDS AT ONCE, and <see cref="Changed"/> fires at
    /// most once for the pair.
    ///
    /// <para>They have to move together. A page turn under
    /// <c>ThemeSource = "Page"</c> moves both; under the default <c>"Manual"</c>
    /// it moves only the page. Setting them one at a time would either repaint
    /// twice on the first case - which is the cost §24.9's guard was written to
    /// avoid - or repaint the panels from the previous page on the second.</para>
    ///
    /// <para>Returns whether it raised <see cref="Changed"/>, so a caller that
    /// keeps its own stale-page guard can tell whether the subscription has
    /// already done the work.</para></summary>
    public static bool SetGrounds(Color shell, Color page)
    {
        bool shellMoved = shell.R != Ground.R || shell.G != Ground.G || shell.B != Ground.B;
        bool pageMoved = page.R != PageGround.R || page.G != PageGround.G || page.B != PageGround.B;
        if (!shellMoved && !pageMoved) return false;
        PageGround = page;
        Apply(shell);
        Changed?.Invoke();
        return true;
    }

    private static void Apply(Color g)
    {
        Ground = g;
        IsDark = Luminance(g) < 0.5;

        var (L, a, b) = ToLab(g);
        double sl = L > 80 ? L - 15 : L + 18;
        Surface = Raised(g);
        SurfaceAlt = FromLab(L > 80 ? sl - 4 : sl + 4, a * 0.55, b * 0.55);

        OnSurface = IsDark ? InkOnDark : InkOnLight;
        OnSurfaceMuted = WithAlpha(OnSurface, 140);
        Outline = WithAlpha(OnSurface, 36);
        // §27: THE PANEL IS DERIVED FROM THE PAGE, NOT FROM THE SHELL.
        //
        // It used to be a ramp off `g` - the shell's ground - carrying 0.85 of
        // its a/b into an L* 95..97.5 band (light) or 13..29 (dark). Every
        // number in that ramp was the user's, and every one of them was applied
        // to the wrong colour: `g` is the paper only when ThemeSource is "Page",
        // and that field defaults to "Manual". A pinned dark shell over white
        // graph paper therefore produced a BLACK Settings panel, which is the
        // report this section exists for.
        //
        // No adjustment to the ramp could have fixed that, for the same reason
        // §24.1 gives about the corner plates: it was the wrong SOURCE, and no
        // value read off the wrong source is right on more than one paper at a
        // time. So the ramp is gone and the panel is PagePlate's one formula at
        // its third endpoint, with a separation floor - "follow the page, but
        // stay heavier", which is the whole of the ruling.
        //
        // The marks follow in the same breath, because §0 says they must: a
        // ground that moved and a mark that did not is §17.4, and it has already
        // fired twice in this file's history.
        Panel = Quill.Controls.PagePlate.Panel(PageGround);
        OnPanel = Quill.Controls.PagePlate.PanelInk(Panel);
        PanelIsDark = OnPanel.R == InkOnDark.R && OnPanel.G == InkOnDark.G && OnPanel.B == InkOnDark.B;
        OnPanelMuted = WithAlpha(OnPanel, 143);
        PanelOutline = WithAlpha(OnPanel, 36);
        // §63 (owner ruling, 2026-11-29): floating panels (FloatingWindow) and
        // canvas panes (CanvasPane) follow the page directly (±4 L* away from
        // BaseSplit, clamped, with a soft shadow on light pages only), while
        // Panel above stays unchanged for non-pane bars and pills.
        PaneGround = Quill.Controls.PagePlate.Pane(PageGround);
        PaneHasShadow = Quill.Controls.PagePlate.PaneShadow(PageGround);
        var paneBase = Quill.Controls.PagePlate.PanelInk(PaneGround);
        bool baseDark = paneBase.R == InkOnDark.R && paneBase.G == InkOnDark.G && paneBase.B == InkOnDark.B;
        var hoverPole = baseDark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0);
        PaneInk = LegibleOn(paneBase, TextFloor, PaneGround, HoverOver(PaneGround, hoverPole));
        PaneIsDark = Luminance(PaneInk) > Luminance(PaneGround);
        ApplyGlass();
        // 2.1: and the SAME THING AGAIN for a surface with no plate at all. The
        // bare canvas panes have no ground of their own by design, so the ground
        // their marks stand on is the paper - one more consumer of §0's rule, in
        // the one shape §27 did not have a token for.
        OnPage = Quill.Controls.PagePlate.Ink(PageGround);
        PageIsDark = OnPage.R == InkOnDark.R && OnPage.G == InkOnDark.G && OnPage.B == InkOnDark.B;
        BareInk = LegibleOn(OnPage, TextFloor, PageGround);
        BareIsDark = Luminance(BareInk) > Luminance(PageGround);
        // 39.8: and the FILL that ink stands on where the bare-page element has
        // one. Same raise as `Surface` a dozen lines up, same source as `OnPage`
        // a line up - the pair a hollow corner circle needs, and the one shape
        // 2.1 left out because its own consumer had no fill.
        PageSurface = Raised(PageGround);
        // 140 wherever 140 is affordable, and only raised where it is not: see
        // MutedWithFloor. On the six light stocks this returns alpha 140 exactly,
        // so no shipped caption on white paper changes colour.
        OnPageMuted = MutedWithFloor(OnPage, PageGround, 140);
        // The outline is NOT floored. An alpha-36 hairline is a rule, not a mark
        // carrying meaning, and WCAG's 3:1 is about the second - the same reason
        // §27 leaves PanelOutline alone. Floored, it would stop being a hairline.
        PageOutline = WithAlpha(OnPage, 36);
        Probe();
    }

    /// <summary>A one-line hex dump of the whole derived palette, for the
    /// acceptance pass over the section 7 proof points. "It looks right" is not
    /// a measurement of a colour, and the surfaces that carry these are drawn
    /// into a Win2D canvas and into WinUI popups, neither of which a UIA client
    /// can read a brush out of - so the palette reports itself instead.</summary>
    public static string Describe() =>
        $"ground={Hex(Ground)} isDark={(IsDark ? 1 : 0)} lum={Luminance(Ground):F4} " +
        $"surface={Hex(Surface)} surfaceAlt={Hex(SurfaceAlt)} onSurface={Hex(OnSurface)} " +
        $"onSurfaceMuted={Hex(OnSurfaceMuted)} outline={Hex(Outline)} panel={Hex(Panel)} accent={Hex(Accent)} " +
        // §27's fields are APPENDED, never inserted: the scratchpad probes that
        // read this line key off position for the older fields.
        $"pageGround={Hex(PageGround)} panelIsDark={(PanelIsDark ? 1 : 0)} onPanel={Hex(OnPanel)} " +
        $"panelSep={Math.Abs(Lightness(Panel) - Lightness(PageGround)):F2} " +
        // 2.1's fields, appended for the same reason §27's were.
        $"onPage={Hex(OnPage)} onPageMuted={Hex(OnPageMuted)} pageIsDark={(PageIsDark ? 1 : 0)} " +
        $"onPageMutedRatio={Contrast(Over(OnPageMuted, PageGround), PageGround):F2} " +
        // 39.8's field, APPENDED for the same reason §27's and 2.1's were. The
        // ratio beside it is the corner circle's disc against the paper it is
        // drawn on - the number that collapsed to 1.021:1 on Darkprint before
        // this token existed, and the reason the token does.
        $"pageSurface={Hex(PageSurface)} pageSurfaceRatio={Contrast(PageSurface, PageGround):F2} " +
        $"paneGround={Hex(PaneGround)} paneHasShadow={(PaneHasShadow ? 1 : 0)} paneInk={Hex(PaneInk)}";

    private static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    // Off unless QUILL_THEME_PROBE names a file. Resolved once: this runs inside
    // Apply, which runs on every page turn and on every frame of a background
    // drag, and an environment read per frame is not free.
    private static readonly string? ProbePath =
        Environment.GetEnvironmentVariable("QUILL_THEME_PROBE") is { Length: > 0 } p ? p : null;

    private static void Probe()
    {
        if (ProbePath == null) return;
        try { System.IO.File.AppendAllText(ProbePath, Describe() + Environment.NewLine); }
        catch { }
    }

    /// <summary>THE RAISE, once - what <see cref="Surface"/> is off the shell's
    /// ground and what <see cref="PageSurface"/> is off the page's.
    ///
    /// <para>Extracted rather than transcribed a second time for the reason this
    /// file gives every time it extracts one: a second copy of a formula is how
    /// two surfaces come to disagree about one page. It is also what makes
    /// "<see cref="PageSurface"/> is byte-identical to <see cref="Surface"/> when
    /// the two grounds are equal" a property of the code rather than a claim
    /// about it.</para>
    ///
    /// <para><see cref="SurfaceAlt"/> deliberately does NOT go through here: it
    /// is a second step off the SAME L*, and folding its ±4 into this helper
    /// would give it a parameter whose only caller passes zero.</para></summary>
    private static Color Raised(Color ground)
    {
        return RaisedOf(ground);
    }

    /// <summary>The raise of an arbitrary ground, for a caller that is handed the
    /// page's colour and not the published tokens (the dial's popped-sector label,
    /// <c>DialRing.PopLabel</c>): exactly what <see cref="PageSurface"/> is for
    /// <see cref="PageGround"/> and <see cref="Surface"/> for the shell's.</summary>
    public static Color RaisedOf(Color ground)
    {
        var (L, a, b) = ToLab(ground);
        // A near-white page needs a DARKER raised surface; anything else needs a
        // lighter one. Without the split, paper would get a white-on-white disc.
        return FromLab(L > 80 ? L - 15 : L + 18, a * 0.55, b * 0.55);
    }

    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    /// <summary>What an ALPHA mark actually resolves to over a given ground.
    ///
    /// <para>A muted ink is not a colour, it is an alpha, and its contrast has
    /// to be measured on what it composites to. tools/PanelProof carried its own
    /// copy of this arithmetic; a second copy of a formula is how two surfaces
    /// come to disagree about one page, which is the reason
    /// <see cref="Contrast"/> lives here too.</para></summary>
    public static Color Over(Color mark, Color ground)
    {
        double f = mark.A / 255.0;
        static byte C(byte m, byte g, double f) => (byte)Math.Clamp(Math.Round(g + (m - g) * f), 0, 255);
        return Color.FromArgb(255, C(mark.R, ground.R, f), C(mark.G, ground.G, f), C(mark.B, ground.B, f));
    }

    /// <summary>2.1: A MUTED INK WITH A FLOOR - the alpha is raised, never the
    /// colour, until what it composites to clears
    /// <see cref="Quill.Controls.PagePlate.MarkFloor"/> against its ground.
    ///
    /// <para><b>Why it needs one at all, measured rather than assumed.</b> A
    /// muted ink composites TOWARD its ground, so it always loses ratio against
    /// the solid ink it is made from. On the six light stocks
    /// <see cref="OnPage"/> is 14.5:1 or better and alpha 140 still leaves 3.8:1,
    /// so nothing happens. On Blueprint and Brown Paper the solid ink is only
    /// 3.76:1 and 3.66:1 to begin with - §7 rules those two carry WHITE chrome
    /// on a mid-tone paper - and alpha 140 collapses that to <b>2.18:1</b> and
    /// <b>2.16:1</b>. tools/PanelProof section 10 is what found it.</para>
    ///
    /// <para><b>That failure is OLDER than the token.</b> Under a pinned dark
    /// shell <see cref="OnSurface"/> is already <c>#F2F2F2</c> on those two
    /// papers, so <see cref="OnSurfaceMuted"/> was the same colour at the same
    /// ratio before any of this. 2.1 did not cause it and does not worsen it -
    /// but §0 says a mark under 3:1 is flagged rather than shipped, and the
    /// harness that can now see it is the reason it stops being shipped.</para>
    ///
    /// <para><b>The alpha moves, not the hue.</b> Lifting L* instead - §29's
    /// method for a seat - would abandon §7's ruling that these two papers carry
    /// WHITE chrome by walking the ink toward the paper's own lightness. Raising
    /// alpha keeps the ruling's colour exactly and only makes the mark less
    /// translucent, which is the smallest change that reaches the floor. It
    /// terminates because alpha 255 IS the solid ink, and
    /// <see cref="Quill.Controls.PagePlate.Ink"/> clears the floor on all nine
    /// shipped papers by construction; if a CUSTOM page ever defeats even that,
    /// the solid ink is returned and the caller is no worse off than the
    /// heading beside it.</para></summary>
    private static Color MutedWithFloor(Color ink, Color ground, byte from) =>
        MutedWithFloor(ink, ground, from, Quill.Controls.PagePlate.MarkFloor);

    /// <summary>The same walk to an explicit floor - §59.3 holds a caption that
    /// has to be read to <see cref="TextFloor"/> rather than to the 3:1 mark
    /// floor.</summary>
    private static Color MutedWithFloor(Color ink, Color ground, byte from, double floor)
    {
        for (int a = from; a < 255; a++)
        {
            var c = WithAlpha(ink, (byte)a);
            if (Contrast(Over(c, ground), ground) >= floor) return c;
        }
        return WithAlpha(ink, 255);
    }

    /// <summary>CIE L*, perceptual lightness on 0..100.
    ///
    /// <para>NOT interchangeable with <see cref="Luminance"/>, and §24 turns on
    /// the difference. Luminance answers "does the chrome have to invert?" and
    /// puts Blueprint (0.199) and Brown Paper (0.206) firmly on the dark side,
    /// which is what §7 requires. L* answers "is this page blackish or
    /// lightish?" and puts the same two at 51.7 and 52.5 - just above the
    /// perceptual midpoint - while Darkprint sits at 17.3. Both are right about
    /// their own question. Exposed here rather than recomputed elsewhere because
    /// there is already exactly one CIELAB implementation in this file and a
    /// second copy is how two surfaces come to disagree about one page.</para></summary>
    public static double Lightness(Color c) => ToLab(c).L;

    /// <summary>The same colour at a different CIE lightness - a/b, i.e. hue and
    /// chroma, are carried through untouched.
    ///
    /// <para>§27's separation floor needs exactly this: a panel whose mix has
    /// collapsed onto its page has to be pushed OFF the page without being
    /// repainted grey. Shifting L* in CIELAB keeps hue and saturation put;
    /// shifting it in HSL does not, which is the reason this file has a CIELAB
    /// implementation at all - and the reason this helper lives here rather than
    /// beside the caller, where it would be the second copy of it.</para>
    ///
    /// <para>The round trip is not exact at the gamut edge: a colour whose a/b
    /// cannot be realised at the requested L* is clipped by <c>FromLab</c>'s
    /// per-channel clamp, so the result can come back a shade off the L* asked
    /// for. Callers that need the guarantee must re-measure, and §27's harness
    /// does.</para></summary>
    public static Color WithLightness(Color c, double lStar)
    {
        var (_, a, b) = ToLab(c);
        return FromLab(Math.Clamp(lStar, 0, 100), a, b);
    }

    /// <summary>Relative luminance, gamma-correct. Averaging the raw bytes is
    /// wrong by enough to put Brown Paper on the wrong side of the threshold.</summary>
    public static double Luminance(Color c)
    {
        static double Lin(double v) { v /= 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    // ---- CIELAB, D65. Shifting lightness in L* keeps hue and saturation put;
    // shifting it in HSL does not, which is why blue grounds used to grey out.
    private static (double L, double a, double b) ToLab(Color c)
    {
        static double Lin(double v) { v /= 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        double r = Lin(c.R), g = Lin(c.G), bl = Lin(c.B);
        double x = (0.4124 * r + 0.3576 * g + 0.1805 * bl) / 0.95047;
        double y = 0.2126 * r + 0.7152 * g + 0.0722 * bl;
        double z = (0.0193 * r + 0.1192 * g + 0.9505 * bl) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t) + (16.0 / 116.0);
        double fx = F(x), fy = F(y), fz = F(z);
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    private static Color FromLab(double L, double a, double b)
    {
        L = Math.Clamp(L, 0, 100);
        double fy = (L + 16) / 116, fx = fy + a / 500, fz = fy - b / 200;
        static double G(double t) => t * t * t > 0.008856 ? t * t * t : (t - 16.0 / 116.0) / 7.787;
        double x = G(fx) * 0.95047, y = G(fy), z = G(fz) * 1.08883;
        double r = 3.2406 * x - 1.5372 * y - 0.4986 * z;
        double gg = -0.9689 * x + 1.8758 * y + 0.0415 * z;
        double bb = 0.0557 * x - 0.2040 * y + 1.0570 * z;
        static byte S(double v)
        {
            v = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(Math.Max(v, 0), 1 / 2.4) - 0.055;
            return (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        }
        return Color.FromArgb(255, S(r), S(gg), S(bb));
    }
}
