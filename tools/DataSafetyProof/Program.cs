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
//   FIX ROUND (the follow-up's review): the shutdown stop is driven through the REAL AudioRecorder (AudioRecorder.cs is
//                   compiled in; only the three platform calls of a stop are faked, by RecorderRig, through the class's
//                   test seam), so the checks run against the contract the app ships (StopRecordingAsync never throws; a
//                   failure is only in TakeFinalised / LastStopProblem). The rule under test is an ORCHESTRATOR DEFAULT (the
//                   owner may overrule it): at a session end a take whose file has audio is committed with its real tick
//                   whatever the stop did (finishing threw, the release threw or hung), one with none is neither committed
//                   nor deleted. AudioRecorder.HasAudioContent, the only test before File.Delete, is the real one at every
//                   commit path (Stop, page switch, close, session end) and is pinned. Checks on the in-flight signal wait
//                   on the event (WaitFor), never on the clock, so a control's failing-check count reproduces.
//
//   ROUND 3 OF THE FOLLOW-UP (owner rulings 2026-10-25, then the fix-round reviewer's minors):
//                   (1) OWNER RULING 2026-10-25: when the page ALREADY links a recording whose file has audio and the new take's
//                   FINISH failed or timed out, the page KEEPS its old link (file and tick); the new take stays on disk, unlinked,
//                   never deleted; the NEXT LAUNCH says it is there (AudioTakeAdoption's scan and Announce). A page with no recording
//                   still gets the take, and a take whose finish succeeded still replaces. Driven through the real AudioRecorder and
//                   the real store (K36b2, K36g, the finish-ok-replaces and no-recording-commits checks, the next launch).
//                   (2) after a session-end stop, whatever its outcome, the recorder counts as stopped: a later close does no second
//                   stop and writes nothing that contradicts the first line (K38). (3) the tick a take is saved with is pinned
//                   (AudioRecord_Click, whole member). (4) K47: with nothing committed and nothing else pending, library.json is not
//                   rewritten.
//
//   ROUND 4 OF THE FOLLOW-UP (OWNER RULINGS 2026-10-29, and the round-3 review's two majors and its minor 3):
//                   (1) a take kept off a page is ANNOUNCED at the next launch EVERY time it happens, whatever its file name sorts as and
//                   wherever the page's good recording lives: the announcement rests on a durable KeptOffTake record written into the
//                   library when the take is kept off (KeptOffNotice.Keep), never on file-name order (K48, K48b, K49, K60). (2) it is
//                   shown ONCE, at the next launch only, as a dialog (ORCHESTRATOR DEFAULT, the owner may overrule it): Announced is
//                   persisted in the library, written only when true, so an untouched library is byte-identical (K51). (3) keep-the-good-
//                   recording applies at an ordinary Stop and a page switch too (K50), not only at a close and a session end.
//                   (4) a stop worker that outlives MarkStoppedAtShutdown releases only ITS OWN recording's capture and publishes into its
//                   own recording's state only (K59).
//
//   ROUND 5 OF THE FOLLOW-UP (OWNER RULINGS 2026-11-04, and the round-4 review's two majors): (1) the kept-off notice counts as said
//                   ONLY once its dialog has actually appeared, and is retried until it can open (K61). (2) each Stop decides only ITS OWN
//                   take: the take is captured at the click (RecordingTake, TakeBook), so a Stop that returns late can neither classify,
//                   link nor forget a newer take (K62). (3) an unsaid record is never dropped: pruned only when its folder can be seen and
//                   the file is really gone (S_exists_catch_false); (6) a take recorded outside this library's audio folder is found by its
//                   recorded path (S_resolve_nopath). (4) library.json keeps every field it does not recognise (KeepsUnknownFields); an
//                   untouched library stays byte-identical; StrokePoint is parked with numbers. (5) the one notice for several takes lists
//                   every page with its file (K72). (7) k6 can no longer fail in the repeated DST hour.
//
//   ROUND 6 OF THE FOLLOW-UP (review major K74, the owner's answers of 2026-11-08, the round-5 review's minors): (1) a late stop of any kind
//                   (the Stop click, the page-switch stop, the shutdown reset) never touches a newer take: it asks TakeBook.StopTailMayRun before
//                   it runs its UI tail, and a Record press begins a take only when the recorder says it started (BeginRecordingAsync; a busy
//                   recorder is reported, not ignored) (K74). (2) the launch notice lists only the takes recorded before this launch; a take kept
//                   off during the session is told at the next launch. (3) "said" means dismissed. (4) a record is dropped only when its file is
//                   CONFIRMED missing (a file the user cannot read, or a path the system rejects, keeps it); a record with no folder part stays;
//                   TakeBook.Forget (dead code) is gone.
//
//   ROUND 7 OF THE FOLLOW-UP (review major K75, OWNER RULING 2026-11-10 "stop wins", the round-6 review's minors m1-m4): (1) only ONE start is ever in
//                   flight: a Record press while an earlier start is still in flight begins nothing (TakeBook.BeginRecordingAsync refuses, and
//                   AudioRecorder is busy from the moment a start begins), so two takes are never begun for one file (K75 case B). (2) a Stop pressed
//                   while the recording is still starting is noted by the book and stops it the moment it has started; the second it caught is settled
//                   like any short recording, and the button, the dot and the recorder never disagree (K75 case A; RecordButtonMirror repeats the
//                   window's two branches). (3) the busy press after a quick Stop and Record is a real, correct case (m1); a dialog ended by the window's
//                   closing is not dismissed (m2, pin only); a record with an empty file name and a combiner that throws are gated (m4).
//
//   ROUND 8 OF THE FOLLOW-UP (OWNER RULING 2026-11-10: replace the flags with ONE per-take state machine; OWNER RULING 2026-11-11: an export does not touch a
//                   recording; the two audits of 2026-11-10): TakeBook, the stop wish and the recorder's busy flags are GONE. The ONE owner of a take is
//                   TakeMachine (Starting, Recording, Stopping, Decided), with ONE idempotent stop (RequestStop: the button, a page switch, a delete,
//                   the close, the session end, the lost microphone all join the same platform stop), stop wins during a start, one start at a time, one
//                   Render(view) for the button, the dot, the live tick, the timer, the status and the dial, and programmatic page visits (the export
//                   loops) that never stop a take. MachineRig / MachineChecks / MachineFindings drive the REAL machine and the REAL recorder: the
//                   TABLE-DRIVEN transition test (5 phases x 16 events), each audit finding's own check, the race test, the export checks, the trash
//                   round trip through the real LibraryStore. RecordButtonMirror (round 7) is retired: the machine is what it mirrored.
//
//   ROUND 9 OF THE FOLLOW-UP (the round 8 review: M1, R1, m1-m6): every delete takes ONE road (MainWindow.DeleteThroughRecorderAsync ->
//                   TakeMachine.RunDeleteAsync: pending, stop and decide, THEN the move, release; a STRUCTURE check fails if a LibraryStore.Delete*
//                   call exists in the window outside the road); a visit to the page the take is ON never stops it (PageVisit carries the page;
//                   the table has 17 events now); the microphone-lost stop is bound to its take; a start that lands after a shutdown gave up on
//                   it is stopped and released; a new take never gets a file an earlier take may still write to and a start refused because its
//                   file holds a recording deletes nothing; the shutdown's decided-on-its-own guard is driven by behaviour (MachineRound9.cs).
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

/// <summary>CONCEPTS-REF 77: the part a page's recording ends with (the page's one recording when it was never continued).</summary>
static (string File, long Ticks) LastPart(NotePage p) { var last = PageAudio.Of(p)[^1]; return (last.File, last.StartTicks); }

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

// FIX ROUND (item 6): the harness waits on the EVENT, never on the clock. LibraryStore raises the "write over" signal AFTER it
// has completed the task Flush waits on (WriterLoop: done.TrySetResult(); RaiseWriteInFlight(false)), so Flush can return
// before the false event has been delivered. A check that read the list straight after Flush, or cleared it, raced the
// writer thread, and so did every negative control that reached it (the counts in 62.5 did not reproduce). The handler pulses,
// WaitFor blocks on the pulse until the condition holds; the 10 s is only the bound after which the CHECK fails instead of hanging.
void Raise(List<bool> events, bool on) { lock (events) { events.Add(on); Monitor.PulseAll(events); } }
bool WaitFor(List<bool> events, Func<bool> ready)
{
    var end = DateTime.UtcNow.AddSeconds(10);
    lock (events)
    {
        while (!ready())
        {
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return false;
            Monitor.Wait(events, left);
        }
        return true;
    }
}
// A directory move can be refused for a moment by the OS (a virus scanner or the indexer holding a file that was just
// written). That is scaffolding between two steps of a case, not what the case checks, so it is retried; any other failure surfaces.
void MoveDir(string from, string to)
{
    for (int i = 0; ; i++)
    {
        try { Directory.Move(from, to); return; }
        catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && i < 100) { Thread.Sleep(100); }
    }
}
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

    // Speed round 2, step 2 (F6; owner rulings 2026-11-30 and 2026-12-14): PageLeaveSavePolicy.NeedsSave
    Check("f6 policy: plain look (all false) skips departure save",
          !PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: false, emptyBoxesDiscarded: false, flushFailed: false));
    Check("f6 policy: unsavedBefore alone flips NeedsSave to true",
          PageLeaveSavePolicy.NeedsSave(unsavedBefore: true, flushChanged: false, emptyBoxesDiscarded: false, flushFailed: false));
    Check("f6 policy: flushChanged alone flips NeedsSave to true",
          PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: true, emptyBoxesDiscarded: false, flushFailed: false));
    Check("f6 policy: emptyBoxesDiscarded alone flips NeedsSave to true",
          PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: false, emptyBoxesDiscarded: true, flushFailed: false));
    Check("f6 policy: flushFailed alone flips NeedsSave to true",
          PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: false, emptyBoxesDiscarded: false, flushFailed: true, writeError: false));
    Check("f6 policy: writeError alone flips NeedsSave to true",
          PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: false, emptyBoxesDiscarded: false, flushFailed: false, writeError: true));
    Check("f6 policy: 2-arg defaults match full overload",
          !PageLeaveSavePolicy.NeedsSave(false, false) &&
          PageLeaveSavePolicy.NeedsSave(true, false) &&
          PageLeaveSavePolicy.NeedsSave(false, true) &&
          PageLeaveSavePolicy.NeedsSave(true, true));
    bool f6All32 = true;
    for (int mask = 0; mask < 32; mask++)
    {
        bool u = (mask & 1) != 0, f = (mask & 2) != 0, e = (mask & 4) != 0, x = (mask & 8) != 0, w = (mask & 16) != 0;
        if (PageLeaveSavePolicy.NeedsSave(u, f, e, x, w) != (mask != 0)) f6All32 = false;
    }
    Check("f6 policy: exhaustive 32-row truth table matches (unsavedBefore || flushChanged || emptyBoxesDiscarded || flushFailed || writeError)", f6All32);

    Check("f6 save-fail policy: ShouldClearUnsaved clears only when Save returned true",
          AutosavePolicy.ShouldClearUnsaved(true) && !AutosavePolicy.ShouldClearUnsaved(false));
    Check("f6 save-fail policy: PendingAfterFailedSave restarts clock to nowTs",
          AutosavePolicy.PendingAfterFailedSave(previousPendingSinceTs: 0, nowTs: 15_000) == 15_000 &&
          AutosavePolicy.PendingAfterFailedSave(previousPendingSinceTs: null, nowTs: 4_200) == 4_200);
    bool f6EndAll16 = true;
    for (int mask = 0; mask < 16; mask++)
    {
        bool p = (mask & 1) != 0, c = (mask & 2) != 0, l = (mask & 4) != 0, w = (mask & 8) != 0;
        if (SessionEnd.NeedsSave(p, c, l, w) != (mask != 0)) f6EndAll16 = false;
    }
    Check("f6 session-end policy: exhaustive 16-row truth table matches (hasPendingTimer || hasContentChange || hasUnsavedFlushChange || hasWriteError)", f6EndAll16);

    // Speed round 2, step 2 (F6 review fix): end-to-end two-flush gate + departure + foreign sync merge on real LibraryStore + SyncLog.
    // Reproduces SwitchToPageUserAsync: GateLeaveCurrentPageAsync runs a non-releasing flush (writing model.Rtf and latching
    // HasUnsavedFlushChange = true), then SwitchToPageInternal runs a releasing flush (seeing model.Rtf == toStore). The latch must
    // survive into PageLeaveSavePolicy.NeedsSave so SaveNow(releasing: true) emits the tx op to oplog.<device>.jsonl BEFORE a post-switch
    // SyncLog.MergeForeign rebuilds _shadow from _library.
    {
        var (_, f6Anchor, f6Data) = Case("f6-twoflush-sync");
        Directory.CreateDirectory(f6Data);
        WriteSettings(f6Anchor, f6Data);
        var pageA = new NotePage { Name = "PageA" };
        var txA = new TextElement { X = 10, Y = 20, Width = 200, Rtf = @"{\rtf1 plain}" };
        pageA.Texts.Add(txA);
        var pageB = new NotePage { Name = "PageB" };
        WriteLib(Path.Combine(f6Data, "library.json"), Lib("F6", pageA, pageB));
        ResetStore(f6Anchor);
        var f6Lib = LibraryStore.Load();
        LibraryStore.EnableSaving();
        SyncLog.Initialize(f6Lib);
        var livePageA = f6Lib.Notebooks[0].Sections[0].Pages[0];
        var liveTxA = livePageA.Texts[0];
        var livePageB = f6Lib.Notebooks[0].Sections[0].Pages[1];

        bool hasUnsavedFlushChange = false;
        void SimFlush(TextElement model, string toStore)
        {
            if (!string.Equals(model.Rtf, toStore, StringComparison.Ordinal))
                hasUnsavedFlushChange = true;
            model.Rtf = toStore;
        }

        string boldRtf = @"{\rtf1\b bold}";
        // Pass 1: GateLeaveCurrentPageAsync -> TryFlushSurfaceTexts("leave page", releasing: false)
        SimFlush(liveTxA, boldRtf);
        // Pass 2: SwitchToPageInternal -> TryFlushSurfaceTexts("page switch", releasing: true) on a 1-empty-par box / cell
        SimFlush(liveTxA, boldRtf);

        int f6DepSaves = 0;
        if (PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: hasUnsavedFlushChange, emptyBoxesDiscarded: false, flushFailed: false))
        {
            f6DepSaves++;
            LibraryStore.Save(f6Lib);
            LibraryStore.Flush();
            hasUnsavedFlushChange = false;
        }

        // Peer op arrives on _syncTimer right after the switch (before the post-switch navigation debounce ticks).
        var peerStroke = new PenStroke { Color = "#112233", Points = new List<StrokePoint> { new(1, 2, 0.5f), new(3, 4, 0.5f) } };
        string peerOpJson = JsonSerializer.Serialize(new
        {
            K = "st",
            Id = peerStroke.Id,
            Parent = livePageB.Id,
            J = JsonSerializer.Serialize(peerStroke),
            N = 1L,
            A = "peerf6test",
            Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        File.WriteAllText(Path.Combine(f6Data, "oplog.peerf6test.jsonl"), peerOpJson + "\n");
        var mergedIds = SyncLog.MergeForeign(f6Lib);
        // Post-merge / post-switch debounced save lands later.
        LibraryStore.Save(f6Lib);
        LibraryStore.Flush();

        var ownLogs = Directory.GetFiles(f6Data, "oplog.*.jsonl")
            .Where(p => !Path.GetFileName(p).Equals("oplog.peerf6test.jsonl", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string ownLogText = ownLogs.Length == 1 ? File.ReadAllText(ownLogs[0]) : "";
        Check("f6 two-flush + sync merge: departure save runs despite pre-switch gate flush and emits tx op to local oplog before MergeForeign rebuilds _shadow",
              f6DepSaves == 1 && !hasUnsavedFlushChange && mergedIds.Contains(livePageB.Id) &&
              ownLogText.Contains(liveTxA.Id.ToString(), StringComparison.OrdinalIgnoreCase) &&
              ownLogText.Contains(@"\b bold", StringComparison.Ordinal),
              $"depSaves={f6DepSaves} logs={ownLogs.Length}");

        // Clean switch back from pageB to pageA with no further changes: 0 departure saves.
        int cleanDepSaves = 0;
        if (PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: hasUnsavedFlushChange, emptyBoxesDiscarded: false, flushFailed: false))
            cleanDepSaves++;
        Check("f6 two-flush + sync merge: subsequent clean page switch after SaveNow cleared latch performs 0 synchronous departure saves",
              cleanDepSaves == 0 && !hasUnsavedFlushChange);
    }

    // Review 120f end-to-end proofs on real LibraryStore + SyncLog + AutosavePolicy + PageLeaveSavePolicy + SessionEnd:
    // (1) saving disabled; (2) serialise failure -> page switch saves; (3) async write failure -> page switch saves;
    // (4) WM_ENDSESSION after failed save; (5) clean page switch costs 0 saves; (6) no save storm after failure;
    // (7) SyncLog.HasPendingForeign + save-before-merge prevents swallowing unsaved edits into _shadow without extra saves on idle ticks.
    {
        var (sfRoot, sfAnchor, sfData) = Case("f6-savefail-e2e");
        Directory.CreateDirectory(sfData);
        WriteSettings(sfAnchor, sfData);
        var sfPageA = new NotePage { Name = "PageA" };
        var sfTxA = new TextElement { X = 10, Y = 20, Width = 200, Rtf = @"{\rtf1 initial}" };
        sfPageA.Texts.Add(sfTxA);
        var sfPageB = new NotePage { Name = "PageB" };
        WriteLib(Path.Combine(sfData, "library.json"), Lib("SF0", sfPageA, sfPageB));
        ResetStore(sfAnchor);
        var sfLib = LibraryStore.Load();
        SyncLog.Initialize(sfLib);
        var liveA = sfLib.Notebooks[0].Sections[0].Pages[0];
        var liveTx = liveA.Texts[0];
        var liveB = sfLib.Notebooks[0].Sections[0].Pages[1];

        // (1) Saving disabled: LibraryStore.Save returns false, flags remain unsaved, nothing overwritten.
        bool hasContent = true, flushLatch = true;
        long? pendingTs = 0;
        liveTx.Rtf = @"{\rtf1 edited-disabled}";
        bool savedDisabled = LibraryStore.Save(sfLib);
        if (AutosavePolicy.ShouldClearUnsaved(savedDisabled))
        {
            pendingTs = null; hasContent = false; flushLatch = false;
        }
        else
        {
            pendingTs = AutosavePolicy.PendingAfterFailedSave(pendingTs, 1500);
        }
        Check("f6 120f (saving disabled): LibraryStore.Save returns false, flags stay set, _pendingSinceTs restarts, and disk keeps initial content",
              !savedDisabled && hasContent && flushLatch && pendingTs == 1500 &&
              File.ReadAllText(Path.Combine(sfData, "library.json")).Contains("initial", StringComparison.Ordinal));

        LibraryStore.EnableSaving();
        bool needAfterEnable = PageLeaveSavePolicy.NeedsSave(hasContent, flushLatch, false, false, LibraryStore.WriteError != null);
        bool savedOnSwitch1 = false;
        if (needAfterEnable)
        {
            savedOnSwitch1 = LibraryStore.Save(sfLib);
            LibraryStore.Flush();
            if (AutosavePolicy.ShouldClearUnsaved(savedOnSwitch1))
            {
                pendingTs = null; hasContent = false; flushLatch = false;
            }
        }
        bool cleanAfterEnable = !PageLeaveSavePolicy.NeedsSave(hasContent, flushLatch, false, false, LibraryStore.WriteError != null);
        Check("f6 120f (saving enabled -> page switch): departure save lands edited text, clears flags, and next clean switch costs 0 saves",
              needAfterEnable && savedOnSwitch1 && !hasContent && !flushLatch && cleanAfterEnable &&
              LibraryStore.WriteError == null &&
              File.ReadAllText(Path.Combine(sfData, "library.json")).Contains("edited-disabled", StringComparison.Ordinal));

        // (2) Serialise failure (undefined JsonElement in ExtensionData survives NumberRepairWalk) -> Save returns false -> page switch saves after recovery
        liveTx.Rtf = @"{\rtf1 edited-serfail}";
        hasContent = true; flushLatch = true; pendingTs = 0;
        sfLib.ExtensionData = new Dictionary<string, JsonElement> { ["poison"] = default };
        bool savedSerFail = LibraryStore.Save(sfLib);
        if (AutosavePolicy.ShouldClearUnsaved(savedSerFail))
        {
            pendingTs = null; hasContent = false; flushLatch = false;
        }
        else
        {
            pendingTs = AutosavePolicy.PendingAfterFailedSave(pendingTs, 10_000);
        }
        bool keptAfterSerFail = !savedSerFail && hasContent && flushLatch && pendingTs == 10_000 && LibraryStore.WriteError != null;
        // Timing check on AutosavePolicy: next keystroke 50 ms after failure gets 1500 ms delay (NOT 1 ms!)
        TimeSpan delayAfterFail = AutosavePolicy.NextDelay(TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(10_050 - pendingTs!.Value));
        TimeSpan stormIfOldKept = AutosavePolicy.NextDelay(TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(10_050 - 0));
        // Recover from serialise failure; switch page -> saves!
        sfLib.ExtensionData = null;
        bool needAfterSerFail = PageLeaveSavePolicy.NeedsSave(hasContent, flushLatch, false, false, LibraryStore.WriteError != null);
        bool savedSerRecover = false;
        if (needAfterSerFail)
        {
            savedSerRecover = LibraryStore.Save(sfLib);
            LibraryStore.Flush();
            if (AutosavePolicy.ShouldClearUnsaved(savedSerRecover))
            {
                pendingTs = null; hasContent = false; flushLatch = false;
            }
        }
        bool cleanAfterSerRecover = !PageLeaveSavePolicy.NeedsSave(hasContent, flushLatch, false, false, LibraryStore.WriteError != null);
        Check("f6 120f (serialise failure -> page switch + no save storm): Save returns false keeping flags, clock restarts so NextDelay=1500 ms (not 1 ms), page switch saves after recovery, next clean switch costs 0 saves",
              keptAfterSerFail && delayAfterFail == TimeSpan.FromMilliseconds(1500) && stormIfOldKept == TimeSpan.FromMilliseconds(1) &&
              needAfterSerFail && savedSerRecover && cleanAfterSerRecover && LibraryStore.WriteError == null &&
              File.ReadAllText(Path.Combine(sfData, "library.json")).Contains("edited-serfail", StringComparison.Ordinal),
              $"kept={keptAfterSerFail} delay={delayAfterFail.TotalMilliseconds}ms recovered={savedSerRecover} err={LibraryStore.WriteError ?? "null"}");

        // (3) Async write failure (Save returns true clearing flags, WriterLoop fails and sets WriteError) -> page switch retries via WriteError -> clean switch costs 0 saves
        string blocker = Path.Combine(sfRoot, "not-a-dir");
        File.WriteAllText(blocker, "block");
        liveTx.Rtf = @"{\rtf1 edited-writefail}";
        hasContent = true; flushLatch = true; pendingTs = 0;
        LibraryStore.Settings.DataFolder = Path.Combine(blocker, "unwritable");
        bool savedQueued = LibraryStore.Save(sfLib);
        LibraryStore.Flush();
        if (AutosavePolicy.ShouldClearUnsaved(savedQueued))
        {
            pendingTs = null; hasContent = false; flushLatch = false;
        }
        bool writeFailedWithClearFlags = savedQueued && !hasContent && !flushLatch && pendingTs == null &&
            LibraryStore.WriteError != null &&
            !File.ReadAllText(Path.Combine(sfData, "library.json")).Contains("edited-writefail", StringComparison.Ordinal);
        // Disk recovers: restore writable folder, switch page with flags clear -> WriteError forces departure save
        LibraryStore.Settings.DataFolder = sfData;
        bool needAfterWriteFail = PageLeaveSavePolicy.NeedsSave(hasContent, flushLatch, false, false, LibraryStore.WriteError != null);
        bool savedWriteRecover = false;
        if (needAfterWriteFail)
        {
            savedWriteRecover = LibraryStore.Save(sfLib);
            LibraryStore.Flush();
        }
        bool cleanAfterWriteRecover = !PageLeaveSavePolicy.NeedsSave(hasContent, flushLatch, false, false, LibraryStore.WriteError != null);
        Check("f6 120f (async write failure -> page switch): WriteError forces departure save even with flags clear, next good write clears WriteError and lands edit, subsequent clean switch costs 0 saves",
              writeFailedWithClearFlags && needAfterWriteFail && savedWriteRecover && cleanAfterWriteRecover &&
              LibraryStore.WriteError == null &&
              File.ReadAllText(Path.Combine(sfData, "library.json")).Contains("edited-writefail", StringComparison.Ordinal),
              $"wf={writeFailedWithClearFlags} need={needAfterWriteFail} err={LibraryStore.WriteError ?? "null"}");

        // (4) WM_ENDSESSION after async write failure (_pendingSinceTs == null, flags false, WriteError != null): saves and lands edit
        liveTx.Rtf = @"{\rtf1 edited-endsession}";
        LibraryStore.Settings.DataFolder = Path.Combine(blocker, "unwritable");
        LibraryStore.Save(sfLib);
        LibraryStore.Flush();
        bool errBeforeEndSession = LibraryStore.WriteError != null;
        LibraryStore.Settings.DataFolder = sfData;
        int endSessionSaves = 0;
        SessionEnd.Finish(
            () => { },
            () => SessionEnd.NeedsSave(hasPendingTimer: false, hasContentChange: false, hasUnsavedFlushChange: false, hasWriteError: LibraryStore.WriteError != null),
            () => { endSessionSaves++; LibraryStore.Save(sfLib); },
            LibraryStore.Flush);
        int idleEndSaves = 0;
        SessionEnd.Finish(
            () => { },
            () => SessionEnd.NeedsSave(hasPendingTimer: false, hasContentChange: false, hasUnsavedFlushChange: false, hasWriteError: LibraryStore.WriteError != null),
            () => { idleEndSaves++; LibraryStore.Save(sfLib); },
            LibraryStore.Flush);
        Check("f6 120f (WM_ENDSESSION after failed save): retries save when WriteError != null despite _pendingSinceTs == null, clears WriteError, and skips when clean",
              errBeforeEndSession && endSessionSaves == 1 && idleEndSaves == 0 && LibraryStore.WriteError == null &&
              File.ReadAllText(Path.Combine(sfData, "library.json")).Contains("edited-endsession", StringComparison.Ordinal),
              $"before={errBeforeEndSession} endSaves={endSessionSaves} idleSaves={idleEndSaves}");

        // (5) Sync merge protection: HasPendingForeign is false when no peer ops exist (0 saves),
        //     and true when a peer op arrives so save-before-merge logs the local unsaved edit before MergeForeign rebuilds _shadow.
        var localUnsavedStroke = new PenStroke { Color = "#AA0000", Points = new List<StrokePoint> { new(5, 5, 0.5f), new(9, 9, 0.5f) } };
        liveA.Strokes.Add(localUnsavedStroke);
        bool pendingWhenNoPeer = SyncLog.HasPendingForeign();
        var peerStroke2 = new PenStroke { Color = "#00AA00", Points = new List<StrokePoint> { new(2, 2, 0.5f), new(4, 4, 0.5f) } };
        string peerOp2 = JsonSerializer.Serialize(new
        {
            K = "st",
            Id = peerStroke2.Id,
            Parent = liveB.Id,
            J = JsonSerializer.Serialize(peerStroke2),
            N = 1L,
            A = "peer120ftest",
            Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        File.WriteAllText(Path.Combine(sfData, "oplog.peer120ftest.jsonl"), peerOp2 + "\n");
        bool pendingWhenPeerArrived = SyncLog.HasPendingForeign();
        // Save before merge (as RunForeignMerge does when unsaved && HasPendingForeign):
        LibraryStore.Save(sfLib);
        LibraryStore.Flush();
        var merged2 = SyncLog.MergeForeign(sfLib);
        bool pendingAfterMerge = SyncLog.HasPendingForeign();
        var sfOwnLogs = Directory.GetFiles(sfData, "oplog.*.jsonl")
            .Where(p => !Path.GetFileName(p).Equals("oplog.peer120ftest.jsonl", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string sfOwnText = sfOwnLogs.Length == 1 ? File.ReadAllText(sfOwnLogs[0]) : "";
        Check("f6 120f (sync merge): HasPendingForeign is false on idle ticks (0 saves), true when peer op arrives, and save-before-merge logs local edit to oplog before MergeForeign rebuilds _shadow",
              !pendingWhenNoPeer && pendingWhenPeerArrived && !pendingAfterMerge &&
              merged2.Contains(liveB.Id) &&
              sfOwnText.Contains(localUnsavedStroke.Id.ToString(), StringComparison.OrdinalIgnoreCase),
              $"noPeer={pendingWhenNoPeer} arrived={pendingWhenPeerArrived} after={pendingAfterMerge}");
    }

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
    void Handler(bool on) => Raise(events, on);
    LibraryStore.WriteInFlightChanged += Handler;
    Check("f10: idle, nothing is in flight", !LibraryStore.WriteInFlight);
    lib.Notebooks[0].Name = "A, edited";   // 78.8: with nothing new there is nothing to write
    using (var hold = Hold(libPath))
    {
        LibraryStore.Save(lib);
        Check("f10: a save against a held library.json is IN FLIGHT when Save returns", LibraryStore.WriteInFlight);
        Thread.Sleep(350);
        Check("f10: ...and still while the retries run (the shutdown block would still be up)", LibraryStore.WriteInFlight);
        LibraryStore.Flush();
    }
    Check("f10: ...and not once the write is over (parked, but over)", !LibraryStore.WriteInFlight);
    bool pair1 = WaitFor(events, () => events.Count >= 2);
    lock (events) Check("f10: the signal went true then false, once each", pair1 && events.SequenceEqual(new[] { true, false }),
                        string.Join(",", events));
    lock (events) events.Clear();
    LibraryStore.Save(lib);
    LibraryStore.Flush();
    bool pair2 = WaitFor(events, () => events.Count >= 2);
    lock (events) Check("f10: an ordinary save raises the same pair", pair2 && events.SequenceEqual(new[] { true, false }), string.Join(",", events));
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
        lib.Notebooks[0].Name = "edited";   // 78.8: with nothing new there is nothing to write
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
    void Handler(bool on) => Raise(events, on);
    LibraryStore.WriteInFlightChanged += Handler;

    // a burst of saves ends with the LAST one on disk, never an older one. Fix round (item 6): the burst must arrive while the
    // first write is still in progress, and that is made so rather than hoped for: library.json is held, so the first write's
    // first promote fails at once and the writer sleeps before its next try, the six saves take microseconds, and the hold is
    // released well inside that wait (the retries run for ~0.9 s). Without the hold a fast disk could finish each write before the
    // next save and a "keep the oldest" writer would pass by luck (control oldestwins gave 1 or 2 failing checks).
    using (var burstHold = Hold(libPath))
    {
        for (int i = 0; i < 6; i++) LibraryStore.Save(Lib("BURST-" + i));
    }
    LibraryStore.Flush();
    Check("f10 queue: after a burst of six saves library.json holds the LAST one",
          Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(libPath))!) == "BURST-5");
    bool matched = WaitFor(events, () => events.Count >= 2 && events.Count(x => x) == events.Count(x => !x));
    Check("f10 queue: ...nothing is in flight and the signal came in matched pairs ending false",
          matched && !LibraryStore.WriteInFlight && events.Count % 2 == 0 && events.Last() == false &&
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
    bool heldPair = WaitFor(events, () => events.Count >= 2);
    lock (events) Check("f10 queue: the in-flight signal went true once and false once for the whole held burst", heldPair && events.SequenceEqual(new[] { true, false }), string.Join(",", events));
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
    Expect("library.json that does not parse, no backup (follow-up: a safety copy was made, so the hint says so)", LibraryStore.LoadIssueKind.Unreadable, VeilTitle.CouldNotOpen, VeilHint.SafetyCopy, true, false, false, false, true);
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
    var onlyLeft = new AudioTakeAdoption.Result();
    onlyLeft.LeftAlone.Add(new AudioTakeAdoption.LeftAlone(Guid.NewGuid(), "D", "gone.m4a", "not on disk"));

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
    var shownQuiet = shown.ToList(); shown.Clear();
    bool e = AudioTakeAdoption.Announce(new AudioTakeAdoption.Result(), shown.Add);
    bool f = AudioTakeAdoption.Announce(null, shown.Add);
    var none = new List<string>();
    Check("status (owner ruling 2026-10-25): a page left alone only (logged), an empty result and no result say nothing",
          !AudioTakeAdoption.Announce(onlyLeft, none.Add) && !e && !f && none.Count == 0, string.Join(" | ", none));
    Check("status (owner rulings 2026-10-29, round 4): a NEWER take beside a page's recording is NOT said by the status line any more - a status line fades after about three seconds and this is said once, as a dialog (KeptOffNotice)",
          !d && shownQuiet.Count == 0 && AudioTakeAdoption.StatusLine(quiet) == null, string.Join(" | ", shownQuiet));
    shown.Clear();
    var several = new AudioTakeAdoption.Result();
    for (int i = 0; i < 3; i++) several.Unattached.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "p" + i, "z"));
    bool g3 = AudioTakeAdoption.Announce(several, shown.Add);
    Check("status (round 4): ...several newer takes say nothing either", !g3 && shown.Count == 0);
    shown.Clear();
    var mixed = new AudioTakeAdoption.Result();
    mixed.Repointed.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "B", "y")); mixed.Unattached.Add(new AudioTakeAdoption.AdoptedTake(Guid.NewGuid(), "C", "z"));
    AudioTakeAdoption.Announce(mixed, shown.Add);
    Check("status (round 4): a re-linked page and a newer take at once are ONE line saying only the re-link",
          shown.Count == 1 && shown[0].Contains("Re-linked") && !shown[0].Contains("newer recording") && !shown[0].Contains("unfinished"), string.Join(" | ", shown));
});

