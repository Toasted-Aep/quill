// DATA-SAFETY WAVE A, PROVED - cloud data-safety audit findings 8, 10, 11, 12, 17.
//
// Every decision of the wave is run against the REAL sources (LibraryStore.cs,
// DataSafety.cs, NoteModels.cs, SyncLog.cs, TextFlushPolicy.cs, compiled in -
// nothing is a copy) on files this process creates under %TEMP% and removes.
//
//   1.  FINDING 10  the autosave cap: AutosavePolicy.NextDelay, a 60 s simulation of
//                   continuous work (old rule: no save at all; new rule: a save at
//                   least every 10 s), the "hard kill loses at most 10 s" bound, the
//                   session-end decision table, and the write-in-flight signal the
//                   ShutdownBlockReason hangs on (a real held library.json).
//   2.  FINDING 12  a storage folder that is set but missing / holds no library
//                   fails the load CLOSED and creates nothing; Try again after the
//                   folder returns loads the REAL library byte for byte; the user's
//                   own choice of folder is the only way a fresh library appears.
//   3.  FINDING 8   a parked library.pending.json newer than library.json stops the
//                   load and can be adopted (the replaced file is kept); a session
//                   that did not park a copy never deletes it; one that did, does.
//   4.  FINDING 17  a library.json that cannot be READ is never answered with the
//                   older .bak; one that does not PARSE is, and the user is told;
//                   the same two rules for settings.json, and "Try again" really
//                   re-reads it.
//   5.  FINDING 11  an audio take no page points at is re-attached to its page by
//                   file name, only where it replaces nothing, and no file is ever
//                   deleted. (The recorder stop at close needs a microphone and a
//                   window: NOT reachable from a console, see the pins.)
//   6.  KNOWN-1     read-only: the second trigger on THIS branch.
//   7.  SOURCE PINS they catch deletion, gross edits and some added calls; they do
//                   not prove the wiring. The SCREEN RUN is the wiring gate.
//
// NEGATIVE CONTROLS (see the .csproj): -p:Control=<name> compiles a mutated copy of
// the shipping file with one fix switched off; each must compile and turn red the
// checks it names.
//
// ISOLATION: the store's ANCHOR is redirected into the scratch folder through its
// private test seam before anything is read; the harness ABORTS if the resolved
// anchor is not inside the folder it made, and checks the real
// %LOCALAPPDATA%\Quill\synccursors.json is byte-identical at the end.

using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Quill.Models;
using Quill.Services;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}
void Note(string label, string detail) => log.Add($"NOTE {label}   -- {detail}");

void Report()
{
    foreach (var l in log) Console.WriteLine(l);
    Console.WriteLine();
    Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : failures + " CHECK(S) FAILED");
}

void Run(string name, Action section)
{
    try { section(); }
    catch (Exception ex)
    {
        Check($"section '{name}' ran to completion without an unexpected exception", false,
              ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace?.Split('\n').FirstOrDefault());
    }
}

// ---------------------------------------------------------------------------
// 0. Isolation and helpers.
// ---------------------------------------------------------------------------
string scratch = Path.Combine(Path.GetTempPath(), "quill-data-safety-proof", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);

string localQuill = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill");
string cursorPath = Path.Combine(localQuill, "synccursors.json");
byte[]? cursorsBefore = File.Exists(cursorPath) ? File.ReadAllBytes(cursorPath) : null;

const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;
FieldInfo Field(string n) => typeof(LibraryStore).GetField(n, NS) ?? throw new Exception("LibraryStore has no field " + n);
void SetField(string n, object? v) => Field(n).SetValue(null, v);

string AnchorNow() =>
    (string)(typeof(LibraryStore).GetProperty("AnchorDir", NS) ?? throw new Exception("no AnchorDir")).GetValue(null)!;

/// <summary>Points the store at a scratch anchor (or, for env cases, at a scratch
/// QUILL_DATA_FOLDER) and forgets everything a previous case left behind.</summary>
void ResetStore(string? anchor, string? env = null)
{
    Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", env);
    SetField("_anchorOverride", anchor);
    // The harness clears the settings cache and flags ITSELF: whether the shipping
    // ResetPendingLoad ("Try again") does it is checked by its own scenario (f17), and
    // must not turn every other scenario red when it is switched off.
    SetField("_pending", null);
    SetField("_settings", null);
    SetField("_settingsReadError", null);
    foreach (var flag in new[] { "SettingsUnreadable", "SettingsReadError", "SettingsFromBackup" })
        typeof(LibraryStore).GetProperty(flag)!.GetSetMethod(true)!.Invoke(null, new object[] { false });
    SetField("_savingEnabled", false);
    SetField("_seedAllowedFolder", null);
    SetField("_declinedParked", null);
    SetField("_parkedThisSession", false);
    SetField("_lastWrite", Task.CompletedTask);
    SetField("_writeError", null);
    SetField("_serializeError", null);
    SetField("_writesInFlight", 0);
    SetField("_lastOwnWriteUtc", DateTime.MinValue);
    string a = AnchorNow();
    if (!a.StartsWith(scratch, StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine("ABORT: the store's anchor resolved to " + a + ", not inside " + scratch);
        Environment.Exit(2);
    }
}

(string root, string anchor, string data) Case(string name)
{
    var root = Path.Combine(scratch, name);
    var anchor = Path.Combine(root, "anchor");
    var data = Path.Combine(root, "data");
    Directory.CreateDirectory(anchor);
    return (root, anchor, data);
}

void WriteSettings(string anchor, string? dataFolder) =>
    File.WriteAllText(Path.Combine(anchor, "settings.json"),
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["DataFolder"] = dataFolder, ["ImportedLegacy"] = true }));

Library Lib(string marker, params NotePage[] pages)
{
    var lib = new Library();
    var nb = new Notebook { Name = marker };
    var sec = new Section { Name = "Section" };
    foreach (var p in pages) sec.Pages.Add(p);
    if (pages.Length == 0) sec.Pages.Add(new NotePage { Name = "Page 1" });
    nb.Sections.Add(sec);
    lib.Notebooks.Add(nb);
    return lib;
}

void WriteLib(string path, Library lib)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, JsonSerializer.Serialize(lib));
}

string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
string[] Snapshot(string root) =>
    Directory.Exists(root)
        ? Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f)).OrderBy(x => x, StringComparer.Ordinal).ToArray()
        : Array.Empty<string>();
FileStream Hold(string p) => new(p, FileMode.Open, FileAccess.Read, FileShare.None);
string Marker(Library l) => l.Notebooks.Count > 0 ? l.Notebooks[0].Name : "(no notebooks)";

