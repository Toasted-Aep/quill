using System.Numerics;
using System.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Quill.Controls;
using Quill.Models;
using Windows.UI;

namespace Quill.Tools.PenLookSheet;

/// <summary>A null look is the pen as Quill draws it today (Ballpoint only).</summary>
internal sealed record Variant3(string Letter, string Summary, PenLook? Look);

/// <summary>
/// Third pick sheet: the pens after Concepts, Krita and Adobe Fresco (CONCEPTS-REF 75). One picture per pen,
/// every version on a dark and on a white page, drawn by Quill's own engine from the same strokes. The hand's
/// movement is simulated with time (slow in tight turns, fast on the straights), because two of the pens follow
/// speed, and its pressure is heavier on the way down, as a writing hand's is.
/// </summary>
internal static class Sheet3Builder
{
    const int HalfW = 400, RowH = 190, HeadH = 34, Gap = 6;
    const float Px = 2f;

    public static int Run(CanvasDevice device, string[] args)
    {
        string? only = null;
        string outDir = @"C:\Users\irony\Downloads\Quill Gem - Fable\ag-reports\pen-variants-3";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
        }
        Directory.CreateDirectory(outDir);
        foreach (var pen in Variants3.Pens)
        {
            if (only != null && !only.Split(',').Contains(pen.ToString(), StringComparer.OrdinalIgnoreCase)) continue;
            // Built once: a copy of a grain that has been drawn with keeps that grain's cached name, and so its picture.
            var variants = Variants3.For(pen);
            RenderPen(device, pen, variants, Path.Combine(outDir, pen + ".png"));
            RenderPhone(device, pen, variants, Path.Combine(outDir, "phone", $"{Array.IndexOf(Variants3.Pens, pen) + 1:00} {Variants3.NameOf(pen)}.png"));
            Console.WriteLine("sheet3 " + pen);
        }
        if (args.Contains("--sketch")) RenderSketch(device, Path.Combine(outDir, "phone", "15 Brushes window, sketch.png"));
        return 0;
    }

    static readonly Color Back = Color.FromArgb(255, 34, 34, 38), Gold = Color.FromArgb(255, 240, 190, 80),
        Soft = Color.FromArgb(255, 205, 205, 212), Dim = Color.FromArgb(255, 150, 150, 160), DarkPage = Color.FromArgb(255, 18, 18, 20);

    static void DrawScene(CanvasDrawingSession pd, CanvasDevice device, PenType pen, bool dark, PenLook? look)
    {
        pd.Clear(dark ? DarkPage : Colors.White);
        pd.Transform = Matrix3x2.CreateScale(Px);
        foreach (var (stroke, l) in Scene(pen, dark, look))
        {
            var ink = Hex(stroke.Color);
            if (l == null) LegacyStrokeRenderer.Draw(pd, device, stroke, Vector2.Zero, stroke.Points.Count, ink, 1f);
            else StampRenderer.DrawDirect(pd, device, stroke, Vector2.Zero, stroke.Points.Count, ink, 1f, PenQualityLevel.Normal, l);
        }
        if (!StrokeDynamics.FollowsSpeed(pen)) return;
        using var tiny = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 11 };
        var gray = Color.FromArgb(255, 140, 140, 150);
        pd.DrawText("normal", 196, 10, gray, tiny);
        pd.DrawText("slow", 196, 48, gray, tiny);
        pd.DrawText("fast", 196, 80, gray, tiny);
    }

    /// <summary>One column, so that a phone shows it at a size that can be read: the dark page above the white one.</summary>
    static void RenderPhone(CanvasDevice device, PenType pen, List<Variant3> variants, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        const int titleH = 48, head = 50, gap = 14;
        int rowH = head + RowH * 2 + gap, h = titleH + variants.Count * rowH;
        using var rt = new CanvasRenderTarget(device, HalfW * Px, h * Px, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Back);
            using var title = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            using var big = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
            using var small = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 14.5f };
            using var pick = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            ds.Transform = Matrix3x2.CreateScale(Px);
            ds.DrawText(Variants3.NameOf(pen), 12, 5, Gold, title);
            for (int v = 0; v < variants.Count; v++)
            {
                float y = titleH + v * rowH;
                ds.Transform = Matrix3x2.CreateScale(Px);
                bool mine = variants[v].Letter == Variants3.PickOf(pen);
                float tx = variants[v].Letter.Length > 1 ? 82 : 44;
                ds.DrawText(variants[v].Letter, 12, y + 1, mine ? Gold : Colors.White, big);
                ds.DrawText(variants[v].Summary, new Windows.Foundation.Rect(tx, y + (mine ? 4 : 14), HalfW - tx - 4, 24), Soft, small);
                if (mine) ds.DrawText("My pick", tx, y + 25, Gold, pick);
                for (int c = 0; c < 2; c++)
                {
                    using var panel = new CanvasRenderTarget(device, HalfW * Px, RowH * Px, 96f);
                    using (var pd = panel.CreateDrawingSession()) DrawScene(pd, device, pen, c == 0, variants[v].Look);
                    ds.Transform = Matrix3x2.Identity;
                    ds.DrawImage(panel, 0, (y + head + c * RowH) * Px);
                }
            }
        }
        rt.SaveAsync(file, CanvasBitmapFileFormat.Png).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>A sketch, not the app: the Brushes window with its pens in groups. The marks are the real pens.</summary>
    static void RenderSketch(CanvasDevice device, string file)
    {
        var groups = new (string Name, PenType[] Pens)[]
        {
            ("Writing", new[] { PenType.Standard, PenType.Ballpoint, PenType.Rollerball, PenType.Gel, PenType.Monoline, PenType.Fountain,
                PenType.Calligraphy, PenType.FeltTip, PenType.SpeedPen, PenType.FlowPen, PenType.DipPen }),
            ("Markers", new[] { PenType.Highlighter, PenType.Marker, PenType.Marker1, PenType.Marker2, PenType.Marker3 }),
            ("Lines and patterns", new[] { PenType.Dotted, PenType.Dashed, PenType.Hatch, PenType.Halftone }),
            ("Pencils and chalk", new[] { PenType.Pencil, PenType.FinePencil, PenType.GraphiteStick, PenType.Charcoal, PenType.Crayon, PenType.Chalk, PenType.OilPastel }),
            ("Paint", new[] { PenType.Brush, PenType.DryBrush, PenType.Watercolor, PenType.Airbrush, PenType.Spatter }),
        };
        const int cols = 4, cw = 94, ch = 74, top = 210, gh = 34;
        int h = top + 10 + groups.Sum(g => gh + ch * ((g.Pens.Length + cols - 1) / cols) + 8);
        using var rt = new CanvasRenderTarget(device, HalfW * Px, h * Px, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Back);
            ds.Transform = Matrix3x2.CreateScale(Px);
            using var title = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 19, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            using var name = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 12, HorizontalAlignment = CanvasHorizontalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
            using var note = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 13 };
            var all = groups.SelectMany(g => g.Pens).ToArray();
            ds.DrawText("Today: one long strip you scroll", 12, 8, Gold, title);
            for (int i = 0; i < 5; i++) Cell(all[i], 12 + i * cw, 42);
            ds.DrawText("It has 19 pens now, and would have 32.", 12, 122, Dim, note);
            ds.DrawText("Sketch: the same pens in groups", 12, 160, Gold, title);
            float y = top - 10;
            foreach (var g in groups)
            {
                ds.DrawText(g.Name, 12, y + 4, Soft, title);
                for (int i = 0; i < g.Pens.Length; i++) Cell(g.Pens[i], 12 + i % cols * cw, y + gh + i / cols * ch);
                y += gh + ch * ((g.Pens.Length + cols - 1) / cols) + 8;
            }

            void Cell(PenType pen, float x, float cy)
            {
                bool added = (int)pen >= (int)PenType.SpeedPen;
                ds.FillRoundedRectangle(x + 2, cy, cw - 8, 48, 7, 7, DarkPage);
                if (added) ds.DrawRoundedRectangle(x + 2, cy, cw - 8, 48, 7, 7, Color.FromArgb(120, 240, 190, 80), 1f);
                var pts = new List<Vector2>();
                float inset = pen is PenType.GraphiteStick or PenType.Chalk or PenType.Hatch or PenType.Halftone or PenType.Spatter or PenType.Watercolor or PenType.Airbrush ? 19 : 14;
                for (int i = 0; i <= 60; i++) { float t = i / 60f; pts.Add(new Vector2(x + inset + t * (cw - 4 - inset * 2), cy + 24 - 8 * MathF.Sin(t * MathF.Tau))); }
                float size = pen switch
                {
                    PenType.Hatch or PenType.Halftone => 6f, PenType.GraphiteStick => 5.5f, PenType.DryBrush => 6f, PenType.Chalk or PenType.OilPastel => 4.6f,
                    PenType.Spatter or PenType.Airbrush or PenType.Watercolor => 5f, PenType.Dotted => 3f, PenType.Dashed => 2.2f, PenType.Highlighter => 3f, _ => 3.4f
                };
                var s = Hand(pen, "#F2F2F4", size, pts, (t, _) => 0.2f + 0.7f * MathF.Sin(t * MathF.PI), 1f, 77);
                if (PenRenderVersion.HasPenLook(pen)) StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, Hex(s.Color), 1f, PenQualityLevel.Normal, null);
                else LegacyStrokeRenderer.Draw(ds, device, s, Vector2.Zero, s.Points.Count, Hex(s.Color), 1f);
                ds.DrawText(Variants3.NameOf(pen), x + 2 + (cw - 8) / 2f, cy + 50, added ? Gold : Soft, name);
            }
        }
        rt.SaveAsync(file, CanvasBitmapFileFormat.Png).AsTask().GetAwaiter().GetResult();
    }

    static void RenderPen(CanvasDevice device, PenType pen, List<Variant3> variants, string file)
    {
        int w = HalfW * 2 + Gap, h = variants.Count * (HeadH + RowH);
        using var rt = new CanvasRenderTarget(device, w * Px, h * Px, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 34, 34, 38));
            using var big = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
            using var small = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 14 };
            for (int v = 0; v < variants.Count; v++)
            {
                int y = v * (HeadH + RowH);
                ds.Transform = Matrix3x2.CreateScale(Px);
                ds.DrawText(variants[v].Letter, 10, y + 1, Colors.White, big);
                bool mine = variants[v].Letter == Variants3.PickOf(pen);
                ds.DrawText(variants[v].Summary + (mine ? "   (my pick)" : ""), variants[v].Letter.Length > 1 ? 62 : 36, y + 8, mine ? Gold : Soft, small);
                for (int c = 0; c < 2; c++)
                {
                    bool dark = c == 0;
                    using var panel = new CanvasRenderTarget(device, HalfW * Px, RowH * Px, 96f);
                    using (var pd = panel.CreateDrawingSession()) DrawScene(pd, device, pen, dark, variants[v].Look);
                    ds.Transform = Matrix3x2.Identity;
                    ds.DrawImage(panel, c * (HalfW + Gap) * Px, (y + HeadH) * Px);

                }
            }
        }
        rt.SaveAsync(file, CanvasBitmapFileFormat.Png).AsTask().GetAwaiter().GetResult();
    }

    // ------------------------------------------------------------------ scenes

    /// <summary>Pen size the scene uses, and the ink on a dark and on a white page.</summary>
    public static (float Size, string Dark, string White) Setup(PenType pen) => pen switch
    {
        PenType.SpeedPen => (3.2f, "#F2F2F4", "#1A2E5A"),
        PenType.FlowPen => (3.0f, "#F2F2F4", "#1A2E5A"),
        PenType.DipPen => (4.0f, "#F2F2F4", "#16161A"),
        PenType.Dotted => (2.6f, "#7FC8FF", "#1E6BB8"),
        PenType.Dashed => (2.0f, "#7FC8FF", "#1E6BB8"),
        PenType.FinePencil => (2.0f, "#D8D8DC", "#2C2C30"),
        PenType.GraphiteStick => (9f, "#D8D8DC", "#2C2C30"),
        PenType.Chalk => (6f, "#F4F1E6", "#3A6EA5"),
        PenType.OilPastel => (6f, "#FF9D5C", "#D1495B"),
        PenType.DryBrush => (9f, "#F2F2F4", "#16161A"),
        PenType.Spatter => (7f, "#7FC8FF", "#1E4E8C"),
        PenType.Hatch => (9f, "#FFC857", "#C0392B"),
        PenType.Halftone => (9f, "#7FE0B0", "#1E6BB8"),
        PenType.BallpointSkip => (2.2f, "#9DB8FF", "#1C3FAA"),
        _ => (4f, "#FFFFFF", "#000000")
    };

    public static List<(PenStroke Stroke, PenLook? Look)> Scene(PenType pen, bool dark, PenLook? look)
    {
        var (size, darkInk, whiteInk) = Setup(pen);
        string ink = dark ? darkInk : whiteInk, plain = dark ? "#C8C8CE" : "#3A3A40";
        var list = new List<(PenStroke, PenLook?)>();
        int seq = 0;
        void Add(List<Vector2> path, float sz, Func<float, Vector2, float> pressure, float pace = 1f) =>
            list.Add((Hand(look == null ? PenType.Ballpoint : pen, ink, sz, path, pressure, pace, 0x7A00 + (int)pen * 977 + ++seq * 7919), look));
        void Plain(List<Vector2> path, float sz) =>
            list.Add((Hand(PenType.Standard, plain, sz, path, (_, _) => 0.5f, 1f, 1), null));
        // heavier on the way down, lighter at both ends
        float Writing(float t, Vector2 dir) => Math.Clamp((0.34f + 0.42f * MathF.Max(0f, dir.Y)) * MathF.Min(1f, 0.45f + 6f * MathF.Min(t, 1f - t)), 0.05f, 1f);
        float Ramp(float t, Vector2 _) => 0.06f + 0.94f * t;

        if (pen is PenType.Dotted or PenType.Dashed)
        {
            // a box with its hidden edges, a curve, and a straight line
            float x = 34, y = 60, a = 92, d = 34;
            Plain(Poly(x, y, x + a, y, x + a, y + a, x, y + a, x, y), 2.2f);
            Plain(Poly(x, y, x + d, y - d, x + a + d, y - d, x + a, y), 2.2f);
            Plain(Poly(x + a + d, y - d, x + a + d, y + a - d, x + a, y + a), 2.2f);
            Add(Poly(x, y + a, x + d, y + a - d), size, (_, _) => 0.5f);
            Add(Poly(x + d, y - d, x + d, y + a - d), size, (_, _) => 0.5f);
            Add(Poly(x + d, y + a - d, x + a + d, y + a - d), size, (_, _) => 0.5f);
            Add(Curve(1f, 200, 150, 225, 60, 262, 38, 296, 92, 330, 140, 372, 60), size, (_, _) => 0.5f);
            Add(Poly(196, 172, 380, 172), size * 1.8f, (_, _) => 0.5f);
            return list;
        }
        if (pen is PenType.Hatch or PenType.Halftone)
        {
            // the area under a curve, shaded over what is already written
            Plain(Poly(30, 18, 30, 158, 214, 158), 2f);
            var curve = Curve(1f, 34, 134, 72, 62, 112, 42, 150, 74, 178, 112, 206, 122);
            for (float yy = 146; yy > 40; yy -= 20)
            {
                float left = 214, right = 0;
                foreach (var p in curve) if (p.Y <= yy - 9) { left = MathF.Min(left, p.X); right = MathF.Max(right, p.X); }
                if (right - left > 24) Add(Poly(left + 10, yy, right - 10, yy), size, (_, _) => 0.5f);
            }
            Plain(curve, 3f);
            Plain(Word(84, 78, 44), 2.4f);
            Add(Curve(1f, 250, 52, 296, 30, 340, 70, 376, 36), size, (_, _) => 0.5f);
            Add(Curve(1f, 250, 130, 300, 100, 330, 160, 376, 116), size * 1.5f, (_, _) => 0.5f);
            return list;
        }

        bool fine = pen is PenType.SpeedPen or PenType.FlowPen or PenType.DipPen or PenType.FinePencil or PenType.BallpointSkip;
        if (fine)
        {
            Add(Word(26, 14, 92), size, Writing);
            Add(Word(30, 116, 52), size * 0.8f, Writing, 1.3f);
            // the same wave, light to heavy, then slow to fast
            Add(Wave(196, 384, 34, 5), size, Ramp);
            if (StrokeDynamics.FollowsSpeed(pen))
            {
                Add(Wave(196, 384, 70, 5), size, (_, _) => 0.5f, 0.22f);
                Add(Wave(196, 384, 100, 5), size, (_, _) => 0.5f, 3.2f);
            }
            else Add(Wave(196, 384, 70, 5), size * 1.8f, Ramp);
            Add(Loops(150, 384, 146, 20, 5), size, (t, dir) => 0.35f + 0.35f * MathF.Max(0f, dir.Y), 1.6f);
            return list;
        }

        if (pen == PenType.Spatter)
        {
            Add(Wave(30, 370, 34, 6), size, Ramp);
            Add(Curve(1f, 40, 100, 90, 84, 140, 118, 190, 96), size * 0.55f, (_, _) => 0.6f);
            Add(Curve(1f, 240, 120, 290, 90, 340, 138, 372, 100), size * 1.5f, (_, _) => 0.75f);
            return list;
        }

        Add(Word(28, 16, 96), pen == PenType.GraphiteStick ? size * 0.4f : size * 0.62f, Writing);
        Add(Wave(206, 380, 30, 4), size * 0.7f, Ramp);
        Add(Wave(206, 380, 64, 4), size * 1.3f, Ramp);
        // shading back and forth, pressed harder towards the right
        var patch = new List<Vector2>();
        for (int r = 0; r < 9; r++)
        {
            float x0 = 206 + r * 19;
            patch.Add(new Vector2(x0, r % 2 == 0 ? 102 : 172));
            patch.Add(new Vector2(x0 + 8, r % 2 == 0 ? 172 : 102));
        }
        Add(Dense(patch), size, (t, _) => 0.18f + 0.62f * t, 2f);
        Add(Curve(1f, 30, 160, 80, 126, 122, 168, 176, 134), size * 1.4f, (t, _) => 0.75f - 0.5f * t, 2.4f);
        return list;
    }

    // -------------------------------------------------------- a hand that moves

    /// <summary>Turns a path into the points a pen would report, 240 a second: slow where the path bends, fast where
    /// it runs straight, then through the same speed and end rules as the page.</summary>
    static PenStroke Hand(PenType pen, string color, float size, List<Vector2> path, Func<float, Vector2, float> pressure, float pace, int seed)
    {
        var p = Resample(path, 0.25f);
        int n = p.Count;
        var speed = new float[n];
        for (int i = 0; i < n; i++)
        {
            var a = p[Math.Max(0, i - 8)]; var b = p[i]; var c = p[Math.Min(n - 1, i + 8)];
            Vector2 u = b - a, v = c - b;
            float bend = u.LengthSquared() < 1e-6f || v.LengthSquared() < 1e-6f ? 0f
                : MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(u), Vector2.Normalize(v)), -1f, 1f)) / 2f;
            speed[i] = pace * Math.Clamp(0.16f * MathF.Pow(MathF.Max(bend, 0.004f), -0.34f), 0.08f, 1.4f);   // units per ms
        }
        var pts = new List<StrokePoint>();
        var hand = new List<float>();
        double time = 0, next = 0;
        var meter = new StrokeDynamics.SpeedMeter();
        for (int i = 0; i < n; i++)
        {
            if (i > 0) time += Vector2.Distance(p[i], p[i - 1]) / speed[i];
            if (time < next && i < n - 1) continue;
            next = time + 1000.0 / 240.0;
            if (pts.Count > 0 && MathF.Abs(p[i].X - pts[^1].X) + MathF.Abs(p[i].Y - pts[^1].Y) < 0.7f) continue;
            var dir = p[Math.Min(n - 1, i + 2)] - p[Math.Max(0, i - 2)];
            if (dir.LengthSquared() > 1e-6f) dir = Vector2.Normalize(dir);
            float pr = pressure(i / (float)(n - 1), dir);
            ulong us = (ulong)(time * 1000.0) + 1;
            if (StrokeDynamics.FollowsSpeed(pen))
            {
                if (pts.Count == 0) { meter.Start(p[i].X, p[i].Y, us); pr = StrokeDynamics.PressureAt(pen, StrokeDynamics.HalfSpeed); }
                else pr = meter.Next(pen, p[i].X, p[i].Y, us, 1f);
            }
            pts.Add(new StrokePoint(p[i].X, p[i].Y, pr));
            hand.Add(pr);
        }
        if (StrokeDynamics.HasPointedEnds(pen)) StrokeDynamics.ApplyPoints(pts, hand, size);
        return new PenStroke { Pen = pen, Color = color, Size = size, Sens = 1f, Points = pts, Rv = PenRenderVersion.LatestRv(pen), Seed = seed };
    }

    static List<Vector2> Resample(List<Vector2> path, float step)
    {
        var o = new List<Vector2> { path[0] };
        float left = step;
        for (int i = 1; i < path.Count; i++)
        {
            Vector2 a = path[i - 1], b = path[i];
            float len = Vector2.Distance(a, b), at = left;
            while (at <= len) { o.Add(Vector2.Lerp(a, b, at / len)); at += step; }
            left = at - len;
        }
        return o;
    }

    static List<Vector2> Dense(List<Vector2> c) => Resample(c, 1f);
    static List<Vector2> Poly(params float[] xy)
    {
        var o = new List<Vector2>();
        for (int i = 0; i + 1 < xy.Length; i += 2) o.Add(new Vector2(xy[i], xy[i + 1]));
        return Resample(o, 1f);
    }

    static List<Vector2> Curve(float scale, params float[] xy)
    {
        int m = xy.Length / 2;
        Vector2 C(int i) { i = Math.Clamp(i, 0, m - 1); return new Vector2(xy[i * 2], xy[i * 2 + 1]) * scale; }
        var o = new List<Vector2>();
        for (int i = 0; i < m - 1; i++)
            for (int k = 0; k < 24; k++) o.Add(Spline(C(i - 1), C(i), C(i + 1), C(i + 2), k / 24f));
        o.Add(C(m - 1));
        return o;
    }

    static Vector2 Spline(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t) => 0.5f * (2f * b + (c - a) * t
        + (2f * a - 5f * b + 4f * c - d) * t * t + (3f * b - a - 3f * c + d) * t * t * t);

    static List<Vector2> Wave(float x0, float x1, float y, float amp)
    {
        var o = new List<Vector2>();
        for (int i = 0; i <= 160; i++) { float t = i / 160f; o.Add(new Vector2(x0 + (x1 - x0) * t, y + amp * MathF.Sin(t * MathF.Tau * 1.5f))); }
        return o;
    }

    static List<Vector2> Loops(float x0, float x1, float y, float r, int count)
    {
        var o = new List<Vector2>();
        for (int i = 0; i <= 400; i++)
        {
            float t = i / 400f, th = t * MathF.Tau * count;
            o.Add(new Vector2(x0 + r + (x1 - x0 - 2 * r) * t - r * MathF.Cos(th) * 0.8f, y + r * MathF.Sin(th)));
        }
        return o;
    }

    /// <summary>"hello" in joined writing, one stroke, in units of the letter height.</summary>
    static readonly float[] Hello =
    {
        0f, .72f, .16f, .36f, .24f, .02f, .17f, -.06f, .10f, .20f, .07f, .60f, .05f, .93f,
        .10f, .62f, .21f, .47f, .30f, .58f, .29f, .84f, .38f, .94f, .50f, .80f,
        .61f, .60f, .56f, .47f, .47f, .60f, .47f, .84f, .58f, .95f, .70f, .78f,
        .82f, .36f, .88f, .02f, .81f, -.05f, .74f, .26f, .73f, .76f, .82f, .95f, .93f, .78f,
        1.05f, .36f, 1.11f, .02f, 1.04f, -.05f, .97f, .26f, .96f, .76f, 1.05f, .95f, 1.17f, .74f,
        1.28f, .52f, 1.37f, .50f, 1.22f, .56f, 1.19f, .80f, 1.31f, .95f, 1.44f, .78f, 1.40f, .55f, 1.33f, .50f, 1.42f, .60f, 1.58f, .50f,
    };

    static List<Vector2> Word(float x, float y, float em)
    {
        var c = new float[Hello.Length];
        for (int i = 0; i < c.Length; i += 2) { c[i] = x + (Hello[i] + 0.10f * (1f - Hello[i + 1])) * em; c[i + 1] = y + 6 + Hello[i + 1] * em; }
        return Curve(1f, c);
    }

    static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16));
    }
}

