using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Quill.Controls;
using Quill.Models;
using Windows.UI;
using static Quill.Tools.PenLookSheet.Apply2Check;

namespace Quill.Tools.PenLookSheet;

/// <summary>
/// <c>--apply3-check [--timings]</c>: proves that the looks the owner picked from pick sheet 3 (CONCEPTS-REF 75)
/// are what the APP draws on the page, live, in previews and in files. As in <see cref="Apply2Check"/>, the app's
/// side never names a look, and the sheet's side uses the sheet's own records.
/// </summary>
internal static class Apply3Check
{
    internal static readonly (PenType SheetPen, string Letter, PenType AppPen, string Title)[] Picks =
    {
        (PenType.SpeedPen, "C", PenType.SpeedPen, "Speed Pen"),
        (PenType.FlowPen, "A", PenType.FlowPen, "Flow Pen"),
        (PenType.DipPen, "A", PenType.DipPen, "Dip Pen"),
        (PenType.Dotted, "A", PenType.Dotted, "Dotted"),
        (PenType.Dashed, "A", PenType.Dashed, "Dashed"),
        (PenType.Pencil1, "A", PenType.Pencil1, "Pencil 1"),
        (PenType.Pencil1, "B", PenType.Pencil2, "Pencil 2"),
        (PenType.GraphiteStick, "C", PenType.GraphiteStick, "Graphite Stick"),
        (PenType.Chalk, "B", PenType.Chalk, "Chalk"),
        (PenType.OilPastel, "B", PenType.OilPastel, "Oil Pastel"),
        (PenType.DryBrush, "A", PenType.DryBrush, "Dry Brush"),
        (PenType.Spatter, "A", PenType.Spatter, "Spatter"),
        (PenType.Hatch, "A", PenType.Hatch, "Hatch"),
        (PenType.Halftone, "A", PenType.Halftone, "Halftone"),
        (PenType.Ballpoint, "B", PenType.Ballpoint, "Ballpoint"),
    };

    static int _failures;
    static void Say(bool ok, string what)
    {
        if (!ok) _failures++;
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    }

    static bool Direct(PenType pen) => PenRenderVersion.IsLinePen(pen) || PenRenderVersion.IsPatternPen(pen);