try
{

// ---------------------------------------------------------------------------
// 1. FINDING 10 - the autosave cap, session end, write in flight.
// ---------------------------------------------------------------------------
Run("f10 policy", () =>
{
    var db = TimeSpan.FromSeconds(1.5);
    TimeSpan S(double s) => TimeSpan.FromSeconds(s);
    Check("f10: a fresh change waits the debounce", AutosavePolicy.NextDelay(db, TimeSpan.Zero) == db);
    Check("f10: 4 s pending, debounce 1.5 s: still the debounce", AutosavePolicy.NextDelay(db, S(4)) == db);
    Check("f10: 9 s pending: only 1 s of the cap is left", AutosavePolicy.NextDelay(db, S(9)) == S(1),
          AutosavePolicy.NextDelay(db, S(9)).ToString());
    Check("f10: 9.9 s pending: 0.1 s left", Math.Abs((AutosavePolicy.NextDelay(db, S(9.9)) - S(0.1)).TotalMilliseconds) < 1);
    Check("f10: 10 s pending: save now (the 1 ms floor, never zero)", AutosavePolicy.NextDelay(db, S(10)) == AutosavePolicy.MinDelay);
    Check("f10: an hour pending (a stalled UI): save now", AutosavePolicy.NextDelay(db, S(3600)) == AutosavePolicy.MinDelay);
    Check("f10: a user debounce of 10 s with 4 s pending: 6 s", AutosavePolicy.NextDelay(S(10), S(4)) == S(6));
    Check("f10: a user debounce of 0.5 s is respected", AutosavePolicy.NextDelay(S(0.5), S(1)) == S(0.5));
    Check("f10: the clock stepping back (negative pending) is treated as zero", AutosavePolicy.NextDelay(db, S(-5)) == db);
    Check("f10: the cap is 10 s", AutosavePolicy.MaxDelay == S(10));

    // 60 s of continuous work, one change per second, millisecond steps.
    (List<int> saves, int maxWaitMs) Simulate(Func<TimeSpan, TimeSpan, TimeSpan> next, int changeEveryMs, int totalMs)
    {
        var saves = new List<int>(); int maxWait = 0;
        int? pendingSince = null; int? deadline = null;
        for (int t = 0; t <= totalMs; t++)
        {
            if (deadline != null && deadline <= t)
            {
                saves.Add(t); maxWait = Math.Max(maxWait, t - pendingSince!.Value);
                pendingSince = null; deadline = null;
            }
            if (t % changeEveryMs == 0)
            {
                pendingSince ??= t;
                deadline = t + (int)next(db, TimeSpan.FromMilliseconds(t - pendingSince.Value)).TotalMilliseconds;
            }
        }
        return (saves, maxWait);
    }
    var oldRule = Simulate((d, _) => d, 1000, 60_000);
    var newRule = Simulate(AutosavePolicy.NextDelay, 1000, 60_000);
    Check("f10: the OLD rule (debounce restarts on every change) saves NOTHING in 60 s of one change a second",
          oldRule.saves.Count == 0, oldRule.saves.Count + " saves");
    Check("f10: the shipping rule saves in the same 60 s", newRule.saves.Count >= 5, string.Join(",", newRule.saves.Select(x => x / 1000.0)));
    Check("f10: ...and no change waits longer than 10 s (+ the 1 s change grid)", newRule.maxWaitMs <= 10_000, newRule.maxWaitMs + " ms");
    // A hard kill at any instant: the last save is at most ~10 s old (the screen plan's claim).
    int worst = 0;
    for (int kill = 10_000; kill <= 60_000; kill += 100)
    {
        int last = newRule.saves.Where(s => s <= kill).DefaultIfEmpty(-1).Max();
        worst = Math.Max(worst, last < 0 ? int.MaxValue : kill - last);
    }
    Check("f10: a hard kill at any instant between 10 s and 60 s of continuous work finds a save at most 10 s old",
          worst <= 10_000, worst + " ms");
    Check("f10: ...and the OLD rule finds none", oldRule.saves.Count == 0);

    Check("f10: WM_QUERYENDSESSION saves the library",
          SessionEnd.Decide(SessionEnd.WM_QUERYENDSESSION, 0) == SessionEndAction.SaveLibrary);
    Check("f10: WM_ENDSESSION with the session ending finishes the session (recording, save)",
          SessionEnd.Decide(SessionEnd.WM_ENDSESSION, 1) == SessionEndAction.EndSession);
    Check("f10: WM_ENDSESSION with the end CANCELLED does nothing",
          SessionEnd.Decide(SessionEnd.WM_ENDSESSION, 0) == SessionEndAction.Ignore);
    Check("f10: WM_CLOSE (0x10) and WM_PAINT (0x0F) are not the hook's business",
          SessionEnd.Decide(0x10, 1) == SessionEndAction.Ignore && SessionEnd.Decide(0x0F, 1) == SessionEndAction.Ignore);
    Check("f10: the message numbers are Windows' own (0x11 and 0x16)",
          SessionEnd.WM_QUERYENDSESSION == 0x11 && SessionEnd.WM_ENDSESSION == 0x16);
});

Run("f10 in flight", () =>
{
    var (root, anchor, data) = Case("f10-inflight");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json");
    WriteLib(libPath, Lib("A"));
    ResetStore(anchor);
    var lib = LibraryStore.Load();
    Check("f10: the case library loads", !LibraryStore.LoadFailed && Marker(lib) == "A", LibraryStore.LoadError ?? "ok");
    LibraryStore.EnableSaving();
    var events = new List<bool>();
    void Handler(bool on) { lock (events) events.Add(on); }
    LibraryStore.WriteInFlightChanged += Handler;
    Check("f10: idle, nothing is in flight", !LibraryStore.WriteInFlight);
    using (var hold = Hold(libPath))
    {
        LibraryStore.Save(lib);
        Check("f10: a save against a held library.json is IN FLIGHT when Save returns", LibraryStore.WriteInFlight);
        Thread.Sleep(350);
        Check("f10: ...and still while the retries run (the shutdown block would still be up)", LibraryStore.WriteInFlight);
        LibraryStore.Flush();
    }
    Check("f10: ...and not once the write is over (parked, but over)", !LibraryStore.WriteInFlight);
    lock (events) Check("f10: the signal went true then false, once each", events.SequenceEqual(new[] { true, false }),
                        string.Join(",", events));
    lock (events) events.Clear();
    LibraryStore.Save(lib);
    LibraryStore.Flush();
    lock (events) Check("f10: an ordinary save raises the same pair", events.SequenceEqual(new[] { true, false }), string.Join(",", events));
    LibraryStore.WriteInFlightChanged -= Handler;
});

// ---------------------------------------------------------------------------
// 2. FINDING 12 - a set storage folder that is missing / empty.
// ---------------------------------------------------------------------------
Run("f12 missing folder", () =>
{
    var (root, anchor, data) = Case("f12-missing");
    WriteSettings(anchor, data);                       // DataFolder is set; the folder does not exist
    ResetStore(anchor);
    string settingsFile = Path.Combine(anchor, "settings.json");
    string settingsHash = Sha(settingsFile);
    var before = Snapshot(root);
    var lib = LibraryStore.Load();
    Check("f12: a set-but-missing storage folder FAILS the load closed", LibraryStore.LoadFailed);
    Check("f12: ...as 'folder not found'", LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.FolderNotFound, LibraryStore.LoadIssue.ToString());
    string err = LibraryStore.LoadError ?? "";
    Check("f12: ...the text names the folder and offers the way out",
          err.Contains(data) && err.Contains("Try again") && err.Contains("choose a different folder"), err.Split('\n')[0]);
    Check("f12: ...Quill did NOT create the folder", !Directory.Exists(data));
    Check("f12: ...and returned an empty placeholder, not a seeded library", lib.Notebooks.Count == 0);
    Check("f12: ...the save gate stays shut", !LibraryStore.SavingEnabled);
    LibraryStore.Save(Lib("MUST-NOT-LAND"));
    LibraryStore.Flush();
    LibraryStore.LogNote("probe: a log line during a failed load must not create the folder");
    Check("f12: ...a Save and a log line while it is failed create nothing", !Directory.Exists(data));
    Check("f12: ...nothing at all appeared under the case root", Snapshot(root).SequenceEqual(before),
          string.Join(",", Snapshot(root).Except(before)));
    Check("f12: ...settings.json is byte-identical", Sha(settingsFile) == settingsHash);

    // the drive comes back with the REAL library
    Directory.CreateDirectory(data);
    string real = Path.Combine(data, "library.json");
    WriteLib(real, Lib("REAL-NOTES"));
    string realHash = Sha(real);
    LibraryStore.ResetPendingLoad();
    var back = LibraryStore.Load();
    Check("f12: Try again after the folder returns loads the REAL library",
          !LibraryStore.LoadFailed && Marker(back) == "REAL-NOTES", LibraryStore.LoadError ?? "ok");
    Check("f12: ...a load writes nothing: library.json is byte-for-byte what it was", Sha(real) == realHash);
    Check("f12: ...and no .bak, .corrupt or pending file appeared", Directory.GetFiles(data).Length == 1,
          string.Join(",", Directory.GetFiles(data).Select(Path.GetFileName)));
});

Run("f12 empty folder", () =>
{
    var (root, anchor, data) = Case("f12-empty");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    ResetStore(anchor);
    var lib = LibraryStore.Load();
    Check("f12: a storage folder that EXISTS but holds no library also fails closed",
          LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.FolderNotFound);
    Check("f12: ...and says there is no library in it", (LibraryStore.LoadError ?? "").Contains("no library in it"),
          (LibraryStore.LoadError ?? "").Split('\n')[0]);
    Check("f12: ...and left the folder empty", Directory.GetFileSystemEntries(data).Length == 0);
    Check("f12: HasLibraryIn says so", !LibraryStore.HasLibraryIn(data));
});

Run("f12 choose", () =>
{
    var (root, anchor, data) = Case("f12-choose");
    WriteSettings(anchor, data);                        // missing
    ResetStore(anchor);
    LibraryStore.Load();
    Check("f12: (setup) the load is failed closed", LibraryStore.LoadFailed);
    string chosen = Path.Combine(root, "chosen-empty");
    Directory.CreateDirectory(chosen);
    Check("f12: the user picks an EMPTY folder: it is accepted", LibraryStore.UseDataFolderAfterFailure(chosen, out var why), why ?? "ok");
    string saved = JsonSerializer.Deserialize<LibraryStore.AppSettings>(File.ReadAllText(Path.Combine(anchor, "settings.json")))!.DataFolder ?? "";
    Check("f12: ...and settings.json now names it", string.Equals(saved, chosen, StringComparison.OrdinalIgnoreCase), saved);
    LibraryStore.ResetPendingLoad();
    var lib = LibraryStore.Load();
    Check("f12: ...Try again then opens a NEW library there, because the user chose it",
          !LibraryStore.LoadFailed && Marker(lib) == "My Notebook", LibraryStore.LoadError ?? Marker(lib));
    Check("f12: ...the library lives in the chosen folder (Dir)", string.Equals(LibraryStore.Dir, chosen, StringComparison.OrdinalIgnoreCase), LibraryStore.Dir);
    Check("f12: ...and the load itself still wrote nothing there", Directory.GetFileSystemEntries(chosen).Length == 0);

    // a different empty folder was NOT chosen: it still fails closed
    ResetStore(anchor);
    string other = Path.Combine(root, "never-chosen");
    Directory.CreateDirectory(other);
    WriteSettings(anchor, other);
    LibraryStore.ResetPendingLoad();
    LibraryStore.Load();
    Check("f12: an empty folder the user did NOT choose still fails closed (the permission is per folder)", LibraryStore.LoadFailed);

    // choosing a folder that already holds a library opens it
    string full = Path.Combine(root, "chosen-full");
    WriteLib(Path.Combine(full, "library.json"), Lib("THE-OTHER-LIBRARY"));
    string fullHash = Sha(Path.Combine(full, "library.json"));
    ResetStore(anchor);
    WriteSettings(anchor, data);
    LibraryStore.ResetPendingLoad();
    LibraryStore.Load();
    Check("f12: HasLibraryIn sees a real library", LibraryStore.HasLibraryIn(full));
    Check("f12: choosing it is accepted", LibraryStore.UseDataFolderAfterFailure(full, out var why2), why2 ?? "ok");
    LibraryStore.ResetPendingLoad();
    var lib2 = LibraryStore.Load();
    Check("f12: ...and opens THAT library, unchanged", !LibraryStore.LoadFailed && Marker(lib2) == "THE-OTHER-LIBRARY" && Sha(Path.Combine(full, "library.json")) == fullHash);
    Check("f12: a blank choice is refused", !LibraryStore.UseDataFolderAfterFailure("  ", out _));
});

Run("f12 first run and env", () =>
{
    var (root, anchor, data) = Case("f12-firstrun");
    WriteSettings(anchor, null);                        // no DataFolder: a genuine first run
    ResetStore(anchor);
    var lib = LibraryStore.Load();
    Check("f12: a genuine first run (no DataFolder in settings) still seeds", !LibraryStore.LoadFailed && Marker(lib) == "My Notebook", LibraryStore.LoadError ?? "ok");

    // QUILL_DATA_FOLDER: Dir ignores settings' DataFolder, but a MISSING one named there still stops the load
    var (root2, _, _) = Case("f12-env");
    string env = Path.Combine(root2, "envdata");
    Directory.CreateDirectory(env);
    File.WriteAllText(Path.Combine(env, "settings.json"),
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["DataFolder"] = Path.Combine(root2, "gone"), ["ImportedLegacy"] = true }));
    ResetStore(null, env);
    LibraryStore.Load();
    Check("f12: under QUILL_DATA_FOLDER a scratch settings.json naming a missing folder fails closed too (the screen run's route)",
          LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.FolderNotFound);
    Check("f12: ...without creating it", !Directory.Exists(Path.Combine(root2, "gone")));
    File.WriteAllText(Path.Combine(env, "settings.json"),
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["DataFolder"] = null, ["ImportedLegacy"] = true }));
    ResetStore(null, env);
    var lib3 = LibraryStore.Load();
    Check("f12: ...and an empty scratch folder with no DataFolder still seeds (every other harness depends on it)",
          !LibraryStore.LoadFailed && Marker(lib3) == "My Notebook");
});

