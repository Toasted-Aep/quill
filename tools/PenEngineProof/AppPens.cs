using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Quill.Controls;
using Quill.Helpers;
using Quill.Models;
using Windows.UI;
using static QuillProof.SourcePins;

/// <summary>CONCEPTS-REF 75: the pens after Concepts, Krita and Adobe Fresco, and the new Ballpoint, through the
/// app's own route. Nothing here names a look, so what is measured is what the page gets.</summary>
static class AppPens
{
    static readonly PenType[] New = Enum.GetValues<PenType>().Where(p => p >= PenType.SpeedPen).ToArray();
    static readonly PenType[] All = New.Append(PenType.Ballpoint).ToArray();
    static bool Shapes(PenType p) => PenRenderVersion.IsLinePen(p) || PenRenderVersion.IsPatternPen(p);
    static float SizeOf(PenType p) => PenRenderVersion.IsLinePen(p) || p is PenType.Pencil1 or PenType.Pencil2 or PenType.Ballpoint ? 4f : 9f;

    static List<StrokePoint> Wave(int n = 121)
    {
        var pts = new List<StrokePoint>();
        for (int i = 0; i < n; i++) { float t = i / (float)(n - 1); pts.Add(new StrokePoint(40f + t * 260f, 90f + 34f * MathF.Sin(t * 9f), 0.10f + 0.88f * t)); }
        return pts;
    }

    static PenStroke Stroke(PenType pen, List<StrokePoint> pts, float? opacity = null, string color = "#1E6BB8") =>
        new() { Pen = pen, Rv = PenRenderVersion.LatestRv(pen), Seed = 75000 + (int)pen, Color = color, Size = SizeOf(pen), Opacity = opacity, Points = pts };

    static byte[] Shot(CanvasDevice device, Color page, Action<CanvasDrawingSession> draw)
    {
        using var rt = new CanvasRenderTarget(device, 340, 180, 96f);
        using (var ds = rt.CreateDrawingSession()) { ds.Clear(page); draw(ds); }
        return rt.GetPixelBytes();
    }

    static void Diff(byte[] a, byte[] b, out double meanPct, out int over8)
    {
        long sum = 0; over8 = 0;
        for (int i = 0; i < a.Length; i++) { int d = Math.Abs(a[i] - b[i]); sum += d; if (d > 8) over8++; }
        meanPct = sum / (double)a.Length / 255.0 * 100.0;
    }

    static double Ink(byte[] px, int bg)
    {
        double s = 0;
        for (int i = 0; i < px.Length; i++) if (i % 4 != 3) s += Math.Abs(px[i] - bg);
        return s;
    }

