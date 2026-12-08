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

var schedPin = SourcePins.PinIn(mainCode, "private void ScheduleSave()",
    "LibraryStore.PersistSettings(_library);",
    "_pendingSinceTs ??= now;",
    "_lastChangeTs = now;",
    "AutosavePolicy.NextDelay(");
Check("pin F5: ScheduleSave records _pendingSinceTs and _lastChangeTs and arms NextDelay", schedPin.Ok, schedPin.Why);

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

Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {checks} CHECKS PASSED" : $"{failures} OF {checks} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
