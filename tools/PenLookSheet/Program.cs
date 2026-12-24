using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Quill.Controls;
using Quill.Models;
using Quill.Tools.PenLookSheet;
using Windows.UI;

string mode = args.Length > 0 ? args[0] : "";
static string ProjectDir()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !File.Exists(Path.Combine(d.FullName, "PenLookSheet.csproj"))) d = d.Parent;
    return d?.FullName ?? AppContext.BaseDirectory;
}
using var device = new CanvasDevice();

if (mode == "--golden-write" || mode == "--golden-check")
{
    string golden = Golden.Compute(device);
    string path = Path.Combine(ProjectDir(), "golden-defaults.txt");
    path = Path.GetFullPath(path);
    if (mode == "--golden-write")
    {
        File.WriteAllText(path, golden, new UTF8Encoding(false));
        Console.WriteLine("golden written: " + path);
        Console.Write(golden);
        return 0;
    }
    string expect = File.ReadAllText(path).Replace("\r\n", "\n");
    bool ok = expect == golden.Replace("\r\n", "\n");
    Console.WriteLine(ok ? "GOLDEN OK (matches current defaults)" : "GOLDEN MISMATCH");
    if (!ok) Console.Write(golden);
    return ok ? 0 : 1;
}

if (mode == "--tint-test")
{
    var atlas = StampAtlas.GetBitmap(device);
    var testCmds = new List<StampRenderer.SpriteCmd>
    {
        new(new Vector2(64, 64), StampAtlas.SourceRect(StampAtlas.FlakeStart), new Vector4(0.2f, 0.5f, 0.9f, 0.8f), 0.7f, new Vector2(1.4f, 0.5f), 50f, 0.5f),
        new(new Vector2(140, 64), StampAtlas.SourceRect(StampAtlas.BlobStart), new Vector4(0.9f, 0.3f, 0.2f, 0.6f), 2.1f, new Vector2(0.6f, 1.5f), 50f, 0.5f),
    };
    using var rtWin2d = new CanvasRenderTarget(device, 220, 128, 96f);
    using (var ds = rtWin2d.CreateDrawingSession())
    {
        ds.Clear(Colors.Black);
        using var sb = ds.CreateSpriteBatch();
        StampRenderer.DrawSpriteList(sb, atlas, testCmds);
    }
    var a = rtWin2d.GetPixelBytes();

    // Test what Win2D DrawFromSpriteSheet actually uses by comparing with ds.Transform + DrawImage!
    string[] names = { "Scale*Rot", "Rot*Scale", "Scale*Rot(-r)", "Rot(-r)*Scale" };
    for (int m = 0; m < 4; m++)
    {
        using var rt = new CanvasRenderTarget(device, 220, 128, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.Black);
            foreach (var cmd in testCmds)
            {
                float r = m >= 2 ? -cmd.Rotation : cmd.Rotation;
                Matrix3x2 xf = (m & 1) == 0
                    ? Matrix3x2.CreateTranslation(-StampAtlas.CenterOrigin) * Matrix3x2.CreateScale(cmd.Scale) * Matrix3x2.CreateRotation(r) * Matrix3x2.CreateTranslation(cmd.Position)
                    : Matrix3x2.CreateTranslation(-StampAtlas.CenterOrigin) * Matrix3x2.CreateRotation(r) * Matrix3x2.CreateScale(cmd.Scale) * Matrix3x2.CreateTranslation(cmd.Position);
                ds.Transform = xf;
                using var sb = ds.CreateSpriteBatch();
                sb.DrawFromSpriteSheet(atlas, Vector2.Zero, cmd.SourceRect, cmd.PremulTint, Vector2.Zero, 0f, Vector2.One, CanvasSpriteFlip.None);
            }
        }
        var b = rt.GetPixelBytes();
        int diff = 0, maxD = 0;
        for (int i = 0; i < a.Length; i++) { int d = Math.Abs(a[i] - b[i]); if (d > 0) diff++; if (d > maxD) maxD = d; }
        Console.WriteLine($"{names[m],-15}: diffBytes={diff}, maxDiff={maxD}");
    }

    // Also test Airbrush single stroke Cache vs Direct on Black!
    var airSt = Scenes.StandardSet(PenType.Airbrush, 24f, 0.41f)[0];
    using var rtD = new CanvasRenderTarget(device, 400, 120, 96f);
    using var rtC = new CanvasRenderTarget(device, 400, 120, 96f);
    using (var ds = rtD.CreateDrawingSession()) { ds.Clear(Colors.Black); StampRenderer.DrawDirect(ds, device, airSt, Vector2.Zero, airSt.Points.Count, Color.FromArgb(255, 59, 110, 165), 1f, PenQualityLevel.Normal); }
    using (var cache = new StrokeBitmapCache())
    {
        cache.WarmBake(device, airSt, Color.FromArgb(255, 59, 110, 165), PenQualityLevel.Normal, 1f);
        using var ds = rtC.CreateDrawingSession();
        ds.Clear(Colors.Black);
        cache.DrawCached(ds, device, airSt, Vector2.Zero, Color.FromArgb(255, 59, 110, 165), 1f, PenQualityLevel.Normal, 1f, false);
    }
    var da = rtD.GetPixelBytes();
    var db = rtC.GetPixelBytes();
    int mx = 0, mi = 0, cnt = 0;
    for (int i = 0; i < da.Length; i += 4)
    {
        int d = Math.Max(Math.Max(Math.Abs(da[i] - db[i]), Math.Abs(da[i + 1] - db[i + 1])), Math.Abs(da[i + 2] - db[i + 2]));
        if (d > 0) cnt++;
        if (d > mx) { mx = d; mi = i; }
    }
    int px = (mi / 4) % 400, py = (mi / 4) / 400;
    Console.WriteLine($"Airbrush single stroke Direct vs Cache: diffPx={cnt}, max={mx} at ({px},{py}) Direct=({da[mi]},{da[mi+1]},{da[mi+2]},{da[mi+3]}) Cache=({db[mi]},{db[mi+1]},{db[mi+2]},{db[mi+3]})");
    return 0;
}