// ---------------------------------------------------------------------------
// 3. FINDING 8 - a parked save.
// ---------------------------------------------------------------------------
Run("f8 pure", () =>
{
    var (root, _, _) = Case("f8-pure");
    string lib = Path.Combine(root, "library.json"), pend = Path.Combine(root, "library.pending.json");
    Check("f8: no pending file: None", ParkedCopy.Inspect(lib, pend).Kind == ParkedCopyKind.None);
    File.WriteAllText(pend, "x");
    Check("f8: pending beside NO library.json: Newer (and says there is no library)",
          ParkedCopy.Inspect(lib, pend) is { Kind: ParkedCopyKind.Newer, LibraryWrittenUtc: null });
    File.WriteAllText(lib, "y");
    var t0 = DateTime.UtcNow.AddHours(-2);
    File.SetLastWriteTimeUtc(lib, t0); File.SetLastWriteTimeUtc(pend, t0.AddMinutes(5));
    Check("f8: pending 5 minutes after library.json: Newer", ParkedCopy.Inspect(lib, pend).Kind == ParkedCopyKind.Newer);
    File.SetLastWriteTimeUtc(pend, t0.AddMinutes(-5));
    Check("f8: pending before library.json: Older", ParkedCopy.Inspect(lib, pend).Kind == ParkedCopyKind.Older);
    File.SetLastWriteTimeUtc(pend, t0);
    Check("f8: the same instant: Older (strictly later is required)", ParkedCopy.Inspect(lib, pend).Kind == ParkedCopyKind.Older);
});

