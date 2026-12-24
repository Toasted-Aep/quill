using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI;
using Quill.Models;
using Quill.Services;
using Windows.Foundation;
using Windows.UI;

namespace Quill.Controls;

/// <summary>What a line pen lays down between two points.</summary>
public enum LineKind { Ribbon, Dots, Dashes }

/// <summary>A pen drawn as clean lines: Speed Pen, Flow Pen, Dip Pen, Dotted, Dashed (CONCEPTS-REF 75).</summary>
public sealed record LineLook : PenLook
{
    public LineLook() { SpacingFactor = 1f; SpacingMin = 1f; PadMul = 1.2f; PadAdd = 4f; PadMin = 4f; StraightTint = true; }

    public PenType ForPen { get; init; } = PenType.SpeedPen;
    public override PenType Pen => ForPen;
    public LineKind Kind { get; init; } = LineKind.Ribbon;
    public PenRenderVersion.LineLaw Law { get; init; } = new(0.5f, 1.5f, 1f, 0.5f);
    /// <summary>Length of a dash and of the gap after it, in line widths. A dot has no length.</summary>
    public float On { get; init; }
    public float Off { get; init; } = 2f;
}

public enum PatternKind { Lines, Cross, Dots }

/// <summary>A band that uncovers a pattern fixed to the page: Hatch, Halftone (CONCEPTS-REF 75). Two strokes
/// side by side line up, and crossing a stroke changes nothing, because the pattern belongs to the page.</summary>
public sealed record PatternLook : PenLook
{
    public PatternLook() { SpacingFactor = 1f; SpacingMin = 1f; PadMul = 1.4f; PadAdd = 4f; PadMin = 4f; StraightTint = true; }

    public PenType ForPen { get; init; } = PenType.Hatch;
    public override PenType Pen => ForPen;
    public PatternKind Kind { get; init; } = PatternKind.Lines;
    /// <summary>Distance between two lines or dots, in page units.</summary>
    public float Pitch { get; init; } = 6f;
    /// <summary>Thickness of a line, or width of a dot, as a share of the pitch.</summary>
    public float Weight { get; init; } = 0.22f;
    public float AngleDeg { get; init; } = -45f;
    /// <summary>Faint even tint under the pattern (0 = none).</summary>
    public float Ground { get; init; }

    public float BandWidth(float size) => Math.Max(2f, size * PenRenderVersion.PatternBandK);
}

/// <summary>Drops of very different sizes (CONCEPTS-REF 75).</summary>
public sealed record SpatterLook : PenLook
{
    public SpatterLook() { SpacingFactor = 0.5f; SpacingMin = 1.2f; PadMul = 4f; PadAdd = 6f; PadMin = 6f; StraightTint = true; }

    public override PenType Pen => PenType.Spatter;
    /// <summary>Drops per stamp at no pressure, and how many more at full pressure.</summary>
    public float Drops { get; init; } = 0.5f;
    public float DropsPress { get; init; } = 2.5f;
    /// <summary>How far drops land from the line, in pen sizes.</summary>
    public float RadMin { get; init; } = 2f;
    public float RadBase { get; init; } = 1.3f;
    public float RadPress { get; init; } = 1.2f;
    /// <summary>1 = even over the distance, higher = closer to the line.</summary>
    public float Falloff { get; init; } = 0.9f;
    /// <summary>Share of drops that fly further, and how much further.</summary>
    public float StrayShare { get; init; } = 0.06f;
    public float Stray { get; init; } = 0.8f;
    public float DropMin { get; init; } = 0.3f;
    public float DropBase { get; init; } = 0.02f;
    public float DropSpan { get; init; } = 0.34f;
    /// <summary>Higher = big drops are rarer.</summary>
    public float SizePower { get; init; } = 5f;
    /// <summary>A drop wider than this lands uneven: a few smaller drops sit on its rim.</summary>
    public float SplashFrom { get; init; } = 1.3f;
    public float Stretch { get; init; } = 0.30f;
    public float AlphaBase { get; init; } = 0.86f;
    public float AlphaSpan { get; init; } = 0.14f;
}

/// <summary>Draws the pens that are lines and patterns rather than stamps. The page, the live stroke, the
/// thumbnail, the previews and the exports all come through here.</summary>
public static class ShapePens
{
    /// <summary>One straight piece of a line pen. A dot has both ends in the same place.</summary>
    public readonly record struct Piece(Vector2 A, Vector2 B, float Width);