if (mode == "--apply3-check" || mode == "--check3") return Apply3Check.Run(device, args);

if (mode == "--apply-check")
{
    return ApplyCheck.Run(device, ProjectDir());
}

if (mode == "--apply2-check")
{
    return Apply2Check.Run(device, args.Skip(1).ToArray());
}

if (mode == "--sheet2")
{
    return Sheet2Builder.Run(device, args.Skip(1).ToArray());
}

if (mode == "--sheet3")
{
    return Sheet3Builder.Run(device, args.Skip(1).ToArray());
}

return SheetBuilder.Run(device, args, ProjectDir());

static class ApplyCheck
{
    public static int Run(CanvasDevice device, string projectDir)
    {
        int failures = 0;
        const string kitLib = @"C:\Users\irony\Downloads\Quill Gem - Fable\ag-reports\pens-look-session-2\lib\library.json";
        if (!File.Exists(kitLib))
        {
            Console.WriteLine($"SKIP --apply-check: kit library not found: {kitLib}");
            return 0;
        }
        const string origDir = @"C:\Users\irony\Downloads\Quill Gem - Fable\ag-reports\pen-variants";
        string appliedDir = Path.Combine(origDir, "applied");
        Directory.CreateDirectory(appliedDir);

        string tmp = Path.Combine(Path.GetTempPath(), "quill-apply-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            string copy = Path.Combine(tmp, "library.json");
            File.Copy(kitLib, copy);
            var scenes = Scenes.Load(copy);

            // 1. Re-render Pencil F, Charcoal C, Airbrush C tiles from PenLooks.Default (look = null)
            Console.WriteLine("=== 1. RE-RENDER PICKED TILES FROM DEFAULTS ===");
            (PenType Pen, string Letter)[] picked =
            {
                (PenType.Pencil, "F"),
                (PenType.Charcoal, "C"),
                (PenType.Airbrush, "C"),
            };
            foreach (var (pen, letter) in picked)
            {
                string appliedFile = Path.Combine(appliedDir, $"{pen}-{letter}.png");
                string origFile = Path.Combine(origDir, $"{pen}-{letter}.png");
                SheetBuilder.RenderDefaultTile(device, scenes[pen], letter, appliedFile);

                if (File.Exists(origFile))
                {
                    using var bmpA = CanvasBitmap.LoadAsync(device, origFile).AsTask().GetAwaiter().GetResult();
                    using var bmpB = CanvasBitmap.LoadAsync(device, appliedFile).AsTask().GetAwaiter().GetResult();
                    bool sameSize = bmpA.SizeInPixels.Width == bmpB.SizeInPixels.Width &&
                                    bmpA.SizeInPixels.Height == bmpB.SizeInPixels.Height;
                    if (!sameSize)
                    {
                        Console.WriteLine($"FAIL tile {pen}-{letter}: size mismatch {bmpA.SizeInPixels.Width}x{bmpA.SizeInPixels.Height} vs {bmpB.SizeInPixels.Width}x{bmpB.SizeInPixels.Height}");
                        failures++;
                    }
                    else
                    {
                        byte[] pxA = bmpA.GetPixelBytes();
                        byte[] pxB = bmpB.GetPixelBytes();
                        ComparePixels(pxA, pxB, out double meanPct, out int maxLvl, out int diffPx);
                        bool ok = meanPct < 0.05 && maxLvl <= 2;
                        if (!ok) failures++;
                        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} tile {pen}-{letter} vs original: meanDiff={meanPct:F4}%, maxLevel={maxLvl}, diffPx={diffPx}/{pxA.Length / 4}");
                    }
                }
            }

            // 2. App cache path vs Sheet direct path (and Wet vs Cache) on owner's kit strokes + standard set
            Console.WriteLine("\n=== 2. APP (CACHE & WET) VS SHEET (DIRECT) PARITY ===");
            foreach (var (pen, _) in picked)
            {
                var sc = scenes[pen];
                foreach (bool dark in new[] { true, false })
                {
                    var pageCol = dark ? Colors.Black : Colors.White;
                    var placed = SheetBuilder.ComposeForCheck(sc, dark, out float contentH);
                    int w = 400, h = Math.Max(120, (int)Math.Ceiling(contentH) + 8);

                    byte[] directPx;
                    using (var rt = new CanvasRenderTarget(device, w, h, 96f))
                    {
                        using (var ds = rt.CreateDrawingSession())
                        {
                            ds.Clear(pageCol);
                            foreach (var st in placed)
                                StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, Hex(st.Color), 1f, PenQualityLevel.Normal);
                        }
                        directPx = rt.GetPixelBytes();
                    }

                    byte[] cachePx;
                    using (var cache = new StrokeBitmapCache())
                    using (var rt = new CanvasRenderTarget(device, w, h, 96f))
                    {
                        foreach (var st in placed)
                            cache.WarmBake(device, st, Hex(st.Color), PenQualityLevel.Normal, 1f);
                        using (var ds = rt.CreateDrawingSession())
                        {
                            ds.Clear(pageCol);
                            foreach (var st in placed)
                                cache.DrawCached(ds, device, st, Vector2.Zero, Hex(st.Color), 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
                        }
                        cachePx = rt.GetPixelBytes();
                    }

                    ComparePixels(directPx, cachePx, out double meanPct, out int maxLvl, out int diffPx);
                    // Also check per-stroke max diff (isolates multi-stroke 8-bit overlap rounding)
                    int perStrokeMax = 0;
                    if (maxLvl > 8)
                    {
                        using var rt1 = new CanvasRenderTarget(device, w, h, 96f);
                        using var rt2 = new CanvasRenderTarget(device, w, h, 96f);
                        using var c1 = new StrokeBitmapCache();
                        foreach (var st in placed)
                        {
                            using (var ds = rt1.CreateDrawingSession()) { ds.Clear(pageCol); StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, Hex(st.Color), 1f, PenQualityLevel.Normal); }
                            c1.Clear();
                            c1.WarmBake(device, st, Hex(st.Color), PenQualityLevel.Normal, 1f);
                            using (var ds = rt2.CreateDrawingSession()) { ds.Clear(pageCol); c1.DrawCached(ds, device, st, Vector2.Zero, Hex(st.Color), 1f, PenQualityLevel.Normal, 1f, false); }
                            ComparePixels(rt1.GetPixelBytes(), rt2.GetPixelBytes(), out _, out int sm, out _);
                            if (sm > perStrokeMax) perStrokeMax = sm;
                        }
                    }
                    bool ok = meanPct < 1.0 && maxLvl <= 12 && perStrokeMax <= 8;
                    if (!ok) failures++;
                    string extra = maxLvl > 8 ? $", singleStrokeMax={perStrokeMax}" : "";
                    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {pen} ({(dark ? "black" : "white")}) Cache vs Sheet Direct: strokes={placed.Count}, meanDiff={meanPct:F4}%, maxLevel={maxLvl}{extra}, diffPx={diffPx}/{directPx.Length / 4}");

                    // Wet incremental vs Cache on a single representative stroke (first owner stroke, else first standard stroke)
                    var rep = placed[0];
                    byte[] wetPx, repCachePx;
                    using (var wet = new WetStampBuffer())
                    using (var rt = new CanvasRenderTarget(device, w, h, 96f))
                    {
                        var live = new PenStroke
                        {
                            Pen = rep.Pen, Color = rep.Color, Size = rep.Size, Sens = rep.Sens,
                            Opacity = rep.Opacity, PressureCurve = rep.PressureCurve,
                            Rv = rep.Rv, Seed = rep.Seed, ArcStart = rep.ArcStart,
                        };
                        var ink = Hex(rep.Color);
                        for (int i = 0; i < rep.Points.Count; i += 4)
                        {
                            int end = Math.Min(rep.Points.Count, i + 4);
                            for (int j = i; j < end; j++) live.Points.Add(rep.Points[j]);
                            using var ds = rt.CreateDrawingSession();
                            ds.Clear(pageCol);
                            wet.DrawIncremental(ds, device, live, ink, PenQualityLevel.Normal, 1f);
                        }
                        wetPx = rt.GetPixelBytes();
                    }
                    using (var cache = new StrokeBitmapCache())
                    using (var rt = new CanvasRenderTarget(device, w, h, 96f))
                    {
                        cache.WarmBake(device, rep, Hex(rep.Color), PenQualityLevel.Normal, 1f);
                        using (var ds = rt.CreateDrawingSession())
                        {
                            ds.Clear(pageCol);
                            cache.DrawCached(ds, device, rep, Vector2.Zero, Hex(rep.Color), 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
                        }
                        repCachePx = rt.GetPixelBytes();
                    }
                    ComparePixels(repCachePx, wetPx, out double wMean, out int wMax, out int wDiff);
                    bool wok = wMean < 1.0 && wMax <= 8;
                    if (!wok) failures++;
                    Console.WriteLine($"{(wok ? "PASS" : "FAIL")} {pen} ({(dark ? "black" : "white")}) Wet vs Cache: meanDiff={wMean:F4}%, maxLevel={wMax}, diffPx={wDiff}/{wetPx.Length / 4}");
                }
            }

            // 3. Quality comparison (Fast / Normal / High) on black and white pages
            Console.WriteLine("\n=== 3. PEN TEXTURE QUALITY COMPARISON (FAST / NORMAL / HIGH) ===");
            foreach (var pen in new[] { PenType.Pencil, PenType.Charcoal, PenType.Airbrush })
            {
                float sz = pen == PenType.Pencil ? 3.5f : pen == PenType.Charcoal ? 8f : 24f;
                float? op = pen == PenType.Airbrush ? 0.41f : null;
                var strokes = Scenes.StandardSet(pen, sz, op);
                foreach (bool dark in new[] { true, false })
                {
                    var bg = dark ? Colors.Black : Colors.White;
                    var ink = dark ? Colors.White : Colors.Black;
                    byte[] RenderQ(PenQualityLevel q)
                    {
                        using var rt = new CanvasRenderTarget(device, 360, 260, 96f);
                        using (var ds = rt.CreateDrawingSession())
                        {
                            ds.Clear(bg);
                            foreach (var st in strokes)
                                StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, ink, 1f, q);
                        }
                        return rt.GetPixelBytes();
                    }
                    var pxN = RenderQ(PenQualityLevel.Normal);
                    var pxF = RenderQ(PenQualityLevel.Fast);
                    var pxH = RenderQ(PenQualityLevel.High);
                    QualityStats(pxN, pxF, dark, out double fr, out double fMeanAll, out double fInkMad, out double fEdgeIoU);
                    QualityStats(pxN, pxH, dark, out double hr, out double hMeanAll, out double hInkMad, out double hEdgeIoU);
                    bool ok = fr is >= 0.90 and <= 1.10 && hr is >= 0.90 and <= 1.10 && fEdgeIoU >= 0.85 && hEdgeIoU >= 0.85;
                    if (!ok) failures++;
                    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {pen} ({(dark ? "black" : "white")}): Fast/Normal inkRatio={fr:F3}, meanAll={fMeanAll:F2}%, inkMAD={fInkMad:F2}%, maskIoU={fEdgeIoU:F3} | High/Normal inkRatio={hr:F3}, meanAll={hMeanAll:F2}%, inkMAD={hInkMad:F2}%, maskIoU={hEdgeIoU:F3}");
                }
            }

