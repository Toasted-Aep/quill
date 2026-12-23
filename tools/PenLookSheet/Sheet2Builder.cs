using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Quill.Controls;
using Quill.Models;
using Windows.UI;

namespace Quill.Tools.PenLookSheet;

/// <summary>
/// Renders the second pick sheet (Crayon, Watercolor, Brush, Marker) into
/// <c>ag-reports\pen-variants-2\</c>: 28 PNGs (Now + A..F per pen), <c>variants.json</c>,
/// <c>index.html</c>, and a single-file <c>pick-sheet.html</c> with all images embedded.
///
/// <para>Every tile renders the exact same deterministic strokes on a dark page (left) and a
/// white page (right): pressure ramps at Small, Medium, and Large size; a fast self-overlapping
/// scribble; and two overlapping strokes at Small, Medium, and Large size — at 100% on top and
/// 3x close-ups below.</para>
/// </summary>
internal static class Sheet2Builder
{
    const int ColW = 420, OverH = 360, CropH = 220, HeadH = 38, CapH = 20, Gap = 4;
    const int TileW = ColW * 2 + Gap;
    const int TileH = HeadH + CapH + OverH + CapH + CropH;
    const float CropZoom = 3f;

    public static int Run(CanvasDevice device, string[] args)
    {
        string? only = null;
        string outDir = @"C:\Users\irony\Downloads\Quill Gem - Fable\ag-reports\pen-variants-2";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
        }

        Directory.CreateDirectory(outDir);
        var all = new List<(PenType Pen, List<Variant2> Variants)>();
        int pngs = 0;

        foreach (var pen in Variants2.Pens)
        {
            if (only != null && !pen.ToString().Equals(only, StringComparison.OrdinalIgnoreCase)) continue;
            var variants = Variants2.For(pen);
            all.Add((pen, variants));
            Console.WriteLine($"Sheet2 {pen}: rendering {variants.Count} tiles...");
            foreach (var v in variants)
            {
                string file = Path.Combine(outDir, $"{pen}-{v.Letter}.png");
                RenderTile(device, pen, v, file);
                pngs++;
            }
        }

        if (only == null)
        {
            WriteVariantsJson(outDir, all);
            WriteHtml(outDir, all, embedImages: false, fileName: "index.html");
            WriteHtml(outDir, all, embedImages: true, fileName: "pick-sheet.html");
        }

