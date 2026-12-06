using Quill.Services;
using static QuillProof.SourcePins;

// =====================================================================
// §59.6 (TODO 8.23): an image on the page draws with the page, and nothing
// the load does can reach App.UnhandledException.
//
//   Part A  launch sequences on a simulated clock, through the SHIPPED
//           BitmapLoadGate and a restatement of the three InkSurface methods
//           that drive it (RequestBitmap, RepaintIfOwed, OnCanvasDeviceReady).
//   Part B  the gate's own answers, one by one.
//   Part C  source pins (tools/Shared/SourcePins.cs): they catch the
//           deletion of the calls that drive the gate and gross edits to
//           them, nothing more. Whether Win2D behaves as modelled, and
//           whether the image draws with the page, is the screen run's.
//
// Win2D is NOT run. The control is a model: "ready" is a device plus being in
// the tree, a draw needs a repaint to be asked for, and Invalidate can be told
// to throw - which is what run 26's crash.log shows it did. Why it threw is
// not established (CONCEPTS-REF 59.6).
// =====================================================================

int fails = 0, checks = 0;
void Check(string name, bool ok, string detail = "")
{
    checks++;
    if (ok) return;
    fails++;
    Console.WriteLine($"  FAIL  {name}{(detail.Length > 0 ? "  :: " + detail : "")}");
}

#if NEGATIVE_LAUNCH
Console.WriteLine("NEGATIVE CONTROL: the pre-fix RequestBitmap");
#endif

// ---------------------------------------------------------------------
// Part A - launch sequences
// ---------------------------------------------------------------------
Console.WriteLine("Part A: launch sequences");