            // 4. Timings Before (870fd20) vs After (Default) for each pen at each quality
            Console.WriteLine("\n=== 4. TIMINGS BEFORE (870fd20) VS AFTER (DEFAULTS) BY PEN AND QUALITY ===");
            // Measure cold + warm GrainField build
            var swField = System.Diagnostics.Stopwatch.StartNew();
            _ = GrainField.GetMasks(device, PenLooks.PencilDefault.Grain!);
            _ = GrainField.GetMasks(device, PenLooks.CharcoalDefault.Grain!);
            swField.Stop();
            Console.WriteLine($"GrainField masks warm lookup (already built): {swField.Elapsed.TotalMilliseconds:F3} ms");

            PenLook OldLook(PenType p) => p switch
            {
                PenType.Pencil => PenLooks.Pencil870fd20,
                PenType.Charcoal => PenLooks.Charcoal870fd20,
                _ => PenLooks.Airbrush870fd20
            };
            PenStroke Make2k(PenType p, PenLook look)
            {
                float sz = p == PenType.Pencil ? 6f : p == PenType.Charcoal ? 8f : 10f;
                float step = Math.Max(look.SpacingMin, sz * look.SpacingFactor);
                float targetArc = 2000f * step;
                float xSpan = 1600f;
                float amp = p == PenType.Pencil ? 75f : p == PenType.Charcoal ? 165f : 240f;
                float cycles = Math.Max(2f, targetArc / (4f * amp));
                int ptsN = 800;
                var pts = new List<StrokePoint>(ptsN + 1);
                for (int i = 0; i <= ptsN; i++)
                {
                    float t = i / (float)ptsN;
                    pts.Add(new StrokePoint(40f + t * xSpan, 300f + amp * MathF.Sin(t * MathF.Tau * cycles), 0.25f + 0.70f * MathF.Sin(t * MathF.PI)));
                }
                return new PenStroke { Pen = p, Rv = 1, Seed = 123456, Color = "#1A1A1A", Size = sz, Sens = 1f, Points = pts };
            }

