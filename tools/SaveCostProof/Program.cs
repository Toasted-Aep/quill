// Speed round 2, step 4 (F7a): byte-identity, pool lifecycle, SyncLog parity,
// write-path pins, and save-code negative controls (owner rule 2026-11-25).
//
// Pass --bench to run the interleaved 51 MB BEFORE vs AFTER benchmark.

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
string scratch = Path.Combine(Path.GetTempPath(), "quill-save-cost-proof", Guid.NewGuid().ToString("N"));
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

// Old reference path: JsonSerializer.Serialize(lib, Opts) -> new StreamWriter(ms) (UTF-8, no BOM).
byte[] OldSerializeToDiskBytes(Library lib)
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

static string FirstDiff(byte[] a, byte[] b)
{
    int min = Math.Min(a.Length, b.Length);
    for (int i = 0; i < min; i++)
    {
        if (a[i] != b[i])
        {
            int s = Math.Max(0, i - 16);
            int lA = Math.Min(40, a.Length - s);
            int lB = Math.Min(40, b.Length - s);
            return $"len {a.Length} vs {b.Length}, diff at byte {i}: old=0x{a[i]:X2} ({Encoding.UTF8.GetString(a, s, lA)}) vs new=0x{b[i]:X2} ({Encoding.UTF8.GetString(b, s, lB)})";
        }
    }
    return $"len {a.Length} vs {b.Length}";
}

