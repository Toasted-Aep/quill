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
            // Read 1x1 pixel sub-region to force D2D/D3D GPU flush without PCIe full-frame copy overhead
            _ = benchRt.GetPixelBytes(0, 0, 1, 1);
        }
        sw.Stop();
        double msPerFrame = sw.Elapsed.TotalMilliseconds / frames;
        double usPerStroke = (msPerFrame * 1000.0) / denseStrokeCount;
        Console.WriteLine($"BENCHMARK [LegacyVectorPage 2000 strokes x 60 pts @ 1920x1080]: {msPerFrame:F2} ms/frame, {msPerFrame / denseStrokeCount:F4} ms/stroke ({usPerStroke:F2} us/stroke)");
        Check("Legacy dense-page benchmark completes cleanly offscreen and logs frame & stroke timings",
              msPerFrame > 0 && msPerFrame < 500,
              $"{msPerFrame:F2} ms/frame ({msPerFrame / denseStrokeCount:F4} ms/stroke)");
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
