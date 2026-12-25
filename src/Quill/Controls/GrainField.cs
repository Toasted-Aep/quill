using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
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
    /// <summary>Default field side in texels; a <see cref="GrainSpec"/> can ask for a bigger one (Res) so the
    /// field repeats less often (it repeats every Res * TexelWorld world px).</summary>
    public const int Size = 512;

    private sealed record MaskEntry(CanvasBitmap[] Bitmaps, long Bytes);

    private sealed class PressureToken
    {
        private readonly long _bytes;
        public PressureToken(long bytes)
        {
            _bytes = bytes;
            if (bytes > 0) GC.AddMemoryPressure(bytes);
        }
        ~PressureToken()
        {
            if (_bytes > 0) GC.RemoveMemoryPressure(_bytes);
        }
    }

    private static readonly object Sync = new();
    private static readonly Dictionary<string, float[]> Fields = new();
    private static readonly ConditionalWeakTable<CanvasDevice, Dictionary<string, MaskEntry>> Masks = new();
    private static readonly ConditionalWeakTable<CanvasDevice, Dictionary<string, CanvasImageBrush[]>> DefaultBrushes = new();
    private static readonly ConditionalWeakTable<object, PressureToken> PressureAnchors = new();
    private static readonly List<WeakReference<PressureToken>> RetiredTokens = new();

    internal static int LiveRetiredSetCount
    {
        get
        {
            lock (Sync)
            {
                for (int i = RetiredTokens.Count - 1; i >= 0; i--)
                {
                    if (!RetiredTokens[i].TryGetTarget(out _))
                        RetiredTokens.RemoveAt(i);
                }
                return RetiredTokens.Count;
            }
        }
    }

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

    /// <summary>80: makes what a pen's grain needs before the pen touches the page, away from the drawing thread. Made
    /// under the first stroke it held the pen up for about a quarter of a second.</summary>
    public static Task WarmUp(CanvasDevice device, GrainSpec g) => Task.Run(() =>
    {
        try { if (g.Mask) GetDefaultBrushes(device, g); else GetField(g); }
        catch { }   // a lost device: the stroke itself makes them, as before
    });

    /// <summary>Smooth sample at a world position (0..1, uniformly distributed).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float At(float[] field, float texelWorld, float worldX, float worldY)
    {
        int shift = System.Numerics.BitOperations.Log2((uint)field.Length) >> 1;
        int Mask = (1 << shift) - 1;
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
        float a = field[(y0 << shift) | x0];
        float b = field[(y0 << shift) | x1];
        float c = field[(y1 << shift) | x0];
        float d = field[(y1 << shift) | x1];
        return (a * (1f - tx) + b * tx) * (1f - ty) + (c * (1f - tx) + d * tx) * ty;
    }

    /// <summary>Three opacity-mask bitmaps (light, mid, heavy pressure) for this spec, per device.</summary>
    public static CanvasBitmap[] GetMasks(ICanvasResourceCreator rc, GrainSpec g)
    {
        var dev = rc.Device;
        string key = g.MaskKey;
        lock (Sync)
        {
            var perDevice = Masks.GetValue(dev, _ => new Dictionary<string, MaskEntry>());
            if (perDevice.TryGetValue(key, out var existing)) return existing.Bitmaps;
            var field = GetField(g);
            var made = new CanvasBitmap[3];
            for (int band = 0; band < 3; band++)
            {
                var px = new byte[field.Length * 4];
                float lo = g.Lo[band], hi = g.Hi[band];
                for (int i = 0; i < field.Length; i++)
                {
                    float m = g.Floor + (g.Gain - g.Floor) * PaperTooth.SmoothStep(lo, hi, field[i]);
                    byte v = (byte)Math.Clamp((int)MathF.Round(m * 255f), 0, 255);
                    int o = i * 4;
                    px[o] = v; px[o + 1] = v; px[o + 2] = v; px[o + 3] = v;
                }
                made[band] = CanvasBitmap.CreateFromBytes(dev, px, g.Res, g.Res,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f, CanvasAlphaMode.Premultiplied);
            }
            long bytes = 3L * g.Res * g.Res * 4L;
            perDevice[key] = new MaskEntry(made, bytes);
            return made;
        }
    }

    /// <summary>Cached wrap/linear opacity-mask brushes at world scale (<c>offset == 0</c>), per device.</summary>
    public static CanvasImageBrush[] GetDefaultBrushes(ICanvasResourceCreator rc, GrainSpec g)
    {
        var dev = rc.Device;
        string key = FormattableString.Invariant($"{g.MaskKey}|tw={g.TexelWorld:R}");
        lock (Sync)
        {
            var perDevice = DefaultBrushes.GetValue(dev, _ => new Dictionary<string, CanvasImageBrush[]>());
            if (perDevice.TryGetValue(key, out var existing)) return existing;
            var masks = GetMasks(rc, g);
            var xf = Matrix3x2.CreateScale(g.TexelWorld);
            var made = new CanvasImageBrush[3];
            for (int b = 0; b < 3; b++)
            {
                made[b] = new CanvasImageBrush(dev, masks[b])
                {
                    ExtendX = CanvasEdgeBehavior.Wrap,
                    ExtendY = CanvasEdgeBehavior.Wrap,
                    Interpolation = CanvasImageInterpolation.Linear,
                    Transform = xf
                };
            }
            perDevice[key] = made;
            return made;
        }
    }

    /// <summary>
    /// Detaches cached mask bitmaps and brushes for a lost or replaced device without
    /// disposing them under a live reader (e.g. a background thumbnail draw). Retired
    /// mask bytes are reported to the GC via memory pressure and, if a previous retired
    /// set is still alive, a non-locked collection reclaims unreferenced sets so VRAM
    /// stays bounded.
    /// </summary>
    public static void Invalidate(CanvasDevice? device)
    {
        if (device == null) return;
        bool nudgeGc = false;
        lock (Sync)
        {
            DefaultBrushes.TryGetValue(device, out var perBrushes);
            if (perBrushes != null)
                DefaultBrushes.Remove(device);

            Masks.TryGetValue(device, out var perDevice);
            if (perDevice != null)
                Masks.Remove(device);

            if (perBrushes == null && perDevice == null) return;

            long retiredBytes = 0;
            if (perDevice != null)
            {
                foreach (var entry in perDevice.Values)
                    retiredBytes += entry.Bytes;
            }

            if (retiredBytes > 0)
            {
                for (int i = RetiredTokens.Count - 1; i >= 0; i--)
                {
                    if (!RetiredTokens[i].TryGetTarget(out _))
                        RetiredTokens.RemoveAt(i);
                }
                if (RetiredTokens.Count >= 1)
                    nudgeGc = true;

                var token = new PressureToken(retiredBytes);
                if (perDevice != null)
                {
                    foreach (var entry in perDevice.Values)
                    {
                        PressureAnchors.AddOrUpdate(entry.Bitmaps, token);
                        foreach (var bmp in entry.Bitmaps)
                            if (bmp != null) PressureAnchors.AddOrUpdate(bmp, token);
                    }
                }
                if (perBrushes != null)
                {
                    foreach (var arr in perBrushes.Values)
                    {
                        PressureAnchors.AddOrUpdate(arr, token);
                        foreach (var br in arr)
                            if (br != null) PressureAnchors.AddOrUpdate(br, token);
                    }
                }
                RetiredTokens.Add(new WeakReference<PressureToken>(token));
            }
        }

        if (nudgeGc)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
    }

    // ---------------------------------------------------------------------------------------

    private static float[] Build(GrainSpec g)
    {
        uint seed = (uint)g.Seed * 0x9E3779B1u + 0x85EBCA6Bu;
        int Size = g.Res;
        int sc = Size / 512;   // lattice cells scale with the field so feature sizes in texels stay the same
        int cCoarse = 16 * sc, cMedium = 64 * sc, cFine = 256 * sc, cWarp = 32 * sc;
        var coarse = Lattice(cCoarse, seed ^ 0x1111u);
        var medium = Lattice(cMedium, seed ^ 0x2222u);
        var fine = Lattice(cFine, seed ^ 0x3333u);
        var warpX = Lattice(cWarp, seed ^ 0x4444u);
        var warpY = Lattice(cWarp, seed ^ 0x5555u);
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
                    sx += (SampleLattice(warpX, cWarp, Size, x, y) - 0.5f) * 2f * g.Warp;
                    sy += (SampleLattice(warpY, cWarp, Size, x, y) - 0.5f) * 2f * g.Warp;
                }
                float v = g.Coarse * SampleLattice(coarse, cCoarse, Size, sx, sy)
                        + g.Medium * SampleLattice(medium, cMedium, Size, sx, sy)
                        + g.Fine * SampleLattice(fine, cFine, Size, sx, sy)
                        + g.Speckle * white[y * Size + x];
                raw[y * Size + x] = v / wsum;
            }
        }

        // rank-normalise to a uniform 0..1 distribution so thresholds mean "fraction exposed"
        // (histogram rank: 65536 bins with the position inside the bin interpolated, so big fields stay fast)
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < raw.Length; i++) { lo = Math.Min(lo, raw[i]); hi = Math.Max(hi, raw[i]); }
        const int Bins = 65536;
        float inv = (Bins - 1) / Math.Max(1e-9f, hi - lo);
        var cum = new int[Bins + 1];
        for (int i = 0; i < raw.Length; i++) cum[(int)((raw[i] - lo) * inv) + 1]++;
        for (int b = 1; b <= Bins; b++) cum[b] += cum[b - 1];
        var field = new float[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            float pos = (raw[i] - lo) * inv;
            int bin = (int)pos;
            float inBin = pos - bin;
            float count = cum[bin + 1] - cum[bin];
            field[i] = Math.Clamp((cum[bin] + inBin * count) / raw.Length, 0f, 1f);
        }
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
    private static float SampleLattice(float[] lat, int cells, int Size, float x, float y)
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
