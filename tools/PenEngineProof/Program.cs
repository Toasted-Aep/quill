using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    // Build a genuine 189b6f4-shaped library.json by stripping any post-189b6f4 keys
    // (PenQuality, OverhaulPensSeeded, Rv, Seed, ArcStart) from the serialized payload
    // so the test cannot pass if the new model writes any default field back onto disk.
    var preOverhaulNode = JsonNode.Parse(JsonSerializer.Serialize(oldLib, jsonOpts))!.AsObject();
    preOverhaulNode.Remove("PenQuality");
    preOverhaulNode.Remove("OverhaulPensSeeded");
    string serializedBefore = preOverhaulNode.ToJsonString(jsonOpts);
    Check("Pre-overhaul 189b6f4 library.json fixture omits PenQuality, OverhaulPensSeeded, Rv, Seed, and ArcStart",
          !serializedBefore.Contains("\"PenQuality\"", StringComparison.Ordinal) &&
          !serializedBefore.Contains("\"OverhaulPensSeeded\"", StringComparison.Ordinal) &&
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
    Check("Save round trip (Fix 6): real 189b6f4 library.json loads and saves with ZERO byte change",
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
            // Crayon, Watercolor, Brush and Ballpoint draw new strokes with the owner's picks since 2026-12-24 (CONCEPTS-REF 73, 75)
            bool picked = pt is PenType.Pencil or PenType.Crayon or PenType.Watercolor or PenType.Brush or PenType.Ballpoint;
            if (PenRenderVersion.LatestRv(pt) != (picked ? 1 : 0))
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
        // PenQuality in Library + LibraryStore.SettingFields mirror (omitted when Normal/null)
        var qLib = LibraryStore.Load();
        bool defaultNormal = qLib.PenQuality == null && PenRenderVersion.ParseQuality(qLib.PenQuality) == PenQualityLevel.Normal;
        string jsonDefault = JsonSerializer.Serialize(qLib, jsonOpts);
        bool omittedOnDefault = !jsonDefault.Contains("\"PenQuality\"", StringComparison.Ordinal);
        qLib.PenQuality = "High";
        string jsonHigh = JsonSerializer.Serialize(qLib, jsonOpts);
        bool writtenWhenHigh = jsonHigh.Contains("\"PenQuality\":\"High\"", StringComparison.Ordinal);
        LibraryStore.PersistSettings(qLib);
        string settingsJson = File.ReadAllText(Path.Combine(scratch, "settings.json"), Encoding.UTF8);
        bool mirroredInSettings = settingsJson.Contains("\"PenQuality\"", StringComparison.Ordinal) &&
                                  settingsJson.Contains("\"High\"", StringComparison.Ordinal);
        bool tolerantUnknown = PenRenderVersion.ParseQuality("UnknownFutureMode") == PenQualityLevel.Normal;
        qLib.PenQuality = "Normal";
        bool normalizedBackToNull = qLib.PenQuality == null &&
                                    !JsonSerializer.Serialize(qLib, jsonOpts).Contains("\"PenQuality\"", StringComparison.Ordinal);
        LibraryStore.PersistSettings(qLib);
        Check("PenQuality defaults to Normal (omitted in library.json), writes non-default to library & settings.json, and tolerates unknown strings",
              defaultNormal && omittedOnDefault && writtenWhenHigh && mirroredInSettings && tolerantUnknown && normalizedBackToNull);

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
        Check("PenType ordinals: Charcoal=15 and Airbrush=16 follow Oil=14, Marker 1 to 3 are 101 to 103, the pens of 75 are 104 to 117, and 17 to 100 stay free (a very early build saved pens there)",
              (int)PenType.Standard == 0 && (int)PenType.FeltTip == 13 &&
              (int)PenType.Oil == 14 && (int)PenType.Charcoal == 15 && (int)PenType.Airbrush == 16 &&
              (int)PenType.Marker1 == 101 && (int)PenType.Marker2 == 102 && (int)PenType.Marker3 == 103 &&
              !Enum.GetValues<PenType>().Any(p => (int)p is >= 17 and <= 100) &&
              string.Join(",", Enum.GetValues<PenType>().Where(p => (int)p > 103).Select(p => $"{p}={(int)p}")) ==
              "SpeedPen=104,FlowPen=105,DipPen=106,Dotted=107,Dashed=108,Pencil1=109,Pencil2=110,GraphiteStick=111,Chalk=112,OilPastel=113,DryBrush=114,Spatter=115,Hatch=116,Halftone=117" &&
              Enum.GetValues<PenType>().Length == 34);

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

            // Airbrush C Size=10 -> spacing 7.0 -> ~2,000 stamps = ~14,000 px arc
            var air2kPts = new List<StrokePoint>(1201);
            for (int i = 0; i <= 1200; i++)
            {
                float t = i / 1200f;
                air2kPts.Add(new StrokePoint(40f + t * 1760f, 300f + 240f * MathF.Sin(t * MathF.Tau * 14.5f), 0.30f + 0.65f * MathF.Sin(t * MathF.PI)));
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

    // =======================================================================
    // 10. Review 126 Regression Proofs & Benchmarks (Fixes 1-6, S1-S5, Gaps)
    // =======================================================================
    {
        string? inkPath = FindUp(Path.Combine("src", "Quill", "Controls", "InkSurface.cs"));
        string inkCode = inkPath != null ? Code(File.ReadAllText(inkPath)) : "";

        // Fix 1: CommitGesture pushes the stroke to page & undo stack BEFORE WarmBake, and guards WarmBake/Reset
        var pinFix1 = PinIn(inkCode, "private void CommitGesture(GestureEnd end)",
            "var (rv, seed, arcStart) = PenRenderVersion.ResolveStrokeStampMeta(Pen, _resumedStroke, _wetSeed);",
            "PushAction(new AddStrokeAction(stroke), _page);",
            "try { _wetStamp.Reset(); } catch { }",
            "if (PenRenderVersion.UsesStampEngine(stroke) && !DrawnAsShapes(stroke))",
            "try",
            "_strokeCache.WarmBake(_canvas, stroke,");

        // Runtime simulation: WarmBake on a disposed CanvasDevice throws, while a stroke committed first stays on the page
        var lostDevice = new CanvasDevice();
        lostDevice.Dispose();
        var committedPage = new NotePage();
        var committedStroke = new PenStroke
        {
            Pen = PenType.Pencil, Rv = 1, Seed = 10101, Color = "#1A1A1A", Size = 5f,
            Points = new List<StrokePoint> { new(10f, 10f, 0.5f), new(60f, 30f, 0.7f) }
        };
        committedPage.Strokes.Add(committedStroke);
        using var lostTestCache = new StrokeBitmapCache();
        bool warmBakeThrewOnLostDevice = false;
        try
        {
            lostTestCache.WarmBake(lostDevice, committedStroke, Colors.Black, PenQualityLevel.Normal, 1f);
        }
        catch
        {
            warmBakeThrewOnLostDevice = true;
        }
        Check("Fix 1: CommitGesture stores stroke before guarded WarmBake; device loss during WarmBake cannot drop committed ink",
              pinFix1.Ok && warmBakeThrewOnLostDevice && committedPage.Strokes.Count == 1 &&
              ReferenceEquals(committedPage.Strokes[0], committedStroke),
              pinFix1.Ok ? $"warmBakeThrewOnLostDevice={warmBakeThrewOnLostDevice}" : pinFix1.Why);

        // Fix 2: Long wet stroke at 4x zoom (> 32 tiles) never drops stamps & stays within wet frame budget
        {
            using var longWetBuf = new WetStampBuffer();
            using var tailRt = new CanvasRenderTarget(device, 256, 256, 96f);
            var longPts = new List<StrokePoint>(420) { new(0f, 100f, 0.75f) };
            var longStroke = new PenStroke
            {
                Pen = PenType.Pencil, Rv = 1, Seed = 202612, Color = "#1A1A1A", Size = 5f, Sens = 1f, Points = longPts
            };
            // Warmup pooled target
            longPts.Add(new StrokePoint(5f, 100f, 0.75f));
            using (var wds = tailRt.CreateDrawingSession())
            {
                wds.Clear(Colors.White);
                longWetBuf.DrawIncremental(wds, tailRt, longStroke, Colors.Black, PenQualityLevel.Normal, 4f);
            }
            _ = tailRt.GetPixelBytes(0, 0, 1, 1);
            longWetBuf.Reset();
            longPts.Clear();
            longPts.Add(new StrokePoint(0f, 100f, 0.75f));

            // 100 frames x 4 points/frame x 14 world px = 5,600 world px (~44 tiles at 4x zoom, well past MaxActiveTiles = 32)
            const int longFrames = 100;
            const int ptsPerFrame = 4;
            int totalLongStamps = 0;
            var swLong = Stopwatch.StartNew();
            for (int f = 0; f < longFrames; f++)
            {
                for (int k = 0; k < ptsPerFrame; k++)
                {
                    int idx = longPts.Count;
                    longPts.Add(new StrokePoint(idx * 14f, 100f + 18f * MathF.Sin(idx * 0.15f), 0.75f));
                }
                var head = longPts[^1];
                using var ds = tailRt.CreateDrawingSession();
                ds.Clear(Colors.White);
                ds.Transform = Matrix3x2.CreateTranslation(128f - head.X, 128f - head.Y);
                var (st, _) = longWetBuf.DrawIncremental(ds, tailRt, longStroke, Colors.Black, PenQualityLevel.Normal, 4f);
                totalLongStamps += st;
            }
            byte[] tailPixels = tailRt.GetPixelBytes();
            swLong.Stop();
            double longAvgMs = swLong.Elapsed.TotalMilliseconds / longFrames;
            int tailDarkPx = 0;
            for (int i = 0; i < tailPixels.Length; i += 4)
                if (tailPixels[i] < 240) tailDarkPx++;

            Console.WriteLine($"BENCHMARK [WetStrokeLong 4x zoom, 5600 world px / {longFrames} frames]: avg={longAvgMs:F3} ms/frame, tiles={longWetBuf.ActiveTileCount}, scale={longWetBuf.BakeScale:F2}, coarsens={longWetBuf.CoarsenCount}, tailInkPx={tailDarkPx}");
            Check("Fix 2: Long wet stroke at 4x zoom past 32 tiles keeps drawing to the tail with 0 dropped stamps within <= 3.0 ms/frame",
                  longWetBuf.ActiveTileCount <= 32 && longWetBuf.CoarsenCount >= 1 &&
                  longWetBuf.DroppedSpriteCount == 0 && tailDarkPx > 200 &&
                  longAvgMs <= 3.0 && totalLongStamps > 2000,
                  $"avg={longAvgMs:F3} ms/frame, tiles={longWetBuf.ActiveTileCount}, scale={longWetBuf.BakeScale:F2}, tailInkPx={tailDarkPx}");

            // Wet frame benchmarks for Charcoal & Airbrush (Review 126 test gap)
            double BenchWetPen(PenType pen, float size, int seed)
            {
                using var wb = new WetStampBuffer();
                using var rt = new CanvasRenderTarget(device, 256, 256, 96f);
                var pts = new List<StrokePoint>(260) { new(20f, 128f, 0.5f) };
                var st = new PenStroke { Pen = pen, Rv = 1, Seed = seed, Color = "#1A1A1A", Size = size, Sens = 1f, Points = pts };
                pts.Add(new StrokePoint(24f, 128f, 0.5f));
                using (var wds = rt.CreateDrawingSession()) { wds.Clear(Colors.White); wb.DrawIncremental(wds, rt, st, Colors.Black, PenQualityLevel.Normal, 1f); }
                _ = rt.GetPixelBytes(0, 0, 1, 1);
                wb.Reset(); pts.Clear(); pts.Add(new StrokePoint(20f, 128f, 0.5f));
                const int nFrames = 60;
                var sw = Stopwatch.StartNew();
                for (int f = 0; f < nFrames; f++)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        float t = pts.Count / 240f;
                        pts.Add(new StrokePoint(20f + t * 880f, 128f + 60f * MathF.Sin(t * 14f), 0.25f + 0.7f * MathF.Sin(t * MathF.PI)));
                    }
                    var hd = pts[^1];
                    using var ds = rt.CreateDrawingSession();
                    ds.Clear(Colors.White);
                    ds.Transform = Matrix3x2.CreateTranslation(128f - hd.X, 128f - hd.Y);
                    wb.DrawIncremental(ds, rt, st, Colors.Black, PenQualityLevel.Normal, 1f);
                }
                _ = rt.GetPixelBytes(0, 0, 1, 1);
                sw.Stop();
                return sw.Elapsed.TotalMilliseconds / nFrames;
            }
            double wetCharMs = BenchWetPen(PenType.Charcoal, 8f, 30303);
            double wetAirMs = BenchWetPen(PenType.Airbrush, 10f, 40404);
            Console.WriteLine($"BENCHMARK [WetStroke Charcoal Rv=1]: avg={wetCharMs:F3} ms/frame (budget <= 3.0 ms)");
            Console.WriteLine($"BENCHMARK [WetStroke Airbrush Rv=1]: avg={wetAirMs:F3} ms/frame (budget <= 3.0 ms)");
            Check("Section 3 Budget — Wet stroke incremental frame time <= 3.0 ms for Charcoal and Airbrush",
                  wetCharMs <= 3.0 && wetAirMs <= 3.0,
                  $"Charcoal={wetCharMs:F3} ms/frame, Airbrush={wetAirMs:F3} ms/frame");
        }

        // Fix 3: StampAtlas per-device cache, cross-thread safety (InkSurface + ThumbnailCache), and Invalidate(device)
        {
            using var devA = new CanvasDevice();
            using var devB = new CanvasDevice();
            var bmpA0 = StampAtlas.GetBitmap(devA);
            var bmpB0 = StampAtlas.GetBitmap(devB);
            bool perDeviceDistinct = !ReferenceEquals(bmpA0, bmpB0) &&
                                     ReferenceEquals(bmpA0, StampAtlas.GetBitmap(devA)) &&
                                     ReferenceEquals(bmpB0, StampAtlas.GetBitmap(devB));

            int threadErrors = 0;
            int drawChecks = 0;
            void RunDeviceWorker(CanvasDevice dev, int iterations)
            {
                try
                {
                    using var rt = new CanvasRenderTarget(dev, 64, 64, 96f);
                    for (int it = 0; it < iterations; it++)
                    {
                        var bmp = StampAtlas.GetBitmap(dev);
                        using var ds = rt.CreateDrawingSession();
                        ds.Clear(Colors.White);
                        using var sb = ds.CreateSpriteBatch();
                        sb.DrawFromSpriteSheet(bmp, new Vector2(32f, 32f), StampAtlas.SourceRect(it & 31),
                            new Vector4(0f, 0f, 0f, 0.85f), StampAtlas.CenterOrigin, 0.2f, new Vector2(0.7f, 0.7f), CanvasSpriteFlip.None);
                        Interlocked.Increment(ref drawChecks);
                    }
                }
                catch
                {
                    Interlocked.Increment(ref threadErrors);
                }
            }
            var tA = Task.Run(() => RunDeviceWorker(devA, 80));
            var tB = Task.Run(() => RunDeviceWorker(devB, 80));
            Task.WaitAll(tA, tB);

            StampAtlas.Invalidate(devA);
            var bmpBStill = StampAtlas.GetBitmap(devB);
            var bmpARefreshed = StampAtlas.GetBitmap(devA);
            bool invScopedOk = ReferenceEquals(bmpB0, bmpBStill) && !ReferenceEquals(bmpA0, bmpARefreshed);
            StampAtlas.Invalidate(devA);
            StampAtlas.Invalidate(devB);
            Check("Fix 3: StampAtlas caches per CanvasDevice, survives concurrent multi-device threads, and Invalidate(device) evicts only the lost device",
                  perDeviceDistinct && threadErrors == 0 && drawChecks == 160 && invScopedOk,
                  $"draws={drawChecks}, errors={threadErrors}, scopedInvalidate={invScopedOk}");
        }

        // Fix 4: Win2D NewDevice clears _strokeCache and _wetStamp, guards Target.Dispose(), and zoom-settle never queries dead entries
        {
            var devOld = new CanvasDevice();
            using var devNew = new CanvasDevice();
            using var devCache = new StrokeBitmapCache();
            using var devWet = new WetStampBuffer();
            var sampleSt = new PenStroke
            {
                Pen = PenType.Pencil, Rv = 1, Seed = 51515, Color = "#1A1A1A", Size = 6f,
                Points = new List<StrokePoint> { new(10f, 10f, 0.5f), new(80f, 40f, 0.7f) }
            };
            devCache.WarmBake(devOld, sampleSt, Colors.Black, PenQualityLevel.Normal, 1f);
            using (var oldRt = new CanvasRenderTarget(devOld, 128, 128, 96f))
            using (var ods = oldRt.CreateDrawingSession())
            {
                ods.Clear(Colors.White);
                devWet.DrawIncremental(ods, oldRt, sampleSt, Colors.Black, PenQualityLevel.Normal, 1f);
            }
            bool populatedBeforeLoss = devCache.EntryCount == 1 && devWet.ActiveTileCount >= 1;
            devOld.Dispose(); // simulate device loss before cleanup

            bool clearSafe = true;
            bool lodReturnsFalseOnDeviceChange = false;
            try
            {
                lodReturnsFalseOnDeviceChange = !devCache.NeedsLodRefresh(2.5f, devNew);
                devCache.Clear();
                devWet.Dispose();
            }
            catch { clearSafe = false; }

            var pinFix4Create = PinIn(inkCode, "public InkSurface()",
                "CanvasCreateResourcesReason.NewDevice",
                "StampAtlas.Invalidate(_lastDevice);",
                "_strokeCache.Clear();",
                "_wetStamp.Dispose();");
            var pinFix4Ready = PinIn(inkCode, "private void OnCanvasDeviceReady()",
                "!ReferenceEquals(now, _lastDevice)",
                "StampAtlas.Invalidate(_lastDevice);",
                "_strokeCache.Clear();",
                "_wetStamp.Dispose();");
            var pinFix4Zoom = PinIn(inkCode, "public InkSurface()",
                "_zoomSettleTimer.Tick",
                "curDev != null && _strokeCache.NeedsLodRefresh(ViewZoom, curDev)");

            Check("Fix 4: NewDevice & device switch clear StrokeBitmapCache and WetStampBuffer with guarded Dispose; zoom-settle ignores dead entries",
                  populatedBeforeLoss && clearSafe && lodReturnsFalseOnDeviceChange &&
                  devCache.EntryCount == 0 && devCache.CurrentBytes == 0 && devWet.ActiveTileCount == 0 &&
                  pinFix4Create.Ok && pinFix4Ready.Ok && pinFix4Zoom.Ok,
                  $"clearSafe={clearSafe}, lodClean={lodReturnsFalseOnDeviceChange}, pins={pinFix4Create.Ok}/{pinFix4Ready.Ok}/{pinFix4Zoom.Ok}");
        }

        // Fix 5: Cache eviction across page switches, erases, point-eraser fragments, and Undo/Redo (returns to 0 bytes)
        {
            using var evCache = new StrokeBitmapCache();
            var evStrokes = new List<PenStroke>(50);
            for (int i = 0; i < 50; i++)
            {
                var st = new PenStroke
                {
                    Pen = PenType.Pencil, Rv = 1, Seed = 60000 + i, Color = "#1A1A1A", Size = 5f,
                    Points = new List<StrokePoint> { new(10f, 10f + i * 3f, 0.6f), new(180f, 20f + i * 3f, 0.8f) }
                };
                evStrokes.Add(st);
                evCache.WarmBake(device, st, Colors.Black, PenQualityLevel.Normal, 1f);
            }
            long bytesAll50 = evCache.CurrentBytes;
            for (int i = 0; i < 10; i++) evCache.Remove(evStrokes[i].Id);
            int afterRemove10 = evCache.EntryCount;
            long bytesAfter10 = evCache.CurrentBytes;

            var live20 = new HashSet<Guid>(evStrokes.Skip(10).Take(20).Select(s => s.Id));
            int prunedTo20 = evCache.Prune(live20);
            int afterPrune20 = evCache.EntryCount;

            evCache.Prune(new HashSet<Guid>());
            bool zeroWhenEmpty = evCache.EntryCount == 0 && evCache.CurrentBytes == 0;

            var pinFix5Load = PinIn(inkCode, "public void LoadPage(NotePage page)", "_strokeCache.Clear();");
            var pinFix5RemAt = PinIn(inkCode, "private void RemoveStrokeAt(int index)", "_strokeCache.Remove(s.Id);");
            var pinFix5Rem = PinIn(inkCode, "private void RemoveStroke(PenStroke s)", "_strokeCache.Remove(s.Id);");
            var pinFix5Undo = PinIn(inkCode, "public void Undo()", "UndoManager.Undo(_page);", "PruneStrokeCache();");
            var pinFix5Redo = PinIn(inkCode, "public void Redo()", "UndoManager.Redo(_page);", "PruneStrokeCache();");

            Check("Fix 5: StrokeBitmapCache Remove/Prune/Clear evicts erased/undone/switched strokes and returns to 0 bytes",
                  bytesAll50 > 0 && afterRemove10 == 40 && bytesAfter10 < bytesAll50 &&
                  prunedTo20 == 20 && afterPrune20 == 20 && zeroWhenEmpty &&
                  pinFix5Load.Ok && pinFix5RemAt.Ok && pinFix5Rem.Ok && pinFix5Undo.Ok && pinFix5Redo.Ok,
                  $"bytes50={bytesAll50}, afterRem10={afterRemove10}, afterPrune20={afterPrune20}, finalBytes={evCache.CurrentBytes}");
        }

        // S4: Pen-repair stroke resume keeps Rv (Rv=0 Pencil stays Rv=0) & preserves ArcStart; all 4 StrokeFragmenter styles
        {
            var oldRv0Pencil = new PenStroke { Pen = PenType.Pencil, Rv = 0, Seed = 0, ArcStart = 0f };
            var fragRv1 = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 887766, ArcStart = 123.5f };

            var mOld = PenRenderVersion.ResolveStrokeStampMeta(PenType.Pencil, oldRv0Pencil, 999);
            var mFrag = PenRenderVersion.ResolveStrokeStampMeta(PenType.Pencil, fragRv1, 999);
            var mFresh = PenRenderVersion.ResolveStrokeStampMeta(PenType.Pencil, null, 4455);
            var mPlain = PenRenderVersion.ResolveStrokeStampMeta(PenType.Standard, null, 4455);

            bool metaOk = mOld == (0, 0, 0f) &&
                          mFrag == (1, 887766, 123.5f) &&
                          mFresh == (1, 4455, 0f) &&
                          mPlain == (0, 0, 0f);

            // Test all 4 StrokeFragmenter styles on an Rv=1 stroke
            var fragSrc = new PenStroke
            {
                Pen = PenType.Charcoal, Rv = 1, Seed = 776655, ArcStart = 15f, Size = 6f,
                Points = Enumerable.Range(0, 21).Select(i => new StrokePoint(i * 10f, 50f, 0.7f)).ToList()
            };
            var fHard = StrokeFragmenter.Split(fragSrc, EraserStyle.HardMask, new Vector2(100f, 20f), new Vector2(100f, 80f), 12f);
            var fSoft = StrokeFragmenter.Split(fragSrc, EraserStyle.SoftMask, new Vector2(100f, 20f), new Vector2(100f, 80f), 12f);
            var fSlice = StrokeFragmenter.Split(fragSrc, EraserStyle.Slice, new Vector2(105f, 20f), new Vector2(105f, 80f), 12f);
            var fNudge = StrokeFragmenter.Split(fragSrc, EraserStyle.Nudge, new Vector2(100f, 50f), new Vector2(100f, 50f), 25f);
            bool allStylesOk =
                fHard is { Count: 2 } && fHard.All(f => f.Rv == 1 && f.Seed == 776655) && fHard[1].ArcStart > fragSrc.ArcStart &&
                fSoft is { Count: 2 } && fSoft.All(f => f.Rv == 1 && f.Seed == 776655) && fSoft[1].ArcStart > fragSrc.ArcStart &&
                fSlice is { Count: 2 } && fSlice.All(f => f.Rv == 1 && f.Seed == 776655) && fSlice[1].ArcStart > fragSrc.ArcStart &&
                fNudge is { Count: 1 } && fNudge[0].Rv == 1 && fNudge[0].Seed == 776655 && Math.Abs(fNudge[0].ArcStart - 15f) < 1e-4f;

            var pinS4Wet = PinIn(inkCode, "private void DrawRegion(",
                "PenRenderVersion.ResolveStrokeStampMeta(Pen, _resumedStroke, _wetSeed)",
                "ArcStart = wetArcStart");
            Check("S4: Resumed strokes preserve original Rv (Rv=0 stays Rv=0) & ArcStart; all 4 StrokeFragmenter styles preserve Rv/Seed/ArcStart",
                  metaOk && allStylesOk && pinS4Wet.Ok,
                  $"metaOk={metaOk}, allStylesOk={allStylesOk}, pinWet={pinS4Wet.Ok}");
        }

        // S3: Vector PDF & SVG padding (ContentBoundsWorld) and interleaved stroke z-order (Charcoal + Airbrush + plain paths)
        {
            var sChar = new PenStroke
            {
                Pen = PenType.Charcoal, Rv = 1, Seed = 321321, Color = "#2B2A29", Size = 10f,
                Points = new List<StrokePoint> { new(40f, 60f, 0.6f), new(180f, 65f, 0.8f) }
            };
            var sAir = new PenStroke
            {
                Pen = PenType.Airbrush, Rv = 1, Seed = 654654, Color = "#3B6EA5", Size = 12f,
                Points = new List<StrokePoint> { new(40f, 110f, 0.6f), new(180f, 115f, 0.8f) }
            };
            var imgChar = StampRenderer.RenderExportImage(device, sChar, ColorUtil.Parse(sChar.Color), 1f, PenQualityLevel.Normal);
            var imgAir = StampRenderer.RenderExportImage(device, sAir, ColorUtil.Parse(sAir.Color), 1f, PenQualityLevel.Normal);

            // Order: plain0 (#111111) -> Charcoal (InsertBeforePath=1) -> plain1 (#222222) -> Airbrush (InsertBeforePath=2) -> plain2 (#333333)
            var ordPaths = new List<PdfVectorPath>
            {
                new(new List<(float, float)> { (10f, 20f), (100f, 20f) }, "#111111", 2f, false, 1f),
                new(new List<(float, float)> { (10f, 80f), (100f, 80f) }, "#222222", 2f, false, 1f),
                new(new List<(float, float)> { (10f, 140f), (100f, 140f) }, "#333333", 2f, false, 1f),
            };
            var ordInks = new List<PdfVectorImage>
            {
                imgChar! with { InsertBeforePath = 1 },
                imgAir! with { InsertBeforePath = 2 }
            };
            var ordPage = new PdfVectorPage(320, 200, 0, 0, "#FFFFFF", ordPaths, new(), new(), new(), ordInks);
            string ordSvg = HtmlSvgExporter.PageToSvg(ordPage);
            int svgP0 = ordSvg.IndexOf("stroke=\"#111111\"", StringComparison.Ordinal);
            int svgI0 = ordSvg.IndexOf("<image ", StringComparison.Ordinal);
            int svgP1 = ordSvg.IndexOf("stroke=\"#222222\"", StringComparison.Ordinal);
            int svgI1 = svgI0 >= 0 ? ordSvg.IndexOf("<image ", svgI0 + 7, StringComparison.Ordinal) : -1;
            int svgP2 = ordSvg.IndexOf("stroke=\"#333333\"", StringComparison.Ordinal);
            bool svgInterleaved = svgP0 > 0 && svgP0 < svgI0 && svgI0 < svgP1 && svgP1 < svgI1 && svgI1 < svgP2;

            byte[] ordPdf = PdfExporter.CreateVector(new[] { ordPage });
            string pdfStreamText = ExtractFirstPdfContentStream(ordPdf);
            int pdfP0 = pdfStreamText.IndexOf("0.066667 0.066667 0.066667 RG", StringComparison.Ordinal);
            int pdfI0 = pdfStreamText.IndexOf("/InkIm0 Do", StringComparison.Ordinal);
            int pdfP1 = pdfStreamText.IndexOf("0.133333 0.133333 0.133333 RG", StringComparison.Ordinal);
            int pdfI1 = pdfStreamText.IndexOf("/InkIm1 Do", StringComparison.Ordinal);
            int pdfP2 = pdfStreamText.IndexOf("0.2 0.2 0.2 RG", StringComparison.Ordinal);
            bool pdfInterleaved = pdfP0 > 0 && pdfP0 < pdfI0 && pdfI0 < pdfP1 && pdfP1 < pdfI1 && pdfI1 < pdfP2;

            var pinS3Bounds = PinIn(inkCode, "public Rect? ContentBoundsWorld()",
                "PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : 0f",
                "Inc(a - pad, b - pad); Inc(c + pad, d + pad);");
            var pinS3Anchor = PinIn(inkCode, "public async Task<PdfVectorPage?> BuildVectorPageAsync(",
                "inkImages.Add(inkImg with { InsertBeforePath = paths.Count });");

            Check("S3: Vector PDF & SVG pad ContentBoundsWorld by StampRenderer.BakePadFor and interleave stamped & plain strokes in exact draw order",
                  imgChar != null && imgAir != null && svgInterleaved && pdfInterleaved && pinS3Bounds.Ok && pinS3Anchor.Ok,
                  $"svgInterleaved={svgInterleaved}, pdfInterleaved={pdfInterleaved}, pins={pinS3Bounds.Ok}/{pinS3Anchor.Ok}");
        }

        // S1: 2,500+ stroke pages draw stamped strokes straight into _inkCache with no double caching
        {
            var pinS1 = PinIn(inkCode, "private bool TryDrawInkCache(",
                "_strokeCache.Clear();",
                "bool prevInCanvasDraw = _inCanvasDraw;",
                "_inCanvasDraw = false;",
                "DrawStroke(cds, sender, s, Vector2.Zero, null);",
                "_inCanvasDraw = prevInCanvasDraw;");
            Check("S1: TryDrawInkCache clears _strokeCache and disables _inCanvasDraw so 2,500+ stroke pages never double-cache stamped ink",
                  pinS1.Ok, pinS1.Why);
        }

        // S2: Panning uncached stamped strokes into view spreads bakes over frames under budget without stalling
        {
            const int panInCount = 60;
            var panRng = new Random(2026);
            var panStrokes = new List<PenStroke>(panInCount);
            for (int i = 0; i < panInCount; i++)
            {
                float ox = (float)(panRng.NextDouble() * 1500.0 + 40.0);
                float oy = (float)(panRng.NextDouble() * 880.0 + 40.0);
                var pts = new List<StrokePoint>(40);
                for (int j = 0; j < 40; j++)
                {
                    float t = j / 39f;
                    pts.Add(new StrokePoint(ox + t * 200f, oy + 18f * MathF.Sin(t * 9f), 0.25f + 0.65f * MathF.Sin(t * MathF.PI)));
                }
                panStrokes.Add(new PenStroke
                {
                    Pen = PenType.Pencil, Rv = 1, Seed = 80000 + i, Color = "#1A1A1A", Size = 5f, Sens = 1f, Points = pts
                });
            }

            using var panCache = new StrokeBitmapCache();
            using var panRt = new CanvasRenderTarget(device, 1920, 1080, 96f);
            // Warmup device & atlas
            using (var wds = panRt.CreateDrawingSession())
            {
                wds.Clear(Colors.White);
                StampRenderer.DrawDirect(wds, panRt, panStrokes[0], Vector2.Zero, panStrokes[0].Points.Count, Colors.Black, 1f, PenQualityLevel.Fast);
            }
            _ = panRt.GetPixelBytes(0, 0, 1, 1);

            // Baseline: unbudgeted single-frame bake of all 60 uncached strokes (what ee114b3 did on pan-in)
            double unbudgetedMs;
            using (var unbudCache = new StrokeBitmapCache())
            {
                unbudCache.ResetFrameStats();
                var swUnbud = Stopwatch.StartNew();
                using (var ds = panRt.CreateDrawingSession())
                {
                    ds.Clear(Colors.White);
                    foreach (var st in panStrokes)
                        unbudCache.DrawCached(ds, panRt, st, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: true);
                }
                _ = panRt.GetPixelBytes(0, 0, 1, 1);
                swUnbud.Stop();
                unbudgetedMs = swUnbud.Elapsed.TotalMilliseconds;
            }

            double worstFrameMs = 0.0;
            double firstFrameMs = 0.0;
            int totalFrames = 0;
            int framesWithDirectDraws = 0;
            int frame1InkPx = 0;
            for (int f = 0; f < 60; f++)
            {
                bool moving = f < 3; // first 3 frames actively panning, then settled
                double budget = moving ? StrokeBitmapCache.PanBakeBudgetMs : StrokeBitmapCache.DefaultBakeBudgetMs;
                int maxBakes = moving ? StrokeBitmapCache.PanMaxBakesPerFrame : StrokeBitmapCache.DefaultMaxBakesPerFrame;
                panCache.BeginFrame(budget, maxBakes);
                var swFrame = Stopwatch.StartNew();
                using (var ds = panRt.CreateDrawingSession())
                {
                    ds.Clear(Colors.White);
                    foreach (var st in panStrokes)
                        panCache.DrawCached(ds, panRt, st, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: moving);
                }
                _ = panRt.GetPixelBytes(0, 0, 1, 1);
                swFrame.Stop();
                if (f == 0)
                {
                    var px0 = panRt.GetPixelBytes();
                    for (int k = 0; k < px0.Length; k += 4) if (px0[k] < 245) frame1InkPx++;
                }
                double ms = swFrame.Elapsed.TotalMilliseconds;
                if (f == 0) firstFrameMs = ms;
                if (ms > worstFrameMs) worstFrameMs = ms;
                totalFrames++;
                if (panCache.LastFrameDirectDraws > 0) framesWithDirectDraws++;
                if (!panCache.HasPendingBakes) break;
            }
            var pinS2 = PinIn(inkCode, "private void OnRegionsInvalidated(",
                "_strokeCache.BeginFrame(",
                "StrokeBitmapCache.PanBakeBudgetMs",
                "if (_strokeCache.HasPendingBakes)",
                "_animRepaint = true;");

            Console.WriteLine($"BENCHMARK [PanInUncached {panInCount} stamped strokes @ 1920x1080]: unbudgeted={unbudgetedMs:F2} ms -> budgeted worst={worstFrameMs:F2} ms (frame1={firstFrameMs:F2} ms, frames={totalFrames}, directFrames={framesWithDirectDraws}, cached={panCache.EntryCount}/{panInCount})");
            Check("S2: Panning 60 uncached stamped strokes into view spreads bakes across frames under budget with direct draw until ready",
                  totalFrames > 1 && framesWithDirectDraws >= 1 && frame1InkPx > 5000 &&
                  panCache.EntryCount == panInCount && !panCache.HasPendingBakes &&
                  worstFrameMs < unbudgetedMs * 0.75 && worstFrameMs <= 45.0 && pinS2.Ok,
                  $"unbudgeted={unbudgetedMs:F2} ms, worst={worstFrameMs:F2} ms, frames={totalFrames}, directFrames={framesWithDirectDraws}");
        }

        // Review 126 Test Gaps: SyncLog round-trip (Rv=0 zero false ops + Rv=1 preserves Rv/Seed/ArcStart) & PenSeeding idempotence
        {
            var syncLib = new Library();
            var snb = new Notebook { Name = "SyncNB" };
            var ssec = new Section { Name = "SyncSec" };
            var spg = new NotePage { Name = "SyncPg" };
            var legSt = new PenStroke
            {
                Pen = PenType.Pencil, Rv = 0, Color = "#111111", Size = 4f,
                Points = new List<StrokePoint> { new(10f, 10f, 0.5f), new(50f, 20f, 0.6f) }
            };
            spg.Strokes.Add(legSt);
            ssec.Pages.Add(spg);
            snb.Sections.Add(ssec);
            syncLib.Notebooks.Add(snb);

            SyncLog.Initialize(syncLib);
            string ownLogPath = Path.Combine(scratch, $"oplog.{SyncLog.DeviceId}.jsonl");
            long lenBefore = File.Exists(ownLogPath) ? new FileInfo(ownLogPath).Length : 0L;
            SyncLog.OnSaved(syncLib);
            long lenAfterUnchanged = File.Exists(ownLogPath) ? new FileInfo(ownLogPath).Length : 0L;
            bool zeroFalseOps = lenAfterUnchanged == lenBefore;

            var stampedSt = new PenStroke
            {
                Pen = PenType.Charcoal, Rv = 1, Seed = 424242, ArcStart = 37.25f, Color = "#2B2A29", Size = 8f,
                Points = new List<StrokePoint> { new(20f, 30f, 0.4f), new(90f, 60f, 0.8f) }
            };
            spg.Strokes.Add(stampedSt);
            SyncLog.OnSaved(syncLib);
            long lenAfterAdd = File.Exists(ownLogPath) ? new FileInfo(ownLogPath).Length : 0L;

            // Replay emitted oplog as a foreign peer into a fresh clone of the original library
            string peerLog = Path.Combine(scratch, "oplog.peer-test-01.jsonl");
            string ownLogText = File.ReadAllText(ownLogPath, Encoding.UTF8);
            File.WriteAllText(peerLog, ownLogText.Replace($"\"{SyncLog.DeviceId}\"", "\"peer-test-01\""), new UTF8Encoding(false));

            var peerLib = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(syncLib, jsonOpts), jsonOpts)!;
            peerLib.Notebooks[0].Sections[0].Pages[0].Strokes.RemoveAll(s => s.Id == stampedSt.Id);
            var mergedIds = SyncLog.MergeForeign(peerLib);
            var syncedStroke = peerLib.Notebooks[0].Sections[0].Pages[0].Strokes.FirstOrDefault(s => s.Id == stampedSt.Id);

            // PenSeeding older-build round-trip: stripping OverhaulPensSeeded does not duplicate existing Charcoal/Airbrush presets
            var seedLib = new Library();
            PenSeeding.Seed(seedLib);
            int countBeforeStrip = seedLib.Pens.Count;
            seedLib.OverhaulPensSeeded = false; // simulated older-build re-save stripping the flag
            PenSeeding.Seed(seedLib);
            bool noDupPresets = seedLib.Pens.Count == countBeforeStrip &&
                                seedLib.Pens.Count(p => p.Pen == PenType.Charcoal) == 1 &&
                                seedLib.Pens.Count(p => p.Pen == PenType.Airbrush) == 1;

            Check("SyncLog & PenSeeding: Rv=0 emits 0 false ops, Rv=1 preserves Rv/Seed/ArcStart across MergeForeign, and stripping OverhaulPensSeeded never duplicates presets",
                  zeroFalseOps && lenAfterAdd > lenAfterUnchanged && mergedIds.Count >= 1 &&
                  syncedStroke != null && syncedStroke.Rv == 1 && syncedStroke.Seed == 424242 &&
                  Math.Abs(syncedStroke.ArcStart - 37.25f) < 1e-4f && noDupPresets,
                  $"zeroFalseOps={zeroFalseOps}, addedBytes={lenAfterAdd - lenAfterUnchanged}, mergedPages={mergedIds.Count}, noDupPresets={noDupPresets}");
        }

        // ===================================================================
        // 11. Chosen Pen Looks (Pencil F, Charcoal C, Airbrush C): Defaults,
        //     Cache/Wet/Direct Parity, StraightTint, Quality, GrainField, NativeBatch
        // ===================================================================
        {
            // 11a. Default looks match chosen picks with StraightTint on & 2048 grain on Pencil/Charcoal
            bool looksOk =
                PenLooks.PencilDefault.Name == "F" && PenLooks.PencilDefault.StraightTint &&
                PenLooks.PencilDefault.Grain is { Mask: true, Res: 2048 } &&
                PenLooks.CharcoalDefault.Name == "C" && PenLooks.CharcoalDefault.StraightTint &&
                PenLooks.CharcoalDefault.Grain is { Mask: true, Res: 2048 } &&
                PenLooks.AirbrushDefault.Name == "C" && PenLooks.AirbrushDefault.StraightTint &&
                PenLooks.AirbrushDefault.Grain == null &&
                !PenLooks.Pencil870fd20.StraightTint && !PenLooks.Charcoal870fd20.StraightTint && !PenLooks.Airbrush870fd20.StraightTint;
            Check("Chosen pen looks: PenLooks defaults are Pencil F, Charcoal C, Airbrush C (StraightTint=true, 2048 grain masks) with 870fd20 kept for tests",
                  looksOk);

            // 11b. StraightTint fix: colored/white ink on black page is not double-premultiplied
            var tintPts = new List<StrokePoint>(41);
            for (int i = 0; i <= 40; i++) tintPts.Add(new StrokePoint(20f + i * 5f, 40f, 0.3f + 0.6f * (i / 40f)));
            var tintSt = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 13579, Color = "#3B6EA5", Size = 6f, Sens = 1f, Points = tintPts };
            long SumBright(PenLook lk)
            {
                using var rt = new CanvasRenderTarget(device, 240, 80, 96f);
                using (var ds = rt.CreateDrawingSession())
                {
                    ds.Clear(Colors.Black);
                    StampRenderer.DrawDirect(ds, device, tintSt, Vector2.Zero, tintSt.Points.Count, ColorUtil.Parse(tintSt.Color), 1f, PenQualityLevel.Normal, lk);
                }
                var px = rt.GetPixelBytes();
                long s = 0;
                for (int i = 0; i < px.Length; i += 4) s += px[i] + px[i + 1] + px[i + 2];
                return s;
            }
            long dimSum = SumBright(PenLooks.PencilDefault with { StraightTint = false });
            long trueSum = SumBright(PenLooks.PencilDefault);
            Check("StraightTint fix: coloured ink on black page renders at true strength (not alpha-squared dim)",
                  trueSum > dimSum * 1.5 && trueSum > 10000,
                  $"straight={trueSum}, doublePremul={dimSum} ({(double)trueSum / Math.Max(1, dimSum):F2}x)");

            // 11c. NativeSpriteBatch bit-identical to Win2D CanvasSpriteBatch on anisotropic rotated sprites
            var natCmds = new List<StampRenderer.SpriteCmd>
            {
                new(new Vector2(64, 64), StampAtlas.SourceRect(StampAtlas.FlakeStart), new Vector4(0.2f, 0.5f, 0.9f, 0.8f), 0.7f, new Vector2(1.4f, 0.5f), 50f, 0.5f),
                new(new Vector2(140, 64), StampAtlas.SourceRect(StampAtlas.BlobStart), new Vector4(0.9f, 0.3f, 0.2f, 0.6f), 2.1f, new Vector2(0.6f, 1.5f), 50f, 0.5f),
            };
            using (var rtW = new CanvasRenderTarget(device, 220, 128, 96f))
            using (var rtN = new CanvasRenderTarget(device, 220, 128, 96f))
            {
                using (var ds = rtW.CreateDrawingSession()) { ds.Clear(Colors.Black); using var sb = ds.CreateSpriteBatch(); StampRenderer.DrawSpriteList(sb, StampAtlas.GetBitmap(device), natCmds); }
                using (var ds = rtN.CreateDrawingSession()) { ds.Clear(Colors.Black); StampRenderer.DrawSpriteListFast(ds, StampAtlas.GetBitmap(device), natCmds); }
                bool natExact = rtW.GetPixelBytes().AsSpan().SequenceEqual(rtN.GetPixelBytes());
                Check("Bulk Direct2D ID2D1SpriteBatch path is bit-identical to Win2D CanvasSpriteBatch on anisotropic rotated sprites", natExact);
            }

            // 11d. Cache vs Direct AND Wet vs Cache parity for Pencil, Charcoal, Airbrush on Black and White pages
            static void DiffStats(byte[] a, byte[] b, out double meanPct, out int maxLvl)
            {
                long sum = 0; maxLvl = 0;
                for (int i = 0; i < a.Length; i += 4)
                {
                    int d0 = Math.Abs(a[i] - b[i]), d1 = Math.Abs(a[i + 1] - b[i + 1]), d2 = Math.Abs(a[i + 2] - b[i + 2]);
                    int m = Math.Max(d0, Math.Max(d1, d2));
                    if (m > maxLvl) maxLvl = m;
                    sum += d0 + d1 + d2;
                }
                meanPct = (sum / (double)Math.Max(1, (a.Length / 4) * 3)) / 255.0 * 100.0;
            }
            bool cacheDirectOk = true, wetCacheOk = true;
            var cdSummary = new List<string>();
            var wcSummary = new List<string>();
            foreach (var (pen, sz, hex, op) in new (PenType, float, string, float?)[]
            {
                (PenType.Pencil, 5f, "#184768", null),
                (PenType.Charcoal, 8f, "#2B2A29", null),
                (PenType.Airbrush, 18f, "#3B6EA5", 0.41f),
            })
            {
                var pPts = new List<StrokePoint>(61);
                for (int i = 0; i <= 60; i++)
                {
                    float t = i / 60f;
                    pPts.Add(new StrokePoint(40f + t * 240f, 80f + 22f * MathF.Sin(t * 7f), 0.10f + 0.88f * t));
                }
                var st = new PenStroke { Pen = pen, Rv = 1, Seed = 5150 + (int)pen, Color = hex, Size = sz, Sens = 1f, Opacity = op, Points = pPts };
                foreach (bool dark in new[] { true, false })
                {
                    var bg = dark ? Colors.Black : Colors.White;
                    var ink = dark ? ColorUtil.Parse(hex) : Colors.Black;
                    byte[] pxDir, pxCache, pxWet;
                    using (var rt = new CanvasRenderTarget(device, 340, 160, 96f))
                    {
                        using (var ds = rt.CreateDrawingSession()) { ds.Clear(bg); StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, ink, 1f, PenQualityLevel.Normal); }
                        pxDir = rt.GetPixelBytes();
                    }
                    using (var c = new StrokeBitmapCache())
                    using (var rt = new CanvasRenderTarget(device, 340, 160, 96f))
                    {
                        c.WarmBake(device, st, ink, PenQualityLevel.Normal, 1f);
                        using (var ds = rt.CreateDrawingSession()) { ds.Clear(bg); c.DrawCached(ds, device, st, Vector2.Zero, ink, 1f, PenQualityLevel.Normal, 1f, false); }
                        pxCache = rt.GetPixelBytes();
                    }
                    using (var w = new WetStampBuffer())
                    using (var rt = new CanvasRenderTarget(device, 340, 160, 96f))
                    {
                        var live = new PenStroke { Pen = st.Pen, Rv = st.Rv, Seed = st.Seed, Color = st.Color, Size = st.Size, Sens = st.Sens, Opacity = st.Opacity };
                        for (int i = 0; i < st.Points.Count; i += 4)
                        {
                            for (int j = i; j < Math.Min(st.Points.Count, i + 4); j++) live.Points.Add(st.Points[j]);
                            using var ds = rt.CreateDrawingSession();
                            ds.Clear(bg);
                            w.DrawIncremental(ds, device, live, ink, PenQualityLevel.Normal, 1f);
                        }
                        pxWet = rt.GetPixelBytes();
                    }
                    DiffStats(pxDir, pxCache, out double cdMean, out int cdMax);
                    DiffStats(pxCache, pxWet, out double wcMean, out int wcMax);
                    if (cdMean >= 1.0 || cdMax > 8) cacheDirectOk = false;
                    if (wcMean >= 1.0 || wcMax > 8) wetCacheOk = false;
                    string tag = $"{pen}/{(dark ? "B" : "W")}";
                    cdSummary.Add($"{tag}:{cdMean:F3}%/{cdMax}");
                    wcSummary.Add($"{tag}:{wcMean:F3}%/{wcMax}");
                }
            }
            Check("App Cache vs Sheet Direct parity across Pencil, Charcoal, Airbrush on black & white pages (mean < 1%, max <= 8)",
                  cacheDirectOk, string.Join(", ", cdSummary));
            Check("WetStampBuffer vs StrokeBitmapCache parity across Pencil, Charcoal, Airbrush (no pop on pen lift; mean < 1%, max <= 8)",
                  wetCacheOk, string.Join(", ", wcSummary));

            // 11e. Quality parity: Fast and High preserve strength & grain of Normal (inkRatio in [0.90, 1.10])
            bool qualOk = true;
            var qualSummary = new List<string>();
            foreach (var (pen, sz, op) in new (PenType, float, float?)[]
            {
                (PenType.Pencil, 4f, null),
                (PenType.Charcoal, 8f, null),
                (PenType.Airbrush, 18f, 0.41f),
            })
            {
                var qPts = new List<StrokePoint>(81);
                for (int i = 0; i <= 80; i++)
                {
                    float t = i / 80f;
                    qPts.Add(new StrokePoint(30f + t * 240f, 60f + 16f * MathF.Sin(t * 8f), 0.10f + 0.88f * t));
                }
                var qSt = new PenStroke { Pen = pen, Rv = 1, Seed = 9991 + (int)pen, Color = "#000000", Size = sz, Sens = 1f, Opacity = op, Points = qPts };
                double InkSum(PenQualityLevel q)
                {
                    using var rt = new CanvasRenderTarget(device, 320, 120, 96f);
                    using (var ds = rt.CreateDrawingSession()) { ds.Clear(Colors.White); StampRenderer.DrawDirect(ds, device, qSt, Vector2.Zero, qSt.Points.Count, Colors.Black, 1f, q); }
                    var px = rt.GetPixelBytes();
                    double s = 0;
                    for (int i = 0; i < px.Length; i += 4) s += 255 - px[i];
                    return s;
                }
                double sN = InkSum(PenQualityLevel.Normal);
                double rF = InkSum(PenQualityLevel.Fast) / Math.Max(1.0, sN);
                double rH = InkSum(PenQualityLevel.High) / Math.Max(1.0, sN);
                if (rF is < 0.90 or > 1.10 || rH is < 0.90 or > 1.10) qualOk = false;
                qualSummary.Add($"{pen}(F={rF:F3},H={rH:F3})");
            }
            Check("Pen texture quality (Fast/Normal/High) keeps optical strength within 10% of Normal for all three pens",
                  qualOk, string.Join(", ", qualSummary));

            // 11f. GrainField shares 2048 field across devices and Invalidate(device) evicts cleanly; InkSurface wiring pins
            using (var devG = new CanvasDevice())
            {
                var f1 = GrainField.GetField(PenLooks.PencilDefault.Grain!);
                var f2 = GrainField.GetField(PenLooks.PencilDefault.Grain!);
                var m1 = GrainField.GetMasks(devG, PenLooks.PencilDefault.Grain!);
                var b1 = GrainField.GetDefaultBrushes(devG, PenLooks.PencilDefault.Grain!);
                GrainField.Invalidate(devG);
                var m2 = GrainField.GetMasks(devG, PenLooks.PencilDefault.Grain!);
                GrainField.Invalidate(devG);
                var pinGrainInv = PinIn(inkCode, "public InkSurface()", "GrainField.Invalidate(_lastDevice);");
                var pinGrainInv2 = PinIn(inkCode, "private void OnCanvasDeviceReady()", "GrainField.Invalidate(_lastDevice);");
                var pinSelRt = PinIn(inkCode, "public async Task<(byte[] Pixels, int Width, int Height)?> CaptureSelectionAsync()", "DrawStroke(ds, rt, s,");
                Check("GrainField shares 2048 field once per spec, evicts masks/brushes on device loss, and InkSurface wires invalidation & selection device match",
                      ReferenceEquals(f1, f2) && f1.Length == 2048 * 2048 && !ReferenceEquals(m1, m2) && b1.Length == 3 &&
                      pinGrainInv.Ok && pinGrainInv2.Ok && pinSelRt.Ok,
                      $"shared={ReferenceEquals(f1, f2)}, pins={pinGrainInv.Ok}/{pinGrainInv2.Ok}/{pinSelRt.Ok}");
            }

            // 11g. Review 143b item 1: Airbrush halo fits inside BakePadFor at all 5 InkSurface sites (sizes 24 & 48, opacity 0.8, full pressure)
            {
                var p1 = PinIn(inkCode, "public Rect? ContentBoundsWorld()", "PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : 0f");
                var p2 = PinIn(inkCode, "private void OnPointerMoved(object sender, PointerRoutedEventArgs e)", "Math.Max(PenSize * 3f, StampRenderer.BakePadFor(Pen, PenSize)) * ViewZoom + 12");
                var p3 = PinIn(inkCode, "void DrawStrokeStep(int bucket)", "PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : s.Size * 2.5f + 6f");
                var p4 = PinIn(inkCode, "private static bool TryContentBounds(NotePage page, int targetWidth, int targetHeight,", "PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : s.Size * 0.5f");
                var p5 = PinIn(inkCode, "private bool TryDrawInkCache(CanvasDrawingSession ds, ICanvasResourceCreator sender,", "PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : s.Size * 2.5f + 6f");
                var a1 = AbsentIn(inkCode, "public Rect? ContentBoundsWorld()", "StampRenderer.PadFor");
                var a2 = AbsentIn(inkCode, "private void OnPointerMoved(object sender, PointerRoutedEventArgs e)", "StampRenderer.PadFor");
                var a3 = AbsentIn(inkCode, "void DrawStrokeStep(int bucket)", "StampRenderer.PadFor");
                var a4 = AbsentIn(inkCode, "private static bool TryContentBounds(NotePage page, int targetWidth, int targetHeight,", "StampRenderer.PadFor");
                var a5 = AbsentIn(inkCode, "private bool TryDrawInkCache(CanvasDrawingSession ds, ICanvasResourceCreator sender,", "StampRenderer.PadFor");
                bool padUnchanged = MathF.Abs(StampRenderer.PadFor(PenType.Airbrush, 24f) - 66f) < 0.001f
                    && MathF.Abs(StampRenderer.PadFor(PenType.Airbrush, 48f) - 126f) < 0.001f;

                bool airBoundsOk = true;
                var airDetails = new List<string>();
                foreach (float sz in new[] { 24f, 48f })
                {
                    float oldPad = StampRenderer.PadFor(PenType.Airbrush, sz);
                    float bakePad = StampRenderer.BakePadFor(PenType.Airbrush, sz);
                    float dirtyWorldPad1x = (Math.Max(sz * 3f, bakePad) * 1f + 12f) / 1f;
                    float dirtyWorldPad2x = (Math.Max(sz * 3f, bakePad) * 2f + 12f) / 2f;
                    int margin = (int)Math.Ceiling(bakePad + 80f);
                    float strokeLen = 160f;
                    int w = margin * 2 + (int)strokeLen;
                    int h = margin * 2;
                    var airPts = new List<StrokePoint>(33);
                    for (int i = 0; i <= 32; i++)
                        airPts.Add(new StrokePoint(margin + strokeLen * (i / 32f), margin, 1.0f));
                    var airSt = new PenStroke { Pen = PenType.Airbrush, Rv = 1, Seed = 4242 + (int)sz, Color = "#3B6EA5", Size = sz, Sens = 1f, Opacity = 0.8f, Points = airPts };
                    airSt.GetBounds(out float bx0, out float by0, out float bx1, out float by1);

                    using var rt = new CanvasRenderTarget(device, w, h, 96f);
                    using (var ds = rt.CreateDrawingSession())
                    {
                        ds.Clear(Colors.Transparent);
                        StampRenderer.DrawDirect(ds, device, airSt, Vector2.Zero, airSt.Points.Count, ColorUtil.Parse("#3B6EA5"), 1f, PenQualityLevel.Normal);
                    }
                    var px = rt.GetPixelBytes();
                    int outOld = 0, outBake = 0, outDirty1 = 0, outDirty2 = 0;
                    for (int y = 0; y < h; y++)
                    {
                        int row = y * w * 4;
                        float py = y + 0.5f;
                        for (int x = 0; x < w; x++)
                        {
                            if (px[row + x * 4 + 3] == 0) continue;
                            float pxw = x + 0.5f;
                            if (pxw < bx0 - oldPad || pxw > bx1 + oldPad || py < by0 - oldPad || py > by1 + oldPad) outOld++;
                            if (pxw < bx0 - bakePad || pxw > bx1 + bakePad || py < by0 - bakePad || py > by1 + bakePad) outBake++;
                            if (pxw < bx0 - dirtyWorldPad1x || pxw > bx1 + dirtyWorldPad1x || py < by0 - dirtyWorldPad1x || py > by1 + dirtyWorldPad1x) outDirty1++;
                            if (pxw < bx0 - dirtyWorldPad2x || pxw > bx1 + dirtyWorldPad2x || py < by0 - dirtyWorldPad2x || py > by1 + dirtyWorldPad2x) outDirty2++;
                        }
                    }
                    if (outBake != 0 || outDirty1 != 0 || outDirty2 != 0 || MathF.Abs(StampRenderer.BakePadFor(airSt) - bakePad) > 0.001f)
                        airBoundsOk = false;
                    airDetails.Add($"sz={sz}(outOld={outOld},outBake={outBake},d1={outDirty1},d2={outDirty2},bake={bakePad:F1})");
                }
                bool pinsOk = p1.Ok && p2.Ok && p3.Ok && p4.Ok && p5.Ok && a1.Ok && a2.Ok && a3.Ok && a4.Ok && a5.Ok;
                Check("Airbrush halo padding: all 5 InkSurface sites use BakePadFor (PadFor unchanged) and no inked pixel escapes bounds or dirty rect at size 24 & 48 (op 0.8, p 1.0)",
                      pinsOk && padUnchanged && airBoundsOk,
                      $"pins={pinsOk}, padUnchanged={padUnchanged}, {string.Join(", ", airDetails)}");
            }

            // 11h. Review 143b item 2: GrainField.Invalidate detaches safely under readers, gives fresh brushes next, and keeps retired sets bounded
            {
                bool raceOk = true;
                int retiredAfterMulti = 0;
                string? raceErr = null;
                var spec2048 = PenLooks.PencilDefault.Grain!;
                [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
                static (bool HoldSafe, bool FreshOk) RunHoldTest(GrainSpec spec)
                {
                    bool hs = false, fo = false;
                    using (var devHold = new CanvasDevice())
                    {
                        var oldMasks = GrainField.GetMasks(devHold, spec);
                        var oldBrushes = GrainField.GetDefaultBrushes(devHold, spec);
                        GrainField.Invalidate(devHold);

                        using (var rt = new CanvasRenderTarget(devHold, 64, 64, 96f))
                        {
                            using (var ds = rt.CreateDrawingSession())
                            {
                                ds.Clear(Colors.Transparent);
                                using var layer = ds.CreateLayer(oldBrushes[0], new Windows.Foundation.Rect(0, 0, 64, 64));
                                ds.FillRectangle(0, 0, 64, 64, Colors.Black);
                            }
                            var px = rt.GetPixelBytes();
                            for (int i = 3; i < px.Length; i += 4)
                                if (px[i] > 0) { hs = true; break; }
                        }

                        var newMasks = GrainField.GetMasks(devHold, spec);
                        var newBrushes = GrainField.GetDefaultBrushes(devHold, spec);
                        fo = !ReferenceEquals(oldMasks, newMasks) && !ReferenceEquals(oldBrushes, newBrushes)
                            && !ReferenceEquals(oldBrushes[0], newBrushes[0]);
                        GrainField.Invalidate(devHold);
                    }
                    return (hs, fo);
                }
                var (holdSafe, freshOk) = RunHoldTest(spec2048);

                // Multi-invalidate boundedness with a compact 512 spec (keeps test fast)
                var specSmall = PenLooks.PencilDefault.Grain! with { Res = 512, Seed = 777 };
                void DropOne(GrainSpec gs)
                {
                    using var d = new CanvasDevice();
                    _ = GrainField.GetDefaultBrushes(d, gs);
                    GrainField.Invalidate(d);
                }
                for (int k = 0; k < 4; k++) DropOne(specSmall);
                int retiredImmediate = GrainField.LiveRetiredSetCount;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                retiredAfterMulti = GrainField.LiveRetiredSetCount;

                // Concurrent reader + invalidator stress test
                using (var devRace = new CanvasDevice())
                {
                    using var cts = new CancellationTokenSource();
                    var readerTask = Task.Run(() =>
                    {
                        try
                        {
                            while (!cts.Token.IsCancellationRequested)
                            {
                                var brs = GrainField.GetDefaultBrushes(devRace, specSmall);
                                using var rt = new CanvasRenderTarget(devRace, 32, 32, 96f);
                                using var ds = rt.CreateDrawingSession();
                                ds.Clear(Colors.Transparent);
                                using var layer = ds.CreateLayer(brs[0], new Windows.Foundation.Rect(0, 0, 32, 32));
                                ds.FillRectangle(0, 0, 32, 32, Colors.Black);
                            }
                        }
                        catch (Exception ex)
                        {
                            raceErr = ex.ToString();
                            raceOk = false;
                        }
                    });
                    for (int k = 0; k < 25; k++)
                    {
                        _ = GrainField.GetDefaultBrushes(devRace, specSmall);
                        GrainField.Invalidate(devRace);
                        Thread.Sleep(2);
                    }
                    cts.Cancel();
                    readerTask.Wait();
                    GrainField.Invalidate(devRace);
                }

                Check("GrainField.Invalidate detaches without disposing under readers, returns fresh brushes next, bounds retired sets, and survives concurrent draw+invalidate",
                      holdSafe && freshOk && retiredImmediate <= 2 && retiredAfterMulti == 0 && raceOk,
                      $"holdSafe={holdSafe}, fresh={freshOk}, retiredImm={retiredImmediate}, retiredAfterDrain={retiredAfterMulti}, raceOk={raceOk}{(raceErr != null ? " err=" + raceErr : "")}");
            }

            // 11i. Review 143b item 3: NativeSpriteBatch caches each (Ptr, Fn) pair in one immutable record read/written via Volatile
            {
                string? stampPath = FindUp(Path.Combine("src", "Quill", "Controls", "StampRenderer.cs"));
                string stampCode = stampPath != null ? Code(File.ReadAllText(stampPath)) : "";
                var pinPair = PinIn(stampCode, "private static class NativeSpriteBatch",
                    "private sealed record CachedFn<T>(nint Ptr, T Fn) where T : Delegate;",
                    "private static CachedFn<GetNativeResourceFn>? _cachedGetNative;",
                    "private static CachedFn<CreateSpriteBatchFn>? _cachedCreateSb;",
                    "private static CachedFn<DrawSpriteBatchFn>? _cachedDrawSb;",
                    "private static CachedFn<AddSpritesFn>? _cachedAddSprites;",
                    "var cached = Volatile.Read(ref slot);",
                    "Volatile.Write(ref slot, new CachedFn<T>(fnPtr, fn));",
                    "ResolveFn(ref _cachedGetNative, fnPtr)",
                    "ResolveFn(ref _cachedCreateSb, createPtr)",
                    "ResolveFn(ref _cachedAddSprites, addPtr)",
                    "ResolveFn(ref _cachedDrawSb, drawPtr)");
                var pinOldGone = AbsentIn(stampCode, "private static class NativeSpriteBatch",
                    "_cachedGetNativePtr", "_cachedGetNativeFn",
                    "_cachedCreateSbPtr", "_cachedCreateSbFn",
                    "_cachedDrawSbPtr", "_cachedDrawSbFn",
                    "_cachedAddSpritesPtr", "_cachedAddSpritesFn");
                Check("NativeSpriteBatch caches function pointer and delegate together in one immutable CachedFn<T> read/written atomically",
                      pinPair.Ok && pinOldGone.Ok,
                      pinPair.Ok ? pinOldGone.Why : pinPair.Why);
            }

            // 11j. Review 143b item 4 + 145b item 1: cache-full settled frame uses full 3-band Fast path; fast-preview flag tracks panning vs settled & Clear
            {
                var (ok11j, detail11j) = RunCheck11j(device);
                Check("StrokeBitmapCache cache-full frame uses full 3-band Fast draw when settled and single-band preview only while panning/zooming",
                      ok11j, detail11j);
            }

            // 11k. Review 145b fixes: settle tick & mouse pan end repaint after fast preview; touch pan clears _touchPanActive and repaints settled
            {
                var (ok11k, detail11k) = RunCheck11k(inkCode);
                Check("InkSurface repaints after fast preview on settle tick/mouse pan end and clears _touchPanActive on completion/cancel/capture-loss",
                      ok11k, detail11k);
            }
        }

        // 12. Pick-sheet 2 looks (Crayon, Watercolor, Brush, Marker)
        foreach (var (lbl12, ok12, det12) in RunSection12(device))
            Check(lbl12, ok12, det12);

        // 13. The six picked looks as the app draws them (defaults only, no look handed in)
        foreach (var (lbl13, ok13, det13) in RunSection13(device))
            Check(lbl13, ok13, det13);

        // 14. The pens after Concepts, Krita and Fresco (CONCEPTS-REF 75)
        foreach (var (lbl14, ok14, det14) in AppPens.Run(device, inkCode))
            Check(lbl14, ok14, det14);
    }
}
finally
{
    try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); } catch { }
}