Run("f8 load", () =>
{
    var (root, anchor, data) = Case("f8-load");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), pend = Path.Combine(data, "library.pending.json"), bak = libPath + ".bak";
    WriteLib(libPath, Lib("OLD-LIBRARY"));
    WriteLib(pend, Lib("NEWER-PARKED"));
    WriteLib(bak, Lib("THE-BAK"));
    var t0 = DateTime.UtcNow.AddHours(-2);
    File.SetLastWriteTimeUtc(libPath, t0); File.SetLastWriteTimeUtc(pend, t0.AddMinutes(10));
    string hLib = Sha(libPath), hPend = Sha(pend), hBak = Sha(bak);

    ResetStore(anchor);
    var lib = LibraryStore.Load();
    Check("f8: a parked copy NEWER than library.json stops the load", LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer, LibraryStore.LoadIssue.ToString());
    Check("f8: ...the text names both files", (LibraryStore.LoadError ?? "").Contains("library.pending.json") && (LibraryStore.LoadError ?? "").Contains("library.json"));
    Check("f8: ...a library.json exists to keep", LibraryStore.ParkedCopyHasLibrary);
    Check("f8: ...nothing was written: all three files byte-identical",
          Sha(libPath) == hLib && Sha(pend) == hPend && Sha(bak) == hBak);
    Check("f8: ...the gate is shut", !LibraryStore.SavingEnabled);

    // adopt
    Check("f8: adopting works", LibraryStore.AdoptParkedCopy(out var msg), msg);
    LibraryStore.ResetPendingLoad();
    var adopted = LibraryStore.Load();
    Check("f8: ...then Try again opens the NEWER content", !LibraryStore.LoadFailed && Marker(adopted) == "NEWER-PARKED", LibraryStore.LoadError ?? Marker(adopted));
    Check("f8: ...library.json IS the parked file, byte for byte", Sha(libPath) == hPend);
    var kept = Directory.GetFiles(data, "library.before-adopt-*.json");
    Check("f8: ...the file it replaced is KEPT, byte for byte", kept.Length == 1 && Sha(kept[0]) == hLib, kept.Length + " file(s)");
    Check("f8: ...the pending file is consumed, and library.json.bak was not touched", !File.Exists(pend) && Sha(bak) == hBak);

    // keep library.json
    var (root2, anchor2, data2) = Case("f8-keep");
    Directory.CreateDirectory(data2);
    WriteSettings(anchor2, data2);
    string lib2 = Path.Combine(data2, "library.json"), pend2 = Path.Combine(data2, "library.pending.json");
    WriteLib(lib2, Lib("KEEP-ME")); WriteLib(pend2, Lib("DECLINED-PARKED"));
    File.SetLastWriteTimeUtc(lib2, t0); File.SetLastWriteTimeUtc(pend2, t0.AddMinutes(10));
    string hp2 = Sha(pend2);
    ResetStore(anchor2);
    LibraryStore.Load();
    Check("f8: (setup) stopped on the parked copy", LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer);
    LibraryStore.KeepLibraryOverParkedCopy();
    LibraryStore.ResetPendingLoad();
    var keptLib = LibraryStore.Load();
    Check("f8: 'keep library.json' opens library.json", !LibraryStore.LoadFailed && Marker(keptLib) == "KEEP-ME");
    LibraryStore.EnableSaving();
    LibraryStore.Save(Lib("EDITED-AFTER-KEEP")); LibraryStore.Flush();
    LibraryStore.Save(Lib("EDITED-AGAIN")); LibraryStore.Flush();
    Check("f8: ...two good saves later the declined parked copy is STILL THERE, untouched (a session that did not park it never deletes it)",
          File.Exists(pend2) && Sha(pend2) == hp2);
    ResetStore(anchor2);
    var relaunch = LibraryStore.Load();
    Check("f8: ...and the next launch opens cleanly (library.json is newer now), no question asked",
          !LibraryStore.LoadFailed && Marker(relaunch) == "EDITED-AGAIN", LibraryStore.LoadError ?? Marker(relaunch));
    // a LATER park must not overwrite the declined copy either
    LibraryStore.EnableSaving();
    using (var hold2 = Hold(lib2))
    {
        LibraryStore.Save(Lib("EDIT-WHILE-LOCKED-AGAIN"));
        LibraryStore.Flush();
    }
    var aside = Directory.GetFiles(data2, "library.pending-*.json");
    Check("f8: a new park does not overwrite a declined parked copy from an earlier session: that copy is set aside, byte for byte",
          aside.Length == 1 && Sha(aside[0]) == hp2, aside.Length + " set aside");
    Check("f8: ...and the new parked copy is the one in library.pending.json",
          File.Exists(pend2) && Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(pend2))!) == "EDIT-WHILE-LOCKED-AGAIN");

    // an older parked copy is left alone and does not stop anything
    var (root3, anchor3, data3) = Case("f8-older");
    Directory.CreateDirectory(data3);
    WriteSettings(anchor3, data3);
    string lib3 = Path.Combine(data3, "library.json"), pend3 = Path.Combine(data3, "library.pending.json");
    WriteLib(lib3, Lib("CURRENT")); WriteLib(pend3, Lib("STALE-PARKED"));
    File.SetLastWriteTimeUtc(pend3, t0); File.SetLastWriteTimeUtc(lib3, t0.AddMinutes(10));
    ResetStore(anchor3);
    var l3 = LibraryStore.Load();
    Check("f8: a parked copy OLDER than library.json does not stop the load, and is left on disk",
          !LibraryStore.LoadFailed && Marker(l3) == "CURRENT" && File.Exists(pend3));

    // unreadable parked copy
    var (root4, anchor4, data4) = Case("f8-garbage");
    Directory.CreateDirectory(data4);
    WriteSettings(anchor4, data4);
    string lib4 = Path.Combine(data4, "library.json"), pend4 = Path.Combine(data4, "library.pending.json");
    WriteLib(lib4, Lib("GOOD")); File.WriteAllText(pend4, "this is not json {{{");
    File.SetLastWriteTimeUtc(lib4, t0); File.SetLastWriteTimeUtc(pend4, t0.AddMinutes(10));
    string h4l = Sha(lib4), h4p = Sha(pend4);
    ResetStore(anchor4);
    LibraryStore.Load();
    Check("f8: (setup) an unreadable newer parked copy still stops the load", LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer);
    Check("f8: ...adopting it is REFUSED, with a reason", !LibraryStore.AdoptParkedCopy(out var m4) && m4.Contains("not a readable library"), m4);
    Check("f8: ...and neither file was touched", Sha(lib4) == h4l && Sha(pend4) == h4p && Directory.GetFiles(data4, "library.before-adopt-*").Length == 0);

    // no library.json at all
    var (root5, anchor5, data5) = Case("f8-nolib");
    Directory.CreateDirectory(data5);
    WriteSettings(anchor5, data5);
    string pend5 = Path.Combine(data5, "library.pending.json");
    WriteLib(pend5, Lib("ONLY-COPY"));
    string h5 = Sha(pend5);
    ResetStore(anchor5);
    LibraryStore.Load();
    Check("f8: a parked copy beside NO library.json stops the load, and 'keep' is not offered",
          LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer && !LibraryStore.ParkedCopyHasLibrary);
    Check("f8: ...adopting it makes it library.json", LibraryStore.AdoptParkedCopy(out var m5) && Sha(Path.Combine(data5, "library.json")) == h5, m5);
});