    /// <summary>The page, as InkSurface.DrawStroke does it.</summary>
    static void Page(CanvasDrawingSession ds, CanvasDevice device, StrokeBitmapCache cache, PenStroke s, float zoom, PenQualityLevel q = PenQualityLevel.Normal, bool moving = false)
    {
        var c = Hex(s.Color);
        if (!PenRenderVersion.UsesStampEngine(s)) LegacyStrokeRenderer.Draw(ds, device, s, Vector2.Zero, s.Points.Count, c, 1f);
        else if (Direct(s.Pen)) StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, c, 1f, q);
        else cache.DrawCached(ds, device, s, Vector2.Zero, c, 1f, q, zoom, moving);
    }

    static List<PenStroke> App((PenType SheetPen, string Letter, PenType AppPen, string Title) pick, bool dark, bool plain = true)
    {
        var list = new List<PenStroke>();
        foreach (var (s, _) in Sheet3Builder.Scene(pick.SheetPen, dark, null))
        {
            if (s.Pen == pick.SheetPen) { s.Pen = pick.AppPen; s.Rv = PenRenderVersion.LatestRv(pick.AppPen); }
            else if (!plain) continue;
            list.Add(s);
        }
        return list;
    }

    public static int Run(CanvasDevice device, string[] args)
    {
        // Every version is built once, before anything is drawn (a copy of a grain already drawn keeps its picture).
        var sheet = Picks.ToDictionary(p => p.AppPen, p => Variants3.For(p.SheetPen).First(v => v.Letter == p.Letter).Look!);
        var darkPage = Color.FromArgb(255, 18, 18, 20);

        Console.WriteLine("=== 1. THE NUMBERS: app default == the sheet's version ===");
        foreach (var p in Picks)
        {
            var app = PenLooks.Default(p.AppPen);
            string a = Numbers(sheet[p.AppPen]), b = app == null ? "(none)" : Numbers(app);
            Say(a == b && app!.Pen == p.AppPen && app.Name == p.Letter, $"{p.Title}: every number equals {p.SheetPen} {p.Letter}" + (a == b ? "" : $"\n  sheet {a}\n  app   {b}"));
        }

        Console.WriteLine("=== 2. THE PAGE vs THE SHEET, whole scene ===");
        foreach (var p in Picks)
            foreach (bool dark in new[] { true, false })
                foreach (float zoom in new[] { 1f, 2f })
                {
                    var page = dark ? darkPage : Colors.White;
                    var look = sheet[p.AppPen];
                    var px1 = Render(device, page, zoom, ds =>
                    {
                        foreach (var (s, l) in Sheet3Builder.Scene(p.SheetPen, dark, look))
                            if (l == null) LegacyStrokeRenderer.Draw(ds, device, s, Vector2.Zero, s.Points.Count, Hex(s.Color), 1f);
                            else { s.Pen = p.AppPen; StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, Hex(s.Color), 1f, PenQualityLevel.Normal, l); }
                    });
                    using var cache = new StrokeBitmapCache();
                    var px2 = Render(device, page, zoom, ds => { foreach (var s in App(p, dark)) Page(ds, device, cache, s, zoom); });
                    Compare(px1, px2, out double mean, out int max, out int over8);
                    int inked = 0;
                    for (int i = 0; i < px2.Length; i += 4) if (Math.Abs(px2[i] - page.B) + Math.Abs(px2[i + 1] - page.G) + Math.Abs(px2[i + 2] - page.R) > 60) inked++;
                    Say(mean < 0.25 && over8 < px1.Length / 4 / 500 && inked > 400 * zoom * zoom, $"{p.Title} ({inked} px inked; {(dark ? "dark" : "white")}, {zoom:0}x): mean={mean:F4}%, max={max}, pixels over 8 levels={over8}");
                }

        Console.WriteLine("=== 3. LIVE vs SAVED (does the look change when the pen lifts?) ===");
        foreach (var p in Picks.Where(p => !Direct(p.AppPen)))
            foreach (float zoom in new[] { 1f, 2f })
            {
                double worst = 0; int worstMax = 0;
                foreach (bool dark in new[] { true, false })
                    foreach (var s in App(p, dark, plain: false))
                    {
                        var page = dark ? darkPage : Colors.White;
                        using var cache = new StrokeBitmapCache();
                        var saved = Render(device, page, zoom, ds => Page(ds, device, cache, s, zoom));
                        Compare(saved, Wet(device, page, zoom, s), out double mean, out int max, out _, inkOnly: true, page: page);
                        worst = Math.Max(worst, mean); worstMax = Math.Max(worstMax, max);
                    }
                Say(worst < 1.0, $"{p.Title} ({zoom:0}x): worst mean over inked pixels={worst:F3}%, max={worstMax}");
            }

        Console.WriteLine("=== 3b. ON A SCREEN AT 200%: fresh ink vs settled ink, baked at the page's size and at the screen's ===");
        foreach (var p in Picks.Where(p => p.AppPen is PenType.Ballpoint or PenType.Pencil1 or PenType.Pencil2))
        {
            double Off(float scale)
            {
                double worst = 0;
                foreach (var s in App(p, false, plain: false))
                {
                    byte[] Shot(Action<CanvasDrawingSession> draw)
                    {
                        using var rt = new CanvasRenderTarget(device, 420, 360, 192f);
                        using (var ds = rt.CreateDrawingSession()) { ds.Clear(Colors.White); draw(ds); }
                        return rt.GetPixelBytes();
                    }
                    using var cache = new StrokeBitmapCache { DisplayScale = scale };
                    using var wet = new WetStampBuffer { DisplayScale = scale };
                    var fresh = Shot(ds => wet.DrawIncremental(ds, device, s, Hex(s.Color), PenQualityLevel.Normal, 1f));
                    Compare(fresh, Shot(ds => Page(ds, device, cache, s, 1f)), out double mean, out _, out _, inkOnly: true, page: Colors.White);
                    worst = Math.Max(worst, mean);
                }
                return worst;
            }
            double plain = Off(1f), sharp = Off(2f);
            Say(sharp < 3.0 && sharp < plain, $"{p.Title}: difference over inked pixels {plain:F2}% before, {sharp:F2}% now");
        }

        Console.WriteLine("=== 4. FAST / NORMAL / HIGH keep the look ===");
        foreach (var p in Picks)
            foreach (bool dark in new[] { true, false })
            {
                var page = dark ? Colors.Black : Colors.White;
                var strokes = App(p, dark, plain: false);
                foreach (var s in strokes) s.Color = dark ? "#FFFFFF" : "#000000";
                byte[] At(PenQualityLevel q) { using var cache = new StrokeBitmapCache(); return Render(device, page, 1f, ds => { foreach (var s in strokes) Page(ds, device, cache, s, 1f, q); }); }
                var n = At(PenQualityLevel.Normal);
                var (fr, fi) = Strength(n, At(PenQualityLevel.Fast), dark);
                var (hr, hi) = Strength(n, At(PenQualityLevel.High), dark);
                Say(fr is > 0.90 and < 1.10 && hr is > 0.90 and < 1.10 && fi > 0.75 && hi > 0.75, $"{p.Title} ({(dark ? "dark" : "white")}): ink Fast/Normal={fr:F3}, High/Normal={hr:F3}; same shape Fast={fi:F3}, High={hi:F3}");
            }

        Console.WriteLine("=== 5. PREVIEW WIDTH: what MaxStampWidth promises vs what is drawn ===");
        foreach (var p in Picks)
            foreach (float pr in new[] { 0.3f, 0.6f, 1.0f })
            {
                const float size = 12f;
                var pts = new List<StrokePoint>();
                for (int i = 0; i <= 240; i++) pts.Add(new StrokePoint(70 + i, 90, pr));
                var s = new PenStroke { Pen = p.AppPen, Rv = 1, Seed = 99, Color = "#000000", Size = size, Points = pts };
                var px = Render(device, Colors.White, 1f, ds => StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, pts.Count, Colors.Black, 1f, PenQualityLevel.High));
                var hs = new List<int>();
                int darkest = 0;
                for (int i = 0; i < px.Length; i += 4) darkest = Math.Max(darkest, 255 - px[i + 1]);
                // columns in groups as wide as a repeat of the pattern or the dashes, so that a gap does not count as thin
                int group = Direct(p.AppPen) || p.AppPen == PenType.Spatter ? 90 : 1;
                for (int x = 110; x + group <= 290; x += group)
                {
                    int lo = 9999, hiY = -1;
                    for (int xx = x; xx < x + group; xx++)
                        for (int y = 0; y < 360; y++)
                            if (255 - px[(y * 420 + xx) * 4 + 1] >= darkest / 3) { lo = Math.Min(lo, y); hiY = Math.Max(hiY, y); }
                    if (hiY >= 0) hs.Add(hiY - lo + 1);
                }
                hs.Sort();
                float drawn = hs.Count > 0 ? hs[hs.Count / 2] : 0, says = PenRenderVersion.MaxStampWidth(s);
                Say(says > drawn * 0.70f && says < drawn * 1.45f, $"{p.Title} size {size} pressure {pr:F1}: drawn {drawn:F0}, promised {says:F1}");
            }

        Console.WriteLine("=== 6. THE HAND: pointed ends live and saved, speed at any zoom ===");
        Hands(device);

        Console.WriteLine("=== 7. FILES: line pens as vector lines, the rest as pictures ===");
        Files(device, darkPage);

        Console.WriteLine("=== 7b. BALLPOINT ONLY PALES: no gap at any size and pressure, on a sharp screen ===");
        Whole(device);

        if (args.Contains("--timings")) Timings3(device);
        Console.WriteLine(_failures == 0 ? "\nALL APPLY-3 CHECKS PASSED" : $"\n{_failures} APPLY-3 CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Follows a stroke at 200% and asks at every pixel along it how dark it is at its darkest across its width.
    /// Returns the weakest spot as a share of the stroke's own middle value.</summary>
    static double Weakest(CanvasDevice device, PenStroke s, bool cached)
    {
        const float scale = 2f;
        using var rt = new CanvasRenderTarget(device, 240, 40, 96f * scale);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            if (cached)
            {
                using var cache = new StrokeBitmapCache { DisplayScale = scale };
                cache.BeginFrame(10_000, 100);
                cache.DrawCached(ds, device, s, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, false);
                ds.Flush();
            }
            else StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, Colors.Black, 1f, PenQualityLevel.Normal);
        }
        var px = rt.GetPixelBytes();
        int w = (int)rt.SizeInPixels.Width, h = (int)rt.SizeInPixels.Height;
        var peak = new List<double>();
        for (int x = (int)(14 * scale); x < (int)(226 * scale); x++)
        {
            double best = 0;
            for (int y = 0; y < h; y++) best = Math.Max(best, (255 - px[(y * w + x) * 4 + 1]) / 255.0);
            peak.Add(best);
        }
        var order = peak.OrderBy(v => v).ToList();
        return order[0] / Math.Max(1e-6, order[order.Count / 2]);
    }

    static void Whole(CanvasDevice device)
    {
        foreach (float size in new[] { 1f, 2f, 3.4f, 5f })
        {
            var row = new List<string>(); double worst = 1;
            foreach (float pr in new[] { 0.05f, 0.15f, 0.35f, 1f })
            {
                double least = 1;
                for (int seed = 0; seed < 4; seed++)
                {
                    var pts = new List<StrokePoint>();
                    for (int i = 0; i <= 220; i++) pts.Add(new StrokePoint(10 + i, 20 + 6 * MathF.Sin(i * 0.05f), pr));
                    var s = new PenStroke { Pen = PenType.Ballpoint, Rv = 1, Seed = 77 + seed * 1013, Color = "#000000", Size = size, Points = pts };
                    least = Math.Min(least, Math.Min(Weakest(device, s, false), Weakest(device, s, true)));
                }
                worst = Math.Min(worst, least);
                row.Add($"{pr:0.00}: {least * 100:F0}%");
            }
            Say(worst >= 0.4, $"Ballpoint size {size:0.0}: weakest spot against its middle, by pressure: {string.Join(", ", row)} (at least 40%, a gap is 0)");
        }
    }

    static void Hands(CanvasDevice device)
    {
        // Dip Pen: the last live picture is the saved one, and what the shaper says it changed is all that changed.
        var shaper = new StrokeDynamics.Shaper();
        const float size = 6f;
        StrokePoint At(int i) => new(40 + i * 1.1f, 100 + 40 * MathF.Sin(i * 0.05f), 0.35f + 0.3f * MathF.Sin(i * 0.11f));
        var pts = new List<StrokePoint> { At(0) };
        pts[0].Pressure = shaper.Begin(PenType.DipPen, pts[0].X, pts[0].Y, pts[0].Pressure, 0);
        bool told = true;
        for (int i = 1; i < 300; i++)
        {
            var before = pts.ConvertAll(p => p.Pressure);
            var next = At(i);
            next.Pressure = shaper.Next(next.X, next.Y, next.Pressure, (ulong)i * 4000, 1f);
            pts.Add(next);
            int from = shaper.Shape(pts, size);
            for (int k = 0; k < Math.Min(from, before.Count); k++) if (pts[k].Pressure != before[k]) told = false;
        }
        var live = pts.ConvertAll(p => p.Pressure);
        shaper.Unshape(pts);
        bool raw = Enumerable.Range(0, 300).All(i => pts[i].Pressure == At(i).Pressure);
        var hand = shaper.Finish(pts, size);
        double worst = Enumerable.Range(0, 300).Max(i => Math.Abs(live[i] - pts[i].Pressure));
        Say(told, "Dip Pen: every point that changed while drawing is reported for repaint");
        Say(raw && hand!.Count == 300 && worst < 1e-6, $"Dip Pen: saved stroke equals the live one (largest pressure difference {worst:E1}), and the hand's own pressures are kept for a resumed stroke");
        Say(pts[0].Pressure < 0.06f && pts[^1].Pressure < 0.06f && pts.Max(p => p.Pressure) > 0.6f, "Dip Pen: both ends run to a point");

        // Speed and Flow Pen: the same movement of the hand gives the same line at any zoom, and time that stands still breaks nothing.
        foreach (var pen in new[] { PenType.SpeedPen, PenType.FlowPen })
        {
            float End(float zoom, float pace)
            {
                var s = new StrokeDynamics.Shaper();
                s.Begin(pen, 0, 0, 0.5f, 1000);
                float p = 0;
                for (int i = 1; i <= 200; i++) p = s.Next(i * 4 * pace / zoom, 0, 0.5f, 1000 + (ulong)i * 4000, zoom);
                return p;
            }
            bool zoomOk = Math.Abs(End(1f, 0.5f) - End(4f, 0.5f)) < 0.01f;
            float slow = End(1f, 0.1f), fast = End(1f, 4f);
            Say(zoomOk && (pen == PenType.SpeedPen ? slow > 0.75f && fast < 0.2f : slow < 0.25f && fast > 0.8f), $"{pen}: slow gives {slow:F2}, fast {fast:F2}, and zoom changes nothing");
            var still = new StrokeDynamics.Shaper();
            still.Begin(pen, 0, 0, 0.5f, 5000);
            bool sane = true;
            foreach (var (x, t) in new[] { (5f, 5000UL), (9f, 4000UL), (12f, 0UL), (13f, 9000UL), (13f, 9000UL), (500f, 9001UL) })
            {
                float p = still.Next(x, 0, 0.5f, t, 1f);
                if (!float.IsFinite(p) || p < 0.03f || p > 1f) sane = false;
            }
            Say(sane, $"{pen}: a clock that stands still or runs back gives no wild width");
        }
        // Pens that follow the hand pass through untouched
        var pass = new StrokeDynamics.Shaper();
        var same = new List<StrokePoint> { new(0, 0, pass.Begin(PenType.Standard, 0, 0, 0.42f, 1)), new(9, 0, pass.Next(9, 0, 0.77f, 2, 1f)) };
        int shaped = pass.Shape(same, 5f); pass.Unshape(same);
        Say(same[0].Pressure == 0.42f && same[1].Pressure == 0.77f && shaped == 2 && pass.Finish(same, 5f) == null, "Every other pen keeps the hand's pressure as it was");
    }

    static void Files(CanvasDevice device, Color darkPage)
    {
        foreach (var p in Picks)
            foreach (bool dark in new[] { true, false })
            {
                var page = dark ? darkPage : Colors.White;
                var strokes = App(p, dark, plain: false);
                using var cache = new StrokeBitmapCache();
                var onPage = Render(device, page, 2f, ds => { foreach (var s in strokes) Page(ds, device, cache, s, 2f); });
                int paths = 0;
                var inFile = Render(device, page, 2f, ds =>
                {
                    foreach (var s in strokes)
                    {
                        if (PenLooks.Default(s.Pen) is LineLook line)
                        {
                            foreach (var path in ShapePens.ExportPaths(s, line, 1f))
                            {
                                paths++;
                                using var pb = new Microsoft.Graphics.Canvas.Geometry.CanvasPathBuilder(device);
                                pb.BeginFigure(path.Points[0].X, path.Points[0].Y);
                                foreach (var (x, y) in path.Points.Skip(1)) pb.AddLine(x, y);
                                pb.EndFigure(Microsoft.Graphics.Canvas.Geometry.CanvasFigureLoop.Open);
                                using var geo = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreatePath(pb);
                                ds.DrawGeometry(geo, Hex(path.Color), path.Width, LegacyStrokeRenderer.RoundStyle);
                            }
                            continue;
                        }
                        var img = StampRenderer.RenderExportImage(device, s, Hex(s.Color), 1f, PenQualityLevel.Normal, 2f)!;
                        var px = (byte[])img.Bgra8.Clone();
                        for (int i = 0; i < px.Length; i += 4) for (int k = 0; k < 3; k++) px[i + k] = (byte)((px[i + k] * px[i + 3] + 127) / 255);
                        using var bmp = CanvasBitmap.CreateFromBytes(device, px, img.PixW, img.PixH, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
                        ds.DrawImage(bmp, new Windows.Foundation.Rect(img.X, img.Y, img.W, img.H));
                    }
                });
                double a = 0, b = 0;
                for (int i = 0; i < onPage.Length; i += 4)
                    for (int k = 0; k < 3; k++)
                    {
                        int bg = k == 0 ? page.B : k == 1 ? page.G : page.R;
                        a += Math.Abs(onPage[i + k] - bg); b += Math.Abs(inFile[i + k] - bg);
                    }
                Compare(onPage, inFile, out double mean, out int max, out _, inkOnly: true, page: page);
                double ratio = b / Math.Max(1, a);
                // A picture's pixels need not line up with the page's, so it is held to its strength; lines are held to their shape too.
                bool vector = PenRenderVersion.IsLinePen(p.AppPen);
                Say(ratio is > 0.98 and < 1.02 && (!vector || mean < 2.0) || p.AppPen == PenType.Dotted && ratio < 1.03 && mean < 2.5, $"{p.Title} ({(dark ? "dark" : "white")}): strength in the file {ratio:F3}, difference over inked pixels {mean:F2}%, max {max}" + (vector ? $", {paths} paths for {strokes.Count} strokes" : ""));
            }
    }

    static void Timings3(CanvasDevice device)
    {
        static double Median(List<double> v) { v.Sort(); return v[v.Count / 2]; }
        using var target = new CanvasRenderTarget(device, 1600, 1000, 96f);
        StrokePoint P(int i) => new(800 + 700 * MathF.Sin(i * 0.0213f), 500 + 420 * MathF.Sin(i * 0.0149f + 1f), 0.5f + 0.3f * MathF.Sin(i * 0.05f));
        var all = Picks.Select(p => (p.AppPen, p.Title, Rv: 1)).Append((PenType.Ballpoint, "old Ballpoint", 0)).Append((PenType.Standard, "Pen", 0)).ToArray();

        Console.WriteLine("=== 8. ONE FRAME WHILE DRAWING, by how long the stroke already is (ms, median) ===");
        foreach (var (pen, title, rv) in all)
            foreach (float op in Direct(pen) ? new[] { 1f, 0.5f } : new[] { 1f })
            {
                var row = new List<string>();
                double at1000 = 0;
                foreach (int len in new[] { 200, 1000, 3000, 8000 })
                {
                    using var wet = new WetStampBuffer();
                    var live = new PenStroke { Pen = pen, Rv = rv, Seed = 7, Color = "#1E6BB8", Size = 8f, Opacity = op < 1f ? op : null };
                    for (int i = 0; i < len; i++) live.Points.Add(P(i));
                    var ms = new List<double>();
                    for (int f = 0; f < 22; f++)
                    {
                        for (int k = 0; k < 4; k++) live.Points.Add(P(live.Points.Count));
                        var sw = Stopwatch.StartNew();
                        using (var ds = target.CreateDrawingSession())
                        {
                            ds.Clear(Colors.White);
                            if (rv > 0 && !Direct(pen)) wet.DrawIncremental(ds, device, live, Hex(live.Color), PenQualityLevel.Normal, 1f);
                            else if (rv > 0) StampRenderer.DrawDirect(ds, device, live, Vector2.Zero, live.Points.Count, Hex(live.Color), 1f, PenQualityLevel.Normal);
                            else LegacyStrokeRenderer.Draw(ds, device, live, Vector2.Zero, live.Points.Count, Hex(live.Color), 1f);
                        }
                        _ = target.GetPixelBytes(0, 0, 1, 1);
                        if (f > 0) ms.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    double m = Median(ms);
                    if (len == 1000) at1000 = m;
                    row.Add($"{len} pts {m:F2}");
                }
                Say(at1000 <= 8.3, $"TIMING {title + (op < 1f ? " at 50%" : ""),-22} {string.Join("   ", row)}");
            }

        Console.WriteLine("=== 9. A FULL PAGE: the first pan over it, then settled (ms) ===");
        // The line and pattern pens are drawn every time, like today's Pen, so that Pen is what they are held to.
        var penNow = new Dictionary<bool, double>();
        foreach (var (pen, title, rv) in all.Reverse())
            foreach (bool writing in new[] { false, true })
            {
                var strokes = new List<PenStroke>();
                int count = writing ? 400 : 60;
                for (int k = 0; k < count; k++)
                {
                    var pts = new List<StrokePoint>();
                    float x0 = writing ? 40 + k % 25 * 60 : 60 + k % 6 * 250, y0 = writing ? 40 + k / 25 * 58 : 50 + k / 6 * 90;
                    int n = writing ? 36 : 60;
                    for (int i = 0; i <= n; i++)
                        pts.Add(writing ? new StrokePoint(x0 + i * 1.3f, y0 + 12 * MathF.Sin(i * 0.5f), 0.3f + 0.4f * MathF.Sin(i * 0.4f) * MathF.Sin(i * 0.4f))
                                        : new StrokePoint(x0 + i * 3.4f, y0 + 22 * MathF.Sin(i * 0.22f), 0.25f + 0.6f * MathF.Sin(i / 60f * MathF.PI)));
                    strokes.Add(new PenStroke { Pen = pen, Rv = rv, Seed = rv > 0 ? 500 + k : 0, Color = "#1E6BB8", Size = writing ? 2.4f : 9f, Points = pts });
                }
                using var cache = new StrokeBitmapCache { DisplayScale = 2f };
                var ms = new List<double>();
                int settledAt = -1;
                for (int f = 0; f < 260; f++)
                {
                    bool moving = f < 20;
                    var sw = Stopwatch.StartNew();
                    cache.BeginFrame(moving ? StrokeBitmapCache.PanBakeBudgetMs : StrokeBitmapCache.DefaultBakeBudgetMs,
                                     moving ? StrokeBitmapCache.PanMaxBakesPerFrame : StrokeBitmapCache.DefaultMaxBakesPerFrame);
                    using (var ds = target.CreateDrawingSession())
                    {
                        ds.Clear(Colors.White);
                        foreach (var s in strokes) Page(ds, device, cache, s, 1f, moving: moving);
                    }
                    _ = target.GetPixelBytes(0, 0, 1, 1);
                    ms.Add(sw.Elapsed.TotalMilliseconds);
                    if (!moving && !cache.HasPendingBakes) { if (settledAt < 0) settledAt = f; else if (f > settledAt + 8) break; }
                }
                double settled = Median(ms.Skip(ms.Count - 7).ToList());
                if (pen == PenType.Standard) penNow[writing] = settled;
                bool kept = rv > 0 && !Direct(pen);
                Say(settled <= (kept ? 8.3 : Math.Max(8.3, penNow[writing] * 1.35)), $"TIMING {title,-16} {count,3} {(writing ? "letters" : "strokes")}: first {ms[0]:F1}, worst after it {ms.Skip(1).Max():F1}, all baked after {settledAt} frames, settled {settled:F2}, {cache.CurrentBytes / 1048576.0:F0} MB");
            }
    }
}