try
{
    if (args.Contains("--bench", StringComparer.OrdinalIgnoreCase))
    {
        RunInterleavedBenchmark(scratch, storeOpts);
        return 0;
    }

    Check("isolation: LibraryStore resolved inside %TEMP% scratch folder", true, file);
    LibraryStore.EnableSaving();

    // -----------------------------------------------------------------------
    // 1. Byte-identity proof across 12 diverse synthetic libraries.
    // -----------------------------------------------------------------------
    var cases = new (string Name, Library Lib)[]
    {
        ("L01 minimal default", new Library()),
        ("L02 unicode & emoji (ZWJ, CJK, Arabic, math)", MakeUnicodeEmojiLib()),
        ("L03 Turkish & Italian diacritics", MakeTurkishItalianLib()),
        ("L04 control chars, HTML escapes & lone surrogate", MakeControlAndEscapeLib()),
        ("L05 tables, merged cells & styling", MakeTablesLib()),
        ("L06 equations, axes & rotations", MakeEquationsLib()),
        ("L07 all 17 PenTypes, Rv=1/Seed/ArcStart & PressureCurve", MakePensRvLib()),
        ("L08 HasPaint, Layers, PerspectiveDef, ViewFrame & metadata", MakePaintLayersPerspectiveLib()),
        ("L09 extreme finite floats/doubles & large custom page", MakeExtremeNumbersLib()),
        ("L10 KeepsUnknownFields ExtensionData across all levels", MakeExtensionDataLib()),
        ("L11 huge multi-chunk page (>500 KB, single stroke >200 KB)", MakeHugeMultiChunkLib()),
        ("L12 oversized single RTF string (>100 KB > ChunkSize)", MakeOversizedStringLib()),
    };

    foreach (var (name, lib) in cases)
    {
        byte[] expected = OldSerializeToDiskBytes(lib);

        byte[] memActual;
        using (var sb = LibraryStore.SerializeForSave(lib))
            memActual = sb.ToArray();

        bool memMatch = expected.AsSpan().SequenceEqual(memActual);
        Check($"byte-identity in-memory: {name}", memMatch && !HasUtf8Bom(memActual),
              memMatch ? $"{memActual.Length:N0} B" : FirstDiff(expected, memActual));

        SyncLog.Initialize(lib);
        LibraryStore.Save(lib);
        LibraryStore.Flush();
        byte[] diskActual = File.ReadAllBytes(LibraryStore.FilePath);
        bool diskMatch = expected.AsSpan().SequenceEqual(diskActual);
        bool validJson = diskActual.Length >= 2 && diskActual[0] == (byte)'{' && diskActual[^1] == (byte)'}'
                         && JsonSerializer.Deserialize<Library>(diskActual, storeOpts) != null;
        Check($"byte-identity on-disk (no BOM, valid JSON): {name}",
              diskMatch && !HasUtf8Bom(diskActual) && validJson && LibraryStore.WriteError == null,
              diskMatch ? $"{diskActual.Length:N0} B" : FirstDiff(expected, diskActual));
    }

    // -----------------------------------------------------------------------
    // 2. Backups, library.json.bak, library.pending.json, settings/trash, repair path.
    // -----------------------------------------------------------------------
    {
        var lib1 = MakeTurkishItalianLib();
        byte[] expected1 = OldSerializeToDiskBytes(lib1);
        SyncLog.Initialize(lib1);
        LibraryStore.Save(lib1);
        LibraryStore.Flush();

        var lib2 = MakeTablesLib();
        byte[] expected2 = OldSerializeToDiskBytes(lib2);
        LibraryStore.Save(lib2);
        LibraryStore.Flush();

        string bakPath = LibraryStore.FilePath + ".bak";
        byte[] bakBytes = File.Exists(bakPath) ? File.ReadAllBytes(bakPath) : Array.Empty<byte>();
        Check("backup: library.json.bak holds previous save byte-identically (no BOM)",
              bakBytes.AsSpan().SequenceEqual(expected1) && !HasUtf8Bom(bakBytes),
              $"{bakBytes.Length:N0} B");

        var snaps = Directory.Exists(LibraryStore.BackupDir)
            ? new DirectoryInfo(LibraryStore.BackupDir).GetFiles("library-*.json").OrderByDescending(f => f.LastWriteTimeUtc).ToArray()
            : Array.Empty<FileInfo>();
        bool snapOk = snaps.Length > 0 && !HasUtf8Bom(File.ReadAllBytes(snaps[0].FullName));
        Check("backup: rolling snapshot in backups/ is valid UTF-8 with no BOM",
              snapOk, snaps.Length > 0 ? $"{snaps[0].Name} ({snaps[0].Length:N0} B)" : "no snapshot");

        // Parked save when library.json is locked
        var libParked = MakeEquationsLib();
        byte[] expectedParked = OldSerializeToDiskBytes(libParked);
        using (new FileStream(LibraryStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            LibraryStore.Save(libParked);
            LibraryStore.Flush();
        }
        bool pendingExists = File.Exists(LibraryStore.PendingPath);
        byte[] pendingBytes = pendingExists ? File.ReadAllBytes(LibraryStore.PendingPath) : Array.Empty<byte>();
        byte[] liveStill = File.ReadAllBytes(LibraryStore.FilePath);
        Check("parked save: library.pending.json is byte-identical (no BOM) while library.json stays untouched",
              pendingExists && pendingBytes.AsSpan().SequenceEqual(expectedParked) && !HasUtf8Bom(pendingBytes) &&
              liveStill.AsSpan().SequenceEqual(expected2) && LibraryStore.WriteError != null,
              pendingExists ? $"pending={pendingBytes.Length:N0} B" : "missing");

        // Next good save recovers cleanly and removes our parked copy
        LibraryStore.Save(libParked);
        LibraryStore.Flush();
        Check("parked recovery: next save promotes to library.json byte-identically and clears WriteError",
              LibraryStore.WriteError == null && !File.Exists(LibraryStore.PendingPath) &&
              File.ReadAllBytes(LibraryStore.FilePath).AsSpan().SequenceEqual(expectedParked));

        // settings.json written through WriteAtomic(string) has no BOM and parses
        LibraryStore.SaveSettings();
        byte[] setBytes = File.ReadAllBytes(Path.Combine(scratch, "settings.json"));
        Check("settings.json: written as UTF-8 without BOM and parses cleanly",
              !HasUtf8Bom(setBytes) && setBytes.Length > 2 && setBytes[0] == (byte)'{');

        // Repair path (non-finite number triggers RecoverFromSerializeFailure -> SerializeForSave)
        var libBad = MakePensRvLib();
        libBad.Notebooks[0].Sections[0].Pages[0].Strokes[0].Points[0].X = float.NaN;
        libBad.Notebooks[0].Sections[0].Pages[0].PageWidth = double.PositiveInfinity;
        LibraryStore.Save(libBad);
        LibraryStore.Flush();
        byte[] repairedDisk = File.ReadAllBytes(LibraryStore.FilePath);
        byte[] repairedExpected = OldSerializeToDiskBytes(libBad);
        Check("repair path: NaN/Infinity repaired and saved byte-identically with no BOM",
              LibraryStore.WriteError == null && LibraryStore.RepairNotice != null &&
              repairedDisk.AsSpan().SequenceEqual(repairedExpected) && !HasUtf8Bom(repairedDisk),
              $"{repairedDisk.Length:N0} B");
    }

    // -----------------------------------------------------------------------
    // 3. SyncLog parity & correctness (fast UTF-8 scan vs standalone + MergeForeign).
    // -----------------------------------------------------------------------
    {
        // Clean oplog before parity test
        foreach (var f in Directory.GetFiles(scratch, "oplog.*.jsonl*"))
            try { File.Delete(f); } catch { }

        var lib = MakeRichSyncLib();
        SyncLog.Initialize(lib);

        // Save 1: no edits -> 0 ops emitted
        LibraryStore.Save(lib);
        LibraryStore.Flush();
        string ownLog = Path.Combine(scratch, $"oplog.{SyncLog.DeviceId}.jsonl");
        int linesAfterNoop = File.Exists(ownLog) ? File.ReadAllLines(ownLog).Length : 0;
        Check("SyncLog: unchanged save emits 0 ops", linesAfterNoop == 0, $"lines={linesAfterNoop}");

        // Save 2: modify EXISTING stroke in place (same stroke count! catches synclog_stale!)
        var pg = lib.Notebooks[0].Sections[0].Pages[0];
        var editedStroke = pg.Strokes[0];
        editedStroke.Color = "#FF00AA";
        editedStroke.Points[0].X = 777.25f;
        editedStroke.ArcStart = 42.5f;
        LibraryStore.Save(lib);
        LibraryStore.Flush();
        var lines2 = File.Exists(ownLog) ? File.ReadAllLines(ownLog) : Array.Empty<string>();
        bool hasEditedOp = lines2.Any(l => l.Contains(editedStroke.Id.ToString()) && l.Contains("#FF00AA") && l.Contains("777.25") && l.Contains("42.5"));
        Check("SyncLog: in-place edit of existing stroke (same count) emits fresh op with new color/point/ArcStart",
              lines2.Length == 1 && hasEditedOp, $"lines={lines2.Length}");

        // Save 3: delete stroke[1] AND add a brand-new huge multi-chunk stroke (>200 KB) in the SAME save (same total count! catches synclog_nodel!)
        var deletedId = pg.Strokes[1].Id;
        pg.Strokes.RemoveAt(1);
        var addedHuge = MakeHugeStroke(9001, 4500);
        addedHuge.Rv = 1;
        addedHuge.Seed = 54321;
        addedHuge.ArcStart = 18.75f;
        pg.Strokes.Add(addedHuge);
        pg.Texts[0].Rtf = @"{\rtf1 Türkçe ğüşiöç Italiano perché <tag> & ""quote"" \uD83D\uDE00}";
        LibraryStore.Save(lib);
        LibraryStore.Flush();
        var lines3 = File.ReadAllLines(ownLog);
        var newOps3 = lines3.Skip(lines2.Length).ToArray();
        bool sawHugeAdd = newOps3.Any(l => l.Contains(addedHuge.Id.ToString()) && l.Contains("54321") && l.Contains("18.75"));
        bool sawTextEdit = newOps3.Any(l =>
        {
            using var d = JsonDocument.Parse(l);
            if (d.RootElement.GetProperty("K").GetString() != "tx") return false;
            string? j = d.RootElement.GetProperty("J").GetString();
            return j != null && j.Contains(@"perch\u00E9") && JsonSerializer.Deserialize<TextElement>(j, storeOpts)?.Rtf == pg.Texts[0].Rtf;
        });
        bool sawTombstone = newOps3.Any(l => l.Contains(deletedId.ToString()) && l.Contains("\"J\":null"));
        Check("SyncLog: simultaneous delete + add (same stroke count) + huge multi-chunk stroke + Unicode text emit exact ops & tombstone",
              newOps3.Length == 3 && sawHugeAdd && sawTextEdit && sawTombstone,
              $"newOps={newOps3.Length}, huge={sawHugeAdd}, text={sawTextEdit}, del={sawTombstone}");

        // Standalone SyncLog.OnSaved(lib) parity check (catches synclog_noclear!)
        var standaloneA = MakeRichSyncLib();
        SyncLog.Initialize(standaloneA);
        // Edit two different strokes in one standalone call
        standaloneA.Notebooks[0].Sections[0].Pages[0].Strokes[0].Color = "#112233";
        standaloneA.Notebooks[0].Sections[0].Pages[0].Strokes[1].Color = "#445566";
        int beforeStandalone = File.ReadAllLines(ownLog).Length;
        SyncLog.OnSaved(standaloneA);
        var standaloneOps = File.ReadAllLines(ownLog).Skip(beforeStandalone).ToArray();
        bool standaloneParsable = standaloneOps.Length == 2 && standaloneOps.All(line =>
        {
            using var doc = JsonDocument.Parse(line);
            string? j = doc.RootElement.GetProperty("J").GetString();
            return j != null && JsonSerializer.Deserialize<PenStroke>(j, storeOpts) != null;
        });
        Check("SyncLog standalone OnSaved(lib): emits clean valid JSON ops for multiple edited entities",
              standaloneParsable, $"ops={standaloneOps.Length}");

        // Compare fast-path (SaveBytes ReadOnlySequence) vs standalone Op.J byte-for-byte on identical edit
        var libFast = MakeTurkishItalianLib();
        var libSlow = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(libFast, storeOpts), storeOpts)!;
        foreach (var f in Directory.GetFiles(scratch, "oplog.*.jsonl*")) try { File.Delete(f); } catch { }
        SyncLog.Initialize(libFast);
        libFast.Notebooks[0].Sections[0].Pages[0].Strokes[0].Color = "#ABCDEF";
        using (var sbFast = LibraryStore.SerializeForSave(libFast))
            SyncLog.OnSaved(libFast, sbFast.AsReadOnlySequence());
        string fastOpJ = JsonDocument.Parse(File.ReadAllLines(ownLog)[0]).RootElement.GetProperty("J").GetString()!;

        foreach (var f in Directory.GetFiles(scratch, "oplog.*.jsonl*")) try { File.Delete(f); } catch { }
        SyncLog.Initialize(libSlow);
        libSlow.Notebooks[0].Sections[0].Pages[0].Strokes[0].Color = "#ABCDEF";
        SyncLog.OnSaved(libSlow);
        string slowOpJ = JsonDocument.Parse(File.ReadAllLines(ownLog)[0]).RootElement.GetProperty("J").GetString()!;

        Check("SyncLog parity: fast UTF-8 scan Op.J is character-for-character identical to standalone OnSaved(lib)",
              string.Equals(fastOpJ, slowOpJ, StringComparison.Ordinal),
              fastOpJ.Length == slowOpJ.Length ? $"{fastOpJ.Length} chars" : $"{fastOpJ.Length} vs {slowOpJ.Length}");

        // MergeForeign round-trip of the ops emitted by fast-path Save
        foreach (var f in Directory.GetFiles(scratch, "oplog.*.jsonl*")) try { File.Delete(f); } catch { }
        var srcLib = MakeRichSyncLib();
        var peerLib = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(srcLib, storeOpts), storeOpts)!;
        SyncLog.Initialize(srcLib);
        var spg = srcLib.Notebooks[0].Sections[0].Pages[0];
        var delId = spg.Strokes[1].Id;
        spg.Strokes.RemoveAt(1);
        spg.Strokes[0].Color = "#00CC88";
        var newSt = MakeHugeStroke(8080, 1200);
        newSt.Rv = 1; newSt.Seed = 9999; newSt.ArcStart = 7.5f;
        spg.Strokes.Add(newSt);
        LibraryStore.Save(srcLib);
        LibraryStore.Flush();

        string emitted = File.ReadAllText(ownLog);
        bool hasTombstoneLine = emitted.Contains(delId.ToString()) && emitted.Contains("\"J\":null");
        string peerLog = Path.Combine(scratch, "oplog.peer99999999.jsonl");
        File.WriteAllText(peerLog, emitted.Replace($"\"{SyncLog.DeviceId}\"", "\"peer99999999\""), new UTF8Encoding(false));
        File.Delete(ownLog);
        var changedPages = SyncLog.MergeForeign(peerLib);
        var ppg = peerLib.Notebooks[0].Sections[0].Pages[0];
        bool mergedOk = hasTombstoneLine && changedPages.Contains(ppg.Id)
            && ppg.Strokes.Any(s => s.Id == spg.Strokes[0].Id && s.Color == "#00CC88")
            && ppg.Strokes.Any(s => s.Id == newSt.Id && s.Rv == 1 && s.Seed == 9999 && s.ArcStart == 7.5f && s.Points.Count == 1200);
        Check("SyncLog MergeForeign: peer receives edit and multi-chunk Rv=1 stroke cleanly (and delete tombstone emitted)", mergedOk);
        try { File.Delete(peerLog); } catch { }
    }

    // -----------------------------------------------------------------------
    // 4. SaveBytes pool lifecycle, supersede release, throw release, disposed guard.
    // -----------------------------------------------------------------------
    {
        LibraryStore.Flush();
        Check("pool: Outstanding == 0 when idle after saves",
              LibraryStore.SaveBytes.Outstanding == 0,
              $"Outstanding={LibraryStore.SaveBytes.Outstanding}, Pooled={LibraryStore.SaveBytes.Pooled}");

        // Superseded writes while file is held open must release every superseded SaveBytes
        int beforeSup = LibraryStore.SupersededWrites;
        var heldLib = MakeHugeMultiChunkLib();
        using (new FileStream(LibraryStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            for (int i = 0; i < 6; i++)
            {
                heldLib.Notebooks[0].Name = $"Supersede {i}";
                LibraryStore.Save(heldLib);
            }
            LibraryStore.Flush();
        }
        int deltaSup = LibraryStore.SupersededWrites - beforeSup;
        Check("pool: superseded writes release chunks (SupersededWrites > 0 and Outstanding == 0)",
              deltaSup > 0 && LibraryStore.SaveBytes.Outstanding == 0,
              $"Superseded={deltaSup}, Outstanding={LibraryStore.SaveBytes.Outstanding}");

        // Restore healthy live file
        LibraryStore.Save(heldLib);
        LibraryStore.Flush();

        // Serialization failure must not leak chunks
        var broken = MakeHugeMultiChunkLib();
        broken.Notebooks[0].Sections[0].Pages[0].Strokes[0].Points[0].X = float.NaN;
        bool threw = false;
        try { LibraryStore.SerializeForSave(broken); }
        catch { threw = true; }
        Check("pool: failed SerializeForSave releases chunks (Outstanding == 0)",
              threw && LibraryStore.SaveBytes.Outstanding == 0,
              $"threw={threw}, Outstanding={LibraryStore.SaveBytes.Outstanding}");

        // Released SaveBytes refuses reads/writes and Release() is idempotent
        var sb = LibraryStore.SerializeForSave(MakeTurkishItalianLib());
        int outWhileHeld = LibraryStore.SaveBytes.Outstanding;
        sb.Release();
        sb.Release(); // idempotent
        bool threwToArr = false, threwWriteTo = false, threwSeq = false, threwSpan = false;
        try { sb.ToArray(); } catch (ObjectDisposedException) { threwToArr = true; }
        try { using var ms = new MemoryStream(); sb.WriteTo(ms); } catch (ObjectDisposedException) { threwWriteTo = true; }
        try { sb.AsReadOnlySequence(); } catch (ObjectDisposedException) { threwSeq = true; }
        try { sb.GetSpan(16); } catch (ObjectDisposedException) { threwSpan = true; }
        Check("pool: released SaveBytes throws ObjectDisposedException and double-Release is idempotent",
              outWhileHeld > 0 && LibraryStore.SaveBytes.Outstanding == 0 &&
              threwToArr && threwWriteTo && threwSeq && threwSpan);
    }

    // -----------------------------------------------------------------------
    // 5. Source pins on the write path (reading the exact compiled sources!).
    // -----------------------------------------------------------------------
    {
        var meta = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(a => a.Key, a => a.Value ?? "");
        string storePath = Path.GetFullPath(Path.Combine(
            SourcePins.FindUp(Path.Combine("tools", "SaveCostProof", "SaveCostProof.csproj")) is { } proj
                ? Path.GetDirectoryName(proj)!
                : AppContext.BaseDirectory,
            meta["StorePath"]));
        string syncPath = Path.GetFullPath(Path.Combine(
            SourcePins.FindUp(Path.Combine("tools", "SaveCostProof", "SaveCostProof.csproj")) is { } proj2
                ? Path.GetDirectoryName(proj2)!
                : AppContext.BaseDirectory,
            meta["SyncPath"]));

        string storeCode = SourcePins.Code(File.ReadAllText(storePath));
        string syncCode = SourcePins.Code(File.ReadAllText(syncPath));

        var pWriteTemp = SourcePins.PinIn(storeCode,
            "private static void WriteTemp(string tmp, SaveBytes json)",
            "new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, SaveBytes.ChunkSize)",
            "json.WriteTo(fs);",
            "fs.Flush(true);");
        var pWriteTempAbsent = SourcePins.AbsentIn(storeCode,
            "private static void WriteTemp(string tmp, SaveBytes json)",
            "StreamWriter", "WriteAllText", "0xEF");
        Check("pin write path: WriteTemp writes SaveBytes directly to FileStream and calls fs.Flush(true) with no StreamWriter or BOM",
              pWriteTemp.Ok && pWriteTempAbsent.Ok, pWriteTemp.Ok ? pWriteTempAbsent.Why : pWriteTemp.Why);

        var pSave = SourcePins.PinIn(storeCode,
            "public static bool Save(Library lib)",
            "var repairs = RepairCheap(lib);",
            "PersistSettings(lib);",
            "SaveBytes json;",
            "json = SerializeForSave(lib);",
            "RecoverFromSerializeFailure(lib, ex, repairs, out json)",
            "NoteRepairs(repairs, \"on save\");",
            "SyncLog.OnSaved(lib, Opts.Converters.Count == 0 ? json.AsReadOnlySequence() : default);",
            "EnqueueWrite(json);");
        var pSaveAbsent = SourcePins.AbsentIn(storeCode,
            "public static bool Save(Library lib)",
            "JsonSerializer.Serialize(lib");
        Check("pin write path: Save serialises via SerializeForSave, feeds fresh UTF-8 sequence to SyncLog.OnSaved, then EnqueueWrite(json)",
              pSave.Ok && pSaveAbsent.Ok, pSave.Ok ? pSaveAbsent.Why : pSave.Why);

        var pRecover = SourcePins.PinIn(storeCode,
            "private static bool RecoverFromSerializeFailure(Library lib, Exception ex, List<string> repairs, out SaveBytes json)",
            "RepairEverything(lib)",
            "PersistSettings(lib);",
            "json = SerializeForSave(lib);");
        Check("pin write path: RecoverFromSerializeFailure re-serialises via SerializeForSave",
              pRecover.Ok, pRecover.Why);

        var pOpts = SourcePins.PinIn(storeCode,
            "private static JsonWriterOptions SaveWriterOptions()",
            "Indented = Opts.WriteIndented,",
            "Encoder = Opts.Encoder");
        Check("pin write path: SaveWriterOptions matches Opts.WriteIndented and Opts.Encoder",
              pOpts.Ok, pOpts.Why);

        var pQueue = SourcePins.PinIn(storeCode,
            "private static void EnqueueWrite(SaveBytes json)",
            "superseded = _pendingJson;",
            "if (_pendingJson != null) SupersededWrites++;",
            "_pendingJson = json;",
            "superseded?.Release();");
        Check("pin write path: EnqueueWrite tracks and releases superseded snapshots",
              pQueue.Ok, pQueue.Why);

        var pLoop = SourcePins.PinIn(storeCode,
            "private static void WriterLoop(TaskCompletionSource done)",
            "WriteAll(json);",
            "finally { json.Release(); }");
        Check("pin write path: WriterLoop releases every written snapshot in finally",
              pLoop.Ok, pLoop.Why);

        var pSyncClear = SourcePins.PinIn(syncCode,
            "private static ReadOnlySpan<byte> SerializeEntityUtf8<T>(T value)",
            "_buf.Clear();",
            "JsonSerializer.Serialize(_writer, value, Opts);",
            "_writer.Flush();",
            "return _buf.WrittenSpan;");
        Check("pin sync path: SerializeEntityUtf8 clears _buf before serialising and flushes _writer",
              pSyncClear.Ok, pSyncClear.Why);
    }

    // -----------------------------------------------------------------------
    // 6. Real %LOCALAPPDATA%\Quill untouched check.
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
    try { LibraryStore.Flush(); } catch { }
    try { Directory.Delete(scratch, true); } catch { }
}