Run("f8 share-read hold", () =>
{
    // The audit's own recipe: hold library.json open with FileShare.Read (what a virus scanner or a
    // sync client typically does: readers allowed, no replace), edit, close.
    var (root, anchor, data) = Case("f8-shareread");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), pend = Path.Combine(data, "library.pending.json");
    WriteLib(libPath, Lib("BEFORE-THE-SCAN"));
    ResetStore(anchor);
    using (var hold = new FileStream(libPath, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        var lib = LibraryStore.Load();
        Check("f8: a FileShare.Read hold does NOT stop a load (readers are allowed)", !LibraryStore.LoadFailed && Marker(lib) == "BEFORE-THE-SCAN", LibraryStore.LoadError ?? "ok");
        LibraryStore.EnableSaving();
        LibraryStore.Save(Lib("EDIT-UNDER-A-READ-HOLD"));
        LibraryStore.Flush();
    }
    Check("f8: ...but the save under it is PARKED (the replace is refused)", File.Exists(pend) && LibraryStore.WriteError != null);
    ResetStore(anchor);
    LibraryStore.Load();
    Check("f8: ...and the next launch is stopped on it, as in the audit's trigger", LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer);
    LibraryStore.AdoptParkedCopy(out _);
    LibraryStore.ResetPendingLoad();
    Check("f8: ...and the edit comes back", Marker(LibraryStore.Load()) == "EDIT-UNDER-A-READ-HOLD");
});

Run("f8 real park", () =>
{
    // The audit's Windows test, run for real: hold library.json, save, release.
    var (root, anchor, data) = Case("f8-realpark");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), pend = Path.Combine(data, "library.pending.json");
    WriteLib(libPath, Lib("BEFORE-THE-LOCK"));
    ResetStore(anchor);
    LibraryStore.Load();
    LibraryStore.EnableSaving();
    using (var hold = Hold(libPath))
    {
        LibraryStore.Save(Lib("EDIT-WHILE-LOCKED"));
        LibraryStore.Flush();
    }
    Check("f8: a save that cannot replace library.json is parked", File.Exists(pend) && LibraryStore.WriteError != null);
    Check("f8: ...and library.json still holds the old library",
          Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(libPath))!) == "BEFORE-THE-LOCK");
    LibraryStore.Save(Lib("EDIT-AFTER-RELEASE")); LibraryStore.Flush();
    Check("f8: THIS session's next good save deletes the copy it parked", !File.Exists(pend) && LibraryStore.WriteError == null);

    // now the audit's trigger: park, END THE SESSION, relaunch
    using (var hold = Hold(libPath))
    {
        LibraryStore.Save(Lib("LAST-EDIT-BEFORE-CLOSE"));
        LibraryStore.Flush();
    }
    Check("f8: (setup) parked again", File.Exists(pend));
    ResetStore(anchor);                                  // the next launch
    LibraryStore.Load();
    Check("f8: the NEXT LAUNCH is stopped, not handed the older library.json",
          LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer);
    Check("f8: ...adopting recovers the last edit", LibraryStore.AdoptParkedCopy(out var m));
    LibraryStore.ResetPendingLoad();
    var back = LibraryStore.Load();
    Check("f8: ...the library that opens is the parked one", !LibraryStore.LoadFailed && Marker(back) == "LAST-EDIT-BEFORE-CLOSE", Marker(back));
});

// ---------------------------------------------------------------------------
// 4. FINDING 17 - a read error is not a parse error.
// ---------------------------------------------------------------------------
Run("f17 library", () =>
{
    var (root, anchor, data) = Case("f17-lib");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), bak = libPath + ".bak";
    WriteLib(libPath, Lib("NEWER-LIBRARY"));
    WriteLib(bak, Lib("OLDER-BAK"));
    string hLib = Sha(libPath), hBak = Sha(bak);
    ResetStore(anchor);
    Library lib;
    using (var hold = Hold(libPath))
        lib = LibraryStore.Load();
    Check("f17: library.json HELD by another program at launch fails the load closed", LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ReadError, LibraryStore.LoadIssue.ToString());
    Check("f17: ...it did NOT hand over the older backup", Marker(lib) != "OLDER-BAK" && lib.Notebooks.Count == 0);
    Check("f17: ...the text says the backup was not used and what to do",
          (LibraryStore.LoadError ?? "").Contains("did NOT open the older backup") && (LibraryStore.LoadError ?? "").Contains("Try again"));
    Check("f17: ...no .corrupt copy was made of a file that is not corrupt", !File.Exists(libPath + ".corrupt"));
    Check("f17: ...both files byte-identical, gate shut", Sha(libPath) == hLib && Sha(bak) == hBak && !LibraryStore.SavingEnabled);
    LibraryStore.ResetPendingLoad();
    var back = LibraryStore.Load();
    Check("f17: released, Try again opens the NEWER library, with no backup notice",
          !LibraryStore.LoadFailed && Marker(back) == "NEWER-LIBRARY" && LibraryStore.LoadNotice == null, LibraryStore.LoadError ?? Marker(back));
    LibraryStore.EnableSaving();
    LibraryStore.Save(back); LibraryStore.Flush();
    LibraryStore.Save(back); LibraryStore.Flush();
    Check("f17: the audit's 'close twice': library.json still holds the newer library, never the older",
          Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(libPath))!) == "NEWER-LIBRARY");
});

