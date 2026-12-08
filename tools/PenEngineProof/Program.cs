using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI;
using Quill.Controls;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using Windows.UI;
using static QuillProof.SourcePins;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    string line = $"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}";
    log.Add(line);
    if (!ok) failures++;
}

// ===========================================================================
// 0. Strict %TEMP% isolation BEFORE LibraryStore is ever touched
// ===========================================================================
string scratch = Path.Combine(Path.GetTempPath(), "quill-pen-engine-proof-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", scratch);
File.WriteAllText(Path.Combine(scratch, "settings.json"),
    "{\"DataFolder\":null,\"ImportedLegacy\":true}", new UTF8Encoding(false));

string localQuill = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill");
string docsQuill = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Quill");
DateTime? docsLibWriteBefore = File.Exists(Path.Combine(docsQuill, "library.json"))
    ? File.GetLastWriteTimeUtc(Path.Combine(docsQuill, "library.json")) : null;
DateTime? syncCursorWriteBefore = File.Exists(Path.Combine(localQuill, "synccursors.json"))
    ? File.GetLastWriteTimeUtc(Path.Combine(localQuill, "synccursors.json")) : null;

try
{
    string resolvedLib = LibraryStore.FilePath;
    if (!resolvedLib.StartsWith(scratch, StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"ABORT: LibraryStore.FilePath resolved outside scratch: {resolvedLib}");
        return 2;
    }
    Check("LibraryStore is strictly isolated inside %TEMP% scratch folder", true, resolvedLib);

    // =======================================================================
    // 1. Offscreen Win2D device & PaperTooth + StampAtlas validation
    // =======================================================================
    using var device = new CanvasDevice();
    Check("Win2D CanvasDevice created offscreen with no window", device.MaximumBitmapSizeInPixels >= 2048,
          $"maxBitmapPx={device.MaximumBitmapSizeInPixels}");

    // PaperTooth checks
    bool toothInRange = true;
    double toothSum = 0, toothSq = 0;
    var rawTooth = PaperTooth.RawField;
    for (int i = 0; i < rawTooth.Length; i++)
    {
        float v = rawTooth[i];
        if (!float.IsFinite(v) || v < 0f || v > 1f) toothInRange = false;
        toothSum += v;
        toothSq += v * v;
    }
    double toothMean = toothSum / rawTooth.Length;
    double toothStd = Math.Sqrt(Math.Max(0, toothSq / rawTooth.Length - toothMean * toothMean));
    float period = PaperTooth.Size * PaperTooth.TexelWorldStep;
    bool toothPeriodic = Math.Abs(PaperTooth.At(17.3f, -42.8f) - PaperTooth.At(17.3f + period, -42.8f - period * 2f)) < 1e-6f;
    Check("PaperTooth 128x128 field is finite in [0,1], periodic in world coordinates, and has healthy variance",
          toothInRange && toothPeriodic && toothMean is > 0.35 and < 0.65 && toothStd > 0.12,
          $"mean={toothMean:F3}, std={toothStd:F3}, periodic={toothPeriodic}");

    Check("PaperTooth.SmoothStep is monotonic in [0,1]",
          PaperTooth.SmoothStep(0.2f, 0.8f, 0.1f) == 0f &&
          PaperTooth.SmoothStep(0.2f, 0.8f, 0.5f) is > 0.49f and < 0.51f &&
          PaperTooth.SmoothStep(0.2f, 0.8f, 0.9f) == 1f);

    // StampAtlas checks
    var atlasPixels = StampAtlas.RawPixels;
    Check("StampAtlas pixel buffer is 512x256 BGRA8 (32 cells of 64x64)",
          atlasPixels.Length == StampAtlas.Width * StampAtlas.Height * 4);

    int borderLeaks = 0;
    int nonEmptyCells = 0;
    for (int cell = 0; cell < StampAtlas.CellCount; cell++)
    {
        var r = StampAtlas.SourceRect(cell);
        int ox = (int)r.X, oy = (int)r.Y;
        long alphaSum = 0;
        for (int y = 0; y < StampAtlas.CellSize; y++)
        {
            for (int x = 0; x < StampAtlas.CellSize; x++)
            {
                byte a = atlasPixels[((oy + y) * StampAtlas.Width + (ox + x)) * 4 + 3];
                alphaSum += a;
                if ((x < 2 || x >= StampAtlas.CellSize - 2 || y < 2 || y >= StampAtlas.CellSize - 2) && a != 0)
                    borderLeaks++;
            }
        }
        if (alphaSum > 500) nonEmptyCells++;
    }
    Check("All 32 StampAtlas cells are non-empty and keep a clean 2 px transparent gutter (0 border leaks)",
          nonEmptyCells == StampAtlas.CellCount && borderLeaks == 0,
          $"nonEmpty={nonEmptyCells}/32, borderLeaks={borderLeaks}");

    var atlasBmp = StampAtlas.GetBitmap(device);
    using (var atlasTestRt = new CanvasRenderTarget(device, 128, 64, 96f))
    {
        using (var ds = atlasTestRt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            using var sb = ds.CreateSpriteBatch();
            sb.DrawFromSpriteSheet(atlasBmp, new Vector2(32, 32), StampAtlas.SourceRect(0),
                new Vector4(0f, 0f, 0f, 0.8f), StampAtlas.CenterOrigin, 0.4f, new Vector2(0.8f, 0.8f), CanvasSpriteFlip.None);
            sb.DrawFromSpriteSheet(atlasBmp, new Vector2(96, 32), StampAtlas.SourceRect(StampAtlas.FlakeStart),
                new Vector4(0f, 0f, 0f, 0.8f), StampAtlas.CenterOrigin, -0.3f, new Vector2(0.8f, 0.8f), CanvasSpriteFlip.None);
        }
        var px = atlasTestRt.GetPixelBytes();
        int darkened = 0;
        for (int i = 0; i < px.Length; i += 4)
            if (px[i] < 250) darkened++;
        Check("CanvasSpriteBatch renders StampAtlas sprites offscreen onto CanvasRenderTarget",
              darkened > 100, $"darkenedPixels={darkened}");
    }

    // =======================================================================
    // 2. Pixel equality: every existing vector pen vs 189b6f4's code path
    // =======================================================================
    string? repoRoot = FindUp(Path.Combine("src", "Quill", "Quill.csproj"));
    if (repoRoot != null)
    {
        string worktreeRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(repoRoot)!, "..", ".."));
        var psi = new ProcessStartInfo("git", $"-C \"{worktreeRoot}\" show 189b6f4:src/Quill/Controls/InkSurface.cs")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8
        };
        using var proc = Process.Start(psi)!;
        string oldInkSrc = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        string oldCode = Code(oldInkSrc);
        var pinDraw = PinIn(oldCode,
            "private void DrawStroke(CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s, Vector2 offset, int? pointLimit, bool veil = true, float? layerMul = null)",
            "if (s.Pen == PenType.Highlighter)",
            "if (s.Pen == PenType.Pencil)",
            "if (s.Pen == PenType.Crayon)",
            "if (s.Pen == PenType.Watercolor)",
            "if (s.Pen == PenType.Monoline)",
            "if (s.Pen == PenType.Marker) color.A = Al(235);",
            "else if (s.Pen == PenType.Ballpoint) color.A = Al(240);",
            "float w = SegmentWidth(s, a, b, i);");
        Check("Baseline reference verified against git 189b6f4:src/Quill/Controls/InkSurface.cs",
              proc.ExitCode == 0 && pinDraw.Ok, pinDraw.Why);
    }

    PenType[] legacyVectorPens =
    {
        PenType.Standard, PenType.Brush, PenType.Fountain, PenType.Highlighter,
        PenType.Pencil, PenType.Marker, PenType.Calligraphy, PenType.Crayon,
        PenType.Watercolor, PenType.Monoline, PenType.Rollerball, PenType.Gel,
        PenType.Ballpoint, PenType.FeltTip
    };

    static List<StrokePoint> BuildScribblePoints()
    {
        var pts = new List<StrokePoint>(85);
        for (int i = 0; i <= 84; i++)
        {
            float t = i / 84f;
            float x = 18f + 204f * t + 12f * MathF.Sin(t * MathF.Tau * 3.2f);
            float y = 60f + 34f * MathF.Sin(t * MathF.Tau * 2.1f + 0.4f);
            float p = 0.08f + 0.90f * MathF.Sin(t * MathF.PI);
            pts.Add(new StrokePoint(x, y, p));
        }
        return pts;
    }

    var scribblePts = BuildScribblePoints();
    var tapPts = new List<StrokePoint> { new(120f, 60f, 0.68f) };
    var customCurve6 = new List<float> { 0.25f, 0.18f, 0.5f, 0.55f, 0.75f, 0.88f };
    var customCurve3 = new List<float> { 0f, 0.72f, 1f };

    int pixelCases = 0;
    int pixelMismatches = 0;
    var mismatchDetails = new List<string>();

    using (var rtOld = new CanvasRenderTarget(device, 240, 120, 96f))
    using (var rtNew = new CanvasRenderTarget(device, 240, 120, 96f))
    {
        foreach (var pen in legacyVectorPens)
        {
            var variants = new (string Tag, List<StrokePoint> Pts, string Hex, Color Bg, float Size, float Sens, float? Opacity, float LayerMul, Vector2 Off, List<float>? Curve)[]
            {
                ("scribble-light", scribblePts, "#1A1A1A", Colors.White, 5.5f, 1.0f, null, 1.0f, Vector2.Zero, null),
                ("scribble-dark",  scribblePts, "#FAF9F5", Color.FromArgb(255, 20, 20, 19), 6.0f, 1.2f, 0.65f, 0.85f, new Vector2(4.5f, -3.25f), customCurve6),
                ("single-tap",     tapPts,      "#C2185B", Colors.White, 7.0f, 0.9f, 0.80f, 1.0f, Vector2.Zero, customCurve3),
            };

            foreach (var v in variants)
            {
                var stroke = new PenStroke
                {
                    Pen = pen,
                    Color = v.Hex,
                    Size = v.Size,
                    Sens = v.Sens,
                    Opacity = v.Opacity,
                    Points = v.Pts,
                    PressureCurve = v.Curve,
                    Rv = 0
                };
                var baseCol = ColorUtil.Parse(stroke.Color);

                using (var ds1 = rtOld.CreateDrawingSession())
                {
                    ds1.Clear(v.Bg);
                    Baseline189b6f4.Draw(ds1, rtOld, stroke, v.Off, stroke.Points.Count, baseCol, v.LayerMul);
                }
                using (var ds2 = rtNew.CreateDrawingSession())
                {
                    ds2.Clear(v.Bg);
                    LegacyStrokeRenderer.Draw(ds2, rtNew, stroke, v.Off, stroke.Points.Count, baseCol, v.LayerMul);
                }

                byte[] b1 = rtOld.GetPixelBytes();
                byte[] b2 = rtNew.GetPixelBytes();
                pixelCases++;
                if (!b1.AsSpan().SequenceEqual(b2))
                {
                    pixelMismatches++;
                    int diffBytes = 0;
                    for (int k = 0; k < b1.Length; k++) if (b1[k] != b2[k]) diffBytes++;
                    mismatchDetails.Add($"{pen}:{v.Tag}({diffBytes}B)");
                }
            }
        }
    }

    Check($"Pixel equality: all {legacyVectorPens.Length} existing vector pens match 189b6f4 byte-for-byte across {pixelCases} offscreen renders (scribble, dark/curve/offset, single-tap)",
          pixelMismatches == 0,
          pixelMismatches == 0 ? $"{pixelCases}/{pixelCases} exact BGRA byte matches (0 differing bytes)" : string.Join(", ", mismatchDetails));

    // =======================================================================
    // 3. Save round trip: old library loads and saves with 0 byte change
    // =======================================================================
    var jsonOpts = new JsonSerializerOptions { WriteIndented = false };
    var oldLib = new Library();
    var nb = new Notebook { Name = "Legacy Notes" };
    var sec = new Section { Name = "Week 1" };
    var page = new NotePage { Name = "Lecture 1" };
    for (int i = 0; i < legacyVectorPens.Length; i++)
    {
        var st = new PenStroke
        {
            Id = Guid.Parse($"00000000-0000-0000-0000-{i + 1:D12}"),
            Pen = legacyVectorPens[i],
            Color = i % 2 == 0 ? "#141413" : "#2B6CB0",
            Size = 3f + i * 0.5f,
            Sens = 1f,
            Opacity = i % 3 == 0 ? 0.5f : null,
            Locked = i % 5 == 0,
            LayerKey = i % 4 == 0 ? 2 : 0,
            CreatedTicks = 638500000000000000L + i,
            PressureCurve = i % 4 == 1 ? new List<float> { 0.25f, 0.3f, 0.5f, 0.5f, 0.75f, 0.8f } : null,
            Points = new List<StrokePoint>
            {
                new(10f + i * 5f, 20f, 0.35f),
                new(40f + i * 5f, 55f, 0.75f),
                new(80f + i * 5f, 35f, 0.50f)
            }
        };
        page.Strokes.Add(st);
    }
    sec.Pages.Add(page);
    nb.Sections.Add(sec);
    oldLib.Notebooks.Add(nb);

    string serializedBefore = JsonSerializer.Serialize(oldLib, jsonOpts);
    Check("Default-valued Rv, Seed, and ArcStart write zero keys into serialized JSON",
          !serializedBefore.Contains("\"Rv\"", StringComparison.Ordinal) &&
          !serializedBefore.Contains("\"Seed\"", StringComparison.Ordinal) &&
          !serializedBefore.Contains("\"ArcStart\"", StringComparison.Ordinal),
          $"bytes={Encoding.UTF8.GetByteCount(serializedBefore)}");

    // Write pre-overhaul library.json to isolated scratch dir, Load -> Save -> Flush -> read bytes
    File.WriteAllText(LibraryStore.FilePath, serializedBefore, new UTF8Encoding(false));
    LibraryStore.ResetPendingLoad();
    var loadedLib = LibraryStore.Load();
    Check("Isolated pre-overhaul library.json loads cleanly via LibraryStore.Load()",
          !LibraryStore.LoadFailed && loadedLib.Notebooks.Count == 1);

    var loadedStrokesBeforeSave = loadedLib.Notebooks[0].Sections[0].Pages[0].Strokes
        .Select(s => JsonSerializer.Serialize(s, jsonOpts)).ToArray();

    LibraryStore.EnableSaving();
    LibraryStore.Save(loadedLib);
    LibraryStore.Flush();

    string diskAfterSave = File.ReadAllText(LibraryStore.FilePath, Encoding.UTF8);
    var reloadedAfterSave = JsonSerializer.Deserialize<Library>(diskAfterSave, jsonOpts)!;
    var strokesAfterSave = reloadedAfterSave.Notebooks[0].Sections[0].Pages[0].Strokes
        .Select(s => JsonSerializer.Serialize(s, jsonOpts)).ToArray();

    var originalStrokes = oldLib.Notebooks[0].Sections[0].Pages[0].Strokes
        .Select(s => JsonSerializer.Serialize(s, jsonOpts)).ToArray();

    bool exactStrokeBytes = originalStrokes.SequenceEqual(loadedStrokesBeforeSave) &&
                            originalStrokes.SequenceEqual(strokesAfterSave) &&
                            diskAfterSave == serializedBefore;
    Check("Save round trip: old library loads and saves with ZERO byte change for its strokes and whole file",
          exactStrokeBytes,
          $"strokes={originalStrokes.Length}, fileBytesBefore={serializedBefore.Length}, fileBytesAfter={diskAfterSave.Length}");

    // Eraser fragment check: Rv=0 keeps ArcStart=0; Rv=1 advances ArcStart by exact Euclidean arc
    var stampedProbe = new PenStroke
    {
        Pen = PenType.Pencil, Rv = 1, Seed = 98765, ArcStart = 10f,
        Points = new List<StrokePoint>
        {
            new(0f, 0f, 0.5f),
            new(30f, 0f, 0.5f),
            new(60f, 0f, 0.5f),     // erased around x=60
            new(90f, 0f, 0.5f),
            new(120f, 0f, 0.5f),
        }
    };
    var frags = StrokeFragmenter.Split(stampedProbe, EraserStyle.HardMask, new Vector2(60f, -10f), new Vector2(60f, 10f), 8f);
    Check("StrokeFragmenter preserves Rv & Seed and advances ArcStart by exact Euclidean arc length on cut fragments",
          frags != null && frags.Count == 2 &&
          frags[0].Rv == 1 && frags[0].Seed == 98765 && Math.Abs(frags[0].ArcStart - 10f) < 1e-4f &&
          frags[1].Rv == 1 && frags[1].Seed == 98765 && Math.Abs(frags[1].ArcStart - 100f) < 1e-4f,
          frags != null ? $"frag0.ArcStart={frags[0].ArcStart:F1}, frag1.ArcStart={frags[1].ArcStart:F1}" : "null");

    // =======================================================================
    // 4. Offscreen Benchmark: dense page (2,000 strokes, 120,000 segments)
    // =======================================================================
    const int denseStrokeCount = 2000;
    const int pointsPerStroke = 60;
    var denseStrokes = new List<PenStroke>(denseStrokeCount);
    var benchRng = new Random(42);
    for (int i = 0; i < denseStrokeCount; i++)
    {
        var pen = legacyVectorPens[i % legacyVectorPens.Length];
        float ox = (float)(benchRng.NextDouble() * 1720.0 + 40.0);
        float oy = (float)(benchRng.NextDouble() * 960.0 + 40.0);
        var pts = new List<StrokePoint>(pointsPerStroke);
        for (int j = 0; j < pointsPerStroke; j++)
        {
            float t = j / (float)(pointsPerStroke - 1);
            pts.Add(new StrokePoint(
                ox + t * 140f + 8f * MathF.Sin(t * 12f),
                oy + 14f * MathF.Cos(t * 9f),
                0.2f + 0.7f * MathF.Sin(t * MathF.PI)));
        }
        denseStrokes.Add(new PenStroke
        {
            Pen = pen,
            Color = "#1A1A1A",
            Size = 3.5f,
            Sens = 1f,
            Points = pts
        });
    }

    using (var benchRt = new CanvasRenderTarget(device, 1920, 1080, 96f))
    {
        // Warmup + GPU sync
        using (var wds = benchRt.CreateDrawingSession())
        {
            wds.Clear(Colors.White);
            for (int i = 0; i < 64; i++)
                LegacyStrokeRenderer.Draw(wds, benchRt, denseStrokes[i], Vector2.Zero, denseStrokes[i].Points.Count, Color.FromArgb(255, 26, 26, 26), 1f);
        }
        _ = benchRt.GetPixelBytes();

        const int frames = 5;
        var sw = Stopwatch.StartNew();
        for (int f = 0; f < frames; f++)
        {
            using (var ds = benchRt.CreateDrawingSession())
            {
                ds.Clear(Colors.White);
                for (int i = 0; i < denseStrokes.Count; i++)
                {
                    var s = denseStrokes[i];
                    LegacyStrokeRenderer.Draw(ds, benchRt, s, Vector2.Zero, s.Points.Count, Color.FromArgb(255, 26, 26, 26), 1f);
                }
            }
        }
        // Force D2D/D3D GPU flush once at end of batch so timing excludes per-frame CPU readback staging stalls
        _ = benchRt.GetPixelBytes(0, 0, 1, 1);
        sw.Stop();
        double msPerFrame = sw.Elapsed.TotalMilliseconds / frames;
        double usPerStroke = (msPerFrame * 1000.0) / denseStrokeCount;
        Console.WriteLine($"BENCHMARK [LegacyVectorPage 2000 strokes x 60 pts @ 1920x1080]: {msPerFrame:F2} ms/frame, {msPerFrame / denseStrokeCount:F4} ms/stroke ({usPerStroke:F2} us/stroke)");
        Check("Legacy dense-page benchmark completes cleanly offscreen and logs frame & stroke timings",
              msPerFrame > 0 && msPerFrame < 2000,
              $"{msPerFrame:F2} ms/frame ({msPerFrame / denseStrokeCount:F4} ms/stroke)");
    }

    // =======================================================================
    // 5. Step 2: StampRenderer, Pencil Rv=1 vs Rv=0, Incremental & ArcStart Parity
    // =======================================================================
    {
        bool expectedRvs = PenRenderVersion.LatestRv(PenType.Pencil) == 1 &&
                           PenRenderVersion.LatestRv(PenType.Charcoal) == 1 &&
                           PenRenderVersion.LatestRv(PenType.Airbrush) == 1;
        foreach (var pt in legacyVectorPens)
        {
            if (pt != PenType.Pencil && PenRenderVersion.LatestRv(pt) != 0)
                expectedRvs = false;
        }
        var oldPencil = new PenStroke
        {
            Pen = PenType.Pencil, Rv = 0, Color = "#1A1A1A", Size = 6f, Sens = 1f,
            Points = new List<StrokePoint>
            {
                new(20f, 40f, 0.10f), new(80f, 44f, 0.35f), new(140f, 38f, 0.70f), new(200f, 42f, 0.98f)
            }
        };
        var newPencil = oldPencil.CloneWithPoints(new List<StrokePoint>(oldPencil.Points));
        newPencil.Rv = 1;
        newPencil.Seed = 424242;

        Check("Pencil Rv routing: old Pencil (Rv=0) uses LegacyStrokeRenderer while new Pencil/Charcoal/Airbrush (Rv=1) use StampRenderer",
              expectedRvs && !PenRenderVersion.UsesStampEngine(oldPencil) && PenRenderVersion.UsesStampEngine(newPencil),
              $"expectedRvs={expectedRvs}");

        // Render old vs new Pencil, white-on-black, determinism, and pressure ramp density
        byte[] RenderStamped(PenStroke st, Color bg, Color ink, PenQualityLevel q = PenQualityLevel.Normal)
        {
            using var rt = new CanvasRenderTarget(device, 240, 96, 96f);
            using (var ds = rt.CreateDrawingSession())
            {
                ds.Clear(bg);
                if (PenRenderVersion.UsesStampEngine(st))
                    StampRenderer.DrawDirect(ds, rt, st, Vector2.Zero, st.Points.Count, ink, 1f, q);
                else
                    LegacyStrokeRenderer.Draw(ds, rt, st, Vector2.Zero, st.Points.Count, ink, 1f);
            }
            return rt.GetPixelBytes();
        }

        // Smooth 80-point pressure ramp from p=0.05 (left) to p=0.98 (right)
        var rampPts = new List<StrokePoint>(81);
        for (int i = 0; i <= 80; i++)
        {
            float t = i / 80f;
            rampPts.Add(new StrokePoint(20f + t * 200f, 48f + 4f * MathF.Sin(t * 6f), 0.05f + 0.93f * t));
        }
        var rampNewA = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 77777, Color = "#1A1A1A", Size = 6f, Sens = 1f, Points = rampPts };
        var rampNewB = rampNewA.CloneWithPoints(new List<StrokePoint>(rampPts));
        var rampDiffSeed = rampNewA.CloneWithPoints(new List<StrokePoint>(rampPts));
        rampDiffSeed.Seed = 88888;
        var rampOld = rampNewA.CloneWithPoints(new List<StrokePoint>(rampPts));
        rampOld.Rv = 0;
        rampOld.Seed = 0;

        byte[] pxOld = RenderStamped(rampOld, Colors.White, Color.FromArgb(255, 26, 26, 26));
        byte[] pxNewA = RenderStamped(rampNewA, Colors.White, Color.FromArgb(255, 26, 26, 26));
        byte[] pxNewB = RenderStamped(rampNewB, Colors.White, Color.FromArgb(255, 26, 26, 26));
        byte[] pxDiff = RenderStamped(rampDiffSeed, Colors.White, Color.FromArgb(255, 26, 26, 26));
        byte[] pxWhiteOnDark = RenderStamped(rampNewA, Color.FromArgb(255, 18, 18, 20), Colors.White);

        // Compare darkness summed on left quarter (light pressure) vs right quarter (heavy pressure)
        long lightInkSum = 0, heavyInkSum = 0, whiteOnDarkSum = 0;
        for (int y = 0; y < 96; y++)
        {
            for (int x = 0; x < 240; x++)
            {
                int idx = (y * 240 + x) * 4;
                int darkness = 255 - pxNewA[idx];
                if (x is >= 25 and < 70) lightInkSum += darkness;
                else if (x is >= 170 and < 215) heavyInkSum += darkness;
                whiteOnDarkSum += Math.Max(0, pxWhiteOnDark[idx] - 20);
            }
        }

        Check("Stamped Pencil (Rv=1) is deterministic per Seed, distinct from Rv=0 and other Seeds, responds to intra-stroke pressure, and renders cleanly white-on-dark",
              pxNewA.AsSpan().SequenceEqual(pxNewB) &&
              !pxNewA.AsSpan().SequenceEqual(pxOld) &&
              !pxNewA.AsSpan().SequenceEqual(pxDiff) &&
              lightInkSum > 200 && heavyInkSum > lightInkSum * 3 && whiteOnDarkSum > 1000,
              $"lightInk={lightInkSum}, heavyInk={heavyInkSum} ({(double)heavyInkSum / Math.Max(1, lightInkSum):F1}x), whiteOnDark={whiteOnDarkSum}");

        // Incremental chunked sprite collection == full one-shot sprite collection
        var fullSprites = new List<StampRenderer.SpriteCmd>();
        StampRenderer.CollectSprites(rampNewA, Vector2.Zero, 0, rampNewA.Points.Count, 0f,
            Color.FromArgb(255, 26, 26, 26), 1f, PenQualityLevel.Normal, fullSprites);

        var incSprites = new List<StampRenderer.SpriteCmd>();
        float runningArc = 0f;
        int cursor = 1;
        while (cursor < rampNewA.Points.Count)
        {
            int next = Math.Min(rampNewA.Points.Count, cursor + 3);
            (_, _, runningArc) = StampRenderer.CollectSprites(
                rampNewA, Vector2.Zero, cursor, next, runningArc,
                Color.FromArgb(255, 26, 26, 26), 1f, PenQualityLevel.Normal, incSprites);
            cursor = next;
        }

        bool incExact = fullSprites.Count == incSprites.Count && fullSprites.Count > 50;
        if (incExact)
        {
            for (int i = 0; i < fullSprites.Count; i++)
            {
                if (Vector2.Distance(fullSprites[i].Position, incSprites[i].Position) > 1e-4f ||
                    fullSprites[i].SourceRect != incSprites[i].SourceRect ||
                    MathF.Abs(fullSprites[i].Rotation - incSprites[i].Rotation) > 1e-4f ||
                    Vector4.Distance(fullSprites[i].PremulTint, incSprites[i].PremulTint) > 1e-5f)
                {
                    incExact = false;
                    break;
                }
            }
        }
        Check("Incremental wet-path chunked walk produces identical sprites to full commit bake",
              incExact, $"sprites={fullSprites.Count}");

        // ArcStart eraser-cut grain continuity: cut straight stamped stroke at midpoint,
        // verify right fragment's sprites match parent stroke's sprites over x >= 130
        var straightPts = new List<StrokePoint>();
        for (int i = 0; i <= 40; i++) straightPts.Add(new StrokePoint(20f + i * 5f, 50f, 0.7f));
        var straightParent = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 314159, Size = 6f, Sens = 1f, Points = straightPts };
        var cutFrags = StrokeFragmenter.Split(straightParent, EraserStyle.HardMask, new Vector2(120f, 30f), new Vector2(120f, 70f), 8f);

        var parentSprites = new List<StampRenderer.SpriteCmd>();
        var rightFragSprites = new List<StampRenderer.SpriteCmd>();
        StampRenderer.CollectSprites(straightParent, Vector2.Zero, 0, straightParent.Points.Count, 0f, Colors.Black, 1f, PenQualityLevel.Normal, parentSprites);
        if (cutFrags is { Count: 2 })
            StampRenderer.CollectSprites(cutFrags[1], Vector2.Zero, 0, cutFrags[1].Points.Count, cutFrags[1].ArcStart, Colors.Black, 1f, PenQualityLevel.Normal, rightFragSprites);

        var tailParent = parentSprites.Where(sp => sp.Position.X >= 145f).ToList();
        var tailFrag = rightFragSprites.Where(sp => sp.Position.X >= 145f).ToList();
        bool arcCutExact = tailParent.Count == tailFrag.Count && tailParent.Count > 20;
        if (arcCutExact)
        {
            for (int i = 0; i < tailParent.Count; i++)
            {
                if (Vector2.Distance(tailParent[i].Position, tailFrag[i].Position) > 1e-4f ||
                    tailParent[i].SourceRect != tailFrag[i].SourceRect)
                {
                    arcCutExact = false;
                    break;
                }
            }
        }
        Check("Erased fragment carrying ArcStart preserves exact grain positions & shapes past the cut",
              arcCutExact, $"tailSprites={tailFrag.Count}");

        // Quality levels Fast < Normal < High sprite count
        var spFast = new List<StampRenderer.SpriteCmd>();
        var spNorm = new List<StampRenderer.SpriteCmd>();
        var spHigh = new List<StampRenderer.SpriteCmd>();
        StampRenderer.CollectSprites(rampNewA, Vector2.Zero, 0, rampNewA.Points.Count, 0f, Colors.Black, 1f, PenQualityLevel.Fast, spFast);
        StampRenderer.CollectSprites(rampNewA, Vector2.Zero, 0, rampNewA.Points.Count, 0f, Colors.Black, 1f, PenQualityLevel.Normal, spNorm);
        StampRenderer.CollectSprites(rampNewA, Vector2.Zero, 0, rampNewA.Points.Count, 0f, Colors.Black, 1f, PenQualityLevel.High, spHigh);
        Check("PenQualityLevel scales sprite density monotonically (Fast < Normal < High)",
              spFast.Count > 0 && spFast.Count < spNorm.Count && spNorm.Count < spHigh.Count,
              $"Fast={spFast.Count}, Normal={spNorm.Count}, High={spHigh.Count}");
    }

    // =======================================================================
    // 6. Step 2 Section 3 Performance Budgets & 96 MB LRU Cache Proof
    // =======================================================================
    {
        var inkCol = Color.FromArgb(255, 26, 26, 26);

        // Budget 1: Wet stroke incremental drawing (<= 3.0 ms/frame budget, < 1.0 ms aim)
        using var wetRt = new CanvasRenderTarget(device, 1024, 512, 96f);
        using var wetBuf = new WetStampBuffer();
        var wetPts = new List<StrokePoint>(404) { new(30f, 240f, 0.35f) };
        var wetStroke = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 555123, Color = "#1A1A1A", Size = 6f, Sens = 1f, Points = wetPts };

        // Warmup GPU sprite batch & pooled tile
        wetPts.Add(new StrokePoint(33f, 241f, 0.4f));
        using (var wds = wetRt.CreateDrawingSession())
        {
            wds.Clear(Colors.White);
            wetBuf.DrawIncremental(wds, wetRt, wetStroke, inkCol, PenQualityLevel.Normal, 1f);
        }
        _ = wetRt.GetPixelBytes(0, 0, 1, 1);
        wetBuf.Reset();
        wetPts.Clear();
        wetPts.Add(new StrokePoint(30f, 240f, 0.35f));

        // Measure wet frames on a fresh-segment clip target (256x256, matching OnPointerMoved's
        // invalidated fresh-segment rect) and flush D3D11 once at the end of the 100-frame stream
        using var wetSegRt = new CanvasRenderTarget(device, 256, 256, 96f);
        const int wetFrames = 100;
        const int newPtsPerFrame = 4;
        int totalWetStamps = 0;
        var swWet = Stopwatch.StartNew();

        for (int f = 0; f < wetFrames; f++)
        {
            for (int k = 0; k < newPtsPerFrame; k++)
            {
                int idx = wetPts.Count;
                float t = idx / 400f;
                wetPts.Add(new StrokePoint(
                    30f + t * 920f,
                    240f + 95f * MathF.Sin(t * MathF.Tau * 3f),
                    0.2f + 0.75f * MathF.Sin(t * MathF.PI)));
            }
            var head = wetPts[^1];
            using (var ds = wetSegRt.CreateDrawingSession())
            {
                ds.Clear(Colors.White);
                ds.Transform = Matrix3x2.CreateTranslation(128f - head.X, 128f - head.Y);
                var (st, _) = wetBuf.DrawIncremental(ds, wetSegRt, wetStroke, inkCol, PenQualityLevel.Normal, 1f);
                totalWetStamps += st;
            }
        }
        _ = wetSegRt.GetPixelBytes(0, 0, 1, 1);
        swWet.Stop();
        double wetAvgMs = swWet.Elapsed.TotalMilliseconds / wetFrames;
        Console.WriteLine($"BENCHMARK [WetStroke Pencil Rv=1, {newPtsPerFrame} new pts/frame over {wetFrames} frames]: avg={wetAvgMs:F3} ms/frame (budget <= 3.0 ms, aim < 1.0 ms; totalStamps={totalWetStamps})");
        Check("Section 3 Budget — Wet stroke incremental frame time <= 3.0 ms",
              wetAvgMs <= 3.0 && totalWetStamps > 500,
              $"avg={wetAvgMs:F3} ms/frame, totalStamps={totalWetStamps}");

        // Budget 2: Commit bake for a 2,000-stamp Pencil stroke (<= 25.0 ms budget)
        // At Size=6, spacing = 0.72 world px -> 2,000 stamps = 1,440 world px arc length
        var commitPts = new List<StrokePoint>(601);
        for (int i = 0; i <= 600; i++)
        {
            float t = i / 600f;
            commitPts.Add(new StrokePoint(
                40f + t * 1360f,
                180f + 75f * MathF.Sin(t * MathF.Tau * 2.5f),
                0.25f + 0.75f * MathF.Sin(t * MathF.PI)));
        }
        var commitStroke = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 909090, Color = "#1A1A1A", Size = 6f, Sens = 1f, Points = commitPts };

        using var cache = new StrokeBitmapCache();
        Check("StrokeBitmapCache default cap is 96 MB",
              cache.MaxBytes == 96L * 1024 * 1024, $"{cache.MaxBytes / (1024 * 1024)} MB");

        const int commitRuns = 5;
        double commitBestOrAvgMs = 0;
        int commitStamps = 0, commitSprites = 0;
        for (int r = 0; r < commitRuns; r++)
        {
            cache.Clear();
            var swCommit = Stopwatch.StartNew();
            (commitStamps, commitSprites) = cache.WarmBake(device, commitStroke, inkCol, PenQualityLevel.Normal, 1f);
            _ = wetRt.GetPixelBytes(0, 0, 1, 1); // ensure GPU queue flush
            swCommit.Stop();
            commitBestOrAvgMs += swCommit.Elapsed.TotalMilliseconds;
        }
        double commitAvgMs = commitBestOrAvgMs / commitRuns;
        Console.WriteLine($"BENCHMARK [CommitBake Pencil Rv=1, {commitStamps} stamps / {commitSprites} sprites]: {commitAvgMs:F2} ms (budget <= 25.0 ms)");
        Check("Section 3 Budget — Commit bake for ~2,000-stamp stroke <= 25.0 ms",
              commitStamps >= 1950 && commitAvgMs <= 25.0,
              $"{commitAvgMs:F2} ms for {commitStamps} stamps ({commitSprites} sprites)");

        // Budget 3 & 4: Dense page of 220 cached stamped strokes (<= 6.0 ms/frame, 0 stamps on idle & pan/zoom)
        cache.Clear();
        const int cachedPageStrokes = 220;
        var pageRng = new Random(1337);
        var stampedPage = new List<PenStroke>(cachedPageStrokes);
        for (int i = 0; i < cachedPageStrokes; i++)
        {
            float ox = (float)(pageRng.NextDouble() * 1580.0 + 40.0);
            float oy = (float)(pageRng.NextDouble() * 900.0 + 40.0);
            var pts = new List<StrokePoint>(50);
            for (int j = 0; j < 50; j++)
            {
                float t = j / 49f;
                pts.Add(new StrokePoint(
                    ox + t * 240f,
                    oy + 22f * MathF.Sin(t * MathF.Tau * 1.5f),
                    0.2f + 0.75f * MathF.Sin(t * MathF.PI)));
            }
            var st = new PenStroke
            {
                Pen = PenType.Pencil, Rv = 1, Seed = 10000 + i,
                Color = "#1A1A1A", Size = 5f, Sens = 1f, Points = pts
            };
            stampedPage.Add(st);
            cache.WarmBake(device, st, inkCol, PenQualityLevel.Normal, 1f);
        }

        using (var pageRt = new CanvasRenderTarget(device, 1920, 1080, 96f))
        {
            // Warmup frame
            using (var wds = pageRt.CreateDrawingSession())
            {
                wds.Clear(Colors.White);
                foreach (var st in stampedPage)
                    cache.DrawCached(wds, pageRt, st, Vector2.Zero, inkCol, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
            }
            _ = pageRt.GetPixelBytes(0, 0, 1, 1);

            // Measure 12 settled dense-page frames with single end-of-batch GPU flush
            cache.ResetFrameStats();
            const int pageFrames = 12;
            var swPage = Stopwatch.StartNew();
            for (int f = 0; f < pageFrames; f++)
            {
                using (var ds = pageRt.CreateDrawingSession())
                {
                    ds.Clear(Colors.White);
                    foreach (var st in stampedPage)
                        cache.DrawCached(ds, pageRt, st, Vector2.Zero, inkCol, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
                }
            }
            _ = pageRt.GetPixelBytes(0, 0, 1, 1);
            swPage.Stop();
            double pageMs = swPage.Elapsed.TotalMilliseconds / pageFrames;
            int idleStamps = cache.LastFrameStamps;
            int idleBakes = cache.LastFrameBakes;
            double cacheMb = cache.CurrentBytes / (1024.0 * 1024.0);
            Console.WriteLine($"BENCHMARK [DenseStampedPage {cachedPageStrokes} cached Pencil strokes @ 1920x1080]: {pageMs:F2} ms/frame, newStamps={idleStamps}, cache={cacheMb:F1} MB / 96 MB (budget <= 6.0 ms, 0 stamps)");
            Check("Section 3 Budget — Dense page (220 cached stamped strokes) <= 6.0 ms/frame with 0 idle stamps",
                  pageMs <= 6.0 && idleStamps == 0 && idleBakes == 0 && cache.EntryCount == cachedPageStrokes,
                  $"{pageMs:F2} ms/frame, stamps={idleStamps}, entries={cache.EntryCount}, mem={cacheMb:F1} MB");

            // Budget 4: Pan & zoom to 2.2x with isPanningOrZooming=true -> MUST do 0 stamps!
            cache.ResetFrameStats();
            var swPanZoom = Stopwatch.StartNew();
            using (var pzDs = pageRt.CreateDrawingSession())
            {
                pzDs.Clear(Colors.White);
                pzDs.Transform = Matrix3x2.CreateScale(2.2f) * Matrix3x2.CreateTranslation(-300f, -200f);
                foreach (var st in stampedPage)
                    cache.DrawCached(pzDs, pageRt, st, Vector2.Zero, inkCol, 1f, PenQualityLevel.Normal, 2.2f, isPanningOrZooming: true);
            }
            _ = pageRt.GetPixelBytes(0, 0, 1, 1);
            swPanZoom.Stop();
            int panZoomStamps = cache.LastFrameStamps;
            bool needsSharpAfterZoom = cache.NeedsLodRefresh(2.2f);
            Console.WriteLine($"BENCHMARK [PanZoom 2.2x active frame across {cachedPageStrokes} strokes]: {swPanZoom.Elapsed.TotalMilliseconds:F2} ms, newStamps={panZoomStamps} (budget: 0 stamps)");
            Check("Section 3 Budget — Pan and zoom frame emits 0 stamps and schedules sharp LOD refresh on settle",
                  panZoomStamps == 0 && cache.LastFrameBakes == 0 && needsSharpAfterZoom,
                  $"{swPanZoom.Elapsed.TotalMilliseconds:F2} ms, stamps={panZoomStamps}, needsLodRefresh={needsSharpAfterZoom}");
        }

        // Budget 5: LRU memory cap eviction & transparent re-bake when next visible
        using var smallCache = new StrokeBitmapCache(maxBytes: 6L * 1024 * 1024); // 6 MB cap
        using var lruRt = new CanvasRenderTarget(device, 800, 600, 96f);
        for (int i = 0; i < 60; i++)
            smallCache.WarmBake(device, stampedPage[i], inkCol, PenQualityLevel.Normal, 2.0f);

        bool capRespected = smallCache.CurrentBytes <= smallCache.MaxBytes && smallCache.TotalEvictions > 0;
        bool oldestEvicted = !smallCache.IsCached(stampedPage[0].Id);
        smallCache.ResetFrameStats();
        using (var lds = lruRt.CreateDrawingSession())
        {
            lds.Clear(Colors.White);
            smallCache.DrawCached(lds, lruRt, stampedPage[0], Vector2.Zero, inkCol, 1f, PenQualityLevel.Normal, 2.0f, isPanningOrZooming: false);
        }
        bool rebakedCleanly = smallCache.IsCached(stampedPage[0].Id) && smallCache.LastFrameBakes == 1 && smallCache.CurrentBytes <= smallCache.MaxBytes;
        Check("Section 3 Budget — LRU cache enforces byte cap, evicts oldest bitmaps, and re-bakes evicted stroke on next draw",
              capRespected && oldestEvicted && rebakedCleanly,
              $"bytes={smallCache.CurrentBytes}/{smallCache.MaxBytes}, evictions={smallCache.TotalEvictions}, rebaked={rebakedCleanly}");
    }

    // =======================================================================
    // 7. Step 2 Settings Persistence & Export Parity (PNG / SVG / Vector PDF)
    // =======================================================================
    {
        // PenQuality in Library + LibraryStore.SettingFields mirror
        var qLib = LibraryStore.Load();
        bool defaultNormal = qLib.PenQuality == "Normal" && PenRenderVersion.ParseQuality(qLib.PenQuality) == PenQualityLevel.Normal;
        qLib.PenQuality = "High";
        LibraryStore.PersistSettings(qLib);
        string settingsJson = File.ReadAllText(Path.Combine(scratch, "settings.json"), Encoding.UTF8);
        bool mirroredInSettings = settingsJson.Contains("\"PenQuality\"", StringComparison.Ordinal) &&
                                  settingsJson.Contains("\"High\"", StringComparison.Ordinal);
        bool tolerantUnknown = PenRenderVersion.ParseQuality("UnknownFutureMode") == PenQualityLevel.Normal;
        qLib.PenQuality = "Normal";
        LibraryStore.PersistSettings(qLib);
        Check("PenQuality defaults to Normal, rides LibraryStore.SettingFields in settings.json, and tolerates unknown strings",
              defaultNormal && mirroredInSettings && tolerantUnknown);

        // Export parity: vector-only page produces byte-identical PDF & SVG; page with stamped Pencil embeds RGBA mark in both SVG and PDF (/SMask)
        var exportPts = new List<StrokePoint>();
        for (int i = 0; i <= 50; i++)
        {
            float t = i / 50f;
            exportPts.Add(new StrokePoint(60f + t * 180f, 80f + 18f * MathF.Sin(t * 6f), 0.25f + 0.70f * t));
        }
        var exportStroke = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 246810, Color = "#1F4FD8", Size = 6f, Sens = 1f, Points = exportPts };
        var exportImg = StampRenderer.RenderExportImage(device, exportStroke, ColorUtil.Parse(exportStroke.Color), 1f, PenQualityLevel.Normal);

        int nonZeroAlphaPx = 0;
        if (exportImg != null)
        {
            for (int i = 3; i < exportImg.Bgra8.Length; i += 4)
                if (exportImg.Bgra8[i] > 0) nonZeroAlphaPx++;
        }

        var plainPaths = new List<PdfVectorPath>
        {
            new(new List<(float, float)> { (20f, 20f), (120f, 40f) }, "#1A1A1A", 2f, false, 1f)
        };
        var pgPlainA = new PdfVectorPage(320, 200, 0, 0, "#FFFFFF", plainPaths, new(), new(), new());
        var pgPlainB = new PdfVectorPage(320, 200, 0, 0, "#FFFFFF", plainPaths, new(), new(), new(), null);
        byte[] pdfPlainA = PdfExporter.CreateVector(new[] { pgPlainA });
        byte[] pdfPlainB = PdfExporter.CreateVector(new[] { pgPlainB });
        string svgPlainA = HtmlSvgExporter.PageToSvg(pgPlainA);
        string svgPlainB = HtmlSvgExporter.PageToSvg(pgPlainB);

        var pgStamped = new PdfVectorPage(320, 200, 0, 0, "#FFFFFF", plainPaths, new(), new(), new(),
            exportImg != null ? new List<PdfVectorImage> { exportImg } : null);
        byte[] pdfStamped = PdfExporter.CreateVector(new[] { pgStamped });
        string pdfText = Encoding.Latin1.GetString(pdfStamped);
        string svgStamped = HtmlSvgExporter.PageToSvg(pgStamped);

        Check("Export path: stamped Pencil renders straight-alpha export image, embeds PNG in SVG and /SMask XObject in Vector PDF, and leaves plain pages byte-identical",
              exportImg != null && nonZeroAlphaPx > 200 &&
              pdfPlainA.AsSpan().SequenceEqual(pdfPlainB) && svgPlainA == svgPlainB &&
              svgStamped.Contains("data:image/png;base64,", StringComparison.Ordinal) &&
              pdfText.Contains("/InkIm0 ", StringComparison.Ordinal) &&
              pdfText.Contains("/SMask ", StringComparison.Ordinal) &&
              pdfText.Contains("/DeviceGray", StringComparison.Ordinal),
              $"nonZeroAlphaPx={nonZeroAlphaPx}, pdfBytes={pdfStamped.Length}, svgLen={svgStamped.Length}");
    }

    // =======================================================================
    // 8. Step 3: Charcoal & Airbrush (PenType ordinals, Presets, Renders, Previews, Budgets)
    // =======================================================================
    {
        Check("PenType ordinals: Charcoal=15 and Airbrush=16 are appended at the end after Oil=14 without shifting any existing pen",
              (int)PenType.Standard == 0 && (int)PenType.FeltTip == 13 &&
              (int)PenType.Oil == 14 && (int)PenType.Charcoal == 15 && (int)PenType.Airbrush == 16 &&
              Enum.GetValues<PenType>().Length == 17);

        var seededLib = new Library();
        PenSeeding.Seed(seededLib);
        Check("PenSeeding seeds Charcoal and Airbrush presets once while keeping Ink as Pens[0]",
              seededLib.Pens.Count == 7 &&
              seededLib.Pens[0].Name == "Ink" &&
              seededLib.Pens.Any(p => p.Pen == PenType.Charcoal && p.Name == "Charcoal") &&
              seededLib.Pens.Any(p => p.Pen == PenType.Airbrush && p.Name == "Airbrush") &&
              seededLib.OverhaulPensSeeded);

        // Charcoal pressure & 3-layer grain check (black-on-white and white-on-dark)
        var charRampPts = new List<StrokePoint>(81);
        for (int i = 0; i <= 80; i++)
        {
            float t = i / 80f;
            charRampPts.Add(new StrokePoint(30f + t * 220f, 60f + 6f * MathF.Sin(t * 5f), 0.06f + 0.92f * t));
        }
        var charcoalStroke = new PenStroke
        {
            Pen = PenType.Charcoal, Rv = 1, Seed = 333444, Color = "#2B2A29", Size = 8f, Sens = 1f, Points = charRampPts
        };
        using (var charRt = new CanvasRenderTarget(device, 280, 120, 96f))
        {
            using (var ds = charRt.CreateDrawingSession())
            {
                ds.Clear(Colors.White);
                StampRenderer.DrawDirect(ds, charRt, charcoalStroke, Vector2.Zero, charcoalStroke.Points.Count, ColorUtil.Parse(charcoalStroke.Color), 1f, PenQualityLevel.Normal);
            }
            byte[] charPx = charRt.GetPixelBytes();
            long leftDark = 0, rightDark = 0;
            for (int y = 0; y < 120; y++)
            {
                for (int x = 0; x < 280; x++)
                {
                    int d = 255 - charPx[(y * 280 + x) * 4];
                    if (x is >= 35 and < 85) leftDark += d;
                    else if (x is >= 195 and < 245) rightDark += d;
                }
            }
            Check("Charcoal (Rv=1) renders crumbly layered grain that widens and darkens under heavy pressure",
                  leftDark > 500 && rightDark > leftDark * 2,
                  $"leftDark={leftDark}, rightDark={rightDark} ({(double)rightDark / Math.Max(1, leftDark):F1}x)");
        }

        // Airbrush dwell/speed check: slow closely-spaced path builds denser ink than fast widely-spaced path over identical length & pressure
        var slowPts = new List<StrokePoint>();
        for (int i = 0; i <= 200; i++) slowPts.Add(new StrokePoint(30f + i * 0.9f, 50f, 0.65f)); // 0.9 px gap -> speed ~ 0
        var fastPts = new List<StrokePoint>();
        for (int i = 0; i <= 20; i++) fastPts.Add(new StrokePoint(30f + i * 9.0f, 50f, 0.65f));  // 9.0 px gap -> speed = 1

        var airSlow = new PenStroke { Pen = PenType.Airbrush, Rv = 1, Seed = 654321, Color = "#3B6EA5", Size = 10f, Sens = 1f, Points = slowPts };
        var airFast = new PenStroke { Pen = PenType.Airbrush, Rv = 1, Seed = 654321, Color = "#3B6EA5", Size = 10f, Sens = 1f, Points = fastPts };
        long SumAirInk(PenStroke st)
        {
            using var rt = new CanvasRenderTarget(device, 240, 100, 96f);
            using (var ds = rt.CreateDrawingSession())
            {
                ds.Clear(Colors.White);
                StampRenderer.DrawDirect(ds, rt, st, Vector2.Zero, st.Points.Count, ColorUtil.Parse(st.Color), 1f, PenQualityLevel.Normal);
            }
            byte[] px = rt.GetPixelBytes();
            long sum = 0;
            for (int i = 0; i < px.Length; i += 4) sum += (255 - px[i + 2]); // R channel absorption of blue spray
            return sum;
        }
        long slowInk = SumAirInk(airSlow);
        long fastInk = SumAirInk(airFast);
        Check("Airbrush (Rv=1) builds up denser soft spray when lingering/slow than when moving fast at equal pressure",
              fastInk > 1000 && slowInk > (long)(fastInk * 1.25),
              $"slowInk={slowInk}, fastInk={fastInk} ({(double)slowInk / Math.Max(1, fastInk):F2}x)");

        // Charcoal & Airbrush commit bake budgets (~2,000 stamps <= 25 ms)
        using (var step3Cache = new StrokeBitmapCache())
        using (var syncRt = new CanvasRenderTarget(device, 32, 32, 96f))
        {
            // Charcoal Size=8 -> spacing 1.44 -> ~2,000 stamps = ~2,880 px arc
            var char2kPts = new List<StrokePoint>(641);
            for (int i = 0; i <= 640; i++)
            {
                float t = i / 640f;
                char2kPts.Add(new StrokePoint(40f + t * 1720f, 220f + 165f * MathF.Sin(t * MathF.Tau * 3f), 0.25f + 0.70f * MathF.Sin(t * MathF.PI)));
            }
            var char2k = new PenStroke { Pen = PenType.Charcoal, Rv = 1, Seed = 112233, Color = "#2B2A29", Size = 8f, Sens = 1f, Points = char2kPts };
            // Warmup once, then average 3 commit bakes
            step3Cache.WarmBake(device, char2k, ColorUtil.Parse(char2k.Color), PenQualityLevel.Normal, 1f);
            _ = syncRt.GetPixelBytes(0, 0, 1, 1);
            int cStamps = 0, cSprites = 0;
            double charTotalMs = 0;
            for (int r = 0; r < 3; r++)
            {
                step3Cache.Clear();
                var swChar = Stopwatch.StartNew();
                (cStamps, cSprites) = step3Cache.WarmBake(device, char2k, ColorUtil.Parse(char2k.Color), PenQualityLevel.Normal, 1f);
                _ = syncRt.GetPixelBytes(0, 0, 1, 1);
                swChar.Stop();
                charTotalMs += swChar.Elapsed.TotalMilliseconds;
            }
            double charAvgMs = charTotalMs / 3.0;

            // Airbrush Size=10 -> spacing 2.20 -> ~2,000 stamps = ~4,400 px arc
            var air2kPts = new List<StrokePoint>(801);
            for (int i = 0; i <= 800; i++)
            {
                float t = i / 800f;
                air2kPts.Add(new StrokePoint(40f + t * 1760f, 300f + 230f * MathF.Sin(t * MathF.Tau * 4.5f), 0.30f + 0.65f * MathF.Sin(t * MathF.PI)));
            }
            var air2k = new PenStroke { Pen = PenType.Airbrush, Rv = 1, Seed = 445566, Color = "#3B6EA5", Size = 10f, Sens = 1f, Points = air2kPts };
            step3Cache.WarmBake(device, air2k, ColorUtil.Parse(air2k.Color), PenQualityLevel.Normal, 1f);
            _ = syncRt.GetPixelBytes(0, 0, 1, 1);
            int aStamps = 0, aSprites = 0;
            double airTotalMs = 0;
            for (int r = 0; r < 3; r++)
            {
                step3Cache.Clear();
                var swAir = Stopwatch.StartNew();
                (aStamps, aSprites) = step3Cache.WarmBake(device, air2k, ColorUtil.Parse(air2k.Color), PenQualityLevel.Normal, 1f);
                _ = syncRt.GetPixelBytes(0, 0, 1, 1);
                swAir.Stop();
                airTotalMs += swAir.Elapsed.TotalMilliseconds;
            }
            double airAvgMs = airTotalMs / 3.0;

            Console.WriteLine($"BENCHMARK [CommitBake Charcoal Rv=1, {cStamps} stamps / {cSprites} sprites]: {charAvgMs:F2} ms (budget <= 25.0 ms)");
            Console.WriteLine($"BENCHMARK [CommitBake Airbrush Rv=1, {aStamps} stamps / {aSprites} sprites]: {airAvgMs:F2} ms (budget <= 25.0 ms)");
            Check("Section 3 Budget — Charcoal and Airbrush ~2,000-stamp commit bakes <= 25.0 ms",
                  cStamps >= 1800 && aStamps >= 1800 &&
                  charAvgMs <= 25.0 && airAvgMs <= 25.0,
                  $"Charcoal={charAvgMs:F2} ms ({cStamps} stamps), Airbrush={airAvgMs:F2} ms ({aStamps} stamps)");
        }

        // TODO 13.2 Preview engine check: DialPenPreview builds real dab strokes (Rv=1, PreviewSeed) for Pencil, Charcoal, and Airbrush
        var pPencil = DialPenPreview.Build(new PenPreset { Pen = PenType.Pencil, Size = 6f, Sens = 1f }, Color.FromArgb(255, 30, 30, 30), false, PenRenderVersion.MaxStampWidth);
        var pChar = DialPenPreview.Build(new PenPreset { Pen = PenType.Charcoal, Size = 8f, Sens = 1f }, Color.FromArgb(255, 30, 30, 30), false, PenRenderVersion.MaxStampWidth);
        var pAir = DialPenPreview.Build(new PenPreset { Pen = PenType.Airbrush, Size = 14f, Sens = 1f }, Color.FromArgb(255, 59, 110, 165), false, PenRenderVersion.MaxStampWidth);

        byte[] RenderPreviewDab(PenStroke dab)
        {
            using var rt = new CanvasRenderTarget(device, 46, 46, 96f);
            using (var ds = rt.CreateDrawingSession())
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(46f / (float)DialPenPreview.Box);
                StampRenderer.DrawDirect(ds, rt, dab, Vector2.Zero, dab.Points.Count, ColorUtil.Parse(dab.Color), 1f, PenQualityLevel.Normal);
            }
            return rt.GetPixelBytes();
        }
        byte[] dabPx1 = RenderPreviewDab(pPencil);
        byte[] dabPx2 = RenderPreviewDab(pChar);
        byte[] dabPx3 = RenderPreviewDab(pAir);
        Check("TODO 13.2 Previews: DialPenPreview builds Rv=1 seeded dabs for Pencil, Charcoal and Airbrush that render distinct real marks",
              pPencil.Rv == 1 && pChar.Rv == 1 && pAir.Rv == 1 &&
              pPencil.Seed == PenRenderVersion.PreviewSeed &&
              dabPx1.Any(b => b > 0) && dabPx2.Any(b => b > 0) && dabPx3.Any(b => b > 0) &&
              !dabPx1.AsSpan().SequenceEqual(dabPx2) && !dabPx2.AsSpan().SequenceEqual(dabPx3));
    }

    // =======================================================================
    // 9. Item 4: Data Safety (Unknown future PenType/Rv & Older Quill build simulation)
    // =======================================================================
    {
        // Unknown future PenType=999 and unknown future Rv=99 load from JSON and render non-empty ink without throwing
        string futureJson = "{\"Id\":\"" + Guid.NewGuid() + "\",\"Pen\":999,\"Color\":\"#1A1A1A\",\"Size\":5,\"Sens\":1,\"Rv\":99,\"Seed\":777,\"Points\":[{\"X\":10,\"Y\":20,\"Pressure\":0.5},{\"X\":90,\"Y\":40,\"Pressure\":0.7}]}";
        var futurePenStroke = JsonSerializer.Deserialize<PenStroke>(futureJson)!;

        string futureRvPencilJson = "{\"Id\":\"" + Guid.NewGuid() + "\",\"Pen\":4,\"Color\":\"#1A1A1A\",\"Size\":5,\"Sens\":1,\"Rv\":99,\"Seed\":777,\"Points\":[{\"X\":10,\"Y\":20,\"Pressure\":0.5},{\"X\":90,\"Y\":40,\"Pressure\":0.7}]}";
        var futureRvPencil = JsonSerializer.Deserialize<PenStroke>(futureRvPencilJson)!;

        using var safetyRt = new CanvasRenderTarget(device, 120, 70, 96f);
        byte[] pxFuturePen, pxFutureRv;
        using (var ds = safetyRt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            if (PenRenderVersion.UsesStampEngine(futurePenStroke))
                StampRenderer.DrawDirect(ds, safetyRt, futurePenStroke, Vector2.Zero, futurePenStroke.Points.Count, Colors.Black, 1f, PenQualityLevel.Normal);
            else
                LegacyStrokeRenderer.Draw(ds, safetyRt, futurePenStroke, Vector2.Zero, futurePenStroke.Points.Count, Colors.Black, 1f);
        }
        pxFuturePen = safetyRt.GetPixelBytes();

        using (var ds = safetyRt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            if (PenRenderVersion.UsesStampEngine(futureRvPencil))
                StampRenderer.DrawDirect(ds, safetyRt, futureRvPencil, Vector2.Zero, futureRvPencil.Points.Count, Colors.Black, 1f, PenQualityLevel.Normal);
            else
                LegacyStrokeRenderer.Draw(ds, safetyRt, futureRvPencil, Vector2.Zero, futureRvPencil.Points.Count, Colors.Black, 1f);
        }
        pxFutureRv = safetyRt.GetPixelBytes();

        bool futurePenDrewInk = false, futureRvDrewInk = false;
        for (int i = 0; i < pxFuturePen.Length; i += 4)
        {
            if (pxFuturePen[i] < 250) futurePenDrewInk = true;
            if (pxFutureRv[i] < 250) futureRvDrewInk = true;
        }
        Check("Data safety: unknown future PenType (999) and unknown future Rv (99) deserialize cleanly and render visible fallback ink",
              (int)futurePenStroke.Pen == 999 && futureRvPencil.Rv == 99 && futurePenDrewInk && futureRvDrewInk);

        // Simulated older Quill build (189b6f4, 15-member PenType 0..14, no Rv/Seed/ArcStart) reading Charcoal (15) & Airbrush (16)
        var newPage = new NotePage();
        newPage.Strokes.Add(new PenStroke
        {
            Pen = PenType.Charcoal, Rv = 1, Seed = 12345, Color = "#2B2A29", Size = 8f,
            Points = new List<StrokePoint> { new(15f, 25f, 0.4f), new(95f, 35f, 0.8f) }
        });
        newPage.Strokes.Add(new PenStroke
        {
            Pen = PenType.Airbrush, Rv = 1, Seed = 67890, Color = "#3B6EA5", Size = 12f,
            Points = new List<StrokePoint> { new(15f, 45f, 0.4f), new(95f, 55f, 0.8f) }
        });
        string savedByNewBuild = JsonSerializer.Serialize(newPage);
        var loadedByOldBuild = JsonSerializer.Deserialize<OlderBuild189b6f4Page>(savedByNewBuild)!;

        // Render loaded strokes through verbatim Baseline189b6f4.Draw
        using (var ds = safetyRt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            foreach (var oldSt in loadedByOldBuild.Strokes)
            {
                var asStroke = new PenStroke
                {
                    Pen = (PenType)(int)oldSt.Pen,
                    Color = oldSt.Color,
                    Size = oldSt.Size,
                    Sens = oldSt.Sens,
                    Points = oldSt.Points
                };
                Baseline189b6f4.Draw(ds, safetyRt, asStroke, Vector2.Zero, asStroke.Points.Count, ColorUtil.Parse(asStroke.Color), 1f);
            }
        }
        byte[] oldBuildPx = safetyRt.GetPixelBytes();
        int oldBuildInkPx = 0;
        for (int i = 0; i < oldBuildPx.Length; i += 4)
            if (oldBuildPx[i] < 250 || oldBuildPx[i + 2] < 250) oldBuildInkPx++;

        Check("Older build (189b6f4) compatibility: loads library with Charcoal (15) & Airbrush (16) without error and falls back to solid round-capped lines of width s.Size",
              loadedByOldBuild.Strokes.Count == 2 &&
              (int)loadedByOldBuild.Strokes[0].Pen == 15 &&
              (int)loadedByOldBuild.Strokes[1].Pen == 16 &&
              oldBuildInkPx > 400,
              $"oldBuildStrokes={loadedByOldBuild.Strokes.Count}, fallbackInkPixels={oldBuildInkPx}");
    }
}
finally
{
    try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); } catch { }
}

