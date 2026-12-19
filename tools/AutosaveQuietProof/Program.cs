// Speed round 2, step 1 (F1 + F5; owner rulings 2026-11-30) — headless proof of
// AutosavePolicy (NextDelay, QuietDelay, NoteInput) and source pins for OnViewChanged,
// OnSaveTimerTick, InkSurface and ToolWheel.

using System.Text.RegularExpressions;
using Quill.Services;
using QuillProof;

int checks = 0, failures = 0;

void Check(string label, bool ok, string detail = "")
{
    checks++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

TimeSpan S(double s) => TimeSpan.FromSeconds(s);
TimeSpan Ms(long ms) => TimeSpan.FromMilliseconds(ms);

// ---------------------------------------------------------------------------
// 1. AutosavePolicy.NextDelay + QuietDelay + NoteInput (fake clock + 0-alloc)
// ---------------------------------------------------------------------------
var db = S(1.5);
Check("next-delay: fresh change waits debounce", AutosavePolicy.NextDelay(db, TimeSpan.Zero) == db);
Check("next-delay: 9 s pending leaves 1 s of 10 s cap", AutosavePolicy.NextDelay(db, S(9)) == S(1));
Check("next-delay: 10 s pending clamps to 1 ms floor", AutosavePolicy.NextDelay(db, S(10)) == AutosavePolicy.MinDelay);
Check("constants: QuietWindow is 600 ms and MaxDelay is 10 s",
      AutosavePolicy.QuietWindow == Ms(600) && AutosavePolicy.MaxDelay == S(10));

AutosavePolicy.ClearInput();
Check("input: ClearInput resets LastInputMs to null", AutosavePolicy.LastInputMs == null);
AutosavePolicy.NoteInputAt(0);
Check("input: NoteInputAt(0) stores 0 and is distinct from null", AutosavePolicy.LastInputMs == 0);
AutosavePolicy.NoteInputAt(4321);
Check("input: NoteInputAt stores exact millisecond timestamp", AutosavePolicy.LastInputMs == 4321);
AutosavePolicy.NoteInputAt(-25);
Check("input: negative timestamp clamps to 0", AutosavePolicy.LastInputMs == 0);
AutosavePolicy.NoteInput();
Check("input: NoteInput() records non-negative monotonic clock", AutosavePolicy.LastInputMs is >= 0);

for (int i = 0; i < 64; i++) AutosavePolicy.NoteInput();
long allocBefore = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 10_000; i++) AutosavePolicy.NoteInput();
long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
Check("input: 10,000 NoteInput() calls allocate 0 bytes on the thread", allocDelta == 0, allocDelta + " B");
AutosavePolicy.ClearInput();

// Quiet vs active boundary checks
Check("quiet: no input and debounce elapsed -> save now (0)",
      AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
Check("quiet: input 600 ms ago (exact boundary) -> save now (0)",
      AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 900, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
Check("quiet: input 2500 ms ago -> save now (0)",
      AutosavePolicy.QuietDelay(nowMs: 4000, lastInputMs: 1500, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
Check("active: input 0 ms ago waits full 600 ms",
      AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1500, firstUnsavedMs: 0, debounceMs: 1500) == Ms(600));
Check("active: input 1 ms ago waits 599 ms",
      AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1499, firstUnsavedMs: 0, debounceMs: 1500) == Ms(599));
Check("active: input 250 ms ago waits 350 ms",
      AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1250, firstUnsavedMs: 0, debounceMs: 1500) == Ms(350));
Check("active: input 599 ms ago waits 1 ms",
      AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 901, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1));
Check("active: future-skewed input clamps to 600 ms wait",
      AutosavePolicy.QuietDelay(nowMs: 1500, lastInputMs: 1800, firstUnsavedMs: 0, debounceMs: 1500) == Ms(600));

// Never earlier than debounce (unless capped by MaxDelay)
Check("debounce: at 0 ms with 1500 ms debounce and no input -> waits 1500 ms",
      AutosavePolicy.QuietDelay(nowMs: 0, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1500));
Check("debounce: at 800 ms with 1500 ms debounce and quiet input -> waits 700 ms (never earlier than debounce)",
      AutosavePolicy.QuietDelay(nowMs: 800, lastInputMs: 0, firstUnsavedMs: 0, debounceMs: 1500) == Ms(700));
Check("debounce: at 1499 ms with 1500 ms debounce -> waits 1 ms",
      AutosavePolicy.QuietDelay(nowMs: 1499, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1));
