using System;
using System.Collections.Generic;
using Quill.Models;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// THE PEN PICTURES of the dial and the pen bar - the pure half, with no WinUI and no Win2D in
/// it, so that <c>tools/DialProof</c> can link this file and measure the very strokes, pixels and
/// cache <see cref="ToolWheel"/> uses.
///
/// <para><b>What a slot shows</b> (CONCEPTS-REF 76.3; owner 2026-12-25: "fix the pen previews in
/// the dial, make them look like concepts' (I want the pen pattern/style visible)"). Each pen has
/// ONE mark, always the same size, rendered by the pen's own engine
/// (<c>InkSurface.RenderStrokeTo</c>): a patch rubbed in for the textured pens, so that their
/// grain, edge, spatter or pattern is seen, a scribble for the pens that write, a curve for the
/// ones whose nib or dashes show along it, a broad pass for the markers. The marks are Quill's own
/// gestures in Quill's own ink; nothing is drawn by hand and nothing comes from Concepts.</para>
///
/// <para><b>What it no longer shows.</b> Until then the mark followed the pen's size, so a fine
/// textured pen was a speck (60.19). The size is the number beside the mark. Sensitivity and the
/// pressure curve are left out as well: the mark says which pen it is, not how it is set.</para>
///
/// <para><b>Colour.</b> An unselected pen is drawn in its exact colour. The SELECTED pen's slice is
/// that colour, so its mark is the same stroke in black or white
/// (<c>DialRing.PreviewInk</c>).</para>
///
/// <para><b>Finish.</b> A pen that lays thin ink (a watercolour, a highlighter) is lifted towards
/// full strength so that it is seen at this size, by <see cref="MaxGain"/> at most, and the pen's
/// own opacity then fades it, never under <see cref="MinOpacity"/>. A pen that all but matches the
/// page gets its faint edge here (<c>DialRing.PreviewEdge</c>).</para>
///
/// <para><b>Cache.</b> <see cref="Cache{T}"/> keeps one baked bitmap per <see cref="Key"/>. A
/// repaint that changes nothing is a dictionary lookup and draws nothing.</para>
/// </summary>
public static class DialPenPreview
{
    /// <summary>The picture's side, in DIP: from the ring's colour band to the digits, as in Concepts.</summary>
    public const double Box = 26;

    public enum Gesture { Patch, Dab, Scribble, Curve, Sweep, Pass }

    /// <summary>One pen's mark: the gesture and how wide the engine lays it down, in DIP.</summary>
    public readonly record struct Mark(Gesture Gesture, double Width);

    public static Mark MarkOf(PenType t) => t switch
    {
        PenType.Standard => new(Gesture.Scribble, 2.6),
        PenType.Monoline => new(Gesture.Curve, 2.4),
        PenType.Rollerball => new(Gesture.Scribble, 1.9),
        PenType.Gel => new(Gesture.Scribble, 3.2),
        PenType.Ballpoint => new(Gesture.Scribble, 2.1),
        PenType.FeltTip => new(Gesture.Scribble, 3.8),
        PenType.Fountain => new(Gesture.Curve, 3.8),
        PenType.Calligraphy => new(Gesture.Curve, 5.0),
        PenType.SpeedPen => new(Gesture.Sweep, 4.0),
        PenType.FlowPen => new(Gesture.Sweep, 6.0),
        PenType.DipPen => new(Gesture.Scribble, 3.4),
        PenType.Dotted => new(Gesture.Curve, 2.6),
        PenType.Dashed => new(Gesture.Curve, 2.2),
        PenType.Marker => new(Gesture.Sweep, 7.0),
        PenType.Highlighter => new(Gesture.Pass, 10.0),
        PenType.Marker1 => new(Gesture.Pass, 9.0),
        PenType.Marker2 => new(Gesture.Sweep, 9.0),
        PenType.Marker3 => new(Gesture.Pass, 8.0),
        PenType.Brush => new(Gesture.Pass, 8.0),
        PenType.DryBrush => new(Gesture.Pass, 12.0),
        PenType.Airbrush => new(Gesture.Dab, 15.0),
        _ => new(Gesture.Patch, 8.0),
    };

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>The synthetic stroke of <paramref name="pen"/> in <paramref name="ink"/>, laid out in the
    /// <see cref="Box"/>. <paramref name="maxWidth"/> is the engine's own answer to how wide it draws.</summary>
    public static PenStroke Build(PenPreset pen, Color ink, Func<PenStroke, float> maxWidth)
    {
        var (gesture, width) = MarkOf(pen.Pen);
        int rv = PenRenderVersion.LatestRv(pen.Pen);
        PenStroke Lay(float size)
        {
            var s = new PenStroke
            {
                Pen = pen.Pen, Color = Hex(ink), Size = size, Sens = 1f,
                Rv = rv, Seed = rv > 0 ? PenRenderVersion.PreviewSeed : 0,
            };
            Trace(gesture, width, (x, y, p) => s.Points.Add(new StrokePoint((float)x, (float)y, (float)p)));
            return s;
        }
        float size = (float)width;
        var stroke = Lay(size);
        // A nib takes its width from direction and pressure, so ask the engine and correct.
        for (int i = 0; i < 3; i++)
        {
            float w = Math.Max(0.01f, maxWidth(stroke));
            if (Math.Abs(w - width) <= 0.02 * width) break;
            size *= (float)(width / w);
            stroke = Lay(size);
        }
        return stroke;
    }

