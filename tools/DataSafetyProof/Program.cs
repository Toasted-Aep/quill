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
//                   file name, ONLY to a page that names no recording at all; a page whose
//                   absolute path is gone (a moved data folder) is re-pointed at the same
//                   file name in this audio folder with its start tick kept; anything else
//                   is left untouched and logged; no file is ever deleted. (The recorder
//                   stop at close needs a microphone and a window: NOT reachable from a
//                   console, see the pins.)
//   6.  KNOWN-1     read-only: the second trigger on THIS branch.
//   ROUND 2 (the review of round 1): K1-K3 and a moved data folder (real ticks), K4 an
//                   unreadable parked copy beside no library.json, K6 a folder that holds
//                   only snapshots, K7/K8 two wrong-failure messages, the ShutdownBlockReason
//                   state (fakes that fail, two threads, the real API), the session-end
//                   pins, and the write queue (one in flight + the latest snapshot).
//   ROUND 3 (the fix-round review's minors): K28 (a readable parked copy beside no
//                   library.json writes nothing at the stop, byte-compared; the repair is noted
//                   when the chosen copy is really loaded), the block-reason marshalling
//                   (UiThreadCall.Dispatch with a fake dispatcher, then the whole chain on a real
//                   window read back with ShutdownBlockReasonQuery), the real SessionEndHook's
//                   thread guard on a window the harness owns, and the veil's title / hint /
//                   buttons (LibraryStore.VeilFor) and the Re-linked / Recovered status
//                   (AudioTakeAdoption.Announce) driven over every load-stop state.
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
using Quill.Tools;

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
    SetField("_pendingJson", null);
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

    // Speed round 2, step 1 (F5; owner ruling 2026-11-30): quiet-moment wait under the 10 s cap.
    TimeSpan Ms(long ms) => TimeSpan.FromMilliseconds(ms);
    Check("f5: QuietWindow is 600 ms and MaxDelay stays 10 s",
          AutosavePolicy.QuietWindow == Ms(600) && AutosavePolicy.MaxDelay == S(10));

    AutosavePolicy.ClearInput();
    Check("f5 input: ClearInput resets LastInputMs to null", AutosavePolicy.LastInputMs == null);
    AutosavePolicy.NoteInputAt(0);
    Check("f5 input: NoteInputAt(0) stores 0 and is distinct from null", AutosavePolicy.LastInputMs == 0);
    AutosavePolicy.NoteInputAt(4321);
    Check("f5 input: NoteInputAt stores exact millisecond timestamp", AutosavePolicy.LastInputMs == 4321);
    AutosavePolicy.NoteInputAt(-25);
    Check("f5 input: negative timestamp clamps to 0", AutosavePolicy.LastInputMs == 0);
    AutosavePolicy.NoteInput();
    long? recordedReal = AutosavePolicy.LastInputMs;
    Check("f5 input: NoteInput() records non-negative monotonic clock", recordedReal is >= 0);
    // Warm up JIT, then verify zero heap allocation over 10,000 NoteInput() calls.
    for (int i = 0; i < 64; i++) AutosavePolicy.NoteInput();
    long allocBefore = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 10_000; i++) AutosavePolicy.NoteInput();
    long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
    Check("f5 input: 10,000 NoteInput() calls allocate 0 bytes on the thread", allocDelta == 0, allocDelta + " B");
    AutosavePolicy.ClearInput();

    // Direct QuietDelay boundary checks (fake clock).
    Check("f5 quiet: no input and debounce elapsed -> save now (0)",
          AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
    Check("f5 quiet: input 600 ms ago (exact quiet boundary) -> save now (0)",
          AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 900, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
    Check("f5 quiet: input 2500 ms ago -> save now (0)",
          AutosavePolicy.QuietDelay(nowMs: 4000, lastInputMs: 1500, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
    Check("f5 active: input 0 ms ago waits full 600 ms",
          AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1500, firstUnsavedMs: 0, debounceMs: 1500) == Ms(600));
    Check("f5 active: input 1 ms ago waits 599 ms",
          AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1499, firstUnsavedMs: 0, debounceMs: 1500) == Ms(599));
    Check("f5 active: input 250 ms ago waits 350 ms",
          AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1250, firstUnsavedMs: 0, debounceMs: 1500) == Ms(350));
    Check("f5 active: input 599 ms ago waits 1 ms",
          AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 901, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1));
    Check("f5 active: future-skewed input clamps to 600 ms wait",
          AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1800, firstUnsavedMs: 0, debounceMs: 1500) == Ms(600));

    // Never earlier than the debounce (unless capped by MaxDelay).
    Check("f5 debounce: at 0 ms with 1500 ms debounce and no input -> waits 1500 ms",
          AutosavePolicy.QuietDelay(nowMs: 0, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1500));
    Check("f5 debounce: at 800 ms with 1500 ms debounce and quiet input -> waits 700 ms (never earlier than debounce)",
          AutosavePolicy.QuietDelay(nowMs: 800, lastInputMs: 0, firstUnsavedMs: 0, debounceMs: 1500) == Ms(700));
    Check("f5 debounce: at 1499 ms with 1500 ms debounce -> waits 1 ms",
          AutosavePolicy.QuietDelay(nowMs: 1499, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1));
    Check("f5 debounce: respects lastChangeMs for a later edit's debounce",
          AutosavePolicy.QuietDelay(nowMs: 2500, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 2000) == Ms(1000));
    Check("f5 debounce vs quiet: takes the longer of remaining debounce (1000 ms) and remaining quiet (400 ms)",
          AutosavePolicy.QuietDelay(nowMs: 2500, lastInputMs: 2300, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 2000) == Ms(1000));
    Check("f5 debounce vs quiet: takes the longer of remaining debounce (100 ms) and remaining quiet (500 ms)",
          AutosavePolicy.QuietDelay(nowMs: 3400, lastInputMs: 3300, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 2000) == Ms(500));

    // Never later than the 10 s cap from firstUnsavedMs.
    Check("f5 cap: at 9700 ms with input at 9650 ms (quiet wants 550 ms, cap has 300 ms left) -> clamped to 300 ms",
          AutosavePolicy.QuietDelay(nowMs: 9700, lastInputMs: 9650, firstUnsavedMs: 0, debounceMs: 1500) == Ms(300));
    Check("f5 cap: at 9999 ms with active input -> clamped to 1 ms",
          AutosavePolicy.QuietDelay(nowMs: 9999, lastInputMs: 9999, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1));
    Check("f5 cap: at 10000 ms (exact cap) with active input right now -> save now (0)",
          AutosavePolicy.QuietDelay(nowMs: 10_000, lastInputMs: 10_000, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
    Check("f5 cap: past cap (15000 ms) with active input -> save now (0)",
          AutosavePolicy.QuietDelay(nowMs: 15_000, lastInputMs: 15_000, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
    Check("f5 cap: cap counts from firstUnsavedMs (0), clamping a later edit's debounce (lastChangeMs 9500) to 300 ms at 9700",
          AutosavePolicy.QuietDelay(nowMs: 9700, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 9500) == Ms(300));

    // Fake-clock state-machine simulation of ScheduleSave + OnSaveTimerTick + NoteInput (no timer restart on NoteInput).
    (List<long> saves, long maxWaitMs, long maxUnsavedAgeMs, long minSinceLastChangeMs) SimQuiet(
        long totalMs, long debounceMs, Func<long, bool> isEditAt, Func<long, bool> isInputAt)
    {
        var saves = new List<long>();
        long maxWait = 0, maxUnsavedAge = 0, minAfterChange = long.MaxValue;
        long? pendingSince = null, lastChange = null, lastInput = null, due = null;
        for (long t = 0; t <= totalMs; t++)
        {
            if (isInputAt(t)) lastInput = t;   // NoteInput: records time only, never touches due
            if (due != null && t >= due.Value)
            {
                due = null;
                var wait = AutosavePolicy.QuietDelay(t, lastInput, pendingSince!.Value, debounceMs, lastChange);
                if (wait > TimeSpan.Zero)
                {
                    due = t + (long)wait.TotalMilliseconds;
                }
                else
                {
                    saves.Add(t);
                    maxWait = Math.Max(maxWait, t - pendingSince.Value);
                    minAfterChange = Math.Min(minAfterChange, t - lastChange!.Value);
                    pendingSince = null;
                    lastChange = null;
                }
            }
            if (isEditAt(t))
            {
                pendingSince ??= t;
                lastChange = t;
                var next = AutosavePolicy.NextDelay(TimeSpan.FromMilliseconds(debounceMs), TimeSpan.FromMilliseconds(t - pendingSince.Value));
                due = t + (long)next.TotalMilliseconds;
            }
            if (pendingSince != null)
                maxUnsavedAge = Math.Max(maxUnsavedAge, t - pendingSince.Value);
        }
        return (saves, maxWait, maxUnsavedAge, minAfterChange);
    }

    // S1: stroke at t=0, user pans every 16 ms from 900..2212 (82 deltas), then stops -> saves 600 ms after last pan delta (2812), never mid-pan.
    var s1 = SimQuiet(5_000, 1500, t => t == 0, t => t == 0 || (t >= 900 && t <= 2212 && (t - 900) % 16 == 0));
    Check("f5 sim (pan across tick): waits out pan 900..2212 and saves once at 2812 (600 ms after last delta)",
          s1.saves.SequenceEqual(new[] { 2812L }), string.Join(",", s1.saves));

    // S2a: input during the quiet wait pushes the save back across multiple ticks, then saves 600 ms after last input.
    var s2a = SimQuiet(7_000, 1500, t => t == 0, t => t >= 1200 && t <= 4000 && (t - 1200) % 400 == 0);
    Check("f5 sim (pushed back repeatedly): input every 400 ms from 1200..4000 pushes save to 4600",
          s2a.saves.SequenceEqual(new[] { 4600L }), string.Join(",", s2a.saves));

    // S2b: continuous input every 50 ms with no 600 ms gap ever -> pushed back up to, and NEVER past, the 10 s cap.
    var s2b = SimQuiet(15_000, 1500, t => t == 0, t => t % 50 == 0);
    Check("f5 sim (continuous input hits cap): saves at exact 10,000 ms, never past the cap",
          s2b.saves.SequenceEqual(new[] { 10_000L }), string.Join(",", s2b.saves));

    // S3: 60 s of edits every 900 ms + pointer moves every 8 ms -> unsaved work is NEVER older than 10,000 ms at any millisecond.
    var s3 = SimQuiet(60_000, 1500, t => t % 900 == 0, t => t % 8 == 0);
    var s3Grid = SimQuiet(60_000, 1500, t => t % 1000 == 0, t => t % 8 == 0);
    Check("f5 sim (60 s heavy inking + panning): >= 5 saves on 900 ms edits (6 on 1 s edits), max wait <= 10,000 ms, unsaved work age <= 10,000 ms at every instant",
          s3.saves.Count >= 5 && s3.maxWaitMs <= 10_000 && s3.maxUnsavedAgeMs <= 10_000 &&
          s3Grid.saves.SequenceEqual(new[] { 10_000L, 20_000L, 30_000L, 40_000L, 50_000L, 60_000L }) && s3Grid.maxUnsavedAgeMs <= 10_000,
          $"saves900={s3.saves.Count} maxWait={s3.maxWaitMs} maxUnsavedAge={s3.maxUnsavedAgeMs}");

    // S4: pan/wheel input alone with no edit schedules nothing and saves nothing.
    var s4 = SimQuiet(30_000, 1500, _ => false, t => t % 8 == 0);
    Check("f5 sim (pan only, no edit): 0 saves over 30 s", s4.saves.Count == 0);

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
    // Round 4c: the writer thread may raise the closing "false" a moment after Flush returns; on a busy PC
    // (other builds running) the unguarded read saw only "true". Wait up to 3 s for the pair; the ORDER is what is proved.
    for (int waited = 0; waited < 300; waited++)
    {
        lock (events) { if (events.Count >= 2) break; }
        Thread.Sleep(10);
    }
    lock (events) Check("f10: an ordinary save raises the same pair", events.SequenceEqual(new[] { true, false }), string.Join(",", events));
    LibraryStore.WriteInFlightChanged -= Handler;
});

Run("f10 block state", () =>
{
    // The state behind the ShutdownBlockReason (round 2, reviewer minor 3): it changes only when the Win32
    // call SUCCEEDED, a failed call is retried, and a call from the wrong thread is refused.
    int creates = 0, destroys = 0; bool createOk = true, destroyOk = true, own = true;
    var st = new ShutdownBlockState(() => { creates++; return createOk; }, () => { destroys++; return destroyOk; }, () => own);
    Check("f10 block: nothing is registered at the start", !st.Blocked);
    Check("f10 block: a write in flight registers the reason", st.Reconcile(() => true) && st.Blocked && creates == 1);
    Check("f10 block: asking again while it is registered makes no second call", st.Reconcile(() => true) && creates == 1);
    destroyOk = false;                                  // Windows refuses the Destroy (ERROR_ACCESS_DENIED)
    bool r1 = st.Reconcile(() => false);
    Check("f10 block: a REFUSED Destroy is reported as failed", !r1 && destroys == 1);
    Check("f10 block: ...and the state still says the reason IS registered (round 1 recorded 'cleared' here)", st.Blocked);
    destroyOk = true;
    Check("f10 block: ...the next reconcile retries the Destroy and it lands", st.Reconcile(() => false) && destroys == 2 && !st.Blocked);
    createOk = false;                                   // Windows refuses the Create
    Check("f10 block: a REFUSED Create is reported as failed and nothing is recorded as registered",
          !st.Reconcile(() => true) && !st.Blocked && creates == 2);
    createOk = true;
    Check("f10 block: ...and it is retried by the next reconcile", st.Reconcile(() => true) && st.Blocked && creates == 3);
    own = false;                                        // the writer thread
    int dBefore = destroys;
    Check("f10 block: from the wrong thread NOTHING is called and the state is untouched",
          !st.Reconcile(() => false) && destroys == dBefore && st.Blocked);
    own = true;
    Check("f10 block: back on the window's thread the Destroy goes through", st.Reconcile(() => false) && !st.Blocked);

    var thrower = new ShutdownBlockState(() => throw new InvalidOperationException("boom"), () => true, () => true);
    Check("f10 block: a call that throws counts as failed, never as registered", !thrower.Reconcile(() => true) && !thrower.Blocked);

    // the real thing: two threads, one of which owns the 'window'
    int owner = Environment.CurrentManagedThreadId; int c2 = 0, d2 = 0;
    var st2 = new ShutdownBlockState(() => { c2++; return true; }, () => { d2++; return true; }, () => Environment.CurrentManagedThreadId == owner);
    bool? workerResult = null;
    var t = new Thread(() => { workerResult = st2.Reconcile(() => true); });
    t.Start(); t.Join();
    Check("f10 block: the writer thread's Create is refused (no call made, nothing registered)", workerResult == false && c2 == 0 && !st2.Blocked);
    Check("f10 block: the owning thread's Create goes through", st2.Reconcile(() => true) && c2 == 1 && st2.Blocked);
    var t2 = new Thread(() => { workerResult = st2.Reconcile(() => false); });
    t2.Start(); t2.Join();
    Check("f10 block: the writer thread's Destroy is refused too (this is the round-1 call)", workerResult == false && d2 == 0 && st2.Blocked);

    // the last reading wins: the wanted value is read when the call runs, not when it was posted
    bool inFlight = true;
    var st3 = new ShutdownBlockState(() => true, () => true, () => true);
    st3.Reconcile(() => inFlight);                      // posted while a write was in flight
    inFlight = false;
    st3.Reconcile(() => inFlight);                      // the second post, after it landed
    Check("f10 block: two posted notifications leave the reason cleared when the last write is over", !st3.Blocked);

    // the real Win32 API through the real hook, with a window handle that does not exist: Create FAILS, and
    // the hook must not say it registered anything
    using (var hook = new Quill.Helpers.SessionEndHook(IntPtr.Zero, (m, w) => { }))
    {
        bool ok = hook.SetBlocked(() => true);
        Check("f10 block: the REAL ShutdownBlockReasonCreate refuses a window that does not exist, and the hook records nothing",
              !ok && !hook.Blocked, "ok=" + ok + " blocked=" + hook.Blocked);
    }

    // Round 3 (reviewer minor 3): the same real hook on a REAL window this thread owns. The round-2 check used the
    // handle above, which Windows refuses from every thread, so it passed with the hook's thread guard removed.
    // Here a call on the right thread SUCCEEDS (Windows is asked, not the hook), so what an off-thread call
    // changes - or does not - is the hook's own refusal.
    var win = Quill.Tools.TestWindow.Create();
    try
    {
        Check("f10 block (real window): the harness owns a window to register the reason on", win != IntPtr.Zero);
        using var rhook = new Quill.Helpers.SessionEndHook(win, (m, w) => { });
        Check("f10 block (real window): Windows has no reason registered for it at the start", Quill.Tools.TestWindow.Reason(win) == null);
        bool made = rhook.SetBlocked(() => true);
        Check("f10 block (real window): on the owning thread the real Create succeeds, the hook records it, and Windows itself reports the reason",
              made && rhook.Blocked && Quill.Tools.TestWindow.Reason(win) == "Quill is saving your notes.",
              "made=" + made + " blocked=" + rhook.Blocked + " reason=" + (Quill.Tools.TestWindow.Reason(win) ?? "(none)"));
        bool? offDestroy = null;
        var t4 = new Thread(() => { offDestroy = rhook.SetBlocked(() => false); });
        t4.Start(); t4.Join();
        Check("f10 block (real window): a Destroy from ANOTHER thread is refused - the hook says so, still records the reason, and Windows still holds it",
              offDestroy == false && rhook.Blocked && Quill.Tools.TestWindow.Reason(win) == "Quill is saving your notes.",
              "result=" + offDestroy + " blocked=" + rhook.Blocked + " reason=" + (Quill.Tools.TestWindow.Reason(win) ?? "(none)"));
        bool cleared = rhook.SetBlocked(() => false);
        Check("f10 block (real window): back on the owning thread the Destroy lands and Windows holds nothing",
              cleared && !rhook.Blocked && Quill.Tools.TestWindow.Reason(win) == null);
        bool? offCreate = null;
        var t5 = new Thread(() => { offCreate = rhook.SetBlocked(() => true); });
        t5.Start(); t5.Join();
        Check("f10 block (real window): a Create from ANOTHER thread is refused too - nothing is recorded and Windows holds nothing",
              offCreate == false && !rhook.Blocked && Quill.Tools.TestWindow.Reason(win) == null,
              "result=" + offCreate + " blocked=" + rhook.Blocked + " reason=" + (Quill.Tools.TestWindow.Reason(win) ?? "(none)"));
    }
    finally { Quill.Tools.TestWindow.Destroy(win); }
});

// ROUND 3, item 2: WHERE the block-reason call runs. A fake dispatcher (this, the main thread, is the "UI"
// thread; a queue stands in for DispatcherQueue.TryEnqueue and is pumped by hand), then the whole chain on a
// real window with Windows asked what it holds.
Run("f10 block-reason marshalling", () =>
{
    int uiId = Environment.CurrentManagedThreadId;
    var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
    bool accept = true;
    Func<Action, bool> post = a => { if (!accept) return false; posted.Enqueue(a); return true; };
    bool Pump(Func<bool> done, int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && sw.ElapsedMilliseconds < ms)
        {
            while (posted.TryDequeue(out var a)) a();
            Thread.Sleep(5);
        }
        return done();
    }

    // on the owner thread the call runs here and now, and nothing is posted
    int ran = 0; int ranOn = -1;
    Action work = () => { ran++; ranOn = Environment.CurrentManagedThreadId; };
    var r1 = UiThreadCall.Dispatch(Environment.CurrentManagedThreadId == uiId, work, post);
    Check("f10 marshal: on the owner thread the call runs inline, on that thread, and nothing is posted",
          r1 == UiRoute.RanHere && ran == 1 && ranOn == uiId && posted.IsEmpty, r1 + " ran=" + ran);

    // from another thread it is posted, NOT run there, and runs on the owner thread when the dispatcher pumps
    ran = 0; ranOn = -1; int workerId = -1; UiRoute r2 = UiRoute.RanHere; int ranOnWorkerReturn = -1;
    var tw = new Thread(() =>
    {
        workerId = Environment.CurrentManagedThreadId;
        r2 = UiThreadCall.Dispatch(Environment.CurrentManagedThreadId == uiId, work, post);
        ranOnWorkerReturn = ran;
    });
    tw.Start(); tw.Join();
    Check("f10 marshal: from the writer thread the call is POSTED and has not run when Dispatch returns",
          r2 == UiRoute.Posted && ranOnWorkerReturn == 0 && posted.Count == 1, r2 + " ran=" + ranOnWorkerReturn + " queued=" + posted.Count);
    Pump(() => posted.IsEmpty, 2000);
    Check("f10 marshal: ...and when the dispatcher pumps it runs once, on the owner thread, never on the writer thread",
          ran == 1 && ranOn == uiId && ranOn != workerId, "ran=" + ran + " on=" + ranOn + " writer=" + workerId);

    // a dispatcher that refuses the post (it is shutting down): reported, and the call is not run on this thread
    accept = false; ran = 0; UiRoute r3 = UiRoute.RanHere;
    var t3 = new Thread(() => { r3 = UiThreadCall.Dispatch(false, work, post); });
    t3.Start(); t3.Join();
    Check("f10 marshal: a refused post is reported as refused and the call is not run on the calling thread", r3 == UiRoute.PostRefused && ran == 0, r3 + " ran=" + ran);
    accept = true;

    // the whole chain, as the window wires it: the UI thread (this one) owns a REAL window and the real hook; the
    // real LibraryStore raises the in-flight signal from the UI thread (Save) and from its writer thread (the end of
    // the write); the handler is MainWindow.OnLibraryWriteInFlight's body. Windows is asked what it holds.
    var (root, anchor, data) = Case("f10-marshal");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json");
    WriteLib(libPath, Lib("A"));
    ResetStore(anchor);
    var lib = LibraryStore.Load();
    LibraryStore.EnableSaving();
    var win = Quill.Tools.TestWindow.Create();
    Quill.Helpers.SessionEndHook? hk = null;
    Action<bool>? handler = null;
    try
    {
        hk = new Quill.Helpers.SessionEndHook(win, (m, w) => { });
        handler = _ => UiThreadCall.Dispatch(Environment.CurrentManagedThreadId == uiId,
                                             () => hk.SetBlocked(() => LibraryStore.WriteInFlight), post);
        LibraryStore.WriteInFlightChanged += handler;
        const string Reason = "Quill is saving your notes.";
        Check("f10 marshal (real window): idle, Windows holds no reason", Quill.Tools.TestWindow.Reason(win) == null);
        using (var hold = Hold(libPath))
        {
            LibraryStore.Save(lib);              // UI thread: the 'write started' signal runs inline
            Check("f10 marshal (real window): while a write is in flight Windows reports the reason registered",
                  Quill.Tools.TestWindow.Reason(win) == Reason, Quill.Tools.TestWindow.Reason(win) ?? "(none)");
            Thread.Sleep(350);
            Pump(() => false, 50);
            Check("f10 marshal (real window): ...and still while the retries run", LibraryStore.WriteInFlight && Quill.Tools.TestWindow.Reason(win) == Reason);
        }                                         // the hold is released while the writer is still retrying: the write lands
        bool gone = Pump(() => Quill.Tools.TestWindow.Reason(win) == null, 15000);
        Check("f10 marshal (real window): after the write lands (the writer thread's signal, posted, run by the owner) Windows holds nothing",
              gone && !LibraryStore.WriteInFlight && !hk.Blocked, "reason=" + (Quill.Tools.TestWindow.Reason(win) ?? "(none)") + " inflight=" + LibraryStore.WriteInFlight);
        LibraryStore.Flush();
        Check("f10 marshal (real window): ...and after Flush too", Quill.Tools.TestWindow.Reason(win) == null && !hk.Blocked);
    }
    finally
    {
        if (handler != null) LibraryStore.WriteInFlightChanged -= handler;
        hk?.Dispose();
        Quill.Tools.TestWindow.Destroy(win);
    }
});

Run("f10 write queue", () =>
{
    // ROUND 2, item 7 (orchestrator default, accepted by the owner on 2026-10-19): ONE write in flight plus the LATEST
    // snapshot waiting. The old chain kept every queued snapshot, each a whole-library string.
    var (root, anchor, data) = Case("f10-queue");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), pend = Path.Combine(data, "library.pending.json");
    WriteLib(libPath, Lib("BEFORE"));
    ResetStore(anchor);
    var lib = LibraryStore.Load();
    LibraryStore.EnableSaving();
    var events = new List<bool>();
    void Handler(bool on) { lock (events) events.Add(on); }
    LibraryStore.WriteInFlightChanged += Handler;

    // healthy disk: a burst of saves ends with the LAST one on disk, never an older one
    for (int i = 0; i < 6; i++) LibraryStore.Save(Lib("BURST-" + i));
    LibraryStore.Flush();
    Check("f10 queue: after a burst of six saves library.json holds the LAST one",
          Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(libPath))!) == "BURST-5");
    Check("f10 queue: ...nothing is in flight and the signal came in matched pairs ending false",
          !LibraryStore.WriteInFlight && events.Count >= 2 && events.Count % 2 == 0 && events.Last() == false &&
          events.Count(x => x) == events.Count(x => !x), string.Join(",", events));

    // the case that piles up: library.json held open, so every write spends about 1 s in its retries, while saves keep coming
    lock (events) events.Clear();
    int sup1 = LibraryStore.SupersededWrites;
    string held = Sha(libPath);
    using (var hold = Hold(libPath))
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // eight saves: a write against the held file spends about 1 s in its retries (0.9 s of sleeps), so a
        // chain of eight is ~9 s (inside Flush's 15 s), which keeps the 'chain' negative control a clean red
        // instead of a race
        for (int i = 0; i < 8; i++) LibraryStore.Save(Lib("STATE-" + i));
        long calls = sw.ElapsedMilliseconds;
        int depth = (int)Field("_writesInFlight").GetValue(null)!;
        Check("f10 queue: 8 saves against a held library.json return at once (the caller is never made to wait for the retries)", calls < 2500, calls + " ms");
        Check("f10 queue: ...and there is ONE writer, not 8 queued writes", depth == 1 && LibraryStore.WriteInFlight, "depth " + depth);
        // 8 saves: the first snapshot is written and the last is written afterwards, so at most 6 can be superseded (6 in every run measured)
        Check("f10 queue: ...the snapshots between were superseded in memory instead of piling up (>= 5 of the 6 possible)",
              LibraryStore.SupersededWrites - sup1 >= 5, (LibraryStore.SupersededWrites - sup1) + " superseded");
        LibraryStore.Flush();
        Check("f10 queue: Flush waits for the writer AND the snapshot waiting behind it (nothing in flight afterwards)", !LibraryStore.WriteInFlight);
        Check("f10 queue: ...the parked copy holds the LATEST state (STATE-7), not an earlier one",
              File.Exists(pend) && Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(pend))!) == "STATE-7");
    }
    Check("f10 queue: ...and the held library.json is byte-for-byte what it was (read after the hold is released)", Sha(libPath) == held);
    lock (events) Check("f10 queue: the in-flight signal went true once and false once for the whole held burst", events.SequenceEqual(new[] { true, false }), string.Join(",", events));
    // the writer is not stuck: a save after the hold is released lands, and removes the copy this session parked
    LibraryStore.Save(Lib("STATE-FINAL")); LibraryStore.Flush();
    Check("f10 queue: after the hold is released the next save lands in library.json (a new writer starts)",
          Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(libPath))!) == "STATE-FINAL");
    Check("f10 queue: ...and the copy this session parked is gone", !File.Exists(pend));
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
// ROUND 2, items 4-6: the veil's dead end (K4), a folder that holds only snapshots (K6), and two
// messages that named the wrong failure when the primary file is missing (K7, K8).
// ---------------------------------------------------------------------------
Run("k4 unreadable parked copy and no library.json", () =>
{
    var (root, anchor, data) = Case("k4");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), pend = Path.Combine(data, "library.pending.json"), bak = libPath + ".bak";
    File.WriteAllText(pend, "this is not json {{{ cut short");
    WriteLib(bak, Lib("THE-BAK"));
    Directory.CreateDirectory(Path.Combine(data, "backups"));
    string snap = Path.Combine(data, "backups", "library-20261001-100000.json"); WriteLib(snap, Lib("A-SNAPSHOT"));
    var t0 = DateTime.UtcNow.AddHours(-2);
    File.SetLastWriteTimeUtc(bak, t0); File.SetLastWriteTimeUtc(pend, t0.AddMinutes(10));
    string hP = Sha(pend), hB = Sha(bak), hS = Sha(snap);
    var before = Snapshot(root);

    ResetStore(anchor);
    var lib = LibraryStore.Load();
    Check("k4: an unreadable newer parked copy with NO library.json stops the load as a parked-copy stop",
          LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer, LibraryStore.LoadIssue.ToString());
    Check("k4: ...and says it is the unreadable kind: no 'Use the newer copy', no 'Keep library.json' (nothing to keep)",
          LibraryStore.ParkedCopyUnreadable && !LibraryStore.ParkedCopyHasLibrary);
    string err = LibraryStore.LoadError ?? "";
    Check("k4: ...the text names the parked file and says plainly that Quill cannot use it",
          err.Contains("library.pending.json") && err.Contains("cannot read"), err.Split('\n')[0]);
    Check("k4: ...it points at library.json.bak and at the backups folder, with the way forward (Open the folder, Try again)",
          err.Contains("library.json.bak") && err.Contains("backups folder") && err.Contains("Open the folder") && err.Contains("Try again") &&
          err.Contains("Keep library.json"));
    Check("k4: ...and it promises Quill deletes and renames nothing", err.Contains("does not delete or rename"));
    Check("k4: ...the load WROTE NOTHING: same file set, all three files byte-identical, gate shut",
          Snapshot(root).SequenceEqual(before) && Sha(pend) == hP && Sha(bak) == hB && Sha(snap) == hS && !LibraryStore.SavingEnabled && lib.Notebooks.Count == 0);

    // the way forward, done by hand as the text says: copy library.json.bak to library.json, Try again
    File.Copy(bak, libPath);
    LibraryStore.ResetPendingLoad();
    var l2 = LibraryStore.Load();
    if (LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer)
    {
        Check("k4: after the copy Quill asks about the parked file as the text predicted, and 'Keep library.json' is now offered",
              LibraryStore.ParkedCopyHasLibrary && !LibraryStore.ParkedCopyUnreadable);
        LibraryStore.KeepLibraryOverParkedCopy();
        LibraryStore.ResetPendingLoad();
        l2 = LibraryStore.Load();
    }
    Check("k4: ...Try again then opens the copied library", !LibraryStore.LoadFailed && Marker(l2) == "THE-BAK", LibraryStore.LoadError ?? Marker(l2));
    Check("k4: ...and the parked file was never touched", Sha(pend) == hP && Sha(snap) == hS);

    // the other hand-made way out: move the parked file aside; the backup then opens with its notice
    var (root2, anchor2, data2) = Case("k4-move");
    Directory.CreateDirectory(data2);
    WriteSettings(anchor2, data2);
    string pend2 = Path.Combine(data2, "library.pending.json");
    File.WriteAllText(pend2, "garbage"); WriteLib(Path.Combine(data2, "library.json.bak"), Lib("THE-BAK-2"));
    ResetStore(anchor2);
    LibraryStore.Load();
    Check("k4: (setup) the same stop", LibraryStore.ParkedCopyUnreadable);
    File.Move(pend2, pend2 + ".mine");
    LibraryStore.ResetPendingLoad();
    var l3 = LibraryStore.Load();
    Check("k4: moving the parked file aside, then Try again, opens the backup and says so",
          !LibraryStore.LoadFailed && Marker(l3) == "THE-BAK-2" && (LibraryStore.LoadNotice ?? "").Contains("did not find"), LibraryStore.LoadError ?? Marker(l3));

    // nothing at all next to it: the text says so instead of naming a backup that is not there
    var (root3, anchor3, data3) = Case("k4-none");
    Directory.CreateDirectory(data3);
    WriteSettings(anchor3, data3);
    File.WriteAllText(Path.Combine(data3, "library.pending.json"), "garbage");
    ResetStore(anchor3);
    LibraryStore.Load();
    Check("k4: with no .bak and no snapshots the text says no backup copy was found",
          LibraryStore.ParkedCopyUnreadable && (LibraryStore.LoadError ?? "").Contains("no backup copy") && !(LibraryStore.LoadError ?? "").Contains("copy library.json.bak"));
});