Run("f17 backup used", () =>
{
    var (root, anchor, data) = Case("f17-bak");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), bak = libPath + ".bak";
    File.WriteAllText(libPath, "{ this is not json");
    WriteLib(bak, Lib("OLDER-BAK"));
    ResetStore(anchor);
    var lib = LibraryStore.Load();
    Check("f17: a library.json that does NOT PARSE falls back to the backup", !LibraryStore.LoadFailed && Marker(lib) == "OLDER-BAK", LibraryStore.LoadError ?? Marker(lib));
    Check("f17: ...and the user is TOLD, naming the backup", (LibraryStore.LoadNotice ?? "").Contains("library.json.bak"), LibraryStore.LoadNotice ?? "(none)");
    Check("f17: ...the unreadable file was kept as library.json.corrupt", File.Exists(libPath + ".corrupt"));

    File.WriteAllText(libPath, "{}");                    // a stub
    File.Delete(libPath + ".corrupt");
    ResetStore(anchor);
    var lib2 = LibraryStore.Load();
    Check("f17: a stub library.json ({}) falls back to the backup too, with a notice", Marker(lib2) == "OLDER-BAK" && LibraryStore.LoadNotice != null);

    File.Delete(libPath);
    ResetStore(anchor);
    var lib3 = LibraryStore.Load();
    Check("f17: library.json MISSING with a backup beside it opens the backup, with a notice",
          Marker(lib3) == "OLDER-BAK" && (LibraryStore.LoadNotice ?? "").Contains("did not find"), LibraryStore.LoadNotice ?? "(none)");

    File.WriteAllText(libPath, "not json at all");
    File.WriteAllText(bak, "also not json");
    ResetStore(anchor);
    LibraryStore.Load();
    Check("f17: both copies unparseable still fails closed as before", LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.Unreadable);

    WriteLib(bak, Lib("OLDER-BAK"));
    File.WriteAllText(libPath, "not json at all");
    ResetStore(anchor);
    using (var holdBak = Hold(bak))
        LibraryStore.Load();
    Check("f17: library.json does not parse AND its backup cannot be read: fails closed (read error), not a guess",
          LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ReadError, LibraryStore.LoadIssue.ToString());
});

Run("f17 settings", () =>
{
    var (root, anchor, data) = Case("f17-settings");
    Directory.CreateDirectory(data);
    WriteLib(Path.Combine(data, "library.json"), Lib("IN-THE-NEW-FOLDER"));
    string oldFolder = Path.Combine(root, "old-folder");
    Directory.CreateDirectory(oldFolder);
    WriteLib(Path.Combine(oldFolder, "library.json"), Lib("IN-THE-OLD-FOLDER"));
    string sPath = Path.Combine(anchor, "settings.json"), sBak = sPath + ".bak";
    File.WriteAllText(sPath, JsonSerializer.Serialize(new Dictionary<string, object?> { ["DataFolder"] = data, ["ImportedLegacy"] = true }));
    File.WriteAllText(sBak, JsonSerializer.Serialize(new Dictionary<string, object?> { ["DataFolder"] = oldFolder, ["ImportedLegacy"] = true }));
    string hS = Sha(sPath), hB = Sha(sBak);

    ResetStore(anchor);
    string? folderSeen; bool readErr, unreadable; Library lib;
    using (var hold = Hold(sPath))
    {
        folderSeen = LibraryStore.Settings.DataFolder;
        readErr = LibraryStore.SettingsReadError; unreadable = LibraryStore.SettingsUnreadable;
        lib = LibraryStore.Load();
        LibraryStore.SaveSettings();                     // must not write over what it could not read
    }
    Check("f17: settings.json HELD at launch is a READ ERROR, not 'unreadable' and not a first run", readErr && !unreadable);
    Check("f17: ...the older DataFolder in settings.json.bak was NOT adopted", folderSeen == null, folderSeen ?? "null");
    Check("f17: ...the load fails closed with the settings read error",
          LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.SettingsReadError && lib.Notebooks.Count == 0, LibraryStore.LoadIssue.ToString());
    Check("f17: ...SaveSettings wrote nothing", Sha(sPath) == hS && Sha(sBak) == hB);
    LibraryStore.ResetPendingLoad();
    var back = LibraryStore.Load();
    Check("f17: released, Try again REALLY re-reads settings.json (the cache is forgotten) and opens the NEW folder",
          !LibraryStore.LoadFailed && Marker(back) == "IN-THE-NEW-FOLDER" && !LibraryStore.SettingsReadError, LibraryStore.LoadError ?? Marker(back));

    // settings.json does not parse, its backup does: used, and said
    File.WriteAllText(sPath, "{{ not json");
    ResetStore(anchor);
    var l2 = LibraryStore.Load();
    Check("f17: a settings.json that does NOT PARSE falls back to its backup (the OLD folder)", !LibraryStore.LoadFailed && Marker(l2) == "IN-THE-OLD-FOLDER" && LibraryStore.SettingsFromBackup);
    Check("f17: ...and the user is told", (LibraryStore.LoadNotice ?? "").Contains("settings.json.bak"), LibraryStore.LoadNotice ?? "(none)");

    // neither parses
    File.WriteAllText(sBak, "also {{ not json");
    ResetStore(anchor);
    LibraryStore.Load();
    Check("f17: neither settings file parses: still the existing 'unreadable' stop", LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.SettingsUnreadable);
});