    /// <summary>The path of a gesture for a pen <paramref name="w"/> wide: it keeps the ink inside the box.</summary>
    private static void Trace(Gesture g, double w, Action<double, double, double> to)
    {
        double c = Box / 2;
        switch (g)
        {
            case Gesture.Patch:         // rubbed round twice, the second time closing the middle
                for (int i = 0; i <= 40; i++)
                {
                    double t = i / 40.0, a = t * Math.PI * 4, k = t < 0.5 ? 1 : 1 - (t - 0.5) * 1.6;
                    to(c + (10.5 - w / 2) * k * Math.Cos(a), c + (12 - w / 2) * k * Math.Sin(a), 0.8);
                }
                break;
            case Gesture.Dab:           // one touch: a loop so small that its middle fills
                for (int i = 0; i <= 16; i++)
                {
                    double a = i / 16.0 * Math.PI * 2;
                    to(c + 0.18 * w * Math.Cos(a), c + 0.22 * w * Math.Sin(a), 0.8);
                }
                break;
            case Gesture.Scribble:      // two waves, the second lower, pressing in the middle
                for (int i = 0; i <= 60; i++)
                {
                    double t = i / 60.0, h = 10.5 - w / 2, x = 11 - w / 2;
                    to(c - x + 2 * x * t + 1.4 * Math.Sin(t * Math.PI * 5),
                       c - h * 0.35 * (t * 2 - 1) - h * 0.75 * Math.Sin(t * Math.PI * 4 - 0.5) * (1 - 0.35 * t),
                       0.2 + 0.8 * Math.Sin(Math.PI * Math.Pow(t, 0.8)));
                }
                break;
            case Gesture.Curve:         // an S: a nib shows its thick and thin, dots and dashes their row
                for (int i = 0; i <= 60; i++)
                {
                    double t = i / 60.0;
                    to(c - (9 - w / 2) * Math.Sin((t * 2 - 1) * Math.PI * 0.95), c + (11.5 - w / 2) * (1 - 2 * t), 0.8);
                }
                break;
            case Gesture.Sweep:         // one swing with a swell, for a pen that changes its width
                for (int i = 0; i <= 60; i++)
                {
                    double t = i / 60.0, r = 11 - w / 2;
                    to(c + r * (2 * t - 1), c + r - 2 * r * (t + 0.2 * Math.Sin(t * Math.PI * 2)), Math.Sin(Math.PI * Math.Min(1, 0.12 + t * 0.8)));
                }
                break;
            default:                    // one broad pass, lower left to upper right
                for (int i = 0; i <= 30; i++)
                {
                    double t = i / 30.0, r = 11.5 - w / 2;
                    to(c + r * 0.75 * (2 * t - 1), c + r * (1 - 2 * t), 0.8);
                }
                break;
        }
    }