    public static int Draw(CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s, Vector2 offset,
        int pointLimit, Color color, float layerMul, PenLook look)
    {
        int n = Math.Min(pointLimit, s.Points.Count);
        if (n <= 0 || layerMul <= 0f) return 0;
        float op = Math.Clamp((s.Opacity ?? 1f) * layerMul, 0.02f, 1f) * (color.A / 255f);
        color.A = 255;
        return look switch
        {
            LineLook line => DrawLine(ds, s, offset, n, color, op, line),
            PatternLook pattern => DrawPattern(ds, rc, s, offset, n, color, op, pattern),
            _ => 0
        };
    }

    // ------------------------------------------------------------------ lines

    private static int DrawLine(CanvasDrawingSession ds, PenStroke s, Vector2 offset, int n, Color color, float op, LineLook L)
    {
        // Pieces overlap at their round ends, so a see-through line is drawn solid and faded as a whole.
        CanvasActiveLayer? layer = null;
        if (op < 0.999f)
        {
            s.GetBounds(out float x0, out float y0, out float x1, out float y1);
            float pad = StampRenderer.BakePadFor(s, L);
            layer = ds.CreateLayer(op, new Rect(x0 + offset.X - pad, y0 + offset.Y - pad,
                Math.Max(2f, x1 - x0 + pad * 2f), Math.Max(2f, y1 - y0 + pad * 2f)));
        }
        int count = 0;
        try
        {
            if (L.Kind == LineKind.Dashes) return DrawDashes(ds, s, offset, n, color, L);
            foreach (var p in Pieces(s, n, L))
            {
                count++;
                if (p.A == p.B) ds.FillCircle(p.A + offset, p.Width * 0.5f, color);
                else ds.DrawLine(p.A + offset, p.B + offset, color, p.Width, LegacyStrokeRenderer.RoundStyle);
            }
        }
        finally { layer?.Dispose(); }
        return count;
    }

    /// <summary>All dashes of a stroke as one shape: drawn piece by piece, a dash that runs over several points
    /// shows a darker spot at every joint.</summary>
    private static int DrawDashes(CanvasDrawingSession ds, PenStroke s, Vector2 offset, int n, Color color, LineLook L)
    {
        int count = 0;
        float width = 0f;
        Vector2 last = default;
        bool open = false;
        using var pb = new CanvasPathBuilder(ds);
        foreach (var p in Pieces(s, n, L))
        {
            if (p.A == p.B) { ds.FillCircle(p.A + offset, p.Width * 0.5f, color); count++; continue; }
            width = p.Width;
            if (!open || Vector2.DistanceSquared(p.A, last) > 1e-4f)
            {
                if (open) pb.EndFigure(CanvasFigureLoop.Open);
                pb.BeginFigure(p.A + offset);
                open = true;
                count++;
            }
            pb.AddLine(p.B + offset);
            last = p.B;
        }
        if (open)
        {
            pb.EndFigure(CanvasFigureLoop.Open);
            using var geo = CanvasGeometry.CreatePath(pb);
            ds.DrawGeometry(geo, color, width, LegacyStrokeRenderer.RoundStyle);
        }
        return count;
    }

    /// <summary>The line cut into pieces of one width each. Dots and dashes are placed by the distance from the
    /// start of the stroke, so what is left after erasing keeps its rhythm (<see cref="PenStroke.ArcStart"/>).</summary>
    public static IEnumerable<Piece> Pieces(PenStroke s, int n, LineLook L)
    {
        var pts = s.Points;
        n = Math.Min(n, pts.Count);
        if (n <= 0) yield break;
        float W(int i) => L.Law.Width(s.Size, PenRenderVersion.EvaluateStampedPressure(s, pts[i].Pressure));
        static Vector2 P(StrokePoint p) => new(p.X, p.Y);

        if (n == 1)
        {
            yield return new Piece(P(pts[0]), P(pts[0]), Math.Max(1.2f, W(0)));
            yield break;
        }

        if (L.Kind == LineKind.Ribbon)
        {
            float w0 = W(0);
            for (int i = 1; i < n; i++)
            {
                Vector2 a = P(pts[i - 1]), b = P(pts[i]);
                float w1 = W(i);
                // Where the width changes fast, more and shorter pieces keep the edge smooth.
                int cuts = Math.Clamp((int)MathF.Ceiling(MathF.Abs(w1 - w0) / 0.5f), 1, 12);
                for (int k = 0; k < cuts; k++)
                {
                    float t0 = k / (float)cuts, t1 = (k + 1) / (float)cuts;
                    var pa = Vector2.Lerp(a, b, t0);
                    var pb = Vector2.Lerp(a, b, t1);
                    yield return new Piece(pa, pb, w0 + (w1 - w0) * (t0 + t1) * 0.5f);
                }
                w0 = w1;
            }
            yield break;
        }

        float width = L.Law.Width(s.Size, 0.5f);
        float on = L.Kind == LineKind.Dots ? 0f : L.On * width;
        float period = Math.Max(0.5f, on + L.Off * width);
        float arc = s.ArcStart;
        int emitted = 0;
        for (int i = 1; i < n; i++)
        {
            Vector2 a = P(pts[i - 1]), b = P(pts[i]);
            float len = Vector2.Distance(a, b);
            if (len <= 1e-5f) continue;
            float end = arc + len;
            if (on <= 0f)
            {
                for (double k = Math.Ceiling(arc / period - 1e-4); k * period < end - 1e-4f * period; k++)
                {
                    float t = Math.Clamp((float)(k * period - arc) / len, 0f, 1f);
                    var at = Vector2.Lerp(a, b, t);
                    yield return new Piece(at, at, width);
                    emitted++;
                }
            }
            else
            {
                for (double k = Math.Floor(arc / period); k * period < end; k++)
                {
                    float d0 = MathF.Max(arc, (float)(k * period)), d1 = MathF.Min(end, (float)(k * period) + on);
                    if (d1 <= d0) continue;
                    yield return new Piece(Vector2.Lerp(a, b, (d0 - arc) / len), Vector2.Lerp(a, b, (d1 - arc) / len), width);
                    emitted++;
                }
            }
            arc = end;
        }
        // A piece left over from erasing can be shorter than a gap. It still has to be there to be seen and removed.
        if (emitted == 0) yield return new Piece(P(pts[0]), P(pts[0]), width);
    }

