using System.Runtime.CompilerServices;

namespace Quill.Controls;

/// <summary>
/// Tileable procedural paper-tooth noise field in page (world) coordinates.
///
/// <para>A 128x128 periodic float table combining smooth bicubic-like coarse
/// paper hills with fine per-texel grit, evaluated in constant time by bitmask.
/// Stamped dry media (Pencil, Charcoal, Crayon) test each grain against the
/// tooth at its world position: light pressure catches only the paper's peaks
/// while heavy pressure lowers the threshold and fills the valleys.</para>
/// </summary>
public static class PaperTooth
{
    public const int Size = 128;
    public const float TexelWorldStep = 1.1f;
    private const int Mask = Size - 1;
    private const float InvStep = 1f / TexelWorldStep;

    private static readonly float[] Field = BuildField();

    public static ReadOnlySpan<float> RawField => Field;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float At(float worldX, float worldY)
    {
        int ix = ((int)MathF.Floor(worldX * InvStep)) & Mask;
        int iy = ((int)MathF.Floor(worldY * InvStep)) & Mask;
        return Field[(iy << 7) | ix];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothStep(float edge0, float edge1, float value)
    {
        float span = edge1 - edge0;
        if (span <= 1e-5f) return value >= edge0 ? 1f : 0f;
        float t = Math.Clamp((value - edge0) / span, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float[] BuildField()
    {
        const int coarseSize = 16;
        uint state = 0x13572468u;
        float Next()
        {
            state += 0x6D2B79F5u;
            uint z = state;
            z = (z ^ (z >> 15)) * (z | 1u);
            z ^= z + (z ^ (z >> 7)) * (z | 61u);
            return ((z ^ (z >> 14)) >> 8) * (1f / 16777216f);
        }

        var coarse = new float[coarseSize * coarseSize];
        for (int i = 0; i < coarse.Length; i++) coarse[i] = Next();

        var field = new float[Size * Size];
        for (int y = 0; y < Size; y++)
        {
            float fy = (float)y / Size * coarseSize;
            int y0 = (int)MathF.Floor(fy);
            float ty = fy - y0;
            ty = ty * ty * (3f - 2f * ty);
            int r0 = (y0 & (coarseSize - 1)) * coarseSize;
            int r1 = ((y0 + 1) & (coarseSize - 1)) * coarseSize;

            for (int x = 0; x < Size; x++)
            {
                float fx = (float)x / Size * coarseSize;
                int x0 = (int)MathF.Floor(fx);
                float tx = fx - x0;
                tx = tx * tx * (3f - 2f * tx);
                int c0 = x0 & (coarseSize - 1);
                int c1 = (x0 + 1) & (coarseSize - 1);

                float a = coarse[r0 + c0];
                float b = coarse[r0 + c1];
                float c = coarse[r1 + c0];
                float d = coarse[r1 + c1];
                float smooth = (a * (1f - tx) + b * tx) * (1f - ty) +
                               (c * (1f - tx) + d * tx) * ty;
                field[(y << 7) | x] = Math.Clamp(0.45f * smooth + 0.55f * Next(), 0f, 1f);
            }
        }
        return field;
    }
}