// ---------------------------------------------------------------------------
// 5. FINDING 11 - orphaned audio takes.
// ---------------------------------------------------------------------------
Run("f11 adoption", () =>
{
    var (root, _, _) = Case("f11");
    string audio = Path.Combine(root, "audio");
    Directory.CreateDirectory(audio);
    var p1 = new NotePage { Name = "P1 plain take" };
    var p2 = new NotePage { Name = "P2 take2 wins" };
    var p3 = new NotePage { Name = "P3 has a recording" };
    var p4 = new NotePage { Name = "P4 zero-length" };
    var p5 = new NotePage { Name = "P5 dangling pointer" };
    var p6 = new NotePage { Name = "P6 stale ticks" };
    string stamp = "20261014-101500-123";
    void Take(string name, string content = "audio") => File.WriteAllText(Path.Combine(audio, name), content);
    Take($"{p1.Id}.m4a");
    Take($"{p2.Id}.m4a"); Take($"{p2.Id}-take2.m4a"); Take($"{p2.Id}-take10.m4a");
    Take($"{p3.Id}.m4a"); Take($"{p3.Id}-take2.m4a");
    p3.AudioFile = Path.Combine(audio, $"{p3.Id}.m4a"); p3.AudioStartTicks = 12345;
    Take($"{p4.Id}.m4a", "");
    p5.AudioFile = Path.Combine(root, "elsewhere", "gone.m4a"); Take($"{p5.Id}.m4a");
    Take($"{p6.Id}-take{stamp}.m4a"); p6.AudioStartTicks = 777;
    Take($"{Guid.NewGuid()}.m4a");                       // a page nobody has
    Take("notes.m4a"); Take($"{p1.Id}.mp3");              // not takes
    var lib = Lib("AUDIO", p1, p2, p3, p4, p5, p6);
    var filesBefore = Directory.GetFiles(audio).Select(f => (Path.GetFileName(f), Sha(f))).OrderBy(x => x.Item1).ToList();

    var r = AudioTakeAdoption.Adopt(lib, audio);
    Check("f11: a page with no recording gets its {id}.m4a take back", p1.AudioFile == Path.Combine(audio, $"{p1.Id}.m4a"), p1.AudioFile ?? "null");
    Check("f11: ...with no ink-sync tick (unknown, not guessed)", p1.AudioStartTicks == 0);
    Check("f11: among several takes the highest-numbered wins (take10 over take2 over the plain name)", p2.AudioFile == Path.Combine(audio, $"{p2.Id}-take10.m4a"), p2.AudioFile ?? "null");
    Check("f11: a page that already has a working recording is NOT switched", p3.AudioFile == Path.Combine(audio, $"{p3.Id}.m4a") && p3.AudioStartTicks == 12345);
    Check("f11: ...the newer unattached take is REPORTED, not attached",
          r.Unattached.Count == 1 && Path.GetFileName(r.Unattached[0].FilePath) == $"{p3.Id}-take2.m4a", r.Unattached.Count + " reported");
    Check("f11: a zero-length placeholder is not adopted", p4.AudioFile == null);
    Check("f11: a dangling pointer is replaced by the take that exists", p5.AudioFile == Path.Combine(audio, $"{p5.Id}.m4a"));
    Check("f11: the timestamped fallback name is a take too", p6.AudioFile == Path.Combine(audio, $"{p6.Id}-take{stamp}.m4a") && p6.AudioStartTicks == 0);
    Check("f11: exactly the four pages that needed it were adopted (P1, P2, P5, P6)", r.Adopted.Count == 4, r.Adopted.Count.ToString());
    var filesAfter = Directory.GetFiles(audio).Select(f => (Path.GetFileName(f), Sha(f))).OrderBy(x => x.Item1).ToList();
    Check("f11: NO audio file was deleted, renamed or changed (names and bytes identical)", filesBefore.SequenceEqual(filesAfter), filesBefore.Count + " files");
    var r2 = AudioTakeAdoption.Adopt(lib, audio);
    Check("f11: adopting again changes nothing", r2.Adopted.Count == 0);
    Check("f11: a missing audio folder is not an error", AudioTakeAdoption.Adopt(lib, Path.Combine(root, "no-such")).Adopted.Count == 0);
    Check("f11: a name that is not a take does not parse", !AudioTakeAdoption.TryParseTake("notes.m4a", out _, out _) &&
          !AudioTakeAdoption.TryParseTake($"{p1.Id}-takeX.m4a", out _, out _));
    Check("f11: take order is plain < take2 < take10 < timestamped",
          AudioTakeAdoption.TryParseTake($"{p1.Id}.m4a", out _, out var o1) && AudioTakeAdoption.TryParseTake($"{p1.Id}-take2.m4a", out _, out var o2) &&
          AudioTakeAdoption.TryParseTake($"{p1.Id}-take10.m4a", out _, out var o3) && AudioTakeAdoption.TryParseTake($"{p1.Id}-take{stamp}.m4a", out _, out var o4) &&
          o1.CompareTo(o2) < 0 && o2.CompareTo(o3) < 0 && o3.CompareTo(o4) < 0);
});

Run("f11 load", () =>
{
    var (root, anchor, data) = Case("f11-load");
    Directory.CreateDirectory(Path.Combine(data, "audio"));
    WriteSettings(anchor, data);
    var page = new NotePage { Name = "Lecture page" };
    var lib = Lib("RECORDED", page);
    WriteLib(Path.Combine(data, "library.json"), lib);
    string take = Path.Combine(data, "audio", $"{page.Id}.m4a");
    File.WriteAllText(take, "finalised-or-not, it is audio");
    string takeHash = Sha(take);
    ResetStore(anchor);
    var loaded = LibraryStore.Load();
    var lp = loaded.Notebooks[0].Sections[0].Pages[0];
    Check("f11: Load re-attaches the take that nothing pointed at", !LibraryStore.LoadFailed && lp.AudioFile == take, lp.AudioFile ?? "null");
    Check("f11: ...says it did (the window saves the change)", LibraryStore.PendingImportSave && LibraryStore.RecoveredTakes?.Adopted.Count == 1);
    LibraryStore.EnableSaving();
    LibraryStore.Save(loaded); LibraryStore.Flush();
    ResetStore(anchor);
    var again = LibraryStore.Load();
    Check("f11: ...and once saved the link survives a restart without adopting again",
          again.Notebooks[0].Sections[0].Pages[0].AudioFile == take && LibraryStore.RecoveredTakes?.Adopted.Count == 0 && !LibraryStore.PendingImportSave);
    Check("f11: the audio file is untouched", File.Exists(take) && Sha(take) == takeHash);
});

// ---------------------------------------------------------------------------
// 6. KNOWN-1, second trigger - read-only, nothing added.
// ---------------------------------------------------------------------------
Run("known1", () =>
{
    string? FindRoot(string? from)
    {
        while (from != null && !File.Exists(Path.Combine(from, "Quill.sln"))) from = Path.GetDirectoryName(from);
        return from;
    }
    string? root = FindRoot(AppContext.BaseDirectory) ?? FindRoot(Directory.GetCurrentDirectory());
    if (root == null) { Note("KNOWN-1", "Quill.sln not found; skipped"); return; }
    bool present = Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
        .Any(f => { var t = File.ReadAllText(f); return t.Contains("StoredToRestore") || t.Contains("StoredIsWhatTheBoxShows"); });
    Note("KNOWN-1 second trigger",
         present ? "the screen-defects fix IS on this branch; prove it separately"
                 : "TextFlushPolicy.StoredToRestore / StoredIsWhatTheBoxShows are NOT on this branch; nothing is added here");
    // The audit's trigger on THIS branch's engine: type a sentence, autosave stores it, backspace to the
    // text as the box was built, close focused. The baseline stays the as-built document.
    string asBuilt = "{\\rtf1 hello\\par}", typed = "{\\rtf1 hello world\\par}";
    bool writes = TextFlushPolicy.ShouldWriteBack(stored: typed, reached: true, touched: false, documentWhenReached: asBuilt, live: asBuilt);
    Note("KNOWN-1 on this branch's engine",
         $"stored = typed text, box shows the as-built text again, ShouldWriteBack = {writes} " +
         (writes ? "(the deletion is saved)" : "(the deletion is NOT saved: the trigger is real here and is the screen-defects branch's to close)"));
});