internal static class Variants3
{
    public static readonly PenType[] Pens =
    {
        PenType.SpeedPen, PenType.FlowPen, PenType.DipPen, PenType.Dotted, PenType.Dashed, PenType.FinePencil,
        PenType.GraphiteStick, PenType.Chalk, PenType.OilPastel, PenType.DryBrush, PenType.Spatter,
        PenType.Hatch, PenType.Halftone, PenType.BallpointSkip,
    };

    /// <summary>The version recommended to the owner.</summary>
    public static string PickOf(PenType pen) => pen switch
    {
        PenType.SpeedPen or PenType.FlowPen or PenType.GraphiteStick => "C",
        PenType.BallpointSkip => "Now",
        _ => "A"
    };

    /// <summary>Working names, for the sheet only.</summary>
    public static string NameOf(PenType pen) => pen switch
    {
        PenType.Standard => "Pen", PenType.FeltTip => "Felt Tip", PenType.Watercolor => "Watercolour",
        PenType.Marker1 => "Marker 1", PenType.Marker2 => "Marker 2", PenType.Marker3 => "Marker 3",
        PenType.SpeedPen => "Speed Pen", PenType.FlowPen => "Flow Pen", PenType.DipPen => "Dip Pen",
        PenType.FinePencil => "Fine Pencil", PenType.GraphiteStick => "Graphite Stick", PenType.OilPastel => "Oil Pastel",
        PenType.DryBrush => "Dry Brush", PenType.BallpointSkip => "Ballpoint, three new looks",
        _ => pen.ToString()
    };