Run("k6 a folder that holds only snapshots", () =>
{
    var (root, anchor, data) = Case("k6");
    string bdir = Path.Combine(data, "backups");
    Directory.CreateDirectory(bdir);
    WriteSettings(anchor, data);
    // round 5 (review minor): fixed UTC instants, not UtcNow - 10 days. On 2026-11-03 between 15:00 and 16:00 local that instant fell in the
    // repeated DST hour of 2026-10-25 and this check failed on unmodified code. The newest is compared as the LOCAL label SnapshotsIn
    // reports (it returns f.LastWriteTime), so no conversion back to UTC (ambiguous in that hour) is involved.
    var t0 = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
    for (int i = 0; i < 12; i++)
    {
        string f = Path.Combine(bdir, $"library-20260101-{i:D2}0000.json");
        WriteLib(f, Lib("SNAP" + i));
        File.SetLastWriteTimeUtc(f, t0.AddHours(i));
    }
    Check("k6: HasLibraryIn still says no (a snapshot is never opened by itself, so it must not skip the confirmation)", !LibraryStore.HasLibraryIn(data));
    int n = LibraryStore.SnapshotsIn(data, out var newest);
    Check("k6: SnapshotsIn counts the 12 and finds the newest", n == 12 && Math.Abs((newest - t0.AddHours(11).ToLocalTime()).TotalSeconds) < 5, n + " / " + newest);
    // the instants that failed (2026-10-24 14:44 UTC + 0..11 h ends at 2026-10-25 01:44 UTC, inside the repeated hour of the DST end in Europe),
    // injected: the check must hold whatever the clock was when the harness ran
    var tDst = new DateTime(2026, 10, 24, 14, 44, 0, DateTimeKind.Utc);
    string dstRoot = Path.Combine(root, "k6dst"); string dstB = Path.Combine(dstRoot, "backups"); Directory.CreateDirectory(dstB);
    for (int i = 0; i < 12; i++)
    {
        string f = Path.Combine(dstB, $"library-20261024-{i:D2}0000.json");
        WriteLib(f, Lib("DST" + i));
        File.SetLastWriteTimeUtc(f, tDst.AddHours(i));
    }
    int nDst = LibraryStore.SnapshotsIn(dstRoot, out var newestDst);
    var expectDst = Enumerable.Range(0, 12).Max(i => tDst.AddHours(i).ToLocalTime());
    double oldWayDiff = Math.Abs((newestDst.ToUniversalTime() - tDst.AddHours(11)).TotalSeconds);
    Check("k6 (round 5): ...with the clock instants that failed (2026-10-24 14:44 UTC, then hourly to 2026-10-25 01:44 UTC) the count is 12 and the newest is the newest local label",
          nDst == 12 && Math.Abs((newestDst - expectDst).TotalSeconds) < 5, nDst + " / " + newestDst + " expected " + expectDst);
    Note("k6 round 5", $"on these instants the OLD comparison (newest.ToUniversalTime() against t0 + 11 h) is off by {oldWayDiff:F0} s on this machine's time zone ({TimeZoneInfo.Local.Id})");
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
    Check("f11 (e): nothing to say, no status line (an empty result; and a result that only left a page alone)",
          AudioTakeAdoption.StatusLine(new AudioTakeAdoption.Result()) == null &&
          AudioTakeAdoption.StatusLine(new AudioTakeAdoption.Result { LeftAlone = { new AudioTakeAdoption.LeftAlone(Guid.NewGuid(), "D", "gone.m4a", "not on disk") } }) == null);
    Check("f11 (e, owner rulings 2026-10-29, round 4): the first pass NOTED the newer take3 beside page 2's recording in the library (the one-time notice rests on that record), the second pass still SEES it but notes nothing again, and the status line never says it",
          r.RecordsChanged && lib.KeptOffTakes != null && lib.KeptOffTakes.Count(x => x.PageId == k2.Id && x.File.EndsWith("-take3.m4a")) == 1 && lib.KeptOffTakes.Count == 1
          && r2.Unattached.Count >= 1 && !r2.RecordsChanged && AudioTakeAdoption.StatusLine(r2) == null, AudioTakeAdoption.StatusLine(r2) ?? "(none)");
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
    MoveDir(A, B);                                          // the folder moved; the pages still say A\audio\...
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
    MoveDir(B, C);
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
// FOLLOW-UP (owner ruling 2026-10-21, after the merge of wave A): the screen step 9 FAIL (WM_ENDSESSION during a
// recording) and the round-3 reviewer's minors 1-3. Item 4 (the window's own wiring) is the whole-member pins at the end.
// ---------------------------------------------------------------------------

void SetRepairNotice(string? s) =>
    typeof(LibraryStore).GetProperty("RepairNotice")!.GetSetMethod(true)!.Invoke(null, new object?[] { s });

// item 2 (round 3 minor 1, reviewer K28c): a refused "Use the newer copy" read the parked copy with noteRepairs on, so
// RepairNotice named a page that was never loaded and pointed at a crash.log line that does not exist.
Run("follow-up item 2: a refused 'Use the newer copy' leaves no repair notice for a copy that was never loaded", () =>
{
    NotePage Wide() => new NotePage { Name = "Wide28c", PageSize = PageSizePreset.Custom, PageWidth = 1e308, PageHeight = 100, PageUnit = PageSizeUnit.Inches };
    var (root, anchor, data) = Case("fu-k28c");
    Directory.CreateDirectory(data);
    WriteSettings(anchor, data);
    string libPath = Path.Combine(data, "library.json"), pend = Path.Combine(data, "library.pending.json"), crash = Path.Combine(data, "crash.log");
    WriteLib(libPath, Lib("LIB28C"));
    WriteLib(pend, Lib("PEND28C", Wide()));
    var t0 = DateTime.UtcNow.AddHours(-3);
    File.SetLastWriteTimeUtc(libPath, t0); File.SetLastWriteTimeUtc(pend, t0.AddMinutes(30));
    string hLib = Sha(libPath), hPend = Sha(pend);
    ResetStore(anchor);
    SetRepairNotice(null);
    LibraryStore.Load();
    Check("fu2: the readable newer copy beside an older library.json stops the load as the parked-copy stop",
          LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer, LibraryStore.LoadIssue.ToString());
    bool adopted; string why;
    using (Hold(libPath)) adopted = LibraryStore.AdoptParkedCopy(out why);
    Check("fu2: library.json held by another program: 'Use the newer copy' is refused, with the stated words",
          !adopted && why.Contains("could not be replaced") && why.Contains("Nothing was changed"), why);
    Check("fu2: ...the refusal did NOT announce a repair of the copy that was never loaded", LibraryStore.RepairNotice == null, LibraryStore.RepairNotice ?? "");
    Check("fu2: ...and wrote nothing: no crash.log, both files byte-identical", !File.Exists(crash) && Sha(libPath) == hLib && Sha(pend) == hPend);
    LibraryStore.KeepLibraryOverParkedCopy();
    LibraryStore.ResetPendingLoad();
    var kept = LibraryStore.Load();
    Check("fu2: 'Keep library.json' then opens the old library", !LibraryStore.LoadFailed && Marker(kept) == "LIB28C", LibraryStore.LoadError ?? Marker(kept));
    Check("fu2: ...and the window has no repair notice to show (ReportStorageProblems shows RepairNotice and nothing else)",
          LibraryStore.RepairNotice == null, LibraryStore.RepairNotice ?? "");
    Check("fu2: ...crash.log holds no 'library repair' line (there is nothing to point at)", !File.Exists(crash) || !File.ReadAllText(crash).Contains("library repair"));
    Check("fu2: ...the parked copy is still there, byte-identical", Sha(pend) == hPend);
});

// item 3 (round 3 minor 3, pre-existing on main): the Unreadable stop wrote library.json.corrupt BEFORE the user chose,
// replacing any earlier one, while the veil said "Nothing has been changed on disk".
Run("follow-up item 3: a safety copy of an unparsable library.json never replaces an earlier one, and the words are true", () =>
{
    string[] Names(string d) => Directory.GetFiles(d).Select(f => Path.GetFileName(f)!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    string Tree3(string d) => string.Join("|", Directory.GetFileSystemEntries(d, "*", SearchOption.AllDirectories)
        .OrderBy(x => x, StringComparer.Ordinal).Select(f => Path.GetRelativePath(d, f) + (File.Exists(f) ? ":" + Sha(f) + ":" + File.GetLastWriteTimeUtc(f).Ticks : "")));

    // A: an earlier library.json.corrupt, an unparsable library.json, no backup
    var (rootA, anchorA, dataA) = Case("fu-corrupt-a");
    Directory.CreateDirectory(dataA); WriteSettings(anchorA, dataA);
    string libA = Path.Combine(dataA, "library.json"), earlier = libA + ".corrupt";
    File.WriteAllText(earlier, "EARLIER-CORRUPT-COPY");
    File.WriteAllText(libA, "garbage {{{ one");
    var earlierTime = File.GetLastWriteTimeUtc(earlier);
    string hLibA = Sha(libA), hEarlier = Sha(earlier);
    ResetStore(anchorA);
    LibraryStore.Load();
    Check("fu3: the unparsable library.json with no backup stops the load as Unreadable", LibraryStore.LoadFailed && LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.Unreadable, LibraryStore.LoadIssue.ToString());
    Check("fu3: ...the EARLIER library.json.corrupt is byte-identical and was not written again", Sha(earlier) == hEarlier && File.GetLastWriteTimeUtc(earlier) == earlierTime);
    Check("fu3: ...library.json itself is byte-identical", Sha(libA) == hLibA);
    var copy1 = LibraryStore.SafetyCopyPath;
    Check("fu3: ...a safety copy was made under a NEW name, holding the unreadable bytes",
          copy1 != null && copy1 != earlier && Path.GetFileName(copy1).StartsWith("library.json.corrupt-") && File.ReadAllText(copy1) == "garbage {{{ one", copy1 ?? "(none)");
    Check("fu3: ...exactly one file was added to the folder", Names(dataA).Length == 3, string.Join(",", Names(dataA)));
    string err = LibraryStore.LoadError ?? "";
    Check("fu3: ...the stop's text says a safety copy was kept, names it, and says no file was changed or removed",
          copy1 != null && err.Contains("safety copy") && err.Contains(Path.GetFileName(copy1)) && err.Contains("has not changed or removed any of your files"), err);
    var v = LibraryStore.VeilFor(LibraryStore.LoadIssue);
    string hint = LoadStopVeil.HintText(v.Hint);
    Check("fu3: ...the veil's hint is the safety-copy one and does not claim 'Nothing has been changed on disk'",
          v.Hint == VeilHint.SafetyCopy && hint.Contains("safety copy") && !hint.Contains("Nothing has been changed on disk"), v.Hint + ": " + hint);
    Check("fu3: ...it still offers Try again and Open the folder, and nothing else", v.Retry && v.Folder && !v.Choose && !v.Adopt && !v.Keep, v.ToString());
    string treeA = Tree3(dataA);
    for (int i = 0; i < 2; i++) { LibraryStore.ResetPendingLoad(); LibraryStore.Load(); }
    Check("fu3: Try again on the very same stop (twice) adds nothing: same copy, same folder, every byte and time unchanged",
          LibraryStore.SafetyCopyPath == copy1 && Tree3(dataA) == treeA, string.Join(",", Names(dataA)));

    // B: a different unreadable library.json later -> another new copy; the first copy and the earlier one are untouched
    File.WriteAllText(libA, "garbage {{{ two");
    LibraryStore.ResetPendingLoad(); LibraryStore.Load();
    var copy2 = LibraryStore.SafetyCopyPath;
    Check("fu3: a different unreadable library.json is kept under yet another name; the first copy and the earlier file stay as they were",
          copy2 != null && copy2 != copy1 && copy2 != earlier && File.ReadAllText(copy2) == "garbage {{{ two" &&
          File.ReadAllText(copy1!) == "garbage {{{ one" && Sha(earlier) == hEarlier && Names(dataA).Length == 4, string.Join(",", Names(dataA)));
    File.WriteAllText(libA, "garbage {{{ three");
    LibraryStore.ResetPendingLoad(); LibraryStore.Load();
    var copy3 = LibraryStore.SafetyCopyPath;
    Check("fu3: ...and a third in the same second gets its own name too (nothing is ever replaced)",
          copy3 != null && copy3 != copy1 && copy3 != copy2 && File.ReadAllText(copy3) == "garbage {{{ three" &&
          File.ReadAllText(copy2!) == "garbage {{{ two" && File.ReadAllText(copy1!) == "garbage {{{ one" && Names(dataA).Length == 5, string.Join(",", Names(dataA)));

    // D: nothing in the way: the plain name is used
    var (rootD, anchorD, dataD) = Case("fu-corrupt-d");
    Directory.CreateDirectory(dataD); WriteSettings(anchorD, dataD);
    string libD = Path.Combine(dataD, "library.json");
    File.WriteAllText(libD, "garbage {{{ plain");
    ResetStore(anchorD); LibraryStore.Load();
    Check("fu3: with no earlier copy the plain name library.json.corrupt is used", LibraryStore.SafetyCopyPath == libD + ".corrupt" && File.ReadAllText(libD + ".corrupt") == "garbage {{{ plain", LibraryStore.SafetyCopyPath ?? "(none)");

    // E: the backup is opened (not a stop): the notice names the copy that really exists
    var (rootE, anchorE, dataE) = Case("fu-corrupt-e");
    Directory.CreateDirectory(dataE); WriteSettings(anchorE, dataE);
    string libE = Path.Combine(dataE, "library.json");
    File.WriteAllText(libE + ".corrupt", "EARLIER-E");
    File.WriteAllText(libE, "garbage {{{ e");
    WriteLib(libE + ".bak", Lib("BAK-E"));
    ResetStore(anchorE);
    var libEl = LibraryStore.Load();
    string notice = LibraryStore.LoadNotice ?? "";
    var copyE = LibraryStore.SafetyCopyPath;
    Check("fu3: library.json unparsable WITH a good backup: the backup opens, the earlier .corrupt is untouched, a new dated copy exists",
          !LibraryStore.LoadFailed && Marker(libEl) == "BAK-E" && File.ReadAllText(libE + ".corrupt") == "EARLIER-E" && copyE != null && copyE != libE + ".corrupt" && File.ReadAllText(copyE) == "garbage {{{ e", copyE ?? "(none)");
    Check("fu3: ...and the notice names the copy that exists, not a file name that was not written",
          copyE != null && notice.Contains(Path.GetFileName(copyE)) && !notice.Contains("kept as library.json.corrupt beside"), notice);

    // F: the backup cannot be read either (held): a read-error stop, after a copy was made -> the words say so
    var (rootF, anchorF, dataF) = Case("fu-corrupt-f");
    Directory.CreateDirectory(dataF); WriteSettings(anchorF, dataF);
    string libF = Path.Combine(dataF, "library.json");
    File.WriteAllText(libF, "garbage {{{ f");
    WriteLib(libF + ".bak", Lib("BAK-F"));
    ResetStore(anchorF);
    using (Hold(libF + ".bak")) LibraryStore.Load();
    var vF = LibraryStore.VeilFor(LibraryStore.LoadIssue);
    Check("fu3: library.json unparsable and its backup held: a read-error stop whose hint and text admit the safety copy",
          LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ReadError && vF.Hint == VeilHint.SafetyCopy && LibraryStore.SafetyCopyPath != null &&
          (LibraryStore.LoadError ?? "").Contains(Path.GetFileName(LibraryStore.SafetyCopyPath!)), LibraryStore.LoadIssue + " " + vF.Hint);

    // an early stop (the storage folder is missing) right after a load that made a safety copy: the earlier load's copy
    // must not be named in this stop's text (Load clears it before anything is read)
    var (rootI, anchorI, dataI) = Case("fu-corrupt-i");
    WriteSettings(anchorI, dataI);                        // dataI is never created: the folder stop
    ResetStore(anchorI); LibraryStore.Load();
    Check("fu3: a folder stop right after a load that made a safety copy does not mention it (the copy does not leak into the next load)",
          LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.FolderNotFound && LibraryStore.SafetyCopyPath == null && !(LibraryStore.LoadError ?? "").Contains("safety copy"),
          LibraryStore.LoadIssue + " " + (LibraryStore.LoadError ?? "").Replace(Environment.NewLine, " "));

    // G: a stub ({}) is not copied (it did not throw), so the generic words ARE true
    var (rootG, anchorG, dataG) = Case("fu-corrupt-g");
    Directory.CreateDirectory(dataG); WriteSettings(anchorG, dataG);
    File.WriteAllText(Path.Combine(dataG, "library.json"), "{}");
    string treeG = Tree3(dataG);
    ResetStore(anchorG); LibraryStore.Load();
    var vG = LibraryStore.VeilFor(LibraryStore.LoadIssue);
    Check("fu3: a stub library.json ({}) with no backup: no copy is made, the folder is byte-identical, and the plain 'Nothing has been changed on disk' hint is the one shown",
          LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.Unreadable && LibraryStore.SafetyCopyPath == null && Tree3(dataG) == treeG && vG.Hint == VeilHint.Generic, LibraryStore.LoadIssue + " " + vG.Hint);

    // the state does not leak into the next load
    var (rootH, anchorH, dataH) = Case("fu-corrupt-h");
    Directory.CreateDirectory(dataH); WriteSettings(anchorH, dataH);
    WriteLib(Path.Combine(dataH, "library.json"), Lib("FINE"));
    ResetStore(anchorH); LibraryStore.Load();
    Check("fu3: a load that finds nothing wrong carries no safety copy over from an earlier load", LibraryStore.SafetyCopyPath == null && !LibraryStore.LoadFailed);
});

// item 4, words: the veil's title and hint moved out of MainWindow, so a swap of two of them is a failing check here.
Run("follow-up item 4: the veil's words, state by state", () =>
{
    Check("veil words: the four titles are the four sentences",
          LoadStopVeil.TitleText(VeilTitle.FolderNotFound) == "Quill could not find your notebooks folder" &&
          LoadStopVeil.TitleText(VeilTitle.NewerCopy) == "A newer saved copy was found" &&
          LoadStopVeil.TitleText(VeilTitle.CouldNotReadNow) == "Quill could not read your library right now" &&
          LoadStopVeil.TitleText(VeilTitle.CouldNotOpen) == "Quill could not open your library");
    string hGeneric = LoadStopVeil.HintText(VeilHint.Generic), hFolder = LoadStopVeil.HintText(VeilHint.Folder),
           hParked = LoadStopVeil.HintText(VeilHint.Parked), hUnread = LoadStopVeil.HintText(VeilHint.ParkedUnreadable),
           hSafety = LoadStopVeil.HintText(VeilHint.SafetyCopy);
    Check("veil words: the folder hint says nothing was created and that a folder choice tells Quill where to look",
          hFolder.StartsWith("Nothing has been created or changed.") && hFolder.Contains("Choosing a folder"));
    Check("veil words: the parked-copy hint says nothing has been changed YET and that Quill writes nothing until the user chooses",
          hParked.StartsWith("Nothing has been changed on disk yet.") && hParked.Contains("until you choose"));
    Check("veil words: the unreadable-copy hint sends the user to put a library.json there and press Try again",
          hUnread.StartsWith("Nothing has been changed on disk.") && hUnread.Contains("until a library.json is in that folder") && hUnread.Contains("Try again"));
    Check("veil words: the generic hint points at the backups folder and Try again",
          hGeneric.StartsWith("Nothing has been changed on disk.") && hGeneric.Contains("backups folder") && hGeneric.Contains("try again"));
    Check("veil words: the safety-copy hint admits the only file that may have been added, and never says 'Nothing has been changed on disk'",
          hSafety.Contains("safety copy") && hSafety.Contains("never replaced") && !hSafety.Contains("Nothing has been changed on disk"));
    Check("veil words: the five hints are five different sentences", new[] { hGeneric, hFolder, hParked, hUnread, hSafety }.Distinct().Count() == 5);
    // the decision: the safety-copy hint only when nothing more specific applies
    Check("veil words: Decide(..., safetyCopy) picks the safety-copy hint for a plain stop and never over the folder, parked or unreadable-copy hints",
          LoadStopVeil.Decide(false, false, false, false, false, true, safetyCopy: true).Hint == VeilHint.SafetyCopy &&
          LoadStopVeil.Decide(false, false, true, false, false, true, safetyCopy: true).Hint == VeilHint.SafetyCopy &&
          LoadStopVeil.Decide(true, false, false, false, false, true, safetyCopy: true).Hint == VeilHint.Folder &&
          LoadStopVeil.Decide(false, true, false, true, false, true, safetyCopy: true).Hint == VeilHint.Parked &&
          LoadStopVeil.Decide(false, true, false, false, true, true, safetyCopy: true).Hint == VeilHint.ParkedUnreadable &&
          LoadStopVeil.Decide(false, false, false, false, false, true, safetyCopy: false).Hint == VeilHint.Generic);
});

// item 1 (screen step 9): WM_ENDSESSION while a recording runs.
Run("follow-up item 1: RecorderStop guards every step of a recorder stop", () =>
{
    var order = new List<string>();
    var ok = RecorderStop.Run(async () => { await Task.Yield(); order.Add("stop"); }, async () => { await Task.Yield(); order.Add("finish"); }, () => order.Add("release")).Result;
    Check("recorder stop: stop, finish, release in that order; the file is finalised; nothing to report",
          string.Join(",", order) == "stop,finish,release" && ok.Finalised && ok.Problem == null, string.Join(",", order));

    order.Clear();
    RecorderStopReport rel = default; Exception? leaked = null;
    try { rel = RecorderStop.Run(async () => { await Task.Yield(); order.Add("stop"); }, async () => { await Task.Yield(); order.Add("finish"); },
                                 () => { order.Add("release"); throw new InvalidOperationException("The specified object or value does not exist."); }).Result; }
    catch (Exception ex) { leaked = ex; }
    Check("recorder stop: the release THROWS after the file was finished (the screen run's failure): nothing leaves the call, the file is still reported finalised",
          leaked == null && rel.Finalised, leaked?.GetType().Name ?? "");
    Check("recorder stop: ...and the report says which step it was, in the exception's own words",
          (rel.Problem ?? "").Contains("releasing the capture") && (rel.Problem ?? "").Contains("The specified object or value does not exist."), rel.Problem ?? "(null)");

    order.Clear();
    var fin = RecorderStop.Run(async () => { await Task.Yield(); order.Add("stop"); }, () => throw new InvalidOperationException("finish failed"), () => order.Add("release")).Result;
    Check("recorder stop: FinishAsync throws -> the file is NOT reported finalised, the release still ran, the problem says finishing",
          !fin.Finalised && order.Contains("release") && (fin.Problem ?? "").Contains("finishing the file") && (fin.Problem ?? "").Contains("finish failed"), fin.Problem ?? "(null)");

    order.Clear();
    var stp = RecorderStop.Run(() => throw new InvalidOperationException("stop failed"), async () => { await Task.Yield(); order.Add("finish"); }, () => order.Add("release")).Result;
    Check("recorder stop: StopAsync throws -> FinishAsync is not attempted, the release still ran, not finalised",
          !stp.Finalised && !order.Contains("finish") && order.Contains("release"), string.Join(",", order));

    order.Clear();
    var both = RecorderStop.Run(() => throw new InvalidOperationException("A"), async () => { await Task.Yield(); }, () => throw new InvalidOperationException("B")).Result;
    Check("recorder stop: both a stop failure and a release failure are both reported", (both.Problem ?? "").Contains("A") && (both.Problem ?? "").Contains("B") && !both.Finalised, both.Problem ?? "(null)");

    var none = RecorderStop.Run(null, null, () => order.Add("release")).Result;
    Check("recorder stop: no recording object -> only the release runs and nothing is claimed finalised", !none.Finalised && none.Problem == null && order.Contains("release"));
});

// FIX ROUND (the follow-up's review). The stop is now driven through the REAL AudioRecorder (compiled in; the three
// platform calls are faked by RecorderRig through AudioRecorder's test seam), so the recorder contract the checks run
// against is the shipping one: StopRecordingAsync NEVER throws; a failure is only in TakeFinalised / LastStopProblem.
Run("fix round item 2: RecorderStop reports the finished file BEFORE the release starts", () =>
{
    var seen = new List<string>();
    RecorderStopReport atFinished = default;
    var ok = RecorderStop.Run(async () => { await Task.Yield(); }, async () => { await Task.Yield(); },
                              () => seen.Add("release"), done => { seen.Add("finished"); atFinished = done; }).Result;
    Check("recorder stop: the outcome is handed over BEFORE the release, and it is the finished file",
          string.Join(",", seen) == "finished,release" && atFinished.Finalised && atFinished.Problem == null && ok.Finalised, string.Join(",", seen));

    seen.Clear(); atFinished = default;
    RecorderStop.Run(async () => { await Task.Yield(); }, () => throw new InvalidOperationException("finish failed"),
                     () => seen.Add("release"), done => { seen.Add("finished"); atFinished = done; }).Wait();
    Check("recorder stop: a failed finish is handed over before the release too, as not finalised, with the problem",
          string.Join(",", seen) == "finished,release" && !atFinished.Finalised && (atFinished.Problem ?? "").Contains("finishing the file") && (atFinished.Problem ?? "").Contains("finish failed"),
          string.Join(",", seen) + " " + atFinished.Problem);

    // the release HANGS: the outcome is already out, and observable while the release is stuck (no sleep: an event)
    var gate = new ManualResetEventSlim(false); var told = new ManualResetEventSlim(false);
    RecorderStopReport hungTold = default;
    var hung = Task.Run(() => RecorderStop.Run(async () => { await Task.Yield(); }, async () => { await Task.Yield(); },
                                               () => gate.Wait(), done => { hungTold = done; told.Set(); }));
    bool toldInTime = told.Wait(10000);
    Check("recorder stop: while the release is STUCK the finished file has already been reported, and the stop has not ended",
          toldInTime && hungTold.Finalised && !hung.IsCompleted, $"told={toldInTime} finalised={hungTold.Finalised} ended={hung.IsCompleted}");
    gate.Set();
    Check("recorder stop: ...and when the release returns the stop ends with the same report", hung.Wait(10000) && hung.Result.Finalised);

    seen.Clear();
    var cb = RecorderStop.Run(async () => { await Task.Yield(); }, async () => { await Task.Yield(); },
                              () => seen.Add("release"), done => throw new InvalidOperationException("the callback threw")).Result;
    Check("recorder stop: a callback that throws changes nothing - the release still ran and the file is still reported finalised",
          cb.Finalised && seen.Contains("release"));
});

Run("fix round: the REAL AudioRecorder's stop never throws, and tells the truth about the file before the release", () =>
{
    Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }
    var (root, anchor, data) = Case("fr-recorder");
    Directory.CreateDirectory(data);
    string Take(string n) { var p = Path.Combine(data, n + ".m4a"); File.WriteAllBytes(p, Array.Empty<byte>()); return p; }

    // an ordinary stop
    var t1 = Take("ok"); var r1 = new RecorderRig(t1, Step.Ok, Step.Ok, Step.Ok, 71575);
    Check("recorder: a recorder that was attached is recording", r1.Recorder.IsRecording && r1.Recorder.RecordingStartTicks != 0);
    TimeSpan d1 = default; Exception? e1 = null;
    try { d1 = r1.Recorder.StopRecordingAsync().Result; } catch (Exception ex) { e1 = ex; }
    Check("recorder: an ordinary stop returns the elapsed time, finalises, reports no problem, and is no longer recording",
          e1 == null && d1.TotalSeconds >= 4.2 && d1.TotalSeconds < 30 && r1.Recorder.TakeFinalised && r1.Recorder.LastStopProblem == null && !r1.Recorder.IsRecording
          && r1.StopCalls == 1 && r1.FinishCalls == 1 && r1.ReleaseCalls == 1, e1?.Message ?? "");
    var again = r1.Recorder.StopRecordingAsync().Result;
    Check("recorder: a second stop does nothing (no step runs again) and returns zero", again == TimeSpan.Zero && r1.StopCalls == 1 && r1.FinishCalls == 1 && r1.ReleaseCalls == 1);

    // the screen run's failure: the release throws after the file was finished
    var t2 = Take("relthrow"); var r2 = new RecorderRig(t2, Step.Ok, Step.Ok, Step.Throw, 71575);
    TimeSpan d2 = default; Exception? e2 = null;
    try { d2 = r2.Recorder.StopRecordingAsync().Result; } catch (Exception ex) { e2 = ex; }
    Check("recorder: a release that THROWS does not leave StopRecordingAsync (it returns the elapsed time)", e2 == null && d2.TotalSeconds >= 4.2, e2?.GetType().Name ?? "");
    Check("recorder: ...the file IS reported finalised, and the problem names the release in the platform's own words",
          r2.Recorder.TakeFinalised && (r2.Recorder.LastStopProblem ?? "") == "releasing the capture: InvalidOperationException: " + RecorderRig.DeadCapture, r2.Recorder.LastStopProblem ?? "(null)");
    Check("recorder: ...and the recorder is stopped and clean even though the release threw (Cleanup clears first)", !r2.Recorder.IsRecording && r2.ReleaseCalls == 1);

    // finishing fails after some bytes are on disk
    var t3 = Take("finthrow"); var r3 = new RecorderRig(t3, Step.Ok, Step.Throw, Step.Ok, 10);
    Exception? e3 = null;
    try { r3.Recorder.StopRecordingAsync().Wait(); } catch (Exception ex) { e3 = ex; }
    Check("recorder: a FinishAsync that throws does not leave StopRecordingAsync either; NOT finalised, the problem says finishing, and the release still ran",
          e3 == null && !r3.Recorder.TakeFinalised && (r3.Recorder.LastStopProblem ?? "") == "finishing the file: InvalidOperationException: " + RecorderRig.DeadCapture
          && r3.ReleaseCalls == 1 && !r3.Recorder.IsRecording, r3.Recorder.LastStopProblem ?? "(null)");

    // StopAsync fails: FinishAsync is not attempted
    var t4 = Take("stopthrow"); var r4 = new RecorderRig(t4, Step.Throw, Step.Ok, Step.Ok, 0);
    r4.Recorder.StopRecordingAsync().Wait();
    Check("recorder: a StopAsync that throws -> FinishAsync is not attempted, the release still runs, not finalised",
          r4.FinishCalls == 0 && r4.ReleaseCalls == 1 && !r4.Recorder.TakeFinalised && (r4.Recorder.LastStopProblem ?? "").StartsWith("finishing the file:"));

    // both fail
    var t5 = Take("boththrow"); var r5 = new RecorderRig(t5, Step.Ok, Step.Throw, Step.Throw, 10);
    r5.Recorder.StopRecordingAsync().Wait();
    Check("recorder: a failed finish AND a failed release are both reported, in that order",
          (r5.Recorder.LastStopProblem ?? "") == "finishing the file: InvalidOperationException: " + RecorderRig.DeadCapture + "; releasing the capture: InvalidOperationException: " + RecorderRig.DeadCapture,
          r5.Recorder.LastStopProblem ?? "(null)");

    // the release HANGS after the file was finished (fix round item 2): the truth is published before it, and observable while it hangs
    var t6 = Take("relhang"); var r6 = new RecorderRig(t6, Step.Ok, Step.Ok, Step.Hang, 71575);
    var stopping = Task.Run(() => r6.Recorder.StopRecordingAsync());
    bool released = r6.ReleaseStarted.Wait(10000);
    Check("recorder (item 2): while the release HANGS the stop has not ended, yet TakeFinalised is already true and no problem is recorded",
          released && !stopping.IsCompleted && r6.Recorder.TakeFinalised && r6.Recorder.LastStopProblem == null, $"released={released} ended={stopping.IsCompleted} finalised={r6.Recorder.TakeFinalised}");
    Check("recorder (item 2): ...and the recorder already says it is not recording (the UI must not stay on)", !r6.Recorder.IsRecording);
    r6.Free();
    Check("recorder (item 2): ...when the release finally returns the stop ends with the elapsed time", stopping.Wait(10000) && stopping.Result.TotalSeconds >= 4.2);

    // finishing HANGS: nothing is claimed
    var t7 = Take("finhang"); var r7 = new RecorderRig(t7, Step.Ok, Step.Hang, Step.Ok, 5000);
    var stopping7 = Task.Run(() => r7.Recorder.StopRecordingAsync());
    bool fs = r7.FinishStarted.Wait(10000);
    Check("recorder: while FinishAsync hangs the file is NOT claimed finalised and the recorder still says it is recording",
          fs && !stopping7.IsCompleted && !r7.Recorder.TakeFinalised && r7.Recorder.IsRecording && r7.ReleaseCalls == 0);
    // round 3 (item 2, K38): after a shutdown stop was attempted the recorder counts as stopped, even though its finish never returned
    r7.Recorder.MarkStoppedAtShutdown();
    Check("recorder (round 3, K38): MarkStoppedAtShutdown makes a recorder whose finish hangs say it is NOT recording and report zero elapsed time",
          !r7.Recorder.IsRecording && r7.Recorder.ElapsedTime == TimeSpan.Zero);
    // (asked on a worker with a bound: a recorder that still counted as recording would run a second stop and wait on the hung finish)
    var again7 = Task.Run(() => r7.Recorder.StopRecordingAsync());
    bool again7Done = again7.Wait(3000);
    Check("recorder (round 3, K38): ...and a stop asked for afterwards starts nothing (no second stop on the same platform objects) and returns zero at once",
          again7Done && again7.Result == TimeSpan.Zero && r7.StopCalls == 1 && r7.FinishCalls == 1, $"done={again7Done} stops={r7.StopCalls}");
    Check("recorder (round 3, K38): ...and it never throws, on an idle recorder or called twice", Throws(() => { r7.Recorder.MarkStoppedAtShutdown(); new AudioRecorder().MarkStoppedAtShutdown(); }) == null);
    r7.Free(); stopping7.Wait(10000);

    // idle
    var r8 = new RecorderRig(Take("idle"), Step.Ok, Step.Ok, Step.Ok, 0, running: false);
    Check("recorder: a recorder that is not recording stops to zero and runs nothing", r8.Recorder.StopRecordingAsync().Result == TimeSpan.Zero && r8.StopCalls + r8.FinishCalls + r8.ReleaseCalls == 0 && !r8.Recorder.IsRecording);
});

Run("fix round item 3: AudioRecorder.HasAudioContent, the REAL predicate between a finished take and File.Delete", () =>
{
    var (root, anchor, data) = Case("fr-hascontent");
    Directory.CreateDirectory(data);
    string missing = Path.Combine(data, "missing.m4a"), empty = Path.Combine(data, "empty.m4a"), one = Path.Combine(data, "one.m4a"), full = Path.Combine(data, "full.m4a");
    File.WriteAllBytes(empty, Array.Empty<byte>()); File.WriteAllBytes(one, new byte[1]); File.WriteAllBytes(full, new byte[71575]);
    Check("HasAudioContent: a file that is not there has none (and asking does not throw)", !AudioRecorder.HasAudioContent(missing));
    Check("HasAudioContent: a zero-byte placeholder has none", !AudioRecorder.HasAudioContent(empty));
    Check("HasAudioContent: ONE byte counts - there is no size threshold (a take is never deleted for being short)", AudioRecorder.HasAudioContent(one));
    Check("HasAudioContent: a 71,575-byte take has content", AudioRecorder.HasAudioContent(full));
    Check("HasAudioContent: a folder is not a recording", !AudioRecorder.HasAudioContent(data));

    // NextTakePath is its other consumer: a take with content is never written over, a placeholder is reused
    Guid id = Guid.NewGuid();
    string first = Path.Combine(data, $"{id}.m4a");
    Check("NextTakePath: a free name is used as is", AudioRecorder.NextTakePath(data, id) == first);
    File.WriteAllBytes(first, Array.Empty<byte>());
    Check("NextTakePath: a zero-byte placeholder is reused", AudioRecorder.NextTakePath(data, id) == first);
    File.WriteAllBytes(first, new byte[1]);
    Check("NextTakePath: a take with even one byte is never written over - the next take is numbered", AudioRecorder.NextTakePath(data, id) == Path.Combine(data, $"{id}-take2.m4a"));
    File.WriteAllBytes(Path.Combine(data, $"{id}-take2.m4a"), new byte[1]);
    Check("NextTakePath: ...and the next free number after that", AudioRecorder.NextTakePath(data, id) == Path.Combine(data, $"{id}-take3.m4a"));
});

Run("follow-up item 1 (fix round): TakeCommit points a page at a take that has audio, with its real start tick; nothing is deleted at a session end", () =>
{
    var (root, anchor, data) = Case("fu-takecommit");
    Directory.CreateDirectory(data);
    string full = Path.Combine(data, "full.m4a"), empty = Path.Combine(data, "empty.m4a"), old = Path.Combine(data, "old.m4a"), empty2 = Path.Combine(data, "empty2.m4a");
    File.WriteAllBytes(full, new byte[5000]); File.WriteAllBytes(empty, Array.Empty<byte>()); File.WriteAllBytes(empty2, Array.Empty<byte>()); File.WriteAllBytes(old, new byte[100]);
    Func<string, bool> HasC = AudioRecorder.HasAudioContent;     // the REAL predicate, not a lambda of the harness's own
    void Del(string p) { if (File.Exists(p)) File.Delete(p); }

    var fresh = new NotePage { Name = "fresh" };
    var r1 = TakeCommit.Apply(fresh, full, 639281198587426310, HasC, Del, atSessionEnd: false);
    Check("take commit: a take with audio on a page with no recording is committed with the tick it was recorded with",
          r1.Kind == TakeCommitKind.Committed && !r1.Continued && !r1.HadRecording && fresh.AudioFile == full && fresh.AudioStartTicks == 639281198587426310);

    var had = new NotePage { Name = "had", AudioFile = old, AudioStartTicks = 777 };
    var r2 = TakeCommit.Apply(had, full, 888, HasC, Del, atSessionEnd: false);
    Check("take commit: a second take CONTINUES the page's recording (OWNER RULING 2026-11-25, 77): it is added after the first, whose link and tick stay, and nothing is deleted",
          r2.Kind == TakeCommitKind.Committed && r2.Continued && r2.Previous == old && had.AudioFile == old && had.AudioStartTicks == 777 && LastPart(had) == (full, 888) && had.AudioParts!.Count == 2 && File.Exists(old) && File.Exists(full));

    var keeps = new NotePage { Name = "keeps", AudioFile = old, AudioStartTicks = 777 };
    var r3 = TakeCommit.Apply(keeps, empty, 999, HasC, Del, atSessionEnd: false);
    Check("take commit: at an ordinary Stop a take that captured nothing is discarded (only the empty placeholder is deleted) and the page keeps its recording and its tick",
          r3.Kind == TakeCommitKind.Discarded && r3.HadRecording && keeps.AudioFile == old && keeps.AudioStartTicks == 777 && !File.Exists(empty) && File.Exists(old));

    var keeps2 = new NotePage { Name = "keeps2", AudioFile = old, AudioStartTicks = 777 };
    var r3b = TakeCommit.Apply(keeps2, empty2, 999, HasC, Del, atSessionEnd: true);
    Check("take commit (fix round): AT A SESSION END the same empty take is not committed AND its placeholder is NOT deleted; the page is unchanged",
          r3b.Kind == TakeCommitKind.Discarded && keeps2.AudioFile == old && keeps2.AudioStartTicks == 777 && File.Exists(empty2) && new FileInfo(empty2).Length == 0);

    var nothing = TakeCommit.Apply(null, full, 1, HasC, Del, atSessionEnd: false);
    var nopath = TakeCommit.Apply(fresh, null, 1, HasC, Del, atSessionEnd: false);
    Check("take commit: no page or no path is no take, and nothing happens", nothing.Kind == TakeCommitKind.NoTake && nopath.Kind == TakeCommitKind.NoTake && File.Exists(full));
});

Run("follow-up item 1: SessionEnd.Finish runs the save and the flush whatever the recording step does", () =>
{
    var steps = new List<string>();
    SessionEnd.Finish(() => steps.Add("commit"), () => true, () => steps.Add("save"), () => steps.Add("flush"));
    Check("session end: commit, then save, then flush", string.Join(",", steps) == "commit,save,flush", string.Join(",", steps));

    steps.Clear();
    Exception? e1 = null;
    try { SessionEnd.Finish(() => { steps.Add("commit"); throw new InvalidOperationException("stop threw"); }, () => true, () => steps.Add("save"), () => steps.Add("flush")); }
    catch (Exception ex) { e1 = ex; }
    Check("session end: the recording step THROWS -> the save and the flush still run, and the exception is rethrown at the end for the caller to steps",
          string.Join(",", steps) == "commit,save,flush" && e1 is InvalidOperationException && e1.Message == "stop threw", string.Join(",", steps) + " " + e1?.Message);

    steps.Clear();
    Exception? e2 = null;
    try { SessionEnd.Finish(() => steps.Add("commit"), () => true, () => { steps.Add("save"); throw new IOException("save threw"); }, () => steps.Add("flush")); }
    catch (Exception ex) { e2 = ex; }
    Check("session end: the save throws -> the flush still runs", string.Join(",", steps) == "commit,save,flush" && e2 is IOException, string.Join(",", steps));

    steps.Clear();
    SessionEnd.Finish(() => steps.Add("commit"), () => false, () => steps.Add("save"), () => steps.Add("flush"));
    Check("session end: nothing unsaved -> no save, but still the flush (a write already in flight is waited for)", string.Join(",", steps) == "commit,flush", string.Join(",", steps));

    steps.Clear();
    Exception? e3 = null;
    try { SessionEnd.Finish(() => throw new InvalidOperationException("first"), () => throw new InvalidOperationException("second"), () => steps.Add("save"), () => throw new InvalidOperationException("third")); }
    catch (Exception ex) { e3 = ex; }
    Check("session end: every step failing still rethrows the FIRST failure", e3?.Message == "first", e3?.Message ?? "(none)");
});

Run("follow-up item 1 (fix round): WM_ENDSESSION / close during a recording - the chain MainWindow composes, driven through the REAL AudioRecorder stop and the real store", () =>
{
    // The chain below is MainWindow.CommitRecordingForShutdown + CommitRecordedTake + the session-end (SessionEnd.Finish) or
    // close (commit, save, flush) sequence, with the shipping RecordingShutdown, TakeCommit, SessionEnd, LibraryStore and
    // AudioRecorder (stop, TakeFinalised, LastStopProblem, IsRecording, HasAudioContent). Only the three platform calls of the
    // stop are faked (RecorderRig). The window's own wiring of it is pinned (whole-member pins) and gated by the screen run.
    (ShutdownTakeVerdict verdict, bool uiReset, Library disk, string take, RecorderRig rig, long ticks, List<string> notes, Exception? thrown, double ms, NotePage page,
     bool finalisedAtDecision, string? problemAtDecision, string? earlier,
     int stopsAfterFirst, int finishesAfterFirst, int notesAfterFirst, ShutdownTakeVerdict closeVerdict, double closeMs, bool closeUiReset, bool libUntouched,
     Library? relaunched, AudioTakeAdoption.Result? launch)
        Scenario(string name, Step stop, Step finish, Step release, int bytes, bool running = true, bool takePending = true, bool otherChange = true,
                 int timeoutMs = 2000, bool placeholder = true, int fileBytes = 0, bool prior = false, bool viaClose = false,
                 bool thenClose = false, bool relaunch = false, Func<Guid, string, string>? priorAt = null, Func<Guid, string, string>? takeAt = null)
    {
        var (root, anchor, data) = Case("fr-end-" + name);
        Directory.CreateDirectory(data); WriteSettings(anchor, data);
        string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio);
        var pg0 = new NotePage { Name = "Rec page" };
        // the names AudioRecorder.NextTakePath hands out, so that the next launch's adoption reads them as the page's takes
        string earlier = priorAt != null ? priorAt(pg0.Id, audio) : Path.Combine(audio, $"{pg0.Id}.m4a");
        if (prior) { Directory.CreateDirectory(Path.GetDirectoryName(earlier)!); File.WriteAllBytes(earlier, new byte[2222]); pg0.AudioFile = earlier; pg0.AudioStartTicks = 777; }
        WriteLib(Path.Combine(data, "library.json"), Lib("REC-" + name, pg0));
        ResetStore(anchor);
        var lib = LibraryStore.Load();
        LibraryStore.EnableSaving();
        var pg = lib.Notebooks[0].Sections[0].Pages[0];
        string take = takeAt != null ? takeAt(pg.Id, audio) : Path.Combine(audio, $"{pg.Id}-take2.m4a");
        if (placeholder) File.WriteAllBytes(take, new byte[fileBytes]);   // the placeholder a recording creates before the microphone opens
        var rig = new RecorderRig(take, stop, finish, release, bytes, running);
        var rec = rig.Recorder;
        long ticks = running ? rec.RecordingStartTicks : 639281198587426310L + name.Length;   // the window keeps the tick from the START
        var notes = new List<string>();
        bool unsaved = false, uiReset = false, finalisedAt = false;
        string? problemAt = null;
        if (otherChange) { pg.Name = "Edited in this session"; unsaved = true; }
        string libPath = Path.Combine(data, "library.json");
        byte[] libBefore = File.ReadAllBytes(libPath); DateTime libTimeBefore = File.GetLastWriteTimeUtc(libPath);
        ShutdownTakeVerdict verdict = default;
        // MainWindow: _recordingPage / _recordingPath are the pending take; a Leave forgets them, a Commit clears them
        bool pending = takePending;
        Action<int> commit = bound =>
        {
            verdict = RecordingShutdown.Run(rec.IsRecording, pending, Path.GetFileName(take), rec.ElapsedTime,
                () => Task.Run(() => rec.StopRecordingAsync()), () => rec.TakeFinalised,
                () => pending && AudioRecorder.HasAudioContent(take),          // MainWindow: _recordingPath != null && HasAudioContent(_recordingPath)
                () => rec.IsRecording, () => rec.LastStopProblem,
                () =>                                                           // MainWindow: the page's existing recording, when its file has audio
                {
                    var a = pending ? pg.AudioFile : null;
                    return !string.IsNullOrWhiteSpace(a) && a != take && AudioRecorder.HasAudioContent(a) ? Path.GetFileName(a) : null;
                },
                () => rec.MarkStoppedAtShutdown(), () => { pending = false; }, bound, notes.Add,
                () => { if (KeptOffNotice.Keep(lib, pg.Id, take)) unsaved = true; });      // MainWindow: keptOff: () => KeepTakeOffPage(_recordingPage, _recordingPath)
            finalisedAt = rec.TakeFinalised; problemAt = rec.LastStopProblem;   // what the stop had published when the decision was made
            if (verdict.Action == ShutdownTakeAction.Commit)
            {
                var done = TakeCommit.Apply(pg, take, ticks, AudioRecorder.HasAudioContent, p => { if (File.Exists(p)) File.Delete(p); }, atSessionEnd: true);
                pending = false;
                if (done.Kind == TakeCommitKind.Committed) unsaved = true;
            }
            if (verdict.ResetRecorderUi) uiReset = true;
        };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Exception? thrown = null;
        try
        {
            if (viaClose)   // the Closed handler: commit (bounded 4 s), then save, then flush
            {
                commit(timeoutMs);
                LibraryStore.Save(lib);
                LibraryStore.Flush();
            }
            else SessionEnd.Finish(() => commit(timeoutMs), () => unsaved, () => LibraryStore.Save(lib), () => LibraryStore.Flush());
        }
        catch (Exception ex) { thrown = ex; }
        sw.Stop();
        int stopsAfterFirst = rig.StopCalls, finishesAfterFirst = rig.FinishCalls, notesAfterFirst = notes.Count;
        var firstVerdict = verdict; bool firstUi = uiReset;
        ShutdownTakeVerdict closeVerdict = default; double closeMs = 0; bool closeUi = false;
        if (thenClose)   // the polite close that follows the session end (screen step 9 (a) then (b)): the Closed handler, 4 s bound
        {
            uiReset = false; verdict = default;
            var sw2 = System.Diagnostics.Stopwatch.StartNew();
            try { commit(4000); }                                   // what is timed is the decision and the stop: a save or flush is not (an outside hold on library.json can slow those)
            catch (Exception ex) { thrown ??= ex; }
            sw2.Stop();
            try { LibraryStore.Save(lib); LibraryStore.Flush(); }
            catch (Exception ex) { thrown ??= ex; }
            closeVerdict = verdict; closeMs = sw2.Elapsed.TotalMilliseconds; closeUi = uiReset;
            verdict = firstVerdict; uiReset = firstUi;
        }
        // reading the saved file back retries a moment: another process (a scanner) may briefly hold a file this harness has just written
        byte[] libNow = Array.Empty<byte>();
        for (int tries = 0; ; tries++)
        {
            try { libNow = File.ReadAllBytes(libPath); break; }
            catch (IOException) when (tries < 50) { Thread.Sleep(100); }
        }
        var diskLib = JsonSerializer.Deserialize<Library>(libNow)!;
        bool untouched = libNow.SequenceEqual(libBefore) && File.GetLastWriteTimeUtc(libPath) == libTimeBefore;
        rig.Free();    // a hung step must not outlive its scenario
        Library? relaunched = null; AudioTakeAdoption.Result? launch = null;
        if (relaunch)  // the NEXT LAUNCH: the real Load, which runs the real adoption scan
        {
            ResetStore(anchor);
            relaunched = LibraryStore.Load();
            launch = LibraryStore.RecoveredTakes;
        }
        return (verdict, uiReset, diskLib, take, rig, ticks, notes, thrown, sw.Elapsed.TotalMilliseconds, pg, finalisedAt, problemAt, prior ? earlier : null,
                stopsAfterFirst, finishesAfterFirst, notesAfterFirst, closeVerdict, closeMs, closeUi, untouched, relaunched, launch);
    }
    string Cut(Exception? ex) => ex?.Message ?? "";
    string Said(List<string> notes) => string.Join(" | ", notes);
    string Dead = RecorderRig.DeadCapture;

    // 1. an ordinary stop at the session end
    var d = Scenario("ok", Step.Ok, Step.Ok, Step.Ok, 71575);
    var dp = d.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end ok: committed with the tick it was recorded with, saved, the UI reset, and a clean stop has nothing to log",
          d.thrown == null && d.verdict.Action == ShutdownTakeAction.Commit && dp.AudioFile == d.take && dp.AudioStartTicks == d.ticks && d.ticks != 0 && d.uiReset && d.notes.Count == 0
          && Math.Abs(d.verdict.Duration.TotalSeconds - 4.2) < 1.0 && dp.Name == "Edited in this session", Said(d.notes));

    // 2. the screen run's failure: the file is finished, then the RELEASE throws (the exact crash.log line is pinned here)
    var a = Scenario("release-throws", Step.Ok, Step.Ok, Step.Throw, 71575);
    var ap = a.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end release-throws: nothing escapes the shutdown path", a.thrown == null, Cut(a.thrown));
    Check("end release-throws: ...the take is COMMITTED to its page with the AudioStartTicks it was recorded with, in the library that was saved",
          a.verdict.Action == ShutdownTakeAction.Commit && ap.AudioFile == a.take && ap.AudioStartTicks == a.ticks && a.ticks != 0, $"{a.verdict.Action} file={ap.AudioFile} ticks={ap.AudioStartTicks} want {a.ticks}");
    Check("end release-throws: ...the session-end save ran (the other edit is on disk), the recorder UI is reset, and the file is kept whole",
          ap.Name == "Edited in this session" && a.uiReset && File.Exists(a.take) && new FileInfo(a.take).Length == 71575);
    Check("end release-throws: ...TakeFinalised is true, and the final problem names the release",
          a.finalisedAtDecision && a.rig.Recorder.TakeFinalised && (a.rig.Recorder.LastStopProblem ?? "") == "releasing the capture: InvalidOperationException: " + Dead);
    Check("end release-throws: ...crash.log gets exactly this one line",
          a.notes.Count == 1 && a.notes[0] == $"audio: the recording stopped at shutdown, but releasing the capture: InvalidOperationException: {Dead}; {Path.GetFileName(a.take)} holds audio, so the take is committed to its page", Said(a.notes));

    // 3. the release HANGS after the file was finished (fix round item 2): bounded, committed with its tick, nothing lost to the next launch
    var h = Scenario("release-hangs", Step.Ok, Step.Ok, Step.Hang, 71575, timeoutMs: 300);
    var hp = h.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end release-hangs: the stop is given up on after the bound (it does not wait for ever)", h.thrown == null && h.ms < 5000, $"{h.ms:F0} ms");
    Check("end release-hangs: ...the take is COMMITTED with its real tick and the page on disk names it (the next launch has nothing to adopt, so no tick is lost)",
          h.verdict.Action == ShutdownTakeAction.Commit && hp.AudioFile == h.take && hp.AudioStartTicks == h.ticks && h.ticks != 0, $"{h.verdict.Action} file={hp.AudioFile} ticks={hp.AudioStartTicks}");
    Check("end release-hangs: ...the stop had already published that the file was finished when the decision was made, the save ran, the UI is reset, the file is whole",
          h.finalisedAtDecision && hp.Name == "Edited in this session" && h.uiReset && new FileInfo(h.take).Length == 71575);
    Check("end release-hangs: ...crash.log gets exactly this one line",
          h.notes.Count == 1 && h.notes[0] == $"audio: the recording did not stop within 300 ms at shutdown (finishing the file was done, but releasing the capture did not return); {Path.GetFileName(h.take)} holds audio, so the take is committed to its page", Said(h.notes));

    // 4. finishing the file fails after some bytes were written: the rule commits it (it has audio)
    var f1 = Scenario("finish-throws-bytes", Step.Ok, Step.Throw, Step.Ok, 10);
    var f1p = f1.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end finish-throws (bytes on disk): the take is COMMITTED with its real tick (the recorder's stop did not throw, and the file holds audio)",
          f1.thrown == null && f1.verdict.Action == ShutdownTakeAction.Commit && f1p.AudioFile == f1.take && f1p.AudioStartTicks == f1.ticks && f1.uiReset && File.Exists(f1.take), $"{f1.verdict.Action} file={f1p.AudioFile}");
    Check("end finish-throws (bytes on disk): ...TakeFinalised is false, and crash.log gets exactly this one line",
          !f1.rig.Recorder.TakeFinalised && f1.notes.Count == 1 &&
          f1.notes[0] == $"audio: the recording stopped at shutdown, but finishing the file: InvalidOperationException: {Dead}; {Path.GetFileName(f1.take)} holds audio, so the take is committed to its page", Said(f1.notes));
    // (the page that already has a good recording is item 1 of round 3 - the OWNER RULING 2026-10-25 - and is group 12 below)

    // 5. finishing the file fails and NOTHING was written: no content, never committed, never deleted
    var f0 = Scenario("finish-throws-empty", Step.Ok, Step.Throw, Step.Ok, 0, prior: true);
    var f0p = f0.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end finish-throws (no audio): NOT committed - the saved page keeps its earlier recording and its tick",
          f0.thrown == null && f0.verdict.Action == ShutdownTakeAction.Leave && f0p.AudioFile == f0.earlier && f0p.AudioStartTicks == 777, $"{f0.verdict.Action} file={f0p.AudioFile}");
    Check("end finish-throws (no audio): ...the empty file is NOT deleted (nothing is deleted at a session end), the save still ran and the UI is reset",
          File.Exists(f0.take) && new FileInfo(f0.take).Length == 0 && f0p.Name == "Edited in this session" && f0.uiReset);
    Check("end finish-throws (no audio): ...crash.log gets exactly this one line",
          f0.notes.Count == 1 && f0.notes[0] == $"audio: the recording stopped at shutdown, but finishing the file: InvalidOperationException: {Dead}; {Path.GetFileName(f0.take)} holds no audio, so nothing is committed and the file is kept", Said(f0.notes));

    // 6. StopAsync fails: same family
    var s0 = Scenario("stop-throws", Step.Throw, Step.Ok, Step.Ok, 0);
    var s0p = s0.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end stop-throws: nothing to commit (no audio), the file is kept, FinishAsync was not attempted, the line says finishing the file",
          s0.thrown == null && s0.verdict.Action == ShutdownTakeAction.Leave && s0p.AudioFile == null && File.Exists(s0.take) && s0.rig.FinishCalls == 0 && s0.notes.Count == 1
          && s0.notes[0] == $"audio: the recording stopped at shutdown, but finishing the file: InvalidOperationException: {Dead}; {Path.GetFileName(s0.take)} holds no audio, so nothing is committed and the file is kept", Said(s0.notes));

    // 7. both fail, with audio on disk
    var b2 = Scenario("both-throw", Step.Ok, Step.Throw, Step.Throw, 3000);
    var b2p = b2.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end both-throw: committed (audio on disk), and the ONE line carries both problems in order",
          b2.verdict.Action == ShutdownTakeAction.Commit && b2p.AudioFile == b2.take && b2.notes.Count == 1 &&
          b2.notes[0] == $"audio: the recording stopped at shutdown, but finishing the file: InvalidOperationException: {Dead}; releasing the capture: InvalidOperationException: {Dead}; {Path.GetFileName(b2.take)} holds audio, so the take is committed to its page", Said(b2.notes));

    // 8. FinishAsync never returns
    var fh0 = Scenario("finish-hangs-empty", Step.Ok, Step.Hang, Step.Ok, 0, timeoutMs: 300);
    var fh0p = fh0.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end finish-hangs (no audio): given up on after the bound, nothing committed, the empty file is NOT deleted, the save ran",
          fh0.thrown == null && fh0.verdict.Action == ShutdownTakeAction.Leave && fh0p.AudioFile == null && File.Exists(fh0.take) && fh0.ms < 5000 && fh0p.Name == "Edited in this session", $"{fh0.verdict.Action} {fh0.ms:F0} ms");
    Check("end finish-hangs (no audio): ...the recorder COUNTS AS STOPPED after the attempt (round 3, item 2), so the UI IS reset; the line says finishing was not done",
          fh0.uiReset && !fh0.rig.Recorder.IsRecording && fh0.notes.Count == 1 &&
          fh0.notes[0] == $"audio: the recording did not stop within 300 ms at shutdown (finishing the file was not done); {Path.GetFileName(fh0.take)} holds no audio, so nothing is committed and the file is kept", Said(fh0.notes));
    var fh1 = Scenario("finish-hangs-bytes", Step.Ok, Step.Hang, Step.Ok, 5000, timeoutMs: 300);
    var fh1p = fh1.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end finish-hangs (bytes on disk): committed with its real tick (the file has audio; leaving it would lose the tick), and the line says finishing was not done",
          fh1.verdict.Action == ShutdownTakeAction.Commit && fh1p.AudioFile == fh1.take && fh1p.AudioStartTicks == fh1.ticks && fh1.notes.Count == 1 &&
          fh1.notes[0] == $"audio: the recording did not stop within 300 ms at shutdown (finishing the file was not done); {Path.GetFileName(fh1.take)} holds audio, so the take is committed to its page", Said(fh1.notes));

    // 9. a recorder that has already stopped but whose take is still pending (an earlier stop)
    var e = Scenario("already-stopped", Step.Ok, Step.Ok, Step.Ok, 0, running: false, fileBytes: 300);
    var ep = e.disk.Notebooks[0].Sections[0].Pages[0];
    Check("end already-stopped (audio on disk): the recorder is not asked to stop again, and the take is committed with its tick, with no crash.log line",
          e.rig.StopCalls == 0 && e.verdict.Action == ShutdownTakeAction.Commit && ep.AudioFile == e.take && ep.AudioStartTicks == e.ticks && e.notes.Count == 0, e.rig.StopCalls + " " + Said(e.notes));
    var f = Scenario("already-stopped-empty", Step.Ok, Step.Ok, Step.Ok, 0, running: false, fileBytes: 0);
    Check("end already-stopped (zero-byte placeholder): not committed and NOT deleted (the file is kept)",
          f.verdict.Action == ShutdownTakeAction.Leave && f.disk.Notebooks[0].Sections[0].Pages[0].AudioFile == null && File.Exists(f.take));
    var f2 = Scenario("already-stopped-gone", Step.Ok, Step.Ok, Step.Ok, 0, running: false, placeholder: false);
    Check("end already-stopped (no file at all): nothing is committed, nothing is invented", f2.verdict.Action == ShutdownTakeAction.Leave && f2.disk.Notebooks[0].Sections[0].Pages[0].AudioFile == null && !File.Exists(f2.take));

    // 10. nothing was recording
    var g = Scenario("idle", Step.Ok, Step.Ok, Step.Ok, 0, running: false, takePending: false, otherChange: false, placeholder: false);
    Check("end idle: nothing recording and nothing pending -> no action, no UI change, no note, no stop, and no save of an unchanged library",
          g.verdict.Action == ShutdownTakeAction.None && !g.uiReset && g.notes.Count == 0 && g.rig.StopCalls == 0 && g.disk.Notebooks[0].Sections[0].Pages[0].Name == "Rec page");

    // 11. the polite close takes the same path with the 4 s bound
    var c1 = Scenario("close-release-throws", Step.Ok, Step.Ok, Step.Throw, 71575, timeoutMs: 4000, viaClose: true);
    var c1p = c1.disk.Notebooks[0].Sections[0].Pages[0];
    Check("close release-throws: the same: committed with its tick, saved, UI reset, one line",
          c1.thrown == null && c1.verdict.Action == ShutdownTakeAction.Commit && c1p.AudioFile == c1.take && c1p.AudioStartTicks == c1.ticks && c1.uiReset && c1.notes.Count == 1 && c1.notes[0].Contains("releasing the capture"));
    var c2 = Scenario("close-finish-throws-empty", Step.Ok, Step.Throw, Step.Ok, 0, timeoutMs: 4000, viaClose: true);
    Check("close finish-throws (no audio): not committed, and the empty file is NOT deleted at a close either",
          c2.verdict.Action == ShutdownTakeAction.Leave && c2.disk.Notebooks[0].Sections[0].Pages[0].AudioFile == null && File.Exists(c2.take));

    // 12. OWNER RULING 2026-10-25 (round 3, item 1; it replaces the orchestrator default for this case): when the page ALREADY
    //     links a recording whose file has audio and the new take's FINISH failed or timed out, the page KEEPS its old link.
    //     The new take stays on disk, unlinked, never deleted; the NEXT LAUNCH says it is there. A page with no recording still
    //     gets the take, with its real tick; a take whose finish SUCCEEDED still replaces the old link.
    string KeepLine(string cause, string takeFile, string keptFile) =>
        $"audio: {cause}; {takeFile} holds audio, but the page already has a recording ({keptFile}), so the page keeps that recording and {takeFile} stays on disk, unlinked (the next launch says it is there, once)";

    // K36b2: a page with a good 2222-byte recording; take2's finish throws after 10 bytes were written
    var kb = Scenario("keep-finish-throws", Step.Ok, Step.Throw, Step.Ok, 10, prior: true, relaunch: true);
    var kbp = kb.disk.Notebooks[0].Sections[0].Pages[0];
    string kbTake = Path.GetFileName(kb.take), kbEarlier = Path.GetFileName(kb.earlier!);
    Check("K36b2 (owner ruling): the page KEEPS its good recording - the saved file names the old take and the old tick, whole (2222 bytes)",
          kb.thrown == null && kb.verdict.Action == ShutdownTakeAction.Leave && kbp.AudioFile == kb.earlier && kbp.AudioStartTicks == 777 && new FileInfo(kb.earlier!).Length == 2222,
          $"{kb.verdict.Action} file={kbp.AudioFile} ticks={kbp.AudioStartTicks}");
    Check("K36b2: ...the failed take stays on disk, unlinked, with its bytes (never deleted), the session-end save still ran with the other edit, and the UI is reset",
          File.Exists(kb.take) && new FileInfo(kb.take).Length == 10 && kbp.Name == "Edited in this session" && kb.uiReset);
    Check("K36b2: ...crash.log gets exactly this one line, which says the page keeps its recording and the take is on disk, unlinked",
          kb.notes.Count == 1 && kb.notes[0] == KeepLine($"the recording stopped at shutdown, but finishing the file: InvalidOperationException: {Dead}", kbTake, kbEarlier), Said(kb.notes));
    // the next launch
    Check("K36b2 (next launch): the real Load reports the failed take as a newer take beside the page's recording, on the right page, and attaches nothing",
          kb.launch != null && kb.launch.Unattached.Count == 1 && kb.launch.Unattached[0].FilePath == kb.take && kb.launch.Unattached[0].PageName == "Edited in this session"
          && kb.launch.Adopted.Count == 0 && kb.relaunched != null && kb.relaunched.Notebooks[0].Sections[0].Pages[0].AudioFile == kb.earlier
          && kb.relaunched.Notebooks[0].Sections[0].Pages[0].AudioStartTicks == 777, kb.launch == null ? "(no result)" : kb.launch.Unattached.Count + " reported");
    var shownLaunch = new List<string>(); int changedLaunch = 0;
    string kbAudio = Path.GetDirectoryName(kb.take)!;
    var kbRecord = kb.disk.KeptOffTakes;
    Check("K36b2 (round 4): the library SAVED at the session end carries the durable record of the kept-off take - the right page, the take's file, not yet announced",
          kbRecord != null && kbRecord.Count == 1 && kbRecord[0].PageId == kbp.Id && kbRecord[0].File == kb.take && !kbRecord[0].Announced, kbRecord == null ? "(none)" : kbRecord.Count + " entries");
    bool saidLaunch = KeptOffNotice.AnnounceAsync(kb.relaunched, kbAudio, t => { shownLaunch.Add(t); return Task.FromResult(true); }, () => changedLaunch++).GetAwaiter().GetResult();
    Check("K36b2 (next launch): the notice is SHOWN, once: it names the page, says the newer recording may be unfinished, that the page keeps the recording it already had and that it is said only once; the library is told it changed",
          saidLaunch && shownLaunch.Count == 1 && changedLaunch == 1 && shownLaunch[0].Contains("\"Edited in this session\"") && shownLaunch[0].Contains("newer recording") && shownLaunch[0].Contains("unfinished")
          && shownLaunch[0].Contains("keeps the recording it already had") && shownLaunch[0].Contains("only once") && !shownLaunch[0].Contains("Recovered") && !shownLaunch[0].Contains("Re-linked"), string.Join(" | ", shownLaunch));
    Check("K36b2 (next launch): ...and both files are exactly as they were (the scan deletes and moves nothing)",
          File.Exists(kb.take) && new FileInfo(kb.take).Length == 10 && File.Exists(kb.earlier!) && new FileInfo(kb.earlier!).Length == 2222);

    // StopAsync fails (FinishAsync is not attempted) with bytes already in the file: same family
    var ks = Scenario("keep-stop-throws", Step.Throw, Step.Ok, Step.Ok, 0, prior: true, fileBytes: 300);
    var ksp = ks.disk.Notebooks[0].Sections[0].Pages[0];
    Check("keep: a StopAsync that throws (bytes already in the take) does not replace a good recording either; the take is kept on disk; one line",
          ks.verdict.Action == ShutdownTakeAction.Leave && ksp.AudioFile == ks.earlier && ksp.AudioStartTicks == 777 && File.Exists(ks.take) && new FileInfo(ks.take).Length == 300 && ks.rig.FinishCalls == 0
          && ks.notes.Count == 1 && ks.notes[0] == KeepLine($"the recording stopped at shutdown, but finishing the file: InvalidOperationException: {Dead}", Path.GetFileName(ks.take), Path.GetFileName(ks.earlier!)), Said(ks.notes));

    // the finish TIMES OUT
    var kt = Scenario("keep-finish-hangs", Step.Ok, Step.Hang, Step.Ok, 5000, timeoutMs: 300, prior: true);
    var ktp = kt.disk.Notebooks[0].Sections[0].Pages[0];
    Check("keep: a FinishAsync that never returns (bytes on disk) does not replace a good recording; the bound holds; the take is kept; the UI is reset; one line",
          kt.thrown == null && kt.verdict.Action == ShutdownTakeAction.Leave && ktp.AudioFile == kt.earlier && ktp.AudioStartTicks == 777 && kt.ms < 5000
          && File.Exists(kt.take) && new FileInfo(kt.take).Length == 5000 && kt.uiReset && ktp.Name == "Edited in this session"
          && kt.notes.Count == 1 && kt.notes[0] == KeepLine("the recording did not stop within 300 ms at shutdown (finishing the file was not done)", Path.GetFileName(kt.take), Path.GetFileName(kt.earlier!)), $"{kt.ms:F0} ms " + Said(kt.notes));

    // K36g: the finish throws, THEN the release hangs - the reachable outcome the step-9 table lacked
    var kg = Scenario("finish-throws-release-hangs", Step.Ok, Step.Throw, Step.Hang, 10, timeoutMs: 300);
    var kgp = kg.disk.Notebooks[0].Sections[0].Pages[0];
    string kgCause = $"the recording did not stop within 300 ms at shutdown (finishing the file was not done; finishing the file: InvalidOperationException: {Dead})";
    Check("K36g: the finish throws, then the release hangs, on a page with NO recording: committed with its real tick, and the line carries the finishing problem inside the parentheses",
          kg.thrown == null && kg.verdict.Action == ShutdownTakeAction.Commit && kgp.AudioFile == kg.take && kgp.AudioStartTicks == kg.ticks && kg.ticks != 0 && kg.uiReset && kg.ms < 5000
          && kg.notes.Count == 1 && kg.notes[0] == $"audio: {kgCause}; {Path.GetFileName(kg.take)} holds audio, so the take is committed to its page", $"{kg.ms:F0} ms " + Said(kg.notes));
    var kg2 = Scenario("finish-throws-release-hangs-prior", Step.Ok, Step.Throw, Step.Hang, 10, timeoutMs: 300, prior: true);
    var kg2p = kg2.disk.Notebooks[0].Sections[0].Pages[0];
    Check("K36g (page with a good recording): the same outcome keeps the old link, with the keep line",
          kg2.verdict.Action == ShutdownTakeAction.Leave && kg2p.AudioFile == kg2.earlier && kg2p.AudioStartTicks == 777 && File.Exists(kg2.take)
          && kg2.notes.Count == 1 && kg2.notes[0] == KeepLine(kgCause, Path.GetFileName(kg2.take), Path.GetFileName(kg2.earlier!)), Said(kg2.notes));

    // a take whose finish SUCCEEDED is added to the recording (77; it used to replace the old link), whatever the release did
    var kr1 = Scenario("replace-clean", Step.Ok, Step.Ok, Step.Ok, 71575, prior: true);
    var kr1p = kr1.disk.Notebooks[0].Sections[0].Pages[0];
    Check("finish-ok-continues: a clean stop on a page with a recording adds the new take with its tick after it; the old file stays whole on disk; no line",
          kr1.verdict.Action == ShutdownTakeAction.Commit && kr1p.AudioFile == kr1.earlier && LastPart(kr1p) == (kr1.take, kr1.ticks) && kr1.ticks != 0 && new FileInfo(kr1.earlier!).Length == 2222 && kr1.notes.Count == 0, Said(kr1.notes));
    var kr2 = Scenario("replace-release-throws", Step.Ok, Step.Ok, Step.Throw, 71575, prior: true);
    var kr2p = kr2.disk.Notebooks[0].Sections[0].Pages[0];
    Check("finish-ok-continues: a RELEASE that throws after a finished file still adds the take (the finish succeeded), with its tick, and the old file is kept",
          kr2.verdict.Action == ShutdownTakeAction.Commit && kr2p.AudioFile == kr2.earlier && LastPart(kr2p) == (kr2.take, kr2.ticks) && File.Exists(kr2.earlier!)
          && kr2.notes.Count == 1 && kr2.notes[0] == $"audio: the recording stopped at shutdown, but releasing the capture: InvalidOperationException: {Dead}; {Path.GetFileName(kr2.take)} holds audio, so the take is committed to its page", Said(kr2.notes));
    var kr3 = Scenario("replace-release-hangs", Step.Ok, Step.Ok, Step.Hang, 71575, timeoutMs: 300, prior: true);
    var kr3p = kr3.disk.Notebooks[0].Sections[0].Pages[0];
    Check("finish-ok-continues: a RELEASE that never returns after a finished file still adds the take, with its tick, within the bound",
          kr3.verdict.Action == ShutdownTakeAction.Commit && kr3p.AudioFile == kr3.earlier && LastPart(kr3p) == (kr3.take, kr3.ticks) && kr3.ms < 5000
          && kr3.notes.Count == 1 && kr3.notes[0] == $"audio: the recording did not stop within 300 ms at shutdown (finishing the file was done, but releasing the capture did not return); {Path.GetFileName(kr3.take)} holds audio, so the take is committed to its page", Said(kr3.notes));

    // a page with NO recording still gets the take (these two are the unchanged rule, restated against the narrowed one)
    Check("no-recording-commits: a failed finish (bytes on disk) or a finish that times out on a page with NO recording still commits the take with its real tick",
          f1.verdict.Action == ShutdownTakeAction.Commit && f1p.AudioFile == f1.take && f1p.AudioStartTicks == f1.ticks &&
          fh1.verdict.Action == ShutdownTakeAction.Commit && fh1p.AudioFile == fh1.take && fh1p.AudioStartTicks == fh1.ticks);

    // a recorder that already stopped, whose finish is unknown, is treated as a failed finish: the old link is kept
    var ka = Scenario("already-stopped-prior", Step.Ok, Step.Ok, Step.Ok, 0, running: false, fileBytes: 300, prior: true);
    var kap = ka.disk.Notebooks[0].Sections[0].Pages[0];
    Check("keep: a take whose recorder had already stopped without saying it finished does not replace a good recording (it is kept on disk)",
          ka.rig.StopCalls == 0 && ka.verdict.Action == ShutdownTakeAction.Leave && kap.AudioFile == ka.earlier && kap.AudioStartTicks == 777 && File.Exists(ka.take), ka.verdict.Action.ToString());

    // K47: nothing is committed and nothing else is pending -> nothing is saved, so the library file is not rewritten
    var kn = Scenario("noaudio-noedit", Step.Ok, Step.Throw, Step.Ok, 0, otherChange: false);
    Check("K47: a take with no audio, with no other unsaved edit: nothing is committed and library.json is NOT rewritten (same bytes, same write time); the empty file is kept; one line",
          kn.thrown == null && kn.verdict.Action == ShutdownTakeAction.Leave && kn.libUntouched && File.Exists(kn.take) && new FileInfo(kn.take).Length == 0 && kn.uiReset && kn.notes.Count == 1
          && kn.notes[0] == $"audio: the recording stopped at shutdown, but finishing the file: InvalidOperationException: {Dead}; {Path.GetFileName(kn.take)} holds no audio, so nothing is committed and the file is kept", Said(kn.notes));
    var kn2 = Scenario("noaudio-noedit-hang", Step.Ok, Step.Hang, Step.Ok, 0, otherChange: false, timeoutMs: 300);
    Check("K47: ...the same when finishing hangs (given up on at the bound): library.json untouched, UI reset",
          kn2.thrown == null && kn2.verdict.Action == ShutdownTakeAction.Leave && kn2.libUntouched && File.Exists(kn2.take) && kn2.uiReset && kn2.ms < 5000);
    Check("K47 (control for the check itself): a committed take DOES rewrite library.json",
          !Scenario("commit-noedit", Step.Ok, Step.Ok, Step.Ok, 5000, otherChange: false).libUntouched);

    // 13. round 3, item 2 (K38): after a session-end stop, whatever its outcome, the recorder counts as stopped - a later close does no second stop
    //     and writes nothing that contradicts the first line.
    var q1 = Scenario("f2-then-close", Step.Ok, Step.Hang, Step.Ok, 5000, timeoutMs: 300, thenClose: true);
    var q1p = q1.disk.Notebooks[0].Sections[0].Pages[0];
    Check("K38: FinishAsync hangs with audio on disk (F2): the session end commits at the bound and the recorder now COUNTS AS STOPPED (UI reset, not recording)",
          q1.verdict.Action == ShutdownTakeAction.Commit && q1p.AudioFile == q1.take && q1p.AudioStartTicks == q1.ticks && q1.uiReset && !q1.rig.Recorder.IsRecording && q1.stopsAfterFirst == 1 && q1.finishesAfterFirst == 1);
    Check("K38: ...the LATER CLOSE does no second stop (stop and finish ran once), does not wait out its 4 s bound, decides nothing, and writes nothing",
          q1.closeVerdict.Action == ShutdownTakeAction.None && q1.rig.StopCalls == 1 && q1.rig.FinishCalls == 1 && q1.closeMs < 1500 && q1.notes.Count == 1 && q1.notes.Count == q1.notesAfterFirst
          && q1.notes[0] == $"audio: the recording did not stop within 300 ms at shutdown (finishing the file was not done); {Path.GetFileName(q1.take)} holds audio, so the take is committed to its page", $"{q1.closeMs:F0} ms stops={q1.rig.StopCalls} " + Said(q1.notes));
    Check("K38: ...and the saved page still names the take with its real tick (no tick is lost, the first line is the only line)",
          q1.thrown == null && q1p.AudioFile == q1.take && q1p.AudioStartTicks == q1.ticks && q1.ticks != 0);

    var q2 = Scenario("f2-empty-then-close", Step.Ok, Step.Hang, Step.Ok, 0, timeoutMs: 300, thenClose: true);
    Check("K38: FinishAsync hangs and the file is EMPTY: left (nothing committed); a later close is silent and starts no second stop; the empty file is still there",
          q2.verdict.Action == ShutdownTakeAction.Leave && q2.uiReset && q2.closeVerdict.Action == ShutdownTakeAction.None && q2.rig.StopCalls == 1 && q2.rig.FinishCalls == 1 && q2.closeMs < 1500
          && q2.notes.Count == 1 && q2.notes[0].EndsWith("holds no audio, so nothing is committed and the file is kept") && File.Exists(q2.take), $"{q2.closeMs:F0} ms stops={q2.rig.StopCalls} " + Said(q2.notes));

    var q3 = Scenario("f2-keep-then-close", Step.Ok, Step.Hang, Step.Ok, 5000, timeoutMs: 300, prior: true, thenClose: true);
    var q3p = q3.disk.Notebooks[0].Sections[0].Pages[0];
    Check("K38: FinishAsync hangs on a page with a good recording: the old link is kept; a later close is silent, starts no second stop, and the page still names the old recording",
          q3.verdict.Action == ShutdownTakeAction.Leave && q3.closeVerdict.Action == ShutdownTakeAction.None && q3.rig.StopCalls == 1 && q3.closeMs < 1500 && q3.notes.Count == 1
          && q3p.AudioFile == q3.earlier && q3p.AudioStartTicks == 777 && File.Exists(q3.take), $"{q3.closeMs:F0} ms " + Said(q3.notes));

    var q4 = Scenario("release-throws-then-close", Step.Ok, Step.Ok, Step.Throw, 71575, thenClose: true);
    Check("K38: a release that threw (the committed outcome) then a close: nothing more is decided or written",
          q4.verdict.Action == ShutdownTakeAction.Commit && q4.closeVerdict.Action == ShutdownTakeAction.None && q4.rig.StopCalls == 1 && q4.notes.Count == 1);
    var q5 = Scenario("clean-then-close", Step.Ok, Step.Ok, Step.Ok, 71575, thenClose: true);
    Check("K38: a clean stop then a close: no line at all, one stop",
          q5.verdict.Action == ShutdownTakeAction.Commit && q5.closeVerdict.Action == ShutdownTakeAction.None && q5.rig.StopCalls == 1 && q5.notes.Count == 0);

    // 14. ROUND 4 (OWNER RULING 2026-10-29, review major 1: K48, K48b, K49, K60). A take kept off a page is announced at the next
    //     launch EVERY time it happens, because the announcement rests on the record written WHEN the take was kept off, not on file-name
    //     order. Each case below is one the round-3 rule (a take whose name sorts after the linked recording's, same page id) was blind to.
    string OldDir(string audio) => Path.Combine(Path.GetDirectoryName(audio)!, "old-audio");
    List<string> NextLaunch(Library? relaunched, string audioDir, out int changedCalls)
    {
        var shown = new List<string>(); int ch = 0;
        KeptOffNotice.AnnounceAsync(relaunched, audioDir, t => { shown.Add(t); return Task.FromResult(true); }, () => ch++).GetAwaiter().GetResult();
        changedCalls = ch;
        return shown;
    }
    void NamedAndKept(string tag, ShutdownTakeVerdict verdictK, Library diskK, string take, string? earlier, AudioTakeAdoption.Result? launch, List<string> said, int changed, bool oldRuleBlind)
    {
        var page = diskK.Notebooks[0].Sections[0].Pages[0];
        var rec = diskK.KeptOffTakes;
        Check($"{tag}: the page keeps its good recording and its tick (777), and the take is on disk with its 10 bytes, unlinked and not deleted",
              verdictK.Action == ShutdownTakeAction.Leave && page.AudioFile == earlier && page.AudioStartTicks == 777 && File.Exists(take) && new FileInfo(take).Length == 10 && File.Exists(earlier!) && new FileInfo(earlier!).Length == 2222);
        Check($"{tag}: ...the saved library carries the durable record (right page, the take's file, not announced yet)",
              rec != null && rec.Count == 1 && rec[0].PageId == page.Id && rec[0].File == take && !rec[0].Announced, rec == null ? "(none)" : rec.Count + " entries");
        Check($"{tag}: ...and the round-3 scan by file name finds NOTHING here (this is the case it was blind to)", !oldRuleBlind || (launch != null && launch.Unattached.Count == 0), launch == null ? "(no result)" : launch.Unattached.Count + " reported");
        Check($"{tag}: ...yet the next launch ANNOUNCES it, once, naming the page; the library is told it changed",
              said.Count == 1 && changed == 1 && said[0].Contains("\"Edited in this session\"") && said[0].Contains("only once"), string.Join(" | ", said));
    }

    // K48: the page's good recording is {id}.m4a in ANOTHER folder (Settings > storage folder copies no audio; the LectureInk merge keeps the old paths);
    //      the new take is {id}.m4a in this library's audio folder - the same take order
    var k48 = Scenario("k48-other-folder", Step.Ok, Step.Throw, Step.Ok, 10, prior: true, relaunch: true,
                       priorAt: (id, audio) => Path.Combine(OldDir(audio), $"{id}.m4a"), takeAt: (id, audio) => Path.Combine(audio, $"{id}.m4a"));
    var k48said = NextLaunch(k48.relaunched, Path.GetDirectoryName(k48.take)!, out int k48ch);
    NamedAndKept("K48 (other folder, same take order)", k48.verdict, k48.disk, k48.take, k48.earlier, k48.launch, k48said, k48ch, oldRuleBlind: true);

    // K48b: the old link is take3 in another folder; the new take is take2 / the plain name (a LOWER order)
    var k48b = Scenario("k48b-lower-order", Step.Ok, Step.Throw, Step.Ok, 10, prior: true, relaunch: true, viaClose: true, timeoutMs: 4000,
                        priorAt: (id, audio) => Path.Combine(OldDir(audio), $"{id}-take3.m4a"));
    var k48bsaid = NextLaunch(k48b.relaunched, Path.GetDirectoryName(k48b.take)!, out int k48bch);
    NamedAndKept("K48b (other folder, a lower take order, ended by a close)", k48b.verdict, k48b.disk, k48b.take, k48b.earlier, k48b.launch, k48bsaid, k48bch, oldRuleBlind: true);

    // K49: the page's recording is not a take name at all
    var k49 = Scenario("k49-not-a-take-name", Step.Ok, Step.Throw, Step.Ok, 10, prior: true, relaunch: true,
                       priorAt: (id, audio) => Path.Combine(audio, $"{id}.mp3"));
    var k49said = NextLaunch(k49.relaunched, Path.GetDirectoryName(k49.take)!, out int k49ch);
    NamedAndKept("K49 (the recording is {id}.mp3, not a take name)", k49.verdict, k49.disk, k49.take, k49.earlier, k49.launch, k49said, k49ch, oldRuleBlind: true);

    // K60: no folder change; the user deleted the old {id}.m4a, so NextTakePath hands out {id}.m4a again, below the linked take3
    string k60dir = Path.Combine(scratch, "k60-nexttake"); Directory.CreateDirectory(k60dir);
    var k60id = Guid.NewGuid();
    File.WriteAllBytes(Path.Combine(k60dir, $"{k60id}-take3.m4a"), new byte[2222]);
    Check("K60: with only take3 left in the folder, the REAL NextTakePath hands out the plain {id}.m4a (a lower order than the linked take)",
          AudioRecorder.NextTakePath(k60dir, k60id) == Path.Combine(k60dir, $"{k60id}.m4a"));
    var k60 = Scenario("k60-nexttake-below", Step.Ok, Step.Throw, Step.Ok, 10, prior: true, relaunch: true,
                       priorAt: (id, audio) => Path.Combine(audio, $"{id}-take3.m4a"), takeAt: (id, audio) => Path.Combine(audio, $"{id}.m4a"));
    var k60said = NextLaunch(k60.relaunched, Path.GetDirectoryName(k60.take)!, out int k60ch);
    NamedAndKept("K60 (same folder, the plain name below the linked take3)", k60.verdict, k60.disk, k60.take, k60.earlier, k60.launch, k60said, k60ch, oldRuleBlind: true);

    // and the keep that the OLD rule did find is still announced (a take whose name sorts after the linked recording's), through the record
    Check("K36b2 + round 4: the case round 3 found (take2 beside the plain name) is also recorded - exactly one entry, so it is said once, not twice (the scan's note finds the entry already there)",
          kb.relaunched != null && kb.relaunched.KeptOffTakes != null && kb.relaunched.KeptOffTakes.Count == 1);

    // a kept-off take is recorded ONLY when it is kept off: a committed take, an empty one and an idle recorder leave no record, so no notice
    Check("round 4: a COMMITTED take (clean stop, or a failed finish on a page with no recording) leaves no record - nothing is announced for it",
          kr1.disk.KeptOffTakes == null && f1.disk.KeptOffTakes == null && fh1.disk.KeptOffTakes == null && a.disk.KeptOffTakes == null);
    Check("round 4: an EMPTY take (no audio) and an idle recorder leave no record either, and library.json is not rewritten for them (K47 still holds)",
          f0.disk.KeptOffTakes == null && kn.disk.KeptOffTakes == null && g.disk.KeptOffTakes == null && kn.libUntouched);
});

