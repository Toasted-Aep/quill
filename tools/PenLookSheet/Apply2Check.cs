using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Quill.Controls;
using Quill.Models;
using Windows.UI;

namespace Quill.Tools.PenLookSheet;

/// <summary>
/// <c>--apply2-check [--out folder]</c>: proves that the six looks the owner picked from pick sheet 2
/// (Crayon D, Watercolor D, Brush A, Marker A / D / F as Marker 1 / 2 / 3) are what the APP draws.
/// The app's side never names a look: it goes through <see cref="PenLooks.Default"/>, the stroke cache
/// and the wet buffer, exactly as <c>InkSurface</c> does. The sheet's side draws the same strokes with
/// the sheet's own variant records. Writes pictures of the app's side when a folder is given.
/// </summary>
internal static class Apply2Check
{
    internal static readonly (PenType SheetPen, string Letter, PenType AppPen, string Title)[] Picks =
    {
        (PenType.Crayon, "D", PenType.Crayon, "Crayon"),
        (PenType.Watercolor, "D", PenType.Watercolor, "Watercolour"),
        (PenType.Brush, "A", PenType.Brush, "Brush"),
        (PenType.Marker, "A", PenType.Marker1, "Marker 1"),
        (PenType.Marker, "D", PenType.Marker2, "Marker 2"),
        (PenType.Marker, "F", PenType.Marker3, "Marker 3"),
    };

    static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    static int _failures;

    static void Say(bool ok, string what)
    {
        if (!ok) _failures++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    }

    public static int Run(CanvasDevice device, string[] args)
    {
        string? outDir = null;
        bool timings = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            if (args[i] == "--timings") timings = true;
        }

        Console.WriteLine("=== 1. THE NUMBERS: app default == the sheet's variant ===");
        foreach (var (sheetPen, letter, appPen, title) in Picks)
        {
            var sheet = Look(sheetPen, letter);
            var app = PenLooks.Default(appPen);
            string a = Numbers(sheet), b = app == null ? "(none)" : Numbers(app);
            Say(a == b && app!.Pen == appPen, $"{title}: every number equals {sheetPen} {letter}" + (a == b ? "" : $"\n  sheet {a}\n  app   {b}"));
        }