// Verify owner folders were untouched
DateTime? docsLibWriteAfter = File.Exists(Path.Combine(docsQuill, "library.json"))
    ? File.GetLastWriteTimeUtc(Path.Combine(docsQuill, "library.json")) : null;
DateTime? syncCursorWriteAfter = File.Exists(Path.Combine(localQuill, "synccursors.json"))
    ? File.GetLastWriteTimeUtc(Path.Combine(localQuill, "synccursors.json")) : null;
Check("Isolation held: Documents\\Quill, %LOCALAPPDATA%\\Quill, and %TEMP% scratch cleaned up",
      docsLibWriteBefore == docsLibWriteAfter && syncCursorWriteBefore == syncCursorWriteAfter && !Directory.Exists(scratch));

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {log.Count} CHECKS PASSED" : $"{failures} OF {log.Count} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

// ===========================================================================
// Verbatim 189b6f4 reference renderer for pixel-equality verification
// ===========================================================================
static class Baseline189b6f4
{
    private static readonly CanvasStrokeStyle RoundStyle = new()
    {
        StartCap = CanvasCapStyle.Round,
        EndCap = CanvasCapStyle.Round,
        LineJoin = CanvasLineJoin.Round
    };
    private static readonly CanvasStrokeStyle FlatStyle = new()
    {
        StartCap = CanvasCapStyle.Flat,
        EndCap = CanvasCapStyle.Flat,
        LineJoin = CanvasLineJoin.Round
    };