Run("round 4: RecordingShutdown tells the window a take was kept off a page - once, before the take is forgotten, and only then", () =>
{
    var order = new List<string>();
    int kept = 0;
    ShutdownTakeVerdict R4(bool running, bool pending, bool finalised, bool content, string? pageRec, bool keptThrows = false)
    {
        order.Clear(); kept = 0;
        return RecordingShutdown.Run(running, pending, "t.m4a", TimeSpan.FromSeconds(3),
            () => Task.FromResult(TimeSpan.FromSeconds(3)), () => finalised, () => content, () => false, () => finalised ? null : "finishing the file: boom",
            () => pageRec, () => order.Add("mark"), () => order.Add("forget"), 500, s => order.Add("note"),
            () => { kept++; order.Add("kept"); if (keptThrows) throw new InvalidOperationException("kept threw"); });
    }
    var v1 = R4(true, true, false, true, "e.m4a");
    Check("keptOff: a failed finish with audio on a page that has a recording is Leave, tells the window exactly once, and BEFORE the take is forgotten",
          v1.Action == ShutdownTakeAction.Leave && kept == 1 && order.IndexOf("kept") >= 0 && order.IndexOf("kept") < order.IndexOf("forget"), string.Join(",", order));
    var v2 = R4(true, true, true, true, "e.m4a");
    Check("keptOff: a finished take replaces (Commit) and tells the window nothing", v2.Action == ShutdownTakeAction.Commit && kept == 0);
    var v3 = R4(true, true, false, true, null);
    Check("keptOff: a failed finish on a page with NO recording is committed and tells the window nothing", v3.Action == ShutdownTakeAction.Commit && kept == 0);
    var v4 = R4(true, true, false, false, "e.m4a");
    Check("keptOff: a take with no audio is left (nothing to keep) and tells the window nothing", v4.Action == ShutdownTakeAction.Leave && kept == 0 && order.Contains("forget"));
    var v5 = R4(false, true, false, true, "e.m4a");
    Check("keptOff: a take whose recorder had already stopped without saying it finished is kept off too, and told", v5.Action == ShutdownTakeAction.Leave && kept == 1);
    var v6 = R4(true, true, false, true, "e.m4a", keptThrows: true);
    Check("keptOff: a callback that throws cannot escape, change the verdict or stop the take being forgotten", v6.Action == ShutdownTakeAction.Leave && kept == 1 && order.Contains("forget"));
    var v7 = R4(false, false, false, false, null);
    Check("keptOff: nothing recording and nothing pending: no action, no call", v7.Action == ShutdownTakeAction.None && kept == 0);
    Check("keptOff: the older call shape (no callback) still works", RecordingShutdown.Run(true, true, "t.m4a", TimeSpan.Zero, () => Task.FromResult(TimeSpan.Zero), () => false, () => true, () => false, () => null, () => "e.m4a",
          () => { }, () => { }, 500, _ => { }).Action == ShutdownTakeAction.Leave);
});

