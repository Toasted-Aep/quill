using System;
using System.Collections.Generic;
using Quill.Models;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// DIAL REVAMP, STAGE 1 FIX ROUND (CONCEPTS-REF 60.19; owner answer 2026-11-02, "Real
/// mark, drawn by the pen"; his template 2026-11-03, concepts-charcoal-dial.png): THE
/// PEN PREVIEWS - the pure half, with no WinUI and no Win2D in it, so that
/// <c>tools/DialProof</c> can link this file and measure the very strokes and the very
/// cache <see cref="ToolWheel"/> uses.
///
/// <para><b>What a slot shows.</b> Each pen's slot shows a short mark RENDERED BY THAT
/// PEN'S OWN BRUSH ENGINE (<c>InkSurface.RenderStrokeTo</c>, the call the Brushes window
/// makes for its previews): its <see cref="PenType"/>, size, opacity, pressure response
/// and colour go into a synthetic <see cref="PenStroke"/> and the engine draws it, so the
/// previews follow the pen overhaul (TODO Wave 13) by themselves and nothing here is a
/// drawing of a pen. A TEXTURED pen (<see cref="IsDab"/>) shows one DAB - a short loop the
/// brush's own grain fills into a blob - and every other pen a short SCRIBBLE, the shapes of
/// the owner's template. This file only decides the stroke; it never draws.</para>
///
/// <para><b>Size.</b> The mark is size-proportional: its width follows the width the engine
/// would really lay down for that pen (asked of the engine through the
/// <c>maxWidth</c> delegate - <c>InkSurface.MaxStrokeWidth</c>, which is the engine's own
/// SegmentWidth), through <see cref="Soft"/>: the same as the engine's width while that is small,
/// leaning smoothly toward a cap (the largest pen still fits the 23 DIP mark box with a margin) and
/// never above it, so two sizes are always two different sizes (a hard cap would draw every pen
/// from 5 up as the same blob) - and never under <see cref="MinWidth"/> (the smallest pen is still
/// seen). The stroke is scaled as a whole, never clipped.</para>
///
/// <para><b>Colour.</b> An unselected pen is drawn in its exact colour (white ink on a white
/// page is invisible, on purpose; no outline). The SELECTED pen's slice is that colour, so
/// its mark is the same stroke recoloured to black or white (<c>DialRing.PreviewInk</c>) at
/// full opacity: the engines only ever change the alpha of a stroke's colour, so the rendered
/// shape and texture stay the pen's own.</para>
///
/// <para><b>Cache.</b> <see cref="Cache{T}"/> keeps one baked bitmap per <see cref="Key"/>
/// (every input of the drawing, including the pixel size, so a different DPI or dial size is a
/// different key). An edit to the pen changes the key, so a stale bitmap can never be returned;
/// a repaint that changes nothing is a dictionary lookup and draws nothing.</para>
/// </summary>
public static class DialPenPreview
{
    /// <summary>The mark box, in DIP. Pinned equal to <c>ToolWheel.MarkBox</c> by DialProof.</summary>
    public const double Box = 23;

    /// <summary>The thinnest a mark is ever drawn, in DIP: a 1 px pen is still a visible line.</summary>
    public const double MinWidth = 1.2;

    /// <summary>The widest a DAB is drawn, in DIP. A dab is a loop whose blob is about 1.36 times
    /// the drawn width, so a capped dab is 20.4 DIP across in the 23 DIP box.</summary>
    public const double DabCap = 15.0;

    /// <summary>The widest a SCRIBBLE is drawn, in DIP. The scribble's own extent shrinks as it
    /// widens (see <see cref="Build"/>), so the widest one still lies inside the box.</summary>
    public const double ScribbleCap = 12.0;

    /// <summary>Pens that show a dab: the textured ones. The owner's 2026-11-05 ruling names the
    /// textured pens (Charcoal, Pencil, Crayon, Chalk, Watercolor, Airbrush, Brush) against the line
    /// pens (Monoline, Highlighter, Standard stay crisp lines); of today's fifteen types the textured
    /// ones are Pencil, Crayon, Watercolor and Brush, and Oil, whose real mark is a paint blob. The
    /// rest show a scribble.</summary>
    public static bool IsDab(PenType t) =>
        t is PenType.Pencil or PenType.Crayon or PenType.Watercolor or PenType.Brush or PenType.Oil
          or PenType.Charcoal or PenType.Airbrush
          or PenType.Pencil1 or PenType.Pencil2 or PenType.GraphiteStick or PenType.Chalk or PenType.OilPastel
          or PenType.DryBrush or PenType.Spatter or PenType.Hatch or PenType.Halftone;

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>The width a mark is drawn at for an engine width of <paramref name="w"/>: <c>w</c> itself while it
    /// is small, bending smoothly to <paramref name="cap"/> (<c>cap (1 - e^(-w / cap))</c>, strictly increasing,
    /// never above the cap) and held at <see cref="MinWidth"/> at the bottom.</summary>
    public static double Soft(double w, double cap) => Math.Max(MinWidth, cap * (1 - Math.Exp(-Math.Max(0, w) / cap)));