// A1: run 26's launch. The page opens, the first draw finds the image
// missing and asks for it, the load takes 200 ms, and the Invalidate after it
// throws once. Nothing else repaints until 5 s (the image "appeared later").
{
    var s = new Sim { InvalidateFailures = 1, LoadMs = 200 };
    s.At(0, s.Draw);
    s.At(5000, s.Draw);   // an unrelated repaint, long after
    s.Run(6000);
    Check("A1 run 26's launch: the image is drawn well inside 3.5 s", s.FirstImageAt is <= 500, $"first drawn at {s.FirstImageAt?.ToString() ?? "never"} ms");
    Check("A1b nothing reaches App.UnhandledException", s.Escaped == 0, $"{s.Escaped} escaped");
    Console.WriteLine($"  A1: image first drawn at {s.FirstImageAt?.ToString() ?? "never"} ms of simulated time, {s.Escaped} exception(s) escaped");
}
// A2: Invalidate fails three times in a row.
{
    var s = new Sim { InvalidateFailures = 3, LoadMs = 200 };
    s.At(0, s.Draw);
    s.Run(6000);
    Check("A2 three failing repaints: drawn inside 1 s", s.FirstImageAt is <= 1000, $"first drawn at {s.FirstImageAt?.ToString() ?? "never"} ms");
    Check("A2b nothing escapes", s.Escaped == 0, $"{s.Escaped} escaped");
}
// A3: Win2D replaces the device while the image is loading.
{
    var s = new Sim { LoadMs = 300 };
    s.At(0, s.Draw);
    s.At(100, s.NewDevice);
    s.Run(3000);
    Check("A3 device replaced mid-load: the image is drawn", s.FirstImageAt != null, "never drawn");
    Check("A3b no bitmap of the dead device is ever drawn", s.DeadDeviceDraws == 0, $"{s.DeadDeviceDraws} dead-device draws");
}
// A4: the device goes away during the load and comes back a second later.
{
    var s = new Sim { LoadMs = 300 };
    s.At(0, s.Draw);
    s.At(100, s.LoseDevice);
    s.At(1000, s.NewDevice);
    s.Run(4000);
    Check("A4 device lost mid-load and back at 1 s: drawn after it returns", s.FirstImageAt is >= 1000 and <= 1700, $"first drawn at {s.FirstImageAt?.ToString() ?? "never"} ms");
    Check("A4b no dead-device draw, nothing escapes", s.DeadDeviceDraws == 0 && s.Escaped == 0, $"dead {s.DeadDeviceDraws}, escaped {s.Escaped}");
}
// A5: a device replacement with the image already cached (a GPU reset).
{
    var s = new Sim { LoadMs = 100 };
    s.At(0, s.Draw);
    s.At(1000, s.NewDevice);
    s.At(1016, s.Draw);
    s.Run(3000);
    Check("A5 after a device reset the image is reloaded, not drawn from the dead device",
          s.DeadDeviceDraws == 0 && s.Loads == 2 && s.LastImageAt >= 1000, $"dead {s.DeadDeviceDraws}, loads {s.Loads}, last drawn {s.LastImageAt}");
}
// A6: the image file is missing. A placeholder, and no reload on every frame.
{
    var s = new Sim { LoadMs = 50, FileOk = false };
    for (int t = 0; t < 2000; t += 100) s.At(t, s.Draw);
    s.Run(3000);
    Check("A6 a missing file is loaded once, not on every draw", s.Loads == 1, $"{s.Loads} loads");
    Check("A6b and never drawn as an image", s.FirstImageAt == null);
}
// A7: §59.14 - Invalidate fails for almost 5 s and NOTHING else repaints (no
// device, no Loaded). Round 1 gave up after 20 x 100 ms and the image waited
// for an unrelated repaint; now the retries slow down and never stop, so the
// image arrives within one slow interval of Invalidate working again, and
// crash.log gains one line for the whole run of failures.
{
    var s = new Sim { InvalidateFailures = 1000, LoadMs = 100 };
    s.At(0, s.Draw);
    s.At(4900, () => s.InvalidateFailures = 0);
    s.Run(12000);
#if NEGATIVE_LAUNCH
    int slow = 1000, fast = 20;
#else
    int slow = BitmapLoadGate.SlowRetryMs, fast = BitmapLoadGate.FastRetries;
#endif
    Check("A7 retries never give up: drawn within one slow interval of Invalidate working again",
          s.FirstImageAt is >= 4900 && s.FirstImageAt <= 4900 + slow + 100, $"first drawn at {s.FirstImageAt?.ToString() ?? "never"} ms");
    int early = s.InvalidateAttemptsBefore(100 + (fast + 1) * 100 + 50);
    int late = s.InvalidateAttemptsBefore(4900) - early;
    Check("A7b the first attempts are fast, then about one a second",
          early <= fast + 2 && late <= (4900 - (100 + (fast + 1) * 100)) / slow + 1, $"{early} fast, {late} after");
    Check("A7c one crash.log line for the whole run of failures", s.Logs == 1, $"{s.Logs} lines");
}
// A8: a second run of failures after a repaint went through is logged once
// more (one line per run), and its retries start fast again.
{
    var s = new Sim { InvalidateFailures = 2, LoadMs = 100 };
    s.At(0, s.Draw);
    s.At(2000, s.NewDevice);
    s.At(2001, () => s.InvalidateFailures = 3);
    s.Run(6000);
    Check("A8 two runs of failures: two log lines, image drawn after each",
          s.Logs == 2 && s.LastImageAt >= 2000 && s.LastImageAt <= 2600, $"{s.Logs} lines, last drawn {s.LastImageAt}");
}