Run("round 4 item 3 (review major 2, K50): keep-the-good-recording applies at an ordinary STOP and at a PAGE SWITCH too, through the real AudioRecorder", () =>
{
    var (root, anchor, data) = Case("r4-stop");
    Directory.CreateDirectory(data);
    Func<string, bool> real = AudioRecorder.HasAudioContent;
    void Del(string p) { if (File.Exists(p)) File.Delete(p); }
    int n = 0;
    // MainWindow.AudioRecord_Click (Stop) and SyncAudioPlaybackStateForCurrentPage (page switch) run THIS: stop, then CommitRecordedTake(atSessionEnd: false,
    // finishFailed: !TakeFinalised), which keeps a KeptOff take in the library (KeepTakeOffPage)
    (TakeCommitResult r, NotePage pg, string take, string earlier, RecorderRig rig, Library lib, long ticks) Go(
        Step stop, Step finish, Step release, int bytes, bool prior, int priorBytes = 2222, int placeholderBytes = 0, bool priorDangling = false)
    {
        n++;
        string earlier = Path.Combine(data, $"earlier{n}.m4a");
        var pg = new NotePage { Name = "stop" + n };
        if (prior) { if (!priorDangling) File.WriteAllBytes(earlier, new byte[priorBytes]); pg.AudioFile = earlier; pg.AudioStartTicks = 777; }
        string take = Path.Combine(data, $"take{n}.m4a");
        File.WriteAllBytes(take, new byte[placeholderBytes]);
        var rig = new RecorderRig(take, stop, finish, release, bytes);
        var lib = Lib("STOP" + n, pg);
        long ticks = rig.Recorder.RecordingStartTicks;
        rig.Recorder.StopRecordingAsync().Wait();
        var r = TakeCommit.Apply(pg, take, ticks, real, Del, atSessionEnd: false, finishFailed: !rig.Recorder.TakeFinalised);
        if (r.Kind == TakeCommitKind.KeptOff) KeptOffNotice.Keep(lib, pg.Id, take);
        return (r, pg, take, earlier, rig, lib, ticks);
    }
    foreach (var path in new[] { "Stop", "PageSwitch" })
    {
        var a = Go(Step.Ok, Step.Throw, Step.Ok, 10, prior: true);
        Check($"{path} (K50): a FAILED FINISH (10 bytes on disk) on a page with a good recording is KEPT OFF the page - the page keeps its file and its tick, the take stays on disk, nothing is deleted",
              a.r.Kind == TakeCommitKind.KeptOff && a.r.Previous == a.earlier && a.pg.AudioFile == a.earlier && a.pg.AudioStartTicks == 777 && File.Exists(a.take) && new FileInfo(a.take).Length == 10
              && new FileInfo(a.earlier).Length == 2222, a.r.Kind + " " + a.pg.AudioFile);
        Check($"{path} (K50): ...and the take is recorded in the library for the next launch's notice (the right page and file, not announced yet)",
              a.lib.KeptOffTakes != null && a.lib.KeptOffTakes.Count == 1 && a.lib.KeptOffTakes[0].PageId == a.pg.Id && a.lib.KeptOffTakes[0].File == a.take && KeptOffNotice.Prepare(a.lib, data) != null);
        Check($"{path} (K50): ...TakeCommit's crash.log words say the page keeps its recording and the take stays on disk, unlinked, with the finishing problem",
              TakeCommit.KeptOffLine("take.m4a", "earlier.m4a", a.rig.Recorder.LastStopProblem).Contains("page already has a recording (earlier.m4a)") &&
              TakeCommit.KeptOffLine("take.m4a", "earlier.m4a", a.rig.Recorder.LastStopProblem).Contains(RecorderRig.DeadCapture) &&
              TakeCommit.KeptOffLine("take.m4a", "earlier.m4a", null).Contains("unlinked"));

        var b = Go(Step.Throw, Step.Ok, Step.Ok, 0, prior: true, placeholderBytes: 300);
        Check($"{path} (K50): a StopAsync that throws (300 bytes already in the take) is kept off too", b.r.Kind == TakeCommitKind.KeptOff && b.pg.AudioFile == b.earlier && b.pg.AudioStartTicks == 777 && File.Exists(b.take) && b.lib.KeptOffTakes?.Count == 1);

        var c = Go(Step.Ok, Step.Ok, Step.Ok, 71575, prior: true);
        Check($"{path}: a take whose finish SUCCEEDED is added to the recording (with its real tick); the old file stays whole; no record",
              c.r.Kind == TakeCommitKind.Committed && c.r.Continued && c.pg.AudioFile == c.earlier && LastPart(c.pg) == (c.take, c.ticks) && c.ticks != 0 && new FileInfo(c.earlier).Length == 2222 && c.lib.KeptOffTakes == null);

        var d = Go(Step.Ok, Step.Ok, Step.Throw, 71575, prior: true);
        Check($"{path}: a RELEASE that throws after a finished file still adds the take (the finish succeeded)", d.r.Kind == TakeCommitKind.Committed && d.pg.AudioFile == d.earlier && LastPart(d.pg).File == d.take && d.lib.KeptOffTakes == null);

        var e = Go(Step.Ok, Step.Throw, Step.Ok, 10, prior: false);
        Check($"{path}: a failed finish on a page with NO recording still gets the take, with its real tick, and no record",
              e.r.Kind == TakeCommitKind.Committed && e.pg.AudioFile == e.take && e.pg.AudioStartTicks == e.ticks && e.ticks != 0 && e.lib.KeptOffTakes == null);

        var f = Go(Step.Ok, Step.Throw, Step.Ok, 0, prior: true);
        Check($"{path}: a failed finish that wrote NOTHING is discarded (only the empty placeholder is deleted at an ordinary Stop), the page keeps its recording, no record",
              f.r.Kind == TakeCommitKind.Discarded && f.pg.AudioFile == f.earlier && f.pg.AudioStartTicks == 777 && !File.Exists(f.take) && File.Exists(f.earlier) && f.lib.KeptOffTakes == null);

        var g = Go(Step.Ok, Step.Throw, Step.Ok, 10, prior: true, priorBytes: 0);
        Check($"{path}: a page whose old recording file is EMPTY has no good recording to keep: the take is committed",
              g.r.Kind == TakeCommitKind.Committed && LastPart(g.pg).File == g.take && g.lib.KeptOffTakes == null);

        var h = Go(Step.Ok, Step.Throw, Step.Ok, 10, prior: true, priorDangling: true);
        Check($"{path}: a page whose old link points at a file that is not there has no good recording to keep: the take is committed",
              h.r.Kind == TakeCommitKind.Committed && LastPart(h.pg).File == h.take && h.lib.KeptOffTakes == null);
    }
    // the default call shape (finishFailed omitted) never keeps a take off: the parameter is what decides
    var fresh = new NotePage { Name = "default" };
    string dOld = Path.Combine(data, "dold.m4a"), dNew = Path.Combine(data, "dnew.m4a");
    File.WriteAllBytes(dOld, new byte[100]); File.WriteAllBytes(dNew, new byte[100]); fresh.AudioFile = dOld;
    Check("TakeCommit.Apply without finishFailed adds the take (the old call shape is unchanged)",
          TakeCommit.Apply(fresh, dNew, 5, real, Del, atSessionEnd: false).Kind == TakeCommitKind.Committed && fresh.AudioFile == dOld && LastPart(fresh) == (dNew, 5));
});

