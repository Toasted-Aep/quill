using System;
using Quill.Services;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// §60 (the owner's ruling of 2026-09-29, "Dial, menus, pen row"): THE DIAL'S
/// OUTER RING IS NEVER TRANSPARENT - the pure half, with no WinUI and no Win2D in
/// it, so that <c>tools/DialProof</c> can link this file and measure the very
/// colours and the very pixels <see cref="ToolWheel"/> paints with.
///
/// <para><b>The ruling.</b> "The ring's tool sectors are never transparent:
/// filled with the page background colour plus a fine, still, single-colour
/// grain like paper tooth (about 4% contrast) so the buttons read as solid and
/// distinct. Light pages change from their light-grey ring to this too."
/// <i>This overrules §7 and §17.4 for the RING'S FILL ONLY</i>: on a dark ground
/// the ring went fully transparent and light pages took a light grey mixed from
/// the SHELL's tokens. The seats, the marks and the popped sector keep §17.19 and
/// §1.2 as they were.</para>
///
/// <para><b>"The page background", and not the shell.</b> The fill is the
/// ground of the page the user is drawing on - <c>PagePlate.Ground(page)</c>,
/// which <see cref="ToolWheel"/> already hands the inner disc and the seats -
/// and never <c>PageTheme.Ground</c>, which on the default
/// <c>ThemeSource = "Manual"</c> is one fixed shell colour that knows nothing
/// about the paper (§24). Everything that stands ON the ring is keyed to that
/// same ground for the same reason: the hover wash, the separators, the outer
/// hairline and the size labels. Before this section they took the shell's ink,
/// which was right only while the ring was keyed to the shell too.</para>
///
/// <para><b>The grain, and the one measure it is stated in.</b> Contrast is a
/// property of lightness, so it is stated in L*: the grain's PEAK-TO-PEAK SPREAD
/// is <see cref="GrainSpread"/> = 4.0 L* on every paper (4% of the 0..100 scale),
/// which for the uniform noise used is a standard deviation of 4 / sqrt(12) =
/// 1.15 L*. It is ONE colour: a single ink, black on a light page and white on a
/// dark one (<see cref="GrainInk"/>, chosen by the same L* split every plate in
/// <see cref="PagePlate"/> uses), laid over the page colour at a per-pixel alpha
/// from 0 to the peak <see cref="GrainPeakAlpha"/>, which is searched per ground
/// so the spread comes out at 4.0 L* on a pale paper and on a near-black one
/// alike - a fixed alpha would be 4 L* on one and 1 on another. The hue never
/// moves, only the lightness does. The mean sits half the spread (2.0 L*) toward
/// the ink, which is what makes a ring of "page colour plus tooth" a hair
/// off the page and so a ring at all.</para>
///
/// <para><b>Why the grain is a bitmap, and why this bitmap.</b> The dial is XAML
/// <c>Path</c> geometry (no Win2D, nothing in InkSurface - the ink renderer pays
/// nothing for chrome), and XAML has no tiling brush: an <c>ImageBrush</c> on
/// each of ten sector paths would map the bitmap to each path's own bounding
/// box and would have to be pre-scaled against the dial's render transform. So
/// the grain is ONE overlay <c>Image</c> the size of the dial, drawn above the
/// ten sector fills and below the seats, marks and the popped sector, whose
/// pixels carry the ring's own annulus (anti-aliased, so no mask is needed) and
/// the grain's alpha. Being an overlay, the hover wash painted on a sector shows
/// through it, and the sector fills stay exact geometry. It is baked ONCE per
/// (page colour, size) at ONE TEXEL PER PHYSICAL PIXEL, so it is crisp at 200%
/// and stays still - nothing regenerates per frame and nothing shimmers - and
/// the app keeps the last few in a small cache.</para>
/// </summary>
public static class DialRing
{
    /// <summary>The grain's peak-to-peak spread, in L*. The ruling says "about 4%
    /// contrast"; L* runs 0..100, so 4% of it is 4.0.</summary>
    public const double GrainSpread = 4.0;

    /// <summary>How far the hover wash lifts or sinks a sector, in L*, and the
    /// floor the harness holds it to. The old comments measured -4.75 to -5.28 on
    /// the light grounds and +5.36 to +10.62 on the dark ones; this is one cue of
    /// one size on every paper, and never under the old light figure.</summary>
    public const double HoverStep = 6.0;
    public const double HoverFloor = 5.0;