    // ------------------------------------------------- outlines and vector files

    private static readonly CanvasStrokeStyle DotOutline = OutlineOf(AppPenLooks.Dotted);
    private static readonly CanvasStrokeStyle DashOutline = OutlineOf(AppPenLooks.Dashed);

    private static CanvasStrokeStyle OutlineOf(LineLook L) => new()
    {
        // In line widths, as the strokes' own dots and dashes are.
        CustomDashStyle = new[] { L.Kind == LineKind.Dots ? 0f : L.On, L.Off },
        DashCap = CanvasCapStyle.Round, StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round,
        LineJoin = CanvasLineJoin.Round,
    };

    /// <summary>How a shape's outline is broken up by this pen; null for a pen that draws it whole.</summary>
    public static CanvasStrokeStyle? OutlineStyle(PenType pen) => pen switch
    {
        PenType.Dotted => DotOutline,
        PenType.Dashed => DashOutline,
        _ => null
    };

    /// <summary>A shape's outline as this pen breaks it up, for a vector file.</summary>
    public static IEnumerable<List<(float X, float Y)>> BreakOutline(List<(float X, float Y)> pts, bool closed, PenType pen, float width)
    {
        if (PenLooks.Default(pen) is not LineLook { Kind: not LineKind.Ribbon } L) { yield return pts; yield break; }
        var s = new PenStroke { Pen = pen, Size = width / Math.Max(1e-3f, L.Law.Width(1f, 0.5f)) };
        foreach (var p in pts) s.Points.Add(new StrokePoint(p.X, p.Y, 0.5f));
        if (closed && pts.Count > 0) s.Points.Add(new StrokePoint(pts[0].X, pts[0].Y, 0.5f));
        foreach (var path in ExportPaths(s, L, 1f)) yield return path.Points;
    }

    /// <summary>A line pen's stroke for PDF, SVG and HTML: clean vector lines, sharp at any size. Neighbouring
    /// pieces of nearly the same width become one path.</summary>
    public static List<PdfVectorPath> ExportPaths(PenStroke s, LineLook L, float alpha)
    {
        var paths = new List<PdfVectorPath>();
        List<(float X, float Y)>? run = null;
        float lo = 0f, hi = 0f;
        Vector2 last = default;
        void Close()
        {
            if (run != null) paths.Add(new PdfVectorPath(run, s.Color, (lo + hi) * 0.5f, false, alpha));
            run = null;
        }
        foreach (var p in Pieces(s, s.Points.Count, L))
        {
            if (p.A == p.B)
            {
                Close();
                // A line of no length with round ends is a dot, but some readers leave it out.
                paths.Add(new PdfVectorPath(new List<(float X, float Y)> { (p.A.X - 0.01f, p.A.Y), (p.A.X + 0.01f, p.A.Y) }, s.Color, p.Width, false, alpha));
                continue;
            }
            float nlo = Math.Min(lo, p.Width), nhi = Math.Max(hi, p.Width);
            if (run == null || p.A != last || nhi - nlo > Math.Max(0.12f, nlo * 0.06f))
            {
                Close();
                run = new List<(float X, float Y)> { (p.A.X, p.A.Y) };
                nlo = nhi = p.Width;
            }
            run.Add((p.B.X, p.B.Y));
            (lo, hi, last) = (nlo, nhi, p.B);
        }
        Close();
        return paths;
    }