// ROUND 3, item 1 (the fix-round reviewer's K28): the K4 probe READS the parked copy; reading runs the
// load-time page-size repair, whose log line used to be appended to crash.log in the user's folder before the
// user had chosen anything (LoadFailed is still false at that moment). Nothing may be written at the stop.
Run("k28 a readable parked copy that needs the load-time repair stops the load without writing", () =>
{
    // listing, size, last-write time and SHA-256 of every file and the last-write time of every folder
    string Tree(string root) => string.Join("\n",
        Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(f => (rel: Path.GetRelativePath(root, f), f))
            .OrderBy(x => x.rel, StringComparer.Ordinal)
            .Select(x => Directory.Exists(x.f)
                ? "D " + x.rel + " " + Directory.GetLastWriteTimeUtc(x.f).Ticks
                : "F " + x.rel + " " + new FileInfo(x.f).Length + " " + File.GetLastWriteTimeUtc(x.f).Ticks + " " + Sha(x.f)));
    NotePage Wide() => new NotePage { Name = "Wide", PageSize = PageSizePreset.Custom, PageWidth = 1e308, PageHeight = 100, PageUnit = PageSizeUnit.Inches };
    foreach (var older in new[] { false, true })
    {
        string tag = older ? "k28 (beside an OLDER library.json)" : "k28 (no library.json)";
        var (root, anchor, data) = Case(older ? "k28b" : "k28");
        Directory.CreateDirectory(data);
        WriteSettings(anchor, data);
        string libPath = Path.Combine(data, "library.json"), pend = Path.Combine(data, "library.pending.json"), crash = Path.Combine(data, "crash.log");
        WriteLib(pend, Lib("PARKED-WIDE-PAGE", Wide()));
        var t0 = DateTime.UtcNow.AddHours(-3);
        if (older) { WriteLib(libPath, Lib("OLDER")); File.SetLastWriteTimeUtc(libPath, t0); }
        File.SetLastWriteTimeUtc(pend, t0.AddMinutes(30));
        var before = Tree(root);

        ResetStore(anchor);
        typeof(LibraryStore).GetProperty("RepairNotice")!.GetSetMethod(true)!.Invoke(null, new object?[] { null });
        LibraryStore.Load();
        Check($"{tag}: the readable newer parked copy stops the load as the ordinary parked-copy stop",
              LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer && !LibraryStore.ParkedCopyUnreadable,
              LibraryStore.LoadIssue + " unreadable=" + LibraryStore.ParkedCopyUnreadable);
        Check($"{tag}: ...the stop wrote NOTHING: no crash.log, and the folder listing, every file's bytes and every last-write time are unchanged",
              !File.Exists(crash) && Tree(root) == before, File.Exists(crash) ? File.ReadAllText(crash).Trim() : "");
        Check($"{tag}: ...and the repair is not announced before the user has chosen", LibraryStore.RepairNotice == null, LibraryStore.RepairNotice ?? "");

        // the choice: use the newer copy. The repair is then noted when that copy is REALLY loaded.
        bool adopted = LibraryStore.AdoptParkedCopy(out var why);
        Check($"{tag}: the user chooses the newer copy and it is adopted", adopted, why);
        Check($"{tag}: ...choosing wrote no crash.log either (the repair belongs to the load)", !File.Exists(crash));
        LibraryStore.ResetPendingLoad();
        var l2 = LibraryStore.Load();
        Check($"{tag}: ...Try again loads the adopted copy", !LibraryStore.LoadFailed && Marker(l2) == "PARKED-WIDE-PAGE", LibraryStore.LoadError ?? Marker(l2));
        string log = File.Exists(crash) ? File.ReadAllText(crash) : "";
        int lines = log.Split('\n').Count(x => x.Contains("library repair (on load)") && x.Contains("Wide"));
        Check($"{tag}: ...and only now is the repair logged, once, and announced", lines == 1 && LibraryStore.RepairNotice != null, "log lines=" + lines);
    }
});

// ROUND 3, item 4: the veil's title, hint and buttons (LibraryStore.VeilFor, which MainWindow.ShowLibraryError maps
// onto its controls) driven over EVERY real load-stop state the store can end in, produced by the real Load. The
// reviewer's two regressions (`parked && !ParkedCopyUnreadable`, a muted Re-linked line) stayed green because only the
// text of MainWindow was pinned.
Run("round 3 veil: title, hint and buttons for every load-stop state", () =>
{
    var seen = new List<(string what, VeilChoices v)>();
    void Expect(string what, LibraryStore.LoadIssueKind kind, VeilTitle t, VeilHint h, bool retry, bool choose, bool adopt, bool keep, bool folder)
    {
        bool stopped = LibraryStore.LoadFailed && LibraryStore.LoadIssue == kind;
        var v = LibraryStore.VeilFor(LibraryStore.LoadIssue);
        seen.Add((what, v));
        Check($"veil: {what}: the real Load stops as {kind}", stopped, LibraryStore.LoadIssue.ToString());
        Check($"veil: {what}: title {t}, hint {h}; Try again {(retry ? "shown" : "hidden")}, Choose folder {(choose ? "shown" : "hidden")}, " +
              $"Use the newer copy {(adopt ? "shown" : "hidden")}, Keep library.json {(keep ? "shown" : "hidden")}, Open the folder {(folder ? "shown" : "hidden")}",
              v.Title == t && v.Hint == h && v.Retry == retry && v.Choose == choose && v.Adopt == adopt && v.Keep == keep && v.Folder == folder, v.ToString());
    }
    var t0 = DateTime.UtcNow.AddHours(-4);
    (string root, string anchor, string data) Fresh(string name, bool makeData = true)
    {
        var c = Case(name);
        if (makeData) Directory.CreateDirectory(c.data);
        WriteSettings(c.anchor, c.data);
        return c;
    }

    // folder stops (finding 12)
    var (r1, a1, d1) = Fresh("veil-folder-missing", makeData: false);
    ResetStore(a1); LibraryStore.Load();
    Expect("storage folder missing", LibraryStore.LoadIssueKind.FolderNotFound, VeilTitle.FolderNotFound, VeilHint.Folder, true, true, false, false, false);
    var (r2, a2, d2) = Fresh("veil-folder-empty");
    ResetStore(a2); LibraryStore.Load();
    Expect("storage folder exists but holds no library", LibraryStore.LoadIssueKind.FolderNotFound, VeilTitle.FolderNotFound, VeilHint.Folder, true, true, false, false, true);

    // parked-copy stops (finding 8, K4)
    var (r3, a3, d3) = Fresh("veil-parked-with-library");
    WriteLib(Path.Combine(d3, "library.json"), Lib("OLDER")); WriteLib(Path.Combine(d3, "library.pending.json"), Lib("NEWER"));
    File.SetLastWriteTimeUtc(Path.Combine(d3, "library.json"), t0); File.SetLastWriteTimeUtc(Path.Combine(d3, "library.pending.json"), t0.AddMinutes(20));
    ResetStore(a3); LibraryStore.Load();
    Expect("readable newer parked copy beside an older library.json", LibraryStore.LoadIssueKind.ParkedCopyNewer, VeilTitle.NewerCopy, VeilHint.Parked, false, false, true, true, true);
    var (r3b, a3b, d3b) = Fresh("veil-parked-garbage-with-library");
    WriteLib(Path.Combine(d3b, "library.json"), Lib("OLDER")); File.WriteAllText(Path.Combine(d3b, "library.pending.json"), "cut short {{");
    File.SetLastWriteTimeUtc(Path.Combine(d3b, "library.json"), t0); File.SetLastWriteTimeUtc(Path.Combine(d3b, "library.pending.json"), t0.AddMinutes(20));
    ResetStore(a3b); LibraryStore.Load();
    Expect("unreadable newer parked copy beside an older library.json (both choices still offered; the adopt is refused with words)", LibraryStore.LoadIssueKind.ParkedCopyNewer,
           VeilTitle.NewerCopy, VeilHint.Parked, false, false, true, true, true);
    var (r4, a4, d4) = Fresh("veil-parked-no-library");
    WriteLib(Path.Combine(d4, "library.pending.json"), Lib("NEWER"));
    ResetStore(a4); LibraryStore.Load();
    Expect("readable parked copy and NO library.json", LibraryStore.LoadIssueKind.ParkedCopyNewer, VeilTitle.NewerCopy, VeilHint.Parked, true, false, true, false, true);
    var (r5, a5, d5) = Fresh("veil-parked-unreadable");
    File.WriteAllText(Path.Combine(d5, "library.pending.json"), "this is not json {{{");
    ResetStore(a5); LibraryStore.Load();
    Expect("unreadable parked copy and NO library.json (the K4 dead end)", LibraryStore.LoadIssueKind.ParkedCopyNewer, VeilTitle.NewerCopy, VeilHint.ParkedUnreadable, true, false, false, false, true);

    // the other stops; the parked facts above are still the store's last (stale) ones, and must not leak into these
    var (r6, a6, d6) = Fresh("veil-unreadable");
    File.WriteAllText(Path.Combine(d6, "library.json"), "garbage {{{");
    ResetStore(a6); LibraryStore.Load();
    Expect("library.json that does not parse, no backup", LibraryStore.LoadIssueKind.Unreadable, VeilTitle.CouldNotOpen, VeilHint.Generic, true, false, false, false, true);
    var (r7, a7, d7) = Fresh("veil-readerror");
    WriteLib(Path.Combine(d7, "library.json"), Lib("HELD"));
    ResetStore(a7);
    using (Hold(Path.Combine(d7, "library.json"))) LibraryStore.Load();
    Expect("library.json held by another program", LibraryStore.LoadIssueKind.ReadError, VeilTitle.CouldNotReadNow, VeilHint.Generic, true, false, false, false, true);
    var (r8, a8, d8) = Fresh("veil-settings-readerror");
    WriteLib(Path.Combine(d8, "library.json"), Lib("X"));
    ResetStore(a8);
    using (Hold(Path.Combine(a8, "settings.json"))) LibraryStore.Load();
    Expect("settings.json held by another program", LibraryStore.LoadIssueKind.SettingsReadError, VeilTitle.CouldNotReadNow, VeilHint.Generic, true, false, false, false, true);
    var (r9, a9, d9) = Fresh("veil-settings-unreadable");
    File.WriteAllText(Path.Combine(a9, "settings.json"), "{{ not json");
    ResetStore(a9); LibraryStore.Load();
    Expect("settings.json that does not parse, no backup", LibraryStore.LoadIssueKind.SettingsUnreadable, VeilTitle.CouldNotOpen, VeilHint.Generic, true, false, false, false, true);
    var other = LibraryStore.VeilFor(LibraryStore.LoadIssueKind.Other);
    Check("veil: any other failure (Other): the plain title and hint, Try again", other.Title == VeilTitle.CouldNotOpen && other.Hint == VeilHint.Generic && other.Retry && !other.Choose && !other.Adopt && !other.Keep && other.Folder, other.ToString());

    // properties over every combination of the facts: a veil never leaves the user without a way forward, and never
    // offers a choice that would be refused
    bool allWays = true, adoptOk = true, keepOk = true, chooseOk = true; int combos = 0;
    foreach (var folder in new[] { false, true })
    foreach (var parked in new[] { false, true })
    foreach (var readErr in new[] { false, true })
    foreach (var hasLib in new[] { false, true })
    foreach (var unreadable in new[] { false, true })
    foreach (var exists in new[] { false, true })
    {
        if (folder && parked) continue;             // two stops at once cannot happen
        combos++;
        var v = LoadStopVeil.Decide(folder, parked, readErr, hasLib, unreadable, exists);
        if (!(v.Retry || v.Choose || v.Adopt || v.Keep)) allWays = false;
        if (v.Adopt && (!parked || (unreadable))) adoptOk = false;
        if (v.Keep && (!parked || !hasLib)) keepOk = false;
        if (v.Choose != folder) chooseOk = false;
    }
    Check("veil: over all " + combos + " combinations the user always has a way forward (Try again, Choose, Use the newer copy or Keep)", allWays);
    Check("veil: ...'Use the newer copy' is never offered for an unreadable copy or outside a parked-copy stop", adoptOk);
    Check("veil: ...'Keep library.json' is never offered without a library.json to keep", keepOk);
    Check("veil: ...'Choose folder' is offered for the folder stop and only there", chooseOk);
});

