using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Windows.Graphics.DirectX;

namespace Quill.Controls;

/// <summary>
/// Original procedural, tileable, multi-octave grain in page (world) coordinates, sampled
/// smoothly (bilinear), used by <see cref="GrainSpec"/> looks. Unlike <see cref="PaperTooth"/>
/// (128 hard texels, so it steps at high zoom and repeats every 141 px) this field is 512 x 512,
/// rank-normalised so thresholds are fractions of coverage, domain-warped so it has no lattice
/// feel, and smooth between texels.
/// </summary>
public static class GrainField
{
    public const int Size = 512;
    private const int Mask = Size - 1;

    private static readonly object Sync = new();
    private static readonly Dictionary<string, float[]> Fields = new();
    private static readonly ConditionalWeakTable<CanvasDevice, Dictionary<string, CanvasBitmap[]>> Masks = new();

    public static float[] GetField(GrainSpec g)
    {
        string key = g.FieldKey;
        lock (Sync)
        {
            if (Fields.TryGetValue(key, out var f)) return f;
            f = Build(g);
            Fields[key] = f;
            return f;
        }
    }

    /// <summary>Smooth sample at a world position (0..1, uniformly distributed).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float At(float[] field, float texelWorld, float worldX, float worldY)
    {
        float u = worldX / texelWorld - 0.5f;
        float v = worldY / texelWorld - 0.5f;
        float fu = MathF.Floor(u);
        float fv = MathF.Floor(v);
        float tx = u - fu;
        float ty = v - fv;
        int x0 = (int)fu & Mask;
        int y0 = (int)fv & Mask;
        int x1 = (x0 + 1) & Mask;
        int y1 = (y0 + 1) & Mask;
        float a = field[(y0 << 9) | x0];
        float b = field[(y0 << 9) | x1];
        float c = field[(y1 << 9) | x0];
        float d = field[(y1 << 9) | x1];
        return (a * (1f - tx) + b * tx) * (1f - ty) + (c * (1f - tx) + d * tx) * ty;
    }

    /// <summary>Three opacity-mask bitmaps (light, mid, heavy pressure) for this spec, per device.</summary>
    public static CanvasBitmap[] GetMasks(ICanvasResourceCreator rc, GrainSpec g)
    {
        var dev = rc.Device;
        string key = g.MaskKey;
        lock (Sync)
        {
            var perDevice = Masks.GetValue(dev, _ => new Dictionary<string, CanvasBitmap[]>());
            if (perDevice.TryGetValue(key, out var existing)) return existing;
            var field = GetField(g);
            var made = new CanvasBitmap[3];
            for (int band = 0; band < 3; band++)
            {
                var px = new byte[Size * Size * 4];
                float lo = g.Lo[band], hi = g.Hi[band];
                for (int i = 0; i < field.Length; i++)
                {
                    float m = g.Floor + (g.Gain - g.Floor) * PaperTooth.SmoothStep(lo, hi, field[i]);
                    byte v = (byte)Math.Clamp((int)MathF.Round(m * 255f), 0, 255);
                    int o = i * 4;
                    px[o] = v; px[o + 1] = v; px[o + 2] = v; px[o + 3] = v;
                }
                made[band] = CanvasBitmap.CreateFromBytes(dev, px, Size, Size,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f, CanvasAlphaMode.Premultiplied);
            }
            perDevice[key] = made;
            return made;
        }
    }

    // ---------------------------------------------------------------------------------------

    private static float[] Build(GrainSpec g)
    {
        uint seed = (uint)g.Seed * 0x9E3779B1u + 0x85EBCA6Bu;
        var coarse = Lattice(16, seed ^ 0x1111u);
        var medium = Lattice(64, seed ^ 0x2222u);
        var fine = Lattice(256, seed ^ 0x3333u);
        var warpX = Lattice(32, seed ^ 0x4444u);
        var warpY = Lattice(32, seed ^ 0x5555u);
        var white = new float[Size * Size];
        var rng = new Rng(seed ^ 0x6666u);
        for (int i = 0; i < white.Length; i++) white[i] = rng.Next();

        var raw = new float[Size * Size];
        float wsum = Math.Max(1e-4f, g.Coarse + g.Medium + g.Fine + g.Speckle);
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float sx = x, sy = y;
                if (g.Warp > 0f)
                {
                    sx += (SampleLattice(warpX, 32, x, y) - 0.5f) * 2f * g.Warp;
                    sy += (SampleLattice(warpY, 32, x, y) - 0.5f) * 2f * g.Warp;
                }
                float v = g.Coarse * SampleLattice(coarse, 16, sx, sy)
                        + g.Medium * SampleLattice(medium, 64, sx, sy)
                        + g.Fine * SampleLattice(fine, 256, sx, sy)
                        + g.Speckle * white[y * Size + x];
                raw[y * Size + x] = v / wsum;
            }
        }

        // rank-normalise to a uniform 0..1 distribution so thresholds mean "fraction exposed"
        var idx = new int[raw.Length];
        for (int i = 0; i < idx.Length; i++) idx[i] = i;
        Array.Sort(idx, (a, b) => raw[a].CompareTo(raw[b]));
        var field = new float[raw.Length];
        for (int r = 0; r < idx.Length; r++) field[idx[r]] = (r + 0.5f) / idx.Length;
        return field;
    }

    private static float[] Lattice(int cells, uint seed)
    {
        var l = new float[cells * cells];
        var rng = new Rng(seed);
        for (int i = 0; i < l.Length; i++) l[i] = rng.Next();
        return l;
    }

    /// <summary>Periodic smooth value noise: texel (x, y) of the 512 grid mapped onto cells x cells.</summary>
    private static float SampleLattice(float[] lat, int cells, float x, float y)
    {
        float fx = x * cells / Size;
        float fy = y * cells / Size;
        float flx = MathF.Floor(fx), fly = MathF.Floor(fy);
        float tx = fx - flx, ty = fy - fly;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);
        int m = cells - 1;
        int x0 = (int)flx & m, y0 = (int)fly & m;
        int x1 = (x0 + 1) & m, y1 = (y0 + 1) & m;
        float a = lat[y0 * cells + x0], b = lat[y0 * cells + x1];
        float c = lat[y1 * cells + x0], d = lat[y1 * cells + x1];
        return (a * (1f - tx) + b * tx) * (1f - ty) + (c * (1f - tx) + d * tx) * ty;
    }

    private struct Rng
    {
        private uint _s;
        public Rng(uint seed) { _s = seed == 0 ? 0x9E3779B9u : seed; }
        public float Next()
        {
            _s += 0x6D2B79F5u;
            uint z = _s;
            z = (z ^ (z >> 15)) * (z | 1u);
            z ^= z + (z ^ (z >> 7)) * (z | 61u);
            return ((z ^ (z >> 14)) >> 8) * (1f / 16777216f);
        }
    }
}