Run("round 4 items 1 and 2: the notice rests on the durable record, is shown ONCE (persisted, written only when true), and an untouched library is byte-identical", () =>
{
    var (root, anchor, data) = Case("r4-once");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio); WriteSettings(anchor, data);
    var pg = new NotePage { Name = "Lecture" };
    string good = Path.Combine(audio, $"{pg.Id}-take3.m4a");     // a name that sorts AFTER every kept-off take below: round 3's rule was blind to them
    string t1 = Path.Combine(audio, $"{pg.Id}.m4a");
    File.WriteAllBytes(good, new byte[2222]); pg.AudioFile = good; pg.AudioStartTicks = 777;
    File.WriteAllBytes(t1, new byte[10]);
    string libPath = Path.Combine(data, "library.json");

    // ---- an untouched library is byte-identical
    var plain = Lib("ONCE", pg);
    string jsonPlain = JsonSerializer.Serialize(plain);
    Check("round 4: a library that never kept a take off a page has NO KeptOffTakes key (byte-identical to a library saved before the field existed)",
          !jsonPlain.Contains("KeptOff") && plain.KeptOffTakes == null);
    var round = Lib("ONCE", pg);
    string jsonRoundBefore = JsonSerializer.Serialize(round);
    bool wrote = KeptOffNotice.Keep(round, pg.Id, Path.Combine(audio, "gone.m4a"));   // round 5: the folder is there, the file is not - really gone
    string jsonWith = JsonSerializer.Serialize(round);
    bool pruned = KeptOffNotice.Prune(round, audio);
    Check("round 4: ...a record is written with its page and file but WITHOUT an Announced key (written only when true)",
          wrote && jsonWith.Contains("\"KeptOffTakes\"") && jsonWith.Contains("\"File\"") && jsonWith.Contains(pg.Id.ToString()) && !jsonWith.Contains("Announced"));
    Check("round 4: ...a record whose file is gone is pruned, and the library is then byte-identical to the untouched one again (null, not an empty list)",
          pruned && round.KeptOffTakes == null && JsonSerializer.Serialize(round) == jsonRoundBefore);

    // ---- launch 1: the take was kept off at the last session end
    var rec = Lib("ONCE", pg);
    KeptOffNotice.Keep(rec, pg.Id, t1);
    WriteLib(libPath, rec);
    ResetStore(anchor);
    var l1 = LibraryStore.Load();
    Check("round 4: launch 1 loads the record and the scan changes nothing (the page links take3, the kept-off take is the plain name: the old rule saw nothing)",
          !LibraryStore.LoadFailed && l1.KeptOffTakes?.Count == 1 && !LibraryStore.PendingImportSave && LibraryStore.RecoveredTakes != null && LibraryStore.RecoveredTakes.Unattached.Count == 0);
    var shown = new List<string>(); int changed = 0;
    bool said1 = KeptOffNotice.AnnounceAsync(l1, audio, t => { shown.Add(t); return Task.FromResult(true); }, () => changed++).GetAwaiter().GetResult();
    Check("round 4: ...and it is SHOWN once, naming the page; Announced is now true and the window is told to save",
          said1 && shown.Count == 1 && changed == 1 && shown[0].Contains("\"Lecture\"") && l1.KeptOffTakes![0].Announced, string.Join(" | ", shown));
    LibraryStore.EnableSaving(); LibraryStore.Save(l1); LibraryStore.Flush();
    string onDisk = File.ReadAllText(libPath);
    Check("round 4: ...the 'shown' flag is PERSISTED in the library as Announced:true (and nothing else about the page changed)",
          onDisk.Contains("\"Announced\":true") && JsonSerializer.Deserialize<Library>(onDisk)!.Notebooks[0].Sections[0].Pages[0].AudioFile == good);
    byte[] bytesAfter1 = File.ReadAllBytes(libPath);

    // ---- launches 2 and 3: never again; the file stays; Load writes nothing
    for (int launch = 2; launch <= 3; launch++)
    {
        ResetStore(anchor);
        var ln = LibraryStore.Load();
        var shownN = new List<string>(); int changedN = 0;
        bool saidN = KeptOffNotice.AnnounceAsync(ln, audio, t => { shownN.Add(t); return Task.FromResult(true); }, () => changedN++).GetAwaiter().GetResult();
        Check($"round 4: launch {launch}: the same take is NOT announced again (the flag was persisted), the window is not told to save, Load saved nothing, and the take is still on disk, 10 bytes",
              !saidN && shownN.Count == 0 && changedN == 0 && !LibraryStore.PendingImportSave && File.ReadAllBytes(libPath).SequenceEqual(bytesAfter1) && File.Exists(t1) && new FileInfo(t1).Length == 10 && File.Exists(good), string.Join(" | ", shownN));
    }

    // ---- "every time it happens": a second take kept off later is announced once more, and only it
    string t2 = Path.Combine(audio, $"{pg.Id}-take2.m4a"); File.WriteAllBytes(t2, new byte[20]);
    ResetStore(anchor); var l4 = LibraryStore.Load();
    KeptOffNotice.Keep(l4, pg.Id, t2);
    LibraryStore.EnableSaving(); LibraryStore.Save(l4); LibraryStore.Flush();
    ResetStore(anchor); var l5 = LibraryStore.Load();
    var shown5 = new List<string>();
    KeptOffNotice.AnnounceAsync(l5, audio, t => { shown5.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 4: a SECOND take kept off the same page later is announced at the next launch, once - one recording (the first stays said), naming the newer file",
          shown5.Count == 1 && shown5[0].Contains("-take2.m4a") && !shown5[0].Contains("recordings were") && l5.KeptOffTakes!.Count == 2 && l5.KeptOffTakes.All(x => x.Announced));
    LibraryStore.EnableSaving(); LibraryStore.Save(l5); LibraryStore.Flush();

    // ---- a file name that is free again is a NEW take, announced again; and a vanished file is pruned
    File.Delete(t2);
    ResetStore(anchor); var l6 = LibraryStore.Load();
    Check("round 4: the take file was deleted by hand: the load prunes its entry (the model changed, so the window saves) and the page is untouched",
          l6.KeptOffTakes?.Count == 1 && LibraryStore.PendingImportSave && l6.Notebooks[0].Sections[0].Pages[0].AudioFile == good);
    File.WriteAllBytes(t2, new byte[30]);                       // the same NAME, a new recording
    KeptOffNotice.Keep(l6, pg.Id, t2);
    Check("round 4: ...the same file name kept off again is a NEW take: its entry replaces the old one and is not announced yet", l6.KeptOffTakes!.Count == 2 && l6.KeptOffTakes.Count(x => x.File == t2) == 1 && !l6.KeptOffTakes.First(x => x.File == t2).Announced);
    var shown6 = new List<string>();
    KeptOffNotice.AnnounceAsync(l6, audio, t => { shown6.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 4: ...and it is announced", shown6.Count == 1 && shown6[0].Contains("-take2.m4a"));
    KeptOffNotice.Keep(l6, pg.Id, t2);
    Check("round 4: a take kept off AGAIN under a name that was already announced replaces that entry (one entry for the name) and is announced again",
          l6.KeptOffTakes!.Count(x => x.File == t2) == 1 && !l6.KeptOffTakes.First(x => x.File == t2).Announced && KeptOffNotice.Prepare(l6, audio) != null);

    // ---- what is not due
    var pg2 = new NotePage { Name = "Other" };
    string z = Path.Combine(audio, $"{pg2.Id}-take2.m4a"); File.WriteAllBytes(z, Array.Empty<byte>());
    var lz = Lib("Z", pg2);
    KeptOffNotice.Keep(lz, pg2.Id, z);
    Check("round 4: a kept-off entry whose file is EMPTY is not due (it is not a recording)", KeptOffNotice.Prepare(lz, audio) == null);
    File.WriteAllBytes(z, new byte[5]);
    Check("round 4: ...with content it is due", KeptOffNotice.Prepare(lz, audio) != null);
    pg2.AudioFile = z;
    Check("round 4: ...but a take the page now LINKS is not kept off anything: not due", KeptOffNotice.Prepare(lz, audio) == null);
    pg2.AudioFile = null;
    string orphanFile = Path.Combine(audio, "orphan.m4a"); File.WriteAllBytes(orphanFile, new byte[4]);
    KeptOffNotice.Keep(lz, Guid.NewGuid(), orphanFile);
    Check("round 4 (re-aimed in round 8, audit F4b, ORCHESTRATOR DEFAULT): an entry for a page that no longer exists is STILL due (told by its file, saying the page is gone), and never throws", KeptOffNotice.Prepare(lz, audio)?.Entries.Count == 2);
    Check("round 4: Keep refuses a blank path, an empty page id and a null library, and never throws",
          !KeptOffNotice.Keep(lz, Guid.Empty, z) && !KeptOffNotice.Keep(lz, pg2.Id, "  ") && !KeptOffNotice.Keep(null, pg2.Id, z) && !KeptOffNotice.Keep(lz, pg2.Id, null));
    Check("round 4: Prepare and Prune accept a null library and a library with no list", KeptOffNotice.Prepare(null, audio) == null && !KeptOffNotice.Prune(null, audio) && KeptOffNotice.Prepare(Lib("E"), audio) == null);

    // ---- several at once are counted in ONE message
    var pa = new NotePage { Name = "A" }; var pb = new NotePage { Name = "B" };
    var lm = Lib("M", pa, pb);
    string ma = Path.Combine(audio, $"{pa.Id}.m4a"), mb = Path.Combine(audio, $"{pb.Id}.m4a"); File.WriteAllBytes(ma, new byte[3]); File.WriteAllBytes(mb, new byte[3]);
    KeptOffNotice.Keep(lm, pa.Id, ma); KeptOffNotice.Keep(lm, pb.Id, mb);
    var shownM = new List<string>();
    KeptOffNotice.AnnounceAsync(lm, audio, t => { shownM.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 4: two kept-off takes at once are announced in ONE message that counts them and names the first page; both are marked",
          shownM.Count == 1 && shownM[0].Contains("2 newer recordings") && shownM[0].Contains("\"A\"") && lm.KeptOffTakes!.All(x => x.Announced));

    // ---- a dialog that throws: nothing escapes (round 5 / K61: and the take is NOT marked said - a fading status line is not "said"; the retry is checked in the round 5 section)
    var pd = new NotePage { Name = "D" }; var ld = Lib("D", pd);
    string dd = Path.Combine(audio, $"{pd.Id}.m4a"); File.WriteAllBytes(dd, new byte[3]);
    KeptOffNotice.Keep(ld, pd.Id, dd);
    int changedD = 0;
    bool saidD = KeptOffNotice.AnnounceAsync(ld, audio, t => throw new InvalidOperationException("dialog failed"), () => changedD++).GetAwaiter().GetResult();
    Check("round 4 (re-aimed in round 5, K61): a dialog that throws cannot escape; the take is NOT marked said (OWNER RULING 2026-11-04: said only once the dialog has appeared) and the window is not told to save",
          !saidD && changedD == 0 && !ld.KeptOffTakes![0].Announced);

    // ---- a take a KILLED process left beside a recording (no record was ever written): the scan notes it, it is said once
    var (root2, anchor2, data2) = Case("r4-orphan");
    string audio2 = Path.Combine(data2, "audio"); Directory.CreateDirectory(audio2); WriteSettings(anchor2, data2);
    var po = new NotePage { Name = "Killed" };
    string og = Path.Combine(audio2, $"{po.Id}-take2.m4a"), oo = Path.Combine(audio2, $"{po.Id}-take3.m4a");
    File.WriteAllBytes(og, new byte[2222]); po.AudioFile = og; po.AudioStartTicks = 5; File.WriteAllBytes(oo, new byte[44]);
    string libPath2 = Path.Combine(data2, "library.json");
    WriteLib(libPath2, Lib("ORPHAN", po));
    ResetStore(anchor2);
    var o1 = LibraryStore.Load();
    var shownO1 = new List<string>();
    KeptOffNotice.AnnounceAsync(o1, audio2, t => { shownO1.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 4: a newer take a killed process left beside the page's recording is noted by the scan (the load tells the window to save) and announced once",
          LibraryStore.RecoveredTakes!.Unattached.Count == 1 && LibraryStore.RecoveredTakes.RecordsChanged && LibraryStore.PendingImportSave && shownO1.Count == 1 && shownO1[0].Contains("\"Killed\""));
    LibraryStore.EnableSaving(); LibraryStore.Save(o1); LibraryStore.Flush();
    ResetStore(anchor2);
    var o2 = LibraryStore.Load();
    var shownO2 = new List<string>();
    KeptOffNotice.AnnounceAsync(o2, audio2, t => { shownO2.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 4: ...the next launch's scan still SEES the take (Unattached) but it is not announced again and nothing is noted again; the file stays",
          LibraryStore.RecoveredTakes!.Unattached.Count == 1 && !LibraryStore.RecoveredTakes.RecordsChanged && !LibraryStore.PendingImportSave && shownO2.Count == 0 && File.Exists(oo) && new FileInfo(oo).Length == 44);

    // ---- the Stop path end to end: kept off by an ordinary Stop, saved, and announced at the next launch, once
    var (root3, anchor3, data3) = Case("r4-stop-e2e");
    string audio3 = Path.Combine(data3, "audio"); Directory.CreateDirectory(audio3); WriteSettings(anchor3, data3);
    var ps = new NotePage { Name = "Stopped" };
    string sg = Path.Combine(audio3, $"{ps.Id}-take4.m4a"), st = Path.Combine(audio3, $"{ps.Id}.m4a");
    File.WriteAllBytes(sg, new byte[2222]); ps.AudioFile = sg; ps.AudioStartTicks = 9; File.WriteAllBytes(st, Array.Empty<byte>());
    string libPath3 = Path.Combine(data3, "library.json");
    WriteLib(libPath3, Lib("STOP", ps));
    ResetStore(anchor3);
    var s1 = LibraryStore.Load(); LibraryStore.EnableSaving();
    var sp = s1.Notebooks[0].Sections[0].Pages[0];
    var srig = new RecorderRig(st, Step.Ok, Step.Throw, Step.Ok, 10);
    srig.Recorder.StopRecordingAsync().Wait();
    var sdone = TakeCommit.Apply(sp, st, srig.Recorder.RecordingStartTicks, AudioRecorder.HasAudioContent, p => { if (File.Exists(p)) File.Delete(p); }, atSessionEnd: false, finishFailed: !srig.Recorder.TakeFinalised);
    if (sdone.Kind == TakeCommitKind.KeptOff) KeptOffNotice.Keep(s1, sp.Id, st);
    LibraryStore.Save(s1); LibraryStore.Flush();
    ResetStore(anchor3);
    var s2 = LibraryStore.Load();
    var shownS = new List<string>();
    KeptOffNotice.AnnounceAsync(s2, audio3, t => { shownS.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 4 (K50 end to end): a take kept off by an ordinary Stop is in the saved library, the page keeps its recording and tick, and the next launch announces it once",
          sdone.Kind == TakeCommitKind.KeptOff && s2.Notebooks[0].Sections[0].Pages[0].AudioFile == sg && s2.Notebooks[0].Sections[0].Pages[0].AudioStartTicks == 9 && shownS.Count == 1 && File.Exists(st) && new FileInfo(st).Length == 10, string.Join(" | ", shownS));
});

Run("round 4 item 4 (review minor 3, K59): a stop worker that outlives MarkStoppedAtShutdown cannot release, or publish into, a recording that started after it", () =>
{
    var (root, anchor, data) = Case("r4-k59");
    Directory.CreateDirectory(data);
    string oldTake = Path.Combine(data, "old.m4a"), newTake = Path.Combine(data, "new.m4a");
    File.WriteAllBytes(oldTake, Array.Empty<byte>()); File.WriteAllBytes(newTake, Array.Empty<byte>());
    // F2: the OLD recording's finish never returns, so its stop worker holds RecorderStop.Run (and with it Cleanup)
    var rig = new RecorderRig(oldTake, Step.Ok, Step.Hang, Step.Ok, 100);
    var rec = rig.Recorder;
    var oldStop = Task.Run(() => rec.StopRecordingAsync());
    bool hung = rig.FinishStarted.Wait(10000);
    rec.MarkStoppedAtShutdown();                          // the session end gave up on it; the process survives (a cross-process WM_ENDSESSION)
    int nStop = 0, nFinish = 0, nRelease = 0;
    rec.AttachStepsForTest(                                // a NEW recording starts on the same recorder (the Start path binds the same three calls)
        async () => { Interlocked.Increment(ref nStop); await Task.Yield(); },
        async () => { Interlocked.Increment(ref nFinish); await Task.Yield(); File.WriteAllBytes(newTake, new byte[50]); },
        () => Interlocked.Increment(ref nRelease), TimeSpan.FromSeconds(1));
    Check("K59: while the old worker is still hung, the NEW recording is recording and nothing of it has been stopped, finished or released",
          hung && rec.IsRecording && !oldStop.IsCompleted && nStop + nFinish + nRelease == 0 && !rec.TakeFinalised);
    rig.Free();                                            // the old finish finally returns
    bool oldDone = oldStop.Wait(10000);
    Check("K59: when the OLD worker returns it releases ITS OWN capture (once) and NOT the new recording's: the new recording is still recording, its capture unreleased, its steps unrun",
          oldDone && rig.ReleaseCalls == 1 && nRelease == 0 && nStop == 0 && nFinish == 0 && rec.IsRecording, $"done={oldDone} oldRelease={rig.ReleaseCalls} newRelease={nRelease} recording={rec.IsRecording}");
    Check("K59: ...and the old take's 'finished' is NOT published into the new take's state (a later close would otherwise decide the new take by it)",
          !rec.TakeFinalised && rec.LastStopProblem == null);
    rec.StopRecordingAsync().Wait();
    Check("K59: the new recording is then stopped, finished and released exactly once each, by its own stop; its take is whole on disk; the recorder says it finished",
          nStop == 1 && nFinish == 1 && nRelease == 1 && rec.TakeFinalised && !rec.IsRecording && new FileInfo(newTake).Length == 50 && rig.StopCalls == 1 && rig.FinishCalls == 1 && rig.ReleaseCalls == 1);

    // the same order of events with the OLD release throwing late: it must not fault the new recording either
    var rig2 = new RecorderRig(Path.Combine(data, "old2.m4a"), Step.Ok, Step.Hang, Step.Throw, 100);
    File.WriteAllBytes(Path.Combine(data, "old2.m4a"), Array.Empty<byte>());
    var rec2 = rig2.Recorder;
    var oldStop2 = Task.Run(() => rec2.StopRecordingAsync());
    rig2.FinishStarted.Wait(10000);
    rec2.MarkStoppedAtShutdown();
    int r2Release = 0;
    rec2.AttachStepsForTest(async () => await Task.Yield(), async () => await Task.Yield(), () => Interlocked.Increment(ref r2Release), TimeSpan.FromSeconds(1));
    rig2.Free();
    bool oldDone2 = oldStop2.Wait(10000);
    Check("K59: an old release that THROWS late leaves the new recording alone too: still recording, no problem recorded against it, its capture unreleased",
          oldDone2 && rig2.ReleaseCalls == 1 && r2Release == 0 && rec2.IsRecording && rec2.LastStopProblem == null && !rec2.TakeFinalised);
    rec2.StopRecordingAsync().Wait();
    Check("K59: ...and its own stop then releases its own capture once", r2Release == 1 && !rec2.IsRecording && rec2.TakeFinalised);

    // with no second recording, the old worker's late report is still published (a later close reads it)
    var rig3 = new RecorderRig(Path.Combine(data, "old3.m4a"), Step.Ok, Step.Hang, Step.Ok, 100);
    File.WriteAllBytes(Path.Combine(data, "old3.m4a"), Array.Empty<byte>());
    var oldStop3 = Task.Run(() => rig3.Recorder.StopRecordingAsync());
    rig3.FinishStarted.Wait(10000);
    rig3.Recorder.MarkStoppedAtShutdown();
    rig3.Free();
    bool oldDone3 = oldStop3.Wait(10000);
    Check("K59 (control for the guard): with NO new recording the old worker's report is still published and its release still ran once",
          oldDone3 && rig3.Recorder.TakeFinalised && rig3.ReleaseCalls == 1 && !rig3.Recorder.IsRecording);
});

Run("fix round item 3: every commit path decides with the REAL AudioRecorder.HasAudioContent (Stop, page switch, close, session end)", () =>
{
    // The same four takes through the four paths MainWindow has. Stop and page switch are CommitRecordedTake(atSessionEnd: false);
    // close and session end are CommitRecordingForShutdown (RecordingShutdown.Run, then CommitRecordedTake(atSessionEnd: true)).
    // The predicate every one of them hands TakeCommit.Apply is AudioRecorder.HasAudioContent (the member is pinned exactly,
    // and so are the four call sites). A take of one byte must be committed on every path; a take of none must be committed on
    // none; a missing file is never a take; and only the ordinary Stop and page switch may delete the empty placeholder.
    var (root, anchor, data) = Case("fr-paths");
    Directory.CreateDirectory(data);
    foreach (var path in new[] { "Stop", "PageSwitch", "Close", "SessionEnd" })
    {
        foreach (int size in new[] { -1, 0, 1, 71575 })
        {
            string take = Path.Combine(data, $"{path}-{size}.m4a");
            if (size >= 0) File.WriteAllBytes(take, Array.Empty<byte>());                 // the placeholder
            var rig = new RecorderRig(take, Step.Ok, Step.Ok, Step.Ok, Math.Max(size, 0));  // the finish step writes the bytes
            var rec = rig.Recorder;
            string earlier = Path.Combine(data, $"earlier-{path}-{size}.m4a"); File.WriteAllBytes(earlier, new byte[100]);
            var pg = new NotePage { Name = path, AudioFile = earlier, AudioStartTicks = 777 };
            long ticks = rec.RecordingStartTicks;
            Func<string, bool> real = AudioRecorder.HasAudioContent;
            void Del(string p) { if (File.Exists(p)) File.Delete(p); }
            bool committed;
            if (path is "Stop" or "PageSwitch")
            {
                rec.StopRecordingAsync().Wait();
                committed = TakeCommit.Apply(pg, take, ticks, real, Del, atSessionEnd: false).Kind == TakeCommitKind.Committed;
            }
            else
            {
                var notes = new List<string>();
                Action commit = () =>
                {
                    var v = RecordingShutdown.Run(rec.IsRecording, true, Path.GetFileName(take), rec.ElapsedTime, () => Task.Run(() => rec.StopRecordingAsync()),
                                                  () => rec.TakeFinalised, () => AudioRecorder.HasAudioContent(take), () => rec.IsRecording, () => rec.LastStopProblem,
                                                  () => AudioRecorder.HasAudioContent(earlier) ? Path.GetFileName(earlier) : null, () => rec.MarkStoppedAtShutdown(), () => { },
                                                  path == "Close" ? 4000 : 2000, notes.Add);
                    if (v.Action == ShutdownTakeAction.Commit) TakeCommit.Apply(pg, take, ticks, real, Del, atSessionEnd: true);
                };
                if (path == "SessionEnd") SessionEnd.Finish(commit, () => false, () => { }, () => { }); else commit();
                committed = LastPart(pg).File == take;
            }
            bool wantCommit = size >= 1;
            bool pageOk = pg.AudioFile == earlier && pg.AudioStartTicks == 777 && (wantCommit ? LastPart(pg) == (take, ticks) && ticks != 0 : pg.AudioParts == null);
            bool fileOk = size < 0 ? !File.Exists(take)
                        : size == 0 ? (path is "Stop" or "PageSwitch" ? !File.Exists(take) : File.Exists(take) && new FileInfo(take).Length == 0)
                        : File.Exists(take) && new FileInfo(take).Length == size;
            Check($"commit path {path}, take of {(size < 0 ? "no file" : size + " byte(s)")}: " +
                  (wantCommit ? "committed with its real tick, file whole" : "not committed, page unchanged, " + (size < 0 ? "nothing created" : (path is "Stop" or "PageSwitch" ? "the empty placeholder deleted" : "the empty file KEPT"))) +
                  ", and the earlier recording is never touched",
                  committed == wantCommit && pageOk && fileOk && File.Exists(earlier) && new FileInfo(earlier).Length == 100,
                  $"committed={committed} page={Path.GetFileName(pg.AudioFile)} ticks={pg.AudioStartTicks} file={(File.Exists(take) ? new FileInfo(take).Length + " B" : "gone")}");
        }
    }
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
    // round 8: the state machine lives in TakeMachine.cs, apart from DataSafety.cs (the other harnesses link DataSafety.cs and have no recorder); the pins read both, the machine first
    string machine = Src("src", "Quill", "Services", "TakeMachine.cs");
    string safety = machine + "\n" + Src("src", "Quill", "Services", "DataSafety.cs");
    string models = Src("src", "Quill", "Models", "NoteModels.cs");
    string layerModels = Src("src", "Quill", "Models", "LayerModels.cs");
    string audioRec = Src("src", "Quill", "Services", "AudioRecorder.cs");
    string audioPlayer = Src("src", "Quill", "Services", "AudioPlayer.cs");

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
          main.Contains("AutosavePolicy.QuietDelay(\n                    nowMs, AutosavePolicy.LastInputMs, firstUnsavedMs, debounceMs, lastChangeMs)"));
    Check("pin speed2 F5: canvas pointer/wheel/manipulation handlers and ToolWheel feed AutosavePolicy.NoteInput()",
          System.Text.RegularExpressions.Regex.Matches(inkPin, @"\bAutosavePolicy\.NoteInput\(\);").Count == 6 &&
          System.Text.RegularExpressions.Regex.Matches(wheelPin, @"\bAutosavePolicy\.NoteInput\(\);").Count == 5);
    // Speed round 2, step 2 (F6; owner rulings 2026-11-30 and 2026-12-14):
    // SwitchToPageInternal sweeps empty boxes + flushes text first, consults PageLeaveSavePolicy.NeedsSave,
    // saves with releasing: true only when needed, and merges recents + LastPageId into one post-load ScheduleSave.
    int swStart = main.IndexOf("    private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)\n", StringComparison.Ordinal);
    int swEnd = swStart < 0 ? -1 : main.IndexOf("\n    }\n", swStart, StringComparison.Ordinal);
    string swRaw = swStart < 0 || swEnd < 0 ? "" : main.Substring(swStart, swEnd - swStart + 6);
    string swBody = System.Text.RegularExpressions.Regex.Replace(
        System.Text.RegularExpressions.Regex.Replace(swRaw, @"/\*[\s\S]*?\*/", ""), @"//[^\n]*", "");
    int swDiscard = swBody.IndexOf("Surface.DiscardEmptyBoxesOnRelease()", StringComparison.Ordinal);
    int swFlush = swBody.IndexOf("TryFlushSurfaceTexts(\"page switch\", releasing: true, notify: false)", StringComparison.Ordinal);
    int swChanged = swBody.IndexOf("Surface.HasUnsavedFlushChange", StringComparison.Ordinal);
    int swDecide = swBody.IndexOf("PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk, LibraryStore.WriteError != null)", StringComparison.Ordinal);
    int swSave = swBody.IndexOf("SaveNow(releasing: true);", StringComparison.Ordinal);
    int swClearTok = swBody.IndexOf("_textFlushNotice.ClearDepartureTokens();", StringComparison.Ordinal);
    int swLoad = swBody.IndexOf("Surface.LoadPage(page);", StringComparison.Ordinal);
    int swRecent = swBody.IndexOf("LibraryStore.RecordRecent(_library, nb, sec, page);", StringComparison.Ordinal);
    int swLastId = swBody.IndexOf("_library.LastPageId = page.Id;", StringComparison.Ordinal);
    int swPostSched = swBody.IndexOf("ScheduleSave(navigationOnly: true);", StringComparison.Ordinal);
    string swPreLoad = swLoad > 0 ? swBody.Substring(0, swLoad) : "";
    string swPostLoad = swLoad > 0 ? swBody.Substring(swLoad) : "";
    int swSchedPre = System.Text.RegularExpressions.Regex.Matches(swPreLoad, @"\bScheduleSave\s*\(").Count;
    int swSchedPost = System.Text.RegularExpressions.Regex.Matches(swPostLoad, @"\bScheduleSave\s*\(").Count;
    Check("pin speed2 F6: SwitchToPageInternal sweeps empty boxes and runs guarded releasing text flush BEFORE PageLeaveSavePolicy.NeedsSave, keeps releasing: true on departure save, and runs ClearDepartureTokens before LoadPage",
          swDiscard > 0 && swFlush > swDiscard && swChanged > swFlush && swDecide > swChanged &&
          swSave > swDecide && swClearTok > swSave && swLoad > swClearTok,
          $"discard={swDiscard} flush={swFlush} changed={swChanged} decide={swDecide} save={swSave} tok={swClearTok} load={swLoad}");
    Check("pin speed2 F6: SwitchToPageInternal has 0 ScheduleSave calls before LoadPage and exactly 1 merged ScheduleSave(navigationOnly: true) after LoadPage, after RecordRecent and LastPageId",
          swSchedPre == 0 && swSchedPost == 1 && swRecent > swLoad && swLastId > swLoad && swPostSched > swRecent && swPostSched > swLastId,
          $"pre={swSchedPre} post={swSchedPost} recent={swRecent} lastId={swLastId} sched={swPostSched}");
    Check("pin speed2 F6: ScheduleSave() forwards with navigationOnly: false, navigationOnly: true appears once in MainWindow, SaveNow clears _hasContentChange and HasUnsavedFlushChange only after LibraryStore.Save, and InkSurface latches HasUnsavedFlushChange across flushes + keeps paint switch flush",
          main.Contains("private void ScheduleSave() => ScheduleSave(navigationOnly: false);") &&
          System.Text.RegularExpressions.Regex.Matches(main, @"navigationOnly:\s*true").Count == 1 &&
          main.IndexOf("LibraryStore.Save(_library)", StringComparison.Ordinal) < main.IndexOf("_hasContentChange = false;", StringComparison.Ordinal) &&
          main.IndexOf("LibraryStore.Save(_library)", StringComparison.Ordinal) < main.IndexOf("Surface.ClearUnsavedFlushChange();", StringComparison.Ordinal) &&
          !inkPin.Contains("LastFlushChanged") &&
          !inkPin.Contains("public void FlushTexts(bool releasing)\n    {\n        HasUnsavedFlushChange = false;") &&
          System.Text.RegularExpressions.Regex.Matches(inkPin, @"\bHasUnsavedFlushChange\s*=\s*false;").Count == 1 &&
          inkPin.Contains("public void ClearUnsavedFlushChange() => HasUnsavedFlushChange = false;") &&
          inkPin.Contains("if (!string.Equals(model.Rtf, toStore, StringComparison.Ordinal))\n                        HasUnsavedFlushChange = true;") &&
          inkPin.Contains("if (discarded > 0) HasUnsavedFlushChange = true;") &&
          inkPin.Contains("EndOilGesture(GestureEnd.PageSwitch);") &&
          inkPin.Contains("OpenPaintForPage(page);"));
    string[] f6FormatHandlers =
    {
        "private void FormatBold_Click(",
        "private void FormatItalic_Click(",
        "private void FormatUnderline_Click(",
        "private void FormatStrike_Click(",
        "private void FormatSuper_Click(",
        "private void FormatSub_Click(",
        "private void TextColorPicker_ColorChanged(",
        "private void HighlightPicker_ColorChanged(",
        "private void ClearHighlight_Click(",
        "private void FormatBullets_Click(",
        "private void FormatIndent_Click(",
        "private void FormatOutdent_Click(",
        "private void FormatChecklist_Click(",
        "private async void FormatLink_Click(",
        "private void SetAlignment(",
        "private void FontCombo_Changed(",
        "private void ApplyFontSize(",
        "private void StyleCombo_Changed(",
        "private void StyleChip_Click(",
        "private void SetSelectionFont(",
        "private void SetSelectionSize(",
    };
    bool allFormatHandlersSchedule = f6FormatHandlers.All(sig =>
    {
        int h0 = main.IndexOf(sig, StringComparison.Ordinal);
        int h1 = h0 < 0 ? -1 : main.IndexOf("\n    }\n", h0, StringComparison.Ordinal);
        return h0 >= 0 && h1 > h0 && main.Substring(h0, h1 - h0).Contains("ScheduleSave();", StringComparison.Ordinal);
    });
    Check("pin speed2 F6: every Format Bar / selection-format handler + PasteTextIntoBoxAsync schedules save; RichEditBox hooks flyouts separately and checks NoteBoxChangedSinceReach on Ctrl combinations without a key list",
          allFormatHandlersSchedule &&
          main.Contains("if (madeHere && done != BoxPasteOutcome.Nothing) Surface.NotePastedNewBox(target);\n        if (done != BoxPasteOutcome.Nothing) ScheduleSave();") &&
          inkPin.Contains("bool selFlyoutHooked = false;\n        bool ctxFlyoutHooked = false;") &&
          inkPin.Contains("if (!selFlyoutHooked && box.SelectionFlyout != null)") &&
          inkPin.Contains("if (!ctxFlyoutHooked && box.ContextFlyout != null)") &&
          !inkPin.Contains("bool flyoutHooked = false;") &&
          inkPin.Contains("if (LinkifyBox(t.Id, box)) RaiseTextContentChanged();") &&
          inkPin.Contains("NoteBoxChangedSinceReach(t.Id, box, t.Rtf);") &&
          inkPin.Contains("box.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(") &&
          !inkPin.Contains("case Windows.System.VirtualKey.B:"));
    Check("pin f10: ...SaveNow clears it only after LibraryStore.Save(_library) returns true, and restarts _pendingSinceTs on failure",
          main.Contains("() => saved = LibraryStore.Save(_library),") &&
          main.Contains("if (AutosavePolicy.ShouldClearUnsaved(saved))") &&
          main.Contains("_pendingSinceTs = AutosavePolicy.PendingAfterFailedSave(_pendingSinceTs, System.Diagnostics.Stopwatch.GetTimestamp());") &&
          main.IndexOf("LibraryStore.Save(_library)", StringComparison.Ordinal) < main.IndexOf("_pendingSinceTs = null;", StringComparison.Ordinal));
    Check("pin 20.10: SaveNow uses TextFlushSafety.FlushAndSave",
          main.Contains("TextFlushSafety.FlushAndSave(\n            () => Surface.FlushTexts(releasing),\n            () => saved = LibraryStore.Save(_library),"));
    Check("pin f6 (120f): LibraryStore.Save returns bool (false on !_savingEnabled or failed serialise, true after EnqueueWrite); WriterLoop sets WriteError on unexpected exception",
          store.Contains("public static bool Save(Library lib)") &&
          store.Contains("if (!_savingEnabled) return false;") &&
          store.Contains("if (!RecoverFromSerializeFailure(lib, ex, repairs, out json)) return false;") &&
          store.Contains("WriteError = $\"{ex.GetType().Name}: {ex.Message}\";"));
    Check("pin f10: the subclass forwards to DefSubclassProc (so another hook still sees the messages)",
          hook.Contains("return DefSubclassProc(hWnd, msg, wParam, lParam);") && hook.Contains("SetWindowSubclass(hwnd, _proc,"));
    Check("pin f10: the window hands both messages to SessionEnd.Decide",
          main.Contains("SessionEnd.Decide(message, wParam)") && main.Contains("new SessionEndHook("));
    Check("pin f10: ShutdownBlockReason is created in exactly one place, and only for LibraryStore.WriteInFlight",
          hook.Split("ShutdownBlockReasonCreate(").Length == 3 /* declaration + one call */ && !main.Contains("ShutdownBlockReasonCreate(") &&
          main.Contains("_sessionEnd?.SetBlocked(() => LibraryStore.WriteInFlight)"));
    Check("pin f10: Save hands its snapshot to EnqueueWrite; the in-flight signal is raised before the writer starts and dropped in the writer's finally",
          store.Contains("        EnqueueWrite(json);\n        return true;\n    }") && store.Contains("_writesInFlight = 1;") &&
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
    int ecCommit = endCase.IndexOf("() => CommitRecordingForShutdown(StopReason.SessionEnd, 2000),", StringComparison.Ordinal);
    int ecUnsaved = endCase.IndexOf("() => SessionEnd.NeedsSave(_pendingSinceTs != null, _hasContentChange, Surface.HasUnsavedFlushChange, LibraryStore.WriteError != null),", StringComparison.Ordinal);
    int ecSave = endCase.IndexOf("() => SaveNow(allowNotice: false),", StringComparison.Ordinal);
    int ecFlush = endCase.IndexOf("LibraryStore.Flush);", StringComparison.Ordinal);
    Check("pin f10 (W1, follow-up): WM_ENDSESSION (session ending) hands SessionEnd.Finish the recording commit FIRST, then the unsaved test, the save (with notice suppressed) and the flush (the order and 'whatever the commit does' are SessionEnd.Finish, driven above)",
          endCase.Contains("_sessionEnding = true;") && endCase.Contains("_statusQueue.Clear();") && endCase.Contains("SessionEnd.Finish(") && ecCommit >= 0 && ecUnsaved > ecCommit && ecSave > ecUnsaved && ecFlush > ecSave,
          $"commit {ecCommit}, unsaved {ecUnsaved}, save {ecSave}, flush {ecFlush}");
    Check("pin f10 (W1): ...the recording commit is bounded (2000 ms) and can never throw out of the message handler",
          main.Contains("private void CommitRecordingForShutdown(StopReason reason, int timeoutMs)") && safety.Contains("if (stop.Wait(timeoutMs)) duration = stop.Result;") &&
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
    int c = main.IndexOf("CommitRecordingForShutdown(StopReason.WindowClose, 4000);", StringComparison.Ordinal);
    int s = main.IndexOf("SaveNow(releasing: true, allowNotice: false);", Math.Max(c, 0), StringComparison.Ordinal);
    Check("pin f11: the Closed handler commits the recording BEFORE the close save, in the same handler",
          c > 0 && s > c && !main.Substring(c, s - c).Contains("Closed +="), $"commit at {c}, save at {s}");
    Check("pin f11: the stop is bounded and runs off the UI thread (a take that did not stop in time is decided by its file, driven above)",
          main.Contains("try { _rec.StopForShutdown(reason, timeoutMs); }") && safety.Contains("if (stop.Wait(timeoutMs)) duration = stop.Result;") &&
          safety.Contains("{ get; init; } = f => Task.Run(f);"));
    // fix round (item 3): the four call sites of the commit. Each is the ONLY one of its kind, so a flipped flag or a lost call changes the count.
    int Count(string hay, string needle) { int n = 0; for (int i = hay.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = hay.IndexOf(needle, i + 1, StringComparison.Ordinal)) n++; return n; }
    Check("pin round 8 (re-aimed: fix round, round 4): the window decides NO take - CommitRecordedTake, TakeCommit.Apply and HasAudioContent are gone from it; the machine hands TakeCommit.Apply its page, file, start tick, the host's HasContent and DeleteFile, atSessionEnd (false for every stop, true only for the shutdown's commit) and finishFailed (from the platform stop's OWN report; false for the shutdown, whose verdict already judged it), each in exactly one place",
          Count(main, "CommitRecordedTake") == 0 && Count(main, "TakeCommit.Apply(") == 0 && Count(main, "HasAudioContent") == 0 && Count(main, "_takes") == 0 && Count(main, "TakeBook") == 0 &&
          Count(safety, "done = TakeCommit.Apply(t.Page, t.Path, t.StartTicks, _host.HasContent, _host.DeleteFile, atSessionEnd, finishFailed);") == 1 &&
          Count(safety, "DecideLocked(t, result.Duration, finishFailed: !result.Report.Finalised, problem: result.Report.Problem, atSessionEnd: false);") == 1 &&
          Count(safety, "DecideLocked(t, verdict.Duration, finishFailed: false, problem: null, atSessionEnd: true);") == 1 && Count(safety, "DecideLocked(") == 4 /* 3 calls (the stop's tail, the shutdown's commit, a shutdown that threw) + the declaration */ &&
          Count(safety, "if (t.ShutdownOwned != 0) return;   // a close or a session end decides this take, once, on this same stop") == 1 && Count(safety, "t.ShutdownOwned = 1;") == 1 &&
          Count(safety, "TakeCommit.Apply(") == 1);
    Check("pin round 4 (re-aimed in round 8): a take is written into the library when it is kept off - in exactly three places in the machine (a KeptOff decision, the shutdown's keptOff callback, a start abandoned at a shutdown), all through the host's KeepOff, which is the window's KeepTakeOffPage: KeptOffNotice.Keep once and the save scheduled; the launch says it through KeptOffNotice.AnnounceAsync, once, with a SAVE at the dismissal and the trash handed in",
          Count(main, "KeepTakeOffPage(") == 1 /* the declaration: the host wiring is a method group */ && Count(main, "KeepOff = KeepTakeOffPage,") == 1 &&
          Count(safety, "_host.KeepOff(t.Page, t.Path)") == 3 && Count(safety, "keptOff: () => { lock (_lock) { t.KeptOffRecorded = 1; _host.KeepOff(t.Page, t.Path); } });") == 1 &&
          Count(main, "KeptOffNotice.Keep(") == 1 && Count(main, "if (KeptOffNotice.Keep(_library, page.Id, path)) ScheduleSave();") == 1 &&
          Count(main, "KeptOffNotice.AnnounceAsync(") == 1 && Count(main, "text => TryShowNoticeDialogAsync(KeptOffNotice.Title, text), () => { ScheduleSave(); SaveNow(); }, WaitBeforeNoticeRetryAsync, atLaunch,") == 1 &&
          Count(main, "() => LibraryStore.Trash.Items.ToList());") == 1 && Count(main, "ShowLoadNoticesAsync(") == 2 /* 1 call + the declaration */ && Count(main, "TakeCommitKind") == 0);
    Check("pin round 4: the decision code calls the record writer exactly where the rulings put it (RecordingShutdown.Judge once, before the take is forgotten; TakeCommit.Apply keeps a KeptOff take off only for a failed finish onto a page with a good recording; the scan notes once; Load prunes once)",
          Count(safety, "if (keptOff != null) Safe(keptOff);") == 1 &&
          Count(safety, "if (finishFailed && GoodRecording(page, path, hasContent) is { } good)") == 1 &&
          Count(safety, "KeptOffNotice.Note(lib, page.Id, newer.Path)") == 1 && Count(safety, "KeptOffNotice.Prune(lib, audioDir)") == 1 &&
          Count(safety, "MarkShown(lib, plan);") == 1 && Count(safety, "foreach (var t in plan.Entries) t.Announced = true;") == 1 &&
          Count(safety, "if (t == null || t.Announced) continue;") == 1 && Count(safety, "list.RemoveAll(t => IsGone(t, audioDir));") == 1 &&
          Count(safety, "if (list.Count == 0) lib.KeptOffTakes = null;") == 1);
    Check("pin fix round (re-aimed in round 8): every decision asks the host's HasContent, which is AudioRecorder.HasAudioContent unless the harness hands another, and the window hands none",
          Count(safety, "public Func<string, bool> HasContent { get; init; } = AudioRecorder.HasAudioContent;") == 1 && Count(main, "HasContent") == 0 &&
          Count(safety, "takeHasContent: () => _host.HasContent(t.Path),") == 1);
    Check("pin round 3 (re-aimed in round 8; owner ruling 2026-10-25, item 1 and K38): the machine's shutdown hands RecordingShutdown.Run the page's existing recording, the recorder's own MarkStoppedAtShutdown and the forget of a left take, each exactly once, and nothing in the window marks the recorder stopped; the decision calls each exactly once",
          Count(safety, "pageRecording: () => TakeCommit.GoodRecording(t.Page, t.Path, _host.HasContent) is { } earlier ? System.IO.Path.GetFileName(earlier) : null,") == 1 &&
          Count(safety, "markRecorderStopped: () => _device.MarkStoppedAtShutdown(),") == 1 && Count(safety, "forgetTake: () => { lock (_lock) DecideLeftLocked(t); },") == 1 &&
          Count(main, "MarkStoppedAtShutdown(") == 0 && Count(safety, "MarkStoppedAtShutdown(") == 1 &&
          Count(safety, "Safe(markRecorderStopped);") == 1 && Count(safety, "if (verdict.Action == ShutdownTakeAction.Leave) Safe(forgetTake);") == 1 &&
          Count(safety, "if (finishFailed)") == 1 && Count(safety, "failure != null || !finalised, takeName") == 1);
    Check("pin round 3 (item 3, re-aimed in round 8): the tick a take is saved with is assigned in exactly one place, from the recorder's own start tick, read only once the start has ended; it is the one TakeCommit.Apply saves and the one Render hands the surface as the live tick",
          Count(safety, "t.StartTicks = _device.RecordingStartTicks;") == 1 && Count(safety, "done = TakeCommit.Apply(t.Page, t.Path, t.StartTicks,") == 1 &&
          Count(main, "Surface.RecordingStartTicks = view.SurfaceTicks(_playbackTicks);") == 1 && Count(main, "Surface.RecordingStartTicks") == 1 &&
          Count(safety, "return new TakeView(t.Phase, on, t.DeviceRunning, t.DeviceRunning ? t.StartTicks : null, elapsed, _status, _statusSerial);") == 1);
    // ROUND 5 (OWNER RULINGS 2026-11-04). Pins and counts catch deletion, gross edits and some added calls; the owner's screen run is the wiring gate.
    Check("pin round 5 (K61): the window's dialog reports whether it OPENED (true only after ShowAsync returned, false on any failure), the kept-off notice is retried by a wait that stops when the window closes, and the backup notice alone keeps the status-line fallback",
          Count(main, "private async Task<bool> TryShowNoticeDialogAsync(string title, string notice)") == 1 && Count(main, "TryShowNoticeDialogAsync(") == 3 /* declaration + backup notice + kept-off notice */ &&
          Count(main, "await dlg.ShowAsync();\n            return !_windowClosing;\n        }\n        catch { return false; }") == 1 && Count(main, "catch { return false; }") == 4 /* TryShowNoticeDialogAsync + RunEmptyBoxSweep + Clipboard + FocusManager */ &&
          Count(main, "if (!await TryShowNoticeDialogAsync(title, notice)) { try { ShowProblem(notice.Split('\\n')[0]); } catch { } }") == 1 &&
          Count(main, "private async Task<bool> WaitBeforeNoticeRetryAsync()") == 1 && Count(main, "WaitBeforeNoticeRetryAsync") == 2 /* declaration + the one use */ &&
          Count(main, "_windowClosing = true;") == 2 && Count(main, "if (_windowClosing) return false;") == 1 && Count(main, "return !_windowClosing;") == 2 /* the wait + (round 7) the dialog */);
    Check("pin round 5 (K61): the notice is marked said in exactly one place, after the dialog reported that it opened; a failed or thrown dialog marks nothing",
          Count(safety, "MarkShown(lib, plan);") == 1 && safety.Contains("if (shown)\n            {\n                MarkShown(lib, plan);\n                try { changed?.Invoke(); } catch { }\n                return true;\n            }") &&
          Count(safety, "try { shown = await show(plan.Text); } catch { shown = false; }") == 1 && Count(safety, "try { again = waitToRetry != null && await waitToRetry(); } catch { again = false; }") == 1);
    // ROUND 8 (OWNER RULING 2026-11-10: ONE per-take state machine; OWNER RULING 2026-11-11). Pins and counts catch deletion, gross edits and some added calls; the owner's screen run is the wiring gate.
    Check("pin round 8 (the machine is the one owner): the window keeps no flag, no take book and no recorder test of its own - it never reads the recorder's IsRecording, never writes the Record button, the dot or the live ink tick outside RenderRecorder, and the recorder is touched only by the timer's tick",
          Count(main, "_takes") == 0 && Count(main, "TakeBook") == 0 && Count(main, "_audioRecorder.IsRecording") == 0 && Count(main, "_audioRecorder.") == 1 /* ElapsedChanged */ &&
          Count(main, "_recordingPage") == 0 && Count(main, "_recordingPath") == 0 && Count(main, "_recordingStartTicks") == 0 &&
          Count(main, "AudioRecordBtn.IsChecked") == 1 && Count(main, "RecordDot.Fill") == 1 && Count(main, "Surface.RecordingStartTicks") == 1 &&
          Count(main, "AudioRecordBtn.IsChecked = view.ButtonOn;") == 1 && Count(main, "RecordDot.Fill = new SolidColorBrush(view.DotRecording ? Colors.DarkRed : Colors.Red);") == 1 &&
          Count(main, "_audioRecorder.ElapsedChanged += _ => { DispatcherQueue.TryEnqueue(() => _rec.OnTick()); };") == 1);
    Check("pin round 8 (the entry points): the Record button, the dial and the Quill dropdown reach the machine through ONE handler (the toggle's own state is ignored), a page switch asks the ONE stop, a close and a session end ask the shutdown stop, a delete asks the delete stop - and the window requests no stop of its own",
          Count(main, "try { await _rec.Press(_curPage); }") == 1 && Count(main, "_rec.Press(") == 1 && Count(main, "var stop = _rec.PageVisit(_curPage);") == 1 && Count(main, "_rec.PageVisit(") == 1 &&
          Count(main, "try { _rec.StopForShutdown(reason, timeoutMs); }") == 1 && Count(main, "_rec.StopForShutdown(") == 1 && Count(main, "_rec.RequestStop(") == 0 &&
          Count(main, "CommitRecordingForShutdown(StopReason.WindowClose, 4000);") == 1 && Count(main, "() => CommitRecordingForShutdown(StopReason.SessionEnd, 2000),") == 1 && Count(main, "CommitRecordingForShutdown(") == 3 /* 2 calls + the declaration */ &&
          Count(main, "var run = await _rec.RunDeleteAsync(within, 8000, () =>") == 1 && Count(main, "_rec.RunDeleteAsync(") == 1 && Count(main, "StopForDeleteAsync") == 0 &&
          Count(main, "AudioRecordBtn.IsChecked = !(AudioRecordBtn.IsChecked == true);") == 0 && Count(main, "RecordingActive = () => _rec.View.ButtonOn,") == 1);
    // ROUND 9 (round 8 review M1, m1; reviewer mutants w19, w20, w21 and their three siblings). THE STRUCTURE CHECK OF THE ONE DELETE ROAD: it fails if any
    // LibraryStore.Delete* call exists in the window outside MainWindow.DeleteThroughRecorderAsync, whatever its order. The road's own order (pending, stop
    // and decide, THEN the move, release) is the machine's RunDeleteAsync, which the behaviour checks (MachineChecks.DeleteRoad, the F4a section) drive.
    {
        const string roadSig = "private async Task DeleteThroughRecorderAsync(object item, Action whenTrashed)";
        int roadAt = main.IndexOf(roadSig, StringComparison.Ordinal);
        int roadEnd = roadAt < 0 ? -1 : main.IndexOf("\n    }\n", roadAt, StringComparison.Ordinal);
        string road = roadAt >= 0 && roadEnd > roadAt ? main.Substring(roadAt, roadEnd - roadAt) : "";
        string outside = road.Length == 0 ? main : main.Remove(roadAt, road.Length);
        int storeDeletes = System.Text.RegularExpressions.Regex.Matches(main, @"LibraryStore\s*\.\s*Delete\w*\s*\(").Count;
        int deletesOutside = System.Text.RegularExpressions.Regex.Matches(outside, @"LibraryStore\s*\.\s*Delete\w*\s*\(|\bDelete(Page|Section|Notebook)\s*\(").Count;
        Check("structure round 9 (review M1; OWNER RULING 2026-11-10 item 1): NO call of LibraryStore.DeletePage / DeleteSection / DeleteNotebook (or of anything named so) exists in the window outside the one road DeleteThroughRecorderAsync - the road holds exactly the three, one per kind",
              road.Length > 0 && deletesOutside == 0 && storeDeletes == 3 && Count(road, "LibraryStore.DeleteNotebook(_library, nb)") == 1 && Count(road, "LibraryStore.DeleteSection(_library, owner, sec)") == 1 &&
              Count(road, "LibraryStore.DeletePage(_library, owner, parent, pg)") == 1, $"{storeDeletes} LibraryStore.Delete* calls in the window, {deletesOutside} outside the road");
        Check("structure round 9 (review M1, m1): all six delete commands take the road (four call lines: the tree's one for a page, a section and a notebook; the gallery's page, section and notebook), the road asks the machine ONCE and hands it ONE callback - the move, then the command's own tail - and the round-8 helper is gone",
              Count(main, "await DeleteThroughRecorderAsync(") == 4 && Count(main, "DeleteThroughRecorderAsync(") == 5 /* 4 calls + the declaration */ &&
              Count(main, "await DeleteThroughRecorderAsync(content, () =>") == 1 && Count(main, "await DeleteThroughRecorderAsync(nb, () =>") == 1 &&
              Count(main, "await DeleteThroughRecorderAsync(s0, () =>") == 1 && Count(main, "await DeleteThroughRecorderAsync(pg, () =>") == 1 &&
              Count(road, "var run = await _rec.RunDeleteAsync(within, 8000, () =>\n        {\n            if (!move()) { ReportDeleteFailed(name); return false; }\n            whenTrashed();\n            return true;\n        });") == 1 &&
              Count(road, "move()") == 1 && Count(road, "whenTrashed()") == 1 && Count(main, "StopRecordingBeforeDeleteAsync") == 0);
    }
    Check("pin round 9 (review m6, reviewer mutant rv_w22): the dial's record cell calls the SAME handler as the Record button - AudioRecord_Click, right after it has brought the recording panel up - and the button's XAML names that handler",
          Count(main, "                    RecordMenu_Toggle(this, new RoutedEventArgs());\n                }\n                AudioRecord_Click(this, new RoutedEventArgs());\n            },\n            RecordingActive = () => _rec.View.ButtonOn,") == 1 &&
          Count(main, "AudioRecord_Click(") == 2 /* the dial's call + the declaration */ && Count(xaml, "x:Name=\"AudioRecordBtn\" Click=\"AudioRecord_Click\"") == 1);
    Check("pin round 9 (review m4, PIN-ONLY: the real platform start cannot run headless): the start looks at its file a SECOND time after the microphone was opened and before the platform is handed the file, releases the capture and refuses with TakeFileOccupiedException; the first look refuses with the same type; the window's PathFor hands the machine's in-use test to the name picker",
          Count(audioRec, "        if (HasAudioContent(filePath))\n        {\n            try { Cleanup(); } catch { }\n            throw new TakeFileOccupiedException();\n        }") == 1 &&
          Count(audioRec, "throw new TakeFileOccupiedException();") == 2 && Count(audioRec, "A recording already exists at this path. Record to a new file instead.") == 1 &&
          audioRec.IndexOf("await _mediaCapture.InitializeAsync(settings)", StringComparison.Ordinal) < audioRec.IndexOf("        if (HasAudioContent(filePath))\n        {\n            try { Cleanup(); } catch { }", StringComparison.Ordinal) &&
          audioRec.IndexOf("        if (HasAudioContent(filePath))\n        {\n            try { Cleanup(); } catch { }", StringComparison.Ordinal) < audioRec.IndexOf("var file = await StorageFile.GetFileFromPathAsync(filePath)", StringComparison.Ordinal) &&
          Count(main, ": Quill.Services.AudioRecorder.NextTakePath(dir, page.Id, inUse);") == 1 && Count(main, "NextTakePath(") == 1 && Count(main, "PathFor = (page, inUse) =>") == 1 &&
          Count(main, "return PageAudio.Of(page).Count > 0\n                    ? Quill.Services.AudioRecorder.NextPartPath(dir, page.Id, DateTime.Now, inUse)") == 1 && Count(main, "NextPartPath(") == 1 /* 77: a part that continues */);
    // ROUND 10 (the round 9 review MINOR 1, 8, 13; OWNER RULING 2026-11-19, locked notebooks "ask everywhere"). The unlock question is the window's own UI and
    // cannot run headless: this is a STRUCTURE check (text), the owner's screen run is the wiring gate. Every delete asks BEFORE its confirmation and so BEFORE
    // the road stops a recording; every "Move to..." out of a notebook asks before it offers the destinations; the prompt is the one the app already has.
    {
        string Seg(string from, string to) { int a = main.IndexOf(from, StringComparison.Ordinal); if (a < 0) return ""; int z = main.IndexOf(to, a + from.Length, StringComparison.Ordinal); return z < 0 ? "" : main.Substring(a, z - a); }
        bool AskBefore(string seg, string ask, string then) { int i = seg.IndexOf(ask, StringComparison.Ordinal), j = seg.IndexOf(then, StringComparison.Ordinal); return seg.Length > 0 && Count(seg, ask) == 1 && i >= 0 && j > i; }
        var treeDel = Seg("private async void DeleteItem_Click(object sender, RoutedEventArgs e)", "// Order notebooks / sections / pages by creation date.");
        var galSec = Seg("delSec.Click += async (_, _) =>", "secFly.Items.Add(delSec);");
        var galPg = Seg("del.Click += async (_, _) =>", "fly.Items.Add(del);");
        var galNb = Seg("delItem.Click += async (_, _) =>", "fly.Items.Add(delItem);");
        var mvSec = Seg("private async void MoveTo_Click(object sender, RoutedEventArgs e)", "else if (content is NotePage pg)");
        var mvPg = Seg("else if (content is NotePage pg)", "Select a section or a page to move it elsewhere.");
        Check("structure round 10 (OWNER RULING 2026-11-19; round 9 review MINOR 13): all six delete commands ask to unlock the notebook that holds the item BEFORE they confirm (and so before the road stops a recording): the tree's Delete (one handler for a page, a section and a notebook), the gallery's Delete page, Delete section and Delete notebook",
              AskBefore(treeDel, "EnsureItemUnlockedAsync(content)", "ConfirmAsync(") && AskBefore(galSec, "EnsureItemUnlockedAsync(s0)", "ConfirmAsync(") &&
              AskBefore(galPg, "EnsureItemUnlockedAsync(pg)", "ConfirmAsync(") && AskBefore(galNb, "EnsureUnlockedAsync(nb)", "ConfirmAsync(") &&
              Count(treeDel, "await DeleteThroughRecorderAsync(content") == 1 && Count(galSec, "await DeleteThroughRecorderAsync(s0") == 1 && Count(galPg, "await DeleteThroughRecorderAsync(pg") == 1 && Count(galNb, "await DeleteThroughRecorderAsync(nb") == 1);
        Check("structure round 10 (OWNER RULING 2026-11-19): \"Move to...\" a section out of its notebook and a page out of its section's notebook ask to unlock that notebook before the destinations are offered",
              AskBefore(mvSec, "EnsureUnlockedAsync(owner)", "PickFromAsync(\"Move section to notebook\"") && AskBefore(mvPg, "EnsureUnlockedAsync(curNb)", "PickFromAsync(\"Move page to section\""));
        Check("structure round 10 (OWNER RULING 2026-11-19): the ask reuses the app's one unlock prompt - the helper finds the owner with ItemScope.OwnerNow and calls EnsureUnlockedAsync, whose prompt text is the old one (no new wording)",
              Count(main, "private async Task<bool> EnsureItemUnlockedAsync(object item)") == 1 && Count(main, "ItemScope.OwnerNow(_library, item)") == 1 && Count(main, "private async Task<bool> EnsureUnlockedAsync(Notebook nb)") == 1 &&
              Count(main, "PromptPasswordAsync($\"\u201C{nb.Name}\u201D is locked\")") == 1 && Count(main, "PromptPasswordAsync(") == 4 /* the declaration + lock, unlock, ask */);
        Check("structure round 10 (round 9 review MINOR 1, 3, 8): the window reopens the player through TakeMachine.ReopensPlayerAfter (no reason test of its own), and the road takes the pages a delete moves from ItemScope.Within",
              Count(main, "if (TakeMachine.ReopensPlayerAfter(take.Reason, take.Page, _curPage))") == 1 && Count(main, "TakeMachine.ReopensPlayerAfter(") == 1 && Count(main, "take.Reason is StopReason") == 0 &&
              Count(main, "var within = ItemScope.Within(item);") == 1 && Count(main, "ItemScope.Within(") == 1 && Count(main, "!_library.Notebooks.Contains(nb) || LibraryStore.DeleteNotebook(_library, nb)") == 1);
    }
    // ROUND 6 (review major K74). Pins and counts catch deletion, gross edits and some added calls; the owner's screen run is the wiring gate.
    Check("pin round 8 (OWNER RULING 2026-11-11; second audit F4): the three export loops (PDF/SVG/HTML, section PNGs, Markdown) each hold a programmatic-visit scope BEFORE their first visit and until after their visit back (a using declaration in the method, so it ends after the finally), and no other code holds one; every SwitchToPage caller is classified (the 23 mentions are the declaration, 3 programmatic loops with 6 calls, and user navigations - listed in 62.20)",
          Count(main, "using var visits = _rec.BeginProgrammaticVisits();") == 3 && Count(main, "_rec.BeginProgrammaticVisits()") == 3 &&
          Count(main, "using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording\n        _suppressPageFade = true;") == 3 &&
          Count(main, "SwitchToPage(") == 0 && Count(main, "SwitchToPageInternal(") == 17 && Count(main, "SwitchToPageUserAsync(") == 8 && Count(main, "SwitchToPageInternal(keep.Item1, keep.Item2, keep.Item3);") == 2 && Count(main, "SwitchToPageInternal(keepNb, keepSec, keepPage);") == 1 &&
          Count(main, "_suppressPageFade = true;") == 3);
    Check("pin round 8 (the machine's guards, by text: behaviour is what the table and the controls drive): the first stop request wins and joins every later one, a take is decided once and the machine decides from exactly three places, the platform stop is begun in exactly three places behind a lock and a null test, a start is handled once, a begin is refused while a stop is requested or an export holds a scope",
          Count(safety, "if (t.StopRequested) return;") == 1 && Count(safety, "if (!t.TryDecide()) return;") == 2 && Count(safety, "System.Threading.Interlocked.Exchange(ref _decided, 1) == 0") == 1 &&
          Count(safety, "BeginPlatformStopLocked(") == 4 /* 3 calls + the declaration */ && Count(safety, "if (t.PlatformStop == null) BeginPlatformStopLocked(t);") == 1 &&
          Count(safety, "if (System.Threading.Interlocked.Exchange(ref t.StartHandled, 1) != 0) return;") == 1 &&
          Count(safety, "if (t.StopRequested || t.Phase == TakePhase.Stopping)") == 1 && Count(safety, "if (_visitScopes > 0)") == 2 && Count(safety, "_host.RunOffUi(") == 1 &&
          Count(safety, "if (t.Decided) return new ShutdownTakeVerdict(ShutdownTakeAction.None, TimeSpan.Zero, true);") == 1 && Count(safety, "if (!t.OccupiedBefore) DiscardFailedStartFile(t.Path);") == 1);
    // ROUND 7 (review major K75, OWNER RULING 2026-11-10, review minors m2 and m4). Pins and counts catch deletion, gross edits and some added calls; the owner's screen run is the wiring gate.
    Check("pin round 8 (OWNER RULING 2026-11-10 stop wins; audit F2, F3): a stop requested while the take is starting is remembered and the take stops the moment it has started (a start that has ended with a stop requested begins the platform stop before it says anything or renders 'recording'), and a shutdown waits for the start and stops it",
          Count(safety, "if (t.StopRequested) { BeginPlatformStopLocked(t); return; }   // STOP WINS: the second it caught is settled like any short recording") == 1 &&
          safety.IndexOf("if (t.StopRequested) { BeginPlatformStopLocked(t); return; }", StringComparison.Ordinal) < safety.IndexOf("? _host.Word(TakeWords.Continuing)", StringComparison.Ordinal) &&
          Count(safety, "ended = t.DeviceStart!.Wait(Math.Max(0, timeoutMs));") == 1 && Count(safety, "if (!ended) return AbandonStart(t);") == 1);
    Check("pin round 8 (one start at a time; second audit F11; audit F9, F13): the machine begins a take only when it is Idle, no stop is requested and no export holds a scope (a Record press says so otherwise), two takes never share a file, a failed start never touches a file that held audio before it began, and the recorder starts a take only through the machine (no busy flag of its own)",
          Count(safety, "var t = new RecordingTake(page, path, 0) { OccupiedBefore = SafeHasContent(path) };") == 1 && Count(machine, "_current = t;") == 1 && Count(machine, "_current = null;") == 2 &&
          Count(safety, "Say(BusyStatus);") == 1 && Count(safety, "Say(ExportBusyStatus);") == 1 && Count(audioRec, "_starting = ") == 0 && Count(audioRec, "bool _starting") == 0 && Count(audioRec, "StartGuardedAsync") == 0 &&
          Count(audioRec, "public Task StartRecordingAsync(string filePath) => StartCoreAsync(filePath);") == 1 && Count(main, "StartRecordingAsync(") == 0);
    Check("pin round 8 (audit F9, F12, F5; OWNER RULING 2026-11-10 item 2): the file lookup of a start is INSIDE the try that releases the capture, the platform stop runs off the UI thread, the recorder subscribes to MediaCapture.Failed and RecordLimitationExceeded for ITS capture's generation, and the machine subscribes to the recorder's DeviceLost once",
          Count(audioRec, "try\n        {\n            var file = await StorageFile.GetFileFromPathAsync(filePath).AsTask().ConfigureAwait(false);") == 1 && Count(audioRec, "try { Cleanup(); } catch { }\n            throw;") == 1 &&
          Count(audioRec, "capture.Failed += (_, e) => RaiseDeviceLost(generation, e.Message);") == 1 && Count(audioRec, "capture.RecordLimitationExceeded += _ => RaiseDeviceLost(generation, \"the recording limit was exceeded\");") == 1 &&
          Count(audioRec, "if (!ReferenceEquals(System.Threading.Volatile.Read(ref _liveGeneration), generation)) return;") == 1 && Count(safety, "_device.DeviceLost += OnDeviceLost;") == 1 &&
          Count(safety, "public Func<Func<Task<PlatformStopResult>>, Task<PlatformStopResult>> RunOffUi { get; init; } = f => Task.Run(f);") == 1);
    Check("pin round 8 (audit F8 and the second audit's F6): the player's open takes a number and an older open that finds a newer one (or a Close) throws instead of touching the player; the page-switch tail carries an epoch and checks it after every await; an open that was overtaken ends the tail",
          Count(audioPlayer, "int epoch = ++_openEpoch;") == 2 /* one file; several parts (77.2) */ && Count(audioPlayer, "if (epoch != _openEpoch || !ReferenceEquals(_mediaPlayer, player)) throw new OperationCanceledException();") == 1 &&
          Count(audioPlayer, "if (epoch != _openEpoch) throw new OperationCanceledException();") == 1 &&
          Count(main, "int epoch = ++_audioSyncEpoch;") == 1 && Count(main, "if (epoch != _audioSyncEpoch) return;") == 3 && Count(main, "catch (OperationCanceledException) { return; }") == 1 &&
          Count(main, "if (_rec.VisitLeavesTake(_curPage)) return;") == 1 && Count(main, "_rec.ProgrammaticVisit") == 0);
    Check("pin round 7 (review minor m2; PIN-ONLY, the owner's screen step 4 / 20(n) gates the ordering; round 8, second audit F12: the session end too): a dialog that ShowAsync ended because the window CLOSED, or because the Windows session ended, is not dismissed - TryShowNoticeDialogAsync answers !_windowClosing after ShowAsync, and _windowClosing is set first thing in the Closed handler (before the recording commit and the save) and first thing in the session-end case (before SessionEnd.Finish)",
          Count(main, "await dlg.ShowAsync();\n            return !_windowClosing;") == 1 && Count(main, "private bool _windowClosing;") == 1 &&
          Count(main, "_windowClosing = true;\n            _closingOrSessionEnd = true;\n            _statusQueue.Clear();\n            _statusTimer.Stop();\n            CaptureWindowPlacement();\n            CommitRecordingForShutdown(StopReason.WindowClose, 4000);") == 1 &&
          Count(main, "_windowClosing = true;   // round 8 (Argon F12): a notice dialog the session end tears down is not dismissed\n                    SessionEnd.Finish(") == 1 && Count(main, "_windowClosing = true;") == 2);
    Check("pin round 7 (review minor m4): the one place a file name goes under the audio folder is the seam KeptOffNotice.CombineForTest (Resolve and IsGone, once each), it is Path.Combine by default, and the app never assigns it",
          Count(safety, "CombineForTest(audioDir ?? \"\", name)") == 2 && Count(safety, "internal static Func<string, string, string> CombineForTest = System.IO.Path.Combine;") == 1 &&
          Count(safety, "CombineForTest") == 3 /* the declaration + its two uses */ && Count(main, "CombineForTest") == 0);
    Check("pin round 6 (OWNER ANSWERS 2026-11-08): the window hands the notice the takes of THIS launch, taken before its first await, and the notice lists only them (items 2 and 3: 'said' is set in the one place, after the dialog was dismissed)",
          Count(main, "var atLaunch = KeptOffNotice.TakesAtLaunch(_library);") == 1 && Count(main, "KeptOffNotice.TakesAtLaunch(") == 1 &&
          main.IndexOf("var atLaunch = KeptOffNotice.TakesAtLaunch(_library);", StringComparison.Ordinal) < main.IndexOf("if (backupNotice != null) await ShowLoadNoticeAsync(backupNotice);", StringComparison.Ordinal) &&
          Count(safety, "if (launchTakes != null && !launchTakes.Contains(t)) continue;") == 1 && Count(safety, "launchTakes ??= TakesAtLaunch(lib);") == 1 &&
          Count(safety, "try { plan = Prepare(lib, audioDir, launchTakes, trashed?.Invoke()); } catch { return false; }") == 1);
    Check("pin round 5 (K62, re-aimed in round 8): a take is decided once (an Interlocked exchange), a take that is no longer the machine's own is never decided by a late stop (the first decision wins; a later one finds it decided), and the one take the machine owns is cleared only by the take itself",
          Count(safety, "System.Threading.Interlocked.Exchange(ref _decided, 1) == 0") == 1 && Count(safety, "public bool TryDecide() => System.Threading.Interlocked.Exchange(ref _decided, 1) == 0;") == 1 &&
          Count(safety, "if (ReferenceEquals(_current, t)) _current = null;") == 2);
    Check("pin round 5 (items 3 and 6, re-aimed in round 6): a record is gone only when it is found nowhere, the folder it was kept in can be seen, AND the file is CONFIRMED missing at its recorded path and in the audio folder (the system says 'no such file', not 'cannot tell'); File.Exists / Directory.Exists are never wrapped in a catch that claims 'cannot tell'",
          Count(safety, "private static bool Exists(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);") == 1 &&
          Count(safety, "return !string.IsNullOrEmpty(dir) && Directory.Exists(dir);") == 1 && Count(safety, "if (Resolve(t, audioDir) != null) return false;") == 1 &&
          Count(safety, "if (!FolderThere(t.File)) return false;") == 1 && Count(safety, "if (StateOf(t.File) != FileState.Missing) return false;") == 1 &&
          Count(safety, "return StateOf(candidate) == FileState.Missing;") == 1 && Count(safety, "return (File.GetAttributes(path) & FileAttributes.Directory) != 0 ? FileState.Missing : FileState.Present;") == 1 &&
          Count(safety, "catch (FileNotFoundException) { return FileState.Missing; }") == 1 && Count(safety, "catch (DirectoryNotFoundException) { return FileState.Missing; }") == 1 && Count(safety, "catch { return FileState.Unknown; }") == 1 &&
          Count(safety, "if (Exists(t.File)) return t.File;") == 1 && !safety.Contains("catch { return true; }   // cannot tell"));
    Check("pin round 5 (item 4): every class serialised into library.json (and trash.json) keeps unknown fields through the one base class; StrokePoint and CanvasPoint are deliberately not among them",
          Count(models, "[JsonExtensionData]") == 1 && Count(models, "public Dictionary<string, JsonElement>? ExtensionData { get; set; }") == 1 && Count(models, " : KeepsUnknownFields") == 19 /* + AudioPart (77) */ &&
          Count(layerModels, "public class Layer : Quill.Models.KeepsUnknownFields") == 1 && Count(models, "ExtensionData = CopyExtensionData()") == 3 &&
          Count(models, "public class StrokePoint\n") == 1 && Count(models, "public struct CanvasPoint") == 1);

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
          main.Contains("() => Surface.FlushTexts(releasing),\n            () => saved = LibraryStore.Save(_library),") &&
          main.Contains("() => Surface.FlushTexts(releasing),\n            ex => LibraryStore.LogProblemOnce(") &&
          main.Contains("() => Surface.FlushTexts(),\n                () => LibraryStore.SetDataFolder(f, _library),"));
    Check("pin 20.10 (round 2): InkSurface.cs has no direct FlushTexts calls outside FlushTextsGuarded",
          CountOccurrences(ink, "FlushTexts(") == 4 &&
          ink.Contains("public void FlushTexts() => FlushTexts(releasing: false);") &&
          ink.Contains("public void FlushTexts(bool releasing)") &&
          ink.Contains("() => FlushTexts(releasing),"));
    Check("pin 20.10 (round 4a / R3_A09-A17): InkSurface.cs uses exact negated ShouldProceed + return guards with stopOnFail: true on every in-page mutating caller (including DeleteCutTarget, FlushAndDisarmTexts, Undo/Redo/Fill/Border callbacks, divider double-tap, table layout drags, padlock toggles, and InsertImage/UpdateEquationImage), BuildVectorPageAsync, RebuildTextLayer, and TryFlushForExport, leaving exactly 5 bare FlushTextsGuarded() calls",
          CountOccurrences(ink, "FlushTextsGuarded(") == 42 &&
          CountOccurrences(ink, "private bool FlushTextsGuarded(bool releasing = false, bool notify = true, bool stopOnFail = false)") == 1 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) { LastCutStoppedByFlush = true; return false; }") == 1 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;") == 14 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;") == 5 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return true;") == 1 &&
          CountOccurrences(ink, "if (_activeShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return true;") == 2 &&
          CountOccurrences(ink, "if (hitShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return true;") == 1 &&
          CountOccurrences(ink, "if (_activeShape.Kind == ShapeKind.Table && !TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))\n") == 2 &&
          CountOccurrences(ink, "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(releasing: true, stopOnFail: true))) return false;") == 1 &&
          CountOccurrences(ink, "() => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))") == 4 &&
          CountOccurrences(ink, "if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return;") == 2 &&
          CountOccurrences(ink, "if (!TableOps.SetSelectedCellsFill(() => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)),") == 1 &&
          CountOccurrences(ink, "if (!TableOps.SetSelectedCellsBorder(() => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)),") == 1 &&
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
          CountOccurrences(main, "SwitchToPageUserAsync(") == 8 &&
          CountOccurrences(main, "GateLeaveCurrentPageAsync(") == 9 &&
          CountOccurrences(main, "ConfirmLeaveForDeleteAsync(") == 7 &&
          CountOccurrences(main, "SwitchToPageInternal(") == 17 &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(nb)) return;\n                break;") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(sec)) return;\n                break;") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(pg)) return;\n                break;") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(nb)) return;\n            await DeleteThroughRecorderAsync(nb, () =>") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(s0)) return;\n                await DeleteThroughRecorderAsync(s0, () =>") &&
          main.Contains("if (!await ConfirmLeaveForDeleteAsync(pg)) return;\n            await DeleteThroughRecorderAsync(pg, () =>") &&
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
    // 76.9: the window's other files. A road that leaves, deletes or purges a page there would escape every count above.
    foreach (var part in new[] { "MainWindow.Gallery.cs", "MainWindow.TopRow.cs" })
    {
        string more = Src("src", "Quill", part);
        Check($"structure 76.9: {part} opens, moves and deletes nothing by itself - no page switch, no gate, no store delete or purge, no notebook, section or page list changed; the last pages opened are the same cards as a notebook's (MakePageChip), so they leave the page by the same road",
              more.Length > 0 && CountOccurrences(more, "SwitchToPage") == 0 && CountOccurrences(more, "GateLeaveCurrentPageAsync(") == 0 && CountOccurrences(more, "LibraryStore.Delete") == 0 &&
              CountOccurrences(more, "LibraryStore.Purge") == 0 && CountOccurrences(more, "DeleteThroughRecorderAsync(") == 0 && CountOccurrences(more, ".Pages.Remove") == 0 && CountOccurrences(more, ".Pages.Add(") == 0 &&
              CountOccurrences(more, ".Sections.Remove") == 0 && CountOccurrences(more, ".Sections.Add(") == 0 && CountOccurrences(more, "Notebooks.Remove") == 0 && CountOccurrences(more, "Notebooks.Add(") == 0 &&
              (part != "MainWindow.Gallery.cs" || CountOccurrences(more, "cards.Add(MakePageChip(nb, sec!, pg,") == 1 && CountOccurrences(more, "if (pg == null || nb!.PasswordHash != null) continue;") == 1));
    }
    Check("pin 20.10 (gallery stay): GateLeaveCurrentPageAsync onStay closes the gallery if visible before focusing the unflushable text box, and every gallery leave route goes through GateLeaveCurrentPageAsync",
          main.Contains("onStay: () =>\n            {\n                if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();\n                Surface.FocusUnflushableTextBox();\n            }") &&
          main.Contains("var res = await OpenNotebookAsync(nb);\n            if (res == LeavePageResult.Stay) return;") &&
          main.Contains("var res = await SwitchToPageUserAsync(nb, sec, pg, beforeSwitch: BuildTree);\n            if (res == LeavePageResult.Stay) return;") &&
          main.Contains("var res = await SwitchToPageUserAsync(nb!, sec!, pg, beforeSwitch: BuildTree);\n        if (res == LeavePageResult.Stay) return;") &&
          main.Contains("if (await SwitchToPageUserAsync(hit.Nb, hit.Sec, hit.Page, beforeSwitch: BuildTree) != LeavePageResult.Proceed)") &&
          main.Contains("if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;\n        var pg = NewPage(name);"));
    Check("pin 20.10 (gallery search): SearchResult_Click hides the search flyout and calls CloseGallery() when the gallery is visible on the already-open (Nothing) path and on the Proceed path, the Proceed path before the jump-to-hit code; Stay hides the flyout only",
          main.Contains("== LeavePageDecision.Nothing)\n        {\n            // the page is already open: just put the gallery and the flyout away, no reload\n            SearchBtn.Flyout?.Hide();\n            if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();\n            return;\n        }") &&
          main.Contains("!= LeavePageResult.Proceed)\n        {\n            SearchBtn.Flyout?.Hide();   // Stay: the gallery close already happened in onStay\n            return;\n        }") &&
          main.IndexOf("SearchBtn.Flyout?.Hide();\n        if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();\n\n        // jump to the exact spot", StringComparison.Ordinal) is int jp && jp > 0 &&
          main.IndexOf("// jump to the exact spot the text was found (#46)", StringComparison.Ordinal) > jp);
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
          main.Contains("_playbackTicks = _audioTimeline?.FirstStartTicks;") && Src("src", "Quill", "Services", "AudioTimeline.cs").Contains("if (start != 0) line._spans.Add("));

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
          main.Contains("LoadingErrorTitle.Text = LoadStopVeil.TitleText(veil.Title);") && main.Contains("LoadingErrorHint.Text = LoadStopVeil.HintText(veil.Hint);") &&
          main.Contains("ShowLibraryError(LibraryStore.LoadError ?? \"The library file could not be read.\", LibraryStore.LoadIssue);"));
    Check("pin k4 (round 3): the store's adapter hands the decision its own facts, un-negated",
          store.Contains("folder: kind == LoadIssueKind.FolderNotFound,") && store.Contains("parked: kind == LoadIssueKind.ParkedCopyNewer,") &&
          store.Contains("readError: kind == LoadIssueKind.ReadError || kind == LoadIssueKind.SettingsReadError,") &&
          store.Contains("parkedHasLibrary: ParkedCopyHasLibrary,") && store.Contains("parkedUnreadable: ParkedCopyUnreadable,") &&
          store.Contains("folderStopExists: FolderStopExists,\n        safetyCopy: SafetyCopyPath != null);"));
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
    Check("pin f17 (round 4): the window shows the backup notice in a dialog, first, and then the one-time notice for a kept-off take (two dialogs cannot be open at once)",
          main.Contains("_ = ShowLoadNoticesAsync(LibraryStore.LoadNotice);") && main.Contains("if (backupNotice != null) await ShowLoadNoticeAsync(backupNotice);") &&
          main.Contains("private async Task ShowLoadNoticeAsync(string notice) => await ShowNoticeDialogAsync(\"Quill opened a backup copy\", notice);"));
});