// ROUND 3, item 4: whether the Re-linked / Recovered status line is SHOWN, apart from its words.
Run("round 3 status: the line is shown once, only when there is something to say", () =>
{
    var shown = new List<string>();
    var onlyRe = new AudioTakeAdoption.Result(); onlyRe.Repointed.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "Lecture 3", "x"));
    var onlyAd = new AudioTakeAdoption.Result(); onlyAd.Adopted.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "Lecture 4", "x"));
    var both = new AudioTakeAdoption.Result(); both.Adopted.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "A", "x")); both.Repointed.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "B", "y"));
    var quiet = new AudioTakeAdoption.Result();
    quiet.Unattached.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "C", "z"));
    quiet.LeftAlone.Add(new AudioTakeAdoption.LeftAlone(Guid.NewGuid(), "D", "gone.m4a", "not on disk"));

    bool a = AudioTakeAdoption.Announce(onlyRe, shown.Add);
    Check("status: a re-pointed page is announced, once, as Re-linked", a && shown.Count == 1 && shown[0].Contains("Re-linked") && shown[0].Contains("Lecture 3") && !shown[0].Contains("Recovered"), string.Join(" | ", shown));
    shown.Clear();
    bool b = AudioTakeAdoption.Announce(onlyAd, shown.Add);
    Check("status: an adopted take is announced, once, as Recovered", b && shown.Count == 1 && shown[0].Contains("Recovered") && shown[0].Contains("Lecture 4") && !shown[0].Contains("Re-linked"), string.Join(" | ", shown));
    shown.Clear();
    bool c = AudioTakeAdoption.Announce(both, shown.Add);
    Check("status: both at once are announced in ONE line saying both", c && shown.Count == 1 && shown[0].Contains("Recovered") && shown[0].Contains("Re-linked"), string.Join(" | ", shown));
    shown.Clear();
    bool d = AudioTakeAdoption.Announce(quiet, shown.Add);
    bool e = AudioTakeAdoption.Announce(new AudioTakeAdoption.Result(), shown.Add);
    bool f = AudioTakeAdoption.Announce(null, shown.Add);
    Check("status: unattached and left-alone pages only (logged, nothing the user must be told), an empty result and no result say nothing",
          !d && !e && !f && shown.Count == 0, string.Join(" | ", shown));
});

Run("k6 a folder that holds only snapshots", () =>
{
    var (root, anchor, data) = Case("k6");
    string bdir = Path.Combine(data, "backups");
    Directory.CreateDirectory(bdir);
    WriteSettings(anchor, data);
    var t0 = DateTime.UtcNow.AddDays(-10);
    for (int i = 0; i < 12; i++)
    {
        string f = Path.Combine(bdir, $"library-20260101-{i:D2}0000.json");
        WriteLib(f, Lib("SNAP" + i));
        File.SetLastWriteTimeUtc(f, t0.AddHours(i));
    }
    Check("k6: HasLibraryIn still says no (a snapshot is never opened by itself, so it must not skip the confirmation)", !LibraryStore.HasLibraryIn(data));
    int n = LibraryStore.SnapshotsIn(data, out var newest);
    Check("k6: SnapshotsIn counts the 12 and finds the newest", n == 12 && Math.Abs((newest.ToUniversalTime() - t0.AddHours(11)).TotalSeconds) < 5, n + " / " + newest);
    Directory.CreateDirectory(Path.Combine(root, "z", "backups"));
    File.WriteAllText(Path.Combine(root, "z", "backups", "library-20260101-000000.json"), "");
    Check("k6: an empty file in backups is not counted as a saved copy", LibraryStore.SnapshotsIn(Path.Combine(root, "z"), out _) == 0);
    var before = Snapshot(root);
    ResetStore(anchor);
    LibraryStore.Load();
    string err = LibraryStore.LoadError ?? "";
    Check("k6: the stop still happens (no library opened from a snapshot by itself)", LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.FolderNotFound);
    Check("k6: ...but it no longer pretends the folder is bare: it says the backups folder holds 12 saved copies and how to use one",
          err.Contains("no library in it") && err.Contains("12 saved copies") && err.Contains("Open the folder") && err.Contains("library.json"), err.Split('\n')[0]);
    Check("k6: ...the veil can open it (the folder exists)", LibraryStore.FolderStopExists && string.Equals(LibraryStore.FolderStopPath, data, StringComparison.OrdinalIgnoreCase));
    Check("k6: ...and the stop wrote nothing", Snapshot(root).SequenceEqual(before));

    string text = LibraryStore.NewLibraryHereText(data);
    Check("k6: the dialog before a new library is created names the saved copies", text.Contains("12 saved copies") && text.Contains("backups folder"), text.Replace("\n", " "));
    Check("k6: ...and no longer promises the existing notebooks are untouched (it says older copies are removed as the new library saves)",
          !text.Contains("are not touched") && text.Contains("12 newest") && text.Contains("removed"));
    Check("k6: ...and tells the user how to get the notebooks back instead (Cancel, copy the newest, choose again)",
          text.Contains("press Cancel") && text.Contains("library.json"));
    string empty = Path.Combine(root, "plain-empty"); Directory.CreateDirectory(empty);
    string plain = LibraryStore.NewLibraryHereText(empty);
    Check("k6: an ordinary empty folder keeps the plain wording (nothing there to lose)", plain.Contains("are not touched") && !plain.Contains("backups"));
    // a folder that is MISSING is a different stop: no snapshot sentence, and nothing to open
    var (root4, anchor4, data4) = Case("k6-missing");
    WriteSettings(anchor4, data4);
    ResetStore(anchor4);
    LibraryStore.Load();
    Check("k6: a MISSING folder's stop does not mention saved copies, and the veil has nothing to open",
          LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.FolderNotFound && !(LibraryStore.LoadError ?? "").Contains("saved cop") &&
          !LibraryStore.FolderStopExists && string.Equals(LibraryStore.FolderStopPath, data4, StringComparison.OrdinalIgnoreCase));
    ResetStore(anchor);

    // the claim in that dialog, measured: choose the folder anyway, save, and see what rotates away
    Check("k6: (setup) the user chooses the folder and confirms", LibraryStore.UseDataFolderAfterFailure(data, out var why), why ?? "ok");
    LibraryStore.ResetPendingLoad();
    var fresh = LibraryStore.Load();
    Check("k6: ...a new empty library opens there", !LibraryStore.LoadFailed && Marker(fresh) == "My Notebook");
    LibraryStore.EnableSaving();
    LibraryStore.Save(fresh); LibraryStore.Flush();
    var after = Directory.GetFiles(bdir, "library-*.json").Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
    Check("k6: after the new library's first save the OLDEST old snapshot is gone and 12 are kept - exactly what the dialog says",
          after.Count == 12 && !after.Contains("library-20260101-000000.json") && after.Contains("library-20260101-110000.json"),
          after.Count + " files, first " + after.FirstOrDefault());
});

Run("k7 k8 wording when the primary file is missing", () =>
{
    // K7: library.json missing, its backup cannot be read
    var (root, anchor, data) = Case("k7");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), bak = libPath + ".bak";
    WriteLib(bak, Lib("OLDER-BAK"));
    ResetStore(anchor);
    using (var hold = Hold(bak)) LibraryStore.Load();
    string e1 = LibraryStore.LoadError ?? "";
    Check("k7: library.json MISSING and its backup held: a read error", LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ReadError);
    Check("k7: ...the text says library.json is missing, not that it 'did not parse'",
          e1.Contains("library.json is missing") && !e1.Contains("did not parse"), e1.Replace("\n", " "));
    File.WriteAllText(libPath, "not json at all");
    ResetStore(anchor);
    using (var hold = Hold(bak)) LibraryStore.Load();
    string e2 = LibraryStore.LoadError ?? "";
    Check("k7: ...and when library.json IS there but does not parse, the text still says that, and not 'missing'",
          e2.Contains("did not parse") && !e2.Contains("is missing"));

    // K8: settings.json missing, settings.json.bak in use
    var (root2, anchor2, data2) = Case("k8");
    Directory.CreateDirectory(data2);
    WriteLib(Path.Combine(data2, "library.json"), Lib("K8-LIBRARY"));
    string sPath = Path.Combine(anchor2, "settings.json"), sBak = sPath + ".bak";
    File.WriteAllText(sBak, JsonSerializer.Serialize(new Dictionary<string, object?> { ["DataFolder"] = data2, ["ImportedLegacy"] = true }));
    ResetStore(anchor2);
    var l = LibraryStore.Load();
    Check("k8: settings.json MISSING with a good settings.json.bak: the backup is used and the load succeeds",
          !LibraryStore.LoadFailed && LibraryStore.SettingsFromBackup && LibraryStore.SettingsPrimaryMissing && Marker(l) == "K8-LIBRARY", LibraryStore.LoadError ?? "ok");
    string n1 = LibraryStore.LoadNotice ?? "";
    Check("k8: ...the notice says the settings file was NOT FOUND, and does not claim it could not be read as settings",
          n1.Contains("was not found") && n1.Contains("settings.json.bak") && !n1.Contains("could not be read as settings"), n1.Split('\n')[0]);
    File.WriteAllText(sPath, "{{ not json");
    ResetStore(anchor2);
    LibraryStore.Load();
    string n2 = LibraryStore.LoadNotice ?? "";
    Check("k8: settings.json there but unparsable: the notice keeps its own wording, and 'missing' is false",
          LibraryStore.SettingsFromBackup && !LibraryStore.SettingsPrimaryMissing && n2.Contains("could not be read as settings") && !n2.Contains("was not found"), n2.Split('\n')[0]);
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
    p5.AudioFile = Path.Combine(root, "elsewhere", "gone.m4a"); p5.AudioStartTicks = 4242; Take($"{p5.Id}.m4a");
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
    Check("f11: a page naming a recording that is not in the audio folder (gone.m4a) is left UNTOUCHED - not switched to the take that exists, ticks kept (round 2)",
          p5.AudioFile == Path.Combine(root, "elsewhere", "gone.m4a") && p5.AudioStartTicks == 4242 && r.LeftAlone.Any(l => l.PageId == p5.Id));
    Check("f11: the timestamped fallback name is a take too", p6.AudioFile == Path.Combine(audio, $"{p6.Id}-take{stamp}.m4a") && p6.AudioStartTicks == 0);
    Check("f11: exactly the three pages that named NO recording were adopted (P1, P2, P6)", r.Adopted.Count == 3, r.Adopted.Count.ToString());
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

// ROUND 2 (review K1-K3): page.AudioFile is an ABSOLUTE path and playback opens exactly that path, so
// "the file the page names is not on disk" is what a MOVED data folder looks like, not "no recording".
Run("f11 round 2 rules", () =>
{
    var (root, anchor, data) = Case("f11-r2");
    string audio = Path.Combine(data, "audio");
    Directory.CreateDirectory(audio);
    string oldAudio = Path.Combine(root, "old-pc-user", "Documents", "Quill", "audio");   // never exists here
    Directory.CreateDirectory(Path.Combine(root, "elsewhere"));
    const long Ticks = 639264420000000000L;             // a real ink-sync tick (DateTime.UtcNow.Ticks of a recording)
    void Take(string name, string content = "audio") => File.WriteAllText(Path.Combine(audio, name), content);

    var k1 = new NotePage { Name = "K1 moved, plain name", AudioStartTicks = Ticks };
    var k2 = new NotePage { Name = "K2 committed take2, uncommitted take3", AudioStartTicks = Ticks + 1 };
    var k5 = new NotePage { Name = "K5 names take2, only plain and take3 here", AudioStartTicks = Ticks + 2 };
    var k6 = new NotePage { Name = "K6 same name here but empty", AudioStartTicks = Ticks + 3 };
    var k7 = new NotePage { Name = "K7 blank name", AudioFile = "   ", AudioStartTicks = 99 };
    var k8 = new NotePage { Name = "K8 exists elsewhere", AudioStartTicks = Ticks + 4 };
    var k9 = new NotePage { Name = "K9 names a recording, the audio folder is missing entirely", AudioStartTicks = Ticks + 5 };
    k1.AudioFile = Path.Combine(oldAudio, $"{k1.Id}.m4a");
    k2.AudioFile = Path.Combine(oldAudio, $"{k2.Id}-take2.m4a");
    k5.AudioFile = Path.Combine(oldAudio, $"{k5.Id}-take2.m4a");
    k6.AudioFile = Path.Combine(oldAudio, $"{k6.Id}.m4a");
    string keep = Path.Combine(root, "elsewhere", "keep.m4a"); File.WriteAllText(keep, "audio");
    k8.AudioFile = keep;
    k9.AudioFile = Path.Combine(oldAudio, $"{k9.Id}.m4a");

    Take($"{k1.Id}.m4a");
    Take($"{k2.Id}.m4a"); Take($"{k2.Id}-take2.m4a"); Take($"{k2.Id}-take3.m4a");   // take3: interrupted, never committed
    Take($"{k5.Id}.m4a"); Take($"{k5.Id}-take3.m4a");
    Take($"{k6.Id}.m4a", ""); Take($"{k6.Id}-take2.m4a");
    Take($"{k7.Id}.m4a");
    Take($"{k8.Id}.m4a"); Take($"{k8.Id}-take2.m4a");
    var lib = Lib("R2", k1, k2, k5, k6, k7, k8);
    var before = Directory.GetFiles(audio).Select(f => (Path.GetFileName(f), Sha(f))).OrderBy(x => x.Item1).ToList();

    var r = AudioTakeAdoption.Adopt(lib, audio);

    // K1: the page names the plain take at a path that no longer exists; the same file name is here
    Check("f11 K1: a page whose absolute path is gone is re-pointed at the SAME file name in this audio folder",
          k1.AudioFile == Path.Combine(audio, $"{k1.Id}.m4a"), k1.AudioFile ?? "null");
    Check("f11 K1: ...and its ink-sync start tick is KEPT, not zeroed", k1.AudioStartTicks == Ticks, k1.AudioStartTicks.ToString());
    Check("f11 K1: ...it is reported as re-pointed, not as recovered",
          r.Repointed.Any(x => x.PageId == k1.Id) && !r.Adopted.Any(x => x.PageId == k1.Id));

    // K2: the page committed take2; an interrupted take3 sits beside it
    Check("f11 K2: the page keeps the take it NAMED (take2), re-pointed to this folder",
          k2.AudioFile == Path.Combine(audio, $"{k2.Id}-take2.m4a"), k2.AudioFile ?? "null");
    Check("f11 K2: ...it is NOT switched to the uncommitted newer take3", !(k2.AudioFile ?? "").EndsWith("-take3.m4a", StringComparison.OrdinalIgnoreCase));
    Check("f11 K2: ...its tick is kept", k2.AudioStartTicks == Ticks + 1);
    Check("f11 K2: ...take3 is only reported (unattached), still on disk",
          r.Unattached.Any(x => x.PageId == k2.Id && Path.GetFileName(x.FilePath) == $"{k2.Id}-take3.m4a") &&
          File.Exists(Path.Combine(audio, $"{k2.Id}-take3.m4a")));

    // K5: the page names take2, which is not here; other takes of the page are. Nothing is switched, nothing zeroed.
    Check("f11 K5: a page naming a take that is NOT in this folder is left exactly as it is (no switch to another take)",
          k5.AudioFile == Path.Combine(oldAudio, $"{k5.Id}-take2.m4a") && k5.AudioStartTicks == Ticks + 2,
          (k5.AudioFile ?? "null") + " / " + k5.AudioStartTicks);
    Check("f11 K5: ...and it is logged as left alone, with a reason",
          r.LeftAlone.Any(x => x.PageId == k5.Id && x.Reason.Length > 0 && x.AudioFile == Path.Combine(oldAudio, $"{k5.Id}-take2.m4a")));

    // K6: a zero-length placeholder of that name is not a recording
    Check("f11 K6: a same-named file that is EMPTY is not used: the page is left untouched",
          k6.AudioFile == Path.Combine(oldAudio, $"{k6.Id}.m4a") && k6.AudioStartTicks == Ticks + 3);
    Check("f11 K6: ...logged as left alone, and the reason says it is empty",
          r.LeftAlone.Any(x => x.PageId == k6.Id && x.Reason.Contains("empty")));

    // K7: a blank name is no recording at all: the only case a take is attached
    Check("f11 K7: a page whose AudioFile is blank (names no recording) gets its take, with tick 0 (there was none)",
          k7.AudioFile == Path.Combine(audio, $"{k7.Id}.m4a") && k7.AudioStartTicks == 0, k7.AudioFile ?? "null");
    Check("f11 K7: ...and is reported as recovered", r.Adopted.Any(x => x.PageId == k7.Id));

    // K8: the named file exists (somewhere else): working recording, nothing to do
    Check("f11 K8: a page whose named file EXISTS (outside the audio folder) is untouched, tick included",
          k8.AudioFile == keep && k8.AudioStartTicks == Ticks + 4);

    Check("f11 round 2: exactly one page was recovered (K7), two re-pointed (K1, K2), two left alone (K5, K6)",
          r.Adopted.Count == 1 && r.Repointed.Count == 2 && r.LeftAlone.Count == 2,
          $"adopted {r.Adopted.Count}, repointed {r.Repointed.Count}, left alone {r.LeftAlone.Count}");
    Check("f11 round 2: the model changed, so the window must save", r.ChangedModel);
    var after = Directory.GetFiles(audio).Select(f => (Path.GetFileName(f), Sha(f))).OrderBy(x => x.Item1).ToList();
    Check("f11 round 2: NO audio file was deleted, renamed or changed", before.SequenceEqual(after), before.Count + " files");

    // idempotent: the second pass finds every named path present or still not here
    var r2 = AudioTakeAdoption.Adopt(lib, audio);
    Check("f11 round 2: a second pass changes nothing (nothing adopted or re-pointed)", !r2.ChangedModel && k1.AudioStartTicks == Ticks);

    // the audio folder itself missing
    var lone = Lib("R2b", k9);
    var r3 = AudioTakeAdoption.Adopt(lone, Path.Combine(root, "no-such-audio"));
    Check("f11 K9: no audio folder at all: a page naming a recording is left untouched and logged",
          k9.AudioFile == Path.Combine(oldAudio, $"{k9.Id}.m4a") && k9.AudioStartTicks == Ticks + 5 && r3.LeftAlone.Count == 1 && !r3.ChangedModel);

    // (e) the status line says what really happened
    var onlyRe = new AudioTakeAdoption.Result(); onlyRe.Repointed.Add(new AudioTakeAdoption.AdoptedTake(k1.Id, "Lecture 3", "x"));
    var onlyAd = new AudioTakeAdoption.Result(); onlyAd.Adopted.Add(new AudioTakeAdoption.AdoptedTake(k1.Id, "Lecture 3", "x"));
    var both = new AudioTakeAdoption.Result(); both.Adopted.Add(new AudioTakeAdoption.AdoptedTake(k1.Id, "A", "x")); both.Repointed.Add(new AudioTakeAdoption.AdoptedTake(k2.Id, "B", "y"));
    var many = new AudioTakeAdoption.Result();
    for (int i = 0; i < 3; i++) many.Repointed.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "p" + i, "x"));
    string sRe = AudioTakeAdoption.StatusLine(onlyRe) ?? "", sAd = AudioTakeAdoption.StatusLine(onlyAd) ?? "", sBoth = AudioTakeAdoption.StatusLine(both) ?? "";
    Check("f11 (e): a re-pointed page says 're-linked' and never 'recovered' (nothing was lost there)",
          sRe.Contains("Re-linked") && sRe.Contains("Lecture 3") && !sRe.Contains("Recovered"), sRe);
    Check("f11 (e): an adopted take says 'recovered' and never 're-linked'",
          sAd.Contains("Recovered") && sAd.Contains("Lecture 3") && !sAd.Contains("Re-linked"), sAd);
    Check("f11 (e): both at once say both", sBoth.Contains("Recovered") && sBoth.Contains("Re-linked"), sBoth);
    Check("f11 (e): several re-pointed pages are counted", (AudioTakeAdoption.StatusLine(many) ?? "").Contains("3 recordings"));
    Check("f11 (e): nothing to say, no status line",
          AudioTakeAdoption.StatusLine(new AudioTakeAdoption.Result()) == null && AudioTakeAdoption.StatusLine(r2) == null);
});

