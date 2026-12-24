namespace Quill.Models;

/// <summary>
/// Pens whose width does not simply follow the pressure of the hand (CONCEPTS-REF 75). What they do is worked out
/// while the stroke is drawn and kept as the stroke's own pressure, so the file format does not change, the eraser,
/// copies and undo need to know nothing about it, and an older build keeps every value.
///
/// <list type="bullet">
/// <item>Speed Pen and Flow Pen: speed of the hand. They work with a mouse and a finger too.</item>
/// <item>Dip Pen: pressure as it is, drawn to a point at both ends.</item>
/// </list>
/// </summary>
public static class StrokeDynamics
{
    public static bool FollowsSpeed(PenType pen) => pen is PenType.SpeedPen or PenType.FlowPen;
    public static bool HasPointedEnds(PenType pen) => pen is PenType.DipPen;

    /// <summary>No stored pressure goes below this: the renderer reads 0.01 and less as "no pressure known".</summary>
    public const float LeastPressure = 0.03f;

    /// <summary>Hand speed at which a speed pen is half way between its two widths, in screen units (1/96 inch)
    /// per millisecond. Quick handwriting is about 1, careful drawing about 0.15.</summary>
    public const float HalfSpeed = 0.55f;
    /// <summary>How long the pen takes to follow a change of speed, in milliseconds. Without it every uneven
    /// report from the pen would show as a knot in the line.</summary>
    public const float FollowMs = 45f;

    /// <summary>Follows the speed of one stroke.</summary>
    public struct SpeedMeter
    {
        private float _x, _y, _speed;
        private ulong _time;

        /// <param name="micros">Time of the point in microseconds, as the system reports it.</param>
        public void Start(float x, float y, ulong micros)
        {
            _x = x; _y = y; _time = micros;
            _speed = HalfSpeed;    // a stroke starts at the middle width: starting at rest would leave a blob
        }

        /// <summary>The pressure to keep for a point the hand has just reached.</summary>
        /// <param name="zoom">Page to screen, so that the same movement of the hand gives the same line at any zoom.</param>
        public float Next(PenType pen, float x, float y, ulong micros, float zoom)
        {
            float dx = x - _x, dy = y - _y;
            float dist = MathF.Sqrt(dx * dx + dy * dy) * Math.Max(1e-3f, zoom);
            // Points reported together, or a clock that stood still or ran back, say nothing about speed.
            float ms = micros > _time ? (micros - _time) / 1000f : 0f;
            if (ms > 0.05f)
            {
                float now = Math.Min(dist / ms, 12f);
                _speed += (now - _speed) * (1f - MathF.Exp(-ms / FollowMs));
                _time = micros;
                _x = x; _y = y;
            }
            return PressureAt(pen, _speed);
        }
    }

    /// <summary>The pressure that stands for a speed.</summary>
    public static float PressureAt(PenType pen, float speed)
    {
        float fast = speed <= 0f ? 0f : speed / (speed + HalfSpeed);
        return Math.Clamp(pen == PenType.FlowPen ? fast : 1f - fast, LeastPressure, 1f);
    }

    /// <summary>Length of the pointed start and end in pen sizes, and the most of a short stroke each may take.</summary>
    public const float PointIn = 3.5f, PointOut = 6f, PointInShare = 0.25f, PointOutShare = 0.40f;

    /// <summary>Writes the pressures of a stroke with pointed ends: the hand's own (<paramref name="hand"/>) brought
    /// down towards both ends. The live and the finished stroke both come from here, so nothing jumps when the pen
    /// lifts. A dot stays a dot.</summary>
    /// <returns>The first point whose pressure changed, or the number of points if none did.</returns>
    public static int ApplyPoints(List<StrokePoint> pts, List<float> hand, float size)
    {
        int n = Math.Min(pts.Count, hand.Count);
        if (n == 0) return 0;
        float total = 0f;
        for (int i = 1; i < n; i++) total += Gap(pts, i);
        size = Math.Max(0.5f, size);

        bool dot = total < size * 0.8f;
        float lenIn = MathF.Min(size * PointIn, total * PointInShare);
        float lenOut = MathF.Min(size * PointOut, total * PointOutShare);
        int first = n;
        float arc = 0f;
        for (int i = 0; i < n; i++)
        {
            if (i > 0) arc += Gap(pts, i);
            float raw = hand[i] <= 0.01f ? 0.5f : hand[i];
            float p = dot ? raw : raw * Rise(arc, lenIn) * Rise(total - arc, lenOut);
            p = Math.Clamp(p, LeastPressure, 1f);
            if (p != pts[i].Pressure)
            {
                pts[i].Pressure = p;
                if (first == n) first = i;
            }
        }
        return first;
    }

    /// <summary>Follows one stroke from pen down to pen up for the page: which pressure to keep for every point,
    /// and what the hand itself did. Pens that simply follow the hand pass through unchanged.</summary>
    public sealed class Shaper
    {
        private readonly List<float> _hand = new();
        private SpeedMeter _meter;
        private PenType _pen;

        /// <summary>Pen down. <paramref name="resumed"/> is what the hand did in a stroke that is picked up again.</summary>
        public float Begin(PenType pen, float x, float y, float pressure, ulong micros, IReadOnlyList<float>? resumed = null)
        {
            _pen = pen;
            _hand.Clear();
            if (resumed != null) _hand.AddRange(resumed);
            _hand.Add(pressure);
            _meter.Start(x, y, micros);
            return FollowsSpeed(pen) ? PressureAt(pen, HalfSpeed) : pressure;
        }

        /// <summary>The pressure to keep for a new point.</summary>
        public float Next(float x, float y, float pressure, ulong micros, float zoom)
        {
            _hand.Add(pressure);
            return FollowsSpeed(_pen) ? _meter.Next(_pen, x, y, micros, zoom) : pressure;
        }

        /// <summary>Brings the live stroke's ends to a point.</summary>
        /// <returns>The first point that changed, or the number of points if none did.</returns>
        public int Shape(List<StrokePoint> pts, float size) =>
            HasPointedEnds(_pen) ? ApplyPoints(pts, _hand, size) : pts.Count;

        /// <summary>Gives the points the hand's own pressures back, before the stroke is tidied up at pen up.</summary>
        public void Unshape(List<StrokePoint> pts)
        {
            if (!HasPointedEnds(_pen)) return;
            for (int i = 0; i < pts.Count && i < _hand.Count; i++) pts[i].Pressure = _hand[i];
        }

        /// <summary>Pen up, after tidying: shapes the finished stroke.</summary>
        /// <returns>What the hand did, for a stroke that is picked up again; null for pens that need no record.</returns>
        public List<float>? Finish(List<StrokePoint> pts, float size)
        {
            if (!HasPointedEnds(_pen)) return null;
            var hand = pts.ConvertAll(p => p.Pressure);
            ApplyPoints(pts, hand, size);
            return hand;
        }
    }

    private static float Gap(List<StrokePoint> pts, int i)
    {
        float dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static float Rise(float distance, float length)
    {
        if (length <= 1e-4f || distance >= length) return 1f;
        return MathF.Pow(Math.Max(0f, distance) / length, 0.75f);
    }
}