static List<(string Label, bool Ok, string Detail)> RunSection12(CanvasDevice device)
{
    var res = new List<(string, bool, string)>();
    void Check(string label, bool ok, string detail = "") => res.Add((label, ok, detail));
    {
            static bool Is(PenType pen, string letter) =>
                PenRenderVersion.LatestRv(pen) == 1 && PenLooks.Default(pen) is { } l && l.Name == letter && l.Pen == pen && l.StraightTint;
            bool picksLive =
                Is(PenType.Crayon, "D") && Is(PenType.Watercolor, "D") && Is(PenType.Brush, "A") &&
                Is(PenType.Marker1, "A") && Is(PenType.Marker2, "D") && Is(PenType.Marker3, "F") &&
                PenRenderVersion.LatestRv(PenType.Marker) == 0 && PenLooks.Default(PenType.Marker) == null;
            Check("Pick-sheet 2 picks are the app defaults: Crayon D, Watercolor D, Brush A, Marker 1/2/3 = A/D/F; the classic Marker keeps its old look (Rv=0, no PenLook)",
                  picksLive, "");
            // A pen in one list and not in the other would be stamped with no look, or carry a look nothing draws.
            var split = Enum.GetValues<PenType>().Where(p => PenRenderVersion.HasPenLook(p) != (PenLooks.Default(p) != null)).ToList();
            Check("Every pen that HasPenLook has a PenLooks.Default, and no other pen has one",
                  split.Count == 0 && !PenRenderVersion.HasPenLook((PenType)18) && PenLooks.Default((PenType)18) == null, string.Join(",", split));

            var testLooks = new (string Name, PenType Pen, float Size, PenLook Look)[]
            {
                ("Crayon", PenType.Crayon, 14f, new CrayonLook
                {
                    Name = "TestCrayon",
                    SpacingFactor = 0.14f, SpacingMin = 0.52f, SpacingJitter = 0.82f,
                    Chunks = new[] { 5, 8, 12 }, Crumbs = new[] { 1, 2, 4 },
                    ChunkComp = new[] { 1.60f, 1.02f, 0.70f }, CrumbComp = new[] { 1.50f, 1.0f, 0.68f },
                    RadBase = 0.55f, RadPress = 0.60f, OffsetSpread = 1.56f, EdgeWobble = 0.18f,
                    Grain = new GrainSpec
                    {
                        Res = 2048, TexelWorld = 0.62f, Coarse = 0.24f, Medium = 0.50f, Fine = 0.54f, Speckle = 0.18f,
                        Warp = 3.0f, Seed = 43,
                        Lo = new[] { 0.44f, 0.22f, 0.00f }, Hi = new[] { 0.90f, 0.64f, 0.34f }, Floor = 0.05f, Gain = 1f,
                    },
                }),
                ("Watercolor", PenType.Watercolor, 16f, new WatercolorLook
                {
                    Name = "TestWatercolor",
                    SpacingFactor = 0.16f, SpacingMin = 0.6f, Dabs = new[] { 1, 1, 2 },
                    RadBase = 0.86f, RadPress = 0.88f, EdgeWobble = 0.17f,
                    InteriorAlpha = 0.42f, FringeAlpha = 0.76f, FringeCenter = 0.36f, FringeWidth = 0.26f, EdgeSoftness = 0.22f,
                    PressAlphaMin = 0.68f,
                    Grain = new GrainSpec
                    {
                        Res = 2048, TexelWorld = 0.72f, Coarse = 0.24f, Medium = 0.54f, Fine = 0.50f, Speckle = 0.12f,
                        Warp = 3.6f, Seed = 71,
                        Lo = new[] { 0.12f, 0.12f, 0.12f }, Hi = new[] { 0.92f, 0.92f, 0.92f }, Floor = 0.62f, Gain = 1f,
                    },
                }),
                ("Brush", PenType.Brush, 13f, new BrushLook
                {
                    Name = "TestBrush",
                    SpacingFactor = 0.12f, SpacingMin = 0.42f,
                    Bristles = new[] { 5, 9, 13 },
                    BodyComp = new[] { 1.35f, 1.0f, 0.84f }, BristleComp = new[] { 1.58f, 1.0f, 0.70f },
                    RadBase = 0.10f, RadPress = 1.75f, PressExp = 1.80f,
                    FlatWidth = 0.98f, EdgeBell = 0.55f, BodyDryFade = 0.72f, DrySplit = 0.68f,
                    BristleShape = 1,
                }),
                ("Marker", PenType.Marker, 15f, new MarkerLook
                {
                    Name = "TestMarker",
                    NibAngleDeg = 45f, WidthMul = 1.65f, ThinRatio = 0.22f, BaseAlpha = 0.72f,
                }),
                ("MarkerSoft", PenType.Marker, 15f, new MarkerLook
                {
                    Name = "TestMarkerSoft",
                    NibAngleDeg = 40f, WidthMul = 1.65f, ThinRatio = 0.30f, PressWidth = 0.75f,
                    BaseAlpha = 0.80f, TipRoundness = 0.40f, EdgeSoftness = 1.6f,
                }),
            };

            bool allPathsOk = true;
            bool allBoundsOk = true;
            bool allDetOk = true;
            var pathSummary = new List<string>();
            var boundsSummary = new List<string>();
            var detSummary = new List<string>();

            foreach (var (name, pen, sz, lk) in testLooks)
            {
                var pts = new List<StrokePoint>(61);
                for (int i = 0; i <= 60; i++)
                {
                    float t = i / 60f;
                    pts.Add(new StrokePoint(60f + t * 200f, 90f + 22f * MathF.Sin(t * 7f), 0.10f + 0.90f * t));
                }
                var st = new PenStroke { Pen = pen, Rv = 1, Seed = 71000 + (int)pen, Color = "#1E6BB8", Size = sz, Sens = 1f, Points = pts };
                var tap = new PenStroke { Pen = pen, Rv = 1, Seed = 71099, Color = "#1E6BB8", Size = sz, Sens = 1f, Points = new() { new(90f, 90f, 0.7f) } };
                var micro = new PenStroke { Pen = pen, Rv = 1, Seed = 71088, Color = "#1E6BB8", Size = sz, Sens = 1f, Points = new() { new(90f, 90f, 0.7f), new(90.2f, 90.1f, 0.7f) } };
                var inkCol = ColorUtil.Parse(st.Color);

                // (a) No draw path crashes across Fast/Normal/High, Direct/Cache/Wet, tap & micro
                bool pOk = true;
                try
                {
                    foreach (var q in new[] { PenQualityLevel.Fast, PenQualityLevel.Normal, PenQualityLevel.High })
                    {
                        using var rt = new CanvasRenderTarget(device, 340, 180, 96f);
                        using (var ds = rt.CreateDrawingSession())
                        {
                            ds.Clear(Colors.Transparent);
                            StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, inkCol, 1f, q, lk);
                            StampRenderer.DrawDirect(ds, device, tap, Vector2.Zero, 1, inkCol, 1f, q, lk);
                            StampRenderer.DrawDirect(ds, device, micro, Vector2.Zero, 2, inkCol, 1f, q, lk);
                        }
                        var px = rt.GetPixelBytes();
                        int inked = 0;
                        for (int k = 3; k < px.Length; k += 4) if (px[k] > 4) inked++;
                        if (inked < 100) pOk = false;
                    }
                    using (var cache = new StrokeBitmapCache())
                    using (var rt = new CanvasRenderTarget(device, 340, 180, 96f))
                    {
                        cache.WarmBake(device, st, inkCol, PenQualityLevel.Normal, 1f, lk);
                        using var ds = rt.CreateDrawingSession();
                        ds.Clear(Colors.White);
                        cache.DrawCached(ds, device, st, Vector2.Zero, inkCol, 1f, PenQualityLevel.Normal, 1f, false, lk);
                    }
                    using (var wet = new WetStampBuffer())
                    using (var rt = new CanvasRenderTarget(device, 340, 180, 96f))
                    {
                        var live = new PenStroke { Pen = st.Pen, Rv = st.Rv, Seed = st.Seed, Color = st.Color, Size = st.Size, Sens = st.Sens };
                        for (int i = 0; i < st.Points.Count; i += 6)
                        {
                            for (int j = i; j < Math.Min(st.Points.Count, i + 6); j++) live.Points.Add(st.Points[j]);
                            using var ds = rt.CreateDrawingSession();
                            ds.Clear(Colors.White);
                            wet.DrawIncremental(ds, device, live, inkCol, PenQualityLevel.Normal, 1f, lk);
                        }
                    }
                }
                catch { pOk = false; }
                if (!pOk) allPathsOk = false;
                pathSummary.Add($"{name}={(pOk ? "ok" : "FAIL")}");

                // (b) Bounds check: every inked pixel sits inside [bx0 - bakePad, by0 - bakePad, bx1 + bakePad, by1 + bakePad]
                float bakePad = StampRenderer.BakePadFor(st, lk);
                int margin = (int)Math.Ceiling(bakePad + 60f);
                int bw = margin * 2 + 140;
                int bh = margin * 2 + 40;
                var bPts = new List<StrokePoint>(33);
                for (int i = 0; i <= 32; i++)
                {
                    float t = i / 32f;
                    bPts.Add(new StrokePoint(margin + 140f * t, margin + 20f * MathF.Sin(t * MathF.Tau), 1.0f));
                }
                var bSt = new PenStroke { Pen = pen, Rv = 1, Seed = 72000 + (int)pen, Color = "#1E6BB8", Size = sz, Sens = 1f, Points = bPts };
                bSt.GetBounds(out float bx0, out float by0, out float bx1, out float by1);
                int outsidePx = 0;
                using (var rt = new CanvasRenderTarget(device, bw, bh, 96f))
                {
                    using (var ds = rt.CreateDrawingSession())
                    {
                        ds.Clear(Colors.Transparent);
                        StampRenderer.DrawDirect(ds, device, bSt, Vector2.Zero, bSt.Points.Count, inkCol, 1f, PenQualityLevel.High, lk);
                    }
                    var px = rt.GetPixelBytes();
                    for (int y = 0; y < bh; y++)
                    {
                        for (int x = 0; x < bw; x++)
                        {
                            byte a = px[(y * bw + x) * 4 + 3];
                            if (a <= 2) continue;
                            if (x < bx0 - bakePad || x > bx1 + bakePad || y < by0 - bakePad || y > by1 + bakePad)
                                outsidePx++;
                        }
                    }
                }
                if (outsidePx > 0) allBoundsOk = false;
                boundsSummary.Add($"{name}(pad={bakePad:F1},out={outsidePx})");

                // (c) Determinism check: two independent renders are bit-identical
                byte[] RenderOnce()
                {
                    using var rt = new CanvasRenderTarget(device, 340, 180, 96f);
                    using (var ds = rt.CreateDrawingSession())
                    {
                        ds.Clear(Colors.Transparent);
                        StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, st.Points.Count, inkCol, 1f, PenQualityLevel.Normal, lk);
                    }
                    return rt.GetPixelBytes();
                }
                var r1 = RenderOnce();
                var r2 = RenderOnce();
                bool det = r1.AsSpan().SequenceEqual(r2);
                if (!det) allDetOk = false;
                detSummary.Add($"{name}={(det ? "exact" : "DIFF")}");
            }

            Check("Pick-sheet 2 looks draw cleanly without crashes across Fast/Normal/High and Direct/Cache/Wet/tap/micro paths",
                  allPathsOk, string.Join(", ", pathSummary));
            Check("Pick-sheet 2 BakePadFor bounds cover 100% of inked pixels at full pressure (0 outside pixels)",
                  allBoundsOk, string.Join(", ", boundsSummary));
            Check("Pick-sheet 2 pixel output is bit-identical across repeated draws (deterministic)",
                  allDetOk, string.Join(", ", detSummary));

            // (d) Marker one-pass no-self-overlap darkening & Watercolor wet-fringe invariants
            {
                var mkLook = new MarkerLook { Name = "InvMarker", NibAngleDeg = 45f, WidthMul = 1.6f, ThinRatio = 0.25f, BaseAlpha = 0.50f };
                var fig8 = new List<StrokePoint>(81);
                for (int i = 0; i <= 80; i++)
                {
                    float t = i / 80f;
                    float th = t * MathF.Tau;
                    fig8.Add(new StrokePoint(120f + 70f * MathF.Sin(th), 90f + 45f * MathF.Sin(th * 2f), 0.7f));
                }
                var mkStroke = new PenStroke { Pen = PenType.Marker, Rv = 1, Seed = 1, Color = "#1E6BB8", Size = 12f, Points = fig8 };
                int maxSingleA = 0;
                using (var rt = new CanvasRenderTarget(device, 240, 180, 96f))
                {
                    using (var ds = rt.CreateDrawingSession())
                    {
                        ds.Clear(Colors.Transparent);
                        StampRenderer.DrawDirect(ds, device, mkStroke, Vector2.Zero, mkStroke.Points.Count, ColorUtil.Parse("#1E6BB8"), 1f, PenQualityLevel.Normal, mkLook);
                    }
                    var px = rt.GetPixelBytes();
                    for (int k = 3; k < px.Length; k += 4) if (px[k] > maxSingleA) maxSingleA = px[k];
                }
                // Two separate strokes crossing at (120, 90) MUST darken above single-pass 0.50 (~128)
                var sA = new PenStroke { Pen = PenType.Marker, Rv = 1, Color = "#1E6BB8", Size = 12f, Points = new() { new(60, 60, 0.7f), new(180, 120, 0.7f) } };
                var sB = new PenStroke { Pen = PenType.Marker, Rv = 1, Color = "#1E6BB8", Size = 12f, Points = new() { new(60, 120, 0.7f), new(180, 60, 0.7f) } };
                int maxTwoA = 0;
                using (var rt = new CanvasRenderTarget(device, 240, 180, 96f))
                {
                    using (var ds = rt.CreateDrawingSession())
                    {
                        ds.Clear(Colors.Transparent);
                        StampRenderer.DrawDirect(ds, device, sA, Vector2.Zero, 2, ColorUtil.Parse("#1E6BB8"), 1f, PenQualityLevel.Normal, mkLook);
                        StampRenderer.DrawDirect(ds, device, sB, Vector2.Zero, 2, ColorUtil.Parse("#1E6BB8"), 1f, PenQualityLevel.Normal, mkLook);
                    }
                    var px = rt.GetPixelBytes();
                    for (int k = 3; k < px.Length; k += 4) if (px[k] > maxTwoA) maxTwoA = px[k];
                }
                bool markerOnePassOk = maxSingleA >= 124 && maxSingleA <= 130 && maxTwoA >= 180;

                // Watercolor wet fringe: rim alpha > interior alpha AND self-crossing interior stays flat
                var wcLook = new WatercolorLook
                {
                    Name = "InvWC", RadBase = 1.0f, RadPress = 0.0f, EdgeWobble = 0f, DabJitter = 0f, DabAspectSpan = 0f,
                    InteriorAlpha = 0.35f, FringeAlpha = 0.78f, FringeCenter = 0.34f, FringeWidth = 0.22f, EdgeSoftness = 0.20f,
                    PressAlphaMin = 1.0f, Grain = null
                };
                var wcPts = new List<StrokePoint>(65);
                for (int i = 0; i <= 32; i++) wcPts.Add(new StrokePoint(40f + i * 5f, 90f, 0.8f));
                for (int i = 0; i <= 32; i++) wcPts.Add(new StrokePoint(120f, 30f + i * 3.75f, 0.8f)); // self-crossing at (120, 90)
                var wcStroke = new PenStroke { Pen = PenType.Watercolor, Rv = 1, Seed = 42, Color = "#1B5E99", Size = 18f, Points = wcPts };
                int wcCenterA = 0, wcRimMaxA = 0;
                using (var rt = new CanvasRenderTarget(device, 240, 180, 96f))
                {
                    using (var ds = rt.CreateDrawingSession())
                    {
                        ds.Clear(Colors.Transparent);
                        StampRenderer.DrawDirect(ds, device, wcStroke, Vector2.Zero, wcStroke.Points.Count, ColorUtil.Parse("#1B5E99"), 1f, PenQualityLevel.Normal, wcLook);
                    }
                    var px = rt.GetPixelBytes();
                    wcCenterA = px[(90 * 240 + 120) * 4 + 3];
                    for (int y = 60; y <= 120; y++)
                    {
                        byte a = px[(y * 240 + 70) * 4 + 3];
                        if (a > wcRimMaxA) wcRimMaxA = a;
                    }
                }
                bool wcFringeOk = wcCenterA >= 80 && wcCenterA <= 105 && wcRimMaxA >= 165 && wcRimMaxA > wcCenterA + 60;
                Check("Marker one-pass vector ribbon never self-darkens & Watercolor wet-fringe max accumulation preserves flat interior + dark rim",
                      markerOnePassOk && wcFringeOk,
                      $"Marker(singleMaxA={maxSingleA}, twoStrokeMaxA={maxTwoA}), Watercolor(crossCenterA={wcCenterA}, rimMaxA={wcRimMaxA})");
            }

            // (e) Performance budgets: WetStroke (<= 3.0 ms/frame) and CommitBake (<= 25.0 ms) for Crayon, Watercolor, Brush, Marker
            {
                var benchTargets = new (string Name, PenType Pen, float Size, PenLook Look)[]
                {
                    ("Crayon", PenType.Crayon, 7f, testLooks[0].Look),
                    ("Watercolor", PenType.Watercolor, 9f, testLooks[1].Look),
                    ("Brush", PenType.Brush, 7f, testLooks[2].Look),
                    ("Marker", PenType.Marker, 8.5f, testLooks[3].Look),
                };

                bool wetBudgetsOk = true;
                bool commitBudgetsOk = true;
                var wetLog = new List<string>();
                var commitLog = new List<string>();

                using var syncTarget = new CanvasRenderTarget(device, 16, 16, 96f);
                foreach (var (name, pen, sz, lk) in benchTargets)
                {
                    // WetStroke benchmark (60 frames x 4 new pts/frame)
                    using var wetRt = new CanvasRenderTarget(device, 256, 256, 96f);
                    using var wb = new WetStampBuffer();
                    var wPts = new List<StrokePoint>(244) { new(20f, 128f, 0.5f) };
                    var wSt = new PenStroke { Pen = pen, Rv = 1, Seed = 88000 + (int)pen, Color = "#1A1A1A", Size = sz, Sens = 1f, Points = wPts };
                    wPts.Add(new StrokePoint(24f, 129f, 0.55f));
                    using (var wds = wetRt.CreateDrawingSession()) { wds.Clear(Colors.White); wb.DrawIncremental(wds, wetRt, wSt, Colors.Black, PenQualityLevel.Normal, 1f, lk); }
                    _ = wetRt.GetPixelBytes(0, 0, 1, 1);
                    wb.Reset(); wPts.Clear(); wPts.Add(new StrokePoint(20f, 128f, 0.5f));
                    const int nFrames = 60;
                    var swWet = Stopwatch.StartNew();
                    for (int f = 0; f < nFrames; f++)
                    {
                        for (int k = 0; k < 4; k++)
                        {
                            float t = wPts.Count / 240f;
                            wPts.Add(new StrokePoint(20f + t * 880f, 128f + 60f * MathF.Sin(t * 14f), 0.25f + 0.70f * MathF.Sin(t * MathF.PI)));
                        }
                        var hd = wPts[^1];
                        using var ds = wetRt.CreateDrawingSession();
                        ds.Clear(Colors.White);
                        ds.Transform = Matrix3x2.CreateTranslation(128f - hd.X, 128f - hd.Y);
                        wb.DrawIncremental(ds, wetRt, wSt, Colors.Black, PenQualityLevel.Normal, 1f, lk);
                    }
                    _ = wetRt.GetPixelBytes(0, 0, 1, 1);
                    swWet.Stop();
                    double wetMs = swWet.Elapsed.TotalMilliseconds / nFrames;
                    Console.WriteLine($"BENCHMARK [WetStroke {name} new]: avg={wetMs:F3} ms/frame (budget <= 3.0 ms)");
                    if (wetMs > 3.0) wetBudgetsOk = false;
                    wetLog.Add($"{name}={wetMs:F3}ms");

                    // CommitBake benchmark (~1,800-2,000 stamps or 600-point long stroke)
                    float step = Math.Max(lk.SpacingMin, sz * lk.SpacingFactor);
                    float targetArc = pen == PenType.Marker ? 1800f : Math.Min(3600f, 1950f * step);
                    float amp = 110f;
                    float cycles = Math.Max(2f, targetArc / (4f * amp));
                    var cPts = new List<StrokePoint>(601);
                    for (int i = 0; i <= 600; i++)
                    {
                        float t = i / 600f;
                        cPts.Add(new StrokePoint(40f + t * 1360f, 180f + amp * MathF.Sin(t * MathF.Tau * cycles), 0.25f + 0.70f * MathF.Sin(t * MathF.PI)));
                    }
                    var cSt = new PenStroke { Pen = pen, Rv = 1, Seed = 89000 + (int)pen, Color = "#1A1A1A", Size = sz, Sens = 1f, Points = cPts };
                    using var cCache = new StrokeBitmapCache();
                    // Warmup
                    cCache.WarmBake(device, cSt, Colors.Black, PenQualityLevel.Normal, 1f, lk);
                    _ = syncTarget.GetPixelBytes(0, 0, 1, 1);
                    int cStamps = 0, cSprites = 0;
                    const int cRuns = 3;
                    double cSum = 0;
                    for (int r = 0; r < cRuns; r++)
                    {
                        cCache.Clear();
                        var swC = Stopwatch.StartNew();
                        (cStamps, cSprites) = cCache.WarmBake(device, cSt, Colors.Black, PenQualityLevel.Normal, 1f, lk);
                        _ = syncTarget.GetPixelBytes(0, 0, 1, 1);
                        swC.Stop();
                        cSum += swC.Elapsed.TotalMilliseconds;
                    }
                    double cMs = cSum / cRuns;
                    Console.WriteLine($"BENCHMARK [CommitBake {name} new, {cStamps} st / {cSprites} sp]: {cMs:F2} ms (budget <= 25.0 ms)");
                    if (cMs > 25.0) commitBudgetsOk = false;
                    commitLog.Add($"{name}={cMs:F2}ms");
                }

                Check("Pick-sheet 2 WetStroke frame budgets <= 3.0 ms/frame (Crayon, Watercolor, Brush, Marker)",
                      wetBudgetsOk, string.Join(", ", wetLog));
                Check("Pick-sheet 2 CommitBake budgets <= 25.0 ms (Crayon, Watercolor, Brush, Marker)",
                      commitBudgetsOk, string.Join(", ", commitLog));
            }
        }
    return res;
}

