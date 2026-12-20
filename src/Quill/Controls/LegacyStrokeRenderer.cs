using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Quill.Models;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// Frozen vector stroke renderer preserving the exact 189b6f4 per-pen look for
/// every legacy stroke (<c>Rv == 0</c>) and every plain pen (Standard, Monoline,
/// Rollerball, FeltTip, Calligraphy, Highlighter, Fountain, Gel, Ballpoint, and
/// pre-redesign Crayon, Watercolor, Brush, Marker).
///
/// <para>Owner decision (2026-11-30): old strokes keep their look EXACTLY. Do not
/// alter any width formula, alpha value, offset pass, or cap style in this class.</para>
/// </summary>
public static class LegacyStrokeRenderer
{
    public static readonly CanvasStrokeStyle RoundStyle = new()
    {
        StartCap = CanvasCapStyle.Round,
        EndCap = CanvasCapStyle.Round,
        LineJoin = CanvasLineJoin.Round
    };

    public static readonly CanvasStrokeStyle FlatStyle = new()
    {
        StartCap = CanvasCapStyle.Flat,
        EndCap = CanvasCapStyle.Flat,
        LineJoin = CanvasLineJoin.Round
    };

    public static void Draw(CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s,
        Vector2 offset, int n, Color color, float layerMul,
        CanvasStrokeStyle? roundStyle = null, CanvasStrokeStyle? flatStyle = null)
    {
        var pts = s.Points;
        if (n <= 0 || pts.Count == 0) return;
        n = Math.Min(n, pts.Count);
        if (layerMul <= 0f) return;

        var rStyle = roundStyle ?? RoundStyle;
        var fStyle = flatStyle ?? FlatStyle;

        float op = Math.Clamp((s.Opacity ?? 1f) * layerMul, 0.02f, 1f);
        byte Al(int a) => (byte)Math.Clamp(a * op, 1, 255);
        color.A = Al(color.A);

        if (s.Pen == PenType.Highlighter)
        {
            color.A = Al(110);
            float hw = s.Size * 2.4f;
            if (n == 1)
            {
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, hw / 2, color);
                return;
            }
            // single continuous geometry with FLAT caps -> no rounded end blobs
            DrawPolyline(ds, rc, pts, n, offset, color, hw, fStyle);
            return;
        }

