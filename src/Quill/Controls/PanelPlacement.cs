namespace Quill.Controls;

/// <summary>
/// §59.2 (TODO 8.21): WHERE A PANEL GOES - the pure half of
/// <see cref="PanelLayout"/>, with no WinUI and no Win2D in it, so that
/// <c>tools/PlacementProof</c> can link this file and check the very function
/// the app places panels with.
///
/// <para><b>The owner's ruling, 2026-09-26: "Panels open clear of the dial".</b>
/// When a panel opens it places itself where the dial is not; the dial never
/// moves. A panel the user has dragged stays where they put it unless it would
/// sit under the dial. Screen run 26 found the Layers panel's caption and first
/// row under the dial at its default dock (<c>vp26/p2a-layers-caption.png</c>).</para>
///
/// <para><b>Why the old solver let that happen - read, not run.</b> Three
/// separate holes, any one of which is enough:</para>
/// <list type="number">
/// <item>It gave up. When no single flush move (or one more nudge) cleared every
/// blocker, it returned the panel's home rectangle unchanged - overlapping
/// whatever it overlapped, the dial included. The Layers pane is ~490 DIP tall
/// and the window on screen was ~550 DIP of canvas under two chrome clusters, so
/// every candidate that cleared the clusters ran off the bottom edge and was
/// thrown away, and the panel was left on the dial.</item>
/// <item>It could not see the dial reliably. The dial joined as an element found
/// by automation id at startup, and PanelLayout re-flows on that element's OWN
/// Visibility - but the dial shows and hides by collapsing its parent layer, and
/// moves by changing a margin, and neither raises anything the solver listens
/// to.</item>
/// <item>Every obstacle counted the same. A panel that could not clear
/// everything had no notion that the dial is the one thing it must not sit
/// under.</item>
/// </list>
///
/// <para><b>What this does instead.</b> Candidates are the cartesian product of
/// every edge a panel can sit flush against - the host's margins, each
/// obstacle's four sides, the dial disc's four tangents, and the panel's own home
/// - so a position that needs two moves (clear the dial AND clear the chrome) is
/// a single candidate rather than a second search level. They are tried nearest
/// to home first. If none is clear at full height the panel is allowed to get
/// SHORTER (a bare pane scrolls inside itself), down to its minimum; if even that
/// fails it may overlap another movable panel, then anything but the dial. Only a
/// window too small to hold the panel beside the dial at all ends with an
/// overlap, and then it is the position that intrudes on the dial least.</para>
/// </summary>
public static class PanelPlacement
{
    /// <summary>Breathing room between two rectangles, in DIPs (PanelLayout's own
    /// figure, moved here unchanged).</summary>
    public const double Gap = 10;
    /// <summary>Overlaps smaller than this are not worth moving for.</summary>
    public const double Slack = 2;
    /// <summary>Distance kept from the host's edges.</summary>
    public const double EdgeMargin = 14;
    /// <summary>§59.2: air kept between a panel and the dial's disc - the same
    /// margin the dial's own dock keeps from the window edge, plus two.</summary>
    public const double DialMargin = 12;
    /// <summary>A shrink step. Fine enough that a panel gives up little more
    /// height than it has to; coarse enough that the search stays cheap.</summary>
    public const double ShrinkStep = 8;

    /// <summary>A rectangle in host DIPs.</summary>
    public readonly record struct Box(double X, double Y, double W, double H)
    {
        public double Right => X + W;
        public double Bottom => Y + H;
        public Box At(double x, double y) => new(x, y, W, H);
        public Box WithHeight(double h) => new(X, Y, W, h);
    }

    /// <summary>The dial's disc in host DIPs: centre and the radius of its
    /// outermost painted part.</summary>
    public readonly record struct Disc(double Cx, double Cy, double R);

    /// <summary>Which rule the answer satisfied. <see cref="ClearOfAll"/> is the
    /// normal case; the others are the documented fallbacks, most to least
    /// preferred.</summary>
    public enum Fit { ClearOfAll, OverMovablePanels, OverChrome, UnderDialLeast, Unplaced }

    public readonly record struct Result(Box Box, Fit Fit)
    {
        public bool ClearOfDial => Fit is Fit.ClearOfAll or Fit.OverMovablePanels or Fit.OverChrome;
    }

    /// <summary>§59.12 (TODO 8.21, screen run 27): the width a pane's content is
    /// LAID OUT at - the pane's width less the scrollbar gutter. Round 1 put the
    /// gutter on as a margin around content whose builders still set the full
    /// pane width, so every row was arranged 16 DIP narrower than it measured
    /// and was hard-clipped at the gutter (caption words cut, switches cut in
    /// half, a 100% thumb half hidden). The content is now given this width
    /// outright, so it wraps and stretches inside it and nothing is clipped.
    ///
    /// <para>§59.27: less the pane plate's own left and right padding
    /// (<paramref name="plateInset"/>, <c>CanvasPane.PlateInsetX</c>) as well.
    /// The plate keeps the pane's outer width and pads its content in, so a
    /// content width that still assumed the whole pane would be round 1's clip
    /// again, by the padding.</para></summary>
    public static double PaneContentWidth(double paneWidth, double gutter, double plateInset) =>
        Math.Max(0, paneWidth - plateInset - gutter);