/// <summary>CONCEPTS-REF 73: the owner's six picks through the app's own route. Nothing here names a look,
/// so what is measured is what <see cref="PenLooks.Default"/> gives the page.</summary>
static List<(string Label, bool Ok, string Detail)> RunSection13(CanvasDevice device)
{
    var res = new List<(string, bool, string)>();
    void Check(string label, bool ok, string detail = "") => res.Add((label, ok, detail));
    var six = new (PenType Pen, float Size)[]
    {
        (PenType.Crayon, 7f), (PenType.Watercolor, 14f), (PenType.Brush, 9f),
        (PenType.Marker1, 9f), (PenType.Marker2, 9f), (PenType.Marker3, 9f),
    };
    static void Diff(byte[] a, byte[] b, out double meanPct, out int over8)
    {
        long sum = 0; over8 = 0;
        for (int i = 0; i < a.Length; i++) { int d = Math.Abs(a[i] - b[i]); sum += d; if (d > 8) over8++; }
        meanPct = sum / (double)a.Length / 255.0 * 100.0;
    }

    // (a0) 74.6: a faded layer fades the whole stroke once, wherever it is drawn. Fading every stamp instead lets
    // overlapping stamps add up again, and a 40% layer came out of the exporters at almost full strength.
    {
        bool fadeOk = true;
        var log = new List<string>();
        foreach (var pen in Enum.GetValues<PenType>().Where(PenRenderVersion.HasPenLook))
        {
            var pts = new List<StrokePoint>();
            for (int i = 0; i <= 90; i++) pts.Add(new StrokePoint(40f + i * 2.8f, 90f + 30f * MathF.Sin(i / 10f), 0.15f + 0.8f * i / 90f));
            var st = new PenStroke { Pen = pen, Rv = PenRenderVersion.LatestRv(pen), Seed = 74600 + (int)pen, Color = "#1E6BB8", Size = 12f, Points = pts };
            var ink = ColorUtil.Parse(st.Color);
            byte[] Clear(Action<CanvasDrawingSession> draw)
            {
                using var rt = new CanvasRenderTarget(device, 340, 180, 96f);
                using (var ds = rt.CreateDrawingSession()) { ds.Clear(Colors.Transparent); draw(ds); }
                return rt.GetPixelBytes();
            }
            int Off(byte[] full, byte[] faded)
            {
                int bad = 0;
                for (int i = 0; i < full.Length; i++) if (Math.Abs(faded[i] - full[i] * 0.4f) > 3f) bad++;
                return bad;
            }
            int page = Off(Clear(ds => StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, pts.Count, ink, 1f, PenQualityLevel.Normal)),
                           Clear(ds => StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, pts.Count, ink, 0.4f, PenQualityLevel.Normal)));
            int quick = Off(Clear(ds => StampRenderer.DrawDirectFastPreview(ds, device, st, Vector2.Zero, pts.Count, ink, 1f)),
                            Clear(ds => StampRenderer.DrawDirectFastPreview(ds, device, st, Vector2.Zero, pts.Count, ink, 0.4f)));
            var whole = StampRenderer.RenderExportImage(device, st, ink, 1f, PenQualityLevel.Normal, 1f)!.Bgra8;
            var file = StampRenderer.RenderExportImage(device, st, ink, 0.4f, PenQualityLevel.Normal, 1f)!.Bgra8;
            int export = 0;
            for (int i = 3; i < whole.Length; i += 4) if (Math.Abs(file[i] - whole[i] * 0.4f) > 3f) export++;
            if (page > 12 || quick > 12 || export > 12) fadeOk = false;
            log.Add($"{pen}:{page}/{quick}/{export}");
        }
        Check("a layer at 40% shows and exports every stamped pen at 40% of its strength", fadeOk, string.Join(" ", log));
    }

    // (a) direct = cache = wet, on a black and a white page: exports, page and live stroke all look alike
    {
        bool cacheOk = true, wetOk = true, exportOk = true;
        var log = new List<string>();
        var exportLog = new List<string>();
        foreach (var (pen, size) in six)
            foreach (bool dark in new[] { true, false })
            {
                var pts = new List<StrokePoint>();
                for (int i = 0; i <= 120; i++)
                {
                    float t = i / 120f;
                    pts.Add(new StrokePoint(40f + t * 260f, 90f + 34f * MathF.Sin(t * 9f), 0.10f + 0.88f * t));
                }
                var st = new PenStroke { Pen = pen, Rv = PenRenderVersion.LatestRv(pen), Seed = 73000 + (int)pen, Color = "#1E6BB8", Size = size, Points = pts };
                var ink = ColorUtil.Parse(st.Color);
                byte[] Shot(Action<CanvasDrawingSession> draw)
                {
                    using var rt = new CanvasRenderTarget(device, 340, 180, 96f);
                    using (var ds = rt.CreateDrawingSession()) { ds.Clear(dark ? Colors.Black : Colors.White); draw(ds); }
                    return rt.GetPixelBytes();
                }
                var direct = Shot(ds => StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, pts.Count, ink, 1f, PenQualityLevel.Normal));
                using var cache = new StrokeBitmapCache();
                cache.WarmBake(device, st, ink, PenQualityLevel.Normal, 1f);
                var baked = Shot(ds => cache.DrawCached(ds, device, st, Vector2.Zero, ink, 1f, PenQualityLevel.Normal, 1f, false));
                using var wet = new WetStampBuffer();
                var live = st.CloneWithPoints(new List<StrokePoint>());
                byte[] lifted = direct;
                for (int i = 0; i < pts.Count; i += 5)
                {
                    live.Points.AddRange(pts.Skip(i).Take(5));
                    lifted = Shot(ds => wet.DrawIncremental(ds, device, live, ink, PenQualityLevel.Normal, 1f));
                }
                Diff(direct, baked, out double m1, out int o1);
                Diff(baked, lifted, out double m2, out int o2);
                if (m1 >= 0.10 || o1 > 12) cacheOk = false;
                if (m2 >= 0.10 || o2 > 12) wetOk = false;
                log.Add($"{pen}/{(dark ? "B" : "W")}:{m1:F3}%/{o1},{m2:F3}%/{o2}");

                // PDF, SVG and HTML carry a stamped stroke as a picture with its own transparency: laid on the
                // page it must have the page's strength (its pixels sit on a grid of their own, so sums, not pixels).
                if (StampRenderer.RenderExportImage(device, st, ink, 1f, PenQualityLevel.Normal, 1f) is not { } img) { exportOk = false; continue; }
                double onPage = 0, inFile = 0;
                int bg = dark ? 0 : 255;
                for (int i = 0; i < direct.Length; i++) if (i % 4 != 3) onPage += Math.Abs(direct[i] - bg);
                for (int i = 0; i < img.Bgra8.Length; i++)
                    if (i % 4 != 3) inFile += Math.Abs(img.Bgra8[i] - bg) * img.Bgra8[i - i % 4 + 3] / 255.0;
                double ratio = inFile / Math.Max(1, onPage);
                if (ratio is < 0.98 or > 1.02) exportOk = false;
                exportLog.Add($"{pen}/{(dark ? "B" : "W")}={ratio:F3}");
            }
        Check("Six picks: the picture in a PDF, SVG or HTML export is as strong as the page (within 2%)", exportOk, string.Join(" ", exportLog));
        Check("Six picks: saved page vs direct path (exports, print) are the same picture on black & white (mean < 0.1%, at most 12 channel values over 8 levels)", cacheOk, string.Join(" ", log));
        Check("Six picks: the live stroke is the saved stroke, so nothing pops when the pen lifts (same limits)", wetOk, string.Join(" ", log));
    }

    // (b) Fast and High keep Normal's strength
    {
        bool ok = true;
        var log = new List<string>();
        foreach (var (pen, size) in six)
        {
            var pts = new List<StrokePoint>();
            for (int i = 0; i <= 90; i++) { float t = i / 90f; pts.Add(new StrokePoint(30f + t * 250f, 60f + 16f * MathF.Sin(t * 8f), 0.10f + 0.88f * t)); }
            var st = new PenStroke { Pen = pen, Rv = 1, Seed = 74000 + (int)pen, Color = "#000000", Size = size, Points = pts };
            double Ink(PenQualityLevel q)
            {
                using var rt = new CanvasRenderTarget(device, 320, 120, 96f);
                using (var ds = rt.CreateDrawingSession()) { ds.Clear(Colors.White); StampRenderer.DrawDirect(ds, device, st, Vector2.Zero, pts.Count, Colors.Black, 1f, q); }
                var px = rt.GetPixelBytes(); double s = 0;
                for (int i = 0; i < px.Length; i += 4) s += 255 - px[i];
                return s;
            }
            double n = Math.Max(1, Ink(PenQualityLevel.Normal)), f = Ink(PenQualityLevel.Fast) / n, h = Ink(PenQualityLevel.High) / n;
            if (f is < 0.90 or > 1.10 || h is < 0.90 or > 1.10) ok = false;
            log.Add($"{pen}(F={f:F3},H={h:F3})");
        }
        Check("Six picks: Fast and High keep Normal's strength within 10%", ok, string.Join(" ", log));
    }

    // (c) what was already on the page stays as it was drawn
    {
        bool ok = true;
        foreach (var pen in new[] { PenType.Crayon, PenType.Watercolor, PenType.Brush, PenType.Marker, PenType.Ballpoint })
        {
            var old = JsonSerializer.Deserialize<PenStroke>("{\"Pen\":" + (int)pen + ",\"Color\":\"#1E6BB8\",\"Size\":9,\"Points\":[{\"X\":20,\"Y\":30,\"Pressure\":0.3},{\"X\":80,\"Y\":50,\"Pressure\":0.8},{\"X\":140,\"Y\":24,\"Pressure\":0.5}]}")!;
            var again = JsonSerializer.Deserialize<PenStroke>(JsonSerializer.Serialize(old))!;
            ok &= old.Rv == 0 && again.Rv == 0 && !PenRenderVersion.UsesStampEngine(old) && !PenRenderVersion.UsesStampEngine(again);
            byte[] Shot(bool baseline)
            {
                using var rt = new CanvasRenderTarget(device, 170, 80, 96f);
                using (var ds = rt.CreateDrawingSession())
                {
                    ds.Clear(Colors.White);
                    var c = ColorUtil.Parse(again.Color);
                    if (baseline) Baseline189b6f4.Draw(ds, rt, again, Vector2.Zero, again.Points.Count, c, 1f);
                    else if (PenRenderVersion.UsesStampEngine(again)) StampRenderer.DrawDirect(ds, rt, again, Vector2.Zero, again.Points.Count, c, 1f, PenQualityLevel.Normal);
                    else LegacyStrokeRenderer.Draw(ds, rt, again, Vector2.Zero, again.Points.Count, c, 1f);
                }
                return rt.GetPixelBytes();
            }
            ok &= Shot(true).AsSpan().SequenceEqual(Shot(false));
        }
        Check("Old crayon, watercolor, brush, marker and ballpoint strokes (no Rv in the file) are byte-for-byte the picture they were, before and after a save", ok);
    }

    // (d) the pens in a file: an older build keeps them and draws them, and a very early build's pens stay unknown
    {
        var page = new NotePage();
        foreach (var pen in new[] { PenType.Marker1, PenType.Marker2, PenType.Marker3 })
            page.Strokes.Add(new PenStroke { Pen = pen, Rv = 1, Seed = 5, Color = "#1E6BB8", Size = 8f, Points = new() { new(15, 15 + ((int)pen - 101) * 20, 0.4f), new(95, 20 + ((int)pen - 101) * 20, 0.8f) } });
        var inOld = JsonSerializer.Deserialize<OlderBuild189b6f4Page>(JsonSerializer.Serialize(page))!;
        var back = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(inOld))!;
        int inked = 0;
        using (var rt = new CanvasRenderTarget(device, 120, 70, 96f))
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
        Check("Marker 1 to 3 in an older build: every stroke loads, shows as a plain line, and keeps its pen number and points when that build saves",
              back.Strokes.Select(s => (int)s.Pen).SequenceEqual(new[] { 101, 102, 103 }) && back.Strokes.All(s => s.Points.Count == 2) && inked > 1200, $"inked={inked}");

        var early = JsonSerializer.Deserialize<Library>("{\"OilPenSeeded\":true,\"OverhaulPensSeeded\":true,\"Pens\":[{\"Name\":\"My Fountain\",\"Pen\":18,\"Color\":\"#112233\",\"Size\":4},{\"Name\":\"Mine\",\"Pen\":5,\"Color\":\"#AA5500\",\"Size\":11,\"Sens\":0.7,\"Opacity\":0.6,\"Stabiliser\":0.3,\"PressureCurve\":[0,0.4,1]}]}")!;
        string mineBefore = JsonSerializer.Serialize(early.Pens[1]);
        PenSeeding.Seed(early);
        var three = early.Pens.Skip(2).ToList();
        bool seeded = early.Pens.Count == 5 && early.TrialMarkersSeeded &&
            (int)early.Pens[0].Pen == 18 && early.Pens[0].Name == "My Fountain" && !PenRenderVersion.HasPenLook(early.Pens[0].Pen) &&
            JsonSerializer.Serialize(early.Pens[1]) == mineBefore &&
            three.Select(p => p.Pen).SequenceEqual(new[] { PenType.Marker1, PenType.Marker2, PenType.Marker3 }) &&
            three.All(p => p.Color == "#AA5500" && p.Size == 11f && p.Sens == 0.7f && p.Opacity == 0.6f && p.Stabiliser == 0.3f &&
                           p.PressureCurve is { Count: 3 } && !ReferenceEquals(p.PressureCurve, early.Pens[1].PressureCurve)) &&
            !ReferenceEquals(three[0].PressureCurve, three[1].PressureCurve);
        Check("Marker 1 to 3 join an existing library once, set up like its own Marker; that Marker and the early build's pen 18 are untouched", seeded, string.Join(", ", early.Pens.Select(p => $"{p.Name}={(int)p.Pen}")));

        early.TrialMarkersSeeded = false;                       // an older build saved the library and dropped the record
        PenSeeding.Seed(early);
        bool once = early.Pens.Count == 5;
        early.Pens.RemoveAll(p => p.Pen is PenType.Marker1 or PenType.Marker2 or PenType.Marker3);
        PenSeeding.Seed(early);
        bool stayDeleted = early.Pens.Count == 2;
        var fresh = new Library();
        PenSeeding.Seed(fresh);
        Check("The marker seed never doubles, deleted markers stay deleted, and a brand-new library starts without them",
              once && stayDeleted && fresh.TrialMarkersSeeded && !fresh.Pens.Any(p => (int)p.Pen > 100));
    }

    // (e) frame budgets with the real looks; a marker line must not get slower the longer it is
    {
        bool wetOk = true, bakeOk = true, longOk = true;
        var log = new List<string>();
        static double Median(List<double> v) { v.Sort(); return v[v.Count / 2]; }
        foreach (var (pen, size) in six)
        {
            StrokePoint P(int i) => new(500 + 430 * MathF.Sin(i * 0.0213f), 350 + 290 * MathF.Sin(i * 0.0149f + 1f), 0.5f + 0.3f * MathF.Sin(i * 0.05f));
            using var rt = new CanvasRenderTarget(device, 1000, 700, 96f);
            double Frame(int already)
            {
                using var wet = new WetStampBuffer();
                var live = new PenStroke { Pen = pen, Rv = 1, Seed = 9, Color = "#1E6BB8", Size = size };
                for (int i = 0; i < already; i++) live.Points.Add(P(i));
                var ms = new List<double>();
                for (int f = 0; f < 32; f++)
                {
                    for (int k = 0; k < 4; k++) live.Points.Add(P(live.Points.Count));
                    var sw = Stopwatch.StartNew();
                    using (var ds = rt.CreateDrawingSession()) { ds.Clear(Colors.White); wet.DrawIncremental(ds, device, live, Colors.Black, PenQualityLevel.Normal, 1f); }
                    _ = rt.GetPixelBytes(0, 0, 1, 1);
                    if (f > 0) ms.Add(sw.Elapsed.TotalMilliseconds);
                }
                return Median(ms);
            }
            double shortMs = Frame(40), longMs = Frame(4000);
            var line = new PenStroke { Pen = pen, Rv = 1, Seed = 9, Color = "#1E6BB8", Size = size };
            for (int i = 0; i < 600; i++) line.Points.Add(P(i));
            var bakes = new List<double>();
            using (var cache = new StrokeBitmapCache())
                for (int r = 0; r < 6; r++)
                {
                    cache.Clear();
                    var sw = Stopwatch.StartNew();
                    cache.WarmBake(device, line, Colors.Black, PenQualityLevel.Normal, 1f);
                    if (r > 0) bakes.Add(sw.Elapsed.TotalMilliseconds);
                }
            double bake = Median(bakes);
            Console.WriteLine($"BENCHMARK [Pick {pen}]: live frame {shortMs:F2} ms, on a 4,000-point line {longMs:F2} ms, bake {bake:F2} ms");
            if (shortMs > 8.3) wetOk = false;
            if (longMs > 8.3) longOk = false;
            if (bake > 25.0) bakeOk = false;
            log.Add($"{pen}={shortMs:F2}/{longMs:F2}/{bake:F2}");
        }
        Check("Six picks: a live frame fits a 120 Hz frame with the picture read back (<= 8.3 ms)", wetOk, string.Join(" ", log));
        Check("Six picks: it still does on a 4,000-point line (<= 8.3 ms)", longOk, string.Join(" ", log));
        Check("Six picks: baking a 600-point stroke <= 25 ms", bakeOk, string.Join(" ", log));
    }
    return res;
}