// ---------------------------------------------------------------------
// Part B - the gate's own answers
// ---------------------------------------------------------------------
Console.WriteLine("Part B: the gate");
{
    var g = new BitmapLoadGate();
    Check("B1 no device: wait, load nothing, owe a repaint",
          g.Request("a", false, false, 0) == BitmapLoadGate.Start.WaitForDevice && !g.IsLoading("a") && g.RepaintOwed);
    Check("B2 a repaint is not taken while the control is not ready", !g.TakeRepaint(false) && g.RepaintOwed);
    Check("B3 ready: the repaint is taken once", g.TakeRepaint(true) && !g.TakeRepaint(true));
    Check("B4 ready: load", g.Request("a", false, true, 0) == BitmapLoadGate.Start.Load && g.IsLoading("a"));
    Check("B5 a second request while loading is skipped", g.Request("a", false, true, 0) == BitmapLoadGate.Start.Skip);
    Check("B6 same device, success: keep", g.Finished("a", true, true, 0) == BitmapLoadGate.Outcome.Keep && g.RepaintOwed);
    Check("B7 cached: skipped", g.Request("a", true, true, 0) == BitmapLoadGate.Start.Skip);
    g.Request("b", false, true, 0);
    Check("B8 same device, the file failed: keep the failure", g.Finished("b", false, true, 0) == BitmapLoadGate.Outcome.KeepFailure);
    g.Request("c", false, true, 0);
    Check("B9 the device changed during the load: retry, cache nothing", g.Finished("c", true, true, 1) == BitmapLoadGate.Outcome.Retry);
    g.Request("d", false, true, 1);
    Check("B10 the device went during the load: retry", g.Finished("d", false, false, 1) == BitmapLoadGate.Outcome.Retry);
    g.TakeRepaint(true);
    var delays = new List<int>();
    int logged = 0;
    for (int k = 0; k < 200; k++)
    {
        if (g.RepaintFailed()) logged++;
        delays.Add(g.RetryDelayMs);
    }
    Check("B11 failed repaints never give up: the first FastRetries retry fast, every later one slow, and the debt stands",
          delays.Take(BitmapLoadGate.FastRetries).All(d => d == BitmapLoadGate.FastRetryMs) &&
          delays.Skip(BitmapLoadGate.FastRetries).All(d => d == BitmapLoadGate.SlowRetryMs) &&
          BitmapLoadGate.SlowRetryMs > BitmapLoadGate.FastRetryMs && g.RepaintOwed,
          string.Join(",", delays.Take(24)));
    Check("B11b only the first failure of a run is logged", logged == 1, $"{logged}");
    g.TakeRepaint(true); g.RepaintDone();
    Check("B12 a repaint that goes through resets the count, and the next failure is logged again",
          g.FailedRepaints == 0 && g.RepaintFailed() && g.RetryDelayMs == BitmapLoadGate.FastRetryMs);
    g.TakeRepaint(true); g.RepaintDone();
    g.Request("e", false, true, 1); g.Forget("e");
    Check("B13 a path that left the page is forgotten", !g.IsLoading("e"));
}