    /// <summary>The synthetic stroke for <paramref name="pen"/> drawn in <paramref name="ink"/>:
    /// the pen's PenType, size, sensitivity, pressure response and (unless <paramref name="full"/>)
    /// opacity, laid out as a dab or a scribble in the <see cref="Box"/> and sized from the width
    /// <paramref name="maxWidth"/> says the engine will lay down.</summary>
    /// <param name="full">True for the selected slot's recoloured mark: drawn at full opacity so the
    /// black-or-white ink holds its 4.5:1 against the pen-coloured slice.</param>
    public static PenStroke Build(PenPreset pen, Color ink, bool full, Func<PenStroke, float> maxWidth)
    {
        bool dab = IsDab(pen.Pen);
        double cap = dab ? DabCap : ScribbleCap;
        float size = Math.Max(0.1f, pen.Size);

        PenStroke Lay(float sz, double width)
        {
            int rv = PenRenderVersion.LatestRv(pen.Pen);
            var s = new PenStroke
            {
                Pen = pen.Pen,
                Color = Hex(ink),
                Size = sz,
                Sens = pen.Sens,
                Opacity = full || pen.Opacity >= 0.999f ? (float?)null : pen.Opacity,
                PressureCurve = pen.PressureResponse?.ToLegacyPoints()
                                ?? (pen.PressureCurve != null ? new List<float>(pen.PressureCurve) : null),
                Rv = rv,
                Seed = rv > 0 ? PenRenderVersion.PreviewSeed : 0,
            };
            double c = Box / 2;
            if (dab)
            {
                // A short closed loop: the pen's own width fills it into one blob. The radius is a fraction
                // of the width, so no hole opens in the middle at any size.
                double rho = Math.Max(0.4, 0.18 * width);
                const int N = 16;
                for (int i = 0; i <= N; i++)
                {
                    double th = i / (double)N * Math.PI * 2;
                    s.Points.Add(new StrokePoint((float)(c + rho * Math.Cos(th)), (float)(c + rho * Math.Sin(th)), 0.75f));
                }
            }
            else
            {
                // A short scribble, lower left to upper right with one and a half waves, pressure swelling in the
                // middle: enough for a chisel nib to show its angle and a tapering one both its ends. It shortens
                // and flattens as the pen widens, so the widest one still fits.
                double a = Math.Clamp(8.0 - width * 0.35, 3.0, 8.0);
                double b = Math.Clamp(2.6 - width * 0.10, 0.8, 2.6);
                const int N = 40;
                for (int i = 0; i <= N; i++)
                {
                    double t = i / (double)N;
                    double along = (t * 2 - 1) * a;
                    double wave = b * Math.Sin(t * Math.PI * 3);
                    double x = c + along + wave * 0.7071, y = c - along + wave * 0.7071;
                    float p = 0.2f + 0.8f * (float)Math.Sin(t * Math.PI);
                    s.Points.Add(new StrokePoint((float)x, (float)y, p));
                }
            }
            return s;
        }

        // Pass 1: ask the engine how wide this pen draws at its own size on a probe laid out at a middling width.
        var probe = Lay(size, Math.Min(cap, 4.0));
        double w0 = Math.Max(0.01, maxWidth(probe));
        double target = Soft(w0, cap);
        size *= (float)(target / w0);

        // Pass 2: lay the real stroke out at the width just decided and measure THAT (a nib pen takes its width
        // from direction, and the layout moved); one correction settles it on the target.
        var stroke = Lay(size, target);
        double w1 = Math.Max(0.01, maxWidth(stroke));
        if (Math.Abs(w1 - target) > 0.03 * target)
        {
            size *= (float)(target / w1);
            stroke = Lay(size, target);
        }
        return stroke;
    }

    /// <summary>EVERY input of a drawn preview. Two previews with the same key are the same picture;
    /// anything the pen's edit can change is in it.</summary>
    public readonly record struct Key(PenType Pen, int SizeBits, int OpacityBits, int SensBits, int CurveHash,
                                      uint InkArgb, int Px, bool Full, int Rv = 0, uint EdgeArgb = 0);

    public static Key KeyOf(PenPreset pen, Color ink, bool full, int px, Color edge = default)
    {
        int curve = 17;
        if (pen.PressureResponse != null)
            foreach (var f in pen.PressureResponse.ToLegacyPoints()) curve = curve * 31 + BitConverter.SingleToInt32Bits(f);
        else if (pen.PressureCurve != null)
            foreach (var f in pen.PressureCurve) curve = curve * 31 + BitConverter.SingleToInt32Bits(f);
        static uint Argb(Color c) => ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        uint argb = Argb(ink);
        return new Key(pen.Pen, BitConverter.SingleToInt32Bits(pen.Size), BitConverter.SingleToInt32Bits(full ? 1f : pen.Opacity),
                       BitConverter.SingleToInt32Bits(pen.Sens), curve, argb, px, full, PenRenderVersion.LatestRv(pen.Pen), Argb(edge));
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