Report();
return failures == 0 ? 0 : 1;

// ===========================================================================
// Synthetic library builders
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

static Library WrapPage(NotePage pg, string nbName = "Notebook", string secName = "Section")
{
    var lib = new Library();
    var nb = new Notebook { Id = DetGuid(10), Name = nbName };
    var sec = new Section { Id = DetGuid(11), Name = secName };
    sec.Pages.Add(pg);
    nb.Sections.Add(sec);
    lib.Notebooks.Add(nb);
    return lib;
}

static Library MakeUnicodeEmojiLib()
{
    var pg = new NotePage
    {
        Id = DetGuid(20),
        Name = "Emoji \U0001F4D3 \U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466 \U0001F1F9\U0001F1F7 \u65E5\u672C\u8A9E \u0627\u0644\u0639\u0631\u0628\u064A\u0629 \u221E\u222B\u2211",
        OcrText = "Math: \u03B1+\u03B2=\u03B3, \u2200x\u2208\u211D, \u00B1\u00D7\u00F7, CJK: \u4E2D\u6587\u7B14\u8BB0, Emoji: \U0001F3A8\U0001F58B\uFE0F"
    };
    pg.Texts.Add(new TextElement { Id = DetGuid(21), Rtf = "Hello \U0001F680 \U0001F469\u200D\U0001F52C \u200F\u0645\u0631\u062D\u0628\u0627" });
    pg.Comments.Add(new PageComment { Id = DetGuid(22), Author = "\U0001F9D1\u200D\U0001F4BB", Text = "Check \U0001F4AF" });
    var lib = WrapPage(pg, "NB \U0001F4DA", "Sec \u03A9");
    lib.Notebooks[0].CoverEmoji = "\U0001F30D";
    return lib;
}