// ---------------------------------------------------------------------------
// ROUND 5 OF THE FOLLOW-UP (OWNER RULINGS 2026-11-04 and the round-4 review). Every section runs the REAL KeptOffNotice, TakeBook,
// TakeCommit, RecordingShutdown, LibraryStore and AudioRecorder; only what Windows does (the dialog, the three platform calls of a
// stop) is faked. The window's own wiring of them is pinned (whole-member pins, text pins) and gated by the screen run.
// ---------------------------------------------------------------------------
Run("round 5 item 1 (review major K61; OWNER RULING 2026-11-04): the kept-off notice is marked said ONLY once its dialog has appeared, and is retried until it can open", () =>
{
    var (root, anchor, data) = Case("r5-k61");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio); WriteSettings(anchor, data);
    (Library lib, NotePage pg, string take) One(string name)
    {
        var p = new NotePage { Name = name };
        var l = Lib("K61-" + name, p);
        string t = Path.Combine(audio, $"{p.Id}-take2.m4a"); File.WriteAllBytes(t, new byte[10]);
        KeptOffNotice.Keep(l, p.Id, t);
        return (l, p, t);
    }

    // a: the dialog cannot open once (another ContentDialog is open), then can: shown on the retry, marked only then, saved once
    var a = One("a");
    int triesA = 0, waitsA = 0, changedA = 0; var textsA = new List<string>(); bool markedWhileShowing = true;
    bool saidA = KeptOffNotice.AnnounceAsync(a.lib, audio,
        t => { triesA++; textsA.Add(t); if (triesA == 2) markedWhileShowing = a.lib.KeptOffTakes![0].Announced; return Task.FromResult(triesA >= 2); },
        () => changedA++, () => { waitsA++; return Task.FromResult(true); }).GetAwaiter().GetResult();
    Check("K61: a dialog that cannot open is retried: it is shown on the second try, the take is marked said then and not before, and the window is told to save once",
          saidA && triesA == 2 && waitsA == 1 && changedA == 1 && a.lib.KeptOffTakes![0].Announced && !markedWhileShowing && textsA[0] == textsA[1],
          $"said={saidA} tries={triesA} waits={waitsA} changed={changedA} markedWhileShowing={markedWhileShowing}");
    int again = 0;
    bool saidA2 = KeptOffNotice.AnnounceAsync(a.lib, audio, t => { again++; return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("K61: ...and once shown it is never shown again", !saidA2 && again == 0);

    // b: it never opens and the window closes: NOTHING is marked, the take is still due, and the next launch (the saved library, read back) shows it
    var b = One("b");
    int triesB = 0, changedB = 0;
    bool saidB = KeptOffNotice.AnnounceAsync(b.lib, audio, t => { triesB++; return Task.FromResult(false); }, () => changedB++, () => Task.FromResult(false)).GetAwaiter().GetResult();
    Check("K61: a dialog that never opened is NOT marked said (the window was closing): not shown, not saved, still due",
          !saidB && triesB == 1 && changedB == 0 && !b.lib.KeptOffTakes![0].Announced && KeptOffNotice.Prepare(b.lib, audio) != null);
    var b2 = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(b.lib))!;
    var shownB2 = new List<string>();
    bool saidB2 = KeptOffNotice.AnnounceAsync(b2, audio, t => { shownB2.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("K61: ...and the next launch (the library read back from disk) shows it and marks it", saidB2 && shownB2.Count == 1 && b2.KeptOffTakes![0].Announced);

    // c: a dialog that throws is the same as one that could not open (the round-4 code marked it said, after a fading status line)
    var c = One("c");
    int triesC = 0, changedC = 0;
    bool saidC = KeptOffNotice.AnnounceAsync(c.lib, audio, t => { triesC++; throw new InvalidOperationException("only one ContentDialog can be open"); }, () => changedC++, () => Task.FromResult(false)).GetAwaiter().GetResult();
    Check("K61: a dialog that THROWS (another ContentDialog is open) is not marked said either, and nothing escapes", !saidC && triesC == 1 && changedC == 0 && !c.lib.KeptOffTakes![0].Announced);

    // d: no waiting function at all: one try, nothing marked
    var d = One("d");
    bool saidD = KeptOffNotice.AnnounceAsync(d.lib, audio, t => Task.FromResult(false), null).GetAwaiter().GetResult();
    Check("K61: with no retry given, a dialog that could not open leaves the take unsaid", !saidD && !d.lib.KeptOffTakes![0].Announced);

    // e: a take kept off while the dialog is waiting to open. ROUND 6 (OWNER ANSWER 2026-11-08, re-aimed): it does NOT join - it is told at the NEXT launch only
    var e = One("e");
    int triesE = 0; var textsE = new List<string>();
    string e2 = Path.Combine(audio, $"{e.pg.Id}-take3.m4a"); File.WriteAllBytes(e2, new byte[7]);
    KeptOffNotice.AnnounceAsync(e.lib, audio, t => { triesE++; textsE.Add(t); return Task.FromResult(triesE >= 2); }, null,
        () => { KeptOffNotice.Keep(e.lib, e.pg.Id, e2); return Task.FromResult(true); }).GetAwaiter().GetResult();
    Check("K61 (re-aimed in round 6, OWNER ANSWER 2026-11-08): a take kept off during the wait does NOT join the dialog (it is told at the next launch): the dialog names the launch take only, and only that one is marked",
          triesE == 2 && !textsE[1].Contains("2 newer recordings") && textsE[1].Contains("take2.m4a") && !textsE[1].Contains("take3.m4a") &&
          e.lib.KeptOffTakes!.Single(x => Path.GetFileName(x.File).EndsWith("take2.m4a")).Announced && !e.lib.KeptOffTakes!.Single(x => Path.GetFileName(x.File).EndsWith("take3.m4a")).Announced, textsE.Count > 1 ? textsE[1] : "");

    // f: the wait is the caller's: five tries, four waits
    var f = One("f");
    int triesF = 0, waitsF = 0;
    bool saidF = KeptOffNotice.AnnounceAsync(f.lib, audio, t => Task.FromResult(++triesF >= 5), null, () => { waitsF++; return Task.FromResult(true); }).GetAwaiter().GetResult();
    Check("K61: it keeps trying for as long as the window waits (five tries, four waits) and stops when shown", saidF && triesF == 5 && waitsF == 4);

    // g: a waiting function that throws ends the loop, unsaid, and nothing escapes
    var g = One("g");
    bool saidG = KeptOffNotice.AnnounceAsync(g.lib, audio, t => Task.FromResult(false), null, () => throw new InvalidOperationException("window gone")).GetAwaiter().GetResult();
    Check("K61: a waiting function that throws ends the attempt, unsaid, and cannot escape", !saidG && !g.lib.KeptOffTakes![0].Announced);
});

Run("round 5 items 3 and 6 (OWNER RULING 2026-11-04; review minors S_exists_catch_false and S_resolve_nopath): a record is never dropped before it has been said - only a reachable folder with the file really gone drops it; a take recorded outside this library's audio folder is found by its recorded path", () =>
{
    var (root, anchor, data) = Case("r5-prune");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio); WriteSettings(anchor, data);
    var pg = new NotePage { Name = "Lecture" };
    var lib = Lib("PR", pg);
    string untouched = JsonSerializer.Serialize(lib);

    // reachable folder, file gone: dropped (said or not), and the list goes back to null
    string there = Path.Combine(audio, $"{pg.Id}-take2.m4a"); File.WriteAllBytes(there, new byte[9]);
    KeptOffNotice.Keep(lib, pg.Id, there);
    File.Delete(there);
    bool pr1 = KeptOffNotice.Prune(lib, audio);
    Check("prune: a folder that can be seen and a file that is really gone - the unsaid record is dropped, and the library is byte-identical to one that never had any",
          pr1 && lib.KeptOffTakes == null && JsonSerializer.Serialize(lib) == untouched);

    // unreachable folder: kept, unsaid or said
    string gone = Path.Combine(root, "unplugged", "audio", $"{pg.Id}-take2.m4a");           // the folder does not exist at all (an old storage folder)
    string? freeDrive = "ZYXWVUTSRQPONMLKJIHGFED".Select(ch => ch + @":\").FirstOrDefault(r => !Directory.Exists(r));
    KeptOffNotice.Keep(lib, pg.Id, gone);
    if (freeDrive != null) KeptOffNotice.Keep(lib, pg.Id, Path.Combine(freeDrive, "audio", "offline-take.m4a"));   // a drive letter nothing is mounted on
    int expect = freeDrive != null ? 2 : 1;
    bool pr2 = KeptOffNotice.Prune(lib, audio);
    Check("prune (S_exists_catch_false): the folder (an old storage folder / an unplugged drive) cannot be seen - the UNSAID record stays, nothing is dropped",
          !pr2 && lib.KeptOffTakes != null && lib.KeptOffTakes.Count == expect && lib.KeptOffTakes.All(x => !x.Announced), $"records {lib.KeptOffTakes?.Count} of {expect}, drive {freeDrive}");
    Check("prune: ...and it is not due now (there is nothing to show yet), without throwing", KeptOffNotice.Prepare(lib, audio) == null);
    foreach (var x in lib.KeptOffTakes!) x.Announced = true;
    Check("prune: ...a record that WAS said stays too while its folder cannot be seen (a rescan must not announce it again when the drive returns)", !KeptOffNotice.Prune(lib, audio) && lib.KeptOffTakes.Count == expect);
    foreach (var x in lib.KeptOffTakes) x.Announced = false;
    // the drive returns: the folder and the file appear, and the take is said
    Directory.CreateDirectory(Path.GetDirectoryName(gone)!); File.WriteAllBytes(gone, new byte[12]);
    var due = KeptOffNotice.Prepare(lib, audio);
    Check("prune: ...when the folder is back with the file in it the take is due and is said once", due != null && due.Entries.Count == 1 && due.Text.Contains(Path.GetFileName(gone)));
    File.Delete(gone);
    bool pr3 = KeptOffNotice.Prune(lib, audio);
    Check("prune: ...and with the folder back and the file really gone the entry is dropped; only the entry whose drive still cannot be seen is left",
          pr3 && lib.KeptOffTakes!.Count == expect - 1);

    // an entry with no path at all can never be said
    var junk = Lib("JUNK", pg); junk.KeptOffTakes = new List<KeptOffTake> { new KeptOffTake { PageId = pg.Id, File = "" } };
    Check("prune: an entry with no path can never be said and is dropped", KeptOffNotice.Prune(junk, audio) && junk.KeptOffTakes == null);

    // item 6: the take lives OUTSIDE this library's audio folder (a changed storage folder): the recorded full path finds it
    string other = Path.Combine(root, "old-storage", "audio"); Directory.CreateDirectory(other);
    string outside = Path.Combine(other, $"{pg.Id}-take2.m4a"); File.WriteAllBytes(outside, new byte[21]);
    var lo = Lib("OUT", pg); KeptOffNotice.Keep(lo, pg.Id, outside);
    var po = KeptOffNotice.Prepare(lo, audio);
    Check("S_resolve_nopath: a take recorded in ANOTHER folder (not this library's audio folder) is found by its recorded full path: due, named, and not pruned",
          po != null && po.Entries.Count == 1 && po.Text.Contains(Path.GetFileName(outside)) && !KeptOffNotice.Prune(lo, audio) && lo.KeptOffTakes!.Count == 1 && !File.Exists(Path.Combine(audio, Path.GetFileName(outside))));
    // ...and the by-name fallback: the recorded folder is gone but the same file name is in this library's audio folder
    string moved = Path.Combine(audio, $"{pg.Id}-take5.m4a"); File.WriteAllBytes(moved, new byte[8]);
    var lm = Lib("MOVED", pg); KeptOffNotice.Keep(lm, pg.Id, Path.Combine(root, "vanished", $"{pg.Id}-take5.m4a"));
    var pm = KeptOffNotice.Prepare(lm, audio);
    Check("resolve: the recorded folder is gone but this library's audio folder holds the same file name - found there", pm != null && pm.Entries.Count == 1 && !KeptOffNotice.Prune(lm, audio));
});

Run("round 5 item 5 (OWNER RULING 2026-11-04; review K72): with several kept-off takes the ONE notice lists every page with its recording's file name; one take keeps its wording", () =>
{
    var (root, anchor, data) = Case("r5-list");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio); WriteSettings(anchor, data);
    var many = new NotePage { Name = "many" };
    var l25 = Lib("K72", many);
    var files = new List<string>();
    for (int i = 0; i < 25; i++) { string f = Path.Combine(audio, $"{many.Id}-take{i + 2}.m4a"); File.WriteAllBytes(f, new byte[10 + i]); KeptOffNotice.Keep(l25, many.Id, f); files.Add(Path.GetFileName(f)); }
    var plan = KeptOffNotice.Prepare(l25, audio);
    Check("K72: 25 takes on one page - the text names the page and ALL 25 files", plan != null && plan.Entries.Count == 25 && files.All(n => plan.Text.Contains(n)) && plan.Text.Contains("25 newer recordings") && plan.Text.Contains("\"many\""),
          plan == null ? "no plan" : plan.Text.Length + " chars");
    var shown = new List<string>();
    KeptOffNotice.AnnounceAsync(l25, audio, t => { shown.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("K72: ...in ONE dialog, and all 25 are marked said", shown.Count == 1 && l25.KeptOffTakes!.All(x => x.Announced));

    var pages = new[] { new NotePage { Name = "Algebra" }, new NotePage { Name = "Biology" }, new NotePage { Name = "Chemistry" } };
    var l3 = Lib("K72b", pages); var expected = new List<(string page, string file)>();
    foreach (var p in pages) for (int i = 0; i < 2; i++) { string f = Path.Combine(audio, $"{p.Id}-take{i + 2}.m4a"); File.WriteAllBytes(f, new byte[5]); KeptOffNotice.Keep(l3, p.Id, f); expected.Add((p.Name, Path.GetFileName(f))); }
    var plan3 = KeptOffNotice.Prepare(l3, audio);
    Check("K72: three pages with two takes each - every line pairs the page with ITS file (6 lines, one per take)",
          plan3 != null && plan3.Text.Contains("6 newer recordings") && expected.All(x => plan3.Text.Contains($"\"{x.page}\": {x.file}")) && plan3.Text.Split('\n').Count(ln => ln.StartsWith("Page \"")) == 6,
          plan3?.Text.Replace("\n", " | ") ?? "");
    var one = Lib("ONE", new NotePage { Name = "Solo" }); var solo = one.Notebooks[0].Sections[0].Pages[0];
    string sf = Path.Combine(audio, $"{solo.Id}-take2.m4a"); File.WriteAllBytes(sf, new byte[5]); KeptOffNotice.Keep(one, solo.Id, sf);
    var plan1 = KeptOffNotice.Prepare(one, audio);
    Check("K72: ONE take keeps today's words exactly (no list)",
          plan1 != null && plan1.Text == $"A newer recording for \"Solo\" was kept off the page. It may be unfinished, so the page keeps the recording it already had. The newer file, {Path.GetFileName(sf)}, is still in the audio folder, and nothing was deleted. Quill tells you this only once.");
});

Run("round 5 item 4 (OWNER RULING 2026-11-04): library.json keeps every field it does not recognise (KeepsUnknownFields); an untouched library stays byte-identical", () =>
{
    var (root, anchor, data) = Case("r5-future");
    Directory.CreateDirectory(data); WriteSettings(anchor, data);
    // one of everything that is serialised into library.json
    var stroke = new PenStroke { Points = { new StrokePoint(1, 2, 0.5f), new StrokePoint(3, 4, 0.6f) } };
    var page = new NotePage { Name = "P" };
    page.Strokes.Add(stroke); page.Shapes.Add(new ShapeElement()); page.Texts.Add(new TextElement()); page.Comments.Add(new PageComment { Text = "c" });
    page.Layers = new List<Layer> { new Layer { Key = 1, Name = "L1" } };
    page.RefFrame = new ViewFrame(0, 0, 800, 600); page.Perspective = new PerspectiveDef { HorizonY = 10 };
    var lib0 = Lib("FUT", page);
    lib0.Pens.Add(new PenPreset { Name = "pen", PressureResponse = new PressureCurve2() });
    lib0.Palettes.Add(new ColorPalette()); lib0.KeyOverrides.Add(new KeyOverride { CommandId = "Undo" }); lib0.Recents.Add(new RecentPage { PageId = page.Id });
    KeptOffNotice.Keep(lib0, page.Id, Path.Combine(root, "x", "k.m4a"));
    string plainJson = JsonSerializer.Serialize(lib0);
    var reread = JsonSerializer.Deserialize<Library>(plainJson)!;
    Check("future fields: a library with NO unknown fields serialises to the same bytes after a read and a write (byte-identical), and the property that keeps them never appears in the file",
          JsonSerializer.Serialize(reread) == plainJson && !plainJson.Contains("ExtensionData") && reread.ExtensionData == null && reread.Notebooks[0].ExtensionData == null && reread.Notebooks[0].Sections[0].Pages[0].Strokes[0].ExtensionData == null);

    // inject a "future" member at every level an older build must keep
    var root0 = System.Text.Json.Nodes.JsonNode.Parse(plainJson)!.AsObject();
    var nb = root0["Notebooks"]![0]!.AsObject(); var sec = nb["Sections"]![0]!.AsObject(); var pg = sec["Pages"]![0]!.AsObject();
    var levels = new (string name, System.Text.Json.Nodes.JsonObject at)[]
    {
        ("root", root0), ("notebook", nb), ("section", sec), ("page", pg),
        ("stroke", pg["Strokes"]![0]!.AsObject()), ("shape", pg["Shapes"]![0]!.AsObject()), ("text", pg["Texts"]![0]!.AsObject()), ("comment", pg["Comments"]![0]!.AsObject()),
        ("layer", pg["Layers"]![0]!.AsObject()), ("frame", pg["RefFrame"]!.AsObject()), ("perspective", pg["Perspective"]!.AsObject()),
        ("pen", root0["Pens"]![0]!.AsObject()), ("curve", root0["Pens"]![0]!["PressureResponse"]!.AsObject()), ("palette", root0["Palettes"]![0]!.AsObject()),
        ("key", root0["KeyOverrides"]![0]!.AsObject()), ("recent", root0["Recents"]![0]!.AsObject()), ("keptoff", root0["KeptOffTakes"]![0]!.AsObject()),
    };
    const string FutureRaw = "{\"n\":1.23456789012345678901,\"list\":[1,2,3],\"s\":\"\\u00e4\",\"nested\":{\"b\":true}}";
    foreach (var (name, at) in levels) at["Future_" + name] = System.Text.Json.Nodes.JsonNode.Parse(FutureRaw);
    string libPath = Path.Combine(data, "library.json");
    File.WriteAllText(libPath, root0.ToJsonString());
    ResetStore(anchor);
    var loaded = LibraryStore.Load();
    Check("future fields: the library with unknown fields loads", !LibraryStore.LoadFailed && loaded.Notebooks.Count == 1, LibraryStore.LoadError ?? "");
    LibraryStore.EnableSaving();
    LibraryStore.Save(loaded); LibraryStore.Flush();
    var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(libPath))!.AsObject();
    var snb = saved["Notebooks"]![0]!.AsObject(); var ssec = snb["Sections"]![0]!.AsObject(); var spg = ssec["Pages"]![0]!.AsObject();
    var foundAt = new Dictionary<string, System.Text.Json.Nodes.JsonObject>
    {
        ["root"] = saved, ["notebook"] = snb, ["section"] = ssec, ["page"] = spg,
        ["stroke"] = spg["Strokes"]![0]!.AsObject(), ["shape"] = spg["Shapes"]![0]!.AsObject(), ["text"] = spg["Texts"]![0]!.AsObject(), ["comment"] = spg["Comments"]![0]!.AsObject(),
        ["layer"] = spg["Layers"]![0]!.AsObject(), ["frame"] = spg["RefFrame"]!.AsObject(), ["perspective"] = spg["Perspective"]!.AsObject(),
        ["pen"] = saved["Pens"]![0]!.AsObject(), ["curve"] = saved["Pens"]![0]!["PressureResponse"]!.AsObject(), ["palette"] = saved["Palettes"]![0]!.AsObject(),
        ["key"] = saved["KeyOverrides"]![0]!.AsObject(), ["recent"] = saved["Recents"]![0]!.AsObject(), ["keptoff"] = saved["KeptOffTakes"]![0]!.AsObject(),
    };
    var lost = new List<string>();
    foreach (var (name, at) in levels)
    {
        string was = at["Future_" + name]!.ToJsonString();
        string now = foundAt[name]["Future_" + name]?.ToJsonString() ?? "(missing)";
        if (was != now) lost.Add(name + ": " + now);
    }
    Check("future fields: after load and SAVE an unknown field at the root, a notebook, a section, a page, a stroke, a shape, a text element, a comment, a layer, a view frame, a perspective, a pen, its pressure curve, a palette, a key override, a recent page and a kept-off record is written back unchanged (even a 21-digit number)",
          lost.Count == 0, string.Join("; ", lost));
    Check("future fields: ...and every KNOWN field is still where it was (the stroke's points, the page's name, the layer)",
          spg["Name"]!.GetValue<string>() == "P" && spg["Strokes"]![0]!["Points"]!.AsArray().Count == 2 && spg["Layers"]![0]!["Name"]!.GetValue<string>() == "L1");
    Check("future fields: ...the unknown fields are written once, flat (never wrapped in an ExtensionData member)", !File.ReadAllText(libPath).Contains("ExtensionData"));

    // the second save is stable
    string bytes1 = File.ReadAllText(libPath);
    ResetStore(anchor); var again = LibraryStore.Load(); LibraryStore.EnableSaving(); LibraryStore.Save(again); LibraryStore.Flush();
    Check("future fields: load and save again - the file does not change (byte-identical)", File.ReadAllText(libPath) == bytes1);

    // AdoptInPlace (the window's own library object)
    var target = new Library(); LibraryStore.AdoptInPlace(target, again);
    Check("future fields: AdoptInPlace carries the root's unknown fields onto the window's live library object", target.ExtensionData != null && target.ExtensionData.ContainsKey("Future_root") && target.ExtensionData["Future_root"].GetRawText() == again.ExtensionData!["Future_root"].GetRawText());
    string settingsText = File.Exists(Path.Combine(anchor, "settings.json")) ? File.ReadAllText(Path.Combine(anchor, "settings.json")) : "";
    string settingsMirror = Directory.GetFiles(root, "settings*.json", SearchOption.AllDirectories).Select(File.ReadAllText).Aggregate("", (a2, b2) => a2 + b2);
    Check("future fields: the settings mirror (settings.json) never carries the root's unknown fields", !settingsMirror.Contains("Future_root") && !settingsMirror.Contains("ExtensionData"));

    // Merge (import of a notebook): the notebook is cloned through JSON, so its unknown fields (and its pages') come along; the other library's own root fields do not
    var dest = new Library();
    int added = LibraryStore.Merge(dest, again);
    var mnb = dest.Notebooks[0];
    Check("future fields: Merge copies a notebook WITH its unknown fields and those of its sections, pages and strokes; the source library's own root fields are deliberately not merged",
          added == 1 && mnb.ExtensionData != null && mnb.ExtensionData.ContainsKey("Future_notebook") && mnb.Sections[0].ExtensionData!.ContainsKey("Future_section") &&
          mnb.Sections[0].Pages[0].ExtensionData!.ContainsKey("Future_page") && mnb.Sections[0].Pages[0].Strokes[0].ExtensionData!.ContainsKey("Future_stroke") && dest.ExtensionData == null);

    // clone / duplicate and the op-log (sync) round trip carry them too
    var s0 = again.Notebooks[0].Sections[0].Pages[0].Strokes[0];
    var c0 = s0.CloneWithPoints(s0.Points.Select(p => new StrokePoint(p.X, p.Y, p.Pressure)).ToList());
    var sh0 = again.Notebooks[0].Sections[0].Pages[0].Shapes[0].Clone(); var tx0 = again.Notebooks[0].Sections[0].Pages[0].Texts[0].CloneAsFreeBox();
    Check("future fields: a duplicated stroke, shape and text box carry their unknown fields (a COPY of the dictionary, never the same one)",
          c0.ExtensionData != null && c0.ExtensionData.ContainsKey("Future_stroke") && !ReferenceEquals(c0.ExtensionData, s0.ExtensionData) &&
          sh0.ExtensionData != null && sh0.ExtensionData.ContainsKey("Future_shape") && tx0.ExtensionData != null && tx0.ExtensionData.ContainsKey("Future_text"));
    var syncStroke = JsonSerializer.Deserialize<PenStroke>(JsonSerializer.Serialize(s0))!;
    var syncPage = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(again.Notebooks[0].Sections[0].Pages[0]))!;
    Check("future fields: the op-log (sync) round trip of a stroke and of a page keeps them (SyncLog serialises and reads these classes whole)",
          syncStroke.ExtensionData != null && syncStroke.ExtensionData.ContainsKey("Future_stroke") && syncPage.ExtensionData != null && syncPage.ExtensionData.ContainsKey("Future_page") &&
          syncPage.Strokes[0].ExtensionData!.ContainsKey("Future_stroke"));
    // StrokePoint is deliberately NOT in the list
    var pt = JsonSerializer.Deserialize<StrokePoint>("{\"X\":1,\"Y\":2,\"Pressure\":0.5,\"Tilt\":9}")!;
    Check("future fields (PARKED, with the numbers in 62.18): a StrokePoint has no field for them - 1.3 million points would cost 8 bytes each (10 of 61 MB, 16 percent of the model)",
          typeof(StrokePoint).BaseType == typeof(object) && !JsonSerializer.Serialize(pt).Contains("Tilt"));
});

// ---------------------------------------------------------------------------
// ROUND 6 OF THE FOLLOW-UP (review major K74, the owner's answers of 2026-11-08, the round-5 review's minors). Every section runs the REAL
// TakeBook, KeptOffNotice, AudioRecorder, TakeCommit and RecordingShutdown; only what Windows does (the dialog, the three platform calls of a
// stop) is faked. The window's own wiring is pinned (whole-member pins, text pins) and gated by the owner's screen run.
// ---------------------------------------------------------------------------
Run("round 6 items 2 and 3 (OWNER ANSWERS 2026-11-08): a take kept off DURING a session is told at the NEXT launch only; 'said' means DISMISSED", () =>
{
    var (root, anchor, data) = Case("r6-launch");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio); WriteSettings(anchor, data);
    NotePage Pg(string n) => new NotePage { Name = n };
    string Take(NotePage p, int n, int bytes = 10) { string f = Path.Combine(audio, $"{p.Id}-take{n}.m4a"); File.WriteAllBytes(f, new byte[bytes]); return f; }

    // item 2: launch record A; the dialog cannot open twice; meanwhile a take B is kept off in this session
    var pa = Pg("Alpha"); var pb = Pg("Beta");
    var lib = Lib("R6A", pa, pb);
    string fa = Take(pa, 2), fb = Take(pb, 2, 7);
    KeptOffNotice.Keep(lib, pa.Id, fa);                                   // recorded before this launch
    var atLaunch = KeptOffNotice.TakesAtLaunch(lib);                      // the window takes this before its first await
    int tries = 0, changed = 0; var texts = new List<string>();
    bool said = KeptOffNotice.AnnounceAsync(lib, audio, t => { tries++; texts.Add(t); return Task.FromResult(tries >= 3); }, () => changed++,
        () => { if (tries == 1) KeptOffNotice.Keep(lib, pb.Id, fb); return Task.FromResult(true); }, atLaunch).GetAwaiter().GetResult();
    var entryA = lib.KeptOffTakes!.Single(x => x.PageId == pa.Id); var entryB = lib.KeptOffTakes!.Single(x => x.PageId == pb.Id);
    Check("round 6 item 2: a take kept off DURING the session (while the launch dialog waits to open) does not join the launch notice - every try names the launch take only, never the session's",
          said && tries == 3 && texts.All(t => t.Contains(Path.GetFileName(fa)) && !t.Contains(Path.GetFileName(fb)) && !t.Contains("2 newer recordings")), string.Join(" || ", texts.Take(1)));
    Check("round 6 item 2: ...the launch take is marked said, the session's take is NOT marked (still unsaid), the window was told to save once",
          entryA.Announced && !entryB.Announced && changed == 1);
    var reloaded = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(lib))!;     // Quill is closed and started again
    var shown2 = new List<string>();
    bool said2 = KeptOffNotice.AnnounceAsync(reloaded, audio, t => { shown2.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 6 item 2: ...and at the NEXT launch the session's take is told, once, alone (the first one was said already)",
          said2 && shown2.Count == 1 && shown2[0].Contains(Path.GetFileName(fb)) && !shown2[0].Contains(Path.GetFileName(fa)) && reloaded.KeptOffTakes!.All(x => x.Announced));

    // a launch with NO launch take: a take kept off in the session starts no dialog and no retry loop at all
    var pc = Pg("Gamma"); var libC = Lib("R6C", pc);
    var atLaunchC = KeptOffNotice.TakesAtLaunch(libC);
    string fc = Take(pc, 2); KeptOffNotice.Keep(libC, pc.Id, fc);          // kept off after the launch
    int triesC = 0, waitsC = 0, changedC = 0;
    bool saidC = KeptOffNotice.AnnounceAsync(libC, audio, t => { triesC++; return Task.FromResult(true); }, () => changedC++, () => { waitsC++; return Task.FromResult(true); }, atLaunchC).GetAwaiter().GetResult();
    Check("round 6 item 2: with no take from before the launch, a take of this session shows nothing, waits for nothing, marks nothing and saves nothing",
          !saidC && triesC == 0 && waitsC == 0 && changedC == 0 && !libC.KeptOffTakes![0].Announced && KeptOffNotice.Prepare(libC, audio, atLaunchC) == null && KeptOffNotice.Prepare(libC, audio) != null);

    // without a snapshot handed in, the notice takes its own at the first look: it still lists only what existed then
    var pd = Pg("Delta"); var pe = Pg("Epsilon"); var libD = Lib("R6D", pd, pe);
    string fd = Take(pd, 2), fe = Take(pe, 2); KeptOffNotice.Keep(libD, pd.Id, fd);
    var textsD = new List<string>(); int triesD = 0;
    KeptOffNotice.AnnounceAsync(libD, audio, t => { triesD++; textsD.Add(t); return Task.FromResult(triesD >= 2); }, null,
        () => { KeptOffNotice.Keep(libD, pe.Id, fe); return Task.FromResult(true); }).GetAwaiter().GetResult();
    Check("round 6 item 2: ...also when the caller hands no snapshot (taken once, at the first look): the take kept off during the wait is not listed, not marked",
          triesD == 2 && !textsD[1].Contains(Path.GetFileName(fe)) && textsD[1].Contains(Path.GetFileName(fd)) && !libD.KeptOffTakes!.Single(x => x.PageId == pe.Id).Announced);

    // a name that is free again is a NEW take of this session (Keep replaces the entry): it is not a launch take, and the old one is gone
    var pf = Pg("Zeta"); var libF = Lib("R6F", pf); string ff = Take(pf, 2);
    KeptOffNotice.Keep(libF, pf.Id, ff); var atLaunchF = KeptOffNotice.TakesAtLaunch(libF);
    KeptOffNotice.Keep(libF, pf.Id, ff);
    Check("round 6 item 2: ...a file name kept off AGAIN in the session is a new take of the session, not the launch's - it is not in the launch notice",
          libF.KeptOffTakes!.Count == 1 && !atLaunchF.Contains(libF.KeptOffTakes[0]) && KeptOffNotice.Prepare(libF, audio, atLaunchF) == null);

    // item 3: 'said' means DISMISSED. The dialog is on screen; Quill is closed; the saved library carries no Announced; the next launch shows it again
    var pg = Pg("Eta"); var libG = Lib("R6G", pg); string fg = Take(pg, 2);
    KeptOffNotice.Keep(libG, pg.Id, fg);
    var dialog = new TaskCompletionSource<bool>();
    int shownG = 0, changedG = 0;
    var open = KeptOffNotice.AnnounceAsync(libG, audio, t => { shownG++; return dialog.Task; }, () => changedG++);
    Check("round 6 item 3: while the notice is ON SCREEN (the user has not dismissed it) nothing is marked said and nothing is saved",
          shownG == 1 && !open.IsCompleted && !libG.KeptOffTakes![0].Announced && changedG == 0);
    string savedAtClose = JsonSerializer.Serialize(libG);                 // the window closes now: the close saves the library as it is
    var atNextLaunch = JsonSerializer.Deserialize<Library>(savedAtClose)!;
    var shownNext = new List<string>();
    KeptOffNotice.AnnounceAsync(atNextLaunch, audio, t => { shownNext.Add(t); return Task.FromResult(true); }, null).GetAwaiter().GetResult();
    Check("round 6 item 3: ...so the library Quill saves while the notice is up has no Announced in it, and the NEXT launch shows the notice again",
          !savedAtClose.Contains("Announced") && shownNext.Count == 1 && shownNext[0].Contains(Path.GetFileName(fg)) && atNextLaunch.KeptOffTakes![0].Announced);
    dialog.SetResult(true);
    bool closedG = open.Wait(10000);
    Check("round 6 item 3: only when the user DISMISSES it is it marked said (and the window told to save)", closedG && open.Result && libG.KeptOffTakes![0].Announced && changedG == 1);
});

