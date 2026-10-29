using System;
using Quill.Services;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// §60: THE DIAL'S COLOURS - the pure half, with no WinUI and no Win2D in it, so
/// that <c>tools/DialProof</c> can link this file and measure the very colours
/// and the very pixels <see cref="ToolWheel"/> paints with.
///
/// <para><b>OWNER RULING 2026-10-29 (60.15) REVERSES THE 2026-09-29 RING.</b>
/// "Make the pens and tool icons have an opaque background that mimic the page
/// colour (as you can see in the picture the circles look horrible)". Every pen
/// and tool - and the empty cell's + - sits on an OPAQUE DISC in the EXACT colour
/// of the page, carrying the page's grain, standing out against the RING, and the
/// RING keeps the look it has on main (the shell's, §7 / §1.1). The 2026-09-29
/// design - the ring in the page's colour plus grain, the seats a different page
/// tone - is gone: <see cref="Fill"/> and the grain now belong to the DISCS.</para>
///
/// <para><b>Two keyings, and they are not the same thing.</b> The DISC is keyed to
/// the PAGE (<c>PagePlate.Ground(page)</c>, never <c>PageTheme.Ground</c>, which
/// on the default <c>ThemeSource = "Manual"</c> is one fixed shell colour that
/// knows nothing about the paper, §24). The RING is keyed to the SHELL, as on
/// main: transparent over the page and the dial's shadow under a dark shell, the
/// shell's grey (<c>PagePlate.RingFill</c>) under a light one. What stands on the
/// ring - its hairlines, hover wash and size labels - uses the shell's ink
/// wherever that is legible on what the ring really is (so a dark shell over a
/// dark paper is byte-for-byte main), and the page's ink where the shell's is not
/// (the default dark shell over WHITE paper: near-white digits on a near-white
/// ring, which main shipped).</para>
///
/// <para><b>The grain, and the one measure it is stated in.</b> Contrast is a
/// property of lightness, so it is stated in L*: the grain's PEAK-TO-PEAK SPREAD
/// is <see cref="GrainSpread"/> = 4.0 L* on every paper (4% of the 0..100 scale),
/// which for the uniform noise used is a standard deviation of 4 / sqrt(12) =
/// 1.15 L*. It is ONE colour: a single ink laid over the page colour at a
/// per-pixel alpha from 0 to the peak <see cref="GrainPeakAlpha"/>, which is
/// searched per ground so the spread comes out at 4.0 L* on a pale paper and on a
/// near-black one alike. The hue never moves, only the lightness does.</para>
///
/// <para><b>Why the grain is a bitmap, and why this bitmap.</b> XAML has no tiling
/// brush, and an <c>ImageBrush</c> would map the bitmap to each ellipse's own
/// bounding box and need pre-scaling against the dial's render transform. So the
/// grain is ONE small <c>Image</c> per disc, the disc's own size, drawn above the
/// disc's fill and below its glyph, whose pixels carry the disc's circle
/// (anti-aliased, so no mask is needed) and the grain's alpha. The ten share one
/// bitmap, baked ONCE per (page colour, size) at ONE TEXEL PER PHYSICAL PIXEL -
/// and only once the display's rasterization scale is known (the first bake used
/// to run before it was, at one texel per DIP stretched 2x: the soft grain the
/// screen run found at launch, D2).</para>
/// </summary>
public static class DialRing
{
    /// <summary>The grain's peak-to-peak spread, in L*. "About 4% contrast"; L*
    /// runs 0..100, so 4% of it is 4.0.</summary>
    public const double GrainSpread = 4.0;

    /// <summary>The least L* the ring's hover wash must lift or sink it. Main's
    /// own wash (26/255 of the ink on a dark ring, 7% of it on a light one) is the
    /// start of the search and stays wherever it already clears this.</summary>
    public const double HoverFloor = 4.5;

    /// <summary>The least L* a separator hairline, and the outer hairline, must
    /// stand off the ring. The separator was gated at 10 and the screen measured
    /// 9.0 to 10.6 on Blueprint and Brown Paper (A2): the model and the
    /// compositor differ by about one L*, so the model aims two above the bar.</summary>
    public const double SeparatorFloor = 12.0;
    public const double EdgeFloor = 22.0;

    /// <summary>Main's alphas for the two hairlines (§1.1's Outline, 36 = 14% of
    /// the ink, and "Outline at 40%", 92 = 36%): where each search starts.</summary>
    public const byte SeparatorAlpha0 = 36;
    public const byte EdgeAlpha0 = 92;