static Library MakeTurkishItalianLib()
{
    var pg = new NotePage
    {
        Id = DetGuid(30),
        Name = "\u00C7al\u0131\u015Fma \u0130stanbul \u011E\u00DC\u015E\u0130\u00D6\u00C7 / Universit\u00E0 perch\u00E9 caff\u00E8 pi\u00F9 cos\u00EC",
        OcrText = "\u015E\u00F6yle ki: \u011F\u00FC\u015Fi\u00F6\u00E7 \u00C7\u011E\u0130\u00D6\u015E\u00DC | \u00E0\u00E8\u00E9\u00EC\u00F2\u00F9 \u00C0\u00C8\u00C9\u00CC\u00D2\u00D9"
    };
    pg.Strokes.Add(new PenStroke
    {
        Id = DetGuid(31), Pen = PenType.Fountain, Color = "#1A2B3C", Size = 3.25f,
        Points = new List<StrokePoint> { new(1.5f, 2.5f, 0.4f), new(12.75f, 24.125f, 0.85f) }
    });
    pg.Texts.Add(new TextElement
    {
        Id = DetGuid(32), X = 40, Y = 50, Width = 300,
        Rtf = @"{\rtf1\ansi \u0130stanbul'da g\u00FCzel bir g\u00FCn, perch\u00E9 l'universit\u00E0 \u00E8 pronta.\par}"
    });
    var lib = WrapPage(pg, "T\u00FCrk\u00E7e Defter", "B\u00F6l\u00FCm 1 - Lezioni");
    lib.Language = "tr";
    lib.Folders.Add("\u00DCniversite / Citt\u00E0");
    return lib;
}

