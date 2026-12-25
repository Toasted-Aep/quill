using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI;
using Quill.Models;
using Windows.Foundation;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// The page's finished ink, kept as pictures (CONCEPTS-REF 80). A pan or a zoom puts these on the screen instead
/// of drawing every stroke again for every frame.
///
/// <para><b>Sharpness.</b> A tile is made at the exact zoom and at the screen's own resolution, and its edges lie
/// on whole screen pixels, so once the view rests a tile holds the very pixels the strokes would have drawn.</para>
///
/// <para><b>Nothing here is told what changed.</b> <see cref="Sync"/> compares the strokes with the ones the tiles
/// were made from, and only what differs is drawn again. An edit that nobody announced is therefore still seen.
/// An earlier picture of the page was added to by hand after each stroke, and lost ink when one place forgot.</para>
///
/// <para><b>Levels.</b> One level per zoom. While the zoom moves, the nearest level is shown scaled; when it rests
/// the exact one is made a few tiles per frame, and until a tile is ready the other level stands in for it.</para>
/// </summary>
internal sealed class InkTiles : IDisposable
{
    public const int TilePx = 512;
    /// <summary>Ink drawn past a tile's edge, so that a scaled tile never samples nothing at its border.</summary>
    private const int Gutter = 2;
    private const int BitmapPx = TilePx + 2 * Gutter;

    /// <summary>One stroke to show, how strongly its layer shows it, how far its ink reaches past its points, and a
    /// mark of the caller's own for anything else that changes its look.</summary>
    public readonly record struct Ink(PenStroke Stroke, float Mul, float Pad, int Mark = 0);
    public delegate void DrawOne(CanvasDrawingSession ds, in Ink ink);

    private struct Item
    {
        public Ink Ink;
        public ulong Quick, Full;
        public float X0, Y0, X1, Y1;
        public readonly bool Meets(double x0, double y0, double x1, double y1) => !(X1 < x0 || X0 > x1 || Y1 < y0 || Y0 > y1);
    }

    private sealed class Tile
    {
        public CanvasRenderTarget? Picture;   // null when no ink reaches this tile
        public bool Stale = true;
        public int AppendFrom = -1;           // strokes from here on only have to be added on top
        public long Used;
        public bool Ready => !Stale && AppendFrom < 0;
    }

    private sealed class Level
    {
        public double Scale;                  // screen pixels per page unit
        public long Used;
        public readonly Dictionary<(int X, int Y), Tile> Tiles = new();
        public (double X0, double Y0, double X1, double Y1) World((int X, int Y) k) =>
            (k.X * (double)TilePx / Scale, k.Y * (double)TilePx / Scale, (k.X + 1) * (double)TilePx / Scale, (k.Y + 1) * (double)TilePx / Scale);
    }

    private readonly List<Level> _levels = new();
    private readonly Stack<CanvasRenderTarget> _pool = new();
    private List<Item> _items = new(), _next = new();
    private int _alive;                       // pictures in tiles and in the pool together
    private int _cap = 64;                    // and the most there should be
    private CanvasDevice? _device;
    private object? _owner;
    private long _pass;
    private Level? _shown;
    private double _scale, _offX, _offY;      // the view of this pass, in screen pixels
    private double _dip = 1;                  // screen pixels per unit of the drawing session
    private int _pxW, _pxH;
    private double _lastScale;
    private long _zoomMovedAt = long.MinValue / 2;
    private double _lastOffX, _lastOffY;
    private readonly List<((int X, int Y) Key, double Order)> _wanted = new();

    /// <summary>True while a better picture is still owed to something on the screen.</summary>
    public bool HasPending { get; private set; }
    /// <summary>True while a tile the next pan or zoom out would need is still to be made.</summary>
    public bool HasRingWork { get; private set; }
    public int TileCount { get { int n = 0; foreach (var l in _levels) foreach (var t in l.Tiles.Values) if (t.Picture != null) n++; return n; } }
    public long Bytes => _alive * (long)BitmapPx * BitmapPx * 4L;
    public int LastPassTiles { get; private set; }
    public long TotalTiles { get; private set; }
    /// <summary>How many strokes the last <see cref="Sync"/> found new, gone or changed.</summary>
    public int Changes { get; private set; }