Run("f11 round 2: Load, the saved file, and a moved folder", () =>
{
    // K3: through the real Load and Save. The reviewer measured library.json on disk holding 0 afterwards.
    var (root, anchor, data) = Case("f11-r2-load");
    string oldData = Path.Combine(root, "old-pc-user", "Documents", "Quill");           // where the library USED to live
    string oldAudio = Path.Combine(oldData, "audio");
    string audio = Path.Combine(data, "audio");
    Directory.CreateDirectory(audio);
    WriteSettings(anchor, data);
    const long Ticks = 639264420000000000L;
    var a = new NotePage { Name = "Lecture A", AudioStartTicks = Ticks };
    var b = new NotePage { Name = "Lecture B", AudioStartTicks = Ticks + 7 };
    var c = new NotePage { Name = "Lecture C (no recording)" };
    a.AudioFile = Path.Combine(oldAudio, $"{a.Id}.m4a");
    b.AudioFile = Path.Combine(oldAudio, $"{b.Id}-take2.m4a");
    File.WriteAllText(Path.Combine(audio, $"{a.Id}.m4a"), "audio A");
    File.WriteAllText(Path.Combine(audio, $"{b.Id}.m4a"), "older audio B");
    File.WriteAllText(Path.Combine(audio, $"{b.Id}-take2.m4a"), "audio B");
    File.WriteAllText(Path.Combine(audio, $"{b.Id}-take3.m4a"), "an interrupted take");
    string libPath = Path.Combine(data, "library.json");
    WriteLib(libPath, Lib("MOVED", a, b, c));
    var audioBefore = Directory.GetFiles(audio).Select(f => (Path.GetFileName(f), Sha(f))).OrderBy(x => x.Item1).ToList();

    ResetStore(anchor);
    var loaded = LibraryStore.Load();
    var pages = loaded.Notebooks[0].Sections[0].Pages;
    Check("f11 K3: the library loads", !LibraryStore.LoadFailed && pages.Count == 3, LibraryStore.LoadError ?? "ok");
    Check("f11 K3: after Load the ticks are intact", pages[0].AudioStartTicks == Ticks && pages[1].AudioStartTicks == Ticks + 7,
          pages[0].AudioStartTicks + " / " + pages[1].AudioStartTicks);
    Check("f11 K3: ...both pages name the files in THIS library's audio folder",
          pages[0].AudioFile == Path.Combine(audio, $"{a.Id}.m4a") && pages[1].AudioFile == Path.Combine(audio, $"{b.Id}-take2.m4a"),
          pages[0].AudioFile + " | " + pages[1].AudioFile);
    Check("f11 K3: ...the window is told to save (the load changed the model)", LibraryStore.PendingImportSave);
    var rec = LibraryStore.RecoveredTakes!;
    Check("f11 K3: ...the load reports re-linked, not recovered", rec.Repointed.Count == 2 && rec.Adopted.Count == 0 &&
          (AudioTakeAdoption.StatusLine(rec) ?? "").Contains("Re-linked 2 recordings") && !(AudioTakeAdoption.StatusLine(rec) ?? "").Contains("Recovered"),
          AudioTakeAdoption.StatusLine(rec) ?? "(none)");
    Check("f11 K3: ...and the interrupted take3 beside B's committed take2 is reported, not attached",
          rec.Unattached.Count == 1 && Path.GetFileName(rec.Unattached[0].FilePath) == $"{b.Id}-take3.m4a");
    LibraryStore.EnableSaving();
    LibraryStore.Save(loaded); LibraryStore.Flush();
    var onDisk = JsonSerializer.Deserialize<Library>(File.ReadAllText(libPath))!.Notebooks[0].Sections[0].Pages;
    Check("f11 K3: library.json ON DISK keeps both ticks after the save the window schedules",
          onDisk[0].AudioStartTicks == Ticks && onDisk[1].AudioStartTicks == Ticks + 7, onDisk[0].AudioStartTicks + " / " + onDisk[1].AudioStartTicks);
    Check("f11 K3: ...and names this folder's files", onDisk[0].AudioFile == Path.Combine(audio, $"{a.Id}.m4a") && onDisk[1].AudioFile == Path.Combine(audio, $"{b.Id}-take2.m4a"));
    Check("f11 K3: no audio file was deleted, renamed or changed",
          Directory.GetFiles(audio).Select(f => (Path.GetFileName(f), Sha(f))).OrderBy(x => x.Item1).SequenceEqual(audioBefore));

    // the moved-folder case end to end: a library saved at A (absolute paths into A\audio), the folder
    // MOVED to B (OneDrive Known Folder Move, a copied folder on another PC), then opened at B
    var (root2, anchor2, _) = Case("f11-r2-moved");
    string A = Path.Combine(root2, "A"), B = Path.Combine(root2, "B");
    Directory.CreateDirectory(Path.Combine(A, "audio"));
    var p1 = new NotePage { Name = "P1", AudioStartTicks = Ticks + 11 };
    var p2 = new NotePage { Name = "P2", AudioStartTicks = Ticks + 12 };
    var p3 = new NotePage { Name = "P3 (still no recording)" };
    p1.AudioFile = Path.Combine(A, "audio", $"{p1.Id}.m4a");
    p2.AudioFile = Path.Combine(A, "audio", $"{p2.Id}-take2.m4a");
    File.WriteAllText(p1.AudioFile, "audio 1"); File.WriteAllText(p2.AudioFile, "audio 2");
    WriteLib(Path.Combine(A, "library.json"), Lib("MOVED-FOLDER", p1, p2, p3));
    Directory.Move(A, B);                                   // the folder moved; the pages still say A\audio\...
    WriteSettings(anchor2, B);
    ResetStore(anchor2);
    var moved = LibraryStore.Load();
    var mp = moved.Notebooks[0].Sections[0].Pages;
    Check("f11 moved folder: opens", !LibraryStore.LoadFailed && Marker(moved) == "MOVED-FOLDER", LibraryStore.LoadError ?? "ok");
    Check("f11 moved folder: both recordings now name B\\audio, and their ticks are the saved ones",
          mp[0].AudioFile == Path.Combine(B, "audio", $"{p1.Id}.m4a") && mp[1].AudioFile == Path.Combine(B, "audio", $"{p2.Id}-take2.m4a") &&
          mp[0].AudioStartTicks == Ticks + 11 && mp[1].AudioStartTicks == Ticks + 12);
    Check("f11 moved folder: the files really are there to play", File.Exists(mp[0].AudioFile) && File.Exists(mp[1].AudioFile));
    Check("f11 moved folder: the page with no recording stays without one", mp[2].AudioFile == null && mp[2].AudioStartTicks == 0);
    Check("f11 moved folder: the status line says re-linked", (AudioTakeAdoption.StatusLine(LibraryStore.RecoveredTakes!) ?? "").Contains("Re-linked 2 recordings"));
    var shownReal = new List<string>();
    Check("f11 moved folder (round 3): ...and the window's announce shows it, once, for the result the real Load produced",
          AudioTakeAdoption.Announce(LibraryStore.RecoveredTakes, shownReal.Add) && shownReal.Count == 1 && shownReal[0].Contains("Re-linked 2 recordings"), string.Join(" | ", shownReal));
    // the second PC: the same library.json opened under yet another path flips the paths again, ticks still kept
    LibraryStore.EnableSaving(); LibraryStore.Save(moved); LibraryStore.Flush();
    string C = Path.Combine(root2, "C");
    Directory.Move(B, C);
    WriteSettings(anchor2, C);
    ResetStore(anchor2);
    var again = LibraryStore.Load();
    var ap = again.Notebooks[0].Sections[0].Pages;
    Check("f11 moved folder: moved AGAIN (a second PC): re-linked again, ticks still the saved ones",
          ap[0].AudioFile == Path.Combine(C, "audio", $"{p1.Id}.m4a") && ap[0].AudioStartTicks == Ticks + 11 && ap[1].AudioStartTicks == Ticks + 12);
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
    // Speed round 2, step 1 (F1; owner ruling 2026-11-30): MainWindow.OnViewChanged must not save or touch settings.
    int ov0 = main.IndexOf("    private void OnViewChanged()\n", StringComparison.Ordinal);
    int ov1 = ov0 < 0 ? -1 : main.IndexOf("\n    }\n", ov0, StringComparison.Ordinal);
    string ovRaw = ov0 < 0 || ov1 < 0 ? "" : main.Substring(ov0, ov1 - ov0 + 6);
    string ov = System.Text.RegularExpressions.Regex.Replace(
        System.Text.RegularExpressions.Regex.Replace(ovRaw, @"/\*[\s\S]*?\*/", ""), @"//[^\n]*", "");
    var ovStarts = System.Text.RegularExpressions.Regex.Matches(ov, @"\b([A-Za-z_][A-Za-z0-9_]*)\.Start\s*\(")
        .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();
    var ovCalls = System.Text.RegularExpressions.Regex.Matches(ov, @"\b((?:[A-Za-z_][A-Za-z0-9_]*\s*\.\s*)*[A-Za-z_][A-Za-z0-9_]*)\s*\(")
        .Cast<System.Text.RegularExpressions.Match>().Select(m => System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, @"\s+", ""))
        .Where(c => c != "if" && c != "while" && c != "for" && c != "foreach" && c != "switch" && c != "lock" && c != "using" && c != "catch" && c != "OnViewChanged").ToList();
    var ovTimers = System.Text.RegularExpressions.Regex.Matches(ov, @"\b[A-Za-z0-9_]*[Tt]imer\b")
        .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).ToList();
    Check("pin speed2 F1: MainWindow.OnViewChanged calls no ScheduleSave, SaveNow or PersistSettings, mentions no library/save/flush, and touches no timer other than _zoomTimer",
          ov.Length > 50 && ovStarts.All(s => s == "_zoomTimer") &&
          ovCalls.All(c => c == "Math.Round" || c == "FadeIn" || c == "_zoomTimer.Stop" || c == "_zoomTimer.Start") &&
          ovTimers.All(x => x == "_zoomTimer") &&
          !ov.Contains("ScheduleSave") && !ov.Contains("SaveNow") && !ov.Contains("PersistSettings") &&
          !ov.Contains("LibraryStore") && !ov.Contains("_library") && !ov.Contains("Save") && !ov.Contains("Persist") && !ov.Contains("Flush") && !ov.Contains("_saveTimer"),
          "calls found: " + string.Join(", ", ovCalls));
    // Speed round 2, step 1 (F5; owner ruling 2026-11-30): _saveTimer.Tick goes through OnSaveTimerTick -> AutosavePolicy.QuietDelay,
    // and canvas pointer/wheel/manip + dial handlers feed AutosavePolicy.NoteInput() with no allocation or timer restart.
    string inkPin = Src("src", "Quill", "Controls", "InkSurface.cs");
    string wheelPin = Src("src", "Quill", "Controls", "ToolWheel.cs");
    Check("pin speed2 F5: _saveTimer.Tick routes through OnSaveTimerTick -> AutosavePolicy.QuietDelay, and ScheduleSave records _lastChangeTs",
          main.Contains("_saveTimer.Tick += (_, _) => OnSaveTimerTick();") &&
          !main.Contains("_saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };") &&
          main.Contains("_lastChangeTs = now;") &&
          main.Contains("AutosavePolicy.QuietDelay(\n                nowMs, AutosavePolicy.LastInputMs, firstUnsavedMs, debounceMs, lastChangeMs)"));
    Check("pin speed2 F5: canvas pointer/wheel/manipulation handlers and ToolWheel feed AutosavePolicy.NoteInput()",
          System.Text.RegularExpressions.Regex.Matches(inkPin, @"\bAutosavePolicy\.NoteInput\(\);").Count == 6 &&
          System.Text.RegularExpressions.Regex.Matches(wheelPin, @"\bAutosavePolicy\.NoteInput\(\);").Count == 5);
    Check("pin f10: ...SaveNow clears it only after LibraryStore.Save(_library)",
          main.Contains("LibraryStore.Save(_library)") &&
          main.IndexOf("LibraryStore.Save(_library)", StringComparison.Ordinal) < main.IndexOf("_pendingSinceTs = null;", StringComparison.Ordinal));
    Check("pin 20.10: SaveNow uses TextFlushSafety.FlushAndSave",
          main.Contains("TextFlushSafety.FlushAndSave(\n            () => Surface.FlushTexts(releasing),\n            () => LibraryStore.Save(_library),"));
    Check("pin f10: the subclass forwards to DefSubclassProc (so another hook still sees the messages)",
          hook.Contains("return DefSubclassProc(hWnd, msg, wParam, lParam);") && hook.Contains("SetWindowSubclass(hwnd, _proc,"));
    Check("pin f10: the window hands both messages to SessionEnd.Decide",
          main.Contains("SessionEnd.Decide(message, wParam)") && main.Contains("new SessionEndHook("));
    Check("pin f10: ShutdownBlockReason is created in exactly one place, and only for LibraryStore.WriteInFlight",
          hook.Split("ShutdownBlockReasonCreate(").Length == 3 /* declaration + one call */ && !main.Contains("ShutdownBlockReasonCreate(") &&
          main.Contains("_sessionEnd?.SetBlocked(() => LibraryStore.WriteInFlight)"));
    Check("pin f10: Save hands its snapshot to EnqueueWrite; the in-flight signal is raised before the writer starts and dropped in the writer's finally",
          store.Contains("        EnqueueWrite(json);\n    }") && store.Contains("_writesInFlight = 1;") &&
          store.Contains("        RaiseWriteInFlight(true);\n        var tcs = done;\n        Task.Run(() => WriterLoop(tcs));") &&
          store.Contains("done.TrySetResult();\n            RaiseWriteInFlight(false);"));
    Check("pin f10 (round 2): the write queue is one writer plus the latest snapshot - the ContinueWith chain is gone and Flush waits on the writer's task",
          store.Contains("_pendingJson = json;") && !store.Contains("_lastWrite.ContinueWith") && store.Contains("_lastWrite = done.Task;") &&
          store.Contains("try { _lastWrite.Wait(15000); } catch { }"));
    Check("pin f10: the paint store is not touched by the session-end path (library save only)",
          !hook.Contains("FlushPaint") && !(main.Substring(main.IndexOf("private void OnSessionEndMessage"), 1400)).Contains("FlushPaint"));

    // finding 10, round 2: the session-end wiring (the reviewer's mutant W1 deleted the commit and stayed green)
    int sc0 = main.IndexOf("case SessionEndAction.SaveLibrary:", StringComparison.Ordinal);
    int sc1 = sc0 < 0 ? -1 : main.IndexOf("break;", sc0, StringComparison.Ordinal);
    string saveCase = sc0 < 0 || sc1 < 0 ? "" : main.Substring(sc0, sc1 - sc0);
    Check("pin f10: WM_QUERYENDSESSION saves (with notice suppressed) and flushes, and does NOT stop a recording (the session may still be cancelled)",
          saveCase.Contains("SaveNow(allowNotice: false);") && saveCase.Contains("LibraryStore.Flush();") && !saveCase.Contains("CommitRecordingForShutdown"), saveCase.Length + " chars");
    int ec0 = main.IndexOf("case SessionEndAction.EndSession:", StringComparison.Ordinal);
    int ec1 = ec0 < 0 ? -1 : main.IndexOf("break;", ec0, StringComparison.Ordinal);
    string endCase = ec0 < 0 || ec1 < 0 ? "" : main.Substring(ec0, ec1 - ec0);
    int ecCommit = endCase.IndexOf("CommitRecordingForShutdown(2000);", StringComparison.Ordinal);
    int ecSave = endCase.IndexOf("SaveNow(allowNotice: false);", StringComparison.Ordinal);
    int ecFlush = endCase.IndexOf("LibraryStore.Flush();", StringComparison.Ordinal);
    Check("pin f10 (W1): WM_ENDSESSION (session ending) finishes a running recording FIRST, then saves what is unsaved (with notice suppressed), then flushes",
          ecCommit >= 0 && ecSave > ecCommit && ecFlush > ecSave && endCase.Contains("if (_pendingSinceTs != null) SaveNow(allowNotice: false);"),
          $"commit {ecCommit}, save {ecSave}, flush {ecFlush}");
    Check("pin f10 (W1): ...the recording commit is bounded (2000 ms) and can never throw out of the message handler",
          main.Contains("private void CommitRecordingForShutdown(int timeoutMs)") && main.Contains("if (!stop.Wait(timeoutMs))") &&
          main.Contains("session end ({message:X}): the save failed"));

    // finding 10, round 2: ShutdownBlockReason only on the window's own thread, state only on success
    int ob0 = main.IndexOf("private void OnLibraryWriteInFlight(bool _)", StringComparison.Ordinal);
    string onFlight = ob0 < 0 ? "" : main.Substring(ob0, Math.Min(1000, main.Length - ob0));
    Check("pin f10 (round 2, round 3): the writer thread's 'write over' notification goes through UiThreadCall.Dispatch with the window's own HasThreadAccess and a post to its dispatcher",
          onFlight.Contains("UiThreadCall.Dispatch(DispatcherQueue.HasThreadAccess,\n") &&
          onFlight.Contains("() => _sessionEnd?.SetBlocked(() => LibraryStore.WriteInFlight),\n") &&
          onFlight.Contains("work => DispatcherQueue.TryEnqueue(() => work()));") && !onFlight.Contains("||"),
          onFlight.Length + " chars");
    Check("pin f10 (round 3): the helper runs inline only on the owner thread and posts everywhere else",
          safety.Contains("if (onOwnerThread) { call(); return UiRoute.RanHere; }") && safety.Contains("return post(call) ? UiRoute.Posted : UiRoute.PostRefused;"));
    Check("pin f10 (round 2): the hook's Create and Destroy live only inside ShutdownBlockState delegates built on the window's thread; no state is set outside it",
          hook.Contains("new Quill.Services.ShutdownBlockState(") && hook.Contains("_uiThread = Environment.CurrentManagedThreadId;") &&
          hook.Contains("destroy: () => ShutdownBlockReasonDestroy(_hwnd)") && hook.Contains("public bool SetBlocked(Func<bool> wanted) => _state.Reconcile(wanted);") &&
          !hook.Contains("_blocked") && hook.Split("ShutdownBlockReasonDestroy(").Length == 3 /* declaration + the one delegate */);
    Check("pin f10 (round 2): the state records a change only on success, and refuses the wrong thread",
          safety.Contains("if (ok) _blocked = want;") && safety.Contains("if (!onThread) return false;"));

    // finding 11
    int c = main.IndexOf("CommitRecordingForShutdown(4000);", StringComparison.Ordinal);
    int s = main.IndexOf("SaveNow(releasing: true, allowNotice: false);", Math.Max(c, 0), StringComparison.Ordinal);
    Check("pin f11: the Closed handler commits the recording BEFORE the close save, in the same handler",
          c > 0 && s > c && !main.Substring(c, s - c).Contains("Closed +="), $"commit at {c}, save at {s}");

    // audit 20.10 fix round (B2 / B3 pins & .resw key presence)
    string ink = Src("src", "Quill", "Controls", "InkSurface.cs");
    Check("pin 20.10 (B2): InkSurface.FlushTexts iterates every box via TextFlushSafety.FlushAll",
          ink.Contains("TextFlushSafety.FlushAll(_textUi, entry =>"));
    Check("pin 20.10 (B3 / R3 / R4): NotifyTextFlushOutcome passes WriteError to RecordOutcome, drives StatusLineQueue, and ReportStorageProblems latches only when shown or queued",
          main.Contains("_textFlushNotice.RecordOutcome(\n            pageId, flushSucceeded, allowNotice && !_closingOrSessionEnd, writeErrorActive)") &&
          main.Contains("TextFlushNoticePolicy.DispatchNotice(") &&
          main.Contains("_textFlushNotice.RecordNoticeShown(pageId, now);") &&
          main.Contains("_textFlushNotice.RecordStoppedShown(pageId, now);") &&
          main.Contains("var res = _statusQueue.Submit(entry, now, _closingOrSessionEnd);") &&
          main.Contains("if (rn != null && rn != _shownRepair && ShowProblem(rn.Replace(\"\\n\", \" \")))\n            _shownRepair = rn;") &&
          main.Contains("ShowWriteError(we.Replace(\"\\n\", \" \"))") &&
          main.Contains("if (cw != null && cw != _shownConflict && ShowProblem(cw.Replace(\"\\n\", \" \")))\n            _shownConflict = cw;") &&
          main.Contains("_statusQueue.Clear();"));
    foreach (var (lang, expectedStopped) in new[]
    {
        ("en-US", "Stopped: some text on this page could not be saved. Nothing on screen was changed."),
        ("tr", "Durduruldu: bu sayfadaki baz\u0131 metinler kaydedilemedi. Ekranda hi\u00e7bir \u015fey de\u011fi\u015ftirilmedi."),
        ("it", "Interrotto: non \u00e8 stato possibile salvare parte del testo in questa pagina. Sullo schermo non \u00e8 cambiato nulla."),
    })
    {
        string resw = Src("src", "Quill", "Strings", lang, "Resources.resw");
        bool hasFailed = resw.Contains("<data name=\"Status.TextFlushFailed\" xml:space=\"preserve\">");
        bool hasStopped = resw.Contains($"<data name=\"Status.TextFlushStopped\" xml:space=\"preserve\">\n    <value>{expectedStopped}</value>");
        Check($"pin 20.10 (B3): {lang} Resources.resw contains Status.TextFlushFailed", hasFailed);
        Check($"pin 20.10 (R2): {lang} Resources.resw contains Status.TextFlushStopped with owner-approved wording", hasStopped);
    }
    // audit 20.10 fix rounds 2-4a (RunForeignMerge, RebuildTextLayer, abort-on-fail callers, R2 Stopped, Minor 3 & Minor 4)
    Check("pin 20.10 (round 4a): MainWindow wires Surface.TextFlushOutcome and Surface.TextFlushStopped",
          main.Contains("Surface.TextFlushOutcome += (pageId, ok) => NotifyTextFlushOutcome(pageId, ok, allowNotice: true);") &&
          main.Contains("Surface.TextFlushStopped += pageId => NotifyTextFlushStopped(pageId);"));
    Check("pin 20.10 (round 4a): InkSurface.LoadPage forces teardown without notice and RebuildTextLayer checks ShouldProceed with stopOnFail: !forceTeardown",
          ink.Contains("RebuildTextLayer(notifyFlushOutcome: false, forceTeardown: true);") &&
          ink.Contains("var op = forceTeardown ? TextFlushOp.SaveOrForcedReload : TextFlushOp.InPageRebuildOrSnapshot;") &&
          ink.Contains("if (!TextFlushSafety.ShouldProceed(op, FlushTextsGuarded(releasing: true, notify: notifyFlushOutcome, stopOnFail: !forceTeardown))) return;"));
    static int CountOccurrences(string text, string needle)
    {
        int n = 0;
        for (int i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }
    // In MainWindow.xaml.cs only SaveNow, TryFlushSurfaceTexts, and changeBtn.Click call Surface.FlushTexts( directly (3 total).
    // In InkSurface.cs only FlushTexts() forwarding (2 occurrences on one line), FlushTexts(bool) declaration, and FlushTextsGuarded call FlushTexts( directly (4 total).
    Check("pin 20.10 (round 2): MainWindow.xaml.cs has no unguarded Surface.FlushTexts calls outside TextFlushSafety wrappers",
          CountOccurrences(main, "Surface.FlushTexts(") == 3 &&
          main.Contains("() => Surface.FlushTexts(releasing),\n            () => LibraryStore.Save(_library),") &&
          main.Contains("() => Surface.FlushTexts(releasing),\n            ex => LibraryStore.LogProblemOnce(") &&
          main.Contains("() => Surface.FlushTexts(),\n                () => LibraryStore.SetDataFolder(f, _library),"));
    Check("pin 20.10 (round 2): InkSurface.cs has no direct FlushTexts calls outside FlushTextsGuarded",
          CountOccurrences(ink, "FlushTexts(") == 4 &&
          ink.Contains("public void FlushTexts() => FlushTexts(releasing: false);") &&
          ink.Contains("public void FlushTexts(bool releasing)") &&
          ink.Contains("() => FlushTexts(releasing),"));
    Check("pin 20.10 (round 4a / R3_A09-A17): InkSurface.cs uses exact negated ShouldProceed + return guards with stopOnFail: true on all 19 in-page mutating callers (round 10: DeleteCutTarget, the cut routes' deletion, is the 19th), BuildVectorPageAsync, RebuildTextLayer, and TryFlushForExport, leaving exactly 5 bare FlushTextsGuarded() calls",
          CountOccurrences(ink, "FlushTextsGuarded(") == 28 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) { LastCutStoppedByFlush = true; return false; }") == 1 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;") == 13 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;") == 3 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) { _rotating = false; return; }") == 1 &&
          CountOccurrences(ink, "if (texts.Count > 0 && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(releasing: true, stopOnFail: true))) return;") == 1 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, FlushTextsGuarded(stopOnFail: true))) return null;") == 1 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(op, FlushTextsGuarded(releasing: true, notify: notifyFlushOutcome, stopOnFail: !forceTeardown))) return;") == 1 &&
          CountOccurrences(ink, "public bool TryFlushForExport() => FlushTextsGuarded(stopOnFail: true);") == 1 &&
          CountOccurrences(ink, "FlushTextsGuarded();") == 5);
    string exportWin = Src("src", "Quill", "Controls", "ExportWindow.cs");
    Check("pin 20.10 (round 4a / R3_A18 / R2): MainWindow (2 export-vector guards) and ExportWindow (0 raw FlushTexts, 3 TryFlushForExport guards, serious Export failed) abort cleanly with Status.TextFlushStopped",
          CountOccurrences(main, "if (vpages == null) return;") == 3 &&
          CountOccurrences(main, "if (ctx == null) return;") == 4 &&
          CountOccurrences(main, "!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts(\"export vector\", stopOnFail: true))") == 2 &&
          CountOccurrences(exportWin, "if (vps == null) return;") == 2 &&
          CountOccurrences(exportWin, "FlushTexts(") == 0 &&
          CountOccurrences(exportWin, "ShouldProceed(TextFlushOp.ExportOrAiSwitch,") == 3 &&
          exportWin.Contains("_h.StatusProblem(\"Export failed: \" + ex.Message);"));
    Check("pin 20.10 (round 4a / Minor 4): every MainWindow caller of Surface.DeleteSelection() and Surface.CopySelection() checks the bool return and stops on false",
          CountOccurrences(main, "Surface.DeleteSelection()") == 4 &&
          CountOccurrences(main, "if (!Surface.DeleteSelection())") == 4 &&
          CountOccurrences(main, "Surface.DeleteCutTarget(") == 2 &&   // the two cut routes (screen-defects rounds 10-11): DeleteCutTarget stops, false, on a failed guarded flush, and the cut then deletes nothing
          CountOccurrences(main, "if (!Surface.CopySelection()) return;") == 4 &&
          CountOccurrences(main, "Surface.CopySelection()") == 4 &&
          CountOccurrences(main, "if (!Surface.CopySelection())") == 4);
    // audit 20.10 round 4b (L1 leave-page ask, L2 same-page no-op, L3 close-window ask, resw wording, structure pins)
    foreach (var (lang, lTitle, lBody, lStay, lLeave, cTitle, cBody, cStay, cClose) in new[]
    {
        ("en-US",
         "Some text could not be saved",
         "One text box on this page could not be saved. If you leave now, what you typed in it since it was last saved will be gone. Stay to copy it first.",
         "Stay on page", "Leave anyway",
         "Some text could not be saved",
         "One text box on this page could not be saved. If you close Quill now, what you typed in it since it was last saved will be gone. Stay to copy it first.",
         "Stay in Quill", "Close anyway"),
        ("tr",
         "Baz\u0131 metinler kaydedilemedi",
         "Bu sayfadaki bir metin kutusu kaydedilemedi. \u015eimdi ayr\u0131l\u0131rsan\u0131z, son kay\u0131ttan beri bu kutuya yazd\u0131klar\u0131n\u0131z kaybolur. \u00d6nce kopyalamak i\u00e7in sayfada kal\u0131n.",
         "Sayfada kal", "Yine de ayr\u0131l",
         "Baz\u0131 metinler kaydedilemedi",
         "Bu sayfadaki bir metin kutusu kaydedilemedi. Quill'i \u015fimdi kapat\u0131rsan\u0131z, son kay\u0131ttan beri bu kutuya yazd\u0131klar\u0131n\u0131z kaybolur. \u00d6nce kopyalamak i\u00e7in Quill'de kal\u0131n.",
         "Quill'de kal", "Yine de kapat"),
        ("it",
         "Non \u00e8 stato possibile salvare parte del testo",
         "Non \u00e8 stato possibile salvare una casella di testo in questa pagina. Se esci ora, quello che hai scritto nella casella dall'ultimo salvataggio andr\u00e0 perso. Resta per copiarlo prima.",
         "Resta nella pagina", "Esci comunque",
         "Non \u00e8 stato possibile salvare parte del testo",
         "Non \u00e8 stato possibile salvare una casella di testo in questa pagina. Se chiudi Quill ora, quello che hai scritto nella casella dall'ultimo salvataggio andr\u00e0 perso. Resta per copiarlo prima.",
         "Resta in Quill", "Chiudi comunque"),
    })
    {
        string resw = Src("src", "Quill", "Strings", lang, "Resources.resw");
        bool okResw =
            resw.Contains($"<data name=\"Dialog.TextFlushLeave.Title\" xml:space=\"preserve\">\n    <value>{lTitle}</value>") &&
            resw.Contains($"<data name=\"Dialog.TextFlushLeave.Body\" xml:space=\"preserve\">\n    <value>{lBody}</value>") &&
            resw.Contains($"<data name=\"Dialog.TextFlushLeave.Stay\" xml:space=\"preserve\">\n    <value>{lStay}</value>") &&
            resw.Contains($"<data name=\"Dialog.TextFlushLeave.Leave\" xml:space=\"preserve\">\n    <value>{lLeave}</value>") &&
            resw.Contains($"<data name=\"Dialog.TextFlushClose.Title\" xml:space=\"preserve\">\n    <value>{cTitle}</value>") &&
            resw.Contains($"<data name=\"Dialog.TextFlushClose.Body\" xml:space=\"preserve\">\n    <value>{cBody}</value>") &&
            resw.Contains($"<data name=\"Dialog.TextFlushClose.Stay\" xml:space=\"preserve\">\n    <value>{cStay}</value>") &&
            resw.Contains($"<data name=\"Dialog.TextFlushClose.Close\" xml:space=\"preserve\">\n    <value>{cClose}</value>");
        Check($"pin 20.10 (round 4b L1/L3): {lang} Resources.resw contains all 8 leave/close dialog keys with exact owner-approved wording", okResw);
    }
    Check("pin 20.10 (round 4b L1/L2): zero bare SwitchToPage( calls remain; every user navigation, create, import, and delete route goes through the leave gate BEFORE mutating or deleting",
          CountOccurrences(main, "SwitchToPage(") == 0 &&
          CountOccurrences(main, "SwitchToPageUserAsync(") == 9 &&
          CountOccurrences(main, "GateLeaveCurrentPageAsync(") == 9 &&
          CountOccurrences(main, "ConfirmLeaveForDeleteAsync(") == 7 &&
          CountOccurrences(main, "SwitchToPageInternal(") == 17 &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(nb)) return;\n                if (!LibraryStore.DeleteNotebook(_library, nb))") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(sec)) return;\n                var owner =") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(pg)) return;\n                var (nb2, sec2) =") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(nb)) return;\n            if (!LibraryStore.DeleteNotebook(_library, nb))") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(s0)) return;\n                if (!LibraryStore.DeleteSection(_library, nb, s0))") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(pg)) return;\n            var (delNb, _) = FindContext(pg);") &&
          main.Contains("if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;\n        var nb = new Notebook") &&
          main.Contains("if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;\n        var sec = new Section") &&
          main.Contains("if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;\n        var pg = NewPage(name);") &&
          main.Contains("if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;\n\n            ShowStatus(\"Importing PDF") &&
          main.Contains("await dlg.ShowAsync();\n        if (chosen != null)"));
    Check("pin 20.10 (round 4b L1/L3): SwitchToPageInternal and RunForeignMerge block page switch/teardown while a leave/close dialog is open; export loops stop with Stopped if SwitchToPageInternal returns false",
          main.Contains("private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)\n    {\n        if (_leaveOrCloseDialogOpen) return false;") &&
          main.Contains("if (_curPage != null && changed.Contains(_curPage.Id) && !_leaveOrCloseDialogOpen)") &&
          CountOccurrences(main, "if (!SwitchToPageInternal(") == 4 &&
          CountOccurrences(main, "NotifyTextFlushStopped(_curPage?.Id ?? Guid.Empty);") == 3);
    Check("pin 20.10 (round 4b L3): every close route (AppWindow.Closing, WinClose_Click, LoadQuit_Click) goes through the L3 gate BEFORE any save, recording stop, or Closed teardown; Stay is DefaultButton=Close (Esc stays); OnSessionEndMessage sets _sessionEnding",
          main.Contains("try { AppWindow.Closing += OnAppWindowClosing; } catch { }") &&
          main.Contains("private async void LoadQuit_Click(object sender, RoutedEventArgs e) => await RequestWindowCloseAsync();") &&
          main.Contains("private async void WinClose_Click(object sender, RoutedEventArgs e) => await RequestWindowCloseAsync();") &&
          CountOccurrences(main, "Close();") == 4 &&
          main.Contains("web?.Close();") &&
          main.Contains("_audioPlayer.Close();") &&
          main.Contains("PrimaryButtonText = Loc.T(proceedKey),\n                CloseButtonText = Loc.T(stayKey),\n                DefaultButton = ContentDialogButton.Close,") &&
          main.Contains("onStay: () => Surface.FocusUnflushableTextBox()") &&
          main.Contains("_sessionEnding = true;"));
    Check("pin 20.10 (gallery stay): GateLeaveCurrentPageAsync onStay closes the gallery if visible before focusing the unflushable text box, and every gallery leave route goes through GateLeaveCurrentPageAsync",
          main.Contains("onStay: () =>\n            {\n                if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();\n                Surface.FocusUnflushableTextBox();\n            }") &&
          main.Contains("var res = await OpenNotebookAsync(nb);\n            if (res == LeavePageResult.Stay) return;") &&
          main.Contains("var res = await SwitchToPageUserAsync(nb, sec, pg, beforeSwitch: BuildTree);\n            if (res == LeavePageResult.Stay) return;") &&
          main.Contains("var res = await SwitchToPageUserAsync(target.nb, target.sec!, target.pg);\n                if (res == LeavePageResult.Stay) return;") &&
          main.Contains("var res = await SwitchToPageUserAsync(nb!, sec!, pg, beforeSwitch: BuildTree);\n        if (res == LeavePageResult.Stay) return;") &&
          main.Contains("if (await SwitchToPageUserAsync(hit.Nb, hit.Sec, hit.Page, beforeSwitch: BuildTree) != LeavePageResult.Proceed)") &&
          main.Contains("if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;\n        var pg = NewPage(name);"));
    Check("pin 20.10 (gallery search): SearchResult_Click hides the search flyout and calls CloseGallery() when the gallery is visible on the already-open (Nothing) path and on the Proceed path, the Proceed path before the jump-to-hit code; Stay hides the flyout only",
          main.Contains("== LeavePageDecision.Nothing)\n        {\n            // the page is already open: just put the gallery and the flyout away, no reload\n            SearchBtn.Flyout?.Hide();\n            if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();\n            return;\n        }") &&
          main.Contains("!= LeavePageResult.Proceed)\n        {\n            SearchBtn.Flyout?.Hide();   // Stay: the gallery close already happened in onStay\n            return;\n        }") &&
          main.IndexOf("SearchBtn.Flyout?.Hide();\n        if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();\n\n        // jump to the exact spot", StringComparison.Ordinal) is int jp && jp > 0 &&
          main.IndexOf("// jump to the exact spot the text was found (#46)", StringComparison.Ordinal) > jp);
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
    Check("pin f11 (e): the window says what the load really did (StatusLine) and logs re-pointed and left-alone pages",
          main.Contains("AudioTakeAdoption.Announce(rec, said => ShowProblem(said));") && main.Contains("foreach (var r in rec.Repointed)") && main.Contains("foreach (var l in rec.LeftAlone)") &&
          store.Contains("if (RecoveredTakes.ChangedModel) PendingImportSave = true;"));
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

    // round 2, items 4-6: what the veil offers, and the words
    Check("pin k4 (round 3): the veil takes its title, hint and every button from LibraryStore.VeilFor(kind), and ShowLibraryError is handed the load's own issue",
          main.Contains("var veil = LibraryStore.VeilFor(kind);") &&
          main.Contains("LoadRetryBtn.Visibility = veil.Retry ? Visibility.Visible : Visibility.Collapsed;") &&
          main.Contains("LoadChooseBtn.Visibility = veil.Choose ? Visibility.Visible : Visibility.Collapsed;") &&
          main.Contains("LoadAdoptBtn.Visibility = veil.Adopt ? Visibility.Visible : Visibility.Collapsed;") &&
          main.Contains("LoadKeepBtn.Visibility = veil.Keep ? Visibility.Visible : Visibility.Collapsed;") &&
          main.Contains("LoadFolderBtn.Visibility = veil.Folder ? Visibility.Visible : Visibility.Collapsed;") &&
          main.Contains("LoadingErrorTitle.Text = veil.Title switch") && main.Contains("LoadingErrorHint.Text = veil.Hint switch") &&
          main.Contains("ShowLibraryError(LibraryStore.LoadError ?? \"The library file could not be read.\", LibraryStore.LoadIssue);"));
    Check("pin k4 (round 3): the store's adapter hands the decision its own facts, un-negated",
          store.Contains("folder: kind == LoadIssueKind.FolderNotFound,") && store.Contains("parked: kind == LoadIssueKind.ParkedCopyNewer,") &&
          store.Contains("readError: kind == LoadIssueKind.ReadError || kind == LoadIssueKind.SettingsReadError,") &&
          store.Contains("parkedHasLibrary: ParkedCopyHasLibrary,") && store.Contains("parkedUnreadable: ParkedCopyUnreadable,") &&
          store.Contains("folderStopExists: FolderStopExists);"));
    Check("pin k6: the new-library confirmation takes its words from the store, and Open the folder opens the folder the stop named",
          main.Contains("Text = LibraryStore.NewLibraryHereText(folder),") && main.Contains("LibraryStore.FolderStopExists && !string.IsNullOrWhiteSpace(LibraryStore.FolderStopPath)") &&
          main.Contains("LoadFolderBtn.Visibility = veil.Folder ? Visibility.Visible : Visibility.Collapsed;"));
    Check("pin k7: the read-error text is told whether library.json existed",
          store.Contains("afterPrimaryFailed: true, primaryExists: primaryExists)"));

    // finding 17
    Check("pin f17: Try again forgets the cached settings (ResetPendingLoad) before reloading",
          main.Contains("LibraryStore.ResetPendingLoad();   // really re-read the disk"));
    Check("pin f17: the veil's new buttons may take focus before the library is ready",
          main.Contains("ReferenceEquals(f, LoadChooseBtn)") && main.Contains("ReferenceEquals(f, LoadAdoptBtn)") && main.Contains("ReferenceEquals(f, LoadKeepBtn)"));
    Check("pin f17: the window shows the backup notice in a dialog", main.Contains("_ = ShowLoadNoticeAsync(notice);"));
});