    /// <summary>Main's hover wash: 26/255 of the ink over a transparent (dark)
    /// ring, 18/255 = 7% of it mixed into an opaque (light) one.</summary>
    public const byte HoverAlphaDark0 = 26;
    public const byte HoverAlphaLight0 = 18;

    /// <summary>Text on the ring (the size labels): WCAG's body-text floor.</summary>
    public const double TextFloor = 4.5;

    /// <summary>A glyph on a disc: WCAG's non-text floor.</summary>
    public const double GlyphFloor = 3.0;

    /// <summary>The popped sector against the ring it is pulled out of and against
    /// the disc standing on it. WCAG's 3:1 holds on every paper and app theme but
    /// one: a DARK paper under a LIGHT shell (Darkprint with the pinned light
    /// theme) has a light ring and a dark disc, and the best ONE fill can do
    /// against both is 2.9:1 (a mid tone). The gate is 2.8.</summary>
    public const double PopFloor = 2.8;

    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Black = Color.FromArgb(255, 0, 0, 0);

    // ---------------------------------------------------------------------
    // The disc: the page's colour, exactly, opaque
    // ---------------------------------------------------------------------

    /// <summary>What every disc's fill is: the page's own ground, opaque, byte for
    /// byte. No tone, no tint, no branch.</summary>
    public static Color Fill(Color pageGround) =>
        Color.FromArgb(255, pageGround.R, pageGround.G, pageGround.B);

    // ---------------------------------------------------------------------
    // The grain
    // ---------------------------------------------------------------------

    /// <summary>Below this best-case contrast of pure white or black against the
    /// page the grain stops following the page's side and moves AWAY from the
    /// better of the two inks instead. Blueprint and Brown Paper sit at 4.6:1 at
    /// best, so a grain that darkened them would put a black glyph under its own
    /// floor on its darkest specks.</summary>
    public const double GrainMargin = 6.0;

    /// <summary>True when the grain is dark specks, false when it is light ones.
    /// Normally the page's own side - dark specks on a light page, light specks
    /// on a dark one, by <see cref="PagePlate.BaseIsDark"/>'s L* split - and, on a
    /// mid-tone ground where neither ink clears <see cref="GrainMargin"/>, away
    /// from the better ink (a white glyph: darken; a black one: lighten), so the
    /// grain can only add contrast to what stands on it.</summary>
    public static bool GrainDarkens(Color ground)
    {
        var flat = Fill(ground);
        double w = PagePlate.Contrast(White, flat), b = PagePlate.Contrast(Black, flat);
        if (Math.Max(w, b) < GrainMargin) return w > b;
        return !PagePlate.BaseIsDark(ground);
    }

    /// <summary>The grain's single colour.</summary>
    public static Color GrainInk(Color ground) => GrainDarkens(ground) ? Black : White;

    /// <summary>The grain's strongest pixel: ground with the ink at
    /// <paramref name="alpha"/> over it.</summary>
    public static Color GrainAt(Color ground, int alpha) =>
        PageTheme.Over(PageTheme.WithAlpha(GrainInk(ground), (byte)Math.Clamp(alpha, 0, 255)), ground);

    /// <summary>The peak alpha, 1..255, whose strongest pixel stands
    /// <see cref="GrainSpread"/> L* from the ground (the nearest whole alpha - the
    /// compositor works in bytes, so the measure is taken on bytes).</summary>
    public static int GrainPeakAlpha(Color ground)
    {
        double l0 = PageTheme.Lightness(ground);
        int best = 1; double bestErr = double.MaxValue;
        for (int a = 1; a <= 255; a++)
        {
            double d = Math.Abs(PageTheme.Lightness(GrainAt(ground, a)) - l0);
            double err = Math.Abs(d - GrainSpread);
            if (err < bestErr) { bestErr = err; best = a; }
            if (d > GrainSpread + 1) break;
        }
        return best;
    }

    /// <summary>The noise's own seed - fixed, so the grain is the same grain on
    /// every launch and every repaint: still, not shimmering.</summary>
    public const uint GrainSeed = 0x51D1A15u;

    /// <summary>A pixel's alpha level, 0..<paramref name="peak"/>, from its
    /// coordinates alone (an integer hash, uniform over the levels).</summary>
    public static int GrainLevel(int x, int y, int peak)
    {
        uint h = (uint)x * 0x9E3779B1u ^ (uint)y * 0x85EBCA6Bu ^ GrainSeed;
        h ^= h >> 15; h *= 0x2C1B3C6Du;
        h ^= h >> 12; h *= 0x297A2D39u;
        h ^= h >> 15;
        return (int)(h % (uint)(peak + 1));
    }

