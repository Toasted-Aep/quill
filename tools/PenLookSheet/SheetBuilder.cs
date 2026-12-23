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

internal sealed record Variant(string Letter, string Summary, PenLook Look);

/// <summary>Renders the pick sheet: for each pen, seven tiles (Now, A to F), each showing the same
/// strokes at 100% and a 3x close-up on a black page and a white page, drawn by the real
/// <see cref="StampRenderer"/> offscreen.</summary>
internal static class SheetBuilder
{
    const int ColW = 400, CropH = 230, HeadH = 36, CapH = 20, Gap = 4;
    const int TileW = ColW * 2 + Gap;
    const float CropZoom = 3f;

    public static int Run(CanvasDevice device, string[] args, string projectDir)
    {
        string? only = null;
        string outDir = @"C:\Users\irony\Downloads\Quill Gem - Fable\ag-reports\pen-variants";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
        }

        // 0. identity guard: the defaults must match golden-defaults.txt
        string goldenPath = Path.Combine(projectDir, "golden-defaults.txt");
        if (File.Exists(goldenPath))
        {
            bool same = File.ReadAllText(goldenPath).Replace("\r\n", "\n") == Golden.Compute(device).Replace("\r\n", "\n");
            Console.WriteLine(same ? "defaults match golden-defaults.txt: OK" : "DEFAULTS DIFFER FROM golden-defaults.txt");
            if (!same) return 1;
        }

        // 1. copy the owner's kit library to %TEMP% and read the copy (the original is never opened)
        string kitLib = @"C:\Users\irony\Downloads\Quill Gem - Fable\ag-reports\pens-look-session-2\lib\library.json";
        if (!File.Exists(kitLib))
        {
            Console.WriteLine($"SKIP sheet build: kit library not found: {kitLib}");
            return 0;
        }
        string tmp = Path.Combine(Path.GetTempPath(), "quill-penlook-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        string copy = Path.Combine(tmp, "library.json");
        File.Copy(kitLib, copy);
        var scenes = Scenes.Load(copy);

        Directory.CreateDirectory(outDir);
        var all = new List<(PenType Pen, List<Variant> Variants)>();
        int pngs = 0;
        foreach (var pen in new[] { PenType.Pencil, PenType.Charcoal, PenType.Airbrush })
        {
            if (only != null && !pen.ToString().Equals(only, StringComparison.OrdinalIgnoreCase)) continue;
            var scene = scenes[pen];
            var variants = Variants.For(pen);
            all.Add((pen, variants));
            Console.WriteLine($"{pen}: {scene.Note}; pages {Fmt(scene.OwnerPages)}; colours {Fmt(scene.OwnerColors)}");
            foreach (var v in variants)
            {
                string file = Path.Combine(outDir, $"{pen}-{v.Letter}.png");
                RenderTile(device, scene, v, file);
                pngs++;
            }
        }
        if (only == null)
        {
            WriteVariantsJson(outDir, all);
            WriteIndexHtml(outDir, all, scenes);
        }
        Console.WriteLine($"PNG tiles written: {pngs} -> {outDir}");
        try { Directory.Delete(tmp, true); } catch { }
        return 0;
    }

    static string Fmt(Dictionary<string, int> d) =>
        d.Count == 0 ? "none" : string.Join(", ", d.Select(kv => $"{kv.Key} x{kv.Value}"));

    // ------------------------------------------------------------------------------------

    sealed class Placed
    {
        public PenStroke Stroke = null!;
        public bool Owner;
    }

    public static void RenderDefaultTile(CanvasDevice device, PenScene scene, string letter, string file)
    {
        RenderTile(device, scene, new Variant(letter, "default", null!), file);
    }

    public static List<PenStroke> ComposeForCheck(PenScene scene, bool darkPage, out float contentH)
    {
        return Compose(scene, darkPage, out _, out _, out contentH).Select(p => p.Stroke).ToList();
    }