    static PenRenderVersion.LineLaw Law(float min, float max, float exp, float least) => new(min, max, exp, least);

    /// <summary>A is the version in <see cref="AppPenLooks"/>. The summary is what the owner reads.</summary>
    public static List<Variant3> For(PenType pen)
    {
        var a = AppPenLooks.Default(pen)!;
        List<Variant3> Three(string sa, string sb, PenLook b, string sc, PenLook c) => new() { new("A", sa, a), new("B", sb, b), new("C", sc, c) };
        switch (pen)
        {
            case PenType.SpeedPen:
            {
                var l = (LineLook)a;
                return Three("Thinner when you write fast, thicker when you slow down",
                    "Gentle: the width changes only a little", l with { Name = "B", Law = Law(0.60f, 1.15f, 1f, 0.45f) },
                    "Strong: hair-thin when fast, heavy when slow", l with { Name = "C", Law = Law(0.10f, 1.80f, 1.2f, 0.35f) });
            }
            case PenType.FlowPen:
            {
                var l = (LineLook)a;
                return Three("Thicker when you write fast, thinner when you slow down",
                    "Gentle: the width changes only a little", l with { Name = "B", Law = Law(0.70f, 1.35f, 1f, 0.45f) },
                    "Strong: thin when slow, heavy when fast", l with { Name = "C", Law = Law(0.15f, 2.30f, 1.2f, 0.35f) });
            }
            case PenType.DipPen:
            {
                var l = (LineLook)a;
                return Three("Pointed ends, thin upstrokes and heavy downstrokes",
                    "Stiff nib: less difference between thin and heavy", l with { Name = "B", Law = Law(0.22f, 1.35f, 1.15f, 0.4f) },
                    "Soft nib: hairlines, and very heavy when you press", l with { Name = "C", Law = Law(0.05f, 2.70f, 1.7f, 0.3f) });
            }
            case PenType.Dotted:
            {
                var l = (LineLook)a;
                return Three("Round dots, a dot and a half apart",
                    "Close: nearly a line", l with { Name = "B", Off = 1.8f },
                    "Wide: airy, for faint guide lines", l with { Name = "C", Off = 4.2f });
            }
            case PenType.Dashed:
            {
                var l = (LineLook)a;
                return Three("Even dashes, as in a textbook diagram",
                    "Short dashes, close together", l with { Name = "B", On = 1.5f, Off = 2.3f },
                    "Long dashes", l with { Name = "C", On = 6.5f, Off = 3.6f });
            }
            case PenType.FinePencil:
            {
                var l = (PencilLook)a;
                return Three("Mechanical pencil, 0.5 mm HB: thin and even",
                    "Softer lead: darker, with more paper grain", l with { Name = "B", AlphaBase = 0.22f, AlphaPress = 0.70f, RadBase = 0.28f, RadPress = 0.16f,
                        Grain = l.Grain! with { Medium = 0.45f, Lo = new[] { 0.38f, 0.18f, 0f }, Hi = new[] { 0.80f, 0.58f, 0.35f }, Floor = 0.14f } },
                    "Harder lead: pale, thin and crisp", l with { Name = "C", AlphaBase = 0.12f, AlphaPress = 0.32f, RadBase = 0.21f, RadPress = 0.05f, OffsetSpread = 0.8f,
                        Grain = l.Grain! with { Lo = new[] { 0.10f, 0f, 0f }, Hi = new[] { 0.75f, 0.50f, 0.35f }, Floor = 0.45f } });
            }
            case PenType.GraphiteStick:
            {
                var l = (PencilLook)a;
                return Three("Side of a pencil lead: wide, soft and even",
                    "Rough paper: more white shows through", l with { Name = "B", AlphaPress = 0.20f,
                        Grain = l.Grain! with { TexelWorld = 0.50f, Medium = 0.40f, Fine = 0.75f, Lo = new[] { 0.40f, 0.22f, 0f }, Hi = new[] { 1.0f, 0.85f, 0.55f }, Floor = 0.05f } },
                    "Soft 6B: dark and smooth", l with { Name = "C", AlphaBase = 0.08f, AlphaPress = 0.28f,
                        Grain = l.Grain! with { Lo = new[] { 0.05f, -0.2f, -0.4f }, Hi = new[] { 1.05f, 0.85f, 0.60f }, Floor = 0.25f } });
            }
            case PenType.Chalk:
            {
                var l = (CrayonLook)a;
                return Three("Blackboard chalk: dusty, fills in as you press",
                    "Soft pastel: smoother, with a powdery edge", l with { Name = "B", ChunkShape = 2, ChunkScaleDiv = 24f, ChunkRBase = 0.26f, ChunkRSpan = 0.16f, OffsetSpread = 1.5f, AlphaBase = 0.10f, AlphaPress = 0.26f,
                        Grain = l.Grain! with { TexelWorld = 0.55f, Coarse = 0.08f, Medium = 0.35f, Fine = 0.75f, Lo = new[] { 0.38f, 0.18f, 0.02f }, Hi = new[] { 0.90f, 0.72f, 0.42f }, Floor = 0.12f } },
                    "Hard chalk: finer grain and a sharper edge", l with { Name = "C", RadBase = 0.60f, RadPress = 0.22f, EdgeWobble = 0.04f, ChunkRBase = 0.12f, ChunkRSpan = 0.14f, CrumbSpread = 1.7f,
                        Grain = l.Grain! with { TexelWorld = 0.50f, Coarse = 0.10f, Medium = 0.45f, Fine = 0.70f } });
            }
            case PenType.OilPastel:
            {
                var l = (CrayonLook)a;
                return Three("Creamy: solid when pressed, small bare specks when light",
                    "Streaky: ridges run along the stroke", l with { Name = "B", ChunkShape = 3, ChunkScaleDiv = 15f, ChunkRBase = 0.34f, ChunkRSpan = 0.40f, ChunkYScale = 0.42f, RotFollow = 1f, RotJitter = 0.18f, CoreFillAlpha = 0.10f },
                    "Rough: broken cover, more paper", l with { Name = "C", CoreFillAlpha = 0.06f, EdgeWobble = 0.28f,
                        Grain = l.Grain! with { TexelWorld = 0.78f, Lo = new[] { 0.50f, 0.30f, 0.08f }, Hi = new[] { 0.64f, 0.44f, 0.20f }, Floor = 0.03f } });
            }
            case PenType.DryBrush:
            {
                var l = (BrushLook)a;
                return Three("Stiff brush running dry: separate hairs",
                    "Very dry: a few scratchy hairs", l with { Name = "B", Bristles = new[] { 6, 9, 13 }, BodyAlphaPress = 0f, BristleThickBase = 0.04f, BristleThickSpan = 0.07f, DrySplit = 1.25f },
                    "Still inky: a solid middle with dry edges", l with { Name = "C", BodyAlphaBase = 0.10f, BodyAlphaPress = 0.55f, BodyRadMul = 0.62f, BodyDryFade = 0.5f, DrySplit = 0.7f, BristleThickSpan = 0.13f });
            }
            case PenType.Spatter:
            {
                var l = (SpatterLook)a;
                return Three("Flicked paint: many fine drops, now and then a big one",
                    "Fine spray: small drops close to the line", l with { Name = "B", Drops = 1.2f, DropsPress = 4.5f, RadBase = 0.9f, RadPress = 0.9f, DropSpan = 0.14f, SizePower = 3.5f },
                    "Heavy: big splashes", l with { Name = "C", Drops = 0.4f, DropsPress = 1.7f, DropSpan = 0.62f, SizePower = 3.6f, RadBase = 1.5f });
            }
            case PenType.Hatch:
            {
                var l = (PatternLook)a;
                return Three("Slanted lines that stay lined up across strokes",
                    "Finer and closer", l with { Name = "B", Pitch = 4f, Weight = 0.20f },
                    "Crossed lines", l with { Name = "C", Kind = PatternKind.Cross, Pitch = 6.5f, Weight = 0.16f });
            }
            case PenType.Halftone:
            {
                var l = (PatternLook)a;
                return Three("Printed dots, like a comic or a newspaper",
                    "Finer: reads as a light tint", l with { Name = "B", Pitch = 3.4f, Weight = 0.48f },
                    "Big dots", l with { Name = "C", Pitch = 7.5f, Weight = 0.62f });
            }
            default:
            {
                var l = (PencilLook)a;
                return new()
                {
                    new("Now", "Quill's Ballpoint today", null),
                    new("A", "Pale when it barely touches, and now and then it skips", a),
                    new("B", "Only pales when light: no skips", l with { Name = "B", Grain = l.Grain! with { Lo = new[] { 0.10f, 0f, 0f }, Hi = new[] { 0.50f, 0.25f, 0.05f }, Floor = 0.72f } }),
                    new("C", "Cheap pen: skips more", l with { Name = "C", Grain = l.Grain! with { Lo = new[] { 0.34f, 0.14f, 0.02f }, Hi = new[] { 0.52f, 0.30f, 0.10f }, Floor = 0.10f } }),
                };
            }
        }
    }
}