    /// <summary>The overlay of ONE disc, as premultiplied BGRA bytes, one texel per
    /// physical pixel: <paramref name="px"/> square, the circle filling it. A
    /// texel's alpha is its grain level times how much of that texel the circle
    /// covers (a one-pixel ramp at the rim), so the bitmap is its own mask and
    /// nothing outside the circle is painted.</summary>
    public static byte[] BakeDisc(Color ground, int px)
    {
        int peak = GrainPeakAlpha(ground);
        bool light = !GrainDarkens(ground);       // white ink: premultiplied colour = alpha
        double c = px / 2.0, rout = px / 2.0;
        var buf = new byte[px * px * 4];
        for (int y = 0; y < px; y++)
        {
            double dy = y + 0.5 - c;
            for (int x = 0; x < px; x++)
            {
                double dx = x + 0.5 - c;
                double d = Math.Sqrt(dx * dx + dy * dy);
                double cover = Math.Clamp(rout - d + 0.5, 0, 1);
                if (cover <= 0) continue;
                int a = (int)Math.Round(GrainLevel(x, y, peak) * cover);
                if (a == 0) continue;
                int i = (y * px + x) * 4;
                byte v = light ? (byte)a : (byte)0;
                buf[i] = v; buf[i + 1] = v; buf[i + 2] = v; buf[i + 3] = (byte)a;
            }
        }
        return buf;
    }

    /// <summary>What the eye sees at one texel of a baked overlay: the ground with
    /// the texel composited over it. (The compositor does this on the GPU; this is
    /// the same arithmetic on bytes, for the harness.)</summary>
    public static Color Seen(Color ground, byte b, byte g, byte r, byte a)
    {
        if (a == 0) return Fill(ground);
        // premultiplied: out = src + dst * (1 - a)
        double f = 1 - a / 255.0;
        static byte C(byte s, byte d, double f) => (byte)Math.Clamp(Math.Round(s + d * f), 0, 255);
        return Color.FromArgb(255, C(r, ground.R, f), C(g, ground.G, f), C(b, ground.B, f));
    }

    /// <summary>The page's own ink: the colour a mark on this page is drawn in
    /// (<see cref="PagePlate.Ink"/>, which is <c>PageTheme.OnPage</c>).</summary>
    public static Color PageInk(Color ground) => PagePlate.Ink(ground);

    /// <summary>The disc's palest-to-darkest pixels: the ground, and the ground
    /// under the grain's strongest alpha. A glyph has to hold its contrast against
    /// both ends.</summary>
    public static (Color Flat, Color Peak) Pixels(Color ground) =>
        (Fill(ground), GrainAt(ground, GrainPeakAlpha(ground)));

    private static double Worst(Color mark, Color ground)
    {
        var (flat, peak) = Pixels(ground);
        return Math.Min(PagePlate.Contrast(mark, flat), PagePlate.Contrast(mark, peak));
    }

    // ---------------------------------------------------------------------
    // What stands on a disc
    // ---------------------------------------------------------------------

    /// <summary>The neutral glyphs' ink (eraser, lasso, text, the others, and the
    /// +): the PAGE's ink, which is what a mark on this page is drawn in, held to
    /// <see cref="GlyphFloor"/> at both ends of the grain (moved along L* only
    /// where it is not - <see cref="PageTheme.LegibleOn"/>).</summary>
    public static Color GlyphInk(Color ground)
    {
        var (flat, peak) = Pixels(ground);
        return PageTheme.LegibleOn(PageInk(ground), GlyphFloor, flat, peak);
    }

    /// <summary>The colour of the outline a pen glyph is given when its own
    /// colour is not <see cref="GlyphFloor"/> off the disc: white or black,
    /// whichever stands further off the disc's worse pixel (ties to white).
    /// BestInk's two candidates, as the pen-icon ruling has it (branch
    /// penicon-outline-contrast, 9267a9e) - and never worse than 4.58:1.</summary>
    public static Color OutlineInk(Color ground) =>
        Worst(White, ground) >= Worst(Black, ground) ? White : Black;

    /// <summary>A pen glyph: the pen's own colour, and the outline it needs. The
    /// outline is null where the pen colour already stands <see cref="GlyphFloor"/>
    /// off the disc at both ends of the grain - only the pens that fall under it
    /// get one.</summary>
    public static (Color Fill, Color? Outline) PenGlyph(Color ground, Color pen)
    {
        pen = Color.FromArgb(255, pen.R, pen.G, pen.B);
        return Worst(pen, ground) >= GlyphFloor ? (pen, null) : (pen, OutlineInk(ground));
    }