        Console.WriteLine($"Sheet2 PNG tiles written: {pngs} -> {outDir}");
        return 0;
    }

    public static (float Small, float Medium, float Large) SizesFor(PenType pen) => pen switch
    {
        PenType.Crayon => (3.5f, 7.0f, 14.0f),
        PenType.Watercolor => (4.5f, 9.0f, 16.0f),
        PenType.Brush => (3.5f, 7.0f, 13.0f),
        PenType.Marker => (4.0f, 8.5f, 15.0f),
        _ => (4.0f, 8.0f, 14.0f)
    };

    public static (string DarkInk, string WhiteInk) ColorsFor(PenType pen) => pen switch
    {
        PenType.Crayon => ("#F28C52", "#C0392B"),
        PenType.Watercolor => ("#64B5F6", "#1B5E99"),
        PenType.Brush => ("#F2F2F4", "#18181A"),
        PenType.Marker => ("#4FC3F7", "#1E6BB8"),
        _ => ("#FFFFFF", "#000000")
    };

    /// <summary>
    /// Builds the standardized scene for one pen on a 420x360 world panel:
    /// <list type="bullet">
    /// <item>Top band (y = 26..126): 3 pressure ramps (light 0.05 -> heavy 1.0) at Small, Medium, Large size.</item>
    /// <item>Middle band (y = 148..244): fast self-overlapping scribbles at Small (left), Medium (center), Large (right).</item>
    /// <item>Bottom band (y = 264..346): two overlapping strokes crossing cleanly at Small, Medium, and Large size.</item>
    /// </list>
    /// </summary>
    public static List<PenStroke> BuildScene(PenType pen, bool darkPage, out (string Label, Vector2 Centre)[] crops)
    {
        var (szS, szM, szL) = SizesFor(pen);
        var (darkHex, whiteHex) = ColorsFor(pen);
        string hex = darkPage ? darkHex : whiteHex;
        int seedBase = 0x5E200 + (int)pen * 1301;
        int seq = 1;

        PenStroke Make(List<StrokePoint> pts, float size) => new()
        {
            Pen = pen,
            Color = hex,
            Size = size,
            Sens = 1f,
            Opacity = null,
            Rv = 1,
            Seed = seedBase + (seq++) * 7919,
            Points = pts,
        };

        var list = new List<PenStroke>();

        // 1. Pressure ramps (light 0.05 -> heavy 1.0) at S, M, L
        List<StrokePoint> Ramp(float x0, float x1, float y0, float amp)
        {
            var pts = new List<StrokePoint>(121);
            for (int i = 0; i <= 120; i++)
            {
                float t = i / 120f;
                float x = x0 + (x1 - x0) * t;
                float y = y0 + amp * MathF.Sin(t * MathF.Tau * 1.4f);
                float pr = 0.06f + 0.94f * t;
                pts.Add(new StrokePoint(x, y, pr));
            }
            return pts;
        }

        var rampS = Make(Ramp(28f, 392f, 28f, 2.5f), szS);
        var rampM = Make(Ramp(28f, 392f, 62f, 3.8f), szM);
        var rampL = Make(Ramp(28f, 392f, 106f, 4.5f), szL);
        list.Add(rampS);
        list.Add(rampM);
        list.Add(rampL);

        // 2. Fast self-overlapping scribbles at S (left), M (center), L (right)
        // Larger point spacing in the middle mimics genuine fast hand speed (triggers Brush dry-split).
        List<StrokePoint> FastScribble(float cx, float cy, float rx, float ry, int ptsCount)
        {
            var pts = new List<StrokePoint>(ptsCount + 1);
            for (int i = 0; i <= ptsCount; i++)
            {
                float t = i / (float)ptsCount;
                // Figure-8 / looping ribbon with guaranteed multiple self-crossings
                float th = t * MathF.Tau * 2.15f;
                float x = cx + rx * (0.72f * MathF.Sin(th) + 0.28f * MathF.Cos(th * 2.1f));
                float y = cy + ry * (0.65f * MathF.Sin(th * 1.65f + 0.4f) + 0.35f * MathF.Cos(th * 0.85f));
                float pr = 0.42f + 0.40f * MathF.Sin(t * MathF.Tau * 1.7f + 0.3f);
                pts.Add(new StrokePoint(x, y, Math.Clamp(pr, 0.14f, 0.94f)));
            }
            return pts;
        }

        var scribS = Make(FastScribble(68f, 194f, 44f, 32f, 64), szS);
        var scribM = Make(FastScribble(204f, 194f, 66f, 36f, 70), szM);
        var scribL = Make(FastScribble(344f, 194f, 48f, 32f, 52), szL);
        list.Add(scribS);
        list.Add(scribM);
        list.Add(scribL);

        // 3. Two overlapping strokes (separate strokes crossing cleanly) at S, M, L
        void AddOverlapPair(float cx, float cy, float spanX, float spanY, float size)
        {
            var st1 = new List<StrokePoint>(49);
            var st2 = new List<StrokePoint>(49);
            for (int i = 0; i <= 48; i++)
            {
                float t = i / 48f;
                float pr = 0.35f + 0.50f * MathF.Sin(t * MathF.PI);
                st1.Add(new StrokePoint(cx - spanX + 2f * spanX * t, cy - spanY * 0.85f + 1.7f * spanY * t + 3f * MathF.Sin(t * 5f), pr));
                st2.Add(new StrokePoint(cx - spanX + 2f * spanX * t, cy + spanY * 0.85f - 1.7f * spanY * t - 3f * MathF.Sin(t * 5f), pr));
            }
            list.Add(Make(st1, size));
            list.Add(Make(st2, size));
        }

        AddOverlapPair(70f, 304f, 40f, 24f, szS);
        AddOverlapPair(204f, 304f, 52f, 26f, szM);
        AddOverlapPair(342f, 304f, 46f, 24f, szL);

        // Three 3x close-ups per page half:
        // (1) ramp edge (medium/large transition around mid-to-heavy pressure)
        // (2) fast scribble crossing (medium self-overlap & speed behavior)
        // (3) two overlapping strokes intersection (medium X crossing)
        crops = new[]
        {
            ("ramp edge", new Vector2(275f, 84f)),
            ("scribble", new Vector2(204f, 194f)),
            ("overlap", new Vector2(204f, 304f)),
        };
        return list;
    }

    static void RenderTile(CanvasDevice device, PenType pen, Variant2 v, string file)
    {
        using var rt = new CanvasRenderTarget(device, TileW, TileH, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 28, 28, 30));
            using var big = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
            using var small = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 12 };
            using var micro = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 10 };

            ds.DrawText($"{pen}  -  {v.Letter}", 10, 3, Colors.White, big);
            ds.DrawText(v.Letter == "Now" ? "today's look (legacy)" : "new variant", TileW - 140, 12, Color.FromArgb(255, 175, 175, 182), small);

            bool[] darkCols = { true, false };
            for (int c = 0; c < 2; c++)
            {
                bool dark = darkCols[c];
                int x0 = c * (ColW + Gap);
                var page = dark ? Color.FromArgb(255, 18, 18, 20) : Colors.White;
                var labelCol = dark ? Color.FromArgb(145, 190, 190, 200) : Color.FromArgb(150, 95, 95, 105);
                var strokes = BuildScene(pen, dark, out var crops);

                ds.DrawText(dark ? "dark page, 100%  (S / M / L)" : "white page, 100%  (S / M / L)",
                    x0 + 6, HeadH + 2, Color.FromArgb(255, 195, 195, 202), small);
                DrawPanel(ds, device, strokes, v.Look, page, labelCol, micro, x0, HeadH + CapH, ColW, OverH, Vector2.Zero, 1f, drawLabels: true);

                int yc = HeadH + CapH + OverH;
                int cw = ColW / crops.Length;
                for (int ci = 0; ci < crops.Length; ci++)
                {
                    ds.DrawText(crops[ci].Label + ", 3x", x0 + ci * cw + 6, yc + 2, Color.FromArgb(255, 195, 195, 202), small);
                    int w = cw - (ci < crops.Length - 1 ? Gap : 0);
                    var cropOrigin = crops[ci].Centre - new Vector2(w / CropZoom * 0.5f, CropH / CropZoom * 0.5f);
                    DrawPanel(ds, device, strokes, v.Look, page, labelCol, micro, x0 + ci * cw, yc + CapH, w, CropH, cropOrigin, CropZoom, drawLabels: false);
                }
            }
        }
        rt.SaveAsync(file, CanvasBitmapFileFormat.Png).AsTask().GetAwaiter().GetResult();
    }

    static void DrawPanel(
        CanvasDrawingSession ds,
        CanvasDevice device,
        List<PenStroke> strokes,
        PenLook? look,
        Color page,
        Color labelCol,
        CanvasTextFormat micro,
        int px, int py, int w, int h,
        Vector2 worldOrigin,
        float zoom,
        bool drawLabels)
    {
        using var panel = new CanvasRenderTarget(device, w, h, 96f);
        using (var pd = panel.CreateDrawingSession())
        {
            pd.Clear(page);
            pd.Transform = Matrix3x2.CreateTranslation(-worldOrigin) * Matrix3x2.CreateScale(zoom);

            if (drawLabels)
            {
                pd.DrawText("S", 8, 20, labelCol, micro);
                pd.DrawText("M", 8, 54, labelCol, micro);
                pd.DrawText("L", 8, 98, labelCol, micro);
                pd.DrawText("fast scribble (S / M / L)", 8, 142, labelCol, micro);
                pd.DrawText("overlapping strokes (S / M / L)", 8, 254, labelCol, micro);
            }

            foreach (var st in strokes)
            {
                var col = Hex(st.Color);
                if (look == null)
                {
                    LegacyStrokeRenderer.Draw(pd, device, st, Vector2.Zero, st.Points.Count, col, 1f);
                }
                else
                {
                    StampRenderer.DrawDirect(pd, device, st, Vector2.Zero, st.Points.Count, col, 1f, PenQualityLevel.Normal, look);
                }
            }
        }
        ds.DrawImage(panel, px, py);
    }

    static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        byte r = Convert.ToByte(hex.Substring(0, 2), 16);
        byte g = Convert.ToByte(hex.Substring(2, 2), 16);
        byte b = Convert.ToByte(hex.Substring(4, 2), 16);
        return Color.FromArgb(255, r, g, b);
    }

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    static void WriteVariantsJson(string outDir, List<(PenType Pen, List<Variant2> Variants)> all)
    {
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"note\": \"Every value that shapes each look for Crayon, Watercolor, Brush and Marker. 'Now' is today's legacy look. Pick one letter per pen and those exact PenLooks.cs values become the pen's default.\",");
        sb.AppendLine("  \"pens\": {");
        for (int i = 0; i < all.Count; i++)
        {
            var (pen, variants) = all[i];
            sb.AppendLine($"    \"{pen}\": [");
            for (int j = 0; j < variants.Count; j++)
            {
                var v = variants[j];
                string lookJson = v.Look == null
                    ? "{\"legacy\": true, \"Pen\": " + (int)pen + ", \"Name\": \"Now\"}"
                    : JsonSerializer.Serialize(v.Look, v.Look.GetType(), JsonOpts);
                string indented = string.Join("\n", lookJson.Split('\n').Select(l => "        " + l.TrimEnd('\r'))).TrimStart();
                sb.AppendLine("      {");
                sb.AppendLine($"        \"letter\": \"{v.Letter}\",");
                sb.AppendLine($"        \"summary\": {JsonSerializer.Serialize(v.Summary, JsonOpts)},");
                sb.AppendLine($"        \"look\": {indented}");
                sb.AppendLine("      }" + (j < variants.Count - 1 ? "," : ""));
            }
            sb.AppendLine("    ]" + (i < all.Count - 1 ? "," : ""));
        }
        sb.AppendLine("  }");
        sb.AppendLine("}");
        File.WriteAllText(Path.Combine(outDir, "variants.json"), sb.ToString(), new UTF8Encoding(false));
    }

    static string Esc(string s) => System.Net.WebUtility.HtmlEncode(s);

    static void WriteHtml(string outDir, List<(PenType Pen, List<Variant2> Variants)> all, bool embedImages, string fileName)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"><title>Crayon, Watercolor, Brush, Marker: pick a look</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{background:#141416;color:#e8e8ea;font-family:Segoe UI,Arial,sans-serif;margin:0;padding:24px 32px 60px}");
        sb.AppendLine("h1{font-size:26px;margin:0 0 6px}");
        sb.AppendLine(".ask{font-size:20px;background:#26262b;border-left:6px solid #e0b040;padding:12px 16px;margin:14px 0 20px}");
        sb.AppendLine("p.note{color:#a8a8b0;max-width:1120px;margin:6px 0}");
        sb.AppendLine("h2{font-size:30px;margin:40px 0 6px;border-bottom:1px solid #3a3a42;padding-bottom:6px}");
        sb.AppendLine(".src{color:#a8a8b0;font-size:14px;margin:0 0 12px}");
        sb.AppendLine(".grid{display:flex;flex-wrap:wrap;gap:22px}");
        sb.AppendLine(".tile{width:844px}");
        sb.AppendLine(".tile img{display:block;width:844px;height:auto;border:1px solid #3a3a42}");
        sb.AppendLine(".letter{font-size:50px;font-weight:700;line-height:1;margin:6px 0 2px;color:#fff}");
        sb.AppendLine(".letter small{font-size:16px;font-weight:400;color:#a8a8b0;margin-left:10px}");
        sb.AppendLine(".what{font-size:17px;color:#d8d8dc;margin:0 0 6px}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>Crayon, Watercolor, Brush, Marker: pick how each should look</h1>");
        sb.AppendLine("<div class=\"ask\">Tell me one letter per pen (for example: Crayon B, Watercolor E, Brush A, Marker Now), or &#39;between C and D&#39;.</div>");
        sb.AppendLine("<p class=\"note\">Every tile is drawn offscreen by Quill&#39;s own engine from the exact same strokes. Left half is a dark page, right half is a white page; top shows 100% size (pressure ramps at Small, Medium, Large; fast self-overlapping scribbles at S/M/L; two overlapping strokes at S/M/L) and bottom shows 3x close-ups of the ramp edge, fast scribble, and two-stroke overlap. &quot;Now&quot; is today&#39;s look in Quill.</p>");

        foreach (var (pen, variants) in all)
        {
            var (s, m, l) = SizesFor(pen);
            string desc = pen switch
            {
                PenType.Crayon => $"Sizes {s:0.#} / {m:0.#} / {l:0.#}. Stamp engine with world-locked paper grain; A to F vary grain coarseness, edge raggedness, buildup, and wax sheen.",
                PenType.Watercolor => $"Sizes {s:0.#} / {m:0.#} / {l:0.#}. Stamp engine with wet-fringe max accumulation in a scratch buffer (self-overlaps stay flat inside one stroke; two separate strokes glaze cleanly).",
                PenType.Brush => $"Sizes {s:0.#} / {m:0.#} / {l:0.#}. Stamp engine with continuous stroke-locked bristle tracks that curve with the stroke and split on fast strokes.",
                PenType.Marker => $"Sizes {s:0.#} / {m:0.#} / {l:0.#}. One-pass vector chisel ribbon: overlaps inside one scribble never darken, while two separate strokes layer naturally.",
                _ => ""
            };
            sb.AppendLine($"<h2>{pen}</h2>");
            sb.AppendLine($"<p class=\"src\">{Esc(desc)}</p>");
            sb.AppendLine("<div class=\"grid\">");
            foreach (var v in variants)
            {
                string f = $"{pen}-{v.Letter}.png";
                string imgSrc = embedImages
                    ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(outDir, f)))
                    : f;
                sb.AppendLine("<div class=\"tile\">");
                sb.AppendLine($"<div class=\"letter\">{Esc(v.Letter)}<small>{Esc(pen.ToString())}</small></div>");
                sb.AppendLine($"<p class=\"what\">{Esc(v.Summary)}</p>");
                if (embedImages)
                    sb.AppendLine($"<img src=\"{imgSrc}\" alt=\"{pen} {Esc(v.Letter)}\">");
                else
                    sb.AppendLine($"<a href=\"{f}\"><img src=\"{f}\" alt=\"{pen} {Esc(v.Letter)}\"></a>");
                sb.AppendLine("</div>");
            }
            sb.AppendLine("</div>");
        }
        sb.AppendLine("</body></html>");
        File.WriteAllText(Path.Combine(outDir, fileName), sb.ToString(), new UTF8Encoding(false));
    }
}