    /// <summary>The least L* a separator hairline must stand off the ring, and the
    /// outer hairline. Measured against the worst of the grain's own pixels, not
    /// the flat page colour.</summary>
    public const double SeparatorFloor = 10.0;
    public const double EdgeFloor = 22.0;

    /// <summary>The §1.1 alphas these two were drawn at: 36 (14%) and 92 (36%) of
    /// the ink. They are where each search starts, so a paper that already clears
    /// its floor there keeps exactly what it had.</summary>
    public const byte SeparatorAlpha0 = 36;
    public const byte EdgeAlpha0 = 92;

    /// <summary>Text on the ring (the size labels): WCAG's body-text floor.</summary>
    public const double TextFloor = 4.5;

    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Black = Color.FromArgb(255, 0, 0, 0);

    // ---------------------------------------------------------------------
    // The fill
    // ---------------------------------------------------------------------

    /// <summary>What every tool sector's fill is: the page's own ground, opaque.
    /// There is no dark branch and no light branch - that is the ruling.</summary>
    public static Color Fill(Color pageGround) =>
        Color.FromArgb(255, pageGround.R, pageGround.G, pageGround.B);

    // ---------------------------------------------------------------------
    // The grain
    // ---------------------------------------------------------------------

    /// <summary>The best contrast pure white or pure black can have with a flat
    /// ring below which the grain stops following the page's side and moves AWAY
    /// from the size labels' ink instead. Blueprint and Brown Paper sit at 4.6:1
    /// at best, so a grain that darkened them would put the black label under
    /// 4.5:1 on its darkest specks (4.34 and 4.43, measured).</summary>
    public const double GrainMargin = 6.0;

    /// <summary>True when the grain is dark specks, false when it is light ones.
    /// Normally the page's own side - dark specks on a light page, light specks
    /// on a dark one, by <see cref="PagePlate.BaseIsDark"/>'s L* split - and, on a
    /// mid-tone ground where neither ink clears <see cref="GrainMargin"/>, away
    /// from the better label ink (a white label: darken; a black one: lighten),
    /// so the grain can only add contrast to the text standing on it.</summary>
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

