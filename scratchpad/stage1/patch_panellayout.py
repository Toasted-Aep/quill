"""Stage 1 (8.21): route PanelLayout's placement through the pure PanelPlacement.

Byte-level, CRLF-preserving. Each replacement must match exactly once."""
import sys

path = sys.argv[1]
data = open(path, "rb").read()
assert b"\r\n" in data and data.count(b"\n") == data.count(b"\r\n"), "expected pure CRLF"
text = data.decode("utf-8").replace("\r\n", "\n")


def swap(old, new):
    global text
    n = text.count(old)
    assert n == 1, f"expected 1 match, got {n}: {old[:70]!r}"
    text = text.replace(old, new)


# 1. constants now come from PanelPlacement
swap('''    /// <summary>Breathing room left between two rectangles, in DIPs.</summary>
    private const double Gap = 10;
    /// <summary>Overlaps smaller than this are not worth moving for (a hairline
    /// of antialiasing, a 1 DIP divider).</summary>
    private const double Slack = 2;
    private const double EdgeMargin = 14;
''', '''    /// <summary>§59.2: the margins, gap and slack live in
    /// <see cref="PanelPlacement"/> now, beside the solver that uses them.</summary>
    private const double EdgeMargin = PanelPlacement.EdgeMargin;
''')

# 2. entry gains the shrink hooks
swap('''        public Point? Pinned { get; set; }
        public double LastX, LastY;
        public bool Placed;
    }
''', '''        public Point? Pinned { get; set; }
        public double LastX, LastY;
        public bool Placed;
        /// <summary>§59.2: a panel that scrolls inside itself may be placed
        /// SHORTER than its natural height rather than under the dial. Null for
        /// a panel that cannot.</summary>
        public Func<double>? NaturalHeight { get; set; }
        public Action<double?>? FitHeight { get; set; }
        public double MinHeight { get; set; }
    }
''')

# 3. the dial as a DISC, and the shrink registration
swap('''    /// <summary>Re-homes a panel to where the user just dropped it, in host
    /// coordinates. From then on that is the position the solver defends.</summary>''',
'''    /// <summary>§59.2 (TODO 8.21): THE DIAL, AS A DISC. Panels are placed clear of
    /// it; it is never moved. Read on every reflow, so it only has to be right
    /// when asked: <c>ToolWheel.Disc</c> answers null while the dial is off
    /// screen and its centre and painted radius while it is on. The dial raises
    /// its own event when that answer changes and the host calls
    /// <see cref="Invalidate"/> on it - the old automation-id registration
    /// listened to the dial canvas's own Visibility, which never changes (the
    /// dial hides by collapsing its PARENT layer and moves by changing a
    /// margin), so a dial that appeared or moved after a panel opened was never
    /// routed around.</summary>
    public void RegisterDial(Func<PanelPlacement.Disc?> disc)
    {
        _dial = disc;
        Invalidate();
    }
    private Func<PanelPlacement.Disc?>? _dial;

    /// <summary>§59.2: lets a registered movable panel be placed shorter than its
    /// natural height (down to <paramref name="minHeight"/>) when that is what
    /// it takes to keep it off the dial. <paramref name="naturalHeight"/> reports
    /// the height it WANTS, however it is currently fitted, and
    /// <paramref name="fit"/> applies a height (null = natural).</summary>
    public void AllowShrink(string id, Func<double> naturalHeight, Action<double?> fit, double minHeight)
    {
        var e = _entries.FirstOrDefault(x => x.Id == id);
        if (e == null) return;
        e.NaturalHeight = naturalHeight;
        e.FitHeight = fit;
        e.MinHeight = minHeight;
        Invalidate();
    }

    /// <summary>Re-homes a panel to where the user just dropped it, in host
    /// coordinates. From then on that is the position the solver defends.</summary>''')

# 4. the reflow and the old solver
start = text.index("    private void ReflowCore()\n")
end = text.index("    // =====================================================================\n    // Reading and writing positions")
new_reflow = '''    private void ReflowCore()
    {
        double hostW = _host.ActualWidth, hostH = _host.ActualHeight;
        if (hostW < 80 || hostH < 80) return;

        // Obstacles first: they own their own placement, so everything else
        // routes around them.
        var chrome = new List<PanelPlacement.Box>();
        foreach (var e in _entries.Where(x => !x.Movable))
        {
            var r = RectOf(e);
            if (r != null) chrome.Add(new PanelPlacement.Box(r.Value.X, r.Value.Y, r.Value.Width, r.Value.Height));
        }
        // §59.2: the dial is not one more rectangle. It is the one thing a panel
        // must not sit under, and it is a disc.
        PanelPlacement.Disc? dial = null;
        try { dial = _dial?.Invoke(); } catch { }

        var panels = new List<PanelPlacement.Box>();
        foreach (var e in _entries.Where(x => x.Movable).OrderBy(x => x.Order))
        {
            if (e.El == null || !IsShown(e.El)) { e.Placed = false; continue; }
            double w = e.El.ActualWidth;
            double h = e.El.ActualHeight;
            if (e.NaturalHeight != null)
            {
                try { h = Math.Max(h, e.NaturalHeight()); } catch { }
            }
            if (w < 4 || h < 4) continue;

            var home = HomePoint(e, new Size(w, h), hostW, hostH);
            var want = new PanelPlacement.Box(home.X, home.Y, w, h);
            double min = e.FitHeight != null ? Math.Min(h, e.MinHeight) : h;
            var placed = PanelPlacement.Place(want, hostW, hostH, chrome, panels, dial, min).Box;
            if (e.FitHeight != null)
            {
                try { e.FitHeight(placed.H < h - 0.5 ? placed.H : null); } catch { }
            }
            MoveTo(e, placed.X, placed.Y);
            panels.Add(placed);
        }
    }

'''
text = text[:start] + new_reflow + text[end:]

open(path, "wb").write(text.replace("\n", "\r\n").encode("utf-8"))
print("patched", path)