    /// <summary>The most a mark's ink is lifted, and the least a pen's own opacity fades it to.</summary>
    public const double MaxGain = 1.8, MinOpacity = 0.4;

    /// <summary>Finishes a drawn mark in place: <paramref name="bgra"/> is premultiplied,
    /// <paramref name="px"/> square. Thin ink is lifted, the pen's opacity fades it, and
    /// <paramref name="edge"/>, when it is not transparent, is drawn round the mark's own shape.</summary>
    public static void Finish(byte[] bgra, int px, double opacity, Color edge)
    {
        int top = 0;
        for (int i = 3; i < bgra.Length; i += 4) top = Math.Max(top, bgra[i]);
        if (top == 0) return;
        double k = Math.Min(MaxGain, 255.0 / top) * Math.Clamp(opacity, MinOpacity, 1);
        if (Math.Abs(k - 1) > 0.004)
            for (int i = 0; i < bgra.Length; i++) bgra[i] = (byte)Math.Min(255, Math.Round(bgra[i] * k));
        if (edge.A == 0) return;

        int reach = Math.Max(1, (int)Math.Round(px / Box * 0.6));
        var shape = new byte[px * px];
        for (int i = 0; i < shape.Length; i++) shape[i] = bgra[i * 4 + 3];
        for (int y = 0; y < px; y++)
            for (int x = 0; x < px; x++)
            {
                int near = 0, at = (y * px + x) * 4;
                for (int dy = -reach; dy <= reach; dy++)
                    for (int dx = -reach; dx <= reach; dx++)
                    {
                        int xx = x + dx, yy = y + dy;
                        if (xx < 0 || yy < 0 || xx >= px || yy >= px || dx * dx + dy * dy > reach * reach + 1) continue;
                        near = Math.Max(near, shape[yy * px + xx]);
                    }
                double a = edge.A / 255.0 * near / 255.0 * (1 - shape[y * px + x] / 255.0);
                if (a <= 0) continue;
                bgra[at] = (byte)Math.Min(255, bgra[at] + edge.B * a);
                bgra[at + 1] = (byte)Math.Min(255, bgra[at + 1] + edge.G * a);
                bgra[at + 2] = (byte)Math.Min(255, bgra[at + 2] + edge.R * a);
                bgra[at + 3] = (byte)Math.Min(255, bgra[at + 3] + 255 * a);
            }
    }

    /// <summary>EVERY input of a drawn picture. Two with the same key are the same picture.</summary>
    public readonly record struct Key(PenType Pen, int OpacityBits, uint InkArgb, int Px, int Rv, uint EdgeArgb);

    /// <param name="full">True for the selected slot's mark, which stands at full strength.</param>
    public static Key KeyOf(PenPreset pen, Color ink, bool full, int px, Color edge = default)
    {
        static uint Argb(Color c) => ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        return new Key(pen.Pen, BitConverter.SingleToInt32Bits(full ? 1f : pen.Opacity), Argb(ink), px,
                       PenRenderVersion.LatestRv(pen.Pen), Argb(edge));
    }

    /// <summary>The baked bitmaps, one per <see cref="Key"/>, the oldest dropped past
    /// <see cref="Limit"/>. <c>Bakes</c> counts how many times the renderer actually ran.</summary>
    public sealed class Cache<T> where T : class
    {
        public const int Limit = 64;
        private readonly Dictionary<Key, T?> _map = new();
        private readonly Queue<Key> _order = new();
        public int Bakes { get; private set; }
        public int Count => _map.Count;

        /// <summary>The bitmap for <paramref name="key"/>, baking it (once) if there is none. A bake that
        /// returned null is remembered too, so a pen that cannot be drawn is not retried every repaint.</summary>
        public T? Get(Key key, Func<T?> bake)
        {
            if (_map.TryGetValue(key, out var hit)) return hit;
            Bakes++;
            var made = bake();
            _map[key] = made;
            _order.Enqueue(key);
            while (_map.Count > Limit && _order.Count > 0) _map.Remove(_order.Dequeue());
            return made;
        }

        public void Clear() { _map.Clear(); _order.Clear(); }
    }
}