Check("debounce: respects lastChangeMs for a later edit's debounce",
      AutosavePolicy.QuietDelay(nowMs: 2500, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 2000) == Ms(1000));
Check("debounce vs quiet: takes max of remaining debounce (1000 ms) and remaining quiet (400 ms)",
      AutosavePolicy.QuietDelay(nowMs: 2500, lastInputMs: 2300, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 2000) == Ms(1000));
Check("debounce vs quiet: takes max of remaining debounce (100 ms) and remaining quiet (500 ms)",
      AutosavePolicy.QuietDelay(nowMs: 3400, lastInputMs: 3300, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 2000) == Ms(500));
Check("debounce: user 500 ms setting respected when quiet",
      AutosavePolicy.QuietDelay(nowMs: 499, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 500) == Ms(1) &&
      AutosavePolicy.QuietDelay(nowMs: 500, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 500) == TimeSpan.Zero);

// Never later than the 10 s cap from firstUnsavedMs
Check("cap: at 9700 ms with input at 9650 ms (quiet wants 550 ms, cap has 300 ms left) -> clamped to 300 ms",
      AutosavePolicy.QuietDelay(nowMs: 9700, lastInputMs: 9650, firstUnsavedMs: 0, debounceMs: 1500) == Ms(300));
Check("cap: at 9999 ms with active input -> clamped to 1 ms",
      AutosavePolicy.QuietDelay(nowMs: 9999, lastInputMs: 9999, firstUnsavedMs: 0, debounceMs: 1500) == Ms(1));
Check("cap: at 10000 ms (exact cap) with active input right now -> save now (0)",
      AutosavePolicy.QuietDelay(nowMs: 10_000, lastInputMs: 10_000, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
Check("cap: past cap (15000 ms) with active input -> save now (0)",
      AutosavePolicy.QuietDelay(nowMs: 15_000, lastInputMs: 15_000, firstUnsavedMs: 0, debounceMs: 1500) == TimeSpan.Zero);
Check("cap: cap counts from firstUnsavedMs (0), clamping a later edit's debounce (lastChangeMs 9500) to 300 ms at 9700",
      AutosavePolicy.QuietDelay(nowMs: 9700, lastInputMs: null, firstUnsavedMs: 0, debounceMs: 1500, lastChangeMs: 9500) == Ms(300));

// ---------------------------------------------------------------------------
// 2. Fake-clock simulations of ScheduleSave + OnSaveTimerTick + NoteInput
// ---------------------------------------------------------------------------
(List<long> saves, long maxWaitMs, long maxUnsavedAgeMs, long minSinceLastChangeMs) SimQuiet(
    long totalMs, long debounceMs, Func<long, bool> isEditAt, Func<long, bool> isInputAt)
{
    var saves = new List<long>();
    long maxWait = 0, maxUnsavedAge = 0, minAfterChange = long.MaxValue;
    long? pendingSince = null, lastChange = null, lastInput = null, due = null;
    for (long t = 0; t <= totalMs; t++)
    {
        if (isInputAt(t)) lastInput = t;   // NoteInput: records time only, never restarts timer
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

var s1 = SimQuiet(5_000, 1500, t => t == 0, t => t == 0 || (t >= 900 && t <= 2212 && (t - 900) % 16 == 0));
Check("sim (pan across tick): waits out pan 900..2212 and saves once at 2812 (600 ms after last delta)",
      s1.saves.SequenceEqual(new[] { 2812L }), string.Join(",", s1.saves));

var s2a = SimQuiet(7_000, 1500, t => t == 0, t => t >= 1200 && t <= 4000 && (t - 1200) % 400 == 0);
Check("sim (pushed back repeatedly): input every 400 ms from 1200..4000 pushes save to 4600",
      s2a.saves.SequenceEqual(new[] { 4600L }), string.Join(",", s2a.saves));

var s2b = SimQuiet(15_000, 1500, t => t == 0, t => t % 50 == 0);
Check("sim (continuous input hits cap): saves at exact 10,000 ms, never past the cap",
      s2b.saves.SequenceEqual(new[] { 10_000L }), string.Join(",", s2b.saves));

var s2c = SimQuiet(5_000, 1500, t => t == 0, _ => false);
Check("sim (quiet after single edit): saves at exact 1500 ms debounce, never earlier",
      s2c.saves.SequenceEqual(new[] { 1500L }) && s2c.minSinceLastChangeMs >= 1500, string.Join(",", s2c.saves));

var s3 = SimQuiet(60_000, 1500, t => t % 900 == 0, t => t % 8 == 0);
var s3Grid = SimQuiet(60_000, 1500, t => t % 1000 == 0, t => t % 8 == 0);
Check("sim (60 s heavy inking + panning): >= 5 saves on 900 ms edits (6 on 1 s edits), max wait <= 10,000 ms, unsaved work age <= 10,000 ms at every instant",
      s3.saves.Count >= 5 && s3.maxWaitMs <= 10_000 && s3.maxUnsavedAgeMs <= 10_000 &&
      s3Grid.saves.SequenceEqual(new[] { 10_000L, 20_000L, 30_000L, 40_000L, 50_000L, 60_000L }) && s3Grid.maxUnsavedAgeMs <= 10_000,
      $"saves900={s3.saves.Count} maxWait={s3.maxWaitMs} maxUnsavedAge={s3.maxUnsavedAgeMs}");

var s4 = SimQuiet(30_000, 1500, _ => false, t => t % 8 == 0);
Check("sim (pan only, no edit): 0 saves over 30 s", s4.saves.Count == 0);

// ---------------------------------------------------------------------------
// 3. Source pins (F1 + F5 wiring)
// ---------------------------------------------------------------------------
string mainRaw = File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "MainWindow.xaml.cs"))!).Replace("\r\n", "\n");
string inkRaw = File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "Controls", "InkSurface.cs"))!).Replace("\r\n", "\n");
string wheelRaw = File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "Controls", "ToolWheel.cs"))!).Replace("\r\n", "\n");
string safetyRaw = File.ReadAllText(SourcePins.FindUp(Path.Combine("src", "Quill", "Services", "DataSafety.cs"))!).Replace("\r\n", "\n");

