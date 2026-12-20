using System.Text.Json;
using Quill.Models;

namespace Quill.Tools.PenLookSheet;

/// <summary>One pen's test content for the pick sheet: the owner's own strokes (read from a
/// %TEMP% copy of the kit library) and a generated standard set, with the page colours the owner
/// drew on.</summary>
internal sealed class PenScene
{
    public PenType Pen;
    public string PenName = "";
    /// <summary>The owner's own strokes with this pen (any Rv), as drawn.</summary>
    public List<PenStroke> Owner = new();
    /// <summary>The owner's strokes grouped by the page they were drawn on (page name, page colour).</summary>
    public List<(string Page, string Bg, List<PenStroke> Strokes)> OwnerGroups = new();
    /// <summary>Distinct page colours the owner's strokes sit on, with how many strokes on each.</summary>
    public Dictionary<string, int> OwnerPages = new();
    /// <summary>Distinct stroke colours the owner used.</summary>
    public Dictionary<string, int> OwnerColors = new();
    /// <summary>Generated standard set (pressure ramp, scribble, shaded patch, a word).</summary>
    public List<PenStroke> Standard = new();
    /// <summary>True when the tile also shows the generated standard set.</summary>
    public bool UsesStandard;
    public string Note = "";
}

internal static class Scenes
{
    /// <summary>Strokes shorter than this many points (taps) do not count as "drawn" strokes.</summary>
    public const int MeaningfulPoints = 8;

    /// <summary>Owner strokes needed before the standard set is left out.</summary>
    public const int EnoughOwnerStrokes = 4;