    /// <summary>The empty cell's + (the glyph ink) as an opacity: 45% - it has
    /// always read as "not assigned yet" - wherever that already stands
    /// <see cref="GlyphFloor"/> off the disc at both ends of the grain, otherwise
    /// the least in 5% steps that does (never above 1).</summary>
    public const double PlusOpacity0 = 0.45;
    public static double PlusOpacity(Color ground)
    {
        var (flat, peak) = Pixels(ground);
        var ink = GlyphInk(ground);
        for (int step = 0; step <= 11; step++)
        {
            double a = Math.Min(1.0, PlusOpacity0 + step * 0.05);
            byte al = (byte)Math.Round(255 * a);
            double worst = Math.Min(PagePlate.Contrast(PageTheme.Over(PageTheme.WithAlpha(ink, al), flat), flat),
                                    PagePlate.Contrast(PageTheme.Over(PageTheme.WithAlpha(ink, al), peak), peak));
            if (worst >= GlyphFloor || a >= 1.0) return a;
        }
        return 1.0;
    }

    /// <summary>Everything a disc needs for ONE page colour. Cached by the
    /// colour's bytes: the searches walk up to 255 alphas through a Lab
    /// conversion each.</summary>
    public readonly record struct DiscLook(Color Fill, int PeakAlpha, Color Ink, Color Outline, double PlusOpacity);

    private static readonly System.Collections.Generic.Dictionary<uint, DiscLook> DiscCache = new();

    public static DiscLook Discs(Color ground)
    {
        uint key = ((uint)ground.R << 16) | ((uint)ground.G << 8) | ground.B;
        lock (DiscCache)
        {
            if (DiscCache.TryGetValue(key, out var hit)) return hit;
            var look = new DiscLook(Fill(ground), GrainPeakAlpha(ground), GlyphInk(ground), OutlineInk(ground), PlusOpacity(ground));
            if (DiscCache.Count > 64) DiscCache.Clear();      // a colour picker drags through thousands
            DiscCache[key] = look;
            return look;
        }
    }

    // ---------------------------------------------------------------------
    // The ring: main's look, the shell's
    // ---------------------------------------------------------------------

    /// <summary>The shell's four tokens the ring is keyed to
    /// (<c>PageTheme.OnSurface</c>, <c>Surface</c>, <c>Ground</c>,
    /// <c>IsDark</c>) - passed in, so the harness can set the shell, and the page,
    /// independently.</summary>
    public readonly record struct Shell(Color OnSurface, Color Surface, Color Ground, bool Dark);

    public static Shell ShellNow() =>
        new(PageTheme.OnSurface, PageTheme.Surface, PageTheme.Ground, PageTheme.IsDark);

    /// <summary>What the ring really is, as one opaque colour a mark can be
    /// measured on: under a dark shell the ring has no fill and shows the page
    /// through the dial's own shadow (<see cref="PagePlate.SeatBackdrop"/>);
    /// under a light one it is <c>PagePlate.RingFill</c>.</summary>
    public static Color RingBackdrop(Color ground, Shell s) =>
        s.Dark ? PagePlate.SeatBackdrop(ground) : PagePlate.RingFill(s.Surface, s.Ground);

    /// <summary>MAIN'S RING FILL: nothing on a dark shell (the ring shows the page
    /// and the shadow), the shell's grey on a light one.</summary>
    public static Color RingFillOf(Shell s) =>
        s.Dark ? Color.FromArgb(0, 0, 0, 0) : PagePlate.RingFill(s.Surface, s.Ground);

    /// <summary>The ink of everything that stands on the ring (size labels,
    /// hairlines, the hover wash): the shell's own OnSurface wherever it holds
    /// <see cref="TextFloor"/> on what the ring really is - every case where the
    /// shell and the page agree, and so every case main got right - otherwise the
    /// page's ink where that does, otherwise pure white or black.</summary>
    public static Color RingInk(Color ground, Shell s)
    {
        var back = RingBackdrop(ground, s);
        if (PagePlate.Contrast(s.OnSurface, back) >= TextFloor) return s.OnSurface;
        var page = PageInk(ground);
        if (PagePlate.Contrast(page, back) >= TextFloor) return page;
        return PagePlate.Contrast(White, back) >= PagePlate.Contrast(Black, back) ? White : Black;
    }