#if WIRING_w_view_saves
mainRaw = mainRaw.Replace("_zoomTimer.Start();\n        }", "_zoomTimer.Start();\n        }\n        ScheduleSave();");
#elif WIRING_w_tick_direct
mainRaw = mainRaw.Replace("_saveTimer.Tick += (_, _) => OnSaveTimerTick();", "_saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };");
#elif WIRING_w_no_canvas_feed
inkRaw = inkRaw.Replace("private void OnPointerWheel(object sender, PointerRoutedEventArgs e)\n    {\n        AutosavePolicy.NoteInput();", "private void OnPointerWheel(object sender, PointerRoutedEventArgs e)\n    {");
#elif WIRING_w_no_dial_feed
wheelRaw = wheelRaw.Replace("private void OnPressed(object sender, PointerRoutedEventArgs e)\n    {\n        if (!_on || e.Handled) return;\n        AutosavePolicy.NoteInput();", "private void OnPressed(object sender, PointerRoutedEventArgs e)\n    {\n        if (!_on || e.Handled) return;");
#elif WIRING_w_f6_decide_before_flush
mainRaw = mainRaw.Replace(
    "bool flushOk = TryFlushSurfaceTexts(\"page switch\", releasing: true, notify: false);\n            bool flushChanged = Surface.HasUnsavedFlushChange;\n            if (PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk))",
    "bool needs = PageLeaveSavePolicy.NeedsSave(unsavedBefore, false, discarded > 0, false);\n            bool flushOk = TryFlushSurfaceTexts(\"page switch\", releasing: true, notify: false);\n            if (needs)");
#elif WIRING_w_f6_drop_postload_save
mainRaw = mainRaw.Replace("if (navChanged) ScheduleSave(navigationOnly: true);", "if (navChanged) { }");
#elif WIRING_w_f6_not_releasing
mainRaw = mainRaw.Replace(
    "if (PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk))\n                SaveNow(releasing: true);",
    "if (PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk))\n                SaveNow(releasing: false);");