    public static List<(string Label, bool Ok, string Detail)> Run(CanvasDevice device, string inkCode)
    {
        var res = new List<(string, bool, string)>();
        void Check(string label, bool ok, string detail = "") => res.Add((label, ok, detail));

        // (a) the owner's picks of 2026-12-24
        var picks = new Dictionary<PenType, string>
        {
            [PenType.SpeedPen] = "C", [PenType.FlowPen] = "A", [PenType.DipPen] = "A", [PenType.Dotted] = "A", [PenType.Dashed] = "A",
            [PenType.Pencil1] = "A", [PenType.Pencil2] = "B", [PenType.GraphiteStick] = "C", [PenType.Chalk] = "B", [PenType.OilPastel] = "B",
            [PenType.DryBrush] = "A", [PenType.Spatter] = "A", [PenType.Hatch] = "A", [PenType.Halftone] = "A", [PenType.Ballpoint] = "B",
        };
        Check("75: every new pen and the new Ballpoint draw the look picked from sheet 3, and new strokes are saved with it (Rv = 1)",
              picks.Count == All.Length && All.All(p => PenLooks.Default(p) is { } l && l.Pen == p && l.Name == picks[p] && l.StraightTint && PenRenderVersion.LatestRv(p) == 1));

        var grouped = PenGroups.All.SelectMany(g => g.Pens).ToList();
        Check("75: the Brushes window's groups hold every pen but Oil, each exactly once",
              grouped.Count == grouped.Distinct().Count() && grouped.ToHashSet().SetEquals(Enum.GetValues<PenType>().Where(p => p != PenType.Oil)) && PenGroups.All.Count == 5,
              $"{grouped.Count} pens in {PenGroups.All.Count} groups");
        Check("75: a broad pen taken up for the first time starts wide enough to show what it is, a line pen at the size in use",
              PenGroups.FirstSize(PenType.Chalk, 2.5f) >= 6f && PenGroups.FirstSize(PenType.Hatch, 2.5f) >= 6f && PenGroups.FirstSize(PenType.Chalk, 20f) == 20f && PenGroups.FirstSize(PenType.DipPen, 2.5f) == 2.5f);

        // (b) page = export route = live stroke = picture in a file, on black and on white
        {
            bool cacheOk = true, wetOk = true, fileOk = true, inkOk = true;
            var log = new List<string>(); var files = new List<string>();
            foreach (var pen in All)
                foreach (bool dark in new[] { true, false })
                {
                    var page = dark ? Colors.Black : Colors.White;
                    var st = Stroke(pen, Wave());
                    var ink = ColorUtil.Parse(st.Color);
                    var direct = Shot(device, page, ds => StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, ink, 1f, PenQualityLevel.Normal));
                    int bg = dark ? 0 : 255;
                    double strength = Ink(direct, bg);
                    if (strength < 40000) { inkOk = false; log.Add($"{pen} is empty"); }
                    double m1 = 0, m2 = 0; int o1 = 0, o2 = 0;
                    if (!Shapes(pen))
                    {
                        using var cache = new StrokeBitmapCache();
                        cache.WarmBake(device, st, ink, PenQualityLevel.Normal, 1f);
                        var baked = Shot(device, page, ds => cache.DrawCached(ds, device, st, Vector2.Zero, ink, 1f, PenQualityLevel.Normal, 1f, false));
                        using var wet = new WetStampBuffer();
                        var live = st.CloneWithPoints(new List<StrokePoint>());
                        byte[] lifted = direct;
                        for (int i = 0; i < st.Points.Count; i += 5)
                        {
                            live.Points.AddRange(st.Points.Skip(i).Take(5));
                            lifted = Shot(device, page, ds => wet.DrawIncremental(ds, device, live, ink, PenQualityLevel.Normal, 1f));
                        }
                        Diff(direct, baked, out m1, out o1);
                        Diff(baked, lifted, out m2, out o2);
                        if (m1 >= 0.10 || o1 > 12) cacheOk = false;
                        if (m2 >= 0.10 || o2 > 12) wetOk = false;
                        log.Add($"{pen}/{(dark ? "B" : "W")}:{m1:F3}%/{o1},{m2:F3}%/{o2}");
                    }
                    if (StampRenderer.RenderExportImage(device, st, ink, 1f, PenQualityLevel.Normal, 1f) is not { } img) { fileOk = false; continue; }
                    double inFile = 0;
                    for (int i = 0; i < img.Bgra8.Length; i++) if (i % 4 != 3) inFile += Math.Abs(img.Bgra8[i] - bg) * img.Bgra8[i - i % 4 + 3] / 255.0;
                    double ratio = inFile / Math.Max(1, strength);
                    if (ratio is < 0.97 or > 1.03) fileOk = false;
                    files.Add($"{pen}/{(dark ? "B" : "W")}={ratio:F3}");
                }
            Check("75: every pen leaves a mark on a black and on a white page", inkOk, string.Join(" ", log.Where(l => l.Contains("empty"))));
            Check("75: saved page and direct route (exports, print, thumbnails) are the same picture (mean < 0.1%, at most 12 channel values over 8 levels)", cacheOk, string.Join(" ", log));
            Check("75: the live stroke is the saved stroke (same limits)", wetOk, string.Join(" ", log));
            Check("75: a stroke's picture in a file is as strong as the page (within 3%)", fileOk, string.Join(" ", files));
        }