Run("round 6 item 4 (review minors): a record is dropped only when its file is CONFIRMED missing; a record whose path has no folder part stays", () =>
{
    var (root, anchor, data) = Case("r6-gone");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio); WriteSettings(anchor, data);
    var pg = new NotePage { Name = "Lecture" };
    string Name(int n) => $"{pg.Id}-take{n}.m4a";
    bool SafeDelete(string f) { File.Delete(f); return !File.Exists(f); }

    // (a) the system cannot tell: a file the user may not read, in a folder that CAN be seen. File.Exists says false; GetAttributes says "access denied".
    var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
    var deny = new System.Security.AccessControl.FileSystemAccessRule(me,
        System.Security.AccessControl.FileSystemRights.ListDirectory | System.Security.AccessControl.FileSystemRights.ReadAttributes | System.Security.AccessControl.FileSystemRights.ReadData,
        System.Security.AccessControl.AccessControlType.Deny);
    string locked = Path.Combine(root, "locked"); Directory.CreateDirectory(locked);
    string lockedFile = Path.Combine(locked, Name(2)); File.WriteAllBytes(lockedFile, new byte[9]);
    var lib = Lib("GONE", pg); KeptOffNotice.Keep(lib, pg.Id, lockedFile);
    var di = new DirectoryInfo(locked); var fi = new FileInfo(lockedFile);
    var dsec = di.GetAccessControl(); var fsec = fi.GetAccessControl();
    bool prunedLocked, stillThere, existsLocked, folderSeen;
    try
    {
        dsec.AddAccessRule(deny); fsec.AddAccessRule(deny);
        di.SetAccessControl(dsec); fi.SetAccessControl(fsec);
        existsLocked = File.Exists(lockedFile); folderSeen = Directory.Exists(locked);
        prunedLocked = KeptOffNotice.Prune(lib, audio); stillThere = lib.KeptOffTakes != null && lib.KeptOffTakes.Count == 1 && !lib.KeptOffTakes[0].Announced;
    }
    finally
    {
        var d2 = di.GetAccessControl(); d2.RemoveAccessRule(deny); di.SetAccessControl(d2);
        var f2 = fi.GetAccessControl(); f2.RemoveAccessRule(deny); fi.SetAccessControl(f2);
    }
    Check("round 6 item 4a: a file the user cannot read, in a folder that can be seen (File.Exists answers false for it) - the unsaid record is KEPT, not dropped",
          !existsLocked && folderSeen && !prunedLocked && stillThere, $"exists {existsLocked}, folder seen {folderSeen}, pruned {prunedLocked}");
    Check("round 6 item 4a: ...and once the file can be read again the take is due and is said", File.Exists(lockedFile) && KeptOffNotice.Prepare(lib, audio) is { } due && due.Entries.Count == 1 && !KeptOffNotice.Prune(lib, audio));
    File.Delete(lockedFile);
    Check("round 6 item 4a: ...and a file CONFIRMED missing in that same folder is dropped (the ruling's 'really gone')", KeptOffNotice.Prune(lib, audio) && lib.KeptOffTakes == null);

    // (b) a name the system rejects (over 255 characters): File.Exists false, GetAttributes "syntax incorrect" - cannot tell, keep
    string longName = Path.Combine(audio, new string('x', 300) + ".m4a");
    var libL = Lib("LONG", pg); KeptOffNotice.Keep(libL, pg.Id, longName);
    bool existsLong = File.Exists(longName);
    Check("round 6 item 4a (round 7, m3: this is the case the FILE-STATE test decides - StateOf's Unknown branch): a path the system cannot look up (a 300-character file name in a folder that can be seen) keeps its unsaid record", !existsLong && !KeptOffNotice.Prune(libL, audio) && libL.KeptOffTakes!.Count == 1);
    string hugePath = Path.Combine(audio, new string('y', 40000) + ".m4a");
    var libH = Lib("HUGE", pg); KeptOffNotice.Keep(libH, pg.Id, hugePath);
    Check("round 6 item 4a (round 7, m3: here the FOLDER test cannot place the path at all - GetDirectoryName throws - so FolderThere decides, not StateOf): ...and so does a path longer than the system allows at all", !File.Exists(hugePath) && !KeptOffNotice.Prune(libH, audio) && libH.KeptOffTakes!.Count == 1);

    // (c) the audio folder cannot be read: the same-name lookup there cannot say 'missing' either
    string lockedAudio = Path.Combine(root, "locked-audio"); Directory.CreateDirectory(lockedAudio);
    string candFile = Path.Combine(lockedAudio, Name(5)); File.WriteAllBytes(candFile, new byte[4]);
    string goneInVisible = Path.Combine(data, "visible", Name(5)); Directory.CreateDirectory(Path.GetDirectoryName(goneInVisible)!);
    var libM = Lib("CAND", pg); KeptOffNotice.Keep(libM, pg.Id, goneInVisible);
    var ad = new DirectoryInfo(lockedAudio); var asec = ad.GetAccessControl(); var cf = new FileInfo(candFile); var csec = cf.GetAccessControl();
    bool prunedCand;
    try { asec.AddAccessRule(deny); csec.AddAccessRule(deny); ad.SetAccessControl(asec); cf.SetAccessControl(csec); prunedCand = KeptOffNotice.Prune(libM, lockedAudio); }
    finally
    {
        var a2 = ad.GetAccessControl(); a2.RemoveAccessRule(deny); ad.SetAccessControl(a2);
        var c2 = cf.GetAccessControl(); c2.RemoveAccessRule(deny); cf.SetAccessControl(c2);
    }
    Check("round 6 item 4a: a file missing at its recorded path whose same-name file in the audio folder cannot be looked at (access denied) - the record is KEPT",
          !prunedCand && libM.KeptOffTakes!.Count == 1);
    Check("round 6 item 4a: ...once that folder can be read the same-name file is found (the take is due, not dropped); with nothing there it is dropped",
          !KeptOffNotice.Prune(libM, lockedAudio) && KeptOffNotice.Prepare(libM, lockedAudio) != null && SafeDelete(candFile) && KeptOffNotice.Prune(libM, lockedAudio) && libM.KeptOffTakes == null);

    // (d) a folder where the file should be: not a file, so nothing to say
    string dirAsFile = Path.Combine(data, "visible", Name(6)); Directory.CreateDirectory(dirAsFile);
    var libD = Lib("DIR", pg); KeptOffNotice.Keep(libD, pg.Id, dirAsFile);
    Check("round 6 item 4a: a record that points at a FOLDER (no file) is gone, as before", KeptOffNotice.Prune(libD, audio) && libD.KeptOffTakes == null);

    // round 7 (review minor m4, the surviving mutant gone_noname_kept): a record whose path has no file name at all (a folder written with a trailing
    // separator, in a folder that can be seen) can never be said: it is dropped, not kept for ever. Keep refuses to write one, so the record is made by hand.
    var libE = Lib("EMPTYNAME", pg);
    libE.KeptOffTakes = new List<KeptOffTake> { new KeptOffTake { PageId = pg.Id, File = audio + Path.DirectorySeparatorChar, Announced = false } };
    Check("round 7 m4 (gone_noname_kept): a record with an EMPTY file name (the path ends in a separator, its folder can be seen) can never be said and is dropped",
          KeptOffNotice.Prune(libE, audio) && libE.KeptOffTakes == null);

    // round 7 (review minor m4, the surviving mutant gone_combine_true): Path.Combine does not throw on this runtime (measured with NUL, pipes and wildcards),
    // so the catch around it could not be reached by any input; the combiner is a seam (KeptOffNotice.CombineForTest) and a combiner that throws is the case
    // 'the same-name lookup cannot even be put together': the record cannot be judged and is KEPT. With the real combiner the same record is dropped.
    string visibleDir = Path.Combine(data, "visible"); Directory.CreateDirectory(visibleDir);
    var libC = Lib("COMBINE", pg); KeptOffNotice.Keep(libC, pg.Id, Path.Combine(visibleDir, Name(7)));
    var realCombine = KeptOffNotice.CombineForTest; bool prunedThrow;
    try { KeptOffNotice.CombineForTest = (_, _) => throw new ArgumentException("cannot combine"); prunedThrow = KeptOffNotice.Prune(libC, audio); }
    finally { KeptOffNotice.CombineForTest = realCombine; }
    bool keptThrow = libC.KeptOffTakes != null && libC.KeptOffTakes.Count == 1 && !libC.KeptOffTakes[0].Announced;
    Check("round 7 m4 (gone_combine_true): when the same-name lookup cannot be put together (the combiner throws) the record cannot be judged and is KEPT", !prunedThrow && keptThrow);
    Check("round 7 m4: ...and with the real combiner the same record, its file CONFIRMED missing, is dropped (the seam is restored)",
          ReferenceEquals(KeptOffNotice.CombineForTest, realCombine) && KeptOffNotice.Prune(libC, audio) && libC.KeptOffTakes == null);

    // item 4c (review minor folder_nodir_seen): a record whose path has no folder part cannot be looked up in any folder - it is kept, not 'gone'
    var libN = Lib("NODIR", pg); string bare = "kept-bare-name-" + pg.Id.ToString("N") + ".m4a";
    KeptOffNotice.Keep(libN, pg.Id, bare);
    bool prunedBare = KeptOffNotice.Prune(libN, audio);
    Check("round 6 item 4c: a record whose path has no folder part (its folder cannot be seen) stays - it is not dropped as 'gone' - and it is not due either",
          !File.Exists(bare) && !prunedBare && libN.KeptOffTakes!.Count == 1 && KeptOffNotice.Prepare(libN, audio) == null);
});