// ---------------------------------------------------------------------------
// 8. TEXT FLUSH SAFETY (audit item 20.10)
// ---------------------------------------------------------------------------
Run("text-flush-safety", () =>
{
    // flush ok -> save runs, problem not logged
    int flushCalls = 0;
    bool saved = false;
    Exception? loggedEx = null;
    TextFlushSafety.FlushAndSave(
        () => flushCalls++,
        () => saved = true,
        ex => loggedEx = ex);
    Check("flush-save: flush ok calls flush once", flushCalls == 1);
    Check("flush-save: flush ok calls save", saved);
    Check("flush-save: flush ok does not log problem", loggedEx == null);

    // flush throws -> problem logged, save STILL runs, exception does NOT escape
    flushCalls = 0;
    saved = false;
    loggedEx = null;
    bool flushEscaped = false;
    var flushBoom = new InvalidOperationException("RichEdit COM failure");
    try
    {
        TextFlushSafety.FlushAndSave(
            () => { flushCalls++; throw flushBoom; },
            () => saved = true,
            ex => loggedEx = ex);
    }
    catch (Exception ex) when (ReferenceEquals(ex, flushBoom))
    {
        flushEscaped = true;
    }
    Check("flush-save: flush throws called flush once", flushCalls == 1);
    Check("flush-save: flush throws does not let exception escape", !flushEscaped);
    Check("flush-save: flush throws logged problem once", ReferenceEquals(loggedEx, flushBoom));
    Check("flush-save: flush throws STILL runs save", saved);

    // save throws -> exception propagates to caller, logProblem not called
    flushCalls = 0;
    loggedEx = null;
    var saveBoom = new IOException("Disk write failure");
    bool saveThrew = false;
    try
    {
        TextFlushSafety.FlushAndSave(
            () => flushCalls++,
            () => throw saveBoom,
            ex => loggedEx = ex);
    }
    catch (IOException ex) when (ReferenceEquals(ex, saveBoom))
    {
        saveThrew = true;
    }
    Check("flush-save: save throws keeps today's behaviour (propagates)", saveThrew);
    Check("flush-save: save throws does not call logProblem", loggedEx == null);

    // flush throws AND save throws -> problem logged, save runs, save exception propagates
    loggedEx = null;
    saveThrew = false;
    try
    {
        TextFlushSafety.FlushAndSave(
            () => throw flushBoom,
            () => throw saveBoom,
            ex => loggedEx = ex);
    }
    catch (IOException ex) when (ReferenceEquals(ex, saveBoom))
    {
        saveThrew = true;
    }
    catch (Exception ex) when (ReferenceEquals(ex, flushBoom))
    {
        // mutant let flush exception escape instead of running save
    }
    Check("flush-save: flush throws and save throws logs flush problem", ReferenceEquals(loggedEx, flushBoom));
    Check("flush-save: flush throws and save throws propagates save exception", saveThrew);

    // B1: logProblem itself throwing must NOT skip save and must NOT escape
    saved = false;
    bool loggerEscaped = false;
    bool? loggerThrowOutcome = null;
    int loggerThrowOutcomeCalls = 0;
    try
    {
        TextFlushSafety.FlushAndSave(
            () => throw flushBoom,
            () => saved = true,
            _ => throw new IOException("crash.log full"),
            ok => { loggerThrowOutcome = ok; loggerThrowOutcomeCalls++; });
    }
    catch
    {
        loggerEscaped = true;
    }
    Check("flush-save (B1): throwing logProblem does not escape", !loggerEscaped);
    Check("flush-save (B1): throwing logProblem STILL runs save", saved);
    Check("flush-save (B1): throwing logProblem still reports flushOk == false once (R2_M02)", loggerThrowOutcome == false && loggerThrowOutcomeCalls == 1);

    // Round 2 (M02 / M07): 4-arg FlushAndSave on a clean flush reports flushOk == true in order flush -> save -> outcome
    var cleanOrder = new List<string>();
    bool? cleanOutcome = null;
    TextFlushSafety.FlushAndSave(
        () => cleanOrder.Add("flush"),
        () => cleanOrder.Add("save"),
        _ => cleanOrder.Add("log"),
        ok => { cleanOutcome = ok; cleanOrder.Add("outcome"); });
    Check("flush-save (B1): 4-arg FlushAndSave on clean flush reports flushOk == true", cleanOutcome == true);
    Check("flush-save (B1): 4-arg FlushAndSave on clean flush runs flush, then save, then outcome", string.Join(",", cleanOrder) == "flush,save,outcome");

    // Round 2 (Minor 3): throwing onFlushOutcome must NOT escape after save()
    bool outcomeThrowSaved = false, outcomeEscaped = false;
    try
    {
        TextFlushSafety.FlushAndSave(
            () => { },
            () => outcomeThrowSaved = true,
            _ => { },
            _ => throw new InvalidOperationException("dispatcher dead"));
    }
    catch
    {
        outcomeEscaped = true;
    }
    Check("flush-save (round 2): throwing onFlushOutcome does not escape after save", !outcomeEscaped && outcomeThrowSaved);

    // Round 2 (Item 2): TryFlush for non-save flush paths (export, merge, undo, text layer rebuild, AI context)
    var tfCleanOrder = new List<string>();
    Exception? tfCleanLogged = null;
    bool? tfCleanOutcome = null;
    bool tfCleanRet = TextFlushSafety.TryFlush(
        () => tfCleanOrder.Add("flush"),
        ex => tfCleanLogged = ex,
        ok => { tfCleanOutcome = ok; tfCleanOrder.Add("outcome"); });
    Check("try-flush: clean flush returns true and reports true without logging",
          tfCleanRet && tfCleanLogged == null && tfCleanOutcome == true && string.Join(",", tfCleanOrder) == "flush,outcome");

    Exception? tfBoomLogged = null;
    int tfBoomLogCalls = 0;
    bool? tfBoomOutcome = null;
    int tfBoomOutcomeCalls = 0;
    bool tfBoomEscaped = false;
    bool tfBoomRet = true;
    try
    {
        tfBoomRet = TextFlushSafety.TryFlush(
            () => throw flushBoom,
            ex => { tfBoomLogged = ex; tfBoomLogCalls++; },
            ok => { tfBoomOutcome = ok; tfBoomOutcomeCalls++; });
    }
    catch { tfBoomEscaped = true; }
    Check("try-flush: throwing flush does not escape", !tfBoomEscaped);
    Check("try-flush: throwing flush logs problem once (R2_M08)", ReferenceEquals(tfBoomLogged, flushBoom) && tfBoomLogCalls == 1);
    Check("try-flush: throwing flush returns false and reports false once (R2_M18)", !tfBoomRet && tfBoomOutcome == false && tfBoomOutcomeCalls == 1);

    bool tfLogEscaped = false;
    bool? tfLogOutcome = null;
    bool tfLogRet = true;
    try
    {
        tfLogRet = TextFlushSafety.TryFlush(
            () => throw flushBoom,
            _ => throw new IOException("crash.log locked"),
            ok => tfLogOutcome = ok);
    }
    catch { tfLogEscaped = true; }
    Check("try-flush: throwing logProblem does not escape and still reports false", !tfLogEscaped && !tfLogRet && tfLogOutcome == false);

    bool tfOutcomeEscaped = false;
    bool tfOutcomeRet = true;
    try
    {
        tfOutcomeRet = TextFlushSafety.TryFlush(
            () => throw flushBoom,
            _ => { },
            _ => throw new InvalidOperationException("notice callback threw"));
    }
    catch { tfOutcomeEscaped = true; }
    Check("try-flush: throwing onFlushOutcome does not escape", !tfOutcomeEscaped && !tfOutcomeRet);

    // B2: FlushAll keeps flushing every box on failure, keeps failing boxes' previous values, and throws AggregateException naming count
    var rtfMap = new Dictionary<int, string> { [0] = "before-0", [1] = "before-1", [2] = "before-2", [3] = "before-3" };
    AggregateException? agg = null;
    try
    {
        TextFlushSafety.FlushAll(new[] { 0, 1, 2, 3 }, i =>
        {
            if (i == 0 || i == 2) throw new InvalidOperationException($"box-{i}-boom");
            rtfMap[i] = $"after-{i}";
        });
    }
    catch (Exception ex)
    {
        agg = ex as AggregateException;
    }
    Check("flush-all (B2): throwing boxes produce AggregateException", agg != null);
    Check("flush-all (B2): AggregateException names how many boxes failed", agg?.Message.Contains("2 text boxes failed", StringComparison.Ordinal) == true);
    Check("flush-all (B2): AggregateException collects all box exceptions", agg?.InnerExceptions.Count == 2);
    Check("flush-all (B2): subsequent box after throwing box still flushes", rtfMap[1] == "after-1" && rtfMap[3] == "after-3");
    Check("flush-all (B2): failing boxes keep their previous Rtf (never emptied)", rtfMap[0] == "before-0" && rtfMap[2] == "before-2");

    // Round 2 (M13): singular failure wording + healthy boxes on both sides still flush
    var singleMap = new Dictionary<int, string> { [0] = "before-0", [1] = "before-1", [2] = "before-2" };
    AggregateException? singleAgg = null;
    try
    {
        TextFlushSafety.FlushAll(new[] { 0, 1, 2 }, i =>
        {
            if (i == 1) throw new InvalidOperationException("box-1-boom");
            singleMap[i] = $"after-{i}";
        });
    }
    catch (Exception ex)
    {
        singleAgg = ex as AggregateException;
    }
    Check("flush-all (B2): 1 throwing box formats singular '1 text box failed to flush.' and still flushes healthy boxes",
          singleAgg != null &&
          singleAgg.InnerExceptions.Count == 1 &&
          singleAgg.Message.Contains("1 text box failed to flush.", StringComparison.Ordinal) &&
          singleMap[0] == "after-0" && singleMap[1] == "before-1" && singleMap[2] == "after-2");

    Exception? cleanEx = null;
    var cleanMap = new Dictionary<int, string> { [0] = "a", [1] = "b" };
    try
    {
        TextFlushSafety.FlushAll(new[] { 0, 1 }, i => cleanMap[i] = cleanMap[i] + "-ok");
    }
    catch (Exception ex) { cleanEx = ex; }
    Check("flush-all (B2): clean flush throws nothing and updates all boxes", cleanEx == null && cleanMap[0] == "a-ok" && cleanMap[1] == "b-ok");

    // B3: TextFlushNoticePolicy & DispatchNotice (once per page until flush succeeds, never on close/shutdown, never from background thread)
    Check("flush-notice (R2_M19): FlushFailedNoticeKey and MessageKey equal Status.TextFlushFailed",
          TextFlushSafety.FlushFailedNoticeKey == "Status.TextFlushFailed" &&
          TextFlushNoticePolicy.MessageKey == "Status.TextFlushFailed");
    var notice = new TextFlushNoticePolicy();
    var pA = Guid.NewGuid();
    var pB = Guid.NewGuid();
    Check("flush-notice (B3): first failure on page A notifies", notice.RecordOutcome(pA, flushSucceeded: false, allowUiNotice: true));
    Check("flush-notice (B3): repeat failure on page A suppresses second notice", !notice.RecordOutcome(pA, flushSucceeded: false, allowUiNotice: true));
    Check("flush-notice (B3): failure on page B notifies independently", notice.RecordOutcome(pB, flushSucceeded: false, allowUiNotice: true));
    Check("flush-notice (B3): clean flush on page A clears notified flag without notifying", !notice.RecordOutcome(pA, flushSucceeded: true, allowUiNotice: true));
    Check("flush-notice (B3): clean flush on page A does NOT clear page B's suppression (M15)", !notice.RecordOutcome(pB, flushSucceeded: false, allowUiNotice: true));
    Check("flush-notice (B3): failure on page A after succeeding flush notifies again", notice.RecordOutcome(pA, flushSucceeded: false, allowUiNotice: true));
    Check("flush-notice (B3): Guid.Empty never notifies on failure (M18)", !notice.RecordOutcome(Guid.Empty, flushSucceeded: false, allowUiNotice: true));

    var pQuietReset = Guid.NewGuid();
    Check("flush-notice (R2_M20): first failure on page notifies before quiet clean flush", notice.RecordOutcome(pQuietReset, flushSucceeded: false, allowUiNotice: true));
    Check("flush-notice (R2_M20): clean flush with allowUiNotice=false still clears notified state", !notice.RecordOutcome(pQuietReset, flushSucceeded: true, allowUiNotice: false));
    Check("flush-notice (R2_M20): failure after quiet clean flush notifies again", notice.RecordOutcome(pQuietReset, flushSucceeded: false, allowUiNotice: true));

    var pClose = Guid.NewGuid();
    Check("flush-notice (B3): closing/shutdown suppresses notice", !notice.RecordOutcome(pClose, flushSucceeded: false, allowUiNotice: false));
    Check("flush-notice (B3): close suppression did not consume page's notice slot if session continues", notice.RecordOutcome(pClose, flushSucceeded: false, allowUiNotice: true));

    int shownOnUi = 0;
    bool closingFlag = false;
    var routeUi = TextFlushNoticePolicy.DispatchNotice(
        onOwnerThread: true,
        () => closingFlag,
        () => shownOnUi++,
        _ => true);
    Check("flush-notice (B3): DispatchNotice runs inline on UI thread when not closing", routeUi == UiRoute.RanHere && shownOnUi == 1);

    Action? queuedNotice = null;
    var routeBg = TextFlushNoticePolicy.DispatchNotice(
        onOwnerThread: false,
        () => closingFlag,
        () => shownOnUi++,
        work => { queuedNotice = work; return true; });
    Check("flush-notice (B3): DispatchNotice off UI thread posts and does NOT invoke ShowStatus immediately", routeBg == UiRoute.Posted && shownOnUi == 1 && queuedNotice != null);
    queuedNotice?.Invoke();
    Check("flush-notice (B3): posted notice invokes ShowStatus on UI pump when still open", shownOnUi == 2);

    closingFlag = true;
    queuedNotice = null;
    TextFlushNoticePolicy.DispatchNotice(
        onOwnerThread: false,
        () => closingFlag,
        () => shownOnUi++,
        work => { queuedNotice = work; return true; });
    queuedNotice?.Invoke();
    Check("flush-notice (B3): posted notice is skipped if window started closing before pump", shownOnUi == 2);

    // Round 3: abort decisions for each class of operation (in-page, save/forced-reload, export/AI) & Major 2 notice hold
    Check("flush-abort (round 3): ShouldProceed aborts InPageRebuildOrSnapshot on failed flush and continues on clean flush",
          !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, flushOk: false) &&
          TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, flushOk: true));
    Check("flush-abort (round 3): ShouldProceed aborts ExportOrAiSwitch on failed flush and continues on clean flush",
          !TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, flushOk: false) &&
          TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, flushOk: true));
    Check("flush-abort (round 3): ShouldProceed continues SaveOrForcedReload on both failed and clean flush",
          TextFlushSafety.ShouldProceed(TextFlushOp.SaveOrForcedReload, flushOk: false) &&
          TextFlushSafety.ShouldProceed(TextFlushOp.SaveOrForcedReload, flushOk: true));

    // Behavioural proof: in-page operation stops on failed flush (live text kept, no teardown, no stale undo snapshot, notice once)
    var r3Notice = new TextFlushNoticePolicy();
    var r3Page = Guid.NewGuid();
    string liveBox = "v2-live-typed";
    string modelBox = "v1-last-good";
    string? undoSnapshot = null;
    bool toreDown = false;
    int r3NoticeCount = 0;
    bool inPageRan = TextFlushSafety.FlushThen(
        TextFlushOp.InPageRebuildOrSnapshot,
        () => TextFlushSafety.FlushAll(new[] { "broken" }, _ => throw new InvalidOperationException("COM gone")),
        () => { undoSnapshot = modelBox; toreDown = true; liveBox = modelBox; },
        _ => { },
        ok => { if (r3Notice.RecordOutcome(r3Page, ok, allowUiNotice: true)) r3NoticeCount++; });
    Check("flush-abort (round 3): in-page op stops on failed flush — live text kept, no teardown, no stale undo snapshot, notice once",
          !inPageRan && liveBox == "v2-live-typed" && modelBox == "v1-last-good" && undoSnapshot == null && !toreDown && r3NoticeCount == 1);

    // Second failing in-page op on same page still stops and does NOT repeat the notice
    bool inPageRan2 = TextFlushSafety.FlushThen(
        TextFlushOp.InPageRebuildOrSnapshot,
        () => throw new InvalidOperationException("COM still gone"),
        () => { toreDown = true; },
        _ => { },
        ok => { if (r3Notice.RecordOutcome(r3Page, ok, allowUiNotice: true)) r3NoticeCount++; });
    Check("flush-abort (round 3): repeat failed in-page op still stops and suppresses repeat notice", !inPageRan2 && !toreDown && r3NoticeCount == 1);

    // Behavioural proof: export / AI page-switch stops on failed flush before switching pages
    bool switchedPage = false;
    bool exportRan = TextFlushSafety.FlushThen(
        TextFlushOp.ExportOrAiSwitch,
        () => throw new InvalidOperationException("COM gone"),
        () => { switchedPage = true; liveBox = modelBox; },
        _ => { },
        ok => { if (r3Notice.RecordOutcome(r3Page, ok, allowUiNotice: true)) r3NoticeCount++; });
    Check("flush-abort (round 3): export/AI op stops before page switch on failed flush and keeps live text",
          !exportRan && !switchedPage && liveBox == "v2-live-typed");

    // Behavioural proof: save / forced reload keeps going on failed flush (healthy boxes flush, broken keeps v1, save still runs)
    var saveModels = new Dictionary<string, string> { ["healthy"] = "h-v1", ["broken"] = "b-v1" };
    bool saveRan = false;
    var savePage = Guid.NewGuid();
    int saveNoticeCount = 0;
    bool saveProceeded = TextFlushSafety.FlushThen(
        TextFlushOp.SaveOrForcedReload,
        () => TextFlushSafety.FlushAll(new[] { "broken", "healthy" }, k =>
        {
            if (k == "broken") throw new InvalidOperationException("COM gone");
            saveModels[k] = "h-v2";
        }),
        () => { saveRan = true; },
        _ => { },
        ok => { if (r3Notice.RecordOutcome(savePage, ok, allowUiNotice: true)) saveNoticeCount++; });
    Check("flush-abort (round 3): save/forced reload still runs on failed flush, saves healthy box, keeps broken v1, notices once",
          saveProceeded && saveRan && saveModels["healthy"] == "h-v2" && saveModels["broken"] == "b-v1" && saveNoticeCount == 1);

    // Clean flush lets both in-page and export operations run
    bool cleanInPageOpRan = false, cleanExportOpRan = false;
    bool cleanInPageRan = TextFlushSafety.FlushThen(TextFlushOp.InPageRebuildOrSnapshot, () => { }, () => cleanInPageOpRan = true, _ => { });
    bool cleanExportRan = TextFlushSafety.FlushThen(TextFlushOp.ExportOrAiSwitch, () => { }, () => cleanExportOpRan = true, _ => { });
    Check("flush-abort (round 3): clean flush allows in-page and export ops to proceed", cleanInPageRan && cleanInPageOpRan && cleanExportRan && cleanExportOpRan);

    // Major 2: status notice hold window prevents same-moment overwrite by ordinary status
    var holdPolicy = new TextFlushNoticePolicy();
    var t0 = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);
    var pHoldA = Guid.NewGuid();
    var pHoldB = Guid.NewGuid();
    Check("flush-notice (Major 2): ordinary status allowed before any flush warning", holdPolicy.MayShowOrdinaryStatus(t0));
    Check("flush-notice (Major 2): failure on page A notifies", holdPolicy.RecordOutcome(pHoldA, flushSucceeded: false, allowUiNotice: true));
    holdPolicy.RecordNoticeShown(pHoldA, t0);
    Check("flush-notice (Major 2): ordinary status suppressed at same moment (t0) and inside hold window",
          !holdPolicy.MayShowOrdinaryStatus(t0) &&
          !holdPolicy.MayShowOrdinaryStatus(t0 + TextFlushNoticePolicy.NoticeHoldWindow - TimeSpan.FromMilliseconds(1)));
    holdPolicy.RecordOutcome(pHoldB, flushSucceeded: true, allowUiNotice: true);
    Check("flush-notice (Major 2): clean flush on OTHER page B does not clear page A's active notice hold",
          !holdPolicy.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(1)));
    Check("flush-notice (Major 2): ordinary status allowed again once NoticeHoldWindow elapses",
          holdPolicy.MayShowOrdinaryStatus(t0 + TextFlushNoticePolicy.NoticeHoldWindow));
    holdPolicy.RecordNoticeShown(pHoldA, t0 + TimeSpan.FromSeconds(10));
    holdPolicy.RecordOutcome(pHoldA, flushSucceeded: true, allowUiNotice: true);
    Check("flush-notice (Major 2): clean flush on SAME page A immediately clears page A's notice hold",
          holdPolicy.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(10.5)));

    // Round 4a (Argon Minor 3: R3_A01..R3_A04 by behaviour)
    var holdPin = new TextFlushNoticePolicy();
    holdPin.RecordNoticeShown(pHoldA, t0);
    Check("flush-notice (R3_A01/R3_A02): NoticeHoldWindow is pinned at exactly 3 s by behaviour (held at 2.5 s and 2.999 s, open at 3.0 s)",
          !holdPin.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(2.5)) &&
          !holdPin.MayShowOrdinaryStatus(t0 + TimeSpan.FromMilliseconds(2999)) &&
          holdPin.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(3)));
    Check("flush-abort (R3_A03): ShouldProceed default arm fails safe (returns flushOk for unknown TextFlushOp)",
          !TextFlushSafety.ShouldProceed((TextFlushOp)999, flushOk: false) &&
          TextFlushSafety.ShouldProceed((TextFlushOp)999, flushOk: true));
    var emptyHold = new TextFlushNoticePolicy();
    emptyHold.RecordNoticeShown(Guid.Empty, t0);
    emptyHold.RecordOutcome(Guid.Empty, flushSucceeded: true, allowUiNotice: true);
    Check("flush-notice (R3_A04): RecordOutcome(Guid.Empty, true, true) does NOT clear hold via Guid.Empty match",
          !emptyHold.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(1)));

    // Round 4a (R2: Status.TextFlushStopped — every stop, not once per page, does not count as TextFlushFailed)
    Check("flush-stopped (R2): FlushStoppedNoticeKey and StoppedMessageKey equal Status.TextFlushStopped",
          TextFlushSafety.FlushStoppedNoticeKey == "Status.TextFlushStopped" &&
          TextFlushNoticePolicy.StoppedMessageKey == "Status.TextFlushStopped");
    var stopPol = new TextFlushNoticePolicy();
    var pStop = Guid.NewGuid();
    Check("flush-stopped (R2): RecordStopped notifies EVERY time when open and suppresses on close/session end",
          stopPol.RecordStopped(allowUiNotice: true) &&
          stopPol.RecordStopped(allowUiNotice: true) &&
          stopPol.RecordStopped(allowUiNotice: true) &&
          !stopPol.RecordStopped(allowUiNotice: false));
    stopPol.RecordStoppedShown(pStop, t0);
    Check("flush-stopped (R2): stopped line does NOT consume page's TextFlushFailed slot and holds for 3 s",
          !stopPol.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(2.5)) &&
          stopPol.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(3)) &&
          !stopPol.OnWriteErrorDetected(t0 + TimeSpan.FromSeconds(1)) &&
          stopPol.RecordOutcome(pStop, flushSucceeded: false, allowUiNotice: true, writeErrorActive: false));

    // Round 4a (R4: Save failed / WriteError — never show "Everything else was saved." while WriteError is set)
    var r4Pol = new TextFlushNoticePolicy();
    var pR4 = Guid.NewGuid();
    Check("flush-r4: when WriteError is set, TextFlushFailed is NOT shown and page is NOT counted as told",
          !r4Pol.RecordOutcome(pR4, flushSucceeded: false, allowUiNotice: true, writeErrorActive: true) &&
          r4Pol.RecordOutcome(pR4, flushSucceeded: false, allowUiNotice: true, writeErrorActive: false));
    var r4Pol2 = new TextFlushNoticePolicy();
    var pR4b = Guid.NewGuid();
    Check("flush-r4: first clean-disk failed flush tells page once",
          r4Pol2.RecordOutcome(pR4b, flushSucceeded: false, allowUiNotice: true, writeErrorActive: false));
    r4Pol2.RecordNoticeShown(pR4b, t0);
    Check("flush-r4: learning WriteError while TextFlushFailed is up invalidates hold immediately and untells page for next working save",
          r4Pol2.OnWriteErrorDetected(t0 + TimeSpan.FromSeconds(1)) &&
          r4Pol2.MayShowOrdinaryStatus(t0 + TimeSpan.FromSeconds(1)) &&
          r4Pol2.RecordOutcome(pR4b, flushSucceeded: false, allowUiNotice: true, writeErrorActive: false));

    // Round 4a (R3: StatusLineQueue — wait-then-show, FIFO serious, latest ordinary, dedup, no jumping, 6 s action button, R4 replacement, close drop)
    var q = new StatusLineQueue();
    var pQ = Guid.NewGuid();
    var qFlush = new StatusEntry("TextFlushFailed", StatusSeverity.Serious, Kind: StatusEntryKind.TextFlushFailed, PageId: pQ);
    var res0 = q.Submit(qFlush, t0, closingOrSessionEnd: false);
    Check("status-queue (R3): initial TextFlushFailed shows immediately for 3 s",
          res0.Outcome == StatusSubmitOutcome.ShownNow && res0.ToShow == qFlush && qFlush.Duration == TimeSpan.FromSeconds(3));

    int actionClicks = 0;
    var sRepair = new StatusEntry("RepairNotice", StatusSeverity.Serious, Kind: StatusEntryKind.Serious);
    var sConflict = new StatusEntry("ConflictWarning", StatusSeverity.Serious, Kind: StatusEntryKind.Serious);
    var sLayer = new StatusEntry("Layer hidden", StatusSeverity.Serious, "Show it", () => actionClicks++, StatusEntryKind.Serious);
    var oFirst = new StatusEntry("Synced changes.", StatusSeverity.Ordinary, Kind: StatusEntryKind.Ordinary);
    var oLatest = new StatusEntry("Dark mode on.", StatusSeverity.Ordinary, Kind: StatusEntryKind.Ordinary);

    var rRep = q.Submit(sRepair, t0 + TimeSpan.FromSeconds(0.5), false);
    var rRepDup = q.Submit(new StatusEntry("RepairNotice", StatusSeverity.Serious, Kind: StatusEntryKind.Serious), t0 + TimeSpan.FromSeconds(0.6), false);
    var rOrd1 = q.Submit(oFirst, t0 + TimeSpan.FromSeconds(0.7), false);
    var rConf = q.Submit(sConflict, t0 + TimeSpan.FromSeconds(1.0), false);
    var rLay = q.Submit(sLayer, t0 + TimeSpan.FromSeconds(1.2), false);
    var rOrd2 = q.Submit(oLatest, t0 + TimeSpan.FromSeconds(2.5), false);

    Check("status-queue (R3): lines during 3 s hold wait (none dropped), duplicate waiting serious line not queued twice, ordinary keeps latest only",
          rRep.Outcome == StatusSubmitOutcome.Queued &&
          rRepDup.Outcome == StatusSubmitOutcome.Queued &&
          rConf.Outcome == StatusSubmitOutcome.Queued &&
          rLay.Outcome == StatusSubmitOutcome.Queued &&
          rOrd1.Outcome == StatusSubmitOutcome.Queued &&
          rOrd2.Outcome == StatusSubmitOutcome.Queued &&
          q.PendingSeriousCount == 3 &&
          q.HasPendingOrdinary);

    // At t0 + 3 s, serious lines drain in FIFO arrival order; a new line arriving while lines are still waiting joins the queue rather than jumping it.
    var pop1 = q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(3), false);
    var sLater = new StatusEntry("Export failed: disk full", StatusSeverity.Serious, Kind: StatusEntryKind.Serious);
    var rJumpAttempt = q.Submit(sLater, t0 + TimeSpan.FromSeconds(3.5), false);
    var oAfter = new StatusEntry("Zoom unlocked.", StatusSeverity.Ordinary, Kind: StatusEntryKind.Ordinary);
    var rOrdAfter = q.Submit(oAfter, t0 + TimeSpan.FromSeconds(3.6), false);
    var pop2 = q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(6), false);
    var pop3 = q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(9), false);
    pop3?.Action?.Invoke();
    var pop4 = q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(15), false);
    var pop5 = q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(18), false);
    var pop6 = q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(21), false);

    Check("status-queue (R3): serious lines drain in arrival order, waiting queue is never jumped, action keeps 6 s and working button, latest ordinary shows last",
          pop1?.Message == "RepairNotice" && pop1.Duration == TimeSpan.FromSeconds(3) &&
          rJumpAttempt.Outcome == StatusSubmitOutcome.Queued &&
          rOrdAfter.Outcome == StatusSubmitOutcome.Queued &&
          pop2?.Message == "ConflictWarning" &&
          pop3?.Message == "Layer hidden" && pop3.ActionLabel == "Show it" && pop3.Duration == TimeSpan.FromSeconds(6) && actionClicks == 1 &&
          pop4?.Message == "Export failed: disk full" &&
          pop5?.Message == "Zoom unlocked." &&
          pop6 == null);

    // R4 in StatusLineQueue: WriteError replaces active TextFlushFailed at once and preserves waiting serious lines
    var qR4 = new StatusLineQueue();
    var pQ4 = Guid.NewGuid();
    qR4.Submit(new StatusEntry("TextFlushFailed", StatusSeverity.Serious, Kind: StatusEntryKind.TextFlushFailed, PageId: pQ4), t0, false);
    qR4.Submit(sRepair, t0 + TimeSpan.FromSeconds(0.5), false);
    var wErr = new StatusEntry("WriteError: disk locked", StatusSeverity.Serious, Kind: StatusEntryKind.WriteError);
    var rWe = qR4.Submit(wErr, t0 + TimeSpan.FromSeconds(1.0), false);
    var afterWe = qR4.OnTimerElapsed(t0 + TimeSpan.FromSeconds(4.0), false);
    Check("status-queue (R4): WriteError replaces active TextFlushFailed at once, reports pageId to untell, and preserves waiting serious lines",
          rWe.Outcome == StatusSubmitOutcome.ShownNow &&
          rWe.ToShow?.Message == "WriteError: disk locked" &&
          rWe.InvalidatedFlushNoticePageId == pQ4 &&
          afterWe?.Message == "RepairNotice");

    // R4 queued TextFlushFailed evicted if WriteError arrives before it reaches screen
    var qR4q = new StatusLineQueue();
    qR4q.Submit(new StatusEntry("Could not capture the page.", StatusSeverity.Serious, Kind: StatusEntryKind.Serious), t0, false);
    qR4q.Submit(new StatusEntry("TextFlushFailed", StatusSeverity.Serious, Kind: StatusEntryKind.TextFlushFailed, PageId: pQ4), t0 + TimeSpan.FromSeconds(0.2), false);
    var rWeQ = qR4q.Submit(wErr, t0 + TimeSpan.FromSeconds(0.4), false);
    var afterCap = qR4q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(3.0), false);
    var afterCap2 = qR4q.OnTimerElapsed(t0 + TimeSpan.FromSeconds(6.0), false);
    Check("status-queue (R4): WriteError evicts queued TextFlushFailed and untells its page so it never appears",
          rWeQ.Outcome == StatusSubmitOutcome.Queued &&
          rWeQ.InvalidatedFlushNoticePageId == pQ4 &&
          afterCap?.Message == "WriteError: disk locked" &&
          afterCap2 == null);

    // Close / session end drops queue and returns Dropped so nothing latches
    var qClose = new StatusLineQueue();
    qClose.Submit(qFlush, t0, false);
    qClose.Submit(sConflict, t0 + TimeSpan.FromSeconds(0.5), false);
    var rClose = qClose.Submit(sRepair, t0 + TimeSpan.FromSeconds(1.0), closingOrSessionEnd: true);
    var afterClose = qClose.OnTimerElapsed(t0 + TimeSpan.FromSeconds(3.0), closingOrSessionEnd: true);
    Check("status-queue (R3/latch): close/session-end returns Dropped (so callers do not latch) and clears waiting queue",
          rClose.Outcome == StatusSubmitOutcome.Dropped && afterClose == null && !qClose.HasWaiting && !qClose.HasCurrent);

    // Latching proof (Major 2 / Suspect a): RepairNotice + ConflictWarning arriving during hold latch only because Queued and ARE shown after hold
    var qLatch = new StatusLineQueue();
    string? latchedRepair = null, latchedConflict = null;
    var shownLog = new List<string>();
    void SimReportStorage(string? rn, string? cw, DateTime now, bool closing)
    {
        if (rn != null && rn != latchedRepair)
        {
            var r = qLatch.Submit(new StatusEntry(rn, StatusSeverity.Serious, Kind: StatusEntryKind.Serious), now, closing);
            if (r.Outcome != StatusSubmitOutcome.Dropped) latchedRepair = rn;
            if (r.ToShow != null) shownLog.Add(r.ToShow.Message);
        }
        if (cw != null && cw != latchedConflict)
        {
            var r = qLatch.Submit(new StatusEntry(cw, StatusSeverity.Serious, Kind: StatusEntryKind.Serious), now, closing);
            if (r.Outcome != StatusSubmitOutcome.Dropped) latchedConflict = cw;
            if (r.ToShow != null) shownLog.Add(r.ToShow.Message);
        }
    }
    var rInit = qLatch.Submit(qFlush, t0, false);
    if (rInit.ToShow != null) shownLog.Add(rInit.ToShow.Message);
    SimReportStorage("Repaired 1 number", "Another Quill instance changed library.json", t0 + TimeSpan.FromSeconds(1), closing: true);
    bool notLatchedOnClose = latchedRepair == null && latchedConflict == null;
    SimReportStorage("Repaired 1 number", "Another Quill instance changed library.json", t0 + TimeSpan.FromSeconds(1.5), closing: false);
    bool latchedWhenQueued = latchedRepair == "Repaired 1 number" && latchedConflict == "Another Quill instance changed library.json";
    for (int step = 1; step <= 3; step++)
    {
        var n = qLatch.OnTimerElapsed(t0 + TimeSpan.FromSeconds(3 * step), false);
        if (n != null) shownLog.Add(n.Message);
    }
    Check("status-queue (Major 2 / latching): storage notices never latch when Dropped, latch when Queued, and actually appear after hold",
          notLatchedOnClose && latchedWhenQueued &&
          shownLog.SequenceEqual(new[] { "TextFlushFailed", "Repaired 1 number", "Another Quill instance changed library.json" }));

    // Round 4b (L1 / L2 / L3): pure leave-page and close-window decisions (every input) & gate coordinators
    var pgA = Guid.NewGuid();
    var pgB = Guid.NewGuid();
    Check("leave-close (4b keys): all 8 approved dialog string keys match resw names",
          PageLeaveClosePolicy.LeaveTitleKey == "Dialog.TextFlushLeave.Title" &&
          PageLeaveClosePolicy.LeaveBodyKey == "Dialog.TextFlushLeave.Body" &&
          PageLeaveClosePolicy.LeaveStayKey == "Dialog.TextFlushLeave.Stay" &&
          PageLeaveClosePolicy.LeaveGoKey == "Dialog.TextFlushLeave.Leave" &&
          PageLeaveClosePolicy.CloseTitleKey == "Dialog.TextFlushClose.Title" &&
          PageLeaveClosePolicy.CloseBodyKey == "Dialog.TextFlushClose.Body" &&
          PageLeaveClosePolicy.CloseStayKey == "Dialog.TextFlushClose.Stay" &&
          PageLeaveClosePolicy.CloseGoKey == "Dialog.TextFlushClose.Close");

    // Exhaustive 24-combo sweep of DecideLeavePage + unknown enum fail-safe
    bool leaveMatrixOk = true;
    int leaveCombos = 0;
    foreach (var cur in new[] { Guid.Empty, pgA })
        foreach (var tgt in new[] { Guid.Empty, pgA, pgB })
            foreach (var ok in new[] { true, false })
                foreach (var route in new[] { LeavePageRoute.User, LeavePageRoute.Internal })
                {
                    leaveCombos++;
                    var expected =
                        cur == Guid.Empty ? LeavePageDecision.Proceed :
                        route == LeavePageRoute.Internal ? LeavePageDecision.Proceed :
                        cur == tgt ? LeavePageDecision.Nothing :
                        ok ? LeavePageDecision.Proceed : LeavePageDecision.Ask;
                    if (PageLeaveClosePolicy.DecideLeavePage(cur, tgt, ok, route) != expected)
                        leaveMatrixOk = false;
                }
    bool unknownRouteFailSafe =
        PageLeaveClosePolicy.DecideLeavePage(pgA, pgB, false, (LeavePageRoute)99) == LeavePageDecision.Ask &&
        PageLeaveClosePolicy.DecideLeavePage(pgA, pgA, false, (LeavePageRoute)99) == LeavePageDecision.Nothing &&
        PageLeaveClosePolicy.DecideLeavePage(pgA, pgB, true, (LeavePageRoute)99) == LeavePageDecision.Proceed;
    Check("leave-page (L1/L2): DecideLeavePage holds for all 24 input combinations and fails safe on unknown route",
          leaveCombos == 24 && leaveMatrixOk && unknownRouteFailSafe);

    // Exhaustive 8-combo sweep of DecideCloseWindow
    bool closeMatrixOk = true;
    int closeCombos = 0;
    foreach (var hasPage in new[] { false, true })
        foreach (var ok in new[] { true, false })
            foreach (var sess in new[] { false, true })
            {
                closeCombos++;
                var expected = (hasPage && !ok && !sess) ? CloseWindowDecision.Ask : CloseWindowDecision.Proceed;
                if (PageLeaveClosePolicy.DecideCloseWindow(hasPage, ok, sess) != expected)
                    closeMatrixOk = false;
            }
    Check("close-window (L3): DecideCloseWindow holds for all 8 combinations (asks ONLY when hasPage && !flushOk && !isSessionEnd; session end NEVER asks)",
          closeCombos == 8 && closeMatrixOk);

    Check("leave-close (L1/L3): InterpretPromptAnswer proceeds ONLY on explicit true (false and null both Stay)",
          PageLeaveClosePolicy.InterpretPromptAnswer(true) &&
          !PageLeaveClosePolicy.InterpretPromptAnswer(false) &&
          !PageLeaveClosePolicy.InterpretPromptAnswer(null));

    // GateLeavePageAsync: L2 same-page click does NOTHING (no flush, no ask, no markTold, no onStay)
    bool promptOpen = false;
    int flushChecks = 0, asks = 0, marks = 0, stays = 0;
    var rSame = PageLeaveClosePolicy.GateLeavePageAsync(
        pgA, pgA, LeavePageRoute.User,
        () => { flushChecks++; return false; },
        () => promptOpen, v => promptOpen = v,
        () => { asks++; return Task.FromResult<bool?>(true); },
        _ => marks++,
        () => stays++).GetAwaiter().GetResult();
    Check("leave-gate (L2): same-page user click returns Nothing without flushing, asking, marking told, or running onStay",
          rSame == LeavePageResult.Nothing && flushChecks == 0 && asks == 0 && marks == 0 && stays == 0 && !promptOpen);

    // GateLeavePageAsync: clean flush proceeds without asking
    var rClean = PageLeaveClosePolicy.GateLeavePageAsync(
        pgA, pgB, LeavePageRoute.User,
        () => { flushChecks++; return true; },
        () => promptOpen, v => promptOpen = v,
        () => { asks++; return Task.FromResult<bool?>(false); },
        _ => marks++,
        () => stays++).GetAwaiter().GetResult();
    Check("leave-gate (L1): clean flush on user route proceeds without asking or marking told",
          rClean == LeavePageResult.Proceed && flushChecks == 1 && asks == 0 && marks == 0 && stays == 0);

    // GateLeavePageAsync: failed flush + Stay (false / Esc) stays, focuses box, does NOT mark page told, blocks re-entrant leave while open
    bool sawOpenDuringAsk = false;
    LeavePageResult reentrantRes = LeavePageResult.Proceed;
    var rStay = PageLeaveClosePolicy.GateLeavePageAsync(
        pgA, pgB, LeavePageRoute.User,
        () => { flushChecks++; return false; },
        () => promptOpen, v => promptOpen = v,
        () =>
        {
            asks++;
            sawOpenDuringAsk = promptOpen;
            reentrantRes = PageLeaveClosePolicy.GateLeavePageAsync(
                pgA, pgB, LeavePageRoute.User,
                () => { flushChecks++; return false; },
                () => promptOpen, v => promptOpen = v,
                () => { asks++; return Task.FromResult<bool?>(true); },
                _ => marks++,
                () => stays++).GetAwaiter().GetResult();
            return Task.FromResult<bool?>(false);
        },
        _ => marks++,
        () => stays++).GetAwaiter().GetResult();
    Check("leave-gate (L1): failed flush + Stay keeps page untouched, calls onStay, does not mark told, and blocks a second dialog while open",
          rStay == LeavePageResult.Stay && sawOpenDuringAsk && !promptOpen &&
          reentrantRes == LeavePageResult.Stay && asks == 1 && marks == 0 && stays == 1);

    // GateLeavePageAsync: failed flush + Leave anyway proceeds AND marks page told so SaveNow on departure shows NO TextFlushFailed on arrival
    var toldPol = new TextFlushNoticePolicy();
    var rLeave = PageLeaveClosePolicy.GateLeavePageAsync(
        pgA, pgB, LeavePageRoute.User,
        () => false,
        () => promptOpen, v => promptOpen = v,
        () => Task.FromResult<bool?>(true),
        id => { marks++; toldPol.MarkPageTold(id); },
        () => stays++).GetAwaiter().GetResult();
    bool noticeOnArrival = toldPol.RecordOutcome(pgA, flushSucceeded: false, allowUiNotice: true, writeErrorActive: false);
    Check("leave-gate (L1): Leave anyway proceeds, calls MarkPageTold(pgA), and suppresses TextFlushFailed on arrival without calling onStay",
          rLeave == LeavePageResult.Proceed && marks == 1 && stays == 1 && !noticeOnArrival && !promptOpen);

    // GateLeavePageAsync: dialog cannot open (null) or throws -> catches and STAYS (never throws, never leaves without asking)
    var rNull = PageLeaveClosePolicy.GateLeavePageAsync(
        pgA, pgB, LeavePageRoute.User,
        () => false,
        () => promptOpen, v => promptOpen = v,
        () => Task.FromResult<bool?>(null),
        _ => marks++,
        () => stays++).GetAwaiter().GetResult();
    bool leaveThrew = false;
    LeavePageResult rThrow = LeavePageResult.Proceed;
    try
    {
        rThrow = PageLeaveClosePolicy.GateLeavePageAsync(
            pgA, pgB, LeavePageRoute.User,
            () => false,
            () => promptOpen, v => promptOpen = v,
            () => Task.FromException<bool?>(new InvalidOperationException("ContentDialog already open")),
            _ => marks++,
            () => stays++).GetAwaiter().GetResult();
    }
    catch { leaveThrew = true; }
    Check("leave-gate (L1/safety): unable to show dialog (null or exception) never throws, resets open flag, and STAYS",
          rNull == LeavePageResult.Stay && rThrow == LeavePageResult.Stay && !leaveThrew && !promptOpen && marks == 1 && stays == 3);

    // GateLeavePageAsync: Internal route proceeds without flushing or asking
    int intFlush = 0, intAsk = 0;
    var rInt = PageLeaveClosePolicy.GateLeavePageAsync(
        pgA, pgA, LeavePageRoute.Internal,
        () => { intFlush++; return false; },
        () => false, _ => { },
        () => { intAsk++; return Task.FromResult<bool?>(false); },
        _ => { },
        () => { }).GetAwaiter().GetResult();
    Check("leave-gate (L2 internal): Internal route (including same-page reload) proceeds without flushing or asking",
          rInt == LeavePageResult.Proceed && intFlush == 0 && intAsk == 0);

    // GateCloseWindowAsync: ask comes STRICTLY BEFORE performClose (save / recording stop / teardown); Stay cancels close
    var closeOrder = new List<string>();
    bool cOpen = false;
    bool cStayRes = PageLeaveClosePolicy.GateCloseWindowAsync(
        hasCurrentPage: true, isSessionEnd: false,
        tryCheckFlush: () => { closeOrder.Add("flush"); return false; },
        isPromptOpen: () => cOpen, setPromptOpen: v => cOpen = v,
        askUser: () =>
        {
            closeOrder.Add("ask");
            // Second close attempt while box is open must NOT open another or close
            bool dup = PageLeaveClosePolicy.GateCloseWindowAsync(
                true, false, () => { closeOrder.Add("dup-flush"); return false; },
                () => cOpen, v => cOpen = v,
                () => { closeOrder.Add("dup-ask"); return Task.FromResult<bool?>(true); },
                () => closeOrder.Add("dup-close"),
                () => closeOrder.Add("dup-stay")).GetAwaiter().GetResult();
            if (dup) closeOrder.Add("dup-returned-true");
            return Task.FromResult<bool?>(false);
        },
        performClose: () => closeOrder.Add("performClose"),
        onStay: () => closeOrder.Add("onStay")).GetAwaiter().GetResult();
    Check("close-gate (L3): Stay cancels close BEFORE any save/recording/teardown, blocks second close dialog, and calls onStay",
          !cStayRes && !cOpen && closeOrder.SequenceEqual(new[] { "flush", "ask", "onStay" }));

    var closeGoOrder = new List<string>();
    bool cGoRes = PageLeaveClosePolicy.GateCloseWindowAsync(
        hasCurrentPage: true, isSessionEnd: false,
        tryCheckFlush: () => { closeGoOrder.Add("flush"); return false; },
        isPromptOpen: () => cOpen, setPromptOpen: v => cOpen = v,
        askUser: () => { closeGoOrder.Add("ask"); return Task.FromResult<bool?>(true); },
        performClose: () => closeGoOrder.Add("performClose"),
        onStay: () => closeGoOrder.Add("onStay")).GetAwaiter().GetResult();
    Check("close-gate (L3): Close anyway asks strictly BEFORE performClose (save/recording/teardown)",
          cGoRes && !cOpen && closeGoOrder.SequenceEqual(new[] { "flush", "ask", "performClose" }));

    // GateCloseWindowAsync: dialog cannot show (throw) -> stays, never closes without asking
    int cThrowClose = 0, cThrowStay = 0;
    bool cThrew = false, cThrowRes = true;
    try
    {
        cThrowRes = PageLeaveClosePolicy.GateCloseWindowAsync(
            true, false, () => false, () => cOpen, v => cOpen = v,
            () => Task.FromException<bool?>(new InvalidOperationException("dialog busy")),
            () => cThrowClose++, () => cThrowStay++).GetAwaiter().GetResult();
    }
    catch { cThrew = true; }
    Check("close-gate (L3/safety): unable to show close dialog never throws, never closes, and stays",
          !cThrew && !cThrowRes && !cOpen && cThrowClose == 0 && cThrowStay == 1);

    // GateCloseWindowAsync: session end NEVER asks and STILL closes even if flush fails and even if a prompt was open
    int seAsk = 0, seClose = 0;
    bool seRes = PageLeaveClosePolicy.GateCloseWindowAsync(
        hasCurrentPage: true, isSessionEnd: true,
        tryCheckFlush: () => false,
        isPromptOpen: () => true, setPromptOpen: _ => { },
        askUser: () => { seAsk++; return Task.FromResult<bool?>(false); },
        performClose: () => seClose++,
        onStay: () => { }).GetAwaiter().GetResult();
    Check("close-gate (L3 session end): Windows shutdown/sign-out NEVER asks and still closes",
          seRes && seAsk == 0 && seClose == 1);
});