    /// <summary>How long after the last change of zoom the exact picture is made.</summary>
    public const int ZoomRestMs = 140;
    /// <summary>The time in milliseconds. Only tools/InkTilesProof sets it.</summary>
    internal Func<long> Clock = () => Environment.TickCount64;

    // ------------------------------------------------------------------ what changed

    private static ulong Mix(ulong h, uint v) => (h ^ v) * 0x100000001B3UL + (h >> 29);
    private static ulong Mix(ulong h, float v) => Mix(h, (uint)BitConverter.SingleToInt32Bits(v));

    /// <summary>Everything that decides a stroke's look, but only three of its points: cheap enough for every frame.</summary>
    private static ulong QuickOf(in Ink ink)
    {
        var s = ink.Stroke; var p = s.Points; int n = p.Count;
        ulong h = Mix(Mix(0xCBF29CE484222325UL, (uint)n), (uint)s.Pen);
        if (n > 0)
        {
            var a = p[0]; var m = p[n / 2]; var z = p[n - 1];
            h = Mix(Mix(Mix(Mix(Mix(Mix(h, a.X), a.Y), m.X), m.Y), z.X), z.Y);
        }
        h = Mix(Mix(Mix(Mix(h, s.Size), s.Sens), s.Opacity ?? 1f), ink.Mul);
        h = Mix(Mix(Mix(Mix(h, (uint)ink.Mark), (uint)s.Rv), (uint)s.Seed), s.ArcStart);
        h = Mix(h, (uint)(s.Color?.GetHashCode() ?? 0));
        if (s.PressureCurve is { } c) foreach (float v in c) h = Mix(h, v);
        return h;
    }

    private static ulong FullOf(in Ink ink)
    {
        ulong h = 0x9E3779B97F4A7C15UL;
        foreach (var p in ink.Stroke.Points) h = Mix(Mix(Mix(h, p.X), p.Y), p.Pressure);
        return h;
    }