    /// <summary>The overlay for ONE paper, as premultiplied BGRA bytes, one texel
    /// per physical pixel: <paramref name="px"/> square, the dial's centre at its
    /// middle, the ring between <paramref name="ringIn"/> and
    /// <paramref name="ringOut"/> DIPs at <paramref name="pxPerDip"/> physical
    /// pixels to the DIP. A texel's alpha is its grain level times how much of
    /// that texel the ring covers (a one-pixel ramp at each edge), so the bitmap
    /// is its own mask and nothing outside the annulus is painted.</summary>
    public static byte[] Bake(Color ground, int px, double pxPerDip, double ringIn, double ringOut)
    {
        int peak = GrainPeakAlpha(ground);
        bool light = !GrainDarkens(ground);       // white ink: premultiplied colour = alpha
        double c = px / 2.0, rin = ringIn * pxPerDip, rout = ringOut * pxPerDip;
        var buf = new byte[px * px * 4];
        for (int y = 0; y < px; y++)
        {
            double dy = y + 0.5 - c;
            for (int x = 0; x < px; x++)
            {
                double dx = x + 0.5 - c;
                double d = Math.Sqrt(dx * dx + dy * dy);
                double cover = Math.Clamp(d - rin + 0.5, 0, 1) * Math.Clamp(rout - d + 0.5, 0, 1);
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

    // ---------------------------------------------------------------------
    // What stands on the ring
    // ---------------------------------------------------------------------

    /// <summary>The page's own ink: the colour a mark on this page is drawn in
    /// (<see cref="PagePlate.Ink"/>, which is <c>PageTheme.OnPage</c>).</summary>
    public static Color PageInk(Color ground) => PagePlate.Ink(ground);

    /// <summary>The ring's palest-to-darkest pixels: the ground, and the ground
    /// under the grain's strongest alpha. Anything standing on the ring has to
    /// hold its contrast against both ends.</summary>
    public static (Color Flat, Color Peak) Pixels(Color ground) =>
        (Fill(ground), GrainAt(ground, GrainPeakAlpha(ground)));

    /// <summary>A sector under the pointer. The wash is the page's ink at the
    /// smallest alpha whose result stands <see cref="HoverStep"/> L* from the
    /// ring's flat colour (capped, in case a ground has no room to move). The
    /// sector's fill is <see cref="Fill"/> composited with this.</summary>
    public static Color HoverFill(Color ground)
    {
        var ring = Fill(ground);
        var ink = PageInk(ground);
        double l0 = PageTheme.Lightness(ring);
        for (int a = 1; a <= 160; a++)
        {
            var c = PageTheme.Over(PageTheme.WithAlpha(ink, (byte)a), ring);
            if (Math.Abs(PageTheme.Lightness(c) - l0) >= HoverStep) return c;
        }
        return PageTheme.Over(PageTheme.WithAlpha(ink, 160), ring);
    }

    /// <summary>A hairline in the page's ink at the least alpha, from
    /// <paramref name="from"/>, that stands <paramref name="floor"/> L* off the
    /// ring's WORST pixel (the grain's strongest, which lies nearest the ink).</summary>
    private static Color Hairline(Color ground, byte from, double floor)
    {
        var ink = PageInk(ground);
        var (flat, peak) = Pixels(ground);
        for (int a = from; a <= 255; a++)
        {
            var line = PageTheme.WithAlpha(ink, (byte)a);
            double worst = Math.Min(
                Math.Abs(PageTheme.Lightness(PageTheme.Over(line, flat)) - PageTheme.Lightness(flat)),
                Math.Abs(PageTheme.Lightness(PageTheme.Over(line, peak)) - PageTheme.Lightness(peak)));
            if (worst >= floor) return line;
        }
        return PageTheme.WithAlpha(ink, 255);
    }

    /// <summary>The hairline between two sectors (§1.1's "Outline").</summary>
    public static Color Separator(Color ground) => Hairline(ground, SeparatorAlpha0, SeparatorFloor);

    /// <summary>The ring's outer hairline (§1.1's "Outline at 40%").</summary>
    public static Color Edge(Color ground) => Hairline(ground, EdgeAlpha0, EdgeFloor);

    /// <summary>Everything the ring needs for ONE page colour, worked out once.
    /// The searches above walk up to 255 alphas through a Lab conversion each, so
    /// <see cref="ToolWheel"/> asks for this per repaint and the answer is cached
    /// by the colour's bytes.</summary>
    public readonly record struct Look(Color Fill, Color Hover, Color Separator, Color Edge,
                                       Color LabelInk, int PeakAlpha,
                                       Color Seat, Color PopFill, Color PopLabel, double PlusOpacity);

    private static readonly System.Collections.Generic.Dictionary<uint, Look> Cache = new();

    public static Look For(Color ground)
    {
        uint key = ((uint)ground.R << 16) | ((uint)ground.G << 8) | ground.B;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            var look = new Look(Fill(ground), HoverFill(ground), Separator(ground), Edge(ground),
                                LabelInk(ground), GrainPeakAlpha(ground),
                                Seat(ground), PopFill(ground), PopLabel(ground), PlusOpacity(ground));
            if (Cache.Count > 64) Cache.Clear();      // a colour picker drags through thousands
            Cache[key] = look;
            return look;
        }
    }

    // ---------------------------------------------------------------------
    // Orchestrator defaults 1 and 8 (2026-10-07, owner may overrule): the tool
    // seats, the popped sector and the empty cell's + stand on / against the RING,
    // which is the page's colour, and are keyed to the PAGE like the rest of it.
    // ---------------------------------------------------------------------

    /// <summary>The seat's floor against the ring: the same 2:1 as §34's floor
    /// against the shadow (<see cref="PagePlate.SeatFloor"/>), now measured on what
    /// the seat really stands on, at BOTH ends of the grain.</summary>
    public const double SeatFloor = PagePlate.SeatFloor;

    /// <summary>The empty cell's + (non-text mark): WCAG's 3:1.</summary>
    public const double PlusFloor = 3.0;

    /// <summary>The + of an empty cell has always been the label ink at 45%
    /// opacity; this is where the search starts and it stays at that wherever 45%
    /// already clears <see cref="PlusFloor"/>.</summary>
    public const double PlusOpacity0 = 0.45;

    private static double SeatWorst(Color seat, Color ground)
    {
        var (flat, peak) = Pixels(ground);
        return Math.Min(PagePlate.Contrast(seat, flat), PagePlate.Contrast(seat, peak));
    }

    /// <summary>DEFAULT 1, THE TOOL SEATS: <see cref="PagePlate.Seat(Color)"/> -
    /// §34's seat, floored at 2:1 against the dial's SHADOW over the page, which
    /// is what a seat stood on while the ring was transparent - moved along L*
    /// (the way §29/§34 move it, hue and chroma kept) only as far as it takes to
    /// stand <see cref="SeatFloor"/> off the RING, at the flat colour and at the
    /// grain's strongest pixel. Where §34's seat already clears (the six white
    /// stocks: about 3.05:1) it is returned UNTOUCHED, byte for byte; on Blueprint,
    /// Brown Paper and Darkprint, where it stood 1.5:1 to 1.8:1 off the ring, it
    /// moves.</summary>
    public static Color Seat(Color ground)
    {
        var seat = PagePlate.Seat(ground);
        if (SeatWorst(seat, ground) >= SeatFloor) return seat;
        var (flat, _) = Pixels(ground);
        double lg = PageTheme.Lightness(flat);
        double gap = PageTheme.Lightness(seat) - lg;
        double dir = gap > 0 ? 1 : gap < 0 ? -1 : (PagePlate.BaseIsDark(ground) ? 1 : -1);
        return Lift(seat, ground, dir) ?? Lift(seat, ground, -dir) ?? seat;
    }

    /// <summary>The least move of <paramref name="seat"/> along L* in
    /// <paramref name="dir"/> that clears the floor against both ring pixels; null
    /// when the far end cannot (the caller tries the other side). Bisection on a
    /// value that is only ever kept once MEASURED to clear.</summary>
    private static Color? Lift(Color seat, Color ground, double dir)
    {
        double lo = PageTheme.Lightness(seat), hi = dir > 0 ? 100 : 0;
        if (SeatWorst(PageTheme.WithLightness(seat, hi), ground) < SeatFloor) return null;
        for (int i = 0; i < 32; i++)
        {
            double mid = (lo + hi) / 2;
            if (SeatWorst(PageTheme.WithLightness(seat, mid), ground) >= SeatFloor) hi = mid; else lo = mid;
        }
        return PageTheme.WithLightness(seat, hi);
    }

    /// <summary>DEFAULT 1, THE POPPED SECTOR'S FILL: the PAGE's ink
    /// (<see cref="PageInk"/>, i.e. <c>PageTheme.OnPage</c>), not the shell's
    /// <c>OnSurface</c>. The two are the same colour wherever the page and the app
    /// theme agree which side of the line they are on (so nothing changes there);
    /// where they do not - the default dark shell over a white page - the shell's
    /// near-white fill stood 1.09:1 off the white ring.</summary>
    public static Color PopFill(Color ground) => PageInk(ground);

    /// <summary>DEFAULT 1, THE POPPED SECTOR'S LABEL: the page's raised surface
    /// (<c>PageTheme.PageSurface</c>'s own rule), moved along L* only as far as
    /// <see cref="TextFloor"/> needs against the pop fill. Byte-identical to the
    /// shell's <c>Surface</c> wherever the grounds agree and it already clears
    /// (Plain White and every other light stock).</summary>
    public static Color PopLabel(Color ground) =>
        PageTheme.LegibleOn(PageTheme.RaisedOf(ground), TextFloor, PopFill(ground));

    /// <summary>DEFAULT 8, THE EMPTY CELL'S +: the opacity of the + (the label ink),
    /// <see cref="PlusOpacity0"/> wherever that already stands
    /// <see cref="PlusFloor"/> off the ring at both ends of the grain, otherwise the
    /// least opacity in 5% steps that does (never above 1). It was 2.34:1 on
    /// Blueprint.</summary>
    public static double PlusOpacity(Color ground)
    {
        var (flat, peak) = Pixels(ground);
        var ink = LabelInk(ground);
        for (int step = 0; step <= 11; step++)
        {
            double a = Math.Min(1.0, PlusOpacity0 + step * 0.05);
            byte al = (byte)Math.Round(255 * a);
            double worst = Math.Min(PagePlate.Contrast(PageTheme.Over(PageTheme.WithAlpha(ink, al), flat), flat),
                                    PagePlate.Contrast(PageTheme.Over(PageTheme.WithAlpha(ink, al), peak), peak));
            if (worst >= PlusFloor || a >= 1.0) return a;
        }
        return 1.0;
    }

    /// <summary>The ink a size label (or the muted + of an empty cell) is drawn
    /// in on the ring: pure white or pure black, whichever holds the better
    /// contrast against the ring's worse pixel.</summary>
    public static Color LabelInk(Color ground)
    {
        var (flat, peak) = Pixels(ground);
        double W = Math.Min(PagePlate.Contrast(White, flat), PagePlate.Contrast(White, peak));
        double B = Math.Min(PagePlate.Contrast(Black, flat), PagePlate.Contrast(Black, peak));
        return W > B ? White : Black;
    }
}
