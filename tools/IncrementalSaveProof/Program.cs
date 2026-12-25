// Speed round 2, step F7b (Option A): per-page cached UTF-8 incremental save,
// incremental SyncLog.OnSaved, 2,500-step randomised byte-identity model run,
// every invalidation site pinned, and 18 compiling save-code mutants.
//
// Pass --bench to run the 51 MB synthetic library BEFORE vs AFTER benchmark
// for both one-page-edit save and dirty page switch.

using System.Buffers;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Quill.Models;
using Quill.Services;
using QuillProof;

int failures = 0;
int checks = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    checks++;
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

void Report()
{
    foreach (var l in log) Console.WriteLine(l);
    Console.WriteLine();
    Console.WriteLine(failures == 0 ? $"ALL {checks} CHECKS PASSED" : $"{failures} OF {checks} CHECK(S) FAILED");
}

// ---------------------------------------------------------------------------
// 0. Strict isolation in %TEMP% before touching LibraryStore or SyncLog.
// ---------------------------------------------------------------------------
string scratch = Path.Combine(Path.GetTempPath(), "quill-incremental-save-proof", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", scratch);
File.WriteAllText(Path.Combine(scratch, "settings.json"), "{\"DataFolder\":null,\"ImportedLegacy\":true}");

string file = LibraryStore.FilePath;
if (!file.StartsWith(scratch, StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("ABORT: LibraryStore resolved to " + file + ", not inside " + scratch);
    return 2;
}

string localQuill = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill");
string realCursorsPath = Path.Combine(localQuill, "synccursors.json");
string realDeviceIdPath = Path.Combine(localQuill, "deviceid.txt");
byte[]? cursorsBefore = File.Exists(realCursorsPath) ? File.ReadAllBytes(realCursorsPath) : null;
byte[]? deviceIdBefore = File.Exists(realDeviceIdPath) ? File.ReadAllBytes(realDeviceIdPath) : null;

var storeOpts = (JsonSerializerOptions)typeof(LibraryStore)
    .GetField("Opts", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

byte[] ColdFullBytes(Library lib)
{
    string s = JsonSerializer.Serialize(lib, storeOpts);
    using var ms = new MemoryStream();
    using (var sw = new StreamWriter(ms, new UTF8Encoding(false, true), 1024, leaveOpen: true))
    {
        sw.Write(s);
        sw.Flush();
    }
    return ms.ToArray();
}

static bool HasUtf8Bom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;

static string FirstDiff(byte[] expected, byte[] actual)
{
    int min = Math.Min(expected.Length, actual.Length);
    for (int i = 0; i < min; i++)
    {
        if (expected[i] != actual[i])
        {
            int s = Math.Max(0, i - 20);
            int lA = Math.Min(48, expected.Length - s);
            int lB = Math.Min(48, actual.Length - s);
            return $"len {expected.Length} vs {actual.Length}, diff at byte {i}: full=0x{expected[i]:X2} ({Encoding.UTF8.GetString(expected, s, lA)}) vs inc=0x{actual[i]:X2} ({Encoding.UTF8.GetString(actual, s, lB)})";
        }
    }
    return $"len {expected.Length} vs {actual.Length}";
}

// Helper: save via real LibraryStore.Save + Flush and compare disk bytes against ColdFullBytes.
bool SaveAndVerifyDisk(Library lib, out string diff)
{
    bool ok = LibraryStore.Save(lib);
    LibraryStore.Flush();
    if (!ok || LibraryStore.WriteError != null)
    {
        diff = $"Save={ok}, WriteError={LibraryStore.WriteError}";
        return false;
    }
    byte[] expected = ColdFullBytes(lib);
    byte[] disk = File.ReadAllBytes(LibraryStore.FilePath);
    if (HasUtf8Bom(disk) || !expected.AsSpan().SequenceEqual(disk))
    {
        diff = FirstDiff(expected, disk);
        return false;
    }
    diff = $"{disk.Length:N0} B";
    return true;
}

// Helper: parse oplog lines into normalized (K, Id, Parent, J) tuples for parity comparison.
static List<(string K, string Id, string Parent, string? J)> ParseOps(string[] lines)
{
    var list = new List<(string, string, string, string?)>(lines.Length);
    foreach (var l in lines)
    {
        if (string.IsNullOrWhiteSpace(l)) continue;
        using var d = JsonDocument.Parse(l);
        var r = d.RootElement;
        string k = r.GetProperty("K").GetString() ?? "";
        if (k == "_h") continue;
        string id = r.GetProperty("Id").GetString() ?? "";
        string parent = r.GetProperty("Parent").GetString() ?? "";
        string? j = r.TryGetProperty("J", out var jp) && jp.ValueKind != JsonValueKind.Null ? jp.GetString() : null;
        list.Add((k, id, parent, j));
    }
    list.Sort((a, b) =>
    {
        int c = string.CompareOrdinal(a.Item1, b.Item1); if (c != 0) return c;
        c = string.CompareOrdinal(a.Item2, b.Item2); if (c != 0) return c;
        c = string.CompareOrdinal(a.Item3, b.Item3); if (c != 0) return c;
        return string.CompareOrdinal(a.Item4, b.Item4);
    });
    return list;
}

static bool OpsEqual(List<(string K, string Id, string Parent, string? J)> a, List<(string K, string Id, string Parent, string? J)> b)
{
    if (a.Count != b.Count) return false;
    for (int i = 0; i < a.Count; i++)
        if (a[i] != b[i]) return false;
    return true;
}

string ownLog = Path.Combine(scratch, $"oplog.{SyncLog.DeviceId}.jsonl");

// --seed N / --steps N: another random run than the shipped one.
int ArgInt(string name, int fallback)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int v) ? v : fallback;
}

// The exact source file this build compiled or pins (a control's mutated copy included), as code.
// the page fields SyncLog sends, written out by hand; the parts of a continued recording (77.3) only when there are any
string PageJson(NotePage pg) => pg.AudioParts != null
    ? JsonSerializer.Serialize(new { pg.Id, pg.Name, pg.CreatedTicks, pg.Background, pg.Grid, pg.GridSpacing, pg.PenRowVisible, pg.Width, pg.Height, pg.AudioFile, pg.AudioStartTicks, pg.AudioParts }, storeOpts)
    : JsonSerializer.Serialize(new { pg.Id, pg.Name, pg.CreatedTicks, pg.Background, pg.Grid, pg.GridSpacing, pg.PenRowVisible, pg.Width, pg.Height, pg.AudioFile, pg.AudioStartTicks }, storeOpts);
string PageWithLayersJson(NotePage pg) => pg.AudioParts != null
    ? JsonSerializer.Serialize(new { pg.Id, pg.Name, pg.CreatedTicks, pg.Background, pg.Grid, pg.GridSpacing, pg.PenRowVisible, pg.Width, pg.Height, pg.AudioFile, pg.AudioStartTicks, pg.AudioParts, pg.Layers }, storeOpts)
    : JsonSerializer.Serialize(new { pg.Id, pg.Name, pg.CreatedTicks, pg.Background, pg.Grid, pg.GridSpacing, pg.PenRowVisible, pg.Width, pg.Height, pg.AudioFile, pg.AudioStartTicks, pg.Layers }, storeOpts);

string CompiledSource(string key)
{
    string rel = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value ?? "";
    string projDir = SourcePins.FindUp(Path.Combine("tools", "IncrementalSaveProof", "IncrementalSaveProof.csproj")) is { } p
        ? Path.GetDirectoryName(p)!
        : AppContext.BaseDirectory;
    return SourcePins.Code(File.ReadAllText(Path.GetFullPath(Path.Combine(projDir, rel))));
}

void ClearOplogs()
{
    foreach (var f in Directory.GetFiles(scratch, "oplog.*.jsonl*"))
        try { File.Delete(f); } catch { }
}

// Reference in-memory full-scan SyncLog oracle (same hash rules as SyncLog.VisitEntities)
// so we can verify SyncLog incremental parity on EVERY step of the 2,500-step model run!
Dictionary<(string K, Guid Id), string> SnapshotSyncEntities(Library lib)
{
    var map = new Dictionary<(string, Guid), string>();
    foreach (var nb in lib.Notebooks)
    {
        map[("nb", nb.Id)] = JsonSerializer.Serialize(new { nb.Id, nb.Name, nb.Color, nb.CoverEmoji, nb.Folder }, storeOpts);
        foreach (var sec in nb.Sections)
        {
            map[("sec", sec.Id)] = JsonSerializer.Serialize(new { sec.Id, sec.Name }, storeOpts);
            foreach (var pg in sec.Pages)
            {
                map[("pg", pg.Id)] = pg.Layers is { Count: > 0 }
                    ? PageWithLayersJson(pg)
                    : PageJson(pg);
                foreach (var s in pg.Strokes) map[("st", s.Id)] = JsonSerializer.Serialize(s, storeOpts);
                foreach (var s in pg.Shapes) map[("sh", s.Id)] = JsonSerializer.Serialize(s, storeOpts);
                foreach (var t in pg.Texts) map[("tx", t.Id)] = JsonSerializer.Serialize(t, storeOpts);
                foreach (var c in pg.Comments) map[("cm", c.Id)] = JsonSerializer.Serialize(c, storeOpts);
            }
        }
    }
    return map;
}

List<(string K, string Id, string Parent, string? J)> DiffOracle(
    Library lib, Dictionary<(string K, Guid Id), string> prev)
{
    var next = new Dictionary<(string, Guid), (Guid Parent, string Json)>();
    foreach (var nb in lib.Notebooks)
    {
        next[("nb", nb.Id)] = (Guid.Empty, JsonSerializer.Serialize(new { nb.Id, nb.Name, nb.Color, nb.CoverEmoji, nb.Folder }, storeOpts));
        foreach (var sec in nb.Sections)
        {
            next[("sec", sec.Id)] = (nb.Id, JsonSerializer.Serialize(new { sec.Id, sec.Name }, storeOpts));
            foreach (var pg in sec.Pages)
            {
                string pgMeta = pg.Layers is { Count: > 0 }
                    ? PageWithLayersJson(pg)
                    : PageJson(pg);
                next[("pg", pg.Id)] = (sec.Id, pgMeta);
                foreach (var s in pg.Strokes) next[("st", s.Id)] = (pg.Id, JsonSerializer.Serialize(s, storeOpts));
                foreach (var s in pg.Shapes) next[("sh", s.Id)] = (pg.Id, JsonSerializer.Serialize(s, storeOpts));
                foreach (var t in pg.Texts) next[("tx", t.Id)] = (pg.Id, JsonSerializer.Serialize(t, storeOpts));
                foreach (var c in pg.Comments) next[("cm", c.Id)] = (pg.Id, JsonSerializer.Serialize(c, storeOpts));
            }
        }
    }
    var ops = new List<(string, string, string, string?)>();
    foreach (var (k, (parent, json)) in next)
    {
        if (!prev.TryGetValue(k, out var oldJson) || !string.Equals(oldJson, json, StringComparison.Ordinal))
            ops.Add((k.Item1, k.Item2.ToString(), parent.ToString(), json));
    }
    foreach (var k in prev.Keys)
    {
        if (!next.ContainsKey(k))
            ops.Add((k.Item1, k.Item2.ToString(), Guid.Empty.ToString(), null));
    }
    prev.Clear();
    foreach (var (k, (_, json)) in next) prev[k] = json;
    ops.Sort((a, b) =>
    {
        int c = string.CompareOrdinal(a.Item1, b.Item1); if (c != 0) return c;
        c = string.CompareOrdinal(a.Item2, b.Item2); if (c != 0) return c;
        c = string.CompareOrdinal(a.Item3, b.Item3); if (c != 0) return c;
        return string.CompareOrdinal(a.Item4, b.Item4);
    });
    return ops;
}

try
{
    if (args.Contains("--bench", StringComparer.OrdinalIgnoreCase))
    {
        Run51MbBenchmark(scratch, storeOpts);
        return 0;
    }

    Check("isolation: LibraryStore resolved inside %TEMP% scratch folder", true, file);
    LibraryStore.EnableSaving();

    // -----------------------------------------------------------------------
    // 1. Active-page rule, cache hits, and SyncLog incremental scan proof.
    // -----------------------------------------------------------------------
    {
        ClearOplogs();
        var lib = MakeMultiPageLibrary(notebooks: 2, sectionsPerNb: 2, pagesPerSec: 3); // 12 pages
        var allPages = AllPages(lib);
        var p0 = allPages[0];
        var p1 = allPages[1];
        SyncLog.Initialize(lib);
        var oracle = SnapshotSyncEntities(lib);
        LibraryStore.SetActivePage(p0);

        // Warm save (all 12 pages cold -> built and cached)
        bool warmOk = SaveAndVerifyDisk(lib, out string dWarm);
        Check("active-page warm save: byte-identical and populates cache",
              warmOk && LibraryStore.LastSaveUsedIncremental && LibraryStore.LastSaveRebuiltPages == 12 && LibraryStore.LastSaveCachedPages == 0,
              $"{dWarm}, rebuilt={LibraryStore.LastSaveRebuiltPages}, cached={LibraryStore.LastSaveCachedPages}");

        // Steady save: mutate ONLY active page p0 WITHOUT calling InvalidatePage! (catches skip_active_rule!)
        int logBefore = File.Exists(ownLog) ? File.ReadAllLines(ownLog).Length : 0;
        p0.Strokes[0].Color = "#E63946";
        p0.Strokes[0].Points[0].X += 12.5f;
        p0.Strokes.RemoveAt(p0.Strokes.Count - 1); // delete a stroke too (catches skip_synclog_inc_del!)
        p0.Texts[0].Rtf = @"{\rtf1 Active edit T\u00FCrk\u00E7e perch\u00E9 <x&y>}";
        bool activeOk = SaveAndVerifyDisk(lib, out string dActive);
        var expectedOps = DiffOracle(lib, oracle);
        var actualOps = ParseOps(File.Exists(ownLog) ? File.ReadAllLines(ownLog).Skip(logBefore).ToArray() : Array.Empty<string>());
        Check("active-page rule: active page re-serialised without InvalidatePage, 11/12 pages from cache, SyncLog scans 1 page with exact ops & tombstone",
              activeOk && LibraryStore.LastSaveUsedIncremental && LibraryStore.LastSaveRebuiltPages == 1 && LibraryStore.LastSaveCachedPages == 11
              && SyncLog.LastOnSavedUsedIncremental && SyncLog.LastOnSavedScannedPages == 1 && OpsEqual(expectedOps, actualOps),
              $"{dActive}, rebuilt={LibraryStore.LastSaveRebuiltPages}, cached={LibraryStore.LastSaveCachedPages}, syncScanned={SyncLog.LastOnSavedScannedPages}, ops={actualOps.Count}/{expectedOps.Count}");

        // Clean page switch (F6): mutate outgoing p0's ViewX/ViewY/RefFrame WITHOUT saving, switch to p1, then save! (catches skip_switch_inval!)
        p0.ViewX = 432.5;
        p0.ViewY = -128.25;
        p0.ViewZoom = 2.25;
        p0.RefFrame = new ViewFrame(5, 10, 1920, 1080);
        LibraryStore.SetActivePage(p1); // must invalidate outgoing p0!
        p1.Strokes[0].Color = "#2A9D8F";
        logBefore = File.Exists(ownLog) ? File.ReadAllLines(ownLog).Length : 0;
        bool switchOk = SaveAndVerifyDisk(lib, out string dSwitch);
        expectedOps = DiffOracle(lib, oracle);
        actualOps = ParseOps(File.Exists(ownLog) ? File.ReadAllLines(ownLog).Skip(logBefore).ToArray() : Array.Empty<string>());
        Check("switch-away rule (F6 clean switch): outgoing page view/RefFrame change saved byte-identically",
              switchOk && LibraryStore.LastSaveUsedIncremental && LibraryStore.LastSaveRebuiltPages == 2 && LibraryStore.LastSaveCachedPages == 10
              && OpsEqual(expectedOps, actualOps),
              $"{dSwitch}, rebuilt={LibraryStore.LastSaveRebuiltPages}, cached={LibraryStore.LastSaveCachedPages}");

        // Next save on p1: p0 is now clean again -> only 1 page rebuilt!
        p1.Strokes[0].Color = "#264653";
        bool nextOk = SaveAndVerifyDisk(lib, out string dNext);
        expectedOps = DiffOracle(lib, oracle);
        Check("post-switch steady save: only new active page rebuilt (11/12 cached)",
              nextOk && LibraryStore.LastSaveRebuiltPages == 1 && LibraryStore.LastSaveCachedPages == 11,
              $"{dNext}, rebuilt={LibraryStore.LastSaveRebuiltPages}, cached={LibraryStore.LastSaveCachedPages}");
    }

    // -----------------------------------------------------------------------
    // 2. Targeted tests for EVERY cross-page invalidation path & fallback.
    // -----------------------------------------------------------------------
    {
        ClearOplogs();
        var lib = MakeMultiPageLibrary(notebooks: 2, sectionsPerNb: 2, pagesPerSec: 3);
        var all = AllPages(lib);
        var active = all[0];
        var nonActive1 = all[3];
        var nonActive2 = all[5];
        var nonActive3 = all[7];
        var nonActive4 = all[9];
        SyncLog.Initialize(lib);
        var oracle = SnapshotSyncEntities(lib);
        LibraryStore.SetActivePage(active);
        SaveAndVerifyDisk(lib, out _); // warm all 12 pages

        // 2a. Non-active page rename via InvalidatePage (catches skip_inval_page!)
        nonActive1.Name = "Renamed Non-Active \u00C7al\u0131\u015Fma";
        LibraryStore.InvalidatePage(nonActive1);
        int lb = File.Exists(ownLog) ? File.ReadAllLines(ownLog).Length : 0;
        bool okRename = SaveAndVerifyDisk(lib, out string dRen);
        var expRen = DiffOracle(lib, oracle);
        var actRen = ParseOps(File.Exists(ownLog) ? File.ReadAllLines(ownLog).Skip(lb).ToArray() : Array.Empty<string>());
        Check("cross-page: non-active page rename (InvalidatePage) is byte-identical & SyncLog-exact",
              okRename && OpsEqual(expRen, actRen), dRen);

        // 2b. Non-active page batch invalidation via InvalidatePages (catches skip_inval_pages!)
        nonActive2.OcrText = "OCR batch page A";
        nonActive3.OcrText = "OCR batch page B";
        LibraryStore.InvalidatePages(new[] { nonActive2, nonActive3 });
        bool okBatch = SaveAndVerifyDisk(lib, out string dBatch);
        DiffOracle(lib, oracle);
        Check("cross-page: batch InvalidatePages (OCR / reorder / import) is byte-identical", okBatch, dBatch);

        // 2c. Whole-library invalidation via InvalidateAllPageCaches(forceFullNextSave: false) (catches skip_inval_all!)
        nonActive4.OcrText = "Epoch invalidated page";
        LibraryStore.InvalidateAllPageCaches(forceFullNextSave: false);
        bool okEpoch = SaveAndVerifyDisk(lib, out string dEpoch);
        DiffOracle(lib, oracle);
        Check("cross-page: InvalidateAllPageCaches bumps epoch and re-serialises all pages byte-identically",
              okEpoch && LibraryStore.LastSaveRebuiltPages == all.Count && LibraryStore.LastSaveCachedPages == 0, dEpoch);

        // 2d. TakeCommit.Apply on a non-active page (recording finished after page switch! catches skip_takecommit_inval!)
        string audioDir = Path.Combine(scratch, "audio");
        Directory.CreateDirectory(audioDir);
        string take1 = Path.Combine(audioDir, $"{nonActive1.Id:N}-20261223-100000.m4a");
        File.WriteAllBytes(take1, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        var tcRes = TakeCommit.Apply(nonActive1, take1, 638900000000000000L, p => File.Exists(p) && new FileInfo(p).Length > 0, _ => { }, atSessionEnd: false);
        lb = File.Exists(ownLog) ? File.ReadAllLines(ownLog).Length : 0;
        bool okTake = SaveAndVerifyDisk(lib, out string dTake);
        var expTake = DiffOracle(lib, oracle);
        var actTake = ParseOps(File.Exists(ownLog) ? File.ReadAllLines(ownLog).Skip(lb).ToArray() : Array.Empty<string>());
        Check("cross-page: TakeCommit.Apply on non-active page invalidates cache and saves byte-identically",
              tcRes.Kind == TakeCommitKind.Committed && okTake && OpsEqual(expTake, actTake), dTake);

        // 2e. AudioTakeAdoption.Adopt rule 1 (adopt orphan take on non-active page! catches skip_adoption_inval!)
        string take2 = Path.Combine(audioDir, $"{nonActive2.Id:D}-take2.m4a");
        File.WriteAllBytes(take2, new byte[] { 9, 8, 7, 6, 5, 4 });
        var adopt1 = AudioTakeAdoption.Adopt(lib, audioDir);
        bool okAdopt = SaveAndVerifyDisk(lib, out string dAdopt);
        DiffOracle(lib, oracle);
        Check("cross-page: AudioTakeAdoption.Adopt (rule 1) on non-active page invalidates cache",
              adopt1.Adopted.Count == 1 && okAdopt, dAdopt);

        // 2f. AudioTakeAdoption.Adopt rule 3 (repoint moved audio path on non-active page! catches skip_repoint_inval!)
        string movedFileName = $"{nonActive3.Id:N}-moved.m4a";
        string movedTarget = Path.Combine(audioDir, movedFileName);
        File.WriteAllBytes(movedTarget, new byte[] { 1, 1, 2, 3, 5, 8 });
        nonActive3.AudioFile = Path.Combine(scratch, "old-missing-folder", movedFileName);
        nonActive3.AudioStartTicks = 638900000123456789L;
        LibraryStore.InvalidatePage(nonActive3);
        SaveAndVerifyDisk(lib, out _); // warm nonActive3 with the old missing path!
        DiffOracle(lib, oracle);
        var adopt3 = AudioTakeAdoption.Adopt(lib, audioDir);
        bool okRepoint = SaveAndVerifyDisk(lib, out string dRepoint);
        DiffOracle(lib, oracle);
        Check("cross-page: AudioTakeAdoption.Adopt (rule 3 repoint) on non-active page invalidates cache",
              adopt3.Repointed.Count == 1 && okRepoint, dRepoint);

        // 2g. LeftoverBoxes.SweepOnce on non-active page (catches skip_sweep_inval!)
        lib.EmptyBoxSweepDone = false;
        nonActive4.Texts.Add(new TextElement { Id = DetGuid(7777), Rtf = @"{\rtf1\ansi\par}" });
        LibraryStore.InvalidatePage(nonActive4);
        SaveAndVerifyDisk(lib, out _); // warm nonActive4 with the leftover empty box!
        DiffOracle(lib, oracle);
        var sweep = LeftoverBoxes.SweepOnce(lib, DateTime.UtcNow, _ => { });
        bool okSweep = SaveAndVerifyDisk(lib, out string dSweep);
        DiffOracle(lib, oracle);
        Check("cross-page: LeftoverBoxes.SweepOnce on non-active page invalidates cache",
              sweep.Ran && sweep.Removed == 1 && okSweep, dSweep);

        // 2h. UndoRedoManager Undo/Redo/Push/PutBack reaching a non-active page (catches skip_undo_inval!)
        var undoMgr = new UndoRedoManager();
        var addedSt = new PenStroke { Id = DetGuid(7788), Color = "#9900FF", Points = new List<StrokePoint> { new(1, 2, 0.5f), new(5, 6, 0.7f) } };
        undoMgr.Push(new AddStrokeAction(addedSt), nonActive1);
        SaveAndVerifyDisk(lib, out _); // warm nonActive1 with addedSt!
        DiffOracle(lib, oracle);
        undoMgr.Undo(nonActive1); // mutates nonActive1 while active is still `active`!
        bool okUndo = SaveAndVerifyDisk(lib, out string dUndo);
        DiffOracle(lib, oracle);
        undoMgr.Redo(nonActive1);
        bool okRedo = SaveAndVerifyDisk(lib, out string dRedo);
        DiffOracle(lib, oracle);
        Check("cross-page: UndoRedoManager Undo & Redo on non-active page invalidate cache",
              okUndo && okRedo, $"undo={dUndo}, redo={dRedo}");

        // 2i. RepairCheap on a non-active page (catches skip_repair_cheap_inval at runtime AND pin!)
        // Warm nonActive2 with UnitsPerInch = 72 first so repairing NaN -> 96 differs from its cached bytes!
        nonActive2.UnitsPerInch = 72;
        LibraryStore.InvalidatePage(nonActive2);
        SaveAndVerifyDisk(lib, out _);
        DiffOracle(lib, oracle);
        nonActive2.PageSize = PageSizePreset.Custom;
        nonActive2.PageWidth = double.PositiveInfinity;
        nonActive2.UnitsPerInch = double.NaN;
        // Deliberately do NOT call InvalidatePage — RepairCheap inside Save MUST detect and invalidate nonActive2!
        bool okRepairCheap = SaveAndVerifyDisk(lib, out string dRepairCheap);
        DiffOracle(lib, oracle);
        Check("cross-page: RepairCheap repairs non-active Infinity PageWidth / NaN UnitsPerInch and invalidates cache",
              okRepairCheap && nonActive2.PageSize == PageSizePreset.Infinite && nonActive2.PageWidth == 0 && nonActive2.UnitsPerInch == 96, dRepairCheap);

        // 2j. RecoverFromSerializeFailure full-save fallback (catches skip_full_fallback_recover & skip_force_full_flag!)
        // Put NaN on active page (causes serialize to throw!) AND ALSO mutate a cached non-active page without invalidating
        // so that ONLY a true full-save fallback in RecoverFromSerializeFailure picks up BOTH repairs!
        active.Strokes[0].Points[0].X = float.NaN;
        nonActive3.Strokes[0].Points[0].Y = float.NaN; // on a cached clean non-active page!
        nonActive3.OcrText = "mutated-before-recover";  // proves full re-serialisation ran, not cached slice!
        bool okRecover = SaveAndVerifyDisk(lib, out string dRecover);
        bool recoverWasFull = !LibraryStore.LastSaveUsedIncremental;
        DiffOracle(lib, oracle);
        Check("fallback: RecoverFromSerializeFailure repairs whole library and falls back to full save",
              okRecover && recoverWasFull && float.IsFinite(active.Strokes[0].Points[0].X) && float.IsFinite(nonActive3.Strokes[0].Points[0].Y),
              $"{dRecover}, usedIncremental={LibraryStore.LastSaveUsedIncremental}");

        // Warm caches again after full-save fallback
        SaveAndVerifyDisk(lib, out _);
        DiffOracle(lib, oracle);

        // 2k. SyncLog.MergeForeign full-save fallback (catches skip_full_fallback_merge & skip_force_full_flag!)
        // Craft a foreign peer oplog that edits nonActive4 AND add a silent nonActive2 change to verify FULL save runs!
        var peerStroke = new PenStroke { Id = DetGuid(7799), Color = "#00AABB", Points = new List<StrokePoint> { new(3, 4, 0.5f), new(9, 10, 0.8f) } };
        string peerOp = JsonSerializer.Serialize(new
        {
            K = "st", Id = peerStroke.Id, Parent = nonActive4.Id,
            J = JsonSerializer.Serialize(peerStroke, storeOpts),
            N = 1L, A = "peerF7b001", Ts = DateTime.UtcNow.Ticks
        }, storeOpts);
        string peerLog = Path.Combine(scratch, "oplog.peerF7b001.jsonl");
        File.WriteAllText(peerLog, peerOp + "\r\n", new UTF8Encoding(false));
        var merged = SyncLog.MergeForeign(lib);
        // After MergeForeign, the next Save MUST fall back to a full save (LastSaveUsedIncremental == false)!
        bool okMerge = SaveAndVerifyDisk(lib, out string dMerge);
        bool mergeWasFull = !LibraryStore.LastSaveUsedIncremental;
        oracle = SnapshotSyncEntities(lib);
        try { File.Delete(peerLog); } catch { }
        Check("fallback: SyncLog.MergeForeign invalidates all caches and forces full save on next Save",
              merged.Contains(nonActive4.Id) && okMerge && mergeWasFull,
              $"{dMerge}, merged={merged.Count}, usedIncremental={LibraryStore.LastSaveUsedIncremental}");

        // Warm caches again after full-save fallback
        SaveAndVerifyDisk(lib, out _);

        // 2l. DeletePage + RestorePage (catches skip_restore_inval!)
        // Simulate a TrashEntry whose Page still holds a stale clean cache at the current epoch
        // (e.g. modified while detached or carrying cached bytes from before) and restore via LibraryStore.Restore.
        var delNb = lib.Notebooks[1];
        var delSec = delNb.Sections[0];
        var delPg = delSec.Pages[0];
        bool deleted = LibraryStore.DeletePage(lib, delNb, delSec, delPg);
        LibraryStore.Flush();
        DiffOracle(lib, oracle);
        // Mutate the trashed page's name and artificially mark it clean at the current epoch to prove RestorePage invalidates it!
        delPg.Name = "Restored-Mutated-Name";
        delPg._saveCacheDirty = false;
        var entryId = LibraryStore.Trash.Items[0].Id;
        bool restored = LibraryStore.Restore(lib, entryId);
        LibraryStore.Flush();
        byte[] diskAfterRestore = File.ReadAllBytes(LibraryStore.FilePath);
        byte[] fullAfterRestore = ColdFullBytes(lib);
        DiffOracle(lib, oracle);
        Check("cross-page: DeletePage and RestorePage invalidate page cache and save byte-identically",
              deleted && restored && fullAfterRestore.AsSpan().SequenceEqual(diskAfterRestore),
              $"{diskAfterRestore.Length:N0} B");

        // 2m. LibraryStore.Merge (import) + AdoptInPlace
        var importLib = MakeMultiPageLibrary(notebooks: 1, sectionsPerNb: 1, pagesPerSec: 2, seedOffset: 9000);
        int mergedNbs = LibraryStore.Merge(lib, importLib);
        bool okImp = SaveAndVerifyDisk(lib, out string dImp);
        DiffOracle(lib, oracle);
        Check("cross-page: LibraryStore.Merge (import) saves byte-identically",
              mergedNbs == 1 && okImp, dImp);

        var replacement = MakeMultiPageLibrary(notebooks: 1, sectionsPerNb: 1, pagesPerSec: 2, seedOffset: 9500);
        LibraryStore.AdoptInPlace(lib, replacement);
        SyncLog.Initialize(lib);
        LibraryStore.SetActivePage(lib.Notebooks[0].Sections[0].Pages[0]);
        bool okAdoptInPlace = SaveAndVerifyDisk(lib, out string dAdoptInPlace);
        Check("cross-page: LibraryStore.AdoptInPlace resets caches and saves byte-identically",
              okAdoptInPlace, dAdoptInPlace);
    }

    // -----------------------------------------------------------------------
    // 2b. Review 147b: words written to a page that is no longer the open one.
    //     (CONCEPTS-REF 71.4) The writes are the shipping PageWrites; the two
    //     replays take their ORDER from the shipping MainWindow / InkSurface.
    // -----------------------------------------------------------------------
    {
        ClearOplogs();
        var lib = MakeMultiPageLibrary(notebooks: 1, sectionsPerNb: 1, pagesPerSec: 4, seedOffset: 7000);
        var pages = AllPages(lib);
        NotePage left = pages[0], open = pages[1], other = pages[2];
        LibraryStore.SetActivePage(left);
        var pin = new PageComment { Id = DetGuid(7_900_001), X = 5, Y = 5 };
        PageWrites.AddComment(left, pin);
        var openPin = new PageComment { Id = DetGuid(7_900_002), X = 5, Y = 5, Text = "stays" };
        PageWrites.AddComment(open, openPin);
        var axes = new ShapeElement { Id = DetGuid(7_900_003), Kind = ShapeKind.AxesXY, W = 90, H = 90 };
        left.Shapes.Add(axes);
        SyncLog.Initialize(lib);
        var oracle = SnapshotSyncEntities(lib);

        int bErr = 0, sErr = 0, inc = 0, full = 0;
        string? fail = null;
        // One autosave: bytes = a cold full save, sync log = a full diff.
        bool Autosave(string tag) => VerifyStepSave(lib, oracle, 0, tag, ref bErr, ref sErr, ref inc, ref full, ref fail);
        // The page is left and the first autosave after it has run, so its bytes are cached as clean.
        void LeaveAndAutosave()
        {
            LibraryStore.SetActivePage(left);
            Autosave("while open");
            LibraryStore.SetActivePage(open);
            Autosave("first autosave after leaving");
            Autosave("second autosave after leaving");
        }
        void LateWrite(string label, Action write, Func<bool> inModel)
        {
            LeaveAndAutosave();
            fail = null;
            write();
            bool saved = Autosave(label);
            bool disk = SaveAndVerifyDisk(lib, out string d);
            DiffOracle(lib, oracle);
            Check($"late write: {label}", inModel() && saved && disk && LibraryStore.LastSaveUsedIncremental, fail ?? d);
        }

        LateWrite("comment typed after its page was left is saved",
            () => PageWrites.SetCommentText(left, pin, "typed while an export turned the pages"), () => pin.Text.Length > 0);
        LateWrite("comment resolved after its page was left is saved",
            () => PageWrites.SetCommentResolved(left, pin, true), () => pin.Resolved);
        LateWrite("a new pin on a page that is not the registered one is saved",
            () => PageWrites.AddComment(left, new PageComment { Id = DetGuid(7_900_004), Text = "late pin" }), () => left.Comments[^1].Text == "late pin");
        LateWrite("comment deleted after its page was left leaves its own page, not the open one",
            () => PageWrites.RemoveComment(left, pin), () => !left.Comments.Contains(pin) && open.Comments.Contains(openPin) && openPin.Text == "stays");
        LateWrite("axis labels confirmed after their page was left are saved",
            () => PageWrites.SetAxisLabels(left, axes, "time (s)", "speed (m/s)", null), () => axes.AxisLabelX == "time (s)");
        LateWrite("page name confirmed after the page was left goes to that page and is saved",
            () => PageWrites.SetName(left, "Named late"), () => left.Name == "Named late" && open.Name != "Named late");
        LateWrite("page date confirmed after the page was left goes to that page and is saved",
            () => PageWrites.SetCreated(left, 638_000_000_000_000_000), () => left.CreatedTicks == 638_000_000_000_000_000 && open.CreatedTicks != 638_000_000_000_000_000);

        // Replay: SwitchToPageInternal up to a LoadPage that throws (App swallows the exception and the
        // window carries on), then words typed on the page and one autosave.
        string mw = CompiledSource("MainWinPath"), ink = CompiledSource("InkPath");
        const string SwitchSig = "private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)";
        const string FlushSig = "public void FlushTexts(bool releasing)";
        bool registersFirst = SourcePins.PinIn(mw, SwitchSig, "_curPage = page;", "LibraryStore.SetActivePage(page);", "Surface.LoadPage(page);").Ok;
        bool flushMarks = SourcePins.PinIn(ink, FlushSig, "var page = _page;", "model.Rtf = toStore;", "page.InvalidateSaveCache();").Ok;
        void FlushInto(NotePage page, string words)
        {
            page.Texts[0].Rtf = words;
            if (flushMarks) page.InvalidateSaveCache();
        }
        bool ReplayFailedLoad(NotePage typedOn, string words)
        {
            LeaveAndAutosave();
            fail = null;
            if (registersFirst) LibraryStore.SetActivePage(other);
            // Surface.LoadPage(other) throws here. One autosave (the navigation), then the typing.
            Autosave("after the failed load");
            FlushInto(typedOn, words);
            bool saved = Autosave("failed load");
            LibraryStore.SetActivePage(other);
            return saved;
        }
        other.Texts.Add(new TextElement { Id = DetGuid(7_900_005), Rtf = "{\\rtf1 before}" });
        open.Texts.Add(new TextElement { Id = DetGuid(7_900_006), Rtf = "{\\rtf1 before}" });
        LibraryStore.InvalidatePages(new[] { other, open });
        Check("failed page load: words typed on the page that was being opened are saved",
              ReplayFailedLoad(other, "{\\rtf1 typed after a failed load}"), $"registersFirst={registersFirst}, flushMarks={flushMarks} {fail}");
        Check("failed page load: words typed into the boxes still on screen from the page before are saved",
              ReplayFailedLoad(open, "{\\rtf1 typed in the old box}"), $"registersFirst={registersFirst}, flushMarks={flushMarks} {fail}");
        Check("failed page load: the page being opened is registered before it is loaded", registersFirst);
        Check("late writes left no pooled buffers out", LibraryStore.SaveBytes.Outstanding == 0);
    }

    // -----------------------------------------------------------------------
    // 3. Randomised model run: 2,500 random edit sequences across ALL mutators,
    //    comparing incremental SaveBytes vs cold full bytes after EVERY save,
    //    plus SyncLog parity & periodic on-disk verification!
    // -----------------------------------------------------------------------
    {
        ClearOplogs();
        int TotalSteps = ArgInt("--steps", 2500);
        var rng = new Random(ArgInt("--seed", 20261223));
        var lib = MakeMultiPageLibrary(notebooks: 3, sectionsPerNb: 2, pagesPerSec: 3, seedOffset: 5000);
        var active = AllPages(lib)[0];
        var perPageUndo = new Dictionary<Guid, UndoRedoManager>();
        var trashEntries = new List<Guid>();
        string audioDir = Path.Combine(scratch, "rand-audio");
        Directory.CreateDirectory(audioDir);

        SyncLog.Initialize(lib);
        var oracle = SnapshotSyncEntities(lib);
        LibraryStore.SetActivePage(active);

        // Initial warm save
        using (var sb0 = LibraryStore.SerializeForSave(lib))
            SyncLog.OnSaved(lib, sb0.AsReadOnlySequence());

        int idCounter = 10_000_000;
        int mergeSeed = 50_000;
        int peerLamport = 1;
        int byteMismatches = 0;
        int diskMismatches = 0;
        int syncMismatches = 0;
        int incrementalSaves = 0;
        int fullFallbacks = 0;
        string? firstFail = null;
        var recentSteps = new Queue<string>();
        void NoteStep(string s) { recentSteps.Enqueue(s); if (recentSteps.Count > 12) recentSteps.Dequeue(); }

        var opCounts = new Dictionary<string, int>();
        void CountOp(string name) => opCounts[name] = opCounts.TryGetValue(name, out int c) ? c + 1 : 1;

        NotePage? PickNonActive()
        {
            var pages = AllPages(lib);
            var others = pages.Where(p => !ReferenceEquals(p, active)).ToList();
            return others.Count == 0 ? null : others[rng.Next(others.Count)];
        }

        UndoRedoManager UndoFor(NotePage p)
        {
            if (!perPageUndo.TryGetValue(p.Id, out var u)) perPageUndo[p.Id] = u = new UndoRedoManager();
            return u;
        }

        for (int step = 0; step < TotalSteps; step++)
        {
            // Keep at least 2 pages in the library so cross-page mutators always have targets
            if (lib.Notebooks.Count == 0)
            {
                var nb = new Notebook { Id = DetGuid(++idCounter), Name = $"NB-{idCounter}" };
                var sec = new Section { Id = DetGuid(++idCounter), Name = $"Sec-{idCounter}" };
                sec.Pages.Add(MakeSamplePage(++idCounter));
                nb.Sections.Add(sec);
                lib.Notebooks.Add(nb);
            }
            if (AllPages(lib).Count < 3)
            {
                var nb = lib.Notebooks[0];
                if (nb.Sections.Count == 0) nb.Sections.Add(new Section { Id = DetGuid(++idCounter), Name = $"Sec-{idCounter}" });
                nb.Sections[0].Pages.Add(MakeSamplePage(++idCounter));
            }
            if (!AllPages(lib).Contains(active))
            {
                active = AllPages(lib)[0];
                LibraryStore.SetActivePage(active);
            }

            int pick = rng.Next(28);
            NoteStep($"s{step}:op{pick}");
            bool didDiskSaveAlready = false;
            bool skipSaveThisStep = false; // for clean page switch (F6)

            switch (pick)
            {
                case 0: // Active page: add stroke (incl. Rv=1/Seed/ArcStart/Opacity/Locked/LayerKey)
                {
                    CountOp("active_add_stroke");
                    var pt = Enum.GetValues<PenType>()[rng.Next(Enum.GetValues<PenType>().Length)];
                    var st = new PenStroke
                    {
                        Id = DetGuid(++idCounter), Pen = pt, Color = $"#{rng.Next(0xFFFFFF):X6}",
                        Size = 1f + rng.Next(12), Opacity = rng.Next(3) == 0 ? 0.5f : null,
                        Locked = rng.Next(5) == 0, LayerKey = rng.Next(3),
                        Rv = PenRenderVersion.LatestRv(pt), Seed = rng.Next(1, 99999), ArcStart = rng.Next(0, 50) * 0.5f,
                        Points = new List<StrokePoint> { new(rng.Next(-500, 500), rng.Next(-500, 500), 0.4f), new(rng.Next(-500, 500), rng.Next(-500, 500), 0.9f) }
                    };
                    active.Strokes.Add(st);
                    break;
                }
                case 1: // Active page: edit/delete stroke in place
                {
                    CountOp("active_edit_del_stroke");
                    if (active.Strokes.Count > 0)
                    {
                        int idx = rng.Next(active.Strokes.Count);
                        if (rng.Next(2) == 0)
                        {
                            active.Strokes[idx].Color = $"#{rng.Next(0xFFFFFF):X6}";
                            if (active.Strokes[idx].Points.Count > 0)
                                active.Strokes[idx].Points[0].X += 3.25f;
                        }
                        else active.Strokes.RemoveAt(idx);
                    }
                    break;
                }
                case 2: // Active page: text / RTF / Unicode / HTML escapes / delete
                {
                    CountOp("active_text_edit");
                    string[] samples =
                    {
                        @"{\rtf1 Hello world <a&b> ""q""}",
                        @"{\rtf1 T\u00FCrk\u00E7e \u00E7\u011F\u0131\u0130\u00F6\u015F\u00FC / perch\u00E9}",
                        @"{\rtf1 Emoji \U0001F680 math \u221E}"
                    };
                    if (active.Texts.Count == 0 || rng.Next(2) == 0)
                        active.Texts.Add(new TextElement { Id = DetGuid(++idCounter), X = rng.Next(400), Y = rng.Next(400), Rtf = samples[rng.Next(samples.Length)], TextColor = rng.Next(2) == 0 ? "#D97757" : null });
                    else if (rng.Next(2) == 0)
                        active.Texts[rng.Next(active.Texts.Count)].Rtf = samples[rng.Next(samples.Length)];
                    else
                        active.Texts.RemoveAt(rng.Next(active.Texts.Count));
                    break;
                }
                case 3: // Active page: shape / table / equation / comment / layers / perspective / HasPaint / ExtensionData
                {
                    CountOp("active_rich_edit");
                    int sub = rng.Next(5);
                    if (sub == 0)
                        active.Shapes.Add(new ShapeElement { Id = DetGuid(++idCounter), Kind = ShapeKind.Rect, X = rng.Next(300), Y = rng.Next(300), W = 120, H = 80, Rotation = rng.Next(-180, 180) });
                    else if (sub == 1)
                        active.Comments.Add(new PageComment { Id = DetGuid(++idCounter), Author = "Ustad", Text = $"Note {step}", Resolved = rng.Next(2) == 0 });
                    else if (sub == 2)
                    {
                        active.Layers ??= new List<Layer> { new() { Key = 0, Name = "" } };
                        if (active.Layers.Count < 4) active.Layers.Add(new Layer { Key = active.Layers.Count, Name = $"L{active.Layers.Count}", Opacity = 0.8f });
                        active.ActiveLayer = active.Layers[rng.Next(active.Layers.Count)].Key;
                    }
                    else if (sub == 3)
                    {
                        active.HasPaint = !active.HasPaint;
                        active.Grid = (GridType)rng.Next(6);
                        active.Perspective = rng.Next(2) == 0 ? null : new PerspectiveDef { HorizonY = 300, Vps = new List<CanvasPoint> { new(100, 300), new(900, 300) } };
                    }
                    else
                    {
                        active.ExtensionData ??= new Dictionary<string, JsonElement>();
                        active.ExtensionData["randStep"] = JsonDocument.Parse($"{step}").RootElement.Clone();
                    }
                    break;
                }
                case 4: // Dirty page switch (edit active, save while active, then switch to another page)
                {
                    CountOp("dirty_page_switch");
                    active.Background = rng.Next(2) == 0 ? "#FAF9F5" : "#18181B";
                    // Save happens at bottom of loop, then switch right after? Do save here and switch!
                    if (!VerifyStepSave(lib, oracle, step, "dirty_switch_pre", ref byteMismatches, ref syncMismatches, ref incrementalSaves, ref fullFallbacks, ref firstFail)) break;
                    var next = PickNonActive();
                    if (next != null) { active = next; LibraryStore.SetActivePage(active); }
                    didDiskSaveAlready = true;
                    break;
                }
                case 5: // Clean page switch (F6: mutate ViewX/Y/Zoom/RefFrame on active WITHOUT saving, then switch!)
                {
                    CountOp("clean_page_switch_f6");
                    active.ViewX = rng.Next(-2000, 2000) * 0.25;
                    active.ViewY = rng.Next(-2000, 2000) * 0.25;
                    active.ViewZoom = 0.5 + rng.NextDouble() * 3.0;
                    active.RefFrame = new ViewFrame(0, 0, 1440, 900);
                    var next = PickNonActive();
                    if (next != null) { active = next; LibraryStore.SetActivePage(active); }
                    skipSaveThisStep = true; // F6: no save on clean switch; next step's save MUST pick up outgoing page!
                    break;
                }
                case 6: // Non-active page rename + InvalidatePage
                {
                    CountOp("nonactive_rename");
                    var p = PickNonActive();
                    if (p != null) { p.Name = $"Pg-{step}-\u0130stanbul"; LibraryStore.InvalidatePage(p); }
                    break;
                }
                case 7: // Page add to a non-active section
                {
                    CountOp("page_add");
                    var nb = lib.Notebooks[rng.Next(lib.Notebooks.Count)];
                    if (nb.Sections.Count == 0) nb.Sections.Add(new Section { Id = DetGuid(++idCounter), Name = $"S{idCounter}" });
                    var sec = nb.Sections[rng.Next(nb.Sections.Count)];
                    if (AllPages(lib).Count < 24)
                    {
                        var np = MakeSamplePage(++idCounter);
                        sec.Pages.Add(np);
                        LibraryStore.InvalidatePage(np);
                    }
                    break;
                }
                case 8: // Page delete (LibraryStore.DeletePage) -> writes disk + trash
                {
                    CountOp("page_delete");
                    var p = PickNonActive();
                    if (p != null && AllPages(lib).Count > 4)
                    {
                        var (nb, sec) = FindOwner(lib, p);
                        if (nb != null && sec != null && LibraryStore.DeletePage(lib, nb, sec, p))
                        {
                            LibraryStore.Flush();
                            if (LibraryStore.Trash.Items.Count > 0) trashEntries.Add(LibraryStore.Trash.Items[0].Id);
                            byte[] disk = File.ReadAllBytes(LibraryStore.FilePath);
                            byte[] full = ColdFullBytes(lib);
                            if (!full.AsSpan().SequenceEqual(disk)) { diskMismatches++; firstFail ??= $"step {step} page_delete: {FirstDiff(full, disk)}"; }
                            oracle = SnapshotSyncEntities(lib);
                            didDiskSaveAlready = true;
                        }
                    }
                    break;
                }
                case 9: // Restore from Trash (LibraryStore.Restore)
                {
                    CountOp("trash_restore");
                    if (trashEntries.Count > 0)
                    {
                        var tid = trashEntries[^1];
                        trashEntries.RemoveAt(trashEntries.Count - 1);
                        if (LibraryStore.Restore(lib, tid))
                        {
                            LibraryStore.Flush();
                            byte[] disk = File.ReadAllBytes(LibraryStore.FilePath);
                            byte[] full = ColdFullBytes(lib);
                            if (!full.AsSpan().SequenceEqual(disk)) { diskMismatches++; firstFail ??= $"step {step} trash_restore: {FirstDiff(full, disk)}"; }
                            oracle = SnapshotSyncEntities(lib);
                            didDiskSaveAlready = true;
                        }
                    }
                    break;
                }
                case 10: // Page move to another section (Section wrappers are never cached -> byte-identical without touching page bytes!)
                {
                    CountOp("page_move");
                    var p = PickNonActive();
                    var allSecs = lib.Notebooks.SelectMany(n => n.Sections).ToList();
                    if (p != null && allSecs.Count >= 2)
                    {
                        var (_, curSec) = FindOwner(lib, p);
                        var dests = allSecs.Where(s => !ReferenceEquals(s, curSec)).ToList();
                        if (curSec != null && dests.Count > 0)
                        {
                            curSec.Pages.Remove(p);
                            dests[rng.Next(dests.Count)].Pages.Add(p);
                        }
                    }
                    break;
                }
                case 11: // Page reorder within section + InvalidatePages
                {
                    CountOp("page_reorder");
                    var allSecs = lib.Notebooks.SelectMany(n => n.Sections).Where(s => s.Pages.Count >= 2).ToList();
                    if (allSecs.Count > 0)
                    {
                        var sec = allSecs[rng.Next(allSecs.Count)];
                        sec.Pages.Reverse();
                        LibraryStore.InvalidatePages(sec.Pages);
                    }
                    break;
                }
                case 12: // Notebook / Section ops (add, rename, color, folder, defaults)
                {
                    CountOp("notebook_sec_ops");
                    var nb = lib.Notebooks[rng.Next(lib.Notebooks.Count)];
                    nb.Name = $"NB-{step}";
                    nb.Color = $"#{rng.Next(0xFFFFFF):X6}";
                    nb.Folder = rng.Next(2) == 0 ? null : $"Folder-{rng.Next(4)}";
                    nb.DefaultBackground = rng.Next(2) == 0 ? "#FAF9F5" : "#222222";
                    if (nb.Sections.Count > 0) nb.Sections[0].Name = $"Sec-{step}";
                    if (lib.Notebooks.Count < 5 && rng.Next(4) == 0)
                    {
                        var nnb = new Notebook { Id = DetGuid(++idCounter), Name = $"NewNB-{step}" };
                        var nsec = new Section { Id = DetGuid(++idCounter), Name = "S1" };
                        nsec.Pages.Add(MakeSamplePage(++idCounter));
                        nnb.Sections.Add(nsec);
                        lib.Notebooks.Add(nnb);
                    }
                    break;
                }
                case 13: // LibraryStore.Merge (import)
                {
                    CountOp("import_merge");
                    if (AllPages(lib).Count < 22)
                    {
                        mergeSeed += 20;
                        var src = MakeMultiPageLibrary(notebooks: 1, sectionsPerNb: 1, pagesPerSec: 1, seedOffset: mergeSeed);
                        LibraryStore.Merge(lib, src);
                    }
                    break;
                }
                case 14: // Paste to another page (clone stroke/text onto non-active page + InvalidatePage)
                {
                    CountOp("paste_other_page");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        p.Strokes.Add(new PenStroke { Id = DetGuid(++idCounter), Color = "#123456", Points = new List<StrokePoint> { new(1, 1, 0.5f), new(8, 9, 0.7f) } });
                        LibraryStore.InvalidatePage(p);
                    }
                    break;
                }
                case 15: // Recording commit (TakeCommit.Apply) on a non-active page
                {
                    CountOp("take_commit_nonactive");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        string tp = Path.Combine(audioDir, $"{p.Id:N}-{step}.m4a");
                        File.WriteAllBytes(tp, new byte[] { 1, 2, 3, 4 });
                        TakeCommit.Apply(p, tp, DateTime.UtcNow.Ticks, _ => true, _ => { }, atSessionEnd: false);
                    }
                    break;
                }
                case 16: // AudioTakeAdoption.Adopt on library
                {
                    CountOp("audio_adopt");
                    var p = PickNonActive();
                    if (p != null && string.IsNullOrEmpty(p.AudioFile))
                    {
                        string tp = Path.Combine(audioDir, $"{p.Id:D}-take2.m4a");
                        File.WriteAllBytes(tp, new byte[] { 5, 6, 7, 8 });
                        AudioTakeAdoption.Adopt(lib, audioDir);
                    }
                    break;
                }
                case 17: // Non-active page OCR indexing + InvalidatePage
                {
                    CountOp("nonactive_ocr");
                    var p = PickNonActive();
                    if (p != null) { p.OcrText = $"Recognised text at step {step}"; LibraryStore.InvalidatePage(p); }
                    break;
                }
                case 18: // Library-level settings mutation (Theme, Accent, Recents, KeptOffTakes, Pens, ExtensionData)
                {
                    CountOp("library_settings");
                    lib.Theme = rng.Next(2) == 0 ? "Dark" : "Light";
                    lib.AccentColor = $"#{rng.Next(0xFFFFFF):X6}";
                    lib.LastPageId = active.Id;
                    lib.ExtensionData ??= new Dictionary<string, JsonElement>();
                    lib.ExtensionData["libStep"] = JsonDocument.Parse($"{step}").RootElement.Clone();
                    break;
                }
                case 19: // SyncLog.MergeForeign (peer edits/adds stroke on non-active page -> full-save fallback!)
                {
                    CountOp("sync_merge_foreign");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        var pst = new PenStroke { Id = DetGuid(++idCounter), Color = "#AA33FF", Points = new List<StrokePoint> { new(2, 3, 0.5f), new(10, 20, 0.9f) } };
                        string opLine = JsonSerializer.Serialize(new
                        {
                            K = "st", Id = pst.Id, Parent = p.Id,
                            J = JsonSerializer.Serialize(pst, storeOpts),
                            N = (long)(++peerLamport), A = "peerRand01", Ts = DateTime.UtcNow.Ticks
                        }, storeOpts);
                        string pLog = Path.Combine(scratch, "oplog.peerRand01.jsonl");
                        File.AppendAllText(pLog, opLine + "\r\n", new UTF8Encoding(false));
                        SyncLog.MergeForeign(lib);
                        oracle = SnapshotSyncEntities(lib);
                    }
                    break;
                }
                case 20: // RepairCheap (non-finite PageWidth on non-active page -> repaired in Save!)
                {
                    CountOp("repair_cheap");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        p.PageSize = PageSizePreset.Custom;
                        p.PageWidth = double.PositiveInfinity;
                        // Run through real LibraryStore.Save so RepairCheap runs!
                        if (!SaveAndVerifyDisk(lib, out string dRep))
                        {
                            diskMismatches++;
                            firstFail ??= $"step {step} repair_cheap: {dRep}";
                        }
                        oracle = SnapshotSyncEntities(lib);
                        didDiskSaveAlready = true;
                    }
                    break;
                }
                case 21: // RecoverFromSerializeFailure (NaN in stroke on active or invalidated non-active page -> full-save fallback!)
                {
                    CountOp("repair_recover_nan");
                    bool onActive = rng.Next(2) == 0;
                    var p = onActive ? active : (PickNonActive() ?? active);
                    if (p.Strokes.Count > 0 && p.Strokes[0].Points.Count > 0)
                    {
                        p.Strokes[0].Points[0].X = float.NaN;
                        if (!ReferenceEquals(p, active)) LibraryStore.InvalidatePage(p);
                        if (!SaveAndVerifyDisk(lib, out string dRec))
                        {
                            diskMismatches++;
                            firstFail ??= $"step {step} repair_recover_nan: {dRec}";
                        }
                        if (LibraryStore.LastSaveUsedIncremental)
                        {
                            byteMismatches++;
                            firstFail ??= $"step {step} repair_recover_nan did not fall back to full save";
                        }
                        fullFallbacks++;
                        oracle = SnapshotSyncEntities(lib);
                        didDiskSaveAlready = true;
                    }
                    break;
                }
                case 22: // LeftoverBoxes.SweepOnce on non-active page
                {
                    CountOp("leftover_sweep");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        lib.EmptyBoxSweepDone = false;
                        p.Texts.Add(new TextElement { Id = DetGuid(++idCounter), Rtf = @"{\rtf1\par}" });
                        LibraryStore.InvalidatePage(p);
                        // First warm cache with the empty box
                        VerifyStepSave(lib, oracle, step, "sweep_pre", ref byteMismatches, ref syncMismatches, ref incrementalSaves, ref fullFallbacks, ref firstFail);
                        LeftoverBoxes.SweepOnce(lib, DateTime.UtcNow, _ => { });
                    }
                    break;
                }
                case 23: // Undo / Redo reaching a non-active page!
                {
                    CountOp("undo_redo_nonactive");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        var u = UndoFor(p);
                        if (u.CanUndo && rng.Next(2) == 0) u.Undo(p);
                        else if (u.CanRedo && rng.Next(2) == 0) u.Redo(p);
                        else
                        {
                            var st = new PenStroke { Id = DetGuid(++idCounter), Color = "#FF8800", Points = new List<StrokePoint> { new(4, 5, 0.6f) } };
                            u.Push(new AddStrokeAction(st), p);
                        }
                    }
                    break;
                }
                case 24: // Review 147b: a comment flyout still open over a page that was left
                {
                    CountOp("late_comment");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        if (p.Comments.Count == 0 || rng.Next(4) == 0)
                            PageWrites.AddComment(p, new PageComment { Id = DetGuid(++idCounter), Text = "" });
                        var c = p.Comments[rng.Next(p.Comments.Count)];
                        int what = rng.Next(6);
                        if (what == 0) PageWrites.RemoveComment(p, c);
                        else if (what == 1) PageWrites.SetCommentResolved(p, c, !c.Resolved);
                        else PageWrites.SetCommentText(p, c, $"late \"words\" <{step}> \u0131\u015F\u0131k");
                    }
                    break;
                }
                case 25: // Review 147b: the axis-label dialog confirmed over another page
                {
                    CountOp("late_axis_labels");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        var ax = p.Shapes.FirstOrDefault(s => s.Kind == ShapeKind.AxesXY);
                        if (ax == null)
                        {
                            ax = new ShapeElement { Id = DetGuid(++idCounter), Kind = ShapeKind.AxesXY, W = 80, H = 80 };
                            p.Shapes.Add(ax);
                        }
                        PageWrites.SetAxisLabels(p, ax, $"x{step}", rng.Next(2) == 0 ? null : "\u03B8 (rad)", null);
                    }
                    break;
                }
                case 26: // Review 147b: the page name or date dialog confirmed over another page
                {
                    CountOp("late_name_date");
                    var p = PickNonActive();
                    if (p != null)
                    {
                        if (rng.Next(2) == 0) PageWrites.SetName(p, $"Late {step}");
                        else PageWrites.SetCreated(p, 638_000_000_000_000_000 + step);
                    }
                    break;
                }
                case 27: // Review 147b: a text flush into a page that is not the registered one (as InkSurface.FlushTexts)
                {
                    CountOp("late_text_flush");
                    var p = PickNonActive();
                    if (p != null && p.Texts.Count > 0)
                    {
                        p.Texts[rng.Next(p.Texts.Count)].Rtf = $"{{\\rtf1 late {step}}}";
                        p.InvalidateSaveCache();
                    }
                    break;
                }
            }

            if (!skipSaveThisStep && !didDiskSaveAlready)
            {
                VerifyStepSave(lib, oracle, step, $"op{pick}", ref byteMismatches, ref syncMismatches, ref incrementalSaves, ref fullFallbacks, ref firstFail);
                if (byteMismatches > 0 || diskMismatches > 0 || syncMismatches > 0) break;
                // Every 100 steps, also verify full end-to-end LibraryStore.Save -> Flush -> disk bytes!
                if (step % 100 == 0)
                {
                    if (!SaveAndVerifyDisk(lib, out string dDisk))
                    {
                        diskMismatches++;
                        firstFail ??= $"step {step} periodic disk: {dDisk}";
                    }
                    DiffOracle(lib, oracle);
                }
            }
        }

        // Final on-disk check + pool leak check
        bool finalDiskOk = SaveAndVerifyDisk(lib, out string dFinal);
        if (!finalDiskOk) { diskMismatches++; firstFail ??= $"final disk: {dFinal}"; }
        Check($"randomised byte-identity model run ({TotalSteps:N0} sequences across all {opCounts.Count} mutator kinds)",
              byteMismatches == 0 && diskMismatches == 0 && syncMismatches == 0 && incrementalSaves > 1500 && LibraryStore.SaveBytes.Outstanding == 0,
              firstFail != null ? $"{firstFail} | recent=[{string.Join(",", recentSteps)}]" : $"incSaves={incrementalSaves}, fullFallbacks={fullFallbacks}, byteErr={byteMismatches}, diskErr={diskMismatches}, syncErr={syncMismatches}, Outstanding={LibraryStore.SaveBytes.Outstanding}");
    }

    // -----------------------------------------------------------------------
    // 4. Every invalidation site & fallback pinned via SourcePins
    //    (reading the exact compiled sources via AssemblyMetadata!).
    // -----------------------------------------------------------------------
    {
        string ReadCode(string key) => CompiledSource(key);

        string storeCode = ReadCode("StorePath");
        string syncCode = ReadCode("SyncPath");
        string safetyCode = ReadCode("SafetyPath");
        string sweepCode = ReadCode("SweepPath");
        string undoCode = ReadCode("UndoPath");
        string modelsCode = ReadCode("ModelsPath");
        string mainWinCode = ReadCode("MainWinPath");

        void Pin(string label, (bool Ok, string Why) r) => Check($"pin: {label}", r.Ok, r.Why);

        // MainWindow.xaml.cs invalidation sites
        Pin("MainWindow.SwitchToPageInternal registers active page via LibraryStore.SetActivePage(page)",
            SourcePins.PinIn(mainWinCode, "private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)",
                "_curPage = page;", "LibraryStore.SetActivePage(page);", "Surface.LoadPage(page);"));
        // Review 147b (71.4): the late writers take their page when they open, not when they write.
        string inkCode = ReadCode("InkPath");
        string barsCode = ReadCode("BarsPath");
        Pin("InkSurface.FlushTexts marks the page it wrote typed text into",
            SourcePins.PinIn(inkCode, "public void FlushTexts(bool releasing)",
                "var page = _page;", "model.Rtf = toStore;", "page.InvalidateSaveCache();"));
        Pin("InkSurface hands a comment's own page to the flyout",
            SourcePins.PinIn(inkCode, "private void OnPointerPressed(object sender, PointerRoutedEventArgs e)",
                "PageWrites.AddComment(_page, hit);", "CommentActivated?.Invoke(_page, hit, new Point(screen.X, screen.Y));"));
        Pin("InkSurface.SetCommentText writes to the owner",
            SourcePins.PinIn(inkCode, "public void SetCommentText(NotePage owner, PageComment c, string text)", "PageWrites.SetCommentText(owner, c, text);", "ContentChanged?.Invoke();"));
        Pin("InkSurface.ResolveComment writes to the owner",
            SourcePins.PinIn(inkCode, "public void ResolveComment(NotePage owner, PageComment c, bool resolved)", "PageWrites.SetCommentResolved(owner, c, resolved);", "ContentChanged?.Invoke();"));
        Pin("InkSurface.DeleteComment removes from the owner",
            SourcePins.PinIn(inkCode, "public void DeleteComment(NotePage owner, PageComment c)", "PageWrites.RemoveComment(owner, c);", "ContentChanged?.Invoke();"));
        Pin("MainWindow.ShowCommentFlyout edits the page the pin is on, on every path",
            SourcePins.PinIn(mainWinCode, "private void ShowCommentFlyout(NotePage owner, PageComment c, Point screenPos)",
                "Surface.SetCommentText(owner, c, box.Text); ScheduleSave();",
                "Surface.ResolveComment(owner, c, !c.Resolved); ScheduleSave();",
                "Surface.DeleteComment(owner, c); ScheduleSave();",
                "if (string.IsNullOrWhiteSpace(c.Text)) { Surface.DeleteComment(owner, c); ScheduleSave(); }"));
        Pin("ChromeBars.BuildCommentsPanel edits the page it lists",
            SourcePins.PinIn(barsCode, "private FrameworkElement BuildCommentsPanel()",
                "var page = ops.Page();", "s.ResolveComment(page, comment, !comment.Resolved);", "s.DeleteComment(page, comment);"));
        Pin("MainWindow.EditAxisLabelsAsync writes to the page the axes are on",
            SourcePins.PinIn(mainWinCode, "private async Task EditAxisLabelsAsync(NotePage owner, ShapeElement ax)",
                "await dlg.ShowAsync()", "PageWrites.SetAxisLabels(owner, ax,", "ScheduleSave();"));
        Pin("MainWindow takes the axes' page when the menu opens",
            SourcePins.PinIn(mainWinCode, "private void ShowCanvasContextMenu(Point pos)",
                "var axShape = Surface.AxesShapeAt(world);", "Surface.Page is { } axPage", "await EditAxisLabelsAsync(axPage, axShape);"));
        Pin("MainWindow.RenamePageFromTitleAsync names the page the dialog opened on",
            SourcePins.PinIn(mainWinCode, "private async Task RenamePageFromTitleAsync()",
                "var page = _curPage;", "await PromptAsync(\"Rename page\", page.Name)", "PageWrites.SetName(page, name);", "ScheduleSave();"));
        Pin("MainWindow.EditPageDateAsync dates the page the dialog opened on",
            SourcePins.PinIn(mainWinCode, "private async Task EditPageDateAsync()",
                "var page = _curPage;", "await dlg.ShowAsync()", "PageWrites.SetCreated(page,", "ScheduleSave();"));
        Pin("MainWindow.Rename_Click invalidates renamed non-active page",
            SourcePins.PinIn(mainWinCode, "private async void Rename_Click(object sender, RoutedEventArgs e)",
                "case NotePage pg: pg.Name = name; LibraryStore.InvalidatePage(pg); break;"));
        Pin("MainWindow.MakePageChip gallery rename invalidates renamed page",
            SourcePins.PinIn(mainWinCode, "private FrameworkElement MakePageChip(Notebook nb, Section sec, NotePage pg, Brush dim, Brush ink, string? where = null)",
                "pg.Name = n2;", "LibraryStore.InvalidatePage(pg);"));
        Pin("MainWindow.MoveTo_Click moves page between uncached Section wrappers",
            SourcePins.PinIn(mainWinCode, "private async void MoveTo_Click(object sender, RoutedEventArgs e)",
                "curSec?.Pages.Remove(pg);", "dests[pick].Sec.Pages.Add(pg);", "ScheduleSave();"));
        Pin("MainWindow.MoveSelected invalidates reordered page",
            SourcePins.PinIn(mainWinCode, "private void MoveSelected(int delta)",
                "if (sec != null) moved = MoveInList(sec.Pages, pg, delta);", "if (moved) LibraryStore.InvalidatePage(pg);"));
        Pin("MainWindow.Order_Click invalidates reordered section pages",
            SourcePins.PinIn(mainWinCode, "private void Order_Click(object sender, RoutedEventArgs e)",
                "ReorderBy(sec.Pages, asc, p => p.CreatedTicks);", "LibraryStore.InvalidatePages(sec.Pages);"));
        Pin("MainWindow.ImportPdf_Click invalidates imported PDF pages",
            SourcePins.PinIn(mainWinCode, "private async void ImportPdf_Click(object sender, RoutedEventArgs e)",
                "_curNb.Sections.Add(sec);", "LibraryStore.InvalidatePages(sec.Pages);"));
        Pin("MainWindow.IndexHandwritingAsync invalidates OCR-updated page on all 3 paths",
            SourcePins.PinIn(mainWinCode, "private static async Task IndexHandwritingAsync(NotePage page)",
                "page.OcrText = \" \"; LibraryStore.InvalidatePage(page);",
                "page.OcrText = sb.Length > 0 ? sb.ToString() : \" \";", "LibraryStore.InvalidatePage(page);",
                "page.OcrText = \" \";", "LibraryStore.InvalidatePage(page);"));
        Pin("MainWindow.RunEmptyBoxSweep delegates to LeftoverBoxes.SweepOnce (which invalidates every swept page)",
            SourcePins.PinIn(mainWinCode, "private bool RunEmptyBoxSweep()",
                "LeftoverBoxes.SweepOnce(_library,", "return r.Ran;"));

        // LibraryStore.cs central cache, invalidation & fallback pins
        Pin("LibraryStore.SetActivePage invalidates outgoing active page and sets new active page",
            SourcePins.PinIn(storeCode, "public static void SetActivePage(NotePage? page)",
                "if (prev != null && !ReferenceEquals(prev, page))", "prev.InvalidateSaveCache();", "_activePage = page;"));
        Pin("LibraryStore.GetOrSerializePageUtf8 enforces active-page, dirty, and epoch checks",
            SourcePins.PinIn(storeCode, "private static ReadOnlySpan<byte> GetOrSerializePageUtf8(NotePage pg, IncrementalSaveContext ctx)",
                "bool isActive = ReferenceEquals(pg, ctx.ActivePage);",
                "if (!isActive && !pg._saveCacheDirty && pg._saveCacheEpoch == ctx.Epoch &&"));
        Pin("LibraryStore.SerializeForSave falls back to full save when uncertain or forced",
            SourcePins.PinIn(storeCode, "internal static SaveBytes SerializeForSave(Library lib, bool forceFull)",
                "bool canIncremental = !forceFull && !_forceFullNextSave && active != null &&",
                "Opts.Converters.Count == 0 && !writerOpts.Indented && writerOpts.Encoder == null;",
                "return SerializeFull(lib, writerOpts);"));
        Pin("LibraryStore.AdoptInPlace resets active page and invalidates all page caches",
            SourcePins.PinIn(storeCode, "public static void AdoptInPlace(Library target, Library src)",
                "_activePage = null;", "InvalidateAllPageCaches();"));
        Pin("LibraryStore.Merge invalidates all imported pages",
            SourcePins.PinIn(storeCode, "public static int Merge(Library target, Library source)",
                "InvalidatePages(clone.Sections.SelectMany(s => s.Pages));"));
        Pin("LibraryStore.RepairCheap invalidates repaired page",
            SourcePins.PinIn(storeCode, "private static List<string> RepairCheap(Library lib)",
                "var what = PageSizes.Repair(pg);", "InvalidatePage(pg);"));
        Pin("LibraryStore.RecoverFromSerializeFailure forces full-save fallback",
            SourcePins.PinIn(storeCode, "private static bool RecoverFromSerializeFailure(Library lib, Exception ex, List<string> repairs, out SaveBytes json)",
                "RepairEverything(lib)", "InvalidateAllPageCaches(forceFullNextSave: true);", "PersistSettings(lib);", "json = SerializeForSave(lib);"));
        Pin("LibraryStore.DeleteNotebook invalidates deleted notebook pages",
            SourcePins.PinIn(storeCode, "public static bool DeleteNotebook(Library lib, Notebook nb)",
                "InvalidatePages(nb.Sections.SelectMany(s => s.Pages));"));
        Pin("LibraryStore.DeleteSection invalidates deleted section pages",
            SourcePins.PinIn(storeCode, "public static bool DeleteSection(Library lib, Notebook parent, Section sec)",
                "InvalidatePages(sec.Pages);"));
        Pin("LibraryStore.DeletePage invalidates deleted page",
            SourcePins.PinIn(storeCode, "public static bool DeletePage(Library lib, Notebook nb, Section sec, NotePage page)",
                "InvalidatePage(page);"));
        Pin("LibraryStore.RestoreNotebook / RestoreSection / RestorePage invalidate restored pages",
            SourcePins.PinIn(storeCode, "private static bool RestoreNotebook(Library lib, TrashEntry e)", "InvalidatePages(nb.Sections.SelectMany(s => s.Pages));"));
        Pin("LibraryStore.RestoreSection invalidates restored section pages",
            SourcePins.PinIn(storeCode, "private static bool RestoreSection(Library lib, TrashEntry e)", "InvalidatePages(sec.Pages);"));
        Pin("LibraryStore.RestorePage invalidates restored page",
            SourcePins.PinIn(storeCode, "private static bool RestorePage(Library lib, TrashEntry e)", "InvalidatePage(page);"));

        // SyncLog.cs, DataSafety.cs, LeftoverBoxes.cs, UndoRedo.cs, NoteModels.cs pins
        Pin("SyncLog.MergeForeign forces full-save fallback via LibraryStore.InvalidateAllPageCaches(forceFullNextSave: true)",
            SourcePins.PinIn(syncCode, "public static HashSet<Guid> MergeForeign(Library lib)",
                "LibraryStore.InvalidateAllPageCaches(forceFullNextSave: true);", "PopulateIndexFromLibrary(lib);"));
        Pin("SyncLog.TryDiffIncremental uses TryConsumeIncrementalInfo and skips clean pages",
            SourcePins.PinIn(syncCode, "private static bool TryDiffIncremental(",
                "LibraryStore.TryConsumeIncrementalInfo(lib, libraryUtf8, out var rebuiltPages)",
                "if (!rebuiltPages.Contains(pg) && hasExisting) continue;"));
        Pin("DataSafety.TakeCommit.Apply invalidates page after linking recording",
            SourcePins.PinIn(safetyCode, "public static TakeCommitResult Apply(",
                "page.AudioFile = path;", "page.AudioStartTicks = startTicks;", "page.InvalidateSaveCache();"));
        Pin("DataSafety.AudioTakeAdoption.Adopt invalidates adopted and repointed pages",
            SourcePins.PinIn(safetyCode, "public static Result Adopt(Library lib, string audioDir)",
                "page.AudioFile = take.Path;", "page.AudioStartTicks = 0;", "page.InvalidateSaveCache();",
                "page.AudioFile = sameName;", "page.InvalidateSaveCache();"));
        Pin("LeftoverBoxes.SweepOnce invalidates every swept page",
            SourcePins.PinIn(sweepCode, "public static SweepResult SweepOnce(",
                "page.Texts.RemoveAll(new HashSet<TextElement>(boxes).Contains);", "page.InvalidateSaveCache();"));
        Pin("UndoRedoManager Push/Undo/Redo/PutBack invalidate target page",
            SourcePins.PinIn(undoCode, "public class UndoRedoManager",
                "public void Push(", "page.InvalidateSaveCache();",
                "public void Undo(", "page.InvalidateSaveCache();",
                "public void Redo(", "page.InvalidateSaveCache();",
                "public void PutBack(", "page.InvalidateSaveCache();"));
        Pin("NoteModels.PageSizes.TryApply invalidates target page",
            SourcePins.PinIn(modelsCode, "public static bool TryApply(",
                "page.PageSize = preset;", "page.PageUnit = unit;", "page.InvalidateSaveCache();"));
    }

    // -----------------------------------------------------------------------
    // 5. Real %LOCALAPPDATA%\Quill untouched check.
    // -----------------------------------------------------------------------
    {
        byte[]? cursorsAfter = File.Exists(realCursorsPath) ? File.ReadAllBytes(realCursorsPath) : null;
        byte[]? deviceIdAfter = File.Exists(realDeviceIdPath) ? File.ReadAllBytes(realDeviceIdPath) : null;
        bool cursorsSame = (cursorsBefore == null && cursorsAfter == null) ||
                           (cursorsBefore != null && cursorsAfter != null && cursorsBefore.AsSpan().SequenceEqual(cursorsAfter));
        bool deviceSame = (deviceIdBefore == null && deviceIdAfter == null) ||
                          (deviceIdBefore != null && deviceIdAfter != null && deviceIdBefore.AsSpan().SequenceEqual(deviceIdAfter));
        Check("isolation: real %LOCALAPPDATA%\\Quill synccursors.json and deviceid.txt untouched",
              cursorsSame && deviceSame,
              $"cursors={(cursorsSame ? "untouched" : "CHANGED")}, deviceid={(deviceSame ? "untouched" : "CHANGED")}");
    }
}
finally
{
    try { LibraryStore.SetActivePage(null); } catch { }
    try { LibraryStore.Flush(); } catch { }
    try { Directory.Delete(scratch, true); } catch { }
}