    private static Item Make(in Ink ink, ulong quick)
    {
        // Measured here rather than asked of the stroke, whose own answer is kept from before when a change leaves
        // its last point where it was.
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var p in ink.Stroke.Points)
        {
            if (p.X < x0) x0 = p.X; if (p.X > x1) x1 = p.X;
            if (p.Y < y0) y0 = p.Y; if (p.Y > y1) y1 = p.Y;
        }
        return new Item { Ink = ink, Quick = quick, Full = FullOf(ink), X0 = x0 - ink.Pad, Y0 = y0 - ink.Pad, X1 = x1 + ink.Pad, Y1 = y1 + ink.Pad };
    }

    /// <summary>Compares the strokes, in drawing order, with the ones the tiles hold. <paramref name="deep"/> reads
    /// every point and is asked for after an edit; without it a stroke is known by its ends, middle and look.</summary>
    public void Sync(object owner, CanvasDevice device, List<Ink> now, bool deep)
    {
        if (!ReferenceEquals(_device, device) || !ReferenceEquals(_owner, owner)) { Clear(); _device = device; _owner = owner; }
        var old = _items; var next = _next; next.Clear();
        Changes = 0;
        HashSet<PenStroke>? oldSet = null, newSet = null;
        int i = 0, j = 0;
        while (i < old.Count && j < now.Count)
        {
            var o = old[i]; var ink = now[j];
            if (ReferenceEquals(o.Ink.Stroke, ink.Stroke))
            {
                ulong q = QuickOf(ink);
                if (q == o.Quick && ink.Pad == o.Ink.Pad && (!deep || FullOf(ink) == o.Full)) next.Add(o);
                else { var m = Make(ink, q); Dirty(o); Dirty(m); next.Add(m); Changes++; }
                i++; j++;
                continue;
            }
            if (oldSet == null)
            {
                oldSet = new(ReferenceEqualityComparer.Instance); newSet = new(ReferenceEqualityComparer.Instance);
                for (int k = i; k < old.Count; k++) oldSet.Add(old[k].Ink.Stroke);
                for (int k = j; k < now.Count; k++) newSet.Add(now[k].Stroke);
            }
            Changes++;
            if (!newSet!.Contains(o.Ink.Stroke)) { Dirty(o); i++; continue; }
            var made = Make(ink, QuickOf(ink));
            Dirty(made); next.Add(made); j++;
            if (oldSet.Contains(ink.Stroke)) { Dirty(o); i++; }   // both are still here, in another order
        }
        for (; i < old.Count; i++) { Dirty(old[i]); Changes++; }
        for (; j < now.Count; j++)
        {
            var m = Make(now[j], QuickOf(now[j]));
            int at = next.Count; next.Add(m); Changes++;
            foreach (var l in _levels)
                foreach (var (k, t) in l.Tiles)
                    if (!t.Stale && t.AppendFrom < 0 && Meets(l, k, m)) t.AppendFrom = at;
        }
        _items = next; _next = old;
    }

    private static bool Meets(Level l, (int X, int Y) k, in Item m)
    {
        var (x0, y0, x1, y1) = l.World(k); double g = Gutter / l.Scale;
        return m.Meets(x0 - g, y0 - g, x1 + g, y1 + g);
    }

    private void Dirty(in Item m)
    {
        foreach (var l in _levels)
            foreach (var (k, t) in l.Tiles)
                // A tile still waiting for strokes counts them by place in the list, and the places are moving.
                if (!t.Stale && (t.AppendFrom >= 0 || Meets(l, k, m))) t.Stale = true;
    }

    // ------------------------------------------------------------------ making tiles

    /// <summary>Chooses the level for this view and makes the tiles the screen needs. Called once per draw, before
    /// any part of the screen is drawn.</summary>
    /// <param name="scale">Screen pixels per page unit.</param>
    /// <param name="offX">Where the page's origin is, in screen pixels.</param>
    /// <param name="dipScale">Screen pixels per unit of the drawing session: 2 on a 200% screen. The tiles are made the
    /// same way, or showing them greyed would resample them.</param>
    /// <param name="ahead">Also make tiles that the screen does not need yet.</param>
    public void Prepare(ICanvasResourceCreator rc, double scale, double offX, double offY, int pxW, int pxH, double dipScale,
                        DrawOne draw, bool ahead = true, double budgetMs = 4.0, double ringMs = 1.5)
    {
        long t0 = Stopwatch.GetTimestamp(), now = Clock();
        if (dipScale != _dip)
        {
            DropPictures(); _dip = dipScale;
        }
        _pass++; LastPassTiles = 0;
        bool zoomed = _lastScale != 0 && Math.Abs(scale / _lastScale - 1) > 1e-6;
        if (zoomed) _zoomMovedAt = now;
        bool zooming = now - _zoomMovedAt < ZoomRestMs;
        _scale = scale; _pxW = pxW; _pxH = pxH;
        _offX = Math.Round(offX); _offY = Math.Round(offY);

        _shown = Choose(scale, zooming);
        _shown.Used = _pass;
        HasPending = false; HasRingWork = false;
        var (ax, ay, bx, by) = Range(_shown, 0);

        // What must be on the screen now: first the tiles nothing can stand in for, then as many better pictures
        // as this frame has time for, from the middle out.
        _wanted.Clear();
        double mx = (ax + bx) * 0.5, my = (ay + by) * 0.5;
        for (int y = ay; y <= by; y++)
            for (int x = ax; x <= bx; x++)
            {
                var t = Get(_shown, (x, y)); t.Used = _pass;
                if (t.Ready) continue;
                // A tile that only lost or gained a stroke is put right at once: an edit is never seen late.
                if (t.Picture != null || !StandIn(_shown, (x, y), out var o)) { Render(rc, _shown, (x, y), t, draw); continue; }
                // While the zoom moves, a picture not far from the right size is good enough, and the frame's time
                // is kept for what the zoom uncovers.
                if (zooming && _scale / o!.Scale is > 0.4 and < 1.5) HasPending = true;
                else _wanted.Add(((x, y), (x - mx) * (x - mx) + (y - my) * (y - my)));
            }
        if (_wanted.Count > 0)
        {
            _wanted.Sort((a, b) => a.Order.CompareTo(b.Order));
            foreach (var (k, _) in _wanted)
            {
                if (Ms(t0) > budgetMs && LastPassTiles > 0) { HasPending = true; break; }
                Render(rc, _shown, k, Get(_shown, k), draw);
            }
        }
        if (!Same(_shown.Scale, _scale)) HasPending = true;   // the exact picture is still owed
        else if (!HasPending && ahead) HasRingWork = !Ring(rc, draw, t0, ringMs, _offX - _lastOffX, _offY - _lastOffY) || FarTiles();
        _lastScale = scale; _lastOffX = _offX; _lastOffY = _offY;
        Trim();
    }

    /// <summary>Goes on with the tiles just outside the screen, and then, while the page is still, with the coarser
    /// ones a zoom out begins with. False when there is nothing left to do now.</summary>
    public bool WorkAhead(ICanvasResourceCreator rc, DrawOne draw, bool still, double ms = 3.0)
    {
        if (_shown == null || !HasRingWork || HasPending || _device == null || !ReferenceEquals(rc.Device, _device)) return false;
        long t0 = Stopwatch.GetTimestamp();
        if (!Ring(rc, draw, t0, ms, 0, 0)) return true;
        if (!still) return false;
        while (FarTiles())
        {
            if (Ms(t0) > ms) return true;
            Render(rc, _far!, _wanted[0].Key, Get(_far!, _wanted[0].Key), draw);
        }
        HasRingWork = false;
        return false;
    }

    private Level? _far;

    /// <summary>The level between a half and seven tenths of this one, for the page twice as wide and high as the
    /// screen: what a zoom out uncovers is then already there. True while a tile of it is missing, with the ones
    /// missing in <see cref="_wanted"/>, nearest the middle first.</summary>
    private bool FarTiles()
    {
        double want = Math.Pow(2, Math.Floor(Math.Log2(_scale) * 2 - 1) / 2);
        _far = LevelOf(want); _far.Used = _pass;
        double k = want / _scale / TilePx;
        int x0 = (int)Math.Floor((-_offX - _pxW * 0.5) * k), x1 = (int)Math.Ceiling((_pxW * 1.5 - _offX) * k) - 1;
        int y0 = (int)Math.Floor((-_offY - _pxH * 0.5) * k), y1 = (int)Math.Ceiling((_pxH * 1.5 - _offY) * k) - 1;
        _wanted.Clear();
        double mx = (x0 + x1) * 0.5, my = (y0 + y1) * 0.5;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                var t = Get(_far, (x, y)); t.Used = _pass;
                if (!t.Ready) _wanted.Add(((x, y), (x - mx) * (x - mx) + (y - my) * (y - my)));
            }
        _wanted.Sort((a, b) => a.Order.CompareTo(b.Order));
        return _wanted.Count > 0;
    }

    /// <summary>A millionth apart is a fraction of a pixel however far down the page.</summary>
    private static bool Same(double a, double b) => Math.Abs(a / b - 1) < 1e-6;

    private static double Ms(long t0) => (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;

    private Level Choose(double scale, bool zooming)
    {
        double want = scale;
        if (zooming && _shown != null)
        {
            double r = scale / _shown.Scale;
            if (r is > 0.64 and < 1.3) return _shown;
            // One that is already made and near enough comes first.
            Level? near = null; double best = 0.65;
            foreach (var l in _levels)
            {
                double d = Math.Abs(Math.Log2(scale / l.Scale));
                if (scale / l.Scale is <= 0.64 or >= 1.3 || d >= best) continue;
                var (x0, y0, x1, y1) = Range(l, 0); int all = 0, ready = 0;
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++) { all++; if (l.Tiles.TryGetValue((x, y), out var t) && t.Ready) ready++; }
                if (ready * 2 > all) { best = d; near = l; }
            }
            if (near != null) return near;
            // Steps of the square root of two, from above: shown a little smaller than made, never much larger.
            want = Math.Pow(2, Math.Ceiling(Math.Log2(scale) * 2 - 0.3) / 2);
        }
        return LevelOf(want);
    }

    private Level LevelOf(double scale)
    {
        foreach (var l in _levels) if (Same(l.Scale, scale)) return l;
        var made = new Level { Scale = scale, Used = _pass };
        _levels.Add(made);
        return made;
    }

    /// <summary>The tiles of a level that the screen shows, with <paramref name="ring"/> more on every side.</summary>
    private (int X0, int Y0, int X1, int Y1) Range(Level l, int ring)
    {
        double k = l.Scale / _scale / TilePx;
        return ((int)Math.Floor(-_offX * k) - ring, (int)Math.Floor(-_offY * k) - ring,
                (int)Math.Ceiling((_pxW - _offX) * k) - 1 + ring, (int)Math.Ceiling((_pxH - _offY) * k) - 1 + ring);
    }

    private static Tile Get(Level l, (int, int) k)
    {
        if (!l.Tiles.TryGetValue(k, out var t)) l.Tiles[k] = t = new Tile();
        return t;
    }

    /// <summary>One more row and column on every side, the side the page is moving towards first. True when all are made.</summary>
    private bool Ring(ICanvasResourceCreator rc, DrawOne draw, long t0, double ms, double dx, double dy)
    {
        var l = _shown!; var (x0, y0, x1, y1) = Range(l, 1);
        _wanted.Clear();
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                if (x > x0 && x < x1 && y > y0 && y < y1) continue;
                var t = Get(l, (x, y)); t.Used = _pass;
                if (t.Ready) continue;
                // the page moving down (dy > 0) uncovers its top
                double order = (y == y0 ? -dy : y == y1 ? dy : 0) + (x == x0 ? -dx : x == x1 ? dx : 0);
                _wanted.Add(((x, y), order));
            }
        if (_wanted.Count == 0) return true;
        _wanted.Sort((a, b) => a.Order.CompareTo(b.Order));
        foreach (var (k, _) in _wanted)
        {
            if (Ms(t0) > ms) return false;
            Render(rc, l, k, Get(l, k), draw);
        }
        return true;
    }

    private void Render(ICanvasResourceCreator rc, Level l, (int X, int Y) k, Tile t, DrawOne draw)
    {
        int from = t.Stale ? 0 : Math.Max(0, t.AppendFrom);
        bool fresh = t.Stale || t.Picture == null;
        if (t.Picture == null) from = 0;
        CanvasDrawingSession? ds = null;
        try
        {
            for (int i = from; i < _items.Count; i++)
            {
                if (!Meets(l, k, _items[i])) continue;
                if (ds == null)
                {
                    t.Picture ??= NewPicture(rc);
                    ds = t.Picture.CreateDrawingSession();
                    if (fresh) ds.Clear(Colors.Transparent);
                    ds.Transform = Matrix3x2.CreateScale((float)(l.Scale / _dip)) *
                                   Matrix3x2.CreateTranslation((float)((Gutter - k.X * (double)TilePx) / _dip), (float)((Gutter - k.Y * (double)TilePx) / _dip));
                }
                draw(ds, _items[i].Ink);
            }
        }
        finally { ds?.Dispose(); }
        if (ds == null && fresh && t.Picture != null) { Recycle(t.Picture); t.Picture = null; }
        // Only now: a tile whose drawing threw stays owed.
        t.Stale = false; t.AppendFrom = -1;
        LastPassTiles++; TotalTiles++;
    }

    /// <summary>The part of a tile that the screen shows, in page units.</summary>
    private (double X0, double Y0, double X1, double Y1) Seen(Level l, (int X, int Y) k)
    {
        var (x0, y0, x1, y1) = l.World(k);
        return (Math.Max(x0, -_offX / _scale), Math.Max(y0, -_offY / _scale), Math.Min(x1, (_pxW - _offX) / _scale), Math.Min(y1, (_pxH - _offY) / _scale));
    }

    /// <summary>Another level whose ready tiles cover all that is seen of this one; the one nearest in size.</summary>
    private bool StandIn(Level l, (int X, int Y) k, out Level? found)
    {
        found = null; double best = double.MaxValue;
        var (x0, y0, x1, y1) = Seen(l, k);
        foreach (var o in _levels)
        {
            if (ReferenceEquals(o, l)) continue;
            double d = Math.Abs(Math.Log2(o.Scale / _scale));
            if (d >= best || d > 2.1) continue;
            bool all = true;
            var (ax, ay, bx, by) = Under(o, x0, y0, x1, y1);
            for (int y = ay; all && y <= by; y++)
                for (int x = ax; all && x <= bx; x++)
                    all = o.Tiles.TryGetValue((x, y), out var t) && t.Ready;
            if (all) { best = d; found = o; }
        }
        return found != null;
    }

    private static (int, int, int, int) Under(Level o, double x0, double y0, double x1, double y1)
    {
        double s = o.Scale / TilePx;
        return ((int)Math.Floor(x0 * s + 1e-6), (int)Math.Floor(y0 * s + 1e-6), (int)Math.Ceiling(x1 * s - 1e-6) - 1, (int)Math.Ceiling(y1 * s - 1e-6) - 1);
    }

    private CanvasRenderTarget NewPicture(ICanvasResourceCreator rc)
    {
        if (_pool.Count > 0) return _pool.Pop();
        var made = new CanvasRenderTarget(rc, (float)(BitmapPx / _dip), (float)(BitmapPx / _dip), (float)(96 * _dip));
        _alive++;
        return made;
    }

    /// <summary>Keeps about four screens of tiles, dropping the ones unseen for longest. Their pictures are used again:
    /// making and dropping them in the middle of a zoom left the graphics memory of hundreds waiting to be freed.</summary>
    private void Trim()
    {
        _cap = Math.Max(64, 4 * (_pxW / TilePx + 1) * (_pxH / TilePx + 1));
        int have = TileCount;
        if (have > _cap)
        {
            var spare = new List<(long Used, Level L, (int, int) K)>();
            foreach (var l in _levels) foreach (var (k, t) in l.Tiles) if (t.Used != _pass && t.Picture != null) spare.Add((t.Used, l, k));
            spare.Sort((a, b) => a.Used.CompareTo(b.Used));
            foreach (var (_, l, k) in spare)
            {
                if (have <= _cap) break;
                Recycle(l.Tiles[k].Picture!); l.Tiles.Remove(k); have--;
            }
        }
        while (_levels.Count > 6)
        {
            int least = -1;
            for (int i = 0; i < _levels.Count; i++)
                if (_levels[i].Used != _pass && !ReferenceEquals(_levels[i], _shown) && (least < 0 || _levels[i].Used < _levels[least].Used)) least = i;
            if (least < 0) break;
            foreach (var t in _levels[least].Tiles.Values) if (t.Picture != null) Recycle(t.Picture);
            _levels.RemoveAt(least);
        }
        foreach (var l in _levels)
            if (l.Tiles.Count > 2048)   // empty tiles cost nothing, but a very long walk over an empty page adds up
                foreach (var k in l.Tiles.Where(p => p.Value.Used != _pass && p.Value.Picture == null).Select(p => p.Key).ToList()) l.Tiles.Remove(k);
    }

    private void Recycle(CanvasRenderTarget rt)
    {
        if (_alive <= _cap) { _pool.Push(rt); return; }
        _alive--;
        try { rt.Dispose(); } catch { }
    }

    private void DropPictures()
    {
        foreach (var l in _levels) foreach (var t in l.Tiles.Values) try { t.Picture?.Dispose(); } catch { }
        while (_pool.Count > 0) try { _pool.Pop().Dispose(); } catch { }
        _levels.Clear(); _shown = _far = null; _alive = 0;
    }

    // ------------------------------------------------------------------ showing them

    /// <summary>Puts the prepared ink on the screen. The session must be in the control's own space (DIP), as
    /// Win2D hands it over.</summary>
    /// <param name="fade">How far the ink is pulled toward <paramref name="fadeTo"/> (76.8). Mixing the finished
    /// picture gives the same colours as mixing each stroke, since the mix is linear and leaves alpha alone.</param>
    /// <param name="world">The page's own transform, for the case below.</param>
    /// <param name="draw">Draws one stroke. A tile that should be ready and is not has its strokes drawn on the
    /// spot: ink is late at worst, never missing.</param>
    public void Show(CanvasDrawingSession ds, Rect region, double dipScale, Matrix3x2 world, DrawOne draw,
                     float fade = 0f, Color fadeTo = default)
    {
        if (_shown == null) return;
        var l = _shown;
        var before = ds.Antialiasing;
        // Tile edges lie on whole pixels; smoothing them would let the paper show through as thin lines.
        ds.Antialiasing = CanvasAntialiasing.Aliased;
        try
        {
            double k = l.Scale / _scale / TilePx;
            int x0 = (int)Math.Floor((region.X * dipScale - _offX) * k), x1 = (int)Math.Ceiling((region.Right * dipScale - _offX) * k) - 1;
            int y0 = (int)Math.Floor((region.Y * dipScale - _offY) * k), y1 = (int)Math.Ceiling((region.Bottom * dipScale - _offY) * k) - 1;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    if (l.Tiles.TryGetValue((x, y), out var t) && t.Ready)
                    {
                        if (t.Picture != null) Put(ds, l, (x, y), t.Picture, Edge(l, x), Edge(l, y, true), Edge(l, x + 1), Edge(l, y + 1, true), dipScale, fade, fadeTo);
                        continue;
                    }
                    if (!StandIn(l, (x, y), out var o)) { DrawMissing(ds, l, (x, y), world, draw); continue; }
                    var (wx0, wy0, wx1, wy1) = Seen(l, (x, y));
                    var (ax, ay, bx, by) = Under(o!, wx0, wy0, wx1, wy1);
                    double ex0 = Edge(l, x), ey0 = Edge(l, y, true), ex1 = Edge(l, x + 1), ey1 = Edge(l, y + 1, true);
                    for (int b = ay; b <= by; b++)
                        for (int a = ax; a <= bx; a++)
                        {
                            if (o!.Tiles[(a, b)].Picture is not { } pic) continue;
                            Put(ds, o, (a, b), pic, Math.Max(ex0, Edge(o, a)), Math.Max(ey0, Edge(o, b, true)),
                                Math.Min(ex1, Edge(o, a + 1)), Math.Min(ey1, Edge(o, b + 1, true)), dipScale, fade, fadeTo);
                        }
                }
        }
        finally { ds.Antialiasing = before; }
    }

    private void DrawMissing(CanvasDrawingSession ds, Level l, (int X, int Y) k, Matrix3x2 world, DrawOne draw)
    {
        var before = ds.Transform;
        var (x0, y0, x1, y1) = l.World(k);
        ds.Transform = world;
        try
        {
            using var only = ds.CreateLayer(1f, new Rect(x0, y0, x1 - x0, y1 - y0));
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            foreach (var m in _items) if (Meets(l, k, m)) draw(ds, m.Ink);
        }
        finally { ds.Transform = before; ds.Antialiasing = CanvasAntialiasing.Aliased; }
    }

    /// <summary>The screen pixel where a tile begins. Two neighbours round the same number, so they always meet.</summary>
    private double Edge(Level l, int i, bool vertical = false) =>
        Math.Round(i * (double)TilePx * (_scale / l.Scale)) + (vertical ? _offY : _offX);

    private void Put(CanvasDrawingSession ds, Level l, (int X, int Y) k, CanvasRenderTarget pic,
                     double x0, double y0, double x1, double y1, double dip, float fade, Color fadeTo)
    {
        if (x1 <= x0 || y1 <= y0) return;
        double r = _scale / l.Scale;
        var dst = new Rect(x0 / dip, y0 / dip, (x1 - x0) / dip, (y1 - y0) / dip);
        bool exact = Same(l.Scale, _scale);
        double sx = (x0 - _offX) / r - k.X * (double)TilePx + Gutter, sy = (y0 - _offY) / r - k.Y * (double)TilePx + Gutter;
        if (exact) { sx = Math.Round(sx); sy = Math.Round(sy); }
        var src = new Rect(Math.Max(0, sx) / _dip, Math.Max(0, sy) / _dip, (x1 - x0) / r / _dip, (y1 - y0) / r / _dip);
        var how = exact ? CanvasImageInterpolation.NearestNeighbor
                        : r < 0.5 ? CanvasImageInterpolation.MultiSampleLinear : CanvasImageInterpolation.Linear;
        if (fade <= 0f) { ds.DrawImage((CanvasBitmap)pic, dst, src, 1f, how); return; }
        float q = 1f - Math.Clamp(fade, 0f, 1f);
        using var grey = new ColorMatrixEffect
        {
            Source = pic,
            ColorMatrix = new Matrix5x4
            {
                M11 = q, M22 = q, M33 = q, M44 = 1f,
                M51 = fadeTo.R / 255f * (1f - q), M52 = fadeTo.G / 255f * (1f - q), M53 = fadeTo.B / 255f * (1f - q),
            },
        };
        ds.DrawImage(grey, dst, src, 1f, how);
    }

    public void Clear()
    {
        DropPictures();
        _items.Clear(); _next.Clear();
        _device = null; _owner = null; _lastScale = 0;
        HasPending = false; HasRingWork = false;
    }

    public void Dispose() => Clear();
}