// ---------------------------------------------------------------------
// Part C - source pins
// ---------------------------------------------------------------------
// §59.11: through tools/Shared/SourcePins.cs - comments (doc comments
// included) and #if false blocks removed, each needle anchored to the member
// that must hold it, in order. Round 2 replaced a regex that stripped only
// line comments and, for C7 and C8, searched the whole file. A pin catches
// the DELETION of a wired call and GROSS edits to it; it runs nothing and
// does not catch an edit that leaves the pinned text standing. The screen run
// is the wiring gate.
Console.WriteLine("Part C: source pins (deletion and gross edits only)");
var ink = CodeOf("src", "Quill", "Controls", "InkSurface.cs");
void Pin(string label, string member, params string[] inOrder)
{
    var (ok, why) = PinIn(ink, member, inOrder);
    Check(label, ok, why);
}
const string ReqSig = "private async void RequestBitmap(string path)";
const string RepSig = "private void RepaintIfOwed()";
Pin("C1 RequestBitmap asks the gate before loading, lets it decide what is cached, and repaints through the dispatcher",
    ReqSig,
    "if (_bitmapGate.Request(path, _bitmaps.ContainsKey(path), CanvasReady, generation) != BitmapLoadGate.Start.Load) return;",
    "b = await CanvasBitmap.LoadAsync(_canvas, path); ok = true;",   // §59.19: round 2 review's D2
    "switch (_bitmapGate.Finished(path, ok, CanvasReady, _deviceGeneration))",
    "DispatcherQueue.TryEnqueue(RepaintIfOwed);");
{
    var (ok, why) = AbsentIn(ink, ReqSig, "_canvas.Invalidate(", "Invalidate();");
    Check("C2 RequestBitmap never calls Invalidate itself", ok, why);
    // §59.19 (round 2 review's D2, and its additive twin): a load is 'ok' in
    // exactly one place, right after LoadAsync returns.
    int oks = Member(ink, ReqSig) is { } body ? Count(body, "ok = true;") : -1;
    Check("C2b RequestBitmap sets ok = true exactly once", oks == 1, $"{oks}");
}
Pin("C3 RepaintIfOwed calls Invalidate only inside its try, only when the gate says so; a failure logs only when the gate says so, then retries",
    RepSig,
    "if (!_bitmapGate.TakeRepaint(CanvasReady)) return;",
    "try { _canvas.Invalidate(); _bitmapGate.RepaintDone(); }",
    "catch (Exception ex) { if (_bitmapGate.RepaintFailed()) {",
    "System.IO.File.AppendAllText(",
    "} ScheduleRepaintRetry(); }");
{
    string rep = Member(ink, RepSig) ?? "";
    Check("C4 RepaintIfOwed writes crash.log in one place and calls Invalidate once",
          Count(rep, "AppendAllText(") == 1 && Count(rep, "Invalidate(") == 1,
          $"{Count(rep, "AppendAllText(")} writes, {Count(rep, "Invalidate(")} Invalidates");
}
Pin("C5 the retry timer re-runs RepaintIfOwed after the gate's current delay",
    "private void ScheduleRepaintRetry()",
    "_repaintRetry.Tick += (_, _) => RepaintIfOwed();",
    "_repaintRetry.Stop();",
    "_repaintRetry.Interval = TimeSpan.FromMilliseconds(_bitmapGate.RetryDelayMs);",
    "_repaintRetry.Start();");
Pin("C6 a different device drops every cached bitmap and owes a repaint",
    "private void OnCanvasDeviceReady()",
    "if (now != null && _lastDevice != null && !ReferenceEquals(now, _lastDevice)) { _deviceGeneration++;",
    "_bitmaps.Clear(); _bitmapGate.DeviceReplaced(); }",
    "DispatcherQueue.TryEnqueue(RepaintIfOwed);");
Pin("C7 CreateResources and the control's Loaded both pay the debt",
    "public InkSurface()",
    "_canvas.CreateResources += (_, args) =>",
    "PaperTextures.SetDisplayDpi(_canvas.Dpi); OnCanvasDeviceReady(); };",
    "_canvas.Loaded += (_, _) => OnCanvasDeviceReady();");
Check("C8 the old loading set is gone", Count(ink, "_bitmapLoading") == 0);
// The pin helper itself: a doc comment or #if false must not satisfy a pin.
{
    string probe = "class K { /// <see cref=\"RepaintIfOwed\"/> ScheduleRepaintRetry();\nvoid M() {\n// ScheduleRepaintRetry();\n#if false\nScheduleRepaintRetry();\n#endif\nX(); } }";
    Check("C9 the pin helper ignores comments and #if false",
          !PinIn(Code(probe), "void M()", "ScheduleRepaintRetry();").Ok && Count(Code(probe), "ScheduleRepaintRetry") == 0);
}

Console.WriteLine();
Console.WriteLine($"{checks} checks, {fails} failed");
return fails == 0 ? 0 : 1;

// =====================================================================
// The simulation. Time in ms; a dispatcher item runs at the time it was
// queued for, in order. A draw needs the control to be ready.
// =====================================================================
sealed class Sim
{
    public int LoadMs = 200;
    public bool FileOk = true;
    public int InvalidateFailures;
    public int? FirstImageAt;
    public int LastImageAt = -1;
    public int DeadDeviceDraws, Escaped, Loads;
    public int Logs;   // crash.log lines written by a failed repaint
    readonly List<int> _invalidateAttempts = new();
    public int InvalidateAttemptsBefore(int t) => _invalidateAttempts.Count(a => a < t);

    int _now, _seq;
    readonly PriorityQueue<Action, (int, int)> _q = new();
    public void At(int t, Action a) => _q.Enqueue(a, (t, _seq++));
    public void Run(int until)
    {
        while (_q.TryPeek(out _, out var key) && key.Item1 <= until)
        {
            var a = _q.Dequeue();
            _now = key.Item1;
            try { a(); }
            catch { Escaped++; }   // what App.UnhandledException would have logged
        }
    }

    // the control
    bool _ready = true;
    int _generation;
    const string Path = "image.png";
    // the page's cache: path -> the generation its bitmap was made on (-1 = failed)
    readonly Dictionary<string, int> _bitmaps = new();

    void Invalidate()
    {
        _invalidateAttempts.Add(_now);
        if (!_ready || InvalidateFailures > 0)
        {
            if (InvalidateFailures > 0) InvalidateFailures--;
            throw new InvalidOperationException("E_FAIL");
        }
        At(_now + 16, Draw);
    }

    public void Draw()
    {
        if (!_ready) return;
        if (_bitmaps.TryGetValue(Path, out int gen))
        {
            if (gen < 0) return;                          // placeholder for a broken file
            if (gen != _generation) { DeadDeviceDraws++; return; }
            FirstImageAt ??= _now;
            LastImageAt = _now;
            return;
        }
        RequestBitmap();
    }

    public void LoseDevice() => _ready = false;
    public void NewDevice() { _ready = true; _generation++; OnCanvasDeviceReady(true); }
    public void ControlLoaded() { _ready = true; OnCanvasDeviceReady(false); }

#if NEGATIVE_LAUNCH
    // The pre-fix RequestBitmap: loading set, any failure cached, Invalidate
    // unguarded after the await. CreateResources did nothing with bitmaps.
    readonly HashSet<string> _loading = new();
    void RequestBitmap()
    {
        if (_loading.Contains(Path) || _bitmaps.ContainsKey(Path)) return;
        _loading.Add(Path);
        Loads++;
        int startGen = _generation;
        At(_now + LoadMs, () =>
        {
            _bitmaps[Path] = FileOk ? startGen : -1;
            _loading.Remove(Path);
            Invalidate();   // throws -> escapes
        });
    }
    void OnCanvasDeviceReady(bool replaced) { }
#else
    readonly BitmapLoadGate _gate = new();
    bool _retryQueued;

    // InkSurface.RequestBitmap, restated (source-pinned in Part C).
    void RequestBitmap()
    {
        int generation = _generation;
        if (_gate.Request(Path, _bitmaps.ContainsKey(Path), _ready, generation) != BitmapLoadGate.Start.Load)
            return;
        Loads++;
        bool readyAtStart = _ready;
        At(_now + LoadMs, () =>
        {
            bool ok = FileOk && readyAtStart;
            switch (_gate.Finished(Path, ok, _ready, _generation))
            {
                case BitmapLoadGate.Outcome.Keep: _bitmaps[Path] = generation; break;
                case BitmapLoadGate.Outcome.KeepFailure: _bitmaps[Path] = -1; break;
                default: break;
            }
            At(_now, RepaintIfOwed);   // DispatcherQueue.TryEnqueue
        });
    }

    // InkSurface.RepaintIfOwed and ScheduleRepaintRetry, restated (§59.14):
    // log only when the gate says this is the first failure of a run, and
    // always schedule one retry after the gate's current delay.
    void RepaintIfOwed()
    {
        _retryQueued = false;
        if (!_gate.TakeRepaint(_ready)) return;
        try { Invalidate(); _gate.RepaintDone(); }
        catch
        {
#if NEGATIVE_GIVEUP
            // Round 1's policy (ff5563d): a line per attempt, 20 retries at
            // 100 ms, then nothing until another ready moment.
            _gate.RepaintFailed();
            Logs++;
            if (_gate.FailedRepaints <= 20 && !_retryQueued)
            {
                _retryQueued = true;
                At(_now + 100, RepaintIfOwed);
            }
#else
            if (_gate.RepaintFailed()) Logs++;
            if (!_retryQueued)
            {
                _retryQueued = true;
                At(_now + _gate.RetryDelayMs, RepaintIfOwed);
            }
#endif
        }
    }

    // InkSurface.OnCanvasDeviceReady, restated.
    void OnCanvasDeviceReady(bool replaced)
    {
        if (replaced)
        {
            _bitmaps.Clear();
            _gate.DeviceReplaced();
        }
        At(_now, RepaintIfOwed);
    }
#endif
}