    public static void Draw(CanvasDrawingSession ds, ICanvasResourceCreator rc, PenStroke s,
        Vector2 offset, int n, Color color, float lm)
    {
        var pts = s.Points;
        if (n == 0) return;
        if (lm <= 0f) return;

        float op = Math.Clamp((s.Opacity ?? 1f) * lm, 0.02f, 1f);
        byte Al(int a) => (byte)Math.Clamp(a * op, 1, 255);
        color.A = Al(color.A);

        if (s.Pen == PenType.Highlighter)
        {
            color.A = Al(110);
            float hw = s.Size * 2.4f;
            if (n == 1)
            {
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, hw / 2, color);
                return;
            }
            DrawPolyline(ds, rc, pts, n, offset, color, hw, FlatStyle);
            return;
        }

        if (s.Pen == PenType.Pencil)
        {
            float prAvg = 0;
            for (int i = 0; i < n; i++) prAvg += pts[i].Pressure;
            prAvg = n > 0 ? prAvg / n : 0.5f;
            if (prAvg <= 0.01f) prAvg = 0.5f;
            float sens = s.Sens <= 0.01f ? 1f : s.Sens;
            float pw = Math.Max(0.6f, s.Size * (0.45f + 0.7f * sens * prAvg));
            if (n == 1)
            {
                var c1 = color; c1.A = Al(150);
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, Math.Max(0.6f, pw / 2), c1);
                return;
            }
            var core = color; core.A = Al(145);
            DrawPolyline(ds, rc, pts, n, offset, core, pw, RoundStyle);
            var grain = color; grain.A = Al(55);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(0.5f, 0.45f), grain, pw * 0.5f, RoundStyle);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(-0.45f, -0.4f), grain, pw * 0.45f, RoundStyle);
            return;
        }

        if (s.Pen == PenType.Crayon)
        {
            float prAvg = 0;
            for (int i = 0; i < n; i++) prAvg += pts[i].Pressure;
            prAvg = n > 0 ? prAvg / n : 0.5f;
            if (prAvg <= 0.01f) prAvg = 0.5f;
            float sens = s.Sens <= 0.01f ? 1f : s.Sens;
            float cw = Math.Max(1.2f, s.Size * (0.9f + 0.7f * sens * prAvg));
            if (n == 1)
            {
                var c1 = color; c1.A = Al(220);
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, Math.Max(1f, cw / 2), c1);
                return;
            }
            var coreC = color; coreC.A = Al(210);
            DrawPolyline(ds, rc, pts, n, offset, coreC, cw, RoundStyle);
            var gr = color; gr.A = Al(70);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(0.8f, 0.7f), gr, cw * 0.55f, RoundStyle);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(-0.7f, -0.6f), gr, cw * 0.5f, RoundStyle);
            DrawPolyline(ds, rc, pts, n, offset + new Vector2(0.2f, -0.8f), gr, cw * 0.4f, RoundStyle);
            return;
        }

        if (s.Pen == PenType.Watercolor)
        {
            var wc = color; wc.A = Al(70);
            float ww = Math.Max(1.5f, s.Size * 2.2f);
            if (n == 1)
            {
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, ww / 2, wc);
                return;
            }
            var wc2 = color; wc2.A = Al(42);
            DrawPolyline(ds, rc, pts, n, offset, wc2, ww * 1.5f, RoundStyle);
            DrawPolyline(ds, rc, pts, n, offset, wc, ww, RoundStyle);
            return;
        }

        if (s.Pen == PenType.Monoline)
        {
            float mw = Math.Max(0.6f, s.Size);
            if (n == 1)
            {
                ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, mw / 2, color);
                return;
            }
            DrawPolyline(ds, rc, pts, n, offset, color, mw, RoundStyle);
            return;
        }

        if (s.Pen == PenType.Marker) color.A = Al(235);
        else if (s.Pen == PenType.Ballpoint) color.A = Al(240);

        if (n == 1)
        {
            float w0 = SegmentWidth(s, pts[0], pts[0], 0);
            ds.FillCircle(new Vector2(pts[0].X, pts[0].Y) + offset, Math.Max(0.6f, w0 / 2), color);
            return;
        }

        for (int i = 1; i < n; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            float w = SegmentWidth(s, a, b, i);
            ds.DrawLine(new Vector2(a.X, a.Y) + offset, new Vector2(b.X, b.Y) + offset, color, w, RoundStyle);
        }
    }

    private static void DrawPolyline(CanvasDrawingSession ds, ICanvasResourceCreator rc,
        List<StrokePoint> pts, int n, Vector2 offset, Color color, float width, CanvasStrokeStyle style)
    {
        if (n < 2) return;
        using var pb = new CanvasPathBuilder(rc);
        pb.BeginFigure(new Vector2(pts[0].X, pts[0].Y) + offset);
        for (int i = 1; i < n; i++)
            pb.AddLine(new Vector2(pts[i].X, pts[i].Y) + offset);
        pb.EndFigure(CanvasFigureLoop.Open);
        using var geo = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(geo, color, width, style);
    }

    private static float SegmentWidth(PenStroke s, StrokePoint a, StrokePoint b, int index)
    {
        float pr = (a.Pressure + b.Pressure) * 0.5f;
        if (pr <= 0.01f) pr = 0.5f;
        if (s.PressureCurve is { Count: >= 3 } pc)
        {
            float t = Math.Clamp(pr, 0f, 1f);
            if (pc.Count >= 6)
            {
                Span<float> xs = stackalloc float[5] { 0f, pc[0], pc[2], pc[4], 1f };
                Span<float> ys = stackalloc float[5] { 0f, pc[1], pc[3], pc[5], 1f };
                pr = ys[4];
                for (int k = 1; k < 5; k++)
                    if (t <= xs[k])
                    {
                        float dx = Math.Max(1e-4f, xs[k] - xs[k - 1]);
                        pr = ys[k - 1] + (ys[k] - ys[k - 1]) * (t - xs[k - 1]) / dx;
                        break;
                    }
            }
            else
            {
                float mid = pc[1];
                pr = 2f * (1f - t) * t * mid + t * t;
            }
        }
        float sens = s.Sens <= 0.01f ? 1f : s.Sens;
        switch (s.Pen)
        {
            case PenType.Pencil:
            {
                float jitter = 0.82f + 0.36f * (((uint)(index * 2654435761) % 1000) / 1000f);
                return Math.Max(0.4f, s.Size * (0.4f + 0.7f * sens * pr) * jitter);
            }
            case PenType.Marker:
            {
                double angM = Math.Atan2(b.Y - a.Y, b.X - a.X);
                float nibM = (float)Math.Abs(Math.Sin(angM - 0.78));
                return Math.Max(1f, s.Size * (0.5f + 1.25f * nibM));
            }
            case PenType.Calligraphy:
            {
                double angC = Math.Atan2(b.Y - a.Y, b.X - a.X);
                float nibC = (float)Math.Abs(Math.Sin(angC - 0.7));
                return Math.Max(0.35f, s.Size * (0.2f + 1.75f * nibC) * (0.4f + 0.95f * sens * pr));
            }
            case PenType.Standard:
                return Math.Max(0.5f, s.Size * (0.5f + 1.0f * sens * pr));
            case PenType.Brush:
                return Math.Max(0.4f, s.Size * (0.12f + 3.2f * sens * pr * pr));
            case PenType.Fountain:
            {
                double ang = Math.Atan2(b.Y - a.Y, b.X - a.X);
                float nib = (float)Math.Abs(Math.Sin(ang - 0.7));
                float contrast = 0.22f + 1.15f * nib;
                float press = 0.78f + 0.5f * sens * pr;
                return Math.Max(0.5f, s.Size * 0.62f * contrast * press);
            }
            case PenType.Rollerball:
                return Math.Max(0.4f, s.Size * (0.7f + 0.5f * sens * pr));
            case PenType.Gel:
                return Math.Max(0.6f, s.Size * (0.85f + 0.5f * sens * pr));
            case PenType.Ballpoint:
                return Math.Max(0.35f, s.Size * (0.55f + 0.6f * sens * pr));
            case PenType.FeltTip:
                return Math.Max(1f, s.Size * (0.95f + 0.35f * sens * pr));
            default:
                return s.Size;
        }
    }
}

// ===========================================================================
// Verbatim 189b6f4 15-member PenType & stroke model for older-build proof
// ===========================================================================
enum OlderBuild189b6f4PenType
{
    Standard, Brush, Fountain, Highlighter, Pencil, Marker, Calligraphy,
    Crayon, Watercolor, Monoline, Rollerball, Gel, Ballpoint, FeltTip,
    Oil
}

sealed class OlderBuild189b6f4Stroke
{
    public Guid Id { get; set; }
    public OlderBuild189b6f4PenType Pen { get; set; }
    public string Color { get; set; } = "#1A1A1A";
    public float Size { get; set; } = 3f;
    public float Sens { get; set; } = 1f;
    public List<StrokePoint> Points { get; set; } = new();
}

sealed class OlderBuild189b6f4Page
{
    public List<OlderBuild189b6f4Stroke> Strokes { get; set; } = new();
}