static Library MakeControlAndEscapeLib()
{
    var ctrl = new StringBuilder();
    for (int c = 0; c <= 0x1F; c++) ctrl.Append((char)c);
    ctrl.Append('\u007F');
    ctrl.Append('\u2028');
    ctrl.Append('\u2029');
    ctrl.Append("<script>&'+\"`\\/\r\n\t");
    ctrl.Append('\uD800'); // unpaired lone UTF-16 surrogate

    var pg = new NotePage { Id = DetGuid(40), Name = "Ctrl & <HTML> 'quote' + \"dbl\" \\slash\\", OcrText = ctrl.ToString() };
    pg.Texts.Add(new TextElement { Id = DetGuid(41), Rtf = ctrl.ToString() });
    pg.Comments.Add(new PageComment { Id = DetGuid(42), Author = "a<b>c&d'e+f\"g\\h", Text = "line1\r\nline2\t\0end" });
    return WrapPage(pg);
}

static Library MakeTablesLib()
{
    var pg = new NotePage { Id = DetGuid(50), Name = "Tables" };
    var tid = DetGuid(51);
    pg.Shapes.Add(new ShapeElement
    {
        Id = tid, Kind = ShapeKind.Table, X = 100, Y = 200, W = 540, H = 210,
        TRows = 3, TCols = 3,
        TColW = new List<double> { 120.5, 220.25, 199.25 },
        TRowH = new List<double> { 60, 70, 80 },
        HeaderRow = true, FillColor = "#222222", BorderColor = "#888888", BorderWidth = 1.5f,
        MergeColSpan = 2, MergeRowSpan = 1, Locked = true, LayerKey = 2
    });
    for (int r = 0; r < 3; r++)
        for (int c = 0; c < 3; c++)
            pg.Texts.Add(new TextElement
            {
                Id = DetGuid(52 + r * 3 + c),
                TableId = tid, TableRow = r, TableCol = c,
                X = 100 + c * 180, Y = 200 + r * 70, Width = 180,
                FillColor = r == 0 ? "#333333" : null, BorderColor = "#666666", BorderWidth = 1.25f,
                CellColSpan = (r == 0 && c == 0) ? 2 : 1,
                CellRowSpan = (r == 1 && c == 2) ? 2 : 1,
                Rtf = $"Cell ({r},{c}) <x+y>"
            });
    return WrapPage(pg);
}

static Library MakeEquationsLib()
{
    var pg = new NotePage { Id = DetGuid(60), Name = "Equations & Axes" };
    pg.Shapes.Add(new ShapeElement
    {
        Id = DetGuid(61), Kind = ShapeKind.Image, X = 50, Y = 60, W = 300, H = 100, Rotation = 15.5,
        ImagePath = @"C:\temp\eq_1.png",
        EquationLatex = @"\sum_{n=1}^{\infty} \frac{1}{n^2} = \frac{\pi^2}{6} \quad \text{perché } \alpha < \beta"
    });
    pg.Shapes.Add(new ShapeElement
    {
        Id = DetGuid(62), Kind = ShapeKind.AxesXYZ, X = 400, Y = 60, W = 250, H = 250, Rotation = -30.0,
        AxisLabelX = "x (m)", AxisLabelY = "y (s)", AxisLabelZ = "z (\u03B8)"
    });
    pg.Texts.Add(new TextElement { Id = DetGuid(63), X = 50, Y = 200, Width = 240, WidthPinned = true, AutoWidth = true, MaxWidth = 600, Rotation = 45, TextColor = "#D97757", Rtf = "Rotated" });
    return WrapPage(pg);
}