Report();
return failures == 0 ? 0 : 1;

bool VerifyStepSave(
    Library lib,
    Dictionary<(string K, Guid Id), string> oracle,
    int step,
    string tag,
    ref int byteMismatches,
    ref int syncMismatches,
    ref int incrementalSaves,
    ref int fullFallbacks,
    ref string? firstFail)
{
    long logPosBefore = File.Exists(ownLog) ? new FileInfo(ownLog).Length : 0;
    byte[] expected = ColdFullBytes(lib);
    byte[] actual;
    using (var sb = LibraryStore.SerializeForSave(lib))
    {
        actual = sb.ToArray();
        SyncLog.OnSaved(lib, sb.AsReadOnlySequence());
    }
    if (LibraryStore.LastSaveUsedIncremental) incrementalSaves++;
    else fullFallbacks++;

    if (!expected.AsSpan().SequenceEqual(actual))
    {
        byteMismatches++;
        firstFail ??= $"step {step} ({tag}) byte diff: {FirstDiff(expected, actual)}";
        return false;
    }

    var expectedOps = DiffOracle(lib, oracle);
    string[] actualLines = Array.Empty<string>();
    if (File.Exists(ownLog))
    {
        long lenNow = new FileInfo(ownLog).Length;
        if (lenNow < logPosBefore)
        {
            // The log passed its 2 MB threshold and was compacted inside this save: there is no
            // "after the old end". Compaction keeps the newest op of each entity in order, so this
            // save's ops are the last lines (line 0 is the header).
            var all = File.ReadAllLines(ownLog);
            actualLines = all.Skip(Math.Max(1, all.Length - expectedOps.Count)).ToArray();
        }
        else if (lenNow > logPosBefore)
        {
            using var fs = new FileStream(ownLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(logPosBefore, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var text = sr.ReadToEnd();
            actualLines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }
    }
    var actualOps = ParseOps(actualLines);
    if (!OpsEqual(expectedOps, actualOps))
    {
        syncMismatches++;
        string expDesc = string.Join(", ", expectedOps.Select(o => $"{o.K}:{o.Id}:{(o.J == null ? "DEL" : "UPS")}"));
        string actDesc = string.Join(", ", actualOps.Select(o => $"{o.K}:{o.Id}:{(o.J == null ? "DEL" : "UPS")}"));
        if (firstFail == null)
        {
            firstFail = $"step {step} ({tag}) SyncLog diff: expected {expectedOps.Count} [{expDesc}] vs actual {actualOps.Count} [{actDesc}] (inc={SyncLog.LastOnSavedUsedIncremental}, storeInc={LibraryStore.LastSaveUsedIncremental}, scanned={SyncLog.LastOnSavedScannedPages})";
        }
        return false;
    }
    return true;
}

// ===========================================================================
// Synthetic builders
// ===========================================================================
static Guid DetGuid(int seed)
{
    Span<byte> b = stackalloc byte[16];
    BitConverter.TryWriteBytes(b[..4], seed);
    BitConverter.TryWriteBytes(b[4..8], seed * 1664525 + 1013904223);
    BitConverter.TryWriteBytes(b[8..12], seed ^ 0x5A5A5A5A);
    BitConverter.TryWriteBytes(b[12..16], ~seed);
    return new Guid(b);
}

static List<NotePage> AllPages(Library lib) =>
    lib.Notebooks.SelectMany(n => n.Sections).SelectMany(s => s.Pages).ToList();

static (Notebook? Nb, Section? Sec) FindOwner(Library lib, NotePage pg)
{
    foreach (var nb in lib.Notebooks)
        foreach (var sec in nb.Sections)
            if (sec.Pages.Contains(pg)) return (nb, sec);
    return (null, null);
}

static NotePage MakeSamplePage(int seed)
{
    var pg = new NotePage { Id = DetGuid(seed), Name = $"Page {seed}", Background = "#FAF9F5" };
    for (int i = 0; i < 3; i++)
    {
        pg.Strokes.Add(new PenStroke
        {
            Id = DetGuid(seed * 100 + i + 1),
            Pen = i == 0 ? PenType.Pencil : PenType.Standard,
            Rv = i == 0 ? 1 : 0, Seed = i == 0 ? seed + i : 0, ArcStart = i == 0 ? 4.5f : 0f,
            Color = "#141413", Size = 3f,
            Points = new List<StrokePoint> { new(i * 10, i * 5, 0.5f), new(i * 10 + 30, i * 5 + 20, 0.8f) }
        });
    }
    pg.Texts.Add(new TextElement { Id = DetGuid(seed * 100 + 50), X = 20, Y = 30, Rtf = $@"{{\rtf1 Sample {seed}}}" });
    pg.Shapes.Add(new ShapeElement { Id = DetGuid(seed * 100 + 60), Kind = ShapeKind.Rect, X = 10, Y = 10, W = 100, H = 60 });
    pg.Comments.Add(new PageComment { Id = DetGuid(seed * 100 + 70), Author = "A", Text = $"C{seed}" });
    return pg;
}

static Library MakeMultiPageLibrary(int notebooks, int sectionsPerNb, int pagesPerSec, int seedOffset = 100)
{
    var lib = new Library();
    int s = seedOffset;
    for (int ni = 0; ni < notebooks; ni++)
    {
        var nb = new Notebook { Id = DetGuid(++s), Name = $"NB {ni + 1}" };
        for (int si = 0; si < sectionsPerNb; si++)
        {
            var sec = new Section { Id = DetGuid(++s), Name = $"Sec {ni + 1}.{si + 1}" };
            for (int pi = 0; pi < pagesPerSec; pi++)
                sec.Pages.Add(MakeSamplePage(++s));
            nb.Sections.Add(sec);
        }
        lib.Notebooks.Add(nb);
    }
    return lib;
}

// ===========================================================================
// --bench: Synthetic 51 MB library BEFORE (F7a full) vs AFTER (F7b incremental)
//          for both one-page-edit save AND dirty page switch.
// ===========================================================================
static void Run51MbBenchmark(string scratch, JsonSerializerOptions opts)
{
    // Exact same 50.86 MB synthetic library composition as speed2-step4.md:
    // 80 pages (4 notebooks x 4 sections x 5 pages), 21,600 strokes (1,188,000 points),
    // 1,440 text boxes (480 free + 80 3x4 tables), 160 shapes, 80 comments.
    var lib = new Library();
    var allPenTypes = Enum.GetValues<PenType>();
    int gid = 10_000;
    for (int n = 0; n < 4; n++)
    {
        var nb = new Notebook { Id = DetGuid(gid++), Name = $"Notebook {n + 1}" };
        for (int s = 0; s < 4; s++)
        {
            var sec = new Section { Id = DetGuid(gid++), Name = $"Section {n + 1}.{s + 1}" };
            for (int p = 0; p < 5; p++)
            {
                var pg = new NotePage
                {
                    Id = DetGuid(gid++),
                    Name = $"Page {n + 1}.{s + 1}.{p + 1}",
                    HasPaint = (p % 2 == 0)
                };
                for (int k = 0; k < 285; k++)
                {
                    var pen = allPenTypes[k % allPenTypes.Length];
                    var pts = new List<StrokePoint>(55);
                    for (int j = 0; j < 55; j++)
                        pts.Add(new StrokePoint(k * 3.1f + j * 1.7f, (k % 20) * 14.3f + j * 0.9f, 0.25f + (j % 10) * 0.07f));
                    var st = new PenStroke { Id = DetGuid(gid++), Pen = pen, Size = 3.5f, Points = pts };
                    if (PenRenderVersion.HasPenLook(pen))
                    {
                        st.Rv = 1; st.Seed = gid * 13; st.ArcStart = (k % 7) * 4.5f;
                    }
                    pg.Strokes.Add(st);
                }
                for (int t = 0; t < 6; t++)
                    pg.Texts.Add(new TextElement { Id = DetGuid(gid++), X = t * 140, Y = 50, Rtf = $@"{{\rtf1\ansi Note box {t} on page {p + 1} T\u00FCrk\u00E7e perch\u00E9.\par}}" });
                var tid = DetGuid(gid++);
                pg.Shapes.Add(new ShapeElement { Id = tid, Kind = ShapeKind.Table, X = 40, Y = 300, W = 480, H = 240, TRows = 3, TCols = 4, HeaderRow = true });
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 4; c++)
                        pg.Texts.Add(new TextElement { Id = DetGuid(gid++), TableId = tid, TableRow = r, TableCol = c, X = 40 + c * 120, Y = 300 + r * 80, Width = 120, Rtf = $@"{{\rtf1 Cell {r},{c}}}" });
                pg.Shapes.Add(new ShapeElement { Id = DetGuid(gid++), Kind = ShapeKind.Image, X = 560, Y = 300, W = 200, H = 80, EquationLatex = @"\int_0^\infty e^{-x^2} dx = \frac{\sqrt{\pi}}{2}" });
                pg.Comments.Add(new PageComment { Id = DetGuid(gid++), Author = "Owner", Text = "Review section" });
                sec.Pages.Add(pg);
            }
            nb.Sections.Add(sec);
        }
        lib.Notebooks.Add(nb);
    }

    var pages = AllPages(lib);
    LibraryStore.EnableSaving();
    SyncLog.Initialize(lib);

    // Measure exact size and verify byte identity on 51 MB library first!
    byte[] fullRef;
    using (var sbFull = LibraryStore.SerializeForSave(lib, forceFull: true))
        fullRef = sbFull.ToArray();

    LibraryStore.SetActivePage(pages[0]);
    using (var sbWarm = LibraryStore.SerializeForSave(lib))
        SyncLog.OnSaved(lib, sbWarm.AsReadOnlySequence()); // warm all 80 pages

    // Verify steady-state 51 MB byte identity after editing 1 stroke on active page
    pages[0].Strokes[0].Color = "#FF1122";
    byte[] incRef, fullRef2;
    using (var sbInc = LibraryStore.SerializeForSave(lib))
        incRef = sbInc.ToArray();
    using (var sbF2 = LibraryStore.SerializeForSave(lib, forceFull: true))
        fullRef2 = sbF2.ToArray();
    bool exact51 = incRef.AsSpan().SequenceEqual(fullRef2);
    Console.WriteLine($"Synthetic library: {fullRef.Length / (1024.0 * 1024.0):F2} MB ({fullRef.Length:N0} B), pages={pages.Count}, byteIdentity51MB={exact51}");
    if (!exact51) throw new InvalidOperationException("51 MB byte identity failed!");

    // Re-warm cache and SyncLog after fullRef2
    SyncLog.Initialize(lib);
    LibraryStore.SetActivePage(pages[0]);
    using (var sbW2 = LibraryStore.SerializeForSave(lib))
        SyncLog.OnSaved(lib, sbW2.AsReadOnlySequence());

    const int Trials = 7;
    static double Median(List<double> xs) { var s = xs.OrderBy(v => v).ToList(); return s[s.Count / 2]; }

    // --- Benchmark 1: One-page-edit save (UI thread: SerializeForSave + SyncLog.OnSaved) ---
    // BEFORE (F7a full save: _activePage == null / forceFull) vs AFTER (F7b incremental: 1 dirty active page, 79 cached)
    var editBeforeTotal = new List<double>();
    var editBeforeSer = new List<double>();
    var editBeforeSync = new List<double>();
    var editBeforeAlloc = new List<double>();
    var editAfterTotal = new List<double>();
    var editAfterSer = new List<double>();
    var editAfterSync = new List<double>();
    var editAfterAlloc = new List<double>();

    int editGcBefore0 = 0, editGcBefore1 = 0, editGcBefore2 = 0;
    int editGcAfter0 = 0, editGcAfter1 = 0, editGcAfter2 = 0;
    double editPauseBefore = 0, editPauseAfter = 0;

    for (int t = 0; t < Trials; t++)
    {
        // AFTER (F7b incremental) — make sure cache is warm on pages[0]
        LibraryStore.SetActivePage(pages[0]);
        using (var w = LibraryStore.SerializeForSave(lib)) SyncLog.OnSaved(lib, w.AsReadOnlySequence());

        pages[0].Strokes[0].Color = $"#AA{t:D2}11";
        pages[0].Strokes[0].Points[0].X += 0.5f;
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        var p0 = GC.GetTotalPauseDuration();
        var sw = Stopwatch.StartNew();
        using (var sb = LibraryStore.SerializeForSave(lib))
        {
            double serMs = sw.Elapsed.TotalMilliseconds;
            var swSync = Stopwatch.StartNew();
            SyncLog.OnSaved(lib, sb.AsReadOnlySequence());
            double syncMs = swSync.Elapsed.TotalMilliseconds;
            double totMs = sw.Elapsed.TotalMilliseconds;
            editAfterSer.Add(serMs);
            editAfterSync.Add(syncMs);
            editAfterTotal.Add(totMs);
        }
        editAfterAlloc.Add((GC.GetAllocatedBytesForCurrentThread() - a0) / (1024.0 * 1024.0));
        editGcAfter0 += GC.CollectionCount(0) - g0;
        editGcAfter1 += GC.CollectionCount(1) - g1;
        editGcAfter2 += GC.CollectionCount(2) - g2;
        editPauseAfter += (GC.GetTotalPauseDuration() - p0).TotalMilliseconds;

        // BEFORE (F7a full save)
        pages[0].Strokes[0].Color = $"#BB{t:D2}22";
        pages[0].Strokes[0].Points[0].X += 0.5f;
        a0 = GC.GetAllocatedBytesForCurrentThread();
        g0 = GC.CollectionCount(0); g1 = GC.CollectionCount(1); g2 = GC.CollectionCount(2);
        p0 = GC.GetTotalPauseDuration();
        sw = Stopwatch.StartNew();
        using (var sb = LibraryStore.SerializeForSave(lib, forceFull: true))
        {
            double serMs = sw.Elapsed.TotalMilliseconds;
            var swSync = Stopwatch.StartNew();
            SyncLog.OnSaved(lib, sb.AsReadOnlySequence());
            double syncMs = swSync.Elapsed.TotalMilliseconds;
            double totMs = sw.Elapsed.TotalMilliseconds;
            editBeforeSer.Add(serMs);
            editBeforeSync.Add(syncMs);
            editBeforeTotal.Add(totMs);
        }
        editBeforeAlloc.Add((GC.GetAllocatedBytesForCurrentThread() - a0) / (1024.0 * 1024.0));
        editGcBefore0 += GC.CollectionCount(0) - g0;
        editGcBefore1 += GC.CollectionCount(1) - g1;
        editGcBefore2 += GC.CollectionCount(2) - g2;
        editPauseBefore += (GC.GetTotalPauseDuration() - p0).TotalMilliseconds;
    }

    // --- Benchmark 2: Dirty page switch (outgoing edited page SaveNow + SetActivePage to next page) ---
    var swBeforeTotal = new List<double>();
    var swAfterTotal = new List<double>();
    var swAfterSer = new List<double>();
    var swAfterSync = new List<double>();
    var swAfterAlloc = new List<double>();
    int swGcAfter0 = 0, swGcAfter1 = 0, swGcAfter2 = 0;

    // Warm all 80 pages once
    LibraryStore.SetActivePage(pages[0]);
    using (var w = LibraryStore.SerializeForSave(lib)) SyncLog.OnSaved(lib, w.AsReadOnlySequence());

    for (int t = 0; t < Trials; t++)
    {
        var fromPg = pages[t % 10];
        var toPg = pages[(t + 1) % 10];

        // Warm state on fromPg (simulates user having already been working on fromPg after prior autosave)
        LibraryStore.SetActivePage(fromPg);
        using (var w = LibraryStore.SerializeForSave(lib)) SyncLog.OnSaved(lib, w.AsReadOnlySequence());

        // AFTER: dirty edit on fromPg -> departure save (RepairCheap + PersistSettings + SerializeForSave + SyncLog.OnSaved) + SetActivePage(toPg)
        fromPg.Strokes[0].Color = $"#CC{t:D2}33";
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        var sw = Stopwatch.StartNew();
        LibraryStore.PersistSettings(lib);
        using (var sb = LibraryStore.SerializeForSave(lib))
        {
            double serMs = sw.Elapsed.TotalMilliseconds;
            var swSync = Stopwatch.StartNew();
            SyncLog.OnSaved(lib, sb.AsReadOnlySequence());
            double syncMs = swSync.Elapsed.TotalMilliseconds;
            LibraryStore.SetActivePage(toPg);
            swAfterSer.Add(serMs);
            swAfterSync.Add(syncMs);
            swAfterTotal.Add(sw.Elapsed.TotalMilliseconds);
        }
        swAfterAlloc.Add((GC.GetAllocatedBytesForCurrentThread() - a0) / (1024.0 * 1024.0));
        swGcAfter0 += GC.CollectionCount(0) - g0;
        swGcAfter1 += GC.CollectionCount(1) - g1;
        swGcAfter2 += GC.CollectionCount(2) - g2;

        // BEFORE: dirty edit on fromPg -> full departure save (F7a) + switch
        fromPg.Strokes[0].Color = $"#DD{t:D2}44";
        sw = Stopwatch.StartNew();
        LibraryStore.PersistSettings(lib);
        using (var sb = LibraryStore.SerializeForSave(lib, forceFull: true))
            SyncLog.OnSaved(lib, sb.AsReadOnlySequence());
        swBeforeTotal.Add(sw.Elapsed.TotalMilliseconds);
    }

    Console.WriteLine($"One-page-edit BEFORE (F7a full):        total={Median(editBeforeTotal):F1} ms (ser={Median(editBeforeSer):F1} ms, sync={Median(editBeforeSync):F1} ms), alloc={Median(editBeforeAlloc):F2} MB, GC={editGcBefore0}/{editGcBefore1}/{editGcBefore2}, pause={editPauseBefore:F1} ms");
    Console.WriteLine($"One-page-edit AFTER  (F7b incremental): total={Median(editAfterTotal):F1} ms (ser={Median(editAfterSer):F1} ms, sync={Median(editAfterSync):F1} ms), alloc={Median(editAfterAlloc):F2} MB, GC={editGcAfter0}/{editGcAfter1}/{editGcAfter2}, pause={editPauseAfter:F1} ms");
    Console.WriteLine($"Dirty page switch BEFORE (F7a full):        total={Median(swBeforeTotal):F1} ms");
    Console.WriteLine($"Dirty page switch AFTER  (F7b incremental): total={Median(swAfterTotal):F1} ms (ser={Median(swAfterSer):F1} ms, sync={Median(swAfterSync):F1} ms), alloc={Median(swAfterAlloc):F2} MB, GC={swGcAfter0}/{swGcAfter1}/{swGcAfter2}");
    Console.WriteLine($"SaveBytes.Outstanding={LibraryStore.SaveBytes.Outstanding}, Pooled={LibraryStore.SaveBytes.Pooled}");
}