    /// <summary>A hairline in <paramref name="ink"/> at the least alpha, from
    /// <paramref name="from"/>, that stands <paramref name="floor"/> L* off the
    /// ring.</summary>
    private static Color Hairline(Color back, Color ink, byte from, double floor)
    {
        double l0 = PageTheme.Lightness(back);
        for (int a = from; a <= 255; a++)
        {
            var line = PageTheme.WithAlpha(ink, (byte)a);
            if (Math.Abs(PageTheme.Lightness(PageTheme.Over(line, back)) - l0) >= floor) return line;
        }
        return PageTheme.WithAlpha(ink, 255);
    }

    /// <summary>The wash over a sector under the pointer. Over a transparent
    /// (dark) ring it is main's translucent wash and composites onto the page;
    /// over an opaque one it is main's 7% mix, opaque. Either way raised from main's
    /// start only as far as <see cref="HoverFloor"/> needs, in L*, on what the ring
    /// really is.</summary>
    private static Color HoverOf(Color back, Color ink, bool dark)
    {
        double l0 = PageTheme.Lightness(back);
        byte start = dark ? HoverAlphaDark0 : HoverAlphaLight0;
        for (int a = start; a <= 160; a++)
        {
            var wash = PageTheme.WithAlpha(ink, (byte)a);
            var seen = PageTheme.Over(wash, back);
            if (Math.Abs(PageTheme.Lightness(seen) - l0) >= HoverFloor)
                return dark ? wash : seen;
        }
        var last = PageTheme.WithAlpha(ink, 160);
        return dark ? last : PageTheme.Over(last, back);
    }

    /// <summary>The popped sector's fill. Main's is the shell's OnSurface; it stays
    /// wherever it stands <see cref="PopFloor"/> off BOTH the ring it is pulled out
    /// of and the page-coloured disc that rides on it (the dark shell over white
    /// paper: a near-white sector over a near-white ring and a white disc,
    /// 1.09:1). Otherwise the page's ink, if that does. Otherwise (a DARK paper
    /// under a LIGHT shell: a light ring and a dark disc, which no ink of either
    /// side stands off) the shell's ink moved along L* to the nearest value that
    /// does, or - where none stands both off by <see cref="PopFloor"/> - the one
    /// that stands them off equally (the best one fill can do).</summary>
    public static Color PopFill(Color ground, Shell s)
    {
        var back = RingBackdrop(ground, s);
        double Both(Color c) => Math.Min(PagePlate.Contrast(c, back), Worst(c, ground));
        if (Both(s.OnSurface) >= PopFloor) return s.OnSurface;
        var page = PageInk(ground);
        if (Both(page) >= PopFloor) return page;
        double lo = 0, hi = 100;                       // Both() rises then falls along L*: ternary search for its top
        for (int i = 0; i < 48; i++)
        {
            double a = lo + (hi - lo) / 3, b = hi - (hi - lo) / 3;
            if (Both(PageTheme.WithLightness(s.OnSurface, a)) < Both(PageTheme.WithLightness(s.OnSurface, b))) lo = a; else hi = b;
        }
        return PageTheme.WithLightness(s.OnSurface, (lo + hi) / 2);
    }

    /// <summary>The popped sector's size label: the page's raised surface
    /// (<c>PageTheme.RaisedOf</c>), moved along L* only as far as
    /// <see cref="TextFloor"/> needs against the sector's fill.</summary>
    public static Color PopLabel(Color ground, Color popFill) =>
        PageTheme.LegibleOn(PageTheme.RaisedOf(ground), TextFloor, popFill);

    /// <summary>Everything the ring needs for ONE (page, shell) pair.</summary>
    public readonly record struct RingLook(Color Fill, Color Backdrop, Color Ink, Color Hover,
                                           Color Separator, Color Edge, Color PopFill, Color PopLabel);

    private static readonly System.Collections.Generic.Dictionary<(uint, uint, uint, uint, bool), RingLook> RingCache = new();

    private static uint Key(Color c) => ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    public static RingLook Ring(Color ground, Shell s)
    {
        var key = (Key(ground), Key(s.OnSurface), Key(s.Surface), Key(s.Ground), s.Dark);
        lock (RingCache)
        {
            if (RingCache.TryGetValue(key, out var hit)) return hit;
            var back = RingBackdrop(ground, s);
            var ink = RingInk(ground, s);
            var pop = PopFill(ground, s);
            var look = new RingLook(RingFillOf(s), back, ink, HoverOf(back, ink, s.Dark),
                                    Hairline(back, ink, SeparatorAlpha0, SeparatorFloor),
                                    Hairline(back, ink, EdgeAlpha0, EdgeFloor),
                                    pop, PopLabel(ground, pop));
            if (RingCache.Count > 256) RingCache.Clear();
            RingCache[key] = look;
            return look;
        }
    }
}