#elif WIRING_w_f6_drop_discard
mainRaw = mainRaw.Replace("try { discarded = Surface.DiscardEmptyBoxesOnRelease(); } catch { }", "discarded = 0;");
#elif WIRING_w_f6_flush_no_flag
inkRaw = inkRaw.Replace("if (!string.Equals(model.Rtf, toStore, StringComparison.Ordinal))\n                        HasUnsavedFlushChange = true;", "_ = toStore;");
#elif WIRING_w_f6_schedule_before_load
mainRaw = mainRaw.Replace("Surface.LoadPage(page);", "ScheduleSave();\n        Surface.LoadPage(page);");
#elif WIRING_w_f6_reset_latch_on_flush
inkRaw = inkRaw.Replace("public void FlushTexts(bool releasing)\n    {\n        if (_page == null) return;", "public void FlushTexts(bool releasing)\n    {\n        HasUnsavedFlushChange = false;\n        if (_page == null) return;");
#elif WIRING_w_f6_no_clear_latch
mainRaw = mainRaw.Replace("        _hasContentChange = false;\n        Surface.ClearUnsavedFlushChange();", "        _hasContentChange = false;");
#elif WIRING_w_f6_no_content_flag
mainRaw = mainRaw.Replace("if (!navigationOnly) _hasContentChange = true;", "_ = navigationOnly;");
#elif WIRING_w_f6_format_no_save
mainRaw = mainRaw.Replace("if (s != null) { s.CharacterFormat.Bold = FormatEffect.Toggle; ScheduleSave(); }", "if (s != null) s.CharacterFormat.Bold = FormatEffect.Toggle;");
#endif

int ov0 = mainRaw.IndexOf("    private void OnViewChanged()\n", StringComparison.Ordinal);
int ov1 = ov0 < 0 ? -1 : mainRaw.IndexOf("\n    }\n", ov0, StringComparison.Ordinal);
string ovRaw = ov0 < 0 || ov1 < 0 ? "" : mainRaw.Substring(ov0, ov1 - ov0 + 6);
string ov = Regex.Replace(Regex.Replace(ovRaw, @"/\*[\s\S]*?\*/", ""), @"//[^\n]*", "");
var ovStarts = Regex.Matches(ov, @"\b([A-Za-z_][A-Za-z0-9_]*)\.Start\s*\(")
    .Cast<Match>().Select(m => m.Groups[1].Value).ToList();
var ovCalls = Regex.Matches(ov, @"\b((?:[A-Za-z_][A-Za-z0-9_]*\s*\.\s*)*[A-Za-z_][A-Za-z0-9_]*)\s*\(")
    .Cast<Match>().Select(m => Regex.Replace(m.Groups[1].Value, @"\s+", ""))
    .Where(c => c != "if" && c != "while" && c != "for" && c != "foreach" && c != "switch" && c != "lock" && c != "using" && c != "catch" && c != "OnViewChanged").ToList();
var ovTimers = Regex.Matches(ov, @"\b[A-Za-z0-9_]*[Tt]imer\b")
    .Cast<Match>().Select(m => m.Value).ToList();
Check("pin F1: MainWindow.OnViewChanged calls only Math.Round, FadeIn, _zoomTimer.Stop/Start and schedules no save or settings write",
      ov.Length > 50 && ovStarts.All(s => s == "_zoomTimer") &&
      ovCalls.All(c => c == "Math.Round" || c == "FadeIn" || c == "_zoomTimer.Stop" || c == "_zoomTimer.Start") &&
      ovTimers.All(x => x == "_zoomTimer") &&
      !ov.Contains("ScheduleSave") && !ov.Contains("SaveNow") && !ov.Contains("PersistSettings") &&
      !ov.Contains("LibraryStore") && !ov.Contains("_library") && !ov.Contains("Save") && !ov.Contains("Persist") && !ov.Contains("Flush") && !ov.Contains("_saveTimer"),
      "calls: " + string.Join(", ", ovCalls));

string mainCode = SourcePins.Code(mainRaw);
string inkCode = SourcePins.Code(inkRaw);
string wheelCode = SourcePins.Code(wheelRaw);
string safetyCode = SourcePins.Code(safetyRaw);

Check("pin F5: _saveTimer.Tick routes through OnSaveTimerTick (no direct SaveNow on tick)",
      mainRaw.Contains("_saveTimer.Tick += (_, _) => OnSaveTimerTick();") &&
      !mainRaw.Contains("_saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };"));

var tickPin = SourcePins.PinIn(mainCode, "private void OnSaveTimerTick()",
    "_saveTimer.Stop();",
    "if (_pendingSinceTs is long sinceTs)",
    "AutosavePolicy.QuietDelay(nowMs, AutosavePolicy.LastInputMs, firstUnsavedMs, debounceMs, lastChangeMs);",
    "if (wait > TimeSpan.Zero)",
    "_saveTimer.Interval = wait;",
    "_saveTimer.Start();",
    "return;",
    "SaveNow();");
Check("pin F5: OnSaveTimerTick asks AutosavePolicy.QuietDelay, re-arms when wait > 0, else calls SaveNow", tickPin.Ok, tickPin.Why);