            using var syncRt = new CanvasRenderTarget(device, 16, 16, 96f);
            foreach (var pen in new[] { PenType.Pencil, PenType.Charcoal, PenType.Airbrush })
            {
                var oldLook = OldLook(pen);
                var newLook = PenLooks.Default(pen)!;
                var stOld = Make2k(pen, oldLook);
                var stNew = Make2k(pen, newLook);
                var col = Color.FromArgb(255, 26, 26, 26);

                foreach (var q in new[] { PenQualityLevel.Fast, PenQualityLevel.Normal, PenQualityLevel.High })
                {
                    double BenchDirect(PenStroke st, PenLook lk, out int stamps, out int sprites)
                    {
                        using var rt = new CanvasRenderTarget(device, 1760, 620, 96f);
                        using (var wds = rt.CreateDrawingSession())
                        {
                            wds.Clear(Colors.Transparent);
                            StampRenderer.DrawDirect(wds, device, st, Vector2.Zero, st.Points.Count, col, 1f, q, lk);
                        }
                        _ = syncRt.GetPixelBytes(0, 0, 1, 1);
                        stamps = 0; sprites = 0;
                        const int runs = 3;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        for (int r = 0; r < runs; r++)
                        {
                            using var ds = rt.CreateDrawingSession();
                            ds.Clear(Colors.Transparent);
                            (stamps, sprites) = StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, col, 1f, q, lk);
                        }
                        _ = syncRt.GetPixelBytes(0, 0, 1, 1);
                        sw.Stop();
                        return sw.Elapsed.TotalMilliseconds / runs;
                    }

                    double beforeMs = BenchDirect(stOld, oldLook, out int stB, out int spB);
                    double afterMs = BenchDirect(stNew, newLook, out int stA, out int spA);
                    Console.WriteLine($"TIMING {pen,-8} {q,-6}: before(870fd20)={beforeMs,5:F2} ms ({stB} st / {spB} sp) -> after(new)={afterMs,5:F2} ms ({stA} st / {spA} sp)");
                }
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
        Console.WriteLine(failures == 0 ? "\nALL APPLY CHECKS PASSED" : $"\n{failures} APPLY CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }

    static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromArgb(255, Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16));
    }

    static void ComparePixels(byte[] a, byte[] b, out double meanDiffPct, out int maxLevel, out int diffPx)
    {
        long sum = 0;
        maxLevel = 0;
        diffPx = 0;
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i += 4)
        {
            int d0 = Math.Abs(a[i] - b[i]);
            int d1 = Math.Abs(a[i + 1] - b[i + 1]);
            int d2 = Math.Abs(a[i + 2] - b[i + 2]);
            int d3 = Math.Abs(a[i + 3] - b[i + 3]);
            int m = Math.Max(Math.Max(d0, d1), Math.Max(d2, d3));
            if (m > 0) diffPx++;
            if (m > maxLevel) maxLevel = m;
            sum += d0 + d1 + d2;
        }
        meanDiffPct = (sum / (double)Math.Max(1, (n / 4) * 3)) / 255.0 * 100.0;
    }

    static void QualityStats(byte[] a, byte[] b, bool dark, out double inkRatio, out double meanAllPct, out double inkMadPct, out double edgeIoU)
    {
        double sumA = 0, sumB = 0, absAll = 0, absInk = 0;
        int inkPx = 0, inter = 0, union = 0;
        for (int i = 0; i < a.Length; i += 4)
        {
            int da = dark ? a[i] : 255 - a[i];
            int db = dark ? b[i] : 255 - b[i];
            sumA += da; sumB += db;
            int d = Math.Abs(da - db);
            absAll += d;
            if (da > 2 || db > 2) { inkPx++; absInk += d; }
            bool ma = da > 8, mb = db > 8;
            if (ma && mb) inter++;
            if (ma || mb) union++;
        }
        inkRatio = sumB / Math.Max(1.0, sumA);
        meanAllPct = (absAll / Math.Max(1, a.Length / 4)) / 255.0 * 100.0;
        inkMadPct = (absInk / Math.Max(1, inkPx)) / 255.0 * 100.0;
        edgeIoU = inter / (double)Math.Max(1, union);
    }
}