        // (c) quality keeps the strength; line and pattern pens and Spatter keep the very picture
        {
            bool ok = true; var log = new List<string>();
            foreach (var pen in All)
            {
                var st = Stroke(pen, Wave(), color: "#000000");
                byte[] At(PenQualityLevel q) => Shot(device, Colors.White, ds => StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, Colors.Black, 1f, q));
                double n = Ink(At(PenQualityLevel.Normal), 255), f = Ink(At(PenQualityLevel.Fast), 255) / n, h = Ink(At(PenQualityLevel.High), 255) / n;
                bool exact = Shapes(pen) || pen == PenType.Spatter;
                if (exact ? f != 1 || h != 1 : f is < 0.90 or > 1.10 || h is < 0.90 or > 1.10) ok = false;
                log.Add($"{pen}(F={f:F3},H={h:F3})");
            }
            Check("75: Fast and High keep Normal's strength within 10%, and the lines, patterns and drops exactly", ok, string.Join(" ", log));
        }

        // (d) on a sharp screen a thin pen is made at the screen's size, live and saved
        {
            bool ok = true; var log = new List<string>();
            foreach (var pen in new[] { PenType.Ballpoint, PenType.Pencil1, PenType.Pencil2, PenType.Chalk })
            {
                var st = Stroke(pen, Wave());
                var ink = ColorUtil.Parse(st.Color);
                byte[] Screen(Action<CanvasDrawingSession> draw)
                {
                    using var rt = new CanvasRenderTarget(device, 340, 180, 192f);
                    using (var ds = rt.CreateDrawingSession()) { ds.Clear(Colors.White); draw(ds); }
                    return rt.GetPixelBytes();
                }
                using var cache = new StrokeBitmapCache { DisplayScale = 2f };
                using var wet = new WetStampBuffer { DisplayScale = 2f };
                var direct = Screen(ds => StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, ink, 1f, PenQualityLevel.Normal));
                var saved = Screen(ds => cache.DrawCached(ds, device, st, Vector2.Zero, ink, 1f, PenQualityLevel.Normal, 1f, false));
                var live = Screen(ds => wet.DrawIncremental(ds, device, st, ink, PenQualityLevel.Normal, 1f));
                Diff(direct, saved, out double m1, out _); Diff(saved, live, out double m2, out _);
                bool fine = pen != PenType.Chalk;
                if (fine && (m1 > 0.06 || m2 > 0.06) || wet.BakeScale != (fine ? 2f : 1f)) ok = false;
                log.Add($"{pen}: saved vs drawn {m1:F3}%, live vs saved {m2:F3}%, made at {wet.BakeScale}x");
            }
            using var longCache = new StrokeBitmapCache { DisplayScale = 3f };
            var far = Stroke(PenType.Ballpoint, new List<StrokePoint> { new(0, 0, 0.5f), new(1200, 900, 0.5f) });
            longCache.WarmBake(device, far, Colors.Black, PenQualityLevel.Normal, 1f);
            Check("75: at 200% the Ballpoint and the two pencils are as sharp saved and live as drawn outright, and one long line cannot fill the cache",
                  ok && longCache.CurrentBytes < 8 * 1024 * 1024, string.Join("; ", log) + $"; long line {longCache.CurrentBytes / 1024} KB");
        }

        // (e) see-through lines do not darken where their pieces or the stroke itself overlap
        {
            bool ok = true; var log = new List<string>();
            foreach (var pen in New.Where(Shapes))
            {
                var pts = new List<StrokePoint>();
                for (int i = 0; i <= 200; i++) { float t = i / 200f * MathF.Tau; pts.Add(new StrokePoint(170 + 110 * MathF.Sin(t), 90 + 60 * MathF.Sin(2 * t), 0.6f)); }
                var solid = Shot(device, Colors.White, ds => StampRenderer.DrawDirect(ds, device, Stroke(pen, pts, color: "#000000"), Vector2.Zero, pts.Count, Colors.Black, 1f, PenQualityLevel.Normal));
                var half = Shot(device, Colors.White, ds => StampRenderer.DrawDirect(ds, device, Stroke(pen, pts, 0.5f, "#000000"), Vector2.Zero, pts.Count, Colors.Black, 1f, PenQualityLevel.Normal));
                int bad = 0;
                for (int i = 0; i < solid.Length; i += 4) if (Math.Abs(half[i] - (255 - (255 - solid[i]) * 0.5)) > 4) bad++;
                if (bad > 12) ok = false;
                log.Add($"{pen}={bad}");
            }
            Check("75: a line or pattern pen at 50% is 50% everywhere, also where the stroke crosses itself", ok, string.Join(" ", log));
        }

        // (f) dots and dashes keep their places when part of the stroke is erased; vector files carry the same marks
        {
            var pts = new List<StrokePoint>();
            for (int i = 0; i <= 150; i++) pts.Add(new StrokePoint(20 + i * 2f, 60, 0.5f));
            bool ok = true; var log = new List<string>();
            foreach (var pen in new[] { PenType.Dotted, PenType.Dashed })
            {
                var st = Stroke(pen, pts);
                var L = (LineLook)PenLooks.Default(pen)!;
                var whole = ShapePens.Pieces(st, pts.Count, L).ToList();
                var parts = StrokeFragmenter.Split(st, EraserStyle.HardMask, new Vector2(150, 40), new Vector2(150, 80), 9f)!;
                var left = parts.SelectMany(p => ShapePens.Pieces(p, p.Points.Count, L)).ToList();
                bool kept = parts.Count == 2 && left.Count > whole.Count / 2 && left.All(q =>
                    whole.Any(w => q.A.X >= w.A.X - 0.05f && q.B.X <= w.B.X + 0.05f && Math.Abs(q.Width - w.Width) < 1e-4));
                var paths = ShapePens.ExportPaths(st, L, 1f);
                float covered = paths.Sum(p => p.Points[^1].X - p.Points[0].X), drawn = whole.Sum(p => p.B.X - p.A.X);
                bool same = pen == PenType.Dotted ? paths.Count == whole.Count : Math.Abs(covered - drawn) < 0.5f && paths.Count is > 5 and < 40;
                if (!kept || !same) ok = false;
                log.Add($"{pen}: {whole.Count} pieces, {left.Count} after erasing, {paths.Count} paths");
            }
            Check("75: dots and dashes stay where they were when part of the stroke is erased, and a vector file holds the same ones", ok, string.Join("; ", log));

            var soft = Stroke(PenType.SpeedPen, pts.ConvertAll(p => new StrokePoint(p.X, p.Y, 0.03f)));
            var softened = StrokeFragmenter.Split(soft, EraserStyle.SoftMask, new Vector2(150, 40), new Vector2(150, 80), 9f)!;
            Check("75: a soft eraser never makes a thin line wide (a kept pressure of 0.01 or less would read as unknown)",
                  softened.All(f => f.Points.All(p => p.Pressure > 0.01f && p.Pressure <= 0.031f)));

            var rect = new List<(float X, float Y)> { (0, 0), (100, 0), (100, 60), (0, 60) };
            int dots = ShapePens.BreakOutline(rect, true, PenType.Dotted, 4f).Count(), dashes = ShapePens.BreakOutline(rect, true, PenType.Dashed, 4f).Count();
            bool outlines = Enum.GetValues<PenType>().All(p => (ShapePens.OutlineStyle(p) != null) == (p is PenType.Dotted or PenType.Dashed));
            Check("75: a shape drawn with Dotted or Dashed is broken up on the page and in vector files, and with every other pen it stays whole",
                  outlines && dots is >= 28 and <= 34 && dashes is >= 12 and <= 18 && ShapePens.BreakOutline(rect, true, PenType.Fountain, 4f).Single().Count == 4, $"dots={dots}, dashes={dashes}");
        }

        // (g) the hand: speed and pointed ends are kept as pressure
        {
            var shaper = new StrokeDynamics.Shaper();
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
                int from = shaper.Shape(pts, 6f);
                for (int k = 0; k < Math.Min(from, before.Count); k++) if (pts[k].Pressure != before[k]) told = false;
            }
            var live = pts.ConvertAll(p => p.Pressure);
            shaper.Unshape(pts);
            var hand = shaper.Finish(pts, 6f);
            bool same = Enumerable.Range(0, 300).All(i => live[i] == pts[i].Pressure && hand![i] == At(i).Pressure);
            Check("75: Dip Pen: the saved stroke is the live one, both ends run to a point, every point that changes is repainted, and the hand's own pressures survive for a resumed stroke",
                  told && same && pts[0].Pressure < 0.05f && pts[^1].Pressure < 0.05f && pts.Max(p => p.Pressure) > 0.6f);

            float End(PenType pen, float zoom, float pace)
            {
                var s = new StrokeDynamics.Shaper();
                s.Begin(pen, 0, 0, 0.5f, 1000);
                float p = 0;
                for (int i = 1; i <= 200; i++) p = s.Next(i * 4 * pace / zoom, 0, 0.5f, 1000 + (ulong)i * 4000, zoom);
                return p;
            }
            Check("75: Speed Pen is wide when slow and Flow Pen when fast, at any zoom; every other pen keeps the hand's pressure",
                  End(PenType.SpeedPen, 1, 0.1f) > 0.75f && End(PenType.SpeedPen, 1, 4f) < 0.2f && End(PenType.FlowPen, 1, 0.1f) < 0.25f && End(PenType.FlowPen, 1, 4f) > 0.8f &&
                  Math.Abs(End(PenType.SpeedPen, 1, 0.5f) - End(PenType.SpeedPen, 4, 0.5f)) < 0.01f &&
                  Enum.GetValues<PenType>().Where(p => !StrokeDynamics.FollowsSpeed(p)).All(p => End(p, 1, 2f) == 0.5f));
        }

        // (h) in a file: saved and opened again, and in a build from before these pens
        {
            var page = new NotePage();
            foreach (var pen in New)
                page.Strokes.Add(new PenStroke { Pen = pen, Rv = 1, Seed = 5, Color = "#1E6BB8", Size = 5f, Points = new() { new(15, 15 + ((int)pen - 104) * 11, 0.4f), new(95, 20 + ((int)pen - 104) * 11, 0.8f) } });
            string json = JsonSerializer.Serialize(page);
            var again = JsonSerializer.Deserialize<NotePage>(json)!;
            bool same = JsonSerializer.Serialize(again) == json && again.Strokes.Select(s => s.Pen).SequenceEqual(New);
            var inOld = JsonSerializer.Deserialize<OlderBuild189b6f4Page>(json)!;
            var back = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(inOld))!;
            int inked = 0;
            using (var rt = new CanvasRenderTarget(device, 120, 180, 96f))
            {
                using (var ds = rt.CreateDrawingSession())
                {
                    ds.Clear(Colors.White);
                    foreach (var s in inOld.Strokes)
                        Baseline189b6f4.Draw(ds, rt, new PenStroke { Pen = (PenType)(int)s.Pen, Color = s.Color, Size = s.Size, Sens = s.Sens, Points = s.Points }, Vector2.Zero, s.Points.Count, ColorUtil.Parse(s.Color), 1f);
                }
                var px = rt.GetPixelBytes();
                for (int i = 0; i < px.Length; i += 4) if (px[i + 2] < 200) inked++;
            }
            Check("75: saved and opened again nothing changes; an older build loads every stroke, shows it as a plain line, and keeps its pen number and points when it saves",
                  same && back.Strokes.Select(s => (int)s.Pen).SequenceEqual(Enumerable.Range(104, 14)) && back.Strokes.All(s => s.Points.Count == 2) && inked > 4000, $"inked={inked}");

            var lib = new Library();
            PenSeeding.Seed(lib);
            Check("75: a new library's pen row does not fill up with the new pens; they wait in the Brushes window", !lib.Pens.Any(p => p.Pen >= PenType.SpeedPen));
        }

        // (i) the page's code takes the routes measured here
        {
            var live = PinIn(inkCode, "private void OnPointerMoved(object sender, PointerRoutedEventArgs e)", "_shaper.Next(v.X, v.Y, ip.Properties.Pressure, ip.Timestamp, ViewZoom)", "_shaper.Shape(_wet, PenSize)");
            var lift = PinIn(inkCode, "private void CommitGesture(GestureEnd end)", "_shaper.Unshape(_wet);", "_shaper.Finish(pts, PenSize);", "!DrawnAsShapes(stroke)");
            var down = PinIn(inkCode, "private void OnPointerPressed(object sender, PointerRoutedEventArgs e)", "_shaper.Begin(Pen, pos.X, pos.Y, props.Pressure, pp.Timestamp)");
            var made = PinIn(inkCode, "public InkSurface()", "ShapePens.Invalidate(_lastDevice);");
            var ready = PinIn(inkCode, "private void OnCanvasDeviceReady()", "ShapePens.Invalidate(_lastDevice);");
            var export = PinIn(inkCode, "public async Task<PdfVectorPage?> BuildVectorPageAsync(", "ShapePens.ExportPaths(s, line, 1f)");
            var all = new[] { down, live, lift, made, ready, export };
            Check("75: InkSurface shapes the stroke while it is drawn and at pen up, never caches lines and patterns, forgets the pattern pictures of a lost device, and exports line pens as lines",
                  all.All(p => p.Ok), string.Join("; ", all.Where(p => !p.Ok).Select(p => p.Why)));
        }

        // (j) frame budgets
        {
            bool wetOk = true, bakeOk = true; var log = new List<string>();
            static double Median(List<double> v) { v.Sort(); return v[v.Count / 2]; }
            StrokePoint P(int i) => new(500 + 430 * MathF.Sin(i * 0.0213f), 350 + 290 * MathF.Sin(i * 0.0149f + 1f), 0.5f + 0.3f * MathF.Sin(i * 0.05f));
            using var rt = new CanvasRenderTarget(device, 1000, 700, 96f);
            foreach (var pen in All)
            {
                double Frame(int already)
                {
                    using var wet = new WetStampBuffer();
                    var live = new PenStroke { Pen = pen, Rv = 1, Seed = 9, Color = "#1E6BB8", Size = SizeOf(pen) };
                    for (int i = 0; i < already; i++) live.Points.Add(P(i));
                    var ms = new List<double>();
                    for (int f = 0; f < 26; f++)
                    {
                        for (int k = 0; k < 4; k++) live.Points.Add(P(live.Points.Count));
                        var sw = Stopwatch.StartNew();
                        using (var ds = rt.CreateDrawingSession())
                        {
                            ds.Clear(Colors.White);
                            if (Shapes(pen)) StampRenderer.DrawDirect(ds, device, live, Vector2.Zero, live.Points.Count, Colors.Black, 1f, PenQualityLevel.Normal);
                            else wet.DrawIncremental(ds, device, live, Colors.Black, PenQualityLevel.Normal, 1f);
                        }
                        _ = rt.GetPixelBytes(0, 0, 1, 1);
                        if (f > 0) ms.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    return Median(ms);
                }
                double shortMs = Frame(40), longMs = Frame(2000), bake = 0;
                if (!Shapes(pen))
                {
                    var line = new PenStroke { Pen = pen, Rv = 1, Seed = 9, Color = "#1E6BB8", Size = SizeOf(pen) };
                    for (int i = 0; i < 600; i++) line.Points.Add(P(i));
                    var bakes = new List<double>();
                    using var cache = new StrokeBitmapCache { DisplayScale = 2f };
                    for (int r = 0; r < 6; r++)
                    {
                        cache.Clear();
                        var sw = Stopwatch.StartNew();
                        cache.WarmBake(device, line, Colors.Black, PenQualityLevel.Normal, 1f);
                        if (r > 0) bakes.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    bake = Median(bakes);
                }
                Console.WriteLine($"BENCHMARK [75 {pen}]: live frame {shortMs:F2} ms, on a 2,000-point line {longMs:F2} ms, bake {bake:F2} ms");
                if (shortMs > 8.3 || longMs > 8.3) wetOk = false;
                if (bake > 25.0) bakeOk = false;
                log.Add($"{pen}={shortMs:F2}/{longMs:F2}/{bake:F2}");
            }
            Check("75: a live frame fits a 120 Hz frame with the picture read back, also on a 2,000-point line (<= 8.3 ms)", wetOk, string.Join(" ", log));
            Check("75: baking a 600-point stroke <= 25 ms", bakeOk, string.Join(" ", log));
        }
        return res;
    }
}
