using System.Numerics;
using Quill.Helpers;

namespace Quill.Models;

/// <summary>
/// Splits or displaces a <see cref="PenStroke"/> along an eraser segment while
/// tracking cumulative arc length from the parent stroke's start, so fragments
/// of stamped strokes (<c>Rv &gt; 0</c>) keep their exact stamp sequence via
/// <see cref="PenStroke.ArcStart"/>.
/// </summary>
public static class StrokeFragmenter
{
    public readonly record struct FragmentRun(List<StrokePoint> Points, float ArcOffset);

    public static List<PenStroke>? Split(PenStroke s, EraserStyle style, Vector2 from, Vector2 to, float radius)
    {
        List<FragmentRun>? runs = style switch
        {
            EraserStyle.Slice => SliceRuns(s, from, to),
            EraserStyle.Nudge => NudgeRuns(s, from, to, radius),
            EraserStyle.SoftMask => SoftMaskRuns(s, from, to, radius),
            _ => HardMaskRuns(s, from, to, radius),
        };
        if (runs == null) return null;

        var outFrags = new List<PenStroke>(runs.Count);
        foreach (var run in runs)
        {
            if (run.Points.Count < 1) continue;
            var frag = s.CloneWithPoints(run.Points);
            if (s.Rv > 0) frag.ArcStart = s.ArcStart + run.ArcOffset;
            outFrags.Add(frag);
        }
        return outFrags;
    }

    public static List<FragmentRun> HardMaskRuns(PenStroke s, Vector2 from, Vector2 to, float r)
    {
        var runs = new List<FragmentRun>();
        var cur = new List<StrokePoint>();
        float arc = 0f, curStartArc = 0f;
        var pts = s.Points;
        for (int i = 0; i < pts.Count; i++)
        {
            if (i > 0)
            {
                float dx = pts[i].X - pts[i - 1].X;
                float dy = pts[i].Y - pts[i - 1].Y;
                arc += MathF.Sqrt(dx * dx + dy * dy);
            }
            var p = pts[i];
            if (GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to) > r)
            {
                if (cur.Count == 0) curStartArc = arc;
                cur.Add(p);
            }
            else
            {
                if (cur.Count > 1) runs.Add(new FragmentRun(cur, curStartArc));
                cur = new List<StrokePoint>();
            }
        }
        if (cur.Count > 1) runs.Add(new FragmentRun(cur, curStartArc));
        return runs;
    }

    public static List<FragmentRun> SoftMaskRuns(PenStroke s, Vector2 from, Vector2 to, float r)
    {
        float outer = r * 1.7f;
        var runs = new List<FragmentRun>();
        var cur = new List<StrokePoint>();
        float arc = 0f, curStartArc = 0f;
        var pts = s.Points;
        for (int i = 0; i < pts.Count; i++)
        {
            if (i > 0)
            {
                float dx = pts[i].X - pts[i - 1].X;
                float dy = pts[i].Y - pts[i - 1].Y;
                arc += MathF.Sqrt(dx * dx + dy * dy);
            }
            var p = pts[i];
            float d = GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to);
            if (d <= r)
            {
                if (cur.Count > 1) runs.Add(new FragmentRun(cur, curStartArc));
                cur = new List<StrokePoint>();
                continue;
            }
            if (cur.Count == 0) curStartArc = arc;
            if (d < outer)
            {
                float f = (d - r) / (outer - r);
                float taper = 0.12f + 0.88f * f * f;
                // 75: the new pens keep pressures down to 0.03, and 0.01 or less would read as "unknown" and draw wide
                float least = s.Pen >= PenType.SpeedPen && p.Pressure > 0.01f ? 0.011f : 0f;
                cur.Add(new StrokePoint(p.X, p.Y, MathF.Max(least, p.Pressure * taper)));
            }
            else cur.Add(p);
        }
        if (cur.Count > 1) runs.Add(new FragmentRun(cur, curStartArc));
        return runs;
    }

    public static List<FragmentRun>? SliceRuns(PenStroke s, Vector2 from, Vector2 to)
    {
        var pts = s.Points;
        if (pts.Count < 4) return null;
        float arc = 0f;
        for (int i = 1; i < pts.Count; i++)
        {
            var a = new Vector2(pts[i - 1].X, pts[i - 1].Y);
            var b = new Vector2(pts[i].X, pts[i].Y);
            float seg = Vector2.Distance(a, b);
            arc += seg;
            if (!SegmentsCross(a, b, from, to)) continue;
            var left = pts.GetRange(0, i);
            var right = pts.GetRange(i, pts.Count - i);
            if (left.Count < 2 || right.Count < 2) continue;
            return new List<FragmentRun>
            {
                new(left, 0f),
                new(right, arc)
            };
        }
        return null;
    }

    public static List<FragmentRun> NudgeRuns(PenStroke s, Vector2 from, Vector2 to, float r)
    {
        var run = new List<StrokePoint>(s.Points.Count);
        foreach (var p in s.Points)
        {
            var pv = new Vector2(p.X, p.Y);
            var c = ClosestOnSegment(pv, from, to);
            var away = pv - c;
            float d = away.Length();
            if (d >= r) { run.Add(p); continue; }
            Vector2 dir = d > 1e-3f ? away / d : PerpUnit(to - from);
            var np = c + dir * r;
            run.Add(new StrokePoint(np.X, np.Y, p.Pressure));
        }
        return new List<FragmentRun> { new(run, 0f) };
    }

    private static Vector2 ClosestOnSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        if (len2 < 1e-6f) return a;
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0f, 1f);
        return a + ab * t;
    }

    private static Vector2 PerpUnit(Vector2 v)
    {
        var n = new Vector2(-v.Y, v.X);
        float len = n.Length();
        return len > 1e-3f ? n / len : new Vector2(0, 1);
    }

    private static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        static float Cross(Vector2 o, Vector2 e, Vector2 p) =>
            (e.X - o.X) * (p.Y - o.Y) - (e.Y - o.Y) * (p.X - o.X);
        float d1 = Cross(c, d, a);
        float d2 = Cross(c, d, b);
        float d3 = Cross(a, b, c);
        float d4 = Cross(a, b, d);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
               ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }
}