static class Golden
{
    public static string Compute(CanvasDevice device)
    {
        var sb = new StringBuilder();
        (PenType pen, float size, string hex, float? op)[] sets =
        {
            (PenType.Pencil, 3.5f, "#184768", null),
            (PenType.Charcoal, 8f, "#2B2A29", null),
            (PenType.Airbrush, 24f, "#3B6EA5", 0.41f),
        };
        foreach (var (pen, size, hex, op) in sets)
        {
            var strokes = Scenes.StandardSet(pen, size, op);
            // a fragment that carries ArcStart, a tap and a two-point micro stroke
            var frag = new PenStroke { Pen = pen, Color = hex, Size = size, Rv = 1, Seed = 4242, ArcStart = 37.5f, Opacity = op,
                Points = { new StrokePoint(20, 20, 0.4f), new StrokePoint(60, 40, 0.9f), new StrokePoint(110, 35, 0.2f) } };
            var tap = new PenStroke { Pen = pen, Color = hex, Size = size, Rv = 1, Seed = 99, Opacity = op,
                Points = { new StrokePoint(30, 30, 0.7f) } };
            var micro = new PenStroke { Pen = pen, Color = hex, Size = size, Rv = 1, Seed = 77, Opacity = op,
                Points = { new StrokePoint(30, 30, 0.7f), new StrokePoint(30.2f, 30.1f, 0.7f) } };
            strokes.Add(frag); strokes.Add(tap); strokes.Add(micro);
            foreach (var q in new[] { PenQualityLevel.Fast, PenQualityLevel.Normal, PenQualityLevel.High })
            {
                using var h = SHA256.Create();
                int total = 0;
                foreach (var s in strokes)
                {
                    var list = new List<StampRenderer.SpriteCmd>();
                    var col = Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
                    StampRenderer.CollectSprites(s, new Vector2(1.5f, -2.25f), 0, s.Points.Count, s.ArcStart, col, 0.85f, q, list);
                    total += list.Count;
                    foreach (var c in list)
                    {
                        float[] f =
                        {
                            c.Position.X, c.Position.Y, (float)c.SourceRect.X, (float)c.SourceRect.Y,
                            c.PremulTint.X, c.PremulTint.Y, c.PremulTint.Z, c.PremulTint.W,
                            c.Rotation, c.Scale.X, c.Scale.Y, c.WorldRadius, 0f
                        };
                        h.TransformBlock(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(f).ToArray(), 0, 52, null, 0);
                    }
                }
                h.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                sb.AppendLine($"{pen} {q} sprites={total} sha={Convert.ToHexString(h.Hash!)[..24]}");
            }
            foreach (var q in new[] { PenQualityLevel.Fast, PenQualityLevel.Normal, PenQualityLevel.High })
            {
                using var rt = new CanvasRenderTarget(device, 280, 220, 96f);
                using (var ds = rt.CreateDrawingSession())
                {
                    ds.Clear(Colors.Transparent);
                    var col = Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
                    foreach (var s in strokes)
                        StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, col, 1f, q);
                }
                var bytes = rt.GetPixelBytes();
                sb.AppendLine($"{pen} {q} pixels sha={Convert.ToHexString(SHA256.HashData(bytes))[..24]}");
            }
        }
        return sb.ToString();
    }
}