        if (!args.Contains("--skip2"))
        {
        Console.WriteLine("=== 2. APP CACHE vs SHEET, whole scene (S/M/L ramps, scribbles, crossings) ===");
        foreach (var pick in Picks)
            foreach (bool dark in new[] { true, false })
                foreach (float zoom in new[] { 1f, 2f })
                {
                    var page = dark ? Color.FromArgb(255, 18, 18, 20) : Colors.White;
                    var sheetStrokes = Sheet2Builder.BuildScene(pick.SheetPen, dark, out _);
                    var appStrokes = AppScene(pick.SheetPen, pick.AppPen, dark);
                    var look = Look(pick.SheetPen, pick.Letter);
                    var px1 = Render(device, page, zoom, ds =>
                    {
                        foreach (var s in sheetStrokes)
                            StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, Hex(s.Color), 1f, PenQualityLevel.Normal, look);
                    });
                    var px2 = Render(device, page, zoom, ds => AppDraw(ds, device, appStrokes, zoom, PenQualityLevel.Normal));
                    Compare(px1, px2, out double mean, out int max, out int over8);
                    Say(mean < 0.25 && over8 < px1.Length / 4 / 500,
                        $"{pick.Title} ({(dark ? "dark" : "white")}, {zoom:0}x): mean={mean:F4}%, max={max}, pixels over 8 levels={over8}/{px1.Length / 4}");
                }

        }
        Console.WriteLine("=== 3. WET STROKE vs SAVED STROKE (does the look change when the pen lifts?) ===");
        foreach (var pick in Picks)
            foreach (float zoom in new[] { 1f, 2f })
            {
                double worstMean = 0; int worstMax = 0, worstOver = 0;
                foreach (bool dark in new[] { true, false })
                    foreach (var s in AppScene(pick.SheetPen, pick.AppPen, dark))
                    {
                        var page = dark ? Color.FromArgb(255, 18, 18, 20) : Colors.White;
                        var saved = Render(device, page, zoom, ds => AppDraw(ds, device, new() { s }, zoom, PenQualityLevel.Normal));
                        var wet = Wet(device, page, zoom, s);
                        Compare(saved, wet, out double mean, out int max, out int over8, inkOnly: true, page: page);
                        if (mean > 1.0) Console.WriteLine($"   dark={dark} stroke with {s.Points.Count} points, size {s.Size}: {mean:F1}%");
                        worstMean = Math.Max(worstMean, mean); worstMax = Math.Max(worstMax, max); worstOver = Math.Max(worstOver, over8);
                    }
                Say(worstMean < 1.0, $"{pick.Title} ({zoom:0}x): worst mean over inked pixels={worstMean:F3}%, max={worstMax}, pixels over 8 levels={worstOver}");
            }
        // Long strokes: a marker goes over to tiles past MarkerChunk points and the saved one to pieces past MarkerWholeMax.
        foreach (var pick in Picks.Skip(3))
            foreach (var (len, size, step) in new[] { (300, 9f, 1f), (700, 14f, 1f), (700, 3f, 0.25f), (1600, 9f, 1f) })
                foreach (float zoom in new[] { 1f, 2f })
                {
                    var pts = new List<StrokePoint>();
                    for (int i = 0; i < len; i++)
                        pts.Add(new StrokePoint(210 + 170 * MathF.Sin(i * step * 0.0213f), 180 + 140 * MathF.Sin(i * step * 0.0149f + 1f), 0.5f + 0.3f * MathF.Sin(i * step * 0.05f)));
                    var s = new PenStroke { Pen = pick.AppPen, Rv = 1, Seed = 7, Color = "#1E6BB8", Size = size, Points = pts };
                    var saved = Render(device, Colors.White, zoom, ds => AppDraw(ds, device, new() { s }, zoom, PenQualityLevel.Normal));
                    var whole = Render(device, Colors.White, zoom, ds => Whole(ds, device, s));
                    var wet = Wet(device, Colors.White, zoom, s);
                    Compare(saved, wet, out double mean, out int max, out int over8, inkOnly: true, page: Colors.White);
                    Compare(whole, saved, out double mean2, out int max2, out int over82, inkOnly: true, page: Colors.White);
                    Say(mean < 0.35 && mean2 < 0.35 && over8 < whole.Length / 4 / 200 && over82 < whole.Length / 4 / 200, $"{pick.Title} {len} points, size {size} ({zoom:0}x): wet vs saved mean={mean:F3}% max={max} over8={over8}; saved vs one whole outline mean={mean2:F3}% max={max2} over8={over82}");
                }

        if (args.Contains("--only3")) return _failures;
        Console.WriteLine("=== 4. FAST / NORMAL / HIGH keep the look ===");
        // The grainy pens lay different specks at each quality, so the yardstick is the owner's own Pencil,
        // which is already in daily use: a new pen may lose at most 2 points more of its shape than the Pencil does.
        double pencilFast = 1, pencilHigh = 1;
        foreach (var pick in Picks.Prepend((SheetPen: PenType.Crayon, Letter: "", AppPen: PenType.Pencil, Title: "Pencil (yardstick)")))
            foreach (bool dark in new[] { true, false })
            {
                var page = dark ? Colors.Black : Colors.White;
                var strokes = AppScene(pick.SheetPen, pick.AppPen, dark);
                foreach (var s in strokes) s.Color = dark ? "#FFFFFF" : "#000000";
                byte[] At(PenQualityLevel q) => Render(device, page, 1f, ds => AppDraw(ds, device, strokes, 1f, q));
                var n = At(PenQualityLevel.Normal);
                var (fr, fi) = Strength(n, At(PenQualityLevel.Fast), dark);
                var (hr, hi) = Strength(n, At(PenQualityLevel.High), dark);
                if (pick.AppPen == PenType.Pencil)
                {
                    pencilFast = Math.Min(pencilFast, fi); pencilHigh = Math.Min(pencilHigh, hi);
                    Console.WriteLine($"     {pick.Title} ({(dark ? "dark" : "white")}): ink Fast/Normal={fr:F3}, High/Normal={hr:F3}; same shape Fast={fi:F3}, High={hi:F3}");
                    continue;
                }
                Say(fr is > 0.90 and < 1.10 && hr is > 0.90 and < 1.10 && fi >= Math.Min(0.85, pencilFast - 0.02) && hi >= Math.Min(0.85, pencilHigh - 0.02),
                    $"{pick.Title} ({(dark ? "dark" : "white")}): ink Fast/Normal={fr:F3}, High/Normal={hr:F3}; same shape Fast={fi:F3}, High={hi:F3}");
            }

        Console.WriteLine("=== 5. PREVIEW WIDTH: what MaxStampWidth promises vs what is drawn ===");
        foreach (var pick in Picks)
            foreach (float pr in new[] { 0.3f, 0.6f, 1.0f })
            {
                const float size = 12f;
                var pts = new List<StrokePoint>();
                for (int i = 0; i <= 60; i++) pts.Add(new StrokePoint(70 + i * 4, 90, pr));
                var s = new PenStroke { Pen = pick.AppPen, Rv = 1, Seed = 99, Color = "#000000", Size = size, Points = pts };
                var px = Render(device, Colors.White, 1f, ds => StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, pts.Count, Colors.Black, 1f, PenQualityLevel.High));
                // median drawn height over the middle columns, counting pixels at least a third as dark as the darkest
                var hs = new List<int>();
                int darkest = 0;
                for (int i = 0; i < px.Length; i += 4) darkest = Math.Max(darkest, 255 - px[i + 1]);
                for (int x = 120; x < 260; x++)
                {
                    int lo = 9999, hiY = -1;
                    for (int y = 0; y < 360; y++)
                        if (255 - px[(y * 420 + x) * 4 + 1] >= darkest / 3) { lo = Math.Min(lo, y); hiY = Math.Max(hiY, y); }
                    if (hiY >= 0) hs.Add(hiY - lo + 1);
                }
                hs.Sort();
                float drawn = hs.Count > 0 ? hs[hs.Count / 2] : 0, says = PenRenderVersion.MaxStampWidth(s);
                Say(says > drawn * 0.70f && says < drawn * 1.45f, $"{pick.Title} size {size} pressure {pr:F1}: drawn {drawn:F0}, promised {says:F1}");
            }

        if (timings) Timings(device);
        if (outDir != null) Pictures(device, outDir);

        Console.WriteLine(_failures == 0 ? "\nALL APPLY-2 CHECKS PASSED" : $"\n{_failures} APPLY-2 CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    static PenLook Look(PenType pen, string letter) => Variants2.For(pen).First(v => v.Letter == letter).Look!;

    internal static string Numbers(PenLook look)
    {
        var o = JsonNode.Parse(JsonSerializer.Serialize(look, look.GetType(), Json))!.AsObject();
        o.Remove("Name"); o.Remove("Pen"); o.Remove("ForPen");
        // The sheet was drawn at Normal: the numbers for each quality are compared at Normal only, and
        // section 4 holds Fast and High to Normal's strength.
        foreach (var k in new[] { "Chunks", "Crumbs", "ChunkComp", "CrumbComp", "Dabs", "Bristles", "BodyComp", "BristleComp", "Flakes", "AlphaComp" })
            if (o[k] is JsonArray { Count: 3 } arr) o[k] = arr[1]!.DeepClone();
        return string.Join(",", o.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + (k.Value?.ToJsonString() ?? "null")));
    }

    /// <summary>The sheet's strokes as the app would have saved them: its own pen, its own render version.</summary>
    static List<PenStroke> AppScene(PenType sheetPen, PenType appPen, bool dark)
    {
        var list = Sheet2Builder.BuildScene(sheetPen, dark, out _);
        foreach (var s in list) { s.Pen = appPen; s.Rv = PenRenderVersion.LatestRv(appPen); }
        return list;
    }

    static void AppDraw(CanvasDrawingSession ds, CanvasDevice device, List<PenStroke> strokes, float zoom, PenQualityLevel q)
    {
        using var cache = new StrokeBitmapCache();
        foreach (var s in strokes) cache.WarmBake(device, s, Hex(s.Color), q, zoom);
        foreach (var s in strokes)
            cache.DrawCached(ds, device, s, Vector2.Zero, Hex(s.Color), 1f, q, zoom, isPanningOrZooming: false);
    }

    static void Whole(CanvasDrawingSession ds, CanvasDevice device, PenStroke s)
    {
        var L = (MarkerLook)PenLooks.Default(s.Pen)!;
        var c = Hex(s.Color);
        using var geo = StampRenderer.BuildMarkerRibbon(device, s, Vector2.Zero, 0, s.Points.Count - 1, PenQualityLevel.Normal, L);
        using var layer = ds.CreateLayer(StampRenderer.MarkerOpacity(s, c, 1f, L));
        if (L.EdgeSoftness > 0f)
        {
            using var cl = new CanvasCommandList(device);
            using (var cds = cl.CreateDrawingSession()) cds.FillGeometry(geo, c);
            using var blur = new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect { Source = cl, BlurAmount = L.EdgeSoftness * 0.85f };
            ds.DrawImage(blur);
            ds.FillGeometry(geo, Color.FromArgb(235, c.R, c.G, c.B));
        }
        else ds.FillGeometry(geo, c);
    }

    internal static byte[] Wet(CanvasDevice device, Color page, float zoom, PenStroke s)
    {
        using var wet = new WetStampBuffer();
        using var rt = new CanvasRenderTarget(device, (int)(420 * zoom), (int)(360 * zoom), 96f);
        var live = s.CloneWithPoints(new List<StrokePoint>());
        for (int i = 0; i < s.Points.Count; i += 4)
        {
            for (int j = i; j < Math.Min(s.Points.Count, i + 4); j++) live.Points.Add(s.Points[j]);
            using var ds = rt.CreateDrawingSession();
            ds.Clear(page);
            ds.Transform = Matrix3x2.CreateScale(zoom);
            wet.DrawIncremental(ds, device, live, Hex(s.Color), PenQualityLevel.Normal, zoom);
        }
        return rt.GetPixelBytes();
    }

    internal static byte[] Render(CanvasDevice device, Color page, float zoom, Action<CanvasDrawingSession> draw)
    {
        using var rt = new CanvasRenderTarget(device, (int)(420 * zoom), (int)(360 * zoom), 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(page);
            ds.Transform = Matrix3x2.CreateScale(zoom);
            draw(ds);
        }
        return rt.GetPixelBytes();
    }

    internal static void Compare(byte[] a, byte[] b, out double meanPct, out int max, out int over8, bool inkOnly = false, Color page = default)
    {
        long sum = 0; int n = 0; max = 0; over8 = 0;
        for (int i = 0; i < a.Length; i += 4)
        {
            int m = Math.Max(Math.Abs(a[i] - b[i]), Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2])));
            if (m > max) max = m;
            if (m > 8) over8++;
            if (inkOnly && Near(a, i, page) && Near(b, i, page)) continue;
            sum += m; n++;
        }
        meanPct = n == 0 ? 0 : sum / (double)n / 255.0 * 100.0;

        static bool Near(byte[] p, int i, Color c) =>
            Math.Abs(p[i] - c.B) <= 2 && Math.Abs(p[i + 1] - c.G) <= 2 && Math.Abs(p[i + 2] - c.R) <= 2;
    }

    internal static (double Ratio, double IoU) Strength(byte[] normal, byte[] other, bool dark)
    {
        double sa = 0, sb = 0; int inter = 0, union = 0;
        for (int i = 0; i < normal.Length; i += 4)
        {
            int a = dark ? normal[i] : 255 - normal[i], b = dark ? other[i] : 255 - other[i];
            sa += a; sb += b;
            bool ma = a > 8, mb = b > 8;
            if (ma && mb) inter++;
            if (ma || mb) union++;
        }
        return (sb / Math.Max(1, sa), inter / (double)Math.Max(1, union));
    }

    static void Timings(CanvasDevice device)
    {
        Console.WriteLine("=== 6. ONE FRAME WHILE DRAWING, by how long the stroke already is (ms, median) ===");
        using var target = new CanvasRenderTarget(device, 1600, 1000, 96f);
        foreach (var pick in Picks.Append((PenType.Marker, "Now", PenType.Marker, "old Marker")).Append((PenType.Pencil, "", PenType.Pencil, "Pencil (now)")))
        {
            var row = new List<string>();
            foreach (int len in new[] { 200, 1000, 3000, 8000 })
            {
                using var wet = new WetStampBuffer();
                var live = new PenStroke { Pen = pick.Item3, Rv = PenRenderVersion.LatestRv(pick.Item3), Seed = 7, Color = "#1E6BB8", Size = 10f };
                StrokePoint P(int i) => new(800 + 700 * MathF.Sin(i * 0.0213f), 500 + 420 * MathF.Sin(i * 0.0149f + 1f), 0.5f + 0.3f * MathF.Sin(i * 0.05f));
                for (int i = 0; i < len; i++) live.Points.Add(P(i));
                var col = Hex(live.Color);
                void Frame()
                {
                    using var ds = target.CreateDrawingSession();
                    ds.Clear(Colors.White);
                    if (PenRenderVersion.UsesStampEngine(live)) wet.DrawIncremental(ds, device, live, col, PenQualityLevel.Normal, 1f);
                    else LegacyStrokeRenderer.Draw(ds, device, live, Vector2.Zero, live.Points.Count, col, 1f);
                }
                Frame(); _ = target.GetPixelBytes(0, 0, 1, 1);
                var ms = new List<double>();
                for (int f = 0; f < 21; f++)
                {
                    for (int k = 0; k < 4; k++) live.Points.Add(P(live.Points.Count));
                    var sw = Stopwatch.StartNew();
                    Frame();
                    _ = target.GetPixelBytes(0, 0, 1, 1);
                    ms.Add(sw.Elapsed.TotalMilliseconds);
                }
                ms.Sort();
                row.Add($"{len} pts {ms[10]:F2}");
            }
            Console.WriteLine($"TIMING {pick.Item4,-12} {string.Join("   ", row)}");
        }

        Console.WriteLine("=== 7. A SETTLED PAGE AND THE FIRST PAN OVER IT, 60 strokes ===");
        foreach (var pick in Picks)
        {
            var strokes = new List<PenStroke>();
            for (int k = 0; k < 60; k++)
            {
                var pts = new List<StrokePoint>();
                float x0 = 60 + (k % 6) * 250, y0 = 50 + (k / 6) * 90;
                for (int i = 0; i <= 60; i++) pts.Add(new StrokePoint(x0 + i * 3.4f, y0 + 22 * MathF.Sin(i * 0.22f), 0.25f + 0.6f * MathF.Sin(i / 60f * MathF.PI)));
                strokes.Add(new PenStroke { Pen = pick.AppPen, Rv = 1, Seed = 500 + k, Color = "#1E6BB8", Size = 9f, Points = pts });
            }
            using var cache = new StrokeBitmapCache();
            var ms = new List<double>();
            for (int f = 0; f < 40; f++)
            {
                bool moving = f < 20;
                var sw = Stopwatch.StartNew();
                cache.BeginFrame(moving ? StrokeBitmapCache.PanBakeBudgetMs : StrokeBitmapCache.DefaultBakeBudgetMs,
                                 moving ? StrokeBitmapCache.PanMaxBakesPerFrame : StrokeBitmapCache.DefaultMaxBakesPerFrame);
                using (var ds = target.CreateDrawingSession())
                {
                    ds.Clear(Colors.White);
                    foreach (var s in strokes)
                        cache.DrawCached(ds, device, s, Vector2.Zero, Hex(s.Color), 1f, PenQualityLevel.Normal, 1f, moving);
                }
                _ = target.GetPixelBytes(0, 0, 1, 1);
                ms.Add(sw.Elapsed.TotalMilliseconds);
            }
            Console.WriteLine($"TIMING {pick.Title,-12} first frame {ms[0]:F1}, worst after it {ms.Skip(1).Max():F1}, last (all cached) {ms[^1]:F2} ms");
        }
    }

    static void Pictures(CanvasDevice device, string outDir)
    {
        Directory.CreateDirectory(outDir);
        using var big = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        foreach (var pick in Picks)
        {
            const int w = 840, h = 720, head = 60;
            using var rt = new CanvasRenderTarget(device, w, head + h * 2, 96f);
            using (var ds = rt.CreateDrawingSession())
            {
                ds.Clear(Color.FromArgb(255, 40, 40, 44));
                ds.DrawText(pick.Title, 20, 8, Colors.White, big);
                for (int c = 0; c < 2; c++)
                {
                    bool dark = c == 1;
                    using var page = new CanvasRenderTarget(device, w, h, 96f);
                    using (var pd = page.CreateDrawingSession())
                    {
                        pd.Clear(dark ? Color.FromArgb(255, 18, 18, 20) : Colors.White);
                        pd.Transform = Matrix3x2.CreateScale(2f);
                        AppDraw(pd, device, AppScene(pick.SheetPen, pick.AppPen, dark), 2f, PenQualityLevel.Normal);
                    }
                    ds.DrawImage(page, 0, head + c * h);
                }
            }
            string file = Path.Combine(outDir, pick.Title.Replace(" ", "") + ".png");
            rt.SaveAsync(file, CanvasBitmapFileFormat.Png).AsTask().GetAwaiter().GetResult();
            Console.WriteLine("picture " + file);
        }
    }

    internal static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16));
    }
}