    // --------------------------------------------------------------- patterns

    private readonly record struct TileKey(PatternKind Kind, int Weight, int Px, uint Argb);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CanvasDevice, Dictionary<TileKey, CanvasRenderTarget>> _tiles = new();
    private const int MaxTiles = 64;

    private static int DrawPattern(CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s, Vector2 offset,
        int n, Color color, float op, PatternLook L)
    {
        var pts = s.Points;
        float band = L.BandWidth(s.Size);
        var m = ds.Transform;
        float zoom = MathF.Sqrt(MathF.Abs(m.M11 * m.M22 - m.M12 * m.M21)) * (ds.Dpi / 96f);
        using var brush = PatternBrush(rc, L, color, zoom);
        brush.Opacity = op;
        var ground = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(255f * op * L.Ground), 0, 255), color.R, color.G, color.B);

        if (n == 1)
        {
            var at = new Vector2(pts[0].X, pts[0].Y) + offset;
            if (ground.A > 0) ds.FillCircle(at, band * 0.5f, ground);
            ds.FillCircle(at, band * 0.5f, brush);
            return 1;
        }
        using var pb = new CanvasPathBuilder(rc);
        pb.BeginFigure(new Vector2(pts[0].X, pts[0].Y) + offset);
        for (int i = 1; i < n; i++) pb.AddLine(new Vector2(pts[i].X, pts[i].Y) + offset);
        pb.EndFigure(CanvasFigureLoop.Open);
        using var geo = CanvasGeometry.CreatePath(pb);
        if (ground.A > 0) ds.DrawGeometry(geo, ground, band, LegacyStrokeRenderer.RoundStyle);
        ds.DrawGeometry(geo, brush, band, LegacyStrokeRenderer.RoundStyle);
        return n - 1;
    }

    /// <summary>One repeat of the pattern as a small picture, made at about the size it is shown at so that it
    /// stays sharp, laid out over the page from the page's own origin.</summary>
    private static CanvasImageBrush PatternBrush(ICanvasResourceCreator rc, PatternLook L, Color color, float zoom)
    {
        float want = L.Pitch * Math.Clamp(zoom, 0.05f, 16f) * 2f;
        int px = 8;
        while (px < want && px < 256) px *= 2;
        var key = new TileKey(L.Kind, (int)MathF.Round(L.Weight * 1000f), px,
            ((uint)color.R << 16) | ((uint)color.G << 8) | color.B);
        var tiles = _tiles.GetOrCreateValue(rc.Device);
        CanvasRenderTarget? tile;
        lock (tiles)
        {
            if (!tiles.TryGetValue(key, out tile))
            {
                // Not disposed: a drawing still under way may hold one. The collector takes them.
                if (tiles.Count >= MaxTiles) tiles.Clear();
                tiles[key] = tile = MakeTile(rc, L, color, px);
            }
        }
        float scale = L.Pitch / px;
        return new CanvasImageBrush(rc, tile)
        {
            ExtendX = CanvasEdgeBehavior.Wrap,
            ExtendY = CanvasEdgeBehavior.Wrap,
            SourceRectangle = new Rect(0, 0, px, px),
            Interpolation = CanvasImageInterpolation.Linear,
            Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateRotation(L.AngleDeg * MathF.PI / 180f),
        };
    }

    private static CanvasRenderTarget MakeTile(ICanvasResourceCreator rc, PatternLook L, Color color, int px)
    {
        var rt = new CanvasRenderTarget(rc, px, px, 96f);
        using var ds = rt.CreateDrawingSession();
        ds.Clear(Colors.Transparent);
        float w = px * L.Weight, mid = px * 0.5f;
        switch (L.Kind)
        {
            case PatternKind.Dots:
                ds.FillCircle(mid, mid, w * 0.5f, color);
                break;
            case PatternKind.Cross:
                ds.FillRectangle(0, mid - w * 0.5f, px, w, color);
                ds.FillRectangle(mid - w * 0.5f, 0, w, px, color);
                break;
            default:
                ds.FillRectangle(0, mid - w * 0.5f, px, w, color);
                break;
        }
        return rt;
    }

    /// <summary>Forgets the pattern pictures of a device that is gone.</summary>
    public static void Invalidate(CanvasDevice? device)
    {
        if (device != null) _tiles.Remove(device);
    }
}