static Library MakePensRvLib()
{
    var pg = new NotePage { Id = DetGuid(70), Name = "All 17 Pens" };
    int idx = 0;
    foreach (PenType pt in Enum.GetValues<PenType>())
    {
        var st = new PenStroke
        {
            Id = DetGuid(71 + idx),
            Pen = pt,
            Color = idx % 2 == 0 ? "#141413" : "#D97757",
            Size = 2f + idx * 0.5f,
            Sens = 0.9f,
            Opacity = idx % 3 == 0 ? 0.65f : null,
            Locked = idx % 4 == 0,
            LayerKey = idx % 2,
            PressureCurve = idx % 5 == 0 ? new List<float> { 0f, 0.25f, 0.8f, 1f } : null,
            Points = new List<StrokePoint> { new(idx * 10f, 0f, 0.2f), new(idx * 10f + 50f, 40f, 0.9f) }
        };
        if (pt is PenType.Pencil or PenType.Charcoal or PenType.Airbrush)
        {
            st.Rv = 1;
            st.Seed = 100000 + idx * 777;
            st.ArcStart = 13.375f + idx;
        }
        pg.Strokes.Add(st);
        idx++;
    }
    var lib = WrapPage(pg);
    lib.PenQuality = "High";
    lib.Pens.Add(new PenPreset
    {
        Id = DetGuid(95), Name = "Charcoal Pro", Pen = PenType.Charcoal, Color = "#1E1E1E", Size = 12f,
        Opacity = 0.85f, Stabiliser = 0.35f, PressureResponse = new PressureCurve2 { Out0 = 0.15f, Out100 = 0.95f, Bend = 0.25f }
    });
    return lib;
}

static Library MakePaintLayersPerspectiveLib()
{
    var pg = new NotePage
    {
        Id = DetGuid(100), Name = "Paint + Layers + Perspective",
        HasPaint = true, Paper = "coldpress",
        Grid = GridType.Isometric, GridSpacing = 40, GridColor = "#445566", GridOpacity = 0.6,
        GridAngle = 30, GridPreset = "Custom", GridDivisions = 4, GridWeight = 1.5, GridPortrait = true, GridConfine = true,
        RefFrame = new ViewFrame(10, 20, 1440, 900),
        Perspective = new PerspectiveDef
        {
            HorizonY = 450, RayCount = 32, HorizonAngle = 5.25,
            Vps = new List<CanvasPoint> { new(100, 450), new(1200, 450), new(650, -300) }
        },
        Layers = new List<Layer>
        {
            new() { Key = 0, Name = "", Opacity = 1f },
            new() { Key = 1, Name = "Sketch", Hidden = false, Opacity = 0.7f, Locked = true },
            new() { Key = 2, Name = "Ink", Hidden = true, Opacity = 0.95f }
        },
        ActiveLayer = 1,
        AudioFile = @"C:\temp\audio\take1.m4a", AudioStartTicks = 638500000000000000L
    };
    var lib = WrapPage(pg);
    lib.OilPenSeeded = true;
    lib.EmptyBoxSweepDone = true;
    lib.KeptOffTakes = new List<KeptOffTake> { new() { PageId = pg.Id, File = @"C:\temp\take2.m4a", Announced = true } };
    lib.Recents.Add(new RecentPage { PageId = pg.Id, NotebookName = "Notebook", PageName = pg.Name, OpenedTicks = 638500000000000000L });
    lib.KeyOverrides.Add(new KeyOverride { CommandId = "ToolPen", Key = "P", Mods = "Control" });
    lib.Palettes.Add(new ColorPalette { Id = DetGuid(101), Name = "Warm", Colors = new List<string> { "#D97757", "#FAF9F5" } });
    lib.ColorUses["#D97757"] = 42;
    return lib;
}

static Library MakeExtremeNumbersLib()
{
    var pg = new NotePage
    {
        Id = DetGuid(110), Name = "Extreme finite numbers",
        PageSize = PageSizePreset.Custom, PageWidth = 1_500_000, PageHeight = 800,
        ViewX = -0.0, ViewY = 1e-12, ViewZoom = 1.2345678901234567
    };
    pg.Strokes.Add(new PenStroke
    {
        Id = DetGuid(111), Size = float.Epsilon, Sens = 1e-6f,
        Points = new List<StrokePoint>
        {
            new(-0.0f, 0.0f, 0.0f),
            new(float.MaxValue / 2f, float.MinValue / 2f, 1.0f),
            new(0.1f, 0.2f, 0.300000012f),
            new(1e15f, -1e-15f, 0.5f)
        }
    });
    pg.Shapes.Add(new ShapeElement
    {
        Id = DetGuid(112), Kind = ShapeKind.Rect,
        X = double.Epsilon, Y = -double.Epsilon, W = 1e20, H = 1e-20, Rotation = -359.999999
    });
    return WrapPage(pg);
}

static Library MakeExtensionDataLib()
{
    var ext = () => new Dictionary<string, JsonElement>
    {
        ["futureFlag"] = JsonDocument.Parse("true").RootElement.Clone(),
        ["futureNested"] = JsonDocument.Parse("{\"k\":\"T\u00FCrk\u00E7e <x>\",\"arr\":[1,2.5,null]}").RootElement.Clone()
    };
    var pg = new NotePage { Id = DetGuid(120), Name = "ExtPage", ExtensionData = ext() };
    pg.Strokes.Add(new PenStroke { Id = DetGuid(121), Points = new List<StrokePoint> { new(1, 2, 0.5f) }, ExtensionData = ext() });
    pg.Shapes.Add(new ShapeElement { Id = DetGuid(122), ExtensionData = ext() });
    pg.Texts.Add(new TextElement { Id = DetGuid(123), Rtf = "ext", ExtensionData = ext() });
    pg.Comments.Add(new PageComment { Id = DetGuid(124), Text = "ext", ExtensionData = ext() });
    pg.Layers = new List<Layer> { new() { Key = 0, ExtensionData = ext() } };
    var lib = WrapPage(pg);
    lib.ExtensionData = ext();
    lib.Notebooks[0].ExtensionData = ext();
    lib.Notebooks[0].Sections[0].ExtensionData = ext();
    return lib;
}

static PenStroke MakeHugeStroke(int seed, int pointCount)
{
    var pts = new List<StrokePoint>(pointCount);
    for (int i = 0; i < pointCount; i++)
        pts.Add(new StrokePoint(MathF.Round(i * 1.25f, 2), MathF.Round(MathF.Sin(i * 0.1f) * 500f, 2), 0.55f));
    return new PenStroke { Id = DetGuid(seed), Pen = PenType.Pencil, Rv = 1, Seed = seed, ArcStart = 3.25f, Points = pts };
}