static (bool Ok, string Detail) RunCheck11j(CanvasDevice device)
{
    var filler1 = new PenStroke
    {
        Pen = PenType.Pencil, Rv = 1, Seed = 3001, Color = "#111111", Size = 5f, Sens = 1f,
        Points = new List<StrokePoint> { new(100, 100, 0.7f), new(900, 900, 0.7f) }
    };
    var filler2 = new PenStroke
    {
        Pen = PenType.Pencil, Rv = 1, Seed = 3002, Color = "#111111", Size = 5f, Sens = 1f,
        Points = new List<StrokePoint> { new(100, 100, 0.7f), new(900, 900, 0.7f) }
    };
    var filler3 = new PenStroke
    {
        Pen = PenType.Pencil, Rv = 1, Seed = 3004, Color = "#111111", Size = 5f, Sens = 1f,
        Points = new List<StrokePoint> { new(100, 100, 0.7f), new(900, 900, 0.7f) }
    };
    var rampPts = new List<StrokePoint>(81);
    for (int i = 0; i <= 80; i++)
    {
        float t = i / 80f;
        rampPts.Add(new StrokePoint(30f + t * 260f, 80f + 16f * MathF.Sin(t * 7f), 0.05f + 0.93f * t));
    }
    var ramp = new PenStroke { Pen = PenType.Pencil, Rv = 1, Seed = 3003, Color = "#1A1A1A", Size = 8f, Sens = 1f, Points = rampPts };

    byte[] pxFullFast, pxSingle, pxSettledCap, pxPanCap;
    bool capHit, pendingSettled, settledPreview;
    bool panCapHit, panPreview, settledAfterPanCap, settledAfterPanPreview;
    bool preClearPreview, postClearPreview;
    int directSettled;

    using (var rt = new CanvasRenderTarget(device, 340, 160, 96f))
    {
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            StampRenderer.DrawDirect(ds, device, ramp, Vector2.Zero, ramp.Points.Count, Colors.Black, 1f, PenQualityLevel.Fast);
        }
        pxFullFast = rt.GetPixelBytes();

        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            StampRenderer.DrawDirectFastPreview(ds, device, ramp, Vector2.Zero, ramp.Points.Count, Colors.Black, 1f);
        }
        pxSingle = rt.GetPixelBytes();
    }

    using (var capCache = new StrokeBitmapCache(4L * 1024 * 1024))
    using (var rt = new CanvasRenderTarget(device, 340, 160, 96f))
    {
        capCache.WarmBake(device, filler1, Colors.Black, PenQualityLevel.Normal, 1f);
        capCache.BeginFrame(bakeBudgetMs: 100.0, maxBakesPerFrame: 1);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            capCache.DrawCached(ds, device, filler2, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
            // Clear filler2's pixels before drawing ramp so comparison isolates ramp.
            ds.Clear(Colors.White);
            capCache.DrawCached(ds, device, ramp, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
        }
        pxSettledCap = rt.GetPixelBytes();
        capHit = capCache.HitCapThisFrame;
        pendingSettled = capCache.HasPendingBakes;
        directSettled = capCache.LastFrameDirectDraws;
        settledPreview = capCache.HasFastPreviewThisFrame;
    }

    using (var capCache2 = new StrokeBitmapCache(4L * 1024 * 1024))
    using (var rt = new CanvasRenderTarget(device, 340, 160, 96f))
    {
        capCache2.WarmBake(device, filler1, Colors.Black, PenQualityLevel.Normal, 1f);
        capCache2.BeginFrame(bakeBudgetMs: 100.0, maxBakesPerFrame: 1);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            capCache2.DrawCached(ds, device, filler2, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: true);
            ds.Clear(Colors.White);
            capCache2.DrawCached(ds, device, ramp, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: true);
        }
        pxPanCap = rt.GetPixelBytes();
        panCapHit = capCache2.HitCapThisFrame;
        panPreview = capCache2.HasFastPreviewThisFrame;

        // Follow-up settled frame on the full cache (filler3 evicts filler2) must clear the preview flag.
        capCache2.BeginFrame(bakeBudgetMs: 100.0, maxBakesPerFrame: 1);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            capCache2.DrawCached(ds, device, filler3, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
            ds.Clear(Colors.White);
            capCache2.DrawCached(ds, device, ramp, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: false);
        }
        settledAfterPanCap = capCache2.HitCapThisFrame;
        settledAfterPanPreview = capCache2.HasFastPreviewThisFrame;

        // Another panning frame sets the flag again; Clear must reset it.
        capCache2.BeginFrame(bakeBudgetMs: 100.0, maxBakesPerFrame: 1);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            capCache2.DrawCached(ds, device, filler1, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: true);
            capCache2.DrawCached(ds, device, ramp, Vector2.Zero, Colors.Black, 1f, PenQualityLevel.Normal, 1f, isPanningOrZooming: true);
        }
        preClearPreview = capCache2.HasFastPreviewThisFrame;
        capCache2.Clear();
        postClearPreview = capCache2.HasFastPreviewThisFrame;
    }

    int singleVsFullMax = 0;
    for (int i = 0; i < pxFullFast.Length; i++)
    {
        int d = Math.Abs(pxFullFast[i] - pxSingle[i]);
        if (d > singleVsFullMax) singleVsFullMax = d;
    }
    bool settledMatchesFull = pxSettledCap.AsSpan().SequenceEqual(pxFullFast);
    bool panMatchesSingle = pxPanCap.AsSpan().SequenceEqual(pxSingle);
    bool ok = capHit && !pendingSettled && directSettled == 1 && !settledPreview &&
              panCapHit && panPreview && settledAfterPanCap && !settledAfterPanPreview &&
              preClearPreview && !postClearPreview &&
              singleVsFullMax > 40 && settledMatchesFull && panMatchesSingle;
    string detail = $"capHit={capHit}, pending={pendingSettled}, direct={directSettled}, settledPrev={settledPreview}, panCap={panCapHit}, panPrev={panPreview}, settledAfterCap={settledAfterPanCap}, settledAfterPrev={settledAfterPanPreview}, clearPrev={preClearPreview}->{postClearPreview}, singleVsFullMax={singleVsFullMax}, settledExact={settledMatchesFull}, panExact={panMatchesSingle}";
    return (ok, detail);
}