        if (s.Pen == PenType.Pencil)
        {
            // Graphite: one continuous soft core (no beaded round-cap dots) plus
            // two faint offset passes for grain. Width follows average pressure.
            float prAvg = 0;
            for (int i = 0; i < n; i++) prAvg += pts[i].Pressure;
            prAvg = n > 0 ? prAvg / n : 0.5f;
            if (prAvg <= 0.01f) prAvg = 0.5f;
            float sens = s.Sens <= 0.01f ? 1f : s.Sens;
            float pw = Math.Max(0.6f, s.Size * (0.45f + 0.7f * sens * prAvg));
            if (n == 1)
            {
                var c1 = color; c1.A = Al(150);
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, Math.Max(0.6f, pw / 2), c1);
                return;
            }
            var core = color; core.A = Al(145);
            DrawPolyline(ds, rc, pts, n, offset, core, pw, rStyle);
            var grain = color; grain.A = Al(55);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(0.5f, 0.45f), grain, pw * 0.5f, rStyle);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(-0.45f, -0.4f), grain, pw * 0.45f, rStyle);
            return;
        }

        if (s.Pen == PenType.Crayon)
        {
            // waxy, thick and grainy — heavier and more textured than the pencil
            float prAvg = 0;
            for (int i = 0; i < n; i++) prAvg += pts[i].Pressure;
            prAvg = n > 0 ? prAvg / n : 0.5f;
            if (prAvg <= 0.01f) prAvg = 0.5f;
            float sens = s.Sens <= 0.01f ? 1f : s.Sens;
            float cw = Math.Max(1.2f, s.Size * (0.9f + 0.7f * sens * prAvg));
            if (n == 1)
            {
                var c1 = color; c1.A = Al(220);
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, Math.Max(1f, cw / 2), c1);
                return;
            }
            var coreC = color; coreC.A = Al(210);
            DrawPolyline(ds, rc, pts, n, offset, coreC, cw, rStyle);
            var gr = color; gr.A = Al(70);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(0.8f, 0.7f), gr, cw * 0.55f, rStyle);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(-0.7f, -0.6f), gr, cw * 0.5f, rStyle);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(0.2f, -0.8f), gr, cw * 0.4f, rStyle);
            return;
        }

        if (s.Pen == PenType.Watercolor)
        {
            // soft translucent wash that builds up where strokes overlap
            var wc = color; wc.A = Al(70);
            float ww = Math.Max(1.5f, s.Size * 2.2f);
            if (n == 1)
            {
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, ww / 2, wc);
                return;
            }
            var wc2 = color; wc2.A = Al(42);
            DrawPolyline(ds, rc, pts, n, offset, wc2, ww * 1.5f, rStyle);
            DrawPolyline(ds, rc, pts, n, offset, wc, ww, rStyle);
            return;
        }

        if (s.Pen == PenType.Monoline)
        {
            // perfectly even technical line, independent of pressure
            float mw = Math.Max(0.6f, s.Size);
            if (n == 1)
            {
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, mw / 2, color);
                return;
            }
            DrawPolyline(ds, rc, pts, n, offset, color, mw, rStyle);
            return;
        }

        if (s.Pen == PenType.Marker) color.A = Al(235);
        else if (s.Pen == PenType.Ballpoint) color.A = Al(240);

        if (n == 1)
        {
            float w0 = SegmentWidth(s, pts[0], pts[0], 0);
            ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, Math.Max(0.6f, w0 / 2), color);
            return;
        }

        for (int i = 1; i < n; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            float w = SegmentWidth(s, a, b, i);
            ds.DrawLine(
                new Vector2(a.X, a.Y) + offset,
                new Vector2(b.X, b.Y) + offset,
                color, w, rStyle);
        }
    }

    public static void DrawPolyline(CanvasDrawingSession ds, ICanvasResourceCreator rc,
        List<StrokePoint> pts, int n, Vector2 offset, Color color, float width, CanvasStrokeStyle style)
    {
        if (n < 2) return;
        using var pb = new CanvasPathBuilder(rc);
        pb.BeginFigure(new Vector2(pts[0].X, pts[0].Y) + offset);
        for (int i = 1; i < n; i++)
            pb.AddLine(new Vector2(pts[i].X, pts[i].Y) + offset);
        pb.EndFigure(CanvasFigureLoop.Open);
        using var geo = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(geo, color, width, style);
    }

    public static float EvaluatePressure(PenStroke s, float rawPr)
    {
        float pr = rawPr <= 0.01f ? 0.5f : rawPr;
        if (s.PressureCurve is { Count: >= 3 } pc)
        {
            float t = Math.Clamp(pr, 0f, 1f);
            if (pc.Count >= 6)
            {
                Span<float> xs = stackalloc float[5] { 0f, pc[0], pc[2], pc[4], 1f };
                Span<float> ys = stackalloc float[5] { 0f, pc[1], pc[3], pc[5], 1f };
                pr = ys[4];
                for (int k = 1; k < 5; k++)
                    if (t <= xs[k])
                    {
                        float dx = Math.Max(1e-4f, xs[k] - xs[k - 1]);
                        pr = ys[k - 1] + (ys[k] - ys[k - 1]) * (t - xs[k - 1]) / dx;
                        break;
                    }
            }
            else
            {
                float mid = pc[1];   // legacy single-midpoint quadratic
                pr = 2f * (1f - t) * t * mid + t * t;
            }
        }
        return pr;
    }

    public static float SegmentWidth(PenStroke s, StrokePoint a, StrokePoint b, int index)
    {
        float pr = EvaluatePressure(s, (a.Pressure + b.Pressure) * 0.5f);
        float sens = s.Sens <= 0.01f ? 1f : s.Sens;
        switch (s.Pen)
        {
            case PenType.Pencil:
            {
                // graphite: light pressure response + grainy width jitter
                float jitter = 0.82f + 0.36f * (((uint)(index * 2654435761) % 1000) / 1000f);
                return Math.Max(0.4f, s.Size * (0.4f + 0.7f * sens * pr) * jitter);
            }
            case PenType.Marker:
            {
                // chisel tip: width from stroke direction, indifferent to pressure
                double angM = Math.Atan2(b.Y - a.Y, b.X - a.X);
                float nibM = (float)Math.Abs(Math.Sin(angM - 0.78));
                return Math.Max(1f, s.Size * (0.5f + 1.25f * nibM));
            }
            case PenType.Calligraphy:
            {
                // extreme nib contrast + pressure
                double angC = Math.Atan2(b.Y - a.Y, b.X - a.X);
                float nibC = (float)Math.Abs(Math.Sin(angC - 0.7));
                return Math.Max(0.35f, s.Size * (0.2f + 1.75f * nibC) * (0.4f + 0.95f * sens * pr));
            }
            case PenType.Standard:
                return Math.Max(0.5f, s.Size * (0.5f + 1.0f * sens * pr));
            case PenType.Brush:
                // very pressure-hungry: thin whisper -> fat daub
                return Math.Max(0.4f, s.Size * (0.12f + 3.2f * sens * pr * pr));
            case PenType.Fountain:
            {
                // Broad-edge nib held ~40°: strong thick (down/perpendicular) vs
                // thin (across the nib) contrast, with a gentle, wet pressure
                // response — reads like real fountain-pen calligraphy.
                double ang = Math.Atan2(b.Y - a.Y, b.X - a.X);
                float nib = (float)Math.Abs(Math.Sin(ang - 0.7));   // 0 thin .. 1 thick
                float contrast = 0.22f + 1.15f * nib;
                float press = 0.78f + 0.5f * sens * pr;             // gentle flow, not flex
                return Math.Max(0.5f, s.Size * 0.62f * contrast * press);
            }
            case PenType.Rollerball:
                return Math.Max(0.4f, s.Size * (0.7f + 0.5f * sens * pr));
            case PenType.Gel:
                return Math.Max(0.6f, s.Size * (0.85f + 0.5f * sens * pr));
            case PenType.Ballpoint:
                return Math.Max(0.35f, s.Size * (0.55f + 0.6f * sens * pr));
            case PenType.FeltTip:
                return Math.Max(1f, s.Size * (0.95f + 0.35f * sens * pr));
            default:
                return s.Size;
        }
    }
}