static Library MakeHugeMultiChunkLib()
{
    var pg = new NotePage { Id = DetGuid(130), Name = "Huge Multi-Chunk Page" };
    pg.Strokes.Add(MakeHugeStroke(131, 5000)); // > 200 KB single stroke spanning 4+ 64 KB chunks
    for (int i = 0; i < 8; i++)
        pg.Strokes.Add(MakeHugeStroke(140 + i, 1200)); // > 600 KB total page
    return WrapPage(pg);
}

static Library MakeOversizedStringLib()
{
    var sb = new StringBuilder(110_000);
    sb.Append(@"{\rtf1\ansi ");
    for (int i = 0; i < 2000; i++)
        sb.Append("T\u00FCrk\u00E7e perch\u00E9 <a&b> \"q\" 0123456789 ");
    sb.Append('}');
    var pg = new NotePage { Id = DetGuid(160), Name = "Oversized String (>ChunkSize)" };
    pg.Strokes.Add(new PenStroke { Id = DetGuid(161), Points = new List<StrokePoint> { new(1, 2, 0.5f) } });
    pg.Texts.Add(new TextElement { Id = DetGuid(162), Rtf = sb.ToString() });
    pg.Strokes.Add(new PenStroke { Id = DetGuid(163), Points = new List<StrokePoint> { new(9, 8, 0.7f) } });
    return WrapPage(pg);
}

static Library MakeRichSyncLib()
{
    var pg = new NotePage { Id = DetGuid(200), Name = "Sync Page", HasPaint = true };
    for (int i = 0; i < 4; i++)
        pg.Strokes.Add(new PenStroke
        {
            Id = DetGuid(210 + i), Pen = PenType.Pencil, Rv = 1, Seed = 100 + i, ArcStart = i * 2.5f,
            Points = new List<StrokePoint> { new(i, i * 2, 0.5f), new(i + 10, i * 2 + 10, 0.8f) }
        });
    pg.Shapes.Add(new ShapeElement { Id = DetGuid(220), Kind = ShapeKind.Rect, X = 10, Y = 20, W = 100, H = 80 });
    pg.Texts.Add(new TextElement { Id = DetGuid(230), X = 10, Y = 120, Rtf = "Initial text" });
    pg.Comments.Add(new PageComment { Id = DetGuid(240), Text = "Initial comment" });
    return WrapPage(pg);
}