    public static Dictionary<PenType, PenScene> Load(string libraryCopyPath)
    {
        var scenes = new Dictionary<PenType, PenScene>
        {
            [PenType.Pencil] = new PenScene { Pen = PenType.Pencil, PenName = "Pencil" },
            [PenType.Charcoal] = new PenScene { Pen = PenType.Charcoal, PenName = "Charcoal" },
            [PenType.Airbrush] = new PenScene { Pen = PenType.Airbrush, PenName = "Airbrush" },
        };

        using var doc = JsonDocument.Parse(File.ReadAllBytes(libraryCopyPath));
        var presetSize = new Dictionary<PenType, float>();
        if (doc.RootElement.TryGetProperty("Pens", out var pens))
        {
            foreach (var p in pens.EnumerateArray())
            {
                var pen = (PenType)p.GetProperty("Pen").GetInt32();
                if (scenes.ContainsKey(pen) && !presetSize.ContainsKey(pen))
                    presetSize[pen] = p.GetProperty("Size").GetSingle();
            }
        }

        foreach (var nb in doc.RootElement.GetProperty("Notebooks").EnumerateArray())
        foreach (var sec in nb.GetProperty("Sections").EnumerateArray())
        foreach (var pg in sec.GetProperty("Pages").EnumerateArray())
        {
            string bg = pg.TryGetProperty("Background", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString()! : "#FFFFFF";
            if (!pg.TryGetProperty("Strokes", out var strokes)) continue;
            foreach (var se in strokes.EnumerateArray())
            {
                var pen = (PenType)se.GetProperty("Pen").GetInt32();
                if (!scenes.TryGetValue(pen, out var scene)) continue;
                var s = new PenStroke
                {
                    Pen = pen,
                    Color = se.GetProperty("Color").GetString() ?? "#000000",
                    Size = se.GetProperty("Size").GetSingle(),
                    Sens = se.TryGetProperty("Sens", out var sn) ? sn.GetSingle() : 1f,
                    Rv = se.TryGetProperty("Rv", out var rv) ? rv.GetInt32() : 0,
                    Seed = se.TryGetProperty("Seed", out var sd) ? sd.GetInt32() : 0,
                    ArcStart = se.TryGetProperty("ArcStart", out var ar) ? ar.GetSingle() : 0f,
                };
                if (se.TryGetProperty("Opacity", out var op) && op.ValueKind == JsonValueKind.Number)
                    s.Opacity = op.GetSingle();
                if (se.TryGetProperty("PressureCurve", out var pc) && pc.ValueKind == JsonValueKind.Array)
                {
                    s.PressureCurve = new List<float>();
                    foreach (var v in pc.EnumerateArray()) s.PressureCurve.Add(v.GetSingle());
                }
                foreach (var pt in se.GetProperty("Points").EnumerateArray())
                    s.Points.Add(new StrokePoint(pt.GetProperty("X").GetSingle(), pt.GetProperty("Y").GetSingle(),
                        pt.TryGetProperty("Pressure", out var pr) ? pr.GetSingle() : 0.5f));
                scene.Owner.Add(s);
                string pageName = pg.TryGetProperty("Name", out var pn) ? pn.GetString() ?? "" : "";
                var grp = scene.OwnerGroups.FirstOrDefault(g => g.Page == pageName && g.Bg == bg);
                if (grp.Strokes == null) { grp = (pageName, bg, new List<PenStroke>()); scene.OwnerGroups.Add(grp); }
                grp.Strokes.Add(s);
                scene.OwnerPages[bg] = scene.OwnerPages.GetValueOrDefault(bg) + 1;
                scene.OwnerColors[s.Color] = scene.OwnerColors.GetValueOrDefault(s.Color) + 1;
            }
        }

        foreach (var scene in scenes.Values)
        {
            int meaningful = scene.Owner.Count(s => s.Points.Count >= MeaningfulPoints);
            // The standard set is always added: his strokes all use one pressure (mouse), so only the
            // generated ramp shows light-to-heavy pressure, and it gives all three pens one yardstick.
            scene.UsesStandard = true;
            // the standard set uses a smaller charcoal (5.5, the preset is 8) so the handwriting stays legible
            float size = scene.Pen == PenType.Charcoal ? 5.5f : presetSize.GetValueOrDefault(scene.Pen, scene.Pen switch
            {
                PenType.Pencil => 3.5f, PenType.Charcoal => 8f, _ => 14f
            });
            // airbrush: a smaller, full-opacity standard set (size 8) so the mist is visible and the word reads on a black page too
            if (scene.Pen == PenType.Airbrush) size = 8f;
            scene.Standard = StandardSet(scene.Pen, size, null, true);
            scene.Note = $"{scene.Owner.Count} owner strokes ({meaningful} with {MeaningfulPoints}+ points)" +
                         (meaningful < EnoughOwnerStrokes ? "; too few, standard set is the main test" : "; standard set added for pressure");
        }
        return scenes;
    }

    // ----------------------------------------------------------------------------------
    // Standard set: a pressure ramp, a scribble, a shaded patch and a word. Fixed seeds so every
    // variant draws exactly the same strokes. Scene box is 260 x 200 world px, origin top-left.
    // ----------------------------------------------------------------------------------
    public const float StdW = 260f, StdH = 200f;

    public static List<PenStroke> StandardSet(PenType pen, float size, float? opacity, bool slowLine = false)
    {
        var list = new List<PenStroke>();
        int seedBase = 0x2F1C0 + (int)pen * 977;
        PenStroke Make(List<StrokePoint> pts, int n) => new()
        {
            Pen = pen, Color = "#FFFFFF", Size = size, Sens = 1f, Opacity = opacity,
            Rv = 1, Seed = seedBase + n * 7919, Points = pts
        };

        // 1. pressure ramp, light to heavy, gentle wave.
        var ramp = new List<StrokePoint>();
        const int rn = 150;
        for (int i = 0; i <= rn; i++)
        {
            float t = i / (float)rn;
            ramp.Add(new StrokePoint(12f + 236f * t, 22f + 3.5f * MathF.Sin(t * 9f), 0.05f + 0.95f * t));
        }
        list.Add(Make(ramp, 1));

        // 2. scribble: a loose looping line, pressure wandering around the middle.
        var scrib = new List<StrokePoint>();
        const int sn = 260;
        for (int i = 0; i <= sn; i++)
        {
            float t = i / (float)sn;
            float x = 14f + 232f * t + 15f * MathF.Sin(t * MathF.Tau * 5.3f);
            float y = 62f + 18f * MathF.Sin(t * MathF.Tau * 3.1f + 0.4f) + 9f * MathF.Cos(t * MathF.Tau * 9.7f);
            float p = 0.5f + 0.3f * MathF.Sin(t * MathF.Tau * 2.2f) + 0.12f * MathF.Sin(t * 37f);
            scrib.Add(new StrokePoint(x, y, Math.Clamp(p, 0.1f, 1f)));
        }
        list.Add(Make(scrib, 2));

        // 3. shaded patch: tight back-and-forth hatching, pressure rising row by row.
        var patch = new List<StrokePoint>();
        const int rows = 16;
        for (int r = 0; r < rows; r++)
        {
            float y0 = 108f + r * 3.6f;
            float p = 0.18f + 0.78f * r / (rows - 1);
            bool fwd = (r & 1) == 0;
            for (int i = 0; i <= 26; i++)
            {
                float t = i / 26f;
                float x = 14f + 84f * (fwd ? t : 1f - t);
                float y = y0 + 6f * (fwd ? t : 1f - t) - 3f;
                patch.Add(new StrokePoint(x, y, p));
            }
        }
        list.Add(Make(patch, 3));

        // 3b. airbrush only: a stroke that slows to a crawl in the middle (point gaps shrink to almost nothing, then
        //     grow again), so the build-up where the pen lingers can be seen. Gap at the ends is about 9 px, at the middle about 0.
        if (pen == PenType.Airbrush && slowLine)
        {
            var slow = new List<StrokePoint>();
            const int sl = 60;
            for (int i = 0; i <= sl; i++)
            {
                float v = 2f * i / sl - 1f;
                float x = 130f + 116f * MathF.Sign(v) * MathF.Pow(MathF.Abs(v), 2.4f);
                slow.Add(new StrokePoint(x, 190f + 2f * MathF.Sin(v * 3f), 0.3f));
            }
            list.Add(Make(slow, 20));
        }

        // 4. a word in handwriting-like strokes ("hello"), each letter its own stroke or two.
        float em = 46f, x0 = 118f, yTop = 112f;
        float[] adv = { 0.62f, 0.62f, 0.34f, 0.34f, 0.62f };
        string word = "hello";
        float cx = x0;
        int n = 4;
        for (int li = 0; li < word.Length; li++)
        {
            foreach (var path in LetterPaths(word[li]))
            {
                var pts = SampleSpline(path, cx, yTop, em, 0.18f, li * 13 + n);
                list.Add(Make(pts, n++));
            }
            cx += adv[li] * em;
        }
        return list;
    }

    private static List<float[]> LetterPaths(char c)
    {
        switch (c)
        {
            case 'h':
                return new()
                {
                    new[] { 0.05f, -0.05f, 0.02f, 0.4f, 0f, 0.95f },
                    new[] { 0f, 0.62f, 0.12f, 0.45f, 0.3f, 0.4f, 0.45f, 0.52f, 0.47f, 0.95f },
                };
            case 'e':
                return new()
                {
                    new[] { 0.05f, 0.72f, 0.45f, 0.66f, 0.4f, 0.46f, 0.22f, 0.4f, 0.06f, 0.55f, 0.05f, 0.82f, 0.2f, 0.98f, 0.45f, 0.92f },
                };
            case 'l':
                return new()
                {
                    new[] { 0.2f, -0.05f, 0.16f, 0.4f, 0.12f, 0.8f, 0.2f, 0.97f },
                };
            default: // 'o'
                return new()
                {
                    new[] { 0.28f, 0.4f, 0.08f, 0.55f, 0.06f, 0.82f, 0.26f, 0.98f, 0.46f, 0.84f, 0.45f, 0.55f, 0.27f, 0.4f },
                };
        }
    }

    /// <summary>Catmull-Rom through <paramref name="ctrl"/> (x,y pairs in em units), sampled about every
    /// 1.2 px, with a gentle slant, a little hand jitter and a pen-down/pen-up pressure curve.</summary>
    private static List<StrokePoint> SampleSpline(float[] ctrl, float ox, float oy, float em, float slant, int jitterSeed)
    {
        int m = ctrl.Length / 2;
        var cp = new Vector2f[m];
        uint st = (uint)(jitterSeed * 2654435761u + 12345u);
        float Rnd() { st = st * 1664525u + 1013904223u; return ((st >> 8) & 0xFFFF) / 65535f - 0.5f; }
        for (int i = 0; i < m; i++)
        {
            float x = ctrl[i * 2], y = ctrl[i * 2 + 1];
            x += slant * (1f - y) + Rnd() * 0.025f;
            y += Rnd() * 0.025f;
            cp[i] = new Vector2f(ox + x * em, oy + y * em);
        }
        var outPts = new List<Vector2f>();
        for (int i = 0; i < m - 1; i++)
        {
            var p0 = cp[Math.Max(0, i - 1)];
            var p1 = cp[i];
            var p2 = cp[i + 1];
            var p3 = cp[Math.Min(m - 1, i + 2)];
            float segLen = MathF.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y));
            int steps = Math.Max(2, (int)(segLen / 1.2f));
            for (int k = 0; k < steps; k++)
            {
                float t = k / (float)steps;
                outPts.Add(CatmullRom(p0, p1, p2, p3, t));
            }
        }
        outPts.Add(cp[m - 1]);
        var res = new List<StrokePoint>(outPts.Count);
        for (int i = 0; i < outPts.Count; i++)
        {
            float t = i / (float)Math.Max(1, outPts.Count - 1);
            float p = 0.22f + 0.62f * MathF.Pow(MathF.Sin(MathF.PI * t), 0.6f);
            res.Add(new StrokePoint(outPts[i].X, outPts[i].Y, p));
        }
        return res;
    }

    private readonly record struct Vector2f(float X, float Y);

    private static Vector2f CatmullRom(Vector2f p0, Vector2f p1, Vector2f p2, Vector2f p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        float x = 0.5f * ((2f * p1.X) + (-p0.X + p2.X) * t + (2f * p0.X - 5f * p1.X + 4f * p2.X - p3.X) * t2 + (-p0.X + 3f * p1.X - 3f * p2.X + p3.X) * t3);
        float y = 0.5f * ((2f * p1.Y) + (-p0.Y + p2.Y) * t + (2f * p0.Y - 5f * p1.Y + 4f * p2.Y - p3.Y) * t2 + (-p0.Y + 3f * p1.Y - 3f * p2.Y + p3.Y) * t3);
        return new Vector2f(x, y);
    }
}