// ---------------------------------------------------------------------------
// ROUND 8 OF THE FOLLOW-UP (OWNER RULING 2026-11-10: replace the recording flags with ONE per-take state machine; OWNER RULING 2026-11-11: an
// export does not touch a recording; the two audits of 2026-11-10, audit.md F1-F14 and recording-audit-argon.md F1-F12). Every section runs the
// REAL TakeMachine, RecordingTake, TakeCommit, RecordingShutdown, RecorderStop, KeptOffNotice, AudioRecorder (its stop, its Cleanup, its
// generations) and LibraryStore; only what Windows does (the platform start, the three platform calls of a stop, the UI as a list of views) is
// faked by MachineRig. The window's own wiring (AudioRecord_Click, the page-switch and delete handlers, RenderRecorder, the export loops) cannot
// be compiled into a harness: it is one line each now, and the whole-member and text pins hold it; the OWNER'S SCREEN CHECK is the wiring gate.
// Every wait is Sync(): ten seconds and then a TimeoutException, so a regression that makes a start or a stop never complete ends the section RED
// instead of hanging the run. (Round 7's sections, through RecordButtonMirror, are replaced by these: the machine is what they tested.)
// ---------------------------------------------------------------------------
Run("round 8 (OWNER RULING 2026-11-10; D): the TABLE-DRIVEN transition test - every phase (idle, starting, recording, stopping, decided with the kept-off notice on screen) x every event of the audit's list reachable headless, through the real machine and the real recorder", () =>
{
    MachineChecks.Table(Path.Combine(scratch, "m8-table"), Check, Note);
});

Run("round 8 (audit F1, BLOCKER, and the second audit's F3): no entry point starts a second platform stop on a take that is already stopping - the page switch twice, the delete, Record, the close, all while the finish is held", () =>
{
    MachineChecks.DoubleStop(Path.Combine(scratch, "m8-double"), Check);
});

Run("round 8: ONE stop, ONE decision under concurrency - every entry point at once, during a start and during a recording", () =>
{
    MachineChecks.Race(Path.Combine(scratch, "m8-race"), Check);
});

Run("round 8 (OWNER RULING 2026-11-10 item 2; audit F5): the microphone lost mid-take stops the take at that moment, what was caught stays on the page, the status line says so", () =>
{
    MachineChecks.MicLost(Path.Combine(scratch, "m8-mic"), Check);
});

Run("round 8 (OWNER RULING 2026-11-11 item 4; second audit F4): AN EXPORT DOES NOT TOUCH A RECORDING - a loop over N pages during a recording, a start and a stop makes zero stop requests and the take is decided once, later, with its own page", () =>
{
    MachineChecks.Export(Path.Combine(scratch, "m8-export"), Check);
});

Run("round 8 (audit F6, F7, F8, F11, F12, F13 and the second audit's F6, F8, F9, F11): the finding checks of the machine, the failed-start file, the thread of the release, the late worker, the one Render, the delete's stop", () =>
{
    MachineChecks.Misc(Path.Combine(scratch, "m8-misc"), Check);
});

Run("round 8 (audit F4a, second audit F5; OWNER RULING 2026-11-10 item 1): a page, section or notebook that is RECORDING is stopped and linked BEFORE it is moved to the trash, so restoring it brings the recording back - through the real LibraryStore and trash.json", () =>
{
    var (root, anchor, data) = Case("r8-trash");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio);
    WriteSettings(anchor, data);
    foreach (var kind in new[] { "page", "section", "notebook" })
    {
        ResetStore(anchor);
        SetField("_trash", null);
        LibraryStore.EnableSaving();
        var rig = new MachineRig(Path.Combine(audio, kind));
        var lib = rig.Lib; var nb = lib.Notebooks[0]; var sec = nb.Sections[0];
        rig.M.Press(rig.PageA).Sync(); rig.WaitPhase(TakePhase.Recording);
        var take = rig.M.Current!;
        Func<NotePage, bool> within = kind == "page" ? (p => ReferenceEquals(p, rig.PageA)) : kind == "section" ? (p => sec.Pages.Contains(p)) : (p => nb.Sections.Any(s => s.Pages.Contains(p)));
        // round 9 (review M1): through the ONE road (TakeMachine.RunDeleteAsync), as the window's DeleteThroughRecorderAsync does - the callback is the move
        bool deleted = false, decidedAtMove = false;
        var road = rig.M.RunDeleteAsync(within, 5000, () =>
        {
            decidedAtMove = take.Decided && rig.PageA.AudioFile == take.Path;
            deleted = kind == "page" ? LibraryStore.DeletePage(lib, nb, sec, rig.PageA) : kind == "section" ? LibraryStore.DeleteSection(lib, nb, sec) : LibraryStore.DeleteNotebook(lib, nb);
            return deleted;
        }).Sync();
        bool go = road == DeleteRun.Deleted && decidedAtMove;
        rig.WaitWorkers();
        SetField("_trash", null);                              // reload the bin FROM DISK, as the next launch does
        var bin = LibraryStore.Trash;
        NotePage? inBin = null;
        TrashEntry? entry = bin.Items.FirstOrDefault();
        if (entry != null)
            inBin = entry.Page ?? entry.Section?.Pages.FirstOrDefault(p => p.Id == rig.PageA.Id) ?? entry.Notebook?.Sections.SelectMany(s => s.Pages).FirstOrDefault(p => p.Id == rig.PageA.Id);
        Check($"F4a ({kind}): the take was stopped and decided BEFORE the delete (the delete waited for it) and the delete went through",
              go && deleted && take.Decided && take.Outcome == TakeOutcome.Committed && take.Applications == 1 && take.Reason == StopReason.PageDelete);
        Check($"F4a ({kind}): trash.json read back from disk holds the page WITH the take's link and start tick - never a take linked only on an object that is in neither the library nor the trash",
              inBin != null && inBin.AudioFile == take.Path && inBin.AudioStartTicks == take.StartTicks && File.Exists(take.Path), inBin?.AudioFile ?? "(page not in the bin)");
        bool restored = entry != null && LibraryStore.Restore(lib, entry.Id);
        var back = lib.Notebooks.SelectMany(n => n.Sections).SelectMany(s => s.Pages).FirstOrDefault(p => p.Id == rig.PageA.Id);
        Check($"F4a ({kind}): restoring it from the trash brings the recording back with the page",
              restored && back != null && back.AudioFile == take.Path && back.AudioStartTicks == take.StartTicks);
    }

    // the counterfactual the order prevents: delete first, stop after - the bin (written at the delete) has the OLD link, the commit lands on an object that is in no file
    ResetStore(anchor); SetField("_trash", null); LibraryStore.EnableSaving();
    var rig2 = new MachineRig(Path.Combine(audio, "reverse"));
    var lib2 = rig2.Lib;
    rig2.M.Press(rig2.PageA).Sync(); rig2.WaitPhase(TakePhase.Recording);
    var take2 = rig2.M.Current!;
    LibraryStore.DeletePage(lib2, lib2.Notebooks[0], lib2.Notebooks[0].Sections[0], rig2.PageA);
    rig2.M.RequestStop(StopReason.PageSwitch)!.Sync(); rig2.WaitWorkers();
    SetField("_trash", null);
    var stale = LibraryStore.Trash.Items.FirstOrDefault()?.Page;
    Check("F4a (counterfactual, what the order prevents): a page deleted BEFORE its take is decided is in the bin without the take, although the take was committed to the object afterwards",
          take2.Outcome == TakeOutcome.Committed && rig2.PageA.AudioFile == take2.Path && stale != null && stale.AudioFile == null);
    ResetStore(anchor);
});

// ---------------------------------------------------------------------------
// ROUND 9 OF THE FOLLOW-UP (the round 8 review, verdict-round8.md: M1, R1, m1-m6). Each finding's own check and the reviewers' probes P2, P2b, P3, P4,
// P5, P7, P8 as checks, through the real TakeMachine and the real AudioRecorder seam (MachineRound9.cs). The window's side of the one delete road
// (DeleteThroughRecorderAsync, its four call lines) is held by the STRUCTURE check above and by the owner's screen run; its core is driven here.
// ---------------------------------------------------------------------------
Run("round 9 (review M1 + m1; OWNER RULING 2026-11-10 item 1): the ONE road of every delete - pending, stop and decide, THEN the delete callback, release; a Record press on a page on its way to the trash begins nothing; an undecided stop moves nothing", () =>
{
    MachineChecks.DeleteRoad(Path.Combine(scratch, "m9-road"), Check);
});

Run("round 9 (review R1; OWNER RULING 2026-11-11): a visit to the page the take is ON never stops the take - in every phase; a visit to another page still does", () =>
{
    MachineChecks.SamePage(Path.Combine(scratch, "m9-same"), Check);
});

Run("round 9 (review m2, probe P3): a microphone-lost stop is bound to the take whose capture failed, never a later take", () =>
{
    MachineChecks.MicBound(Path.Combine(scratch, "m9-mic"), Check);
});

Run("round 9 (review m3, probes P2 and P2b): never a live device with an idle machine - a start that lands after its take was given up is stopped and released at once, and no second capture begins beside it", () =>
{
    MachineChecks.LateStart(Path.Combine(scratch, "m9-late"), Check);
});

Run("round 9 (review m4, probes P4 and P5): a new take never gets a file an earlier take of this process may still write to, and a start refused because its file holds a recording deletes nothing", () =>
{
    MachineChecks.Paths(Path.Combine(scratch, "m9-paths"), Check);
});

Run("round 9 (review m5, reviewer mutant rv_m17): a take decided on its own while a shutdown waits is not judged twice - by behaviour", () =>
{
    MachineChecks.DecidedOnItsOwn(Path.Combine(scratch, "m9-own"), Check);
});

// ---------------------------------------------------------------------------
// ROUND 10 OF THE FOLLOW-UP (the round 9 review, rv9\verdict.md; OWNER RULINGS 2026-11-19): MachineRound10.cs. The window's side (the unlock asks, the
// player reopening) is held by the STRUCTURE checks in the pins section and by the owner's screen run; its decisions are driven here.
// ---------------------------------------------------------------------------
Run("round 10 (review MINOR 5 and 6, rm12 / rm13 / rm14; OWNER RULING 2026-11-19): two deletes at once - a Record press on a page of a delete that is still under way begins nothing, says the busy line and renders, also when the delete's page test throws", () =>
{
    MachineChecks.OverlapDeletes(Path.Combine(scratch, "m10-overlap"), Check);
});

Run("round 10 (review MINOR 7): the delete road looks a second time - a take that began on a page moved into the delete during the first stop is decided before anything is moved", () =>
{
    MachineChecks.SecondLook(Path.Combine(scratch, "m10-second"), Check);
});

Run("round 10 (review MINOR 1): record on P, click Q, click P again before the stop finishes - the page-switch stop reopens P's player once the take is decided", () =>
{
    MachineChecks.PlayerReopen(Path.Combine(scratch, "m10-reopen"), Check);
});

Run("round 10 (review MINOR 3; OWNER RULING 2026-11-19): the pages a delete moves and the notebook that holds an item NOW, on real library objects, and the road driven with them", () =>
{
    MachineChecks.ItemScopes(Path.Combine(scratch, "m10-scope"), Check);
});

Run("round 8 (audit F4b; ORCHESTRATOR DEFAULT 2026-11-10, the words are PARKED for the owner): a kept-off record whose page is in the trash or gone is STILL told at the next launch, once, naming the page and saying where it is", () =>
{
    var (root, anchor, data) = Case("r8-keptoff-trash");
    string audio = Path.Combine(data, "audio"); Directory.CreateDirectory(audio);
    var gone = new NotePage { Name = "Thermodynamics" };
    string take = Path.Combine(audio, $"{gone.Id}-take2.m4a");
    File.WriteAllBytes(take, new byte[300]);
    var stay = new NotePage { Name = "Other page" };
    var lib = Lib("KO", stay);
    KeptOffNotice.Keep(lib, gone.Id, take);
    var trashed = new[] { new TrashEntry { Kind = TrashItemKind.Page, Name = gone.Name, Page = gone } };
    var plan = KeptOffNotice.Prepare(lib, audio, null, trashed);
    Check("F4b: a record whose page is only in the trash is announced (before this the page was not found and the record was skipped for ever while its file stayed)",
          plan != null && plan.Entries.Count == 1 && plan.Text.Contains("Thermodynamics") && plan.Text.Contains("in the trash") && plan.Text.Contains(Path.GetFileName(take)), plan?.Text ?? "(null)");
    var secT = new Section { Name = "Physics" }; secT.Pages.Add(gone);
    var nbT = new Notebook { Name = "Year 2" }; nbT.Sections.Add(secT);
    var planS = KeptOffNotice.Prepare(lib, audio, null, new[] { new TrashEntry { Kind = TrashItemKind.Section, Name = "Physics", Section = secT } });
    var planN = KeptOffNotice.Prepare(lib, audio, null, new[] { new TrashEntry { Kind = TrashItemKind.Notebook, Name = "Year 2", Notebook = nbT } });
    Check("F4b: ...also when the page is inside a section or a notebook that is in the trash", planS != null && planS.Text.Contains("Thermodynamics") && planN != null && planN.Text.Contains("Thermodynamics"));
    var planGone = KeptOffNotice.Prepare(lib, audio, null, Array.Empty<TrashEntry>());
    Check("F4b: a record whose page is gone entirely (also emptied from the trash) is announced too, by its FILE, saying the page no longer exists",
          planGone != null && planGone.Text.Contains("no longer exists") && planGone.Text.Contains(Path.GetFileName(take)), planGone?.Text ?? "(null)");
    var two = Lib("KO2", stay);
    var other = new NotePage { Name = "Chemistry" }; string take3 = Path.Combine(audio, $"{other.Id}-take2.m4a"); File.WriteAllBytes(take3, new byte[20]);
    KeptOffNotice.Keep(two, gone.Id, take); KeptOffNotice.Keep(two, other.Id, take3);
    var planTwo = KeptOffNotice.Prepare(two, audio, null, trashed);
    Check("F4b: with several takes the ONE notice lists the one in the trash, the one whose page is gone, with their files",
          planTwo != null && planTwo.Entries.Count == 2 && planTwo.Text.Contains("(in the trash)") && planTwo.Text.Contains("no longer exists") && planTwo.Text.Contains(Path.GetFileName(take3)), planTwo?.Text ?? "(null)");
    // told ONCE: dismissed, marked, saved at that moment, never again
    int shown = 0, saved = 0; bool announcedAtSave = false;
    var libA = Lib("KO3", stay); KeptOffNotice.Keep(libA, gone.Id, take);
    bool said = KeptOffNotice.AnnounceAsync(libA, audio, t => { shown++; return Task.FromResult(true); }, () => { saved++; announcedAtSave = libA.KeptOffTakes![0].Announced; }, null, null, () => trashed).GetAwaiter().GetResult();
    bool again = KeptOffNotice.AnnounceAsync(libA, audio, t => { shown++; return Task.FromResult(true); }, () => saved++, null, null, () => trashed).GetAwaiter().GetResult();
    Check("F4b + F14: the trashed page's record is shown once, marked said, and the library is asked to SAVE at the moment of dismissal (the mark already set when the save is asked); a second launch tells nothing",
          said && !again && shown == 1 && saved == 1 && announcedAtSave && libA.KeptOffTakes![0].Announced);
    Check("F4b: nothing was deleted, moved or rewritten by telling it", File.Exists(take) && new FileInfo(take).Length == 300);
    // a record whose page is in the trash and whose file is EMPTY is not announced (it holds nothing) - the same rule as for a live page
    var emptyTake = Path.Combine(audio, $"{gone.Id}-take3.m4a"); File.WriteAllBytes(emptyTake, Array.Empty<byte>());
    var libE = Lib("KO4", stay); KeptOffNotice.Keep(libE, gone.Id, emptyTake);
    Check("F4b: a trashed page's record whose file holds no audio is not announced", KeptOffNotice.Prepare(libE, audio, null, trashed) == null);
});


// ---------------------------------------------------------------------------
// 8. WHOLE-MEMBER PINS (follow-up item 4). The substring pins above found their text and nothing else, so a one-line
//    change next to it built and stayed green (a thread guard before UiThreadCall.Dispatch re-created round 2's stuck
//    shutdown reason; one line after VeilFor offered "Keep library.json" with nothing to keep). These compare the WHOLE
//    member with the text in MemberPins.cs. Still not proof of the wiring: the SCREEN RUN is.
// ---------------------------------------------------------------------------
Run("pins: whole members (follow-up item 4)", () =>
{
    string? FindRoot(string? from)
    {
        while (from != null && !File.Exists(Path.Combine(from, "Quill.sln"))) from = Path.GetDirectoryName(from);
        return from;
    }
    string? root = FindRoot(AppContext.BaseDirectory) ?? FindRoot(Directory.GetCurrentDirectory());
    if (root == null) { Note("whole-member pins", "Quill.sln not found above the output folder; skipped"); return; }

    // from the line holding the signature to the closing brace at the same indentation (or the one line, for an
    // expression-bodied member). tools/... gen_members.py in the scratchpad does the same when the pinned text is made.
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
    Check("pin member: every pinned member was checked (" + pinned + ")", pinned == MemberPins.All.Length && pinned >= 20);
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
    Check("pin member: every pinned member was checked (" + pinned + ")", pinned == MemberPins.All.Length && pinned >= 20);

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