    static void RenderTile(CanvasDevice device, PenScene scene, Variant v, string file)
    {
        // the 100% panel is as tall as the laid-out content (his strokes plus the standard set), so nothing is clipped
        Compose(scene, true, out _, out _, out float contentH);
        int OverH = (int)Math.Ceiling(contentH) + 8;
        int TileH = HeadH + CapH + OverH + CapH + CropH;
        using var rt = new CanvasRenderTarget(device, TileW, TileH, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 28, 28, 30));
            using var big = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.Bold };
            using var small = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 12 };
            ds.DrawText($"{scene.PenName}  -  {v.Letter}", 10, 2, Colors.White, big);
            ds.DrawText(v.Letter == "Now" ? "today's look (870fd20)" : "variant", TileW - 160, 12, Color.FromArgb(255, 170, 170, 170), small);

            bool[] dark = { true, false };
            for (int c = 0; c < 2; c++)
            {
                int x0 = c * (ColW + Gap);
                var page = dark[c] ? Colors.Black : Colors.White;
                var strokes = Compose(scene, dark[c], out Vector2 overOrigin, out var crops, out _);

                ds.DrawText(dark[c] ? "black page, 100%" : "white page, 100%", x0 + 6, HeadH + 2, Color.FromArgb(255, 190, 190, 190), small);
                DrawPanel(ds, device, strokes, v.Look, page, x0, HeadH + CapH, ColW, OverH, overOrigin, 1f);

                int yc = HeadH + CapH + OverH;
                int cw = ColW / crops.Count;
                for (int ci = 0; ci < crops.Count; ci++)
                {
                    ds.DrawText(crops[ci].Label + ", 3x", x0 + ci * cw + 6, yc + 2, Color.FromArgb(255, 190, 190, 190), small);
                    var cropOrigin = crops[ci].Centre - new Vector2(cw / CropZoom * 0.5f, CropH / CropZoom * 0.5f);
                    DrawPanel(ds, device, strokes, v.Look, page, x0 + ci * cw, yc + CapH, cw - (ci < crops.Count - 1 ? Gap : 0), CropH, cropOrigin, CropZoom);
                }
            }
        }
        rt.SaveAsync(file, CanvasBitmapFileFormat.Png).AsTask().GetAwaiter().GetResult();
    }

    static void DrawPanel(CanvasDrawingSession ds, CanvasDevice device, List<Placed> strokes, PenLook? look,
        Color page, int px, int py, int w, int h, Vector2 worldOrigin, float zoom)
    {
        using var panel = new CanvasRenderTarget(device, w, h, 96f);
        using (var pd = panel.CreateDrawingSession())
        {
            pd.Clear(page);
            pd.Transform = Matrix3x2.CreateTranslation(-worldOrigin) * Matrix3x2.CreateScale(zoom);
            foreach (var p in strokes)
            {
                var col = Hex(p.Stroke.Color);
                StampRenderer.DrawDirect(pd, device, p.Stroke, Vector2.Zero, p.Stroke.Points.Count, col, 1f,
                    PenQualityLevel.Normal, look);
            }
        }
        ds.DrawImage(panel, px, py);
    }

    /// <summary>Builds the stroke list for one page colour: the standard set and each of the owner's
    /// page groups as blocks (his colours on his black page, black ink on the white page), laid
    /// out left to right and wrapping, all at world scale 1. Returns the overview origin and the
    /// close-up centre (a mid-stroke point of his longest stroke, else of the pressure ramp).</summary>
    static List<Placed> Compose(PenScene scene, bool darkPage, out Vector2 overOrigin, out List<(string Label, Vector2 Centre)> crops, out float contentH)
    {
        var list = new List<Placed>();
        string standardInk = darkPage ? "#FFFFFF" : "#000000";
        const float margin = 6f, maxRowW = ColW - 6f;
        float x = margin, y = margin, rowH = 0f;
        var cropList = new List<(string Label, Vector2 Centre)>();

        void Place(List<PenStroke> strokes, Func<PenStroke, string> ink, bool owner, bool isRamp)
        {
            float padMax = 0f;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var s in strokes)
            {
                float pad = StampRenderer.PadFor(s);
                padMax = Math.Max(padMax, pad);
                s.GetBounds(out float a, out float b, out float c, out float d);
                minX = Math.Min(minX, a - pad); minY = Math.Min(minY, b - pad);
                maxX = Math.Max(maxX, c + pad); maxY = Math.Max(maxY, d + pad);
            }
            float w = maxX - minX, h = maxY - minY;
            if (x + w > maxRowW && x > margin) { x = margin; y += rowH + 4f; rowH = 0f; }
            // a group wider than the panel is scaled down to fit (the stamps keep their size; only the path is scaled), never cut off
            float avail = maxRowW - margin;
            float fit = w > avail ? Math.Max(0.2f, (avail - 2f * padMax) / (w - 2f * padMax)) : 1f;
            var shift = new Vector2(x + padMax - (minX + padMax) * fit, y + padMax - (minY + padMax) * fit);
            foreach (var s in strokes) list.Add(new Placed { Stroke = Clone(s, shift, ink(s), fit), Owner = owner });
            if (fit < 1f) { w = (w - 2f * padMax) * fit + 2f * padMax; h = (h - 2f * padMax) * fit + 2f * padMax; }
            if (owner && !cropList.Any(c => c.Label == "your stroke"))
            {
                var anchor = strokes.OrderByDescending(s => s.Points.Count).First();
                // centre the close-up on the ink: the point of his longest stroke nearest the centroid of its points
                float cxm = anchor.Points.Average(q => q.X), cym = anchor.Points.Average(q => q.Y);
                var p = anchor.Points.OrderBy(q => (q.X - cxm) * (q.X - cxm) + (q.Y - cym) * (q.Y - cym)).First();
                cropList.Insert(0, ("your stroke", new Vector2(p.X * fit, p.Y * fit) + shift));
            }
            if (isRamp)
            {
                // light and heavy ends of the pressure ramp, side by side
                var pl = strokes[0].Points[(int)(strokes[0].Points.Count * 0.18f)];
                cropList.Add(("ramp, light", new Vector2(pl.X * fit, pl.Y * fit) + shift));
                var ph = strokes[0].Points[(int)(strokes[0].Points.Count * 0.88f)];
                cropList.Add(("ramp, heavy", new Vector2(ph.X * fit, ph.Y * fit) + shift));
            }
            x += w + 8f;
            rowH = Math.Max(rowH, h);
        }

        // his strokes first so a close-up lands on something he drew
        foreach (var g in scene.OwnerGroups)
        {
            var strokes = g.Strokes.Where(s => s.Points.Count > 0).ToList();
            if (strokes.Count > 0) Place(strokes, s => darkPage ? s.Color : "#000000", true, false);
        }
        if (scene.UsesStandard)
            Place(scene.Standard, _ => standardInk, false, true);

        contentH = y + rowH + margin;
        overOrigin = Vector2.Zero;
        if (cropList.Count == 0) cropList.Add(("strokes", new Vector2(60f, 40f)));
        crops = cropList;
        return list;
    }

    static PenStroke Clone(PenStroke s, Vector2 shift, string color, float fit = 1f)
    {
        var c = new PenStroke
        {
            Pen = s.Pen, Color = color, Size = s.Size, Sens = s.Sens, Opacity = s.Opacity,
            PressureCurve = s.PressureCurve == null ? null : new List<float>(s.PressureCurve),
            Rv = 1, Seed = s.Seed != 0 ? s.Seed : 0x1357, ArcStart = s.ArcStart,
        };
        foreach (var p in s.Points) c.Points.Add(new StrokePoint(p.X * fit + shift.X, p.Y * fit + shift.Y, p.Pressure));
        return c;
    }

    static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        byte r = Convert.ToByte(hex.Substring(0, 2), 16), g = Convert.ToByte(hex.Substring(2, 2), 16), b = Convert.ToByte(hex.Substring(4, 2), 16);
        return Color.FromArgb(255, r, g, b);
    }

    // ------------------------------------------------------------------------------------

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    static void WriteVariantsJson(string outDir, List<(PenType Pen, List<Variant> Variants)> all)
    {
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  \"note\": \"Every value that shapes each look. 'Now' is the 870fd20 default. Pick a letter and these numbers become the pen's default exactly (PenLooks.cs).\",");
        sb.AppendLine("  \"pens\": {");
        for (int i = 0; i < all.Count; i++)
        {
            var (pen, variants) = all[i];
            sb.AppendLine($"    \"{pen}\": [");
            for (int j = 0; j < variants.Count; j++)
            {
                var v = variants[j];
                string look = JsonSerializer.Serialize(v.Look, v.Look.GetType(), JsonOpts);
                string indented = string.Join("\n", look.Split('\n').Select(l => "        " + l.TrimEnd('\r'))).TrimStart();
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

    static void WriteIndexHtml(string outDir, List<(PenType Pen, List<Variant> Variants)> all, Dictionary<PenType, PenScene> scenes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\"><title>Pencil, Charcoal, Airbrush: pick a look</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{background:#141416;color:#e8e8ea;font-family:Segoe UI,Arial,sans-serif;margin:0;padding:24px 32px 60px}");
        sb.AppendLine("h1{font-size:26px;margin:0 0 6px}");
        sb.AppendLine(".ask{font-size:20px;background:#26262b;border-left:6px solid #e0b040;padding:12px 16px;margin:14px 0 20px}");
        sb.AppendLine("p.note{color:#a8a8b0;max-width:1100px;margin:6px 0}");
        sb.AppendLine("h2{font-size:30px;margin:40px 0 6px;border-bottom:1px solid #3a3a42;padding-bottom:6px}");
        sb.AppendLine(".src{color:#a8a8b0;font-size:14px;margin:0 0 12px}");
        sb.AppendLine(".grid{display:flex;flex-wrap:wrap;gap:22px}");
        sb.AppendLine(".tile{width:804px}");
        sb.AppendLine(".tile img{display:block;width:804px;height:auto;border:1px solid #3a3a42}");
        sb.AppendLine(".letter{font-size:54px;font-weight:700;line-height:1;margin:6px 0 2px;color:#fff}");
        sb.AppendLine(".letter small{font-size:16px;font-weight:400;color:#a8a8b0;margin-left:10px}");
        sb.AppendLine(".what{font-size:17px;color:#d8d8dc;margin:0 0 6px}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>Pencil, Charcoal, Airbrush: pick how each should look</h1>");
        sb.AppendLine("<div class=\"ask\">Tell me one letter per pen, or &#39;between C and D&#39;, or &#39;like A but darker&#39;.</div>");
        sb.AppendLine("<p class=\"note\">Every tile is drawn by the real pen engine, offscreen, from the same strokes. Left half of a tile is a black page, right half a white page; top is 100% size, bottom is a 3x close-up of a stroke edge. &quot;Now&quot; is exactly what you drew with. Click an image to open it full size.</p>");
        sb.AppendLine("<p class=\"note\"><b>One fix is in every variant A to F:</b> &quot;Now&quot; makes white and coloured ink come out too dim on a dark page (the colour is faded twice). Your kit pages are all black, so this is probably part of why the pens looked too faint. A to F draw the colour at its true strength; black ink on a white page is not affected. If you like a letter but want it fainter, say &quot;like C but fainter&quot;.</p>");
        foreach (var (pen, variants) in all)
        {
            var sc = scenes[pen];
            sb.AppendLine($"<h2>{pen}</h2>");
            string src = sc.Owner.Count > 0
                ? $"Shows your own {sc.Owner.Count} {pen} stroke(s) from the test kit (black page, colour {Esc(string.Join(", ", sc.OwnerColors.Keys))}; on the white page the same strokes are drawn in black)"
                : $"You drew no {pen} strokes in the test kit";
            string std = pen == PenType.Airbrush
                ? "a pressure ramp light to heavy, a scribble, a shaded patch, a line that slows to a crawl in the middle, the word &quot;hello&quot;"
                : "a pressure ramp light to heavy, a scribble, a shaded patch, the word &quot;hello&quot;";
            src += sc.UsesStandard
                ? (sc.Owner.Count > 0 ? "; next to them" : "; instead the tool draws") + $" a standard set ({std})."
                : ".";
            sb.AppendLine($"<p class=\"src\">{src}</p>");
            sb.AppendLine("<div class=\"grid\">");
            foreach (var v in variants)
            {
                string f = $"{pen}-{v.Letter}.png";
                sb.AppendLine("<div class=\"tile\">");
                sb.AppendLine($"<div class=\"letter\">{Esc(v.Letter)}<small>{Esc(pen.ToString())}</small></div>");
                sb.AppendLine($"<p class=\"what\">{Esc(v.Summary)}</p>");
                sb.AppendLine($"<a href=\"{f}\"><img src=\"{f}\" alt=\"{pen} {Esc(v.Letter)}\"></a>");
                sb.AppendLine("</div>");
            }
            sb.AppendLine("</div>");
        }
        sb.AppendLine("</body></html>");
        File.WriteAllText(Path.Combine(outDir, "index.html"), sb.ToString(), new UTF8Encoding(false));
    }
}