var schedFwdPin = mainRaw.Contains("private void ScheduleSave() => ScheduleSave(navigationOnly: false);");
var schedPin = SourcePins.PinIn(mainCode, "private void ScheduleSave(bool navigationOnly)",
    "if (!_libraryReady) return;",
    "if (!navigationOnly) _hasContentChange = true;",
    "LibraryStore.PersistSettings(_library);",
    "_pendingSinceTs ??= now;",
    "_lastChangeTs = now;",
    "AutosavePolicy.NextDelay(");
Check("pin F5+F6: ScheduleSave() forwards with navigationOnly: false; ScheduleSave(bool) sets _hasContentChange when !navigationOnly, records _pendingSinceTs/_lastChangeTs and arms NextDelay",
      schedFwdPin && schedPin.Ok, schedPin.Why);

Check("pin F5: InkSurface feeds AutosavePolicy.NoteInput() in all 6 canvas pointer/wheel/manip handlers",
      SourcePins.PinIn(inkCode, "private void OnPointerPressed(object sender, PointerRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      SourcePins.PinIn(inkCode, "private void OnPointerMoved(object sender, PointerRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      SourcePins.PinIn(inkCode, "private void OnPointerReleased(object sender, PointerRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      SourcePins.PinIn(inkCode, "private void OnPointerWheel(object sender, PointerRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      SourcePins.PinIn(inkCode, "private void OnManipStarted(object sender, ManipulationStartedRoutedEventArgs e)", "if (_touchPanActive) AutosavePolicy.NoteInput();").Ok &&
      SourcePins.PinIn(inkCode, "private void OnManipDelta(object sender, ManipulationDeltaRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      Regex.Matches(inkRaw, @"\bAutosavePolicy\.NoteInput\(\);").Count == 6);

Check("pin F5: ToolWheel feeds AutosavePolicy.NoteInput() in OnPressed, OnMoved, OnReleased, PointerWheelChanged and ValueChanged",
      SourcePins.PinIn(wheelCode, "private void OnPressed(object sender, PointerRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      SourcePins.PinIn(wheelCode, "private void OnMoved(object sender, PointerRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      SourcePins.PinIn(wheelCode, "private void OnReleased(object sender, PointerRoutedEventArgs e)", "AutosavePolicy.NoteInput();").Ok &&
      wheelRaw.Contains("_shield.PointerWheelChanged += (_, _) => { if (_on) AutosavePolicy.NoteInput(); };") &&
      wheelRaw.Contains("_popover.ValueChanged += () => { AutosavePolicy.NoteInput(); Refresh(); };") &&
      Regex.Matches(wheelRaw, @"\bAutosavePolicy\.NoteInput\(\);").Count == 5);

Check("pin F5: NoteInputAt mentions no timer or heap allocation",
      SourcePins.AbsentIn(safetyCode, "public static void NoteInputAt(long nowMs)", "new", "Timer", "Dispatcher").Ok);

// ---------------------------------------------------------------------------
// 4. Speed round 2, step 2 (F6): PageLeaveSavePolicy unit checks + simulations + pins
// ---------------------------------------------------------------------------
Check("f6 policy: plain look (all false) skips departure save",
      !PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: false, emptyBoxesDiscarded: false, flushFailed: false));
Check("f6 policy: unsavedBefore alone flips NeedsSave to true",
      PageLeaveSavePolicy.NeedsSave(unsavedBefore: true, flushChanged: false, emptyBoxesDiscarded: false, flushFailed: false));
Check("f6 policy: flushChanged alone flips NeedsSave to true",
      PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: true, emptyBoxesDiscarded: false, flushFailed: false));
Check("f6 policy: emptyBoxesDiscarded alone flips NeedsSave to true",
      PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: false, emptyBoxesDiscarded: true, flushFailed: false));
Check("f6 policy: flushFailed alone flips NeedsSave to true",
      PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: false, emptyBoxesDiscarded: false, flushFailed: true));
Check("f6 policy: 2-arg defaults behave identically",
      !PageLeaveSavePolicy.NeedsSave(false, false) &&
      PageLeaveSavePolicy.NeedsSave(true, false) &&
      PageLeaveSavePolicy.NeedsSave(false, true) &&
      PageLeaveSavePolicy.NeedsSave(true, true));
bool all16Ok = true;
for (int mask = 0; mask < 16; mask++)
{
    bool u = (mask & 1) != 0, f = (mask & 2) != 0, e = (mask & 4) != 0, x = (mask & 8) != 0;
    if (PageLeaveSavePolicy.NeedsSave(u, f, e, x) != (mask != 0)) all16Ok = false;
}
Check("f6 policy: exhaustive 16-row truth table matches (unsavedBefore || flushChanged || emptyBoxesDiscarded || flushFailed)", all16Ok);

// State-machine simulation of SwitchToPageInternal + ScheduleSave + Autosave
{
    bool hasContentChange = false;
    long? pendingSince = null, lastChange = null, due = null;
    int departureSaves = 0, autosaves = 0;

    void SimSchedule(long t, bool navigationOnly)
    {
        if (!navigationOnly) hasContentChange = true;
        pendingSince ??= t;
        lastChange = t;
        due = t + (long)AutosavePolicy.NextDelay(TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(t - pendingSince.Value)).TotalMilliseconds;
    }
    void SimSaveNow()
    {
        pendingSince = null;
        lastChange = null;
        hasContentChange = false;
        due = null;
    }
    void SimSwitch(long t, bool flushChanged = false, bool emptyDiscarded = false, bool flushFailed = false)
    {
        bool unsavedBefore = hasContentChange;
        if (PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, emptyDiscarded, flushFailed))
        {
            departureSaves++;
            SimSaveNow();
        }
        SimSchedule(t, navigationOnly: true);
    }
    void AdvanceTo(long targetT)
    {
        while (due != null && due.Value <= targetT)
        {
            long tick = due.Value;
            var wait = AutosavePolicy.QuietDelay(tick, null, pendingSince!.Value, 1500, lastChange);
            if (wait > TimeSpan.Zero) due = tick + (long)wait.TotalMilliseconds;
            else { autosaves++; SimSaveNow(); }
        }
    }

    // Rapid clean flips (A -> B -> C -> D at 500 ms spacing): 0 departure saves, 1 debounced autosave
    SimSwitch(0);
    AdvanceTo(500); SimSwitch(500);
    AdvanceTo(1000); SimSwitch(1000);
    AdvanceTo(5000);
    Check("f6 sim (rapid clean flips): 0 departure saves across 3 switches, 1 merged debounced save after settling",
          departureSaves == 0 && autosaves == 1 && pendingSince == null && !hasContentChange,
          $"dep={departureSaves} auto={autosaves}");

    // Edit on page, switch, then clean switch: 1 departure save, then 0 departure saves
    departureSaves = 0; autosaves = 0;
    SimSchedule(6000, navigationOnly: false);
    AdvanceTo(6400); SimSwitch(6400);
    AdvanceTo(6800); SimSwitch(6800);
    AdvanceTo(10000);
    Check("f6 sim (edit then two switches): 1 departure save on leaving edited page, 0 on leaving clean page, 1 debounced save for nav",
          departureSaves == 1 && autosaves == 1 && pendingSince == null && !hasContentChange,
          $"dep={departureSaves} auto={autosaves}");

    // Clean page with live text flush change, empty-box sweep, or failed flush: each forces 1 departure save
    departureSaves = 0; autosaves = 0;
    SimSwitch(11000, flushChanged: true); AdvanceTo(13000);
    SimSwitch(14000, emptyDiscarded: true); AdvanceTo(16000);
    SimSwitch(17000, flushFailed: true); AdvanceTo(20000);
    Check("f6 sim (flushChanged / emptyDiscarded / flushFailed on clean page): each triggers 1 departure save",
          departureSaves == 3 && !hasContentChange && pendingSince == null,
          $"dep={departureSaves}");
}

// Two-flush simulation of SwitchToPageUserAsync (GateLeaveCurrentPageAsync non-releasing flush
// followed by SwitchToPageInternal releasing flush): proves HasUnsavedFlushChange latch survives
// the second flush when model.Rtf was already updated by pass 1, and resets only after SaveNow.
{
    string modelRtf = @"{\rtf1 plain}";
    bool hasUnsavedFlushChange = false;
    int depSaves = 0;

    void SimFlushBox(string toStore)
    {
        if (!string.Equals(modelRtf, toStore, StringComparison.Ordinal))
            hasUnsavedFlushChange = true;
        modelRtf = toStore;
    }

    // User switches via SwitchToPageUserAsync after an unscheduled RichEditBox format edit:
    // Pass 1 (GateLeaveCurrentPageAsync): FlushTexts(releasing: false) writes modelRtf and latches true.
    SimFlushBox(@"{\rtf1\b bold}");
    bool latchedAfterGate = hasUnsavedFlushChange;
    // Pass 2 (SwitchToPageInternal): FlushTexts(releasing: true) sees modelRtf == toStore.
    SimFlushBox(@"{\rtf1\b bold}");
    bool latchedAtDeparture = hasUnsavedFlushChange;
    if (PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: hasUnsavedFlushChange, emptyBoxesDiscarded: false, flushFailed: false))
    {
        depSaves++;
        hasUnsavedFlushChange = false;   // SaveNow -> ClearUnsavedFlushChange()
    }
    // Next switch with no edits: latch is clear, 0 departure saves.
    SimFlushBox(@"{\rtf1\b bold}");
    if (PageLeaveSavePolicy.NeedsSave(unsavedBefore: false, flushChanged: hasUnsavedFlushChange, emptyBoxesDiscarded: false, flushFailed: false))
        depSaves++;

    Check("f6 sim (two-flush gate + departure): latch set by GateLeaveCurrentPageAsync survives SwitchToPageInternal's second flush, triggers 1 departure save, and clears only on SaveNow",
          latchedAfterGate && latchedAtDeparture && depSaves == 1 && !hasUnsavedFlushChange,
          $"gate={latchedAfterGate} dep={latchedAtDeparture} saves={depSaves}");
}

// F6 source pins on MainWindow.SwitchToPageInternal, SaveNow, ScheduleSave, Format Bar handlers, InkSurface.FlushTexts & LoadPage
var swBody = SourcePins.Member(mainCode, "private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)");
int IndexSw(string needle) => swBody?.IndexOf(SourcePins.Squash(needle), StringComparison.Ordinal) ?? -1;
int iDiscard = IndexSw("Surface.DiscardEmptyBoxesOnRelease()");
int iFlush = IndexSw("TryFlushSurfaceTexts(\"page switch\", releasing: true, notify: false)");
int iFlushChanged = IndexSw("Surface.HasUnsavedFlushChange");
int iDecide = IndexSw("PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk)");
int iSave = IndexSw("SaveNow(releasing: true);");
int iClearTok = IndexSw("_textFlushNotice.ClearDepartureTokens();");
int iLoad = IndexSw("Surface.LoadPage(page);");
int iRecent = IndexSw("LibraryStore.RecordRecent(_library, nb, sec, page);");
int iLastId = IndexSw("_library.LastPageId = page.Id;");
int iPostSched = IndexSw("ScheduleSave(navigationOnly: true);");

Check("pin F6: SwitchToPageInternal runs empty-box sweep and releasing text flush BEFORE PageLeaveSavePolicy.NeedsSave, then SaveNow(releasing: true) before ClearDepartureTokens and LoadPage",
      swBody != null &&
      iDiscard > 0 && iFlush > iDiscard && iFlushChanged > iFlush && iDecide > iFlushChanged &&
      iSave > iDecide && iClearTok > iSave && iLoad > iClearTok,
      $"discard={iDiscard} flush={iFlush} changed={iFlushChanged} decide={iDecide} save={iSave} tok={iClearTok} load={iLoad}");

string swBeforeLoad = swBody != null && iLoad > 0 ? swBody.Substring(0, iLoad) : "";
string swAfterLoad = swBody != null && iLoad > 0 ? swBody.Substring(iLoad) : "";
int schedBeforeLoadCount = SourcePins.Count(swBeforeLoad, "ScheduleSave(");
int schedAfterLoadCount = SourcePins.Count(swAfterLoad, "ScheduleSave(");
Check("pin F6: SwitchToPageInternal has 0 ScheduleSave calls before LoadPage and exactly 1 merged ScheduleSave(navigationOnly: true) after LoadPage (after RecordRecent and LastPageId)",
      swBody != null &&
      schedBeforeLoadCount == 0 && schedAfterLoadCount == 1 &&
      iRecent > iLoad && iLastId > iLoad && iPostSched > iRecent && iPostSched > iLastId,
      $"before={schedBeforeLoadCount} after={schedAfterLoadCount} recent={iRecent} lastId={iLastId} sched={iPostSched}");

Check("pin F6: navigationOnly: true appears in MainWindow.xaml.cs only once (the post-load recents+LastPageId call); SaveNow clears _hasContentChange and Surface.ClearUnsavedFlushChange() only after LibraryStore.Save",
      SourcePins.Count(mainCode, "navigationOnly: true") == 1 &&
      SourcePins.PinIn(mainCode, "private void SaveNow(bool releasing = false, bool allowNotice = true)",
          "() => LibraryStore.Save(_library),",
          "_pendingSinceTs = null;",
          "_hasContentChange = false;",
          "Surface.ClearUnsavedFlushChange();").Ok);

Check("pin F6: InkSurface.FlushTexts latches HasUnsavedFlushChange = true without resetting it at entry, ClearUnsavedFlushChange is the single false assignment, DiscardEmptyBoxesOnRelease latches when discarding, and LoadPage runs EndOilGesture + OpenPaintForPage",
      !inkCode.Contains("LastFlushChanged", StringComparison.Ordinal) &&
      SourcePins.AbsentIn(inkCode, "public void FlushTexts(bool releasing)", "HasUnsavedFlushChange = false", "ClearUnsavedFlushChange").Ok &&
      SourcePins.Count(inkCode, "HasUnsavedFlushChange = false;") == 1 &&
      inkCode.Contains(SourcePins.Squash("public void ClearUnsavedFlushChange() => HasUnsavedFlushChange = false;"), StringComparison.Ordinal) &&
      SourcePins.PinIn(inkCode, "public void FlushTexts(bool releasing)",
          "if (!string.Equals(model.Rtf, toStore, StringComparison.Ordinal))",
          "HasUnsavedFlushChange = true;",
          "model.Rtf = toStore;").Ok &&
      SourcePins.PinIn(inkCode, "public int DiscardEmptyBoxesOnRelease()",
          "if (discarded > 0) HasUnsavedFlushChange = true;",
          "return discarded;").Ok &&
      SourcePins.PinIn(inkCode, "public void LoadPage(NotePage page)",
          "EndOilGesture(GestureEnd.PageSwitch);",
          "OpenPaintForPage(page);").Ok);

string[] formatSigs =
{
    "private void FormatBold_Click(object sender, RoutedEventArgs e)",
    "private void FormatItalic_Click(object sender, RoutedEventArgs e)",
    "private void FormatUnderline_Click(object sender, RoutedEventArgs e)",
    "private void FormatStrike_Click(object sender, RoutedEventArgs e)",
    "private void FormatSuper_Click(object sender, RoutedEventArgs e)",
    "private void FormatSub_Click(object sender, RoutedEventArgs e)",
    "private void TextColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)",
    "private void HighlightPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)",
    "private void ClearHighlight_Click(object sender, RoutedEventArgs e)",
    "private void FormatBullets_Click(object sender, RoutedEventArgs e)",
    "private void FormatIndent_Click(object sender, RoutedEventArgs e)",
    "private void FormatOutdent_Click(object sender, RoutedEventArgs e)",
    "private void FormatChecklist_Click(object sender, RoutedEventArgs e)",
    "private async void FormatLink_Click(object sender, RoutedEventArgs e)",
    "private void SetAlignment(ParagraphAlignment alignment)",
    "private void FontCombo_Changed(object sender, SelectionChangedEventArgs e)",
    "private void ApplyFontSize(float size)",
    "private void StyleCombo_Changed(object sender, SelectionChangedEventArgs e)",
    "private void StyleChip_Click(object sender, RoutedEventArgs e)",
    "private void SetSelectionFont(string font)",
    "private void SetSelectionSize(string sizeStr)",
};
var missingFormatSched = formatSigs.Where(sig => !SourcePins.PinIn(mainCode, sig, "ScheduleSave();").Ok).ToList();
Check("pin F6: all 21 Format Bar and selection-format handlers in MainWindow schedule save, and InkSurface raises text content change on URL linkify, Ctrl format shortcuts and flyout/blur diffs",
      missingFormatSched.Count == 0 &&
      SourcePins.PinIn(inkCode, "private static bool LinkifyBox(RichEditBox box)",
          "range.Link =",
          "linked = true;",
          "return linked;").Ok &&
      SourcePins.PinIn(inkCode, "private void BuildTextUi(TextElement t)",
          "box.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(",
          "if (LinkifyBox(box)) RaiseTextContentChanged();",
          "NoteBoxChangedSinceReach(t.Id, box, t.Rtf);").Ok,
      missingFormatSched.Count == 0 ? "21/21 format handlers + LinkifyBox/KeyDown/NoteBoxChangedSinceReach" : "missing: " + string.Join(", ", missingFormatSched));

Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {checks} CHECKS PASSED" : $"{failures} OF {checks} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