    /// <summary>True when <paramref name="a"/> and <paramref name="b"/> overlap by
    /// more than <see cref="Slack"/> on both axes.</summary>
    public static bool Overlaps(Box a, Box b) =>
        a.X < b.Right - Slack && b.X < a.Right - Slack &&
        a.Y < b.Bottom - Slack && b.Y < a.Bottom - Slack;

    /// <summary>Distance from the disc's centre to the nearest point of the box
    /// (0 when the centre is inside it).</summary>
    public static double CentreToBox(Box b, Disc d)
    {
        double nx = System.Math.Clamp(d.Cx, b.X, b.Right);
        double ny = System.Math.Clamp(d.Cy, b.Y, b.Bottom);
        double dx = d.Cx - nx, dy = d.Cy - ny;
        return System.Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>§59.2's test: does the box come within
    /// <paramref name="margin"/> of the disc?</summary>
    public static bool HitsDisc(Box b, Disc d, double margin = DialMargin) =>
        CentreToBox(b, d) < d.R + margin - 0.01;

    /// <summary>Whether the box lies inside the host's margins.</summary>
    public static bool InHost(Box b, double hostW, double hostH) =>
        b.X >= EdgeMargin - 0.5 && b.Y >= EdgeMargin - 0.5 &&
        b.Right <= hostW - EdgeMargin + 0.5 && b.Bottom <= hostH - EdgeMargin + 0.5;

    /// <summary>Places one panel.</summary>
    /// <param name="want">Home: the panel's corner or the user's drop point, at
    /// its natural size.</param>
    /// <param name="hostW">Host width.</param>
    /// <param name="hostH">Host height.</param>
    /// <param name="chrome">Obstacles another class positions - the chrome
    /// clusters, the pen bar, the Objects window. Never moved.</param>
    /// <param name="panels">Movable panels already placed this pass.</param>
    /// <param name="dial">The dial's disc, or null when it is not on screen.</param>
    /// <param name="minHeight">The shortest this panel may become; pass
    /// <c>want.H</c> for a panel that cannot scroll inside itself.</param>
    public static Result Place(Box want, double hostW, double hostH,
                               IReadOnlyList<Box> chrome, IReadOnlyList<Box> panels,
                               Disc? dial, double minHeight)
    {
        minHeight = System.Math.Clamp(minHeight, 1, want.H);

        // The want itself, if it is clear of everything, is the answer - a panel
        // the user put somewhere clear stays exactly there, even partly outside
        // the host margins, which is what PanelLayout always did.
        var all = Concat(chrome, panels);
        if (Clear(want, all, dial)) return new Result(want, Fit.ClearOfAll);

        var levels = new (IReadOnlyList<Box> Obstacles, Fit Fit)[]
        {
            (all, Fit.ClearOfAll),
            (chrome, Fit.OverMovablePanels),
            (System.Array.Empty<Box>(), Fit.OverChrome),
        };
        foreach (var (obstacles, fit) in levels)
        {
            foreach (double h in Heights(want.H, minHeight))
            {
                var hit = Nearest(want.WithHeight(h), hostW, hostH, obstacles, dial);
                if (hit is { } box) return new Result(box, fit);
            }
        }

        // Nothing clears the dial: the window is too small to hold this panel
        // beside it. Take the in-host position that intrudes on the disc least.
        if (dial is { } d)
        {
            var small = want.WithHeight(minHeight);
            Box? best = null; double bestDist = -1, bestHome = double.MaxValue;
            foreach (var c in Candidates(small, hostW, hostH, all, d))
            {
                if (!InHost(c, hostW, hostH)) continue;
                double dist = CentreToBox(c, d), home = Dist2(c, want);
                if (dist > bestDist + 0.01 || (System.Math.Abs(dist - bestDist) <= 0.01 && home < bestHome))
                {
                    best = c; bestDist = dist; bestHome = home;
                }
            }
            if (best is { } b) return new Result(b, Fit.UnderDialLeast);
        }
        return new Result(want, Fit.Unplaced);
    }

    /// <summary>§76.4: the home of a column that follows <paramref name="over"/>: right under
    /// it, or beside it at the same height when the window or the dial leaves no room
    /// there.</summary>
    public static (double X, double Y) HomeUnder(Box over, double w, double h, double hostW, double hostH, Disc? dial)
    {
        var under = new Box(over.X, over.Bottom + Gap, w, h);
        bool fits = under.Bottom <= hostH - EdgeMargin + 0.5 && !(dial is { } d && HitsDisc(under, d));
        return fits ? (under.X, under.Y) : (System.Math.Max(EdgeMargin, System.Math.Min(over.Right + Gap, hostW - w - EdgeMargin)), over.Y);
    }

    /// <summary>§76.4: how far a dial docked top left goes DOWN so that it stands under
    /// the columns that open in that corner, as Concepts' does. <paramref name="heights"/>
    /// are the open columns from the top one, <paramref name="top"/> is where the first
    /// starts, <paramref name="restY"/> and <paramref name="rim"/> are the dial's own
    /// centre and radius, and <paramref name="lowestY"/> is the lowest its centre may go.
    /// When all of them leave it no room it goes under as many as it can and the rest find
    /// their own place beside it; 0 when even the first does not fit.</summary>
    public static double DialDrop(IReadOnlyList<double> heights, double top, double restY, double rim, double lowestY)
    {
        for (int n = heights.Count; n > 0; n--)
        {
            double bottom = top + Gap * (n - 1);
            for (int i = 0; i < n; i++) bottom += heights[i];
            double y = bottom + DialMargin + rim;
            if (y <= restY) return 0;
            if (y <= lowestY) return y - restY;
        }
        return 0;
    }

    /// <summary>WHERE A DIAL DOCK PUTS THE DIAL'S CENTRE - <c>ToolWheel</c>'s own
    /// arithmetic (§17.17), moved here unchanged so that the harness places the
    /// dial with the function the app places it with rather than with a copy.
    /// <paramref name="col"/> and <paramref name="row"/> are -1 (left / top),
    /// 0 (centre) or 1 (right / bottom); <paramref name="half"/> is the dial's
    /// half-footprint at the live scale.</summary>
    public static (double X, double Y) DialDockCentre(int col, int row, double hostW, double hostH,
                                                       double half, double topInset, double bottomReserve)
    {
        // §76.4: Concepts' dial stands 16 DIP from the window's edge; Quill's now stands
        // 25. Half carries 16 DIP of air past the raised slot, and 10 of them may hang over
        // the edge: the raised slot itself still clears it, at 70% too. It was +10.
        const double pad = DialSize.DockPad;
        double least = half + System.Math.Min(0, pad);
        double left = half + pad;
        double right = hostW - half - pad;
        double top = half + pad + topInset;
        double bottom = hostH - half - pad - bottomReserve;
        double cx = col < 0 ? left : col > 0 ? right : hostW / 2;
        double cy = row < 0 ? top : row > 0 ? bottom : hostH / 2;
        // Keep the popped rim on screen whatever the window is doing. Math.Max
        // second so a window narrower or shorter than the dial still centres it
        // rather than pinning it off the far edge.
        cx = System.Math.Max(least, System.Math.Min(cx, System.Math.Max(least, hostW - least)));
        cy = System.Math.Max(least, System.Math.Min(cy, System.Math.Max(least, hostH - least)));
        return (cx, cy);
    }

    private static IReadOnlyList<Box> Concat(IReadOnlyList<Box> a, IReadOnlyList<Box> b)
    {
        var l = new List<Box>(a.Count + b.Count);
        l.AddRange(a); l.AddRange(b);
        return l;
    }

    private static IEnumerable<double> Heights(double full, double min)
    {
        yield return full;
        for (double h = full - ShrinkStep; h > min; h -= ShrinkStep) yield return h;
        if (min < full) yield return min;
    }

    private static bool Clear(Box b, IReadOnlyList<Box> obstacles, Disc? dial)
    {
        if (dial is { } d && HitsDisc(b, d)) return false;
        foreach (var o in obstacles) if (Overlaps(b, o)) return false;
        return true;
    }

    /// <summary>The in-host candidate nearest to home that is clear of
    /// <paramref name="obstacles"/> and of the dial.</summary>
    private static Box? Nearest(Box want, double hostW, double hostH, IReadOnlyList<Box> obstacles, Disc? dial)
    {
        Box? best = null; double bestD = double.MaxValue;
        foreach (var c in Candidates(want, hostW, hostH, obstacles, dial))
        {
            if (!InHost(c, hostW, hostH) && c != want) continue;
            double d2 = Dist2(c, want);
            if (d2 >= bestD) continue;
            if (!Clear(c, obstacles, dial)) continue;
            best = c; bestD = d2;
        }
        return best;
    }

    private static IEnumerable<Box> Candidates(Box r, double hostW, double hostH, IReadOnlyList<Box> obstacles, Disc? dial)
    {
        var xs = new List<double> { r.X, EdgeMargin, hostW - r.W - EdgeMargin };
        var ys = new List<double> { r.Y, EdgeMargin, hostH - r.H - EdgeMargin };
        foreach (var o in obstacles)
        {
            xs.Add(o.Right + Gap); xs.Add(o.X - r.W - Gap);
            ys.Add(o.Bottom + Gap); ys.Add(o.Y - r.H - Gap);
        }
        if (dial is { } d)
        {
            double reach = d.R + DialMargin;
            xs.Add(d.Cx + reach); xs.Add(d.Cx - reach - r.W);
            ys.Add(d.Cy + reach); ys.Add(d.Cy - reach - r.H);
        }
        foreach (double x in xs)
            foreach (double y in ys)
                yield return r.At(x, y);
    }

    private static double Dist2(Box a, Box b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }
}