// ---------------------------------------------------------------------------
// 8c. ROUND 4c - the answer to Carbon's REFUTED review of 9b08c2c. Every check here is a BEHAVIOUR
//     check on the real DataSafety.cs; the controls named r4c_* and r3_queue_jump turn them red.
// ---------------------------------------------------------------------------
Run("round 4c: status queue, notice tokens and gates (Carbon review of 9b08c2c)", () =>
{
    var t0 = new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);
    DateTime At(double s) => t0 + TimeSpan.FromSeconds(s);
    StatusEntry Ser(string m, Guid page = default, StatusEntryKind k = StatusEntryKind.Serious) =>
        new StatusEntry(m, StatusSeverity.Serious, Kind: k, PageId: page);
    StatusEntry Ord(string m) => new StatusEntry(m, StatusSeverity.Ordinary);

    // --- r3_queue_jump (R4_C18): a line submitted after the current one EXPIRED but BEFORE the timer drained
    //     must queue behind the serious lines that wait; it must not jump ahead of them.
    var qJ = new StatusLineQueue();
    var jA = qJ.Submit(Ser("A banner"), At(0), false);
    var jB = qJ.Submit(Ser("B waits"), At(1), false);
    var jO = qJ.Submit(Ord("ordinary, late"), At(3.5), false);      // A (3 s) has expired at 3.0; the timer has not fired
    var jC = qJ.Submit(Ser("C serious, late"), At(3.6), false);
    var jd1 = qJ.OnTimerElapsed(At(3.7), false);
    var jd2 = qJ.OnTimerElapsed(At(6.7), false);
    var jd3 = qJ.OnTimerElapsed(At(9.7), false);
    var jd4 = qJ.OnTimerElapsed(At(12.7), false);
    Check("status-queue (r3_queue_jump): a line submitted after the current one expired but before the timer drained queues BEHIND waiting serious lines",
          jA.Outcome == StatusSubmitOutcome.ShownNow && jB.Outcome == StatusSubmitOutcome.Queued &&
          jO.Outcome == StatusSubmitOutcome.Queued && jO.ToShow == null &&
          jC.Outcome == StatusSubmitOutcome.Queued && jC.ToShow == null &&
          jd1?.Message == "B waits" && jd2?.Message == "C serious, late" && jd3?.Message == "ordinary, late" && jd4 == null);
    var qJ2 = new StatusLineQueue();
    qJ2.Submit(Ser("A banner"), At(0), false);
    var jShow = qJ2.Submit(Ord("after expiry, nothing waits"), At(3.5), false);
    Check("status-queue (r3_queue_jump): with the current line expired and NOTHING waiting, a new line shows at once (no needless queueing)",
          jShow.Outcome == StatusSubmitOutcome.ShownNow && jShow.ToShow?.Message == "after expiry, nothing waits");

    // --- R4_C19: the 3 s Stopped hold against an ordinary line
    var pS = Guid.NewGuid();
    var qS = new StatusLineQueue();
    var s1 = qS.Submit(Ser("Stopped 1", pS, StatusEntryKind.TextFlushStopped), At(0), false);
    var sOrd = qS.Submit(Ord("Zoom unlocked."), At(0.5), false);
    var sSer = qS.Submit(Ser("Export failed"), At(0.6), false);
    var sd1 = qS.OnTimerElapsed(At(3.0), false);
    var sd2 = qS.OnTimerElapsed(At(6.0), false);
    Check("status-queue (R4_C19): an ordinary line cannot overwrite a Stopped line inside its 3 s hold; it waits, after the serious line",
          s1.Outcome == StatusSubmitOutcome.ShownNow && s1.ToShow!.Duration == TimeSpan.FromSeconds(3) &&
          sOrd.Outcome == StatusSubmitOutcome.Queued && sOrd.ToShow == null &&
          sSer.Outcome == StatusSubmitOutcome.Queued &&
          sd1?.Message == "Export failed" && sd2?.Message == "Zoom unlocked.");
    var qS2 = new StatusLineQueue();
    qS2.Submit(Ser("Stopped 1", pS, StatusEntryKind.TextFlushStopped), At(0), false);
    var s2again = qS2.Submit(Ser("Stopped 2", pS, StatusEntryKind.TextFlushStopped), At(1.0), false);
    var qS3 = new StatusLineQueue();
    qS3.Submit(Ser("Stopped 1", pS, StatusEntryKind.TextFlushStopped), At(0), false);
    qS3.Submit(Ord("waiting ordinary"), At(0.5), false);
    var s3again = qS3.Submit(Ser("Stopped 2", pS, StatusEntryKind.TextFlushStopped), At(1.0), false);
    var qS4 = new StatusLineQueue();
    qS4.Submit(Ser("Stopped 1", pS, StatusEntryKind.TextFlushStopped), At(0), false);
    var s4ord = qS4.Submit(Ord("after the hold"), At(3.0), false);
    Check("status-queue (R4_C19): a newer Stopped line replaces the shown one only when nothing waits; an ordinary line shows once the 3 s hold has ended",
          s2again.Outcome == StatusSubmitOutcome.ShownNow && s2again.ToShow!.Message == "Stopped 2" &&
          s3again.Outcome == StatusSubmitOutcome.Queued &&
          s4ord.Outcome == StatusSubmitOutcome.ShownNow);

    // --- R4_C20: ReleaseHoldForPage is for ONE page only
    var rA = Guid.NewGuid(); var rB = Guid.NewGuid();
    var qR = new StatusLineQueue();
    qR.Submit(Ser("failed A", rA, StatusEntryKind.TextFlushFailed), At(0), false);
    qR.Submit(Ord("later ordinary"), At(0.5), false);
    var relOther = qR.ReleaseHoldForPage(rB, At(1), false);
    bool stillA = qR.Current?.PageId == rA;
    var relEmpty = qR.ReleaseHoldForPage(Guid.Empty, At(1), false);
    var relClosing = qR.ReleaseHoldForPage(rA, At(1), true);
    bool stillA2 = qR.Current?.PageId == rA;
    var relA = qR.ReleaseHoldForPage(rA, At(1.5), false);
    Check("status-queue (R4_C20): ReleaseHoldForPage ignores another page, Guid.Empty and close; the SAME page's clean flush releases its hold and shows the next waiting line",
          relOther == null && stillA && relEmpty == null && relClosing == null && stillA2 &&
          relA?.Message == "later ordinary" && qR.Current?.Message == "later ordinary");
    var qR2 = new StatusLineQueue();
    qR2.Submit(Ser("stopped A", rA, StatusEntryKind.TextFlushStopped), At(0), false);
    var rel2other = qR2.ReleaseHoldForPage(rB, At(1), false);
    bool held2 = qR2.HasCurrent;
    var rel2 = qR2.ReleaseHoldForPage(rA, At(1.2), false);
    Check("status-queue (R4_C20): with nothing waiting, another page's clean flush keeps the hold and the same page's clears it",
          rel2other == null && held2 && rel2 == null && !qR2.HasCurrent);

    // --- R4_C21: DismissCurrent
    var qD = new StatusLineQueue();
    qD.Submit(Ser("could not be shown"), At(0), false);
    qD.DismissCurrent();
    bool dismissedAtOnce = !qD.HasCurrent;
    var dShow = qD.Submit(Ord("shows now"), At(0.2), false);
    Check("status-queue (R4_C21): DismissCurrent clears the current line so the next line shows at once instead of waiting out a phantom",
          dismissedAtOnce && dShow.Outcome == StatusSubmitOutcome.ShownNow);

    // --- R4_C22: Clear()
    var qC = new StatusLineQueue();
    qC.Submit(Ser("current"), At(0), false);
    qC.Submit(Ser("waiting serious 1"), At(0.1), false);
    qC.Submit(Ser("waiting serious 2"), At(0.2), false);
    qC.Submit(Ord("waiting ordinary"), At(0.3), false);
    bool filled = qC.PendingSeriousCount == 2 && qC.HasPendingOrdinary && qC.HasCurrent;
    qC.Clear();
    Check("status-queue (R4_C22): Clear() wipes the current line, every waiting serious line and the waiting ordinary line",
          filled && !qC.HasCurrent && qC.PendingSeriousCount == 0 && !qC.HasPendingOrdinary && !qC.HasWaiting &&
          qC.OnTimerElapsed(At(10), false) == null);

    // --- R4_C16 / R4_C17: UntellPage
    var uPol = new TextFlushNoticePolicy();
    var uA = Guid.NewGuid(); var uB = Guid.NewGuid(); var uS = Guid.NewGuid();
    bool toldFirst = uPol.RecordOutcome(uA, false, true);
    bool toldAgain = uPol.RecordOutcome(uA, false, true);
    uPol.RecordNoticeShown(uA, t0);
    uPol.UntellPage(uB);
    bool holdKept = !uPol.MayShowOrdinaryStatus(At(1));
    uPol.UntellPage(Guid.Empty);
    bool holdKeptEmpty = !uPol.MayShowOrdinaryStatus(At(1));
    uPol.UntellPage(uA);
    bool holdCleared = uPol.MayShowOrdinaryStatus(At(1));
    bool rearmed = uPol.RecordOutcome(uA, false, true);
    Check("flush-notice (R4_C16/R4_C17): UntellPage(A) clears A's own save-failed hold and re-arms A; UntellPage of another page or Guid.Empty touches nothing",
          toldFirst && !toldAgain && holdKept && holdKeptEmpty && holdCleared && rearmed);
    var uPol2 = new TextFlushNoticePolicy();
    uPol2.RecordStoppedShown(uS, t0);
    uPol2.UntellPage(uS);
    Check("flush-notice (R4_C17): UntellPage never clears a Stopped line's hold (only a save-failed one)",
          !uPol2.MayShowOrdinaryStatus(At(1)));

    // --- R4_C07: a clean flush on close just closes (no dialog)
    var clClean = new List<string>(); bool clOpen = false;
    bool clCleanRes = PageLeaveClosePolicy.GateCloseWindowAsync(
        true, false,
        () => { clClean.Add("flush"); return true; },
        () => clOpen, v => clOpen = v,
        () => { clClean.Add("ask"); return Task.FromResult<bool?>(false); },
        () => clClean.Add("performClose"),
        () => clClean.Add("onStay")).GetAwaiter().GetResult();
    var clNoPage = new List<string>();
    bool clNoPageRes = PageLeaveClosePolicy.GateCloseWindowAsync(
        false, false,
        () => { clNoPage.Add("flush"); return false; },
        () => clOpen, v => clOpen = v,
        () => { clNoPage.Add("ask"); return Task.FromResult<bool?>(false); },
        () => clNoPage.Add("performClose"),
        () => clNoPage.Add("onStay")).GetAwaiter().GetResult();
    Check("close-gate (R4_C07): a clean flush closes without asking (flush, then performClose); no current page closes without flushing or asking",
          clCleanRes && !clOpen && clClean.SequenceEqual(new[] { "flush", "performClose" }) &&
          clNoPageRes && clNoPage.SequenceEqual(new[] { "performClose" }));

    // --- Finding 2 / suspect (e): "Leave anyway" is a ONE-SHOT token, never a lasting mark, never set under WriteError
    var wA = Guid.NewGuid(); var wB = Guid.NewGuid();
    bool wOpen = false;
    var wPol = new TextFlushNoticePolicy();
    var wLeave = PageLeaveClosePolicy.GateLeavePageAsync(
        wA, wB, LeavePageRoute.User, () => false, () => wOpen, v => wOpen = v,
        () => Task.FromResult<bool?>(true), id => wPol.MarkPageTold(id), () => { }).GetAwaiter().GetResult();
    bool wDeparture = wPol.RecordOutcome(wA, false, true, writeErrorActive: true);
    bool wTokenSpent = !wPol.HasDepartureToken(wA);
    bool wLaterShown = wPol.RecordOutcome(wA, false, true, writeErrorActive: false);
    Check("leave-token (R4 Only save-failed): Leave anyway while WriteError is set shows nothing and leaves the page NOT marked told - the next working save announces it",
          wLeave == LeavePageResult.Proceed && !wDeparture && wTokenSpent && wLaterShown);

    var oPol = new TextFlushNoticePolicy();
    var oA = Guid.NewGuid();
    oPol.MarkPageTold(oA);
    bool oTokenArmed = oPol.HasDepartureToken(oA);
    bool oDeparture = oPol.RecordOutcome(oA, false, true, false);
    bool oSecondVisit = oPol.RecordOutcome(oA, false, true, false);
    bool oThird = oPol.RecordOutcome(oA, false, true, false);
    oPol.RecordOutcome(oA, true, true, false);
    bool oAfterClean = oPol.RecordOutcome(oA, false, true, false);
    Check("leave-token (suspect e): the departure save shows nothing; a LATER failure of any box on that page is announced again, once, and again after a clean flush",
          oTokenArmed && !oDeparture && !oPol.HasDepartureToken(oA) && oSecondVisit && !oThird && oAfterClean);

    var tPol = new TextFlushNoticePolicy();
    var tA = Guid.NewGuid(); var tB = Guid.NewGuid();
    tPol.MarkPageTold(tA);
    tPol.MarkPageTold(Guid.Empty);
    bool otherPageNotSuppressed = tPol.RecordOutcome(tB, false, true, false);
    bool tokenWaits = tPol.HasDepartureToken(tA) && !tPol.HasDepartureToken(Guid.Empty);
    tPol.ClearDepartureTokens();
    bool tokenCleared = !tPol.HasDepartureToken(tA);
    bool afterClear = tPol.RecordOutcome(tA, false, true, false);
    var tPol2 = new TextFlushNoticePolicy();
    tPol2.MarkPageTold(tA);
    tPol2.RecordOutcome(tA, true, true, false);
    bool cleanSpends = !tPol2.HasDepartureToken(tA);
    bool afterCleanSpend = tPol2.RecordOutcome(tA, false, true, false);
    var tPol3 = new TextFlushNoticePolicy();
    tPol3.MarkPageTold(tA);
    bool closingSpend = tPol3.RecordOutcome(tA, false, allowUiNotice: false, writeErrorActive: false);
    bool afterClosing = tPol3.RecordOutcome(tA, false, true, false);
    Check("leave-token (suspect e): a token belongs to its own page, ClearDepartureTokens drops it, a clean flush or a silent (closing) save spends it, Guid.Empty never arms",
          otherPageNotSuppressed && tokenWaits && tokenCleared && afterClear && cleanSpends && afterCleanSpend && !closingSpend && afterClosing);

    // --- Finding 4: SameSerious ignores PageId; two pages queued behind a banner, then WriteError
    var f4Pol = new TextFlushNoticePolicy();
    var f4q = new StatusLineQueue();
    var fA = Guid.NewGuid(); var fB = Guid.NewGuid();
    bool f4toldA = f4Pol.RecordOutcome(fA, false, true);
    bool f4toldB = f4Pol.RecordOutcome(fB, false, true);
    var banner = new StatusEntry("Layer hidden", StatusSeverity.Serious, "Show it", () => { }, StatusEntryKind.Serious);
    f4q.Submit(banner, At(0), false);
    var f4a = f4q.Submit(Ser("Everything else was saved.", fA, StatusEntryKind.TextFlushFailed), At(1), false);
    var f4b = f4q.Submit(Ser("Everything else was saved.", fB, StatusEntryKind.TextFlushFailed), At(2), false);
    int f4Pending = f4q.PendingSeriousCount;
    var f4we = f4q.Submit(Ser("Save failed", default, StatusEntryKind.WriteError), At(3), false);
    foreach (var id in f4we.InvalidatedPageIds) f4Pol.UntellPage(id);
    bool f4neitherMarked = f4Pol.RecordOutcome(fA, false, true) && f4Pol.RecordOutcome(fB, false, true);
    var f4d1 = f4q.OnTimerElapsed(At(7), false);
    var f4d2 = f4q.OnTimerElapsed(At(10), false);
    Check("status-queue (finding 4): two pages queued with TextFlushFailed behind a banner are BOTH kept, and a WriteError reports BOTH so NEITHER page stays marked told",
          f4toldA && f4toldB && f4a.Outcome == StatusSubmitOutcome.Queued && f4b.Outcome == StatusSubmitOutcome.Queued && f4Pending == 2 &&
          f4we.InvalidatedPageIds.SequenceEqual(new[] { fA, fB }) && f4we.InvalidatedFlushNoticePageId == fA &&
          f4neitherMarked && f4d1?.Message == "Save failed" && f4d2 == null);
    var f5q = new StatusLineQueue();
    f5q.Submit(banner, At(0), false);
    f5q.Submit(Ser("Everything else was saved.", fA, StatusEntryKind.TextFlushFailed), At(1), false);
    f5q.Submit(Ser("Everything else was saved.", fA, StatusEntryKind.TextFlushFailed), At(1.5), false);
    Check("status-queue (finding 4): the SAME page's identical waiting line is still queued once (the dedupe is kept, only made page-aware)",
          f5q.PendingSeriousCount == 1);
    var f6q = new StatusLineQueue();
    f6q.Submit(Ser("Everything else was saved.", fA, StatusEntryKind.TextFlushFailed), At(0), false);
    f6q.Submit(banner, At(0.5), false);
    f6q.Submit(Ser("Everything else was saved.", fB, StatusEntryKind.TextFlushFailed), At(1), false);
    var f6we = f6q.Submit(Ser("Save failed", default, StatusEntryKind.WriteError), At(1.5), false);
    Check("status-queue (finding 4): a WriteError replacing the SHOWN TextFlushFailed also reports the queued one, shown page first",
          f6we.Outcome == StatusSubmitOutcome.ShownNow && f6we.InvalidatedPageIds.SequenceEqual(new[] { fA, fB }) &&
          f6q.OnTimerElapsed(At(4.5), false)?.Message == "Layer hidden" && f6q.OnTimerElapsed(At(10.5), false) == null);
    var f7q = new StatusLineQueue();
    f7q.Submit(Ser("Everything else was saved.", fA, StatusEntryKind.TextFlushFailed), At(0), false);
    f7q.Submit(Ser("Everything else was saved.", fA, StatusEntryKind.TextFlushFailed), At(0.5), false);
    f7q.Submit(Ser("Everything else was saved.", default, StatusEntryKind.TextFlushFailed), At(0.6), false);
    var f7we = f7q.Submit(Ser("Save failed", default, StatusEntryKind.WriteError), At(1), false);
    Check("status-queue (finding 4): the pages a WriteError reports are listed once each and never include Guid.Empty",
          f7we.Outcome == StatusSubmitOutcome.ShownNow && f7we.InvalidatedPageIds.SequenceEqual(new[] { fA }) &&
          f7q.PendingSeriousCount == 0 && f7q.OnTimerElapsed(At(4), false) == null);
});