static (bool Ok, string Detail) RunCheck11k(string inkCode)
{
    var pinSettle = PinIn(inkCode, "public InkSurface()",
        "_zoomSettleTimer.Tick",
        "if (_strokeCache.HasFastPreviewThisFrame)",
        "needRepaint = true;",
        "if (needRepaint)",
        "_canvas.Invalidate();");
    var pinMousePanEnd = PinIn(inkCode, "private void CommitGesture(GestureEnd end)",
        "if (_mousePanning)",
        "_mousePanning = false;",
        "_activePointer = null;",
        "if (_strokeCache.HasFastPreviewThisFrame)",
        "ScheduleSettledRepaint();");
    var pinTouchWire = PinIn(inkCode, "public InkSurface()",
        "_canvas.ManipulationStarted += OnManipStarted;",
        "_canvas.ManipulationDelta += OnManipDelta;",
        "_canvas.ManipulationCompleted += OnManipCompleted;");
    var pinTouchDone = PinIn(inkCode, "private void OnManipCompleted(object sender, ManipulationCompletedRoutedEventArgs e)",
        "EndTouchPan();");
    var pinTouchLost = PinIn(inkCode, "private void OnPointerLost(object sender, PointerRoutedEventArgs e)",
        "if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch)",
        "EndTouchPan();",
        "if (_activePointer == null || e.Pointer.PointerId != _activePointer) return;");
    var pinEndTouch = PinIn(inkCode, "private void EndTouchPan()",
        "if (!_touchPanActive) return;",
        "_touchPanActive = false;",
        "ScheduleSettledRepaint();");
    var pinSchedule = PinIn(inkCode, "private void ScheduleSettledRepaint()",
        "if (_zoomSettleTimer.IsEnabled) return;",
        "if (Environment.TickCount64 - _lastViewChangeMs >= 200)",
        "_canvas.Invalidate();",
        "else",
        "_zoomSettleTimer.Start();");
    var pinPalm = PinIn(inkCode, "private void OnManipStarted(",
        "Environment.TickCount64 - _lastPenSeenMs > 400;");
    var pinRuler = PinIn(inkCode, "private void OnManipDelta(",
        "if (RulerMode && Math.Abs(e.Delta.Rotation) > 0.01)");
    bool allOk = pinSettle.Ok && pinMousePanEnd.Ok && pinTouchWire.Ok && pinTouchDone.Ok &&
                 pinTouchLost.Ok && pinEndTouch.Ok && pinSchedule.Ok && pinPalm.Ok && pinRuler.Ok;
    string why = allOk ? "" : string.Join("; ", new[] {
        pinSettle.Why, pinMousePanEnd.Why, pinTouchWire.Why, pinTouchDone.Why,
        pinTouchLost.Why, pinEndTouch.Why, pinSchedule.Why, pinPalm.Why, pinRuler.Why
    }.Where(s => s.Length > 0));
    return (allOk, why);
}

static string ExtractFirstPdfContentStream(byte[] pdfBytes)
{
    string latin = Encoding.Latin1.GetString(pdfBytes);
    int streamIdx = latin.IndexOf("stream\n", StringComparison.Ordinal);
    if (streamIdx < 0) return "";
    int dataStart = streamIdx + "stream\n".Length;
    int endIdx = latin.IndexOf("\nendstream", dataStart, StringComparison.Ordinal);
    if (endIdx < 0) return "";
    // Skip 2-byte zlib header (0x78 0x9C) if present, then deflate
    int len = endIdx - dataStart;
    if (len <= 2) return "";
    using var ms = new MemoryStream(pdfBytes, dataStart + 2, len - 2);
    using var ds = new DeflateStream(ms, CompressionMode.Decompress);
    using var sr = new StreamReader(ds, Encoding.Latin1);
    return sr.ReadToEnd();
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