// ===========================================================================
// --bench: Interleaved 50.86 MB BEFORE vs AFTER comparison
// ===========================================================================
static void RunInterleavedBenchmark(string scratch, JsonSerializerOptions opts)
{
    var lib = new Library();
    int idSeq = 1000;
    for (int n = 0; n < 4; n++)
    {
        var nb = new Notebook { Id = DetGuid(++idSeq), Name = $"Notebook {n + 1} - T\u00FCrk\u00E7e / Italiano" };
        for (int s = 0; s < 4; s++)
        {
            var sec = new Section { Id = DetGuid(++idSeq), Name = $"Section {s + 1}" };
            for (int p = 0; p < 5; p++)
            {
                var pg = new NotePage
                {
                    Id = DetGuid(++idSeq), Name = $"Page {n + 1}.{s + 1}.{p + 1}",
                    Background = p % 2 == 0 ? "#FAF9F5" : "#1C1E26", HasPaint = p == 0
                };
                for (int k = 0; k < 270; k++)
                {
                    var rng = new Random(++idSeq);
                    var pts = new List<StrokePoint>(55);
                    float x = (float)(rng.NextDouble() * 1200.0), y = (float)(rng.NextDouble() * 1800.0);
                    for (int j = 0; j < 55; j++)
                    {
                        x += (float)(rng.NextDouble() * 4.0 - 1.5);
                        y += (float)(rng.NextDouble() * 3.0 - 1.0);
                        pts.Add(new StrokePoint(MathF.Round(x, 2), MathF.Round(y, 2), MathF.Round(0.2f + (float)rng.NextDouble() * 0.7f, 3)));
                    }
                    var st = new PenStroke { Id = DetGuid(idSeq), Pen = (PenType)(idSeq % 17), Points = pts };
                    if (st.Pen is PenType.Pencil or PenType.Charcoal or PenType.Airbrush) { st.Rv = 1; st.Seed = idSeq * 31; st.ArcStart = 5.5f; }
                    pg.Strokes.Add(st);
                }
                for (int t = 0; t < 6; t++)
                    pg.Texts.Add(new TextElement { Id = DetGuid(++idSeq), X = t * 180, Y = t * 120, Rtf = @"{\rtf1 Note " + t + @" \u011F\u00FC\u015Fi\u00F6\u00E7 perch\u00E9}" });
                var tid = DetGuid(++idSeq);
                pg.Shapes.Add(new ShapeElement { Id = tid, Kind = ShapeKind.Table, TRows = 3, TCols = 4, TColW = new() { 150, 150, 150, 150 }, TRowH = new() { 80, 80, 80 }, HeaderRow = true });
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 4; c++)
                        pg.Texts.Add(new TextElement { Id = DetGuid(++idSeq), TableId = tid, TableRow = r, TableCol = c, Rtf = $"Cell {r},{c}" });
                pg.Shapes.Add(new ShapeElement { Id = DetGuid(++idSeq), Kind = ShapeKind.Image, EquationLatex = @"\int_0^\infty e^{-x^2}dx" });
                pg.Comments.Add(new PageComment { Id = DetGuid(++idSeq), Text = "Check step 3" });
                sec.Pages.Add(pg);
            }
            nb.Sections.Add(sec);
        }
        lib.Notebooks.Add(nb);
    }

    LibraryStore.EnableSaving();
    SyncLog.Initialize(lib);
    LibraryStore.Save(lib);
    LibraryStore.Flush();
    long size = new FileInfo(LibraryStore.FilePath).Length;
    Console.WriteLine($"Interleaved 51 MB benchmark ({size / (1024.0 * 1024.0):F2} MB, {size:N0} B)");

    // Build old SyncLog shadow for fair interleaved comparison
    static long OldFnv(string s) { unchecked { long h = (long)14695981039346656037UL; foreach (var c in s) { h ^= c; h *= 1099511628211; } return h; } }
    var oldShadow = new Dictionary<string, long>();
    void OldSyncPass()
    {
        var seen = new HashSet<string>();
        foreach (var nb in lib.Notebooks)
        {
            string nk = $"nb:{nb.Id}"; seen.Add(nk); oldShadow[nk] = OldFnv(JsonSerializer.Serialize(new { nb.Id, nb.Name, nb.Color, nb.CoverEmoji, nb.Folder }, opts));
            foreach (var sec in nb.Sections)
            {
                string sk = $"sec:{sec.Id}"; seen.Add(sk); oldShadow[sk] = OldFnv(JsonSerializer.Serialize(new { sec.Id, sec.Name }, opts));
                foreach (var pg in sec.Pages)
                {
                    string pk = $"pg:{pg.Id}"; seen.Add(pk); oldShadow[pk] = OldFnv(JsonSerializer.Serialize(new { pg.Id, pg.Name, pg.CreatedTicks, pg.Background, pg.Grid, pg.GridSpacing, pg.PenRowVisible, pg.Width, pg.Height, pg.AudioFile, pg.AudioStartTicks }, opts));
                    foreach (var st in pg.Strokes) { string k = $"st:{st.Id}"; seen.Add(k); oldShadow[k] = OldFnv(JsonSerializer.Serialize(st, opts)); }
                    foreach (var sh in pg.Shapes) { string k = $"sh:{sh.Id}"; seen.Add(k); oldShadow[k] = OldFnv(JsonSerializer.Serialize(sh, opts)); }
                    foreach (var tx in pg.Texts) { string k = $"tx:{tx.Id}"; seen.Add(k); oldShadow[k] = OldFnv(JsonSerializer.Serialize(tx, opts)); }
                    foreach (var cm in pg.Comments) { string k = $"cm:{cm.Id}"; seen.Add(k); oldShadow[k] = OldFnv(JsonSerializer.Serialize(cm, opts)); }
                }
            }
        }
        _ = oldShadow.Keys.Where(k => !seen.Contains(k)).ToList();
    }

    // Warmup both paths
    OldSyncPass();
    _ = JsonSerializer.Serialize(lib, opts);
    using (var w = LibraryStore.SerializeForSave(lib)) SyncLog.OnSaved(lib, w.AsReadOnlySequence());

    const int N = 5;
    var oldSerMs = new double[N]; var newSerMs = new double[N];
    var oldSyncMs = new double[N]; var newSyncMs = new double[N];
    var oldSaveMs = new double[N]; var newSaveMs = new double[N];
    var oldAlloc = new long[N]; var newAlloc = new long[N];
    var oldDiskMs = new double[N]; var newDiskMs = new double[N];

    long oldG0 = 0, oldG1 = 0, oldG2 = 0, newG0 = 0, newG1 = 0, newG2 = 0;
    TimeSpan oldPause = TimeSpan.Zero, newPause = TimeSpan.Zero;
    string tmpOld = Path.Combine(scratch, "bench-old.tmp");
    string tmpNew = Path.Combine(scratch, "bench-new.tmp");
    var pg0 = lib.Notebooks[0].Sections[0].Pages[0];

    for (int i = 0; i < N; i++)
    {
        // --- OLD path ---
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        TimeSpan p0 = GC.GetTotalPauseDuration();
        long a0 = GC.GetAllocatedBytesForCurrentThread();

        pg0.Strokes[0].Points[0].X += 0.25f;
        var sw = Stopwatch.StartNew();
        string oldStr = JsonSerializer.Serialize(lib, opts);
        double tSer = sw.Elapsed.TotalMilliseconds;
        OldSyncPass();
        double tSync = sw.Elapsed.TotalMilliseconds - tSer;
        sw.Stop();
        oldAlloc[i] = GC.GetAllocatedBytesForCurrentThread() - a0;
        oldSerMs[i] = tSer; oldSyncMs[i] = tSync; oldSaveMs[i] = tSer + tSync;
        oldG0 += GC.CollectionCount(0) - g0; oldG1 += GC.CollectionCount(1) - g1; oldG2 += GC.CollectionCount(2) - g2;
        oldPause += GC.GetTotalPauseDuration() - p0;

        sw.Restart();
        using (var fs = new FileStream(tmpOld, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var wr = new StreamWriter(fs))
        { wr.Write(oldStr); wr.Flush(); fs.Flush(true); }
        sw.Stop();
        oldDiskMs[i] = sw.Elapsed.TotalMilliseconds;
        oldStr = null!;

        // --- NEW path ---
        GC.Collect(2, GCCollectionMode.Forced, true, true);
        g0 = GC.CollectionCount(0); g1 = GC.CollectionCount(1); g2 = GC.CollectionCount(2);
        p0 = GC.GetTotalPauseDuration();
        a0 = GC.GetAllocatedBytesForCurrentThread();

        pg0.Strokes[0].Points[0].X += 0.25f;
        sw.Restart();
        using var newBytes = LibraryStore.SerializeForSave(lib);
        tSer = sw.Elapsed.TotalMilliseconds;
        SyncLog.OnSaved(lib, newBytes.AsReadOnlySequence());
        tSync = sw.Elapsed.TotalMilliseconds - tSer;
        sw.Stop();
        newAlloc[i] = GC.GetAllocatedBytesForCurrentThread() - a0;
        newSerMs[i] = tSer; newSyncMs[i] = tSync; newSaveMs[i] = tSer + tSync;
        newG0 += GC.CollectionCount(0) - g0; newG1 += GC.CollectionCount(1) - g1; newG2 += GC.CollectionCount(2) - g2;
        newPause += GC.GetTotalPauseDuration() - p0;

        sw.Restart();
        using (var fs = new FileStream(tmpNew, FileMode.Create, FileAccess.Write, FileShare.None, LibraryStore.SaveBytes.ChunkSize))
        { newBytes.WriteTo(fs); fs.Flush(true); }
        sw.Stop();
        newDiskMs[i] = sw.Elapsed.TotalMilliseconds;
    }

    static double Med(double[] a) { Array.Sort(a); return a[a.Length / 2]; }
    static long MedL(long[] a) { Array.Sort(a); return a[a.Length / 2]; }

    Console.WriteLine($"BEFORE (string + old SyncLog): UI Save med={Med(oldSaveMs):F1} ms (Ser={Med(oldSerMs):F1}, SyncLog={Med(oldSyncMs):F1}) | Disk med={Med(oldDiskMs):F1} ms | Alloc={MedL(oldAlloc) / (1024.0 * 1024.0):F1} MB/save | GC(5x)={oldG0}/{oldG1}/{oldG2} | Pause={oldPause.TotalMilliseconds:F1} ms");
    Console.WriteLine($"AFTER  (UTF-8  + fast SyncLog): UI Save med={Med(newSaveMs):F1} ms (Ser={Med(newSerMs):F1}, SyncLog={Med(newSyncMs):F1}) | Disk med={Med(newDiskMs):F1} ms | Alloc={MedL(newAlloc) / (1024.0 * 1024.0):F2} MB/save | GC(5x)={newG0}/{newG1}/{newG2} | Pause={newPause.TotalMilliseconds:F1} ms");
}
