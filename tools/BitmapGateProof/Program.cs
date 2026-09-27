using System.Text.RegularExpressions;
using Quill.Services;

// =====================================================================
// §59.6 (TODO 8.23): an image on the page draws with the page, and nothing
// the load does can reach App.UnhandledException.
//
//   Part A  launch sequences on a simulated clock, through the SHIPPED
//           BitmapLoadGate and a restatement of the three InkSurface methods
//           that drive it (RequestBitmap, RepaintIfOwed, OnCanvasDeviceReady).
//   Part B  the gate's own answers, one by one.
//   Part C  source pins: InkSurface still drives it that way.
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

static string? FindUp(string rel)
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
    {
        var p = Path.Combine(d.FullName, rel);
        if (File.Exists(p)) return p;
    }
    return null;
}
static string Src(params string[] rel) =>
    File.ReadAllText(FindUp(Path.Combine(rel)) ?? throw new FileNotFoundException(Path.Combine(rel)));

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
// A7: Invalidate fails for a long time. The retries stop; the next ready
// moment (the control loading again at 5 s) still pays the debt.
{
    var s = new Sim { InvalidateFailures = 1000, LoadMs = 100 };
    s.At(0, s.Draw);
    s.At(4900, () => s.InvalidateFailures = 0);
    s.At(5000, s.ControlLoaded);
    s.Run(8000);
#if NEGATIVE_LAUNCH
    int allowed = 1;
#else
    int allowed = BitmapLoadGate.MaxRepaintRetries + 1;
#endif
    Check("A7 failing repaints are retried a bounded number of times", s.InvalidateAttemptsBefore(4900) <= allowed, $"{s.InvalidateAttemptsBefore(4900)} attempts");
    Check("A7b and the next ready moment draws the image", s.FirstImageAt is >= 5000 and <= 5100, $"first drawn at {s.FirstImageAt?.ToString() ?? "never"} ms");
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
    int n = 0;
    while (g.RepaintFailed()) n++;
    Check("B11 failed repaints retry exactly MaxRepaintRetries times, and the debt stands",
          n == BitmapLoadGate.MaxRepaintRetries && g.RepaintOwed, $"{n}");
    g.TakeRepaint(true); g.RepaintDone();
    Check("B12 a repaint that goes through resets the count", g.FailedRepaints == 0);
    g.Request("e", false, true, 1); g.Forget("e");
    Check("B13 a path that left the page is forgotten", !g.IsLoading("e"));
}

// ---------------------------------------------------------------------
// Part C - source pins
// ---------------------------------------------------------------------
Console.WriteLine("Part C: source pins");
string StripComments(string s) => Regex.Replace(s, @"(?m)^\s*//.*$|(?<![:""])//(?![^\r\n]*"").*$", "");
string Member(string src, string signature)
{
    int at = src.IndexOf(signature, StringComparison.Ordinal);
    if (at < 0 || src.IndexOf(signature, at + 1, StringComparison.Ordinal) >= 0) return "";
    int open = src.IndexOf('{', at);
    int depth = 0;
    for (int i = open; i < src.Length; i++)
    {
        if (src[i] == '{') depth++;
        else if (src[i] == '}' && --depth == 0) return src[at..(i + 1)];
    }
    return "";
}
var ink = StripComments(Src("src", "Quill", "Controls", "InkSurface.cs"));
var req = Member(ink, "private async void RequestBitmap(string path)");
Check("C1 RequestBitmap asks the gate before loading",
      Regex.IsMatch(req, @"if \(_bitmapGate\.Request\(path, _bitmaps\.ContainsKey\(path\), CanvasReady, generation\)\s*!= BitmapLoadGate\.Start\.Load\)\s*return;"));
Check("C2 RequestBitmap lets the gate decide what is cached", req.Contains("_bitmapGate.Finished(path, ok, CanvasReady, _deviceGeneration)"));
Check("C3 RequestBitmap never calls Invalidate itself; its repaint goes through the dispatcher",
      !req.Contains("_canvas.Invalidate(") && req.Contains("DispatcherQueue.TryEnqueue(RepaintIfOwed);"));
var rep = Member(ink, "private void RepaintIfOwed()");
Check("C4 RepaintIfOwed calls Invalidate only inside its try, and only when the gate says so",
      Regex.IsMatch(rep, @"if \(!_bitmapGate\.TakeRepaint\(CanvasReady\)\) return;\s*try\s*\{\s*_canvas\.Invalidate\(\);\s*_bitmapGate\.RepaintDone\(\);\s*\}\s*catch \(Exception ex\)"));
Check("C5 a failed repaint is owed and retried on a timer", rep.Contains("_bitmapGate.RepaintFailed()") && rep.Contains("_repaintRetry.Start();"));
var dev = Member(ink, "private void OnCanvasDeviceReady()");
Check("C6 a different device drops every cached bitmap", Regex.IsMatch(dev, @"_deviceGeneration\+\+;[\s\S]*_bitmaps\.Clear\(\);\s*_bitmapGate\.DeviceReplaced\(\);"));
Check("C7 CreateResources and the control's Loaded both pay the debt",
      Regex.IsMatch(ink, @"PaperTextures\.SetDisplayDpi\(_canvas\.Dpi\);\s*OnCanvasDeviceReady\(\);\s*\};") &&
      ink.Contains("_canvas.Loaded += (_, _) => OnCanvasDeviceReady();"));
Check("C8 the old loading set is gone", !ink.Contains("_bitmapLoading"));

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

    // InkSurface.RepaintIfOwed, restated.
    void RepaintIfOwed()
    {
        _retryQueued = false;
        if (!_gate.TakeRepaint(_ready)) return;
        try { Invalidate(); _gate.RepaintDone(); }
        catch
        {
            if (_gate.RepaintFailed() && !_retryQueued)
            {
                _retryQueued = true;
                At(_now + BitmapLoadGate.RetryIntervalMs, RepaintIfOwed);
            }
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