// ---------------------------------------------------------------------------
// 7. SOURCE PINS. They catch deletion, gross edits and some added calls; they do
//    NOT prove the wiring - the screen run does.
// ---------------------------------------------------------------------------
Run("pins", () =>
{
    string? FindRoot(string? from)
    {
        while (from != null && !File.Exists(Path.Combine(from, "Quill.sln"))) from = Path.GetDirectoryName(from);
        return from;
    }
    string? root = FindRoot(AppContext.BaseDirectory) ?? FindRoot(Directory.GetCurrentDirectory());
    if (root == null) { Note("source pins", "Quill.sln not found above the output folder; pins skipped"); return; }
    string Src(params string[] rel) => File.ReadAllText(Path.Combine(new[] { root }.Concat(rel).ToArray())).Replace("\r\n", "\n");
    string main = Src("src", "Quill", "MainWindow.xaml.cs");
    string xaml = Src("src", "Quill", "MainWindow.xaml");
    string hook = Src("src", "Quill", "Helpers", "SessionEndHook.cs");
    string store = Src("src", "Quill", "Services", "LibraryStore.cs");
    string safety = Src("src", "Quill", "Services", "DataSafety.cs");

    // finding 10
    Check("pin f10: ScheduleSave asks AutosavePolicy.NextDelay and keeps the oldest pending change",
          main.Contains("AutosavePolicy.NextDelay(") && main.Contains("_pendingSinceTs ??= now;"));
    Check("pin f10: ...SaveNow clears it only after LibraryStore.Save(_library)",
          main.Contains("LibraryStore.Save(_library);\n        _pendingSinceTs = null;"));
    Check("pin f10: the subclass forwards to DefSubclassProc (so another hook still sees the messages)",
          hook.Contains("return DefSubclassProc(hWnd, msg, wParam, lParam);") && hook.Contains("SetWindowSubclass(hwnd, _proc,"));
    Check("pin f10: the window hands both messages to SessionEnd.Decide",
          main.Contains("SessionEnd.Decide(message, wParam)") && main.Contains("new SessionEndHook("));
    Check("pin f10: ShutdownBlockReason is created in exactly one place, and only for LibraryStore.WriteInFlight",
          hook.Split("ShutdownBlockReasonCreate(").Length == 3 /* declaration + one call */ && !main.Contains("ShutdownBlockReasonCreate(") &&
          main.Contains("_sessionEnd?.SetBlocked(() => LibraryStore.WriteInFlight)"));
    Check("pin f10: LibraryStore raises the in-flight signal from Save and drops it in a finally",
          store.Contains("Interlocked.Increment(ref _writesInFlight) == 1") && store.Contains("finally { if (Interlocked.Decrement(ref _writesInFlight) == 0)"));
    Check("pin f10: the paint store is not touched by the session-end path (library save only)",
          !hook.Contains("FlushPaint") && !(main.Substring(main.IndexOf("private void OnSessionEndMessage"), 1400)).Contains("FlushPaint"));

    // finding 11
    int c = main.IndexOf("CommitRecordingForShutdown(4000);", StringComparison.Ordinal);
    int s = main.IndexOf("SaveNow(releasing: true);", Math.Max(c, 0), StringComparison.Ordinal);
    Check("pin f11: the Closed handler commits the recording BEFORE the close save, in the same handler",
          c > 0 && s > c && !main.Substring(c, s - c).Contains("Closed +="), $"commit at {c}, save at {s}");
    Check("pin f11: the stop is bounded, runs off the UI thread, and does not commit a take that did not stop",
          main.Contains("Task.Run(() => _audioRecorder.StopRecordingAsync())") && main.Contains("if (!stop.Wait(timeoutMs))"));
    Check("pin f11: Load re-attaches orphaned takes and only for a real (non-seeded) library",
          store.Contains("AudioTakeAdoption.Adopt(lib, Path.Combine(Dir, \"audio\"))") && store.Contains("if (!seeded)"));
    string adoptCode = safety.Substring(safety.IndexOf("public static class AudioTakeAdoption", StringComparison.Ordinal));
    Check("pin f11: the adoption code (AudioTakeAdoption) can delete, move, copy or rewrite NOTHING",
          adoptCode.Contains("Directory.GetFiles(audioDir") &&
          !adoptCode.Contains(".Delete(") && !adoptCode.Contains("File.Move") && !adoptCode.Contains("File.Copy") &&
          !adoptCode.Contains("File.Replace") && !adoptCode.Contains("WriteAll") && !adoptCode.Contains("FileMode.Create") &&
          !adoptCode.Contains("FileStream"));
    Check("pin f11: an adopted take is not given a made-up ink-sync tick",
          main.Contains("Surface.RecordingStartTicks = _curPage.AudioStartTicks != 0 ? _curPage.AudioStartTicks : null;"));

    // finding 12
    Check("pin f12: Load checks the folder before it reads, migrates or creates anything",
          store.IndexOf("var folderStop = CheckConfiguredFolder();", StringComparison.Ordinal) > 0 &&
          store.IndexOf("var folderStop = CheckConfiguredFolder();", StringComparison.Ordinal) < store.IndexOf("MigrateFromLegacyIfNeeded();\n            bool anySource", StringComparison.Ordinal));
    Check("pin f12: LogProblem never creates a directory for a failed load", store.Contains("if (LoadFailed) return;\n        try\n        {\n            Directory.CreateDirectory(Dir);"));
    Check("pin f12: the veil offers 'Choose folder', and the window asks before creating a library in an empty folder",
          xaml.Contains("x:Name=\"LoadChooseBtn\"") &&
          main.IndexOf("LibraryStore.HasLibraryIn(folder)", StringComparison.Ordinal) > 0 &&
          main.IndexOf("LibraryStore.HasLibraryIn(folder)", StringComparison.Ordinal) < main.IndexOf("LibraryStore.UseDataFolderAfterFailure(folder", StringComparison.Ordinal));

    // finding 8
    Check("pin f8: a good save deletes a parked copy only when THIS session parked it",
          store.Contains("if (_parkedThisSession)\n                    {\n                        foreach (var stale in new[] { PendingPath"));
    Check("pin f8: the veil offers both choices and each calls the store",
          xaml.Contains("x:Name=\"LoadAdoptBtn\"") && xaml.Contains("x:Name=\"LoadKeepBtn\"") &&
          main.Contains("LibraryStore.AdoptParkedCopy(out var why)") && main.Contains("LibraryStore.KeepLibraryOverParkedCopy();"));

    // finding 17
    Check("pin f17: Try again forgets the cached settings (ResetPendingLoad) before reloading",
          main.Contains("LibraryStore.ResetPendingLoad();   // really re-read the disk"));
    Check("pin f17: the veil's new buttons may take focus before the library is ready",
          main.Contains("ReferenceEquals(f, LoadChooseBtn)") && main.Contains("ReferenceEquals(f, LoadAdoptBtn)") && main.Contains("ReferenceEquals(f, LoadKeepBtn)"));
    Check("pin f17: the window shows the backup notice in a dialog", main.Contains("_ = ShowLoadNoticeAsync(notice);"));
});

}
finally
{
    Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", null);
    byte[]? cursorsAfter = File.Exists(cursorPath) ? File.ReadAllBytes(cursorPath) : null;
    bool same = (cursorsBefore == null && cursorsAfter == null) ||
                (cursorsBefore != null && cursorsAfter != null && cursorsBefore.SequenceEqual(cursorsAfter));
    Check("the real %LOCALAPPDATA%\\Quill\\synccursors.json was not touched by this run", same);
    try { Directory.Delete(scratch, true); } catch { }
    Check("the scratch folder was removed", !Directory.Exists(scratch));
}

Report();
return failures == 0 ? 0 : 1;