// ---------------------------------------------------------------------------
// 9. WHOLE-MEMBER PINS (audit item 20.10)
// ---------------------------------------------------------------------------
Run("pins: whole members (audit 20.10)", () =>
{
    string? FindRoot(string? from)
    {
        while (from != null && !File.Exists(Path.Combine(from, "Quill.sln"))) from = Path.GetDirectoryName(from);
        return from;
    }
    string? root = FindRoot(AppContext.BaseDirectory) ?? FindRoot(Directory.GetCurrentDirectory());
    if (root == null) { Note("whole-member pins", "Quill.sln not found above the output folder; skipped"); return; }

    string Extract(string src, string sig)
    {
        int count = 0, at = -1;
        for (int i = src.IndexOf(sig, StringComparison.Ordinal); i >= 0; i = src.IndexOf(sig, i + 1, StringComparison.Ordinal)) { count++; at = i; }
        if (count != 1) return "(the signature was found " + count + " times)";
        int ls = src.LastIndexOf('\n', at) + 1;
        int le = src.IndexOf('\n', ls);
        string first = src.Substring(ls, le - ls);
        string ind = new string(' ', first.Length - first.TrimStart(' ').Length);
        if (first.TrimEnd().EndsWith(';')) return first;
        int pos = le + 1;
        while (pos < src.Length)
        {
            int nl = src.IndexOf('\n', pos);
            if (nl < 0) break;
            string line = src.Substring(pos, nl - pos);
            if (line == ind + "}" || line == ind + "};") return src.Substring(ls, nl - ls);
            pos = nl + 1;
        }
        return "(no closing brace found)";
    }

    int pinned = 0;
    foreach (var pin in MemberPins.All)
    {
        string text = File.ReadAllText(Path.Combine(root, pin.File.Replace('/', Path.DirectorySeparatorChar))).Replace("\r\n", "\n");
        string actual = Extract(text, pin.Signature);
        if (args.Contains("--members")) Console.WriteLine("// ---- " + pin.Label + "\n" + actual + "\n");
        string expected = pin.Expected.Replace("\r\n", "\n");
        string detail = "";
        if (actual != expected)
        {
            var a = actual.Split('\n'); var e = expected.Split('\n');
            int i = 0;
            while (i < a.Length && i < e.Length && a[i] == e[i]) i++;
            detail = $"first difference at line {i + 1} of the member: now [{(i < a.Length ? a[i].Trim() : "(end of member)")}] pinned [{(i < e.Length ? e[i].Trim() : "(end of member)")}]";
            if (detail.Length > 300) detail = detail.Substring(0, 300) + "...";
        }
        Check($"pin member: {pin.Label}: the whole member is exactly the pinned text", actual == expected, detail);
        pinned++;
    }
    Check("pin member: every pinned member was checked (" + pinned + ")", pinned == MemberPins.All.Length && pinned >= 4);

    // ROUND 4c: fragment pins. The text is compared with COMMENTS AND BLANK LINES REMOVED and every line
    // trimmed, so a reworded comment never trips it but a changed token does. A Whole pin must equal its whole
    // member; a fragment must be found exactly once, as consecutive lines, INSIDE its method.
    string StripComments(string s)
    {
        var sb = new System.Text.StringBuilder();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = e < 0 ? s.Length : e + 2;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                bool verbatim = c == '"' && i > 0 && s[i - 1] == '@';
                char q = c;
                sb.Append(c); i++;
                while (i < s.Length)
                {
                    char d = s[i];
                    sb.Append(d); i++;
                    if (verbatim)
                    {
                        if (d == '"')
                        {
                            if (i < s.Length && s[i] == '"') { sb.Append('"'); i++; continue; }
                            break;
                        }
                    }
                    else
                    {
                        if (d == '\\' && i < s.Length) { sb.Append(s[i]); i++; continue; }
                        if (d == q) break;
                    }
                }
                continue;
            }
            sb.Append(c); i++;
        }
        return sb.ToString();
    }
    List<string> NormLines(string s) =>
        StripComments(s.Replace("\r\n", "\n")).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    int fragChecked = 0;
    foreach (var fp in MemberPins.Fragments)
    {
        string text = File.ReadAllText(Path.Combine(root, fp.File.Replace('/', Path.DirectorySeparatorChar))).Replace("\r\n", "\n");
        var member = NormLines(Extract(text, fp.Member));
        var frag = NormLines(fp.Fragment);
        int found = 0;
        if (fp.Whole)
        {
            found = member.SequenceEqual(frag) ? 1 : 0;
        }
        else
        {
            for (int at = 0; at + frag.Count <= member.Count; at++)
            {
                bool all = true;
                for (int k = 0; k < frag.Count && all; k++) all = member[at + k] == frag[k];
                if (all) found++;
            }
        }
        string detail = "";
        if (found != 1)
        {
            int j = 0;
            while (j < member.Count && j < frag.Count && member[j] == frag[j]) j++;
            detail = fp.Whole
                ? $"first difference at member line {j + 1}: now [{(j < member.Count ? member[j] : "(end of member)")}] pinned [{(j < frag.Count ? frag[j] : "(end of member)")}]"
                : $"the pinned lines were found {found} time(s) inside the member (member has {member.Count} lines)";
            if (detail.Length > 300) detail = detail.Substring(0, 300) + "...";
        }
        Check($"pin {(fp.Whole ? "whole member" : "fragment")} (comment-stripped): {fp.Label}", found == 1, detail);
        fragChecked++;
    }
    Check("pin fragments: every fragment pin was checked (" + fragChecked + ")", fragChecked == MemberPins.Fragments.Length && fragChecked >= 10);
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
