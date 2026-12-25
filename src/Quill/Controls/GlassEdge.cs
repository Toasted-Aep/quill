using System;

namespace Quill.Controls;

/// <summary>§81: the picture of the light on a floating window's glass edge. Plain arithmetic, so
/// tools/PanelProof can check the pixels.
///
/// <para>The slab is flat and rolls off at its rim over <see cref="Bevel"/>. The light stands still at
/// the upper left: a thin bright line where the rim faces it, a weaker one where the light leaves the
/// slab at the lower right, and a breath of shade along the rim that gives the glass its thickness.
/// Nothing here moves.</para></summary>
public static class GlassEdge
{
    /// <summary>The curve inside the window's own 1 DIP outline.</summary>
    public const double Radius = 15;
    /// <summary>How far in the rim rolls off, in DIP.</summary>
    public const double Bevel = 9;
    /// <summary>The corner that is not stretched, in DIP.</summary>
    public const double Slice = 18;

    public static int SlicePixels(double scale) => (int)Math.Ceiling(Slice * scale);

    /// <summary>How deep under the edge a point of a rounded box lies, measured from its middle; under
    /// zero is outside. <paramref name="nx"/> and <paramref name="ny"/> say which way the edge faces.</summary>
    private static double Depth(double x, double y, double halfW, double halfH, double r, out double nx, out double ny)
    {
        double qx = Math.Abs(x) - (halfW - r), qy = Math.Abs(y) - (halfH - r);
        double mx = Math.Max(qx, 0), my = Math.Max(qy, 0), len = Math.Sqrt(mx * mx + my * my);
        if (len > 1e-9) { nx = mx / len; ny = my / len; }
        else if (qx > qy) { nx = 1; ny = 0; }
        else { nx = 0; ny = 1; }
        nx *= Math.Sign(x);
        ny *= Math.Sign(y);
        return r - len - Math.Min(Math.Max(qx, qy), 0);
    }

    /// <summary>What the glass stands on: the light is softer on a dark window and on a mid-tone one
    /// (Blueprint, Brown Paper), where a white line shows more than on paper.</summary>
    public enum Ground { Dark, Mid, Light }

    public static Ground On(double paneLightness, bool dark) => dark ? Ground.Dark : paneLightness < 80 ? Ground.Mid : Ground.Light;

    /// <summary>Premultiplied BGRA, square.</summary>
    public static (byte[] Bgra, int Side) Bake(double scale, Ground on)
    {
        int side = SlicePixels(scale) * 2 + 4;
        double half = side / scale / 2;
        var px = new byte[side * side * 4];
        var (lineLit, lineBack, glow, shade) = on switch
        {
            Ground.Dark => (0.46, 0.16, 0.10, 0.22),
            Ground.Mid => (0.50, 0.18, 0.14, 0.10),
            _ => (0.95, 0.50, 0.30, 0.055),
        };
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                double depth = Depth((x + .5) / scale - half, (y + .5) / scale - half, half, half, Radius, out double nx, out double ny);
                double cover = Math.Clamp(depth * scale + .5, 0, 1);
                if (cover <= 0) continue;
                double facing = nx * -0.6 + ny * -0.8;                       // 1 towards the light
                double lit = Math.Max(facing, 0), back = Math.Max(-facing, 0);
                double u = Math.Clamp(1 - depth / Bevel, 0, 1);
                double line = Math.Clamp(1.5 - Math.Abs(depth - .5) * 2, 0, 1);   // about 1 DIP
                double white = Math.Clamp(line * (lineLit * lit + lineBack * back * back) + glow * lit * u * u * u, 0, 1) * cover;
                double black = Math.Clamp(shade * u * u * (.45 + .55 * back) * (1 - line), 0, 1) * cover;
                int o = (y * side + x) * 4;
                px[o] = px[o + 1] = px[o + 2] = (byte)Math.Round(255 * white);
                px[o + 3] = (byte)Math.Round(255 * (white + black * (1 - white)));
            }
        return (px, side);
    }

    /// <summary>Takes the shadow out of the inside of the plate that casts it, all but the pixel the
    /// plate's outline stands on.</summary>
    public static void Hollow(byte[] bgra, int side, int bleed, int cornerRadius)
    {
        double half = side / 2.0 - bleed;
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                double depth = Depth(x + .5 - side / 2.0, y + .5 - side / 2.0, half, half, cornerRadius, out _, out _);
                int o = (y * side + x) * 4 + 3;
                bgra[o] = (byte)Math.Round(bgra[o] * Math.Clamp(1.5 - depth, 0, 1));
            }
    }
}
