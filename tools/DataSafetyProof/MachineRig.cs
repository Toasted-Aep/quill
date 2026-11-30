// Round 8 (OWNER RULING 2026-11-10: ONE per-take state machine). The rig the transition table and the audit-finding checks drive.
//
// WHAT IS REAL AND WHAT IS NOT. TakeMachine, RecordingTake, TakeCommit, KeptOffNotice, RecorderStop, RecordingShutdown and AudioRecorder (its
// stop, its Cleanup, its generations, its DeviceLost guard) are the compiled shipping classes. Only what Windows does is replaced: the platform
// start (held open by StartGate), the three platform calls of a stop (through AudioRecorder.AttachStepsForTest) and the UI (the views the machine
// renders are collected as a list; the last one is "what the screen shows"). The window's own wiring (AudioRecord_Click, the page-switch and
// delete handlers, RenderRecorder) cannot be compiled into a harness: it is one line each now, and the harness' whole-member and text pins hold
// it; the OWNER'S SCREEN CHECK is the wiring gate.
using Quill.Models;
using Quill.Services;

namespace Quill.Tools;

internal sealed class MachineRig
{
    public readonly AudioRecorder Rec = new();
    public readonly TakeMachine M;
    public readonly Library Lib;
    public readonly NotePage PageA = new() { Name = "Page A" };
    public readonly NotePage PageB = new() { Name = "Page B" };
    public readonly NotePage PageC = new() { Name = "Page C" };
    public readonly NotePage PageD = new() { Name = "Page D" };
    public readonly string Dir;

    // ---- what the machine told its host
    public readonly List<TakeView> Views = new();
    public readonly List<string> Notes = new();
    public readonly List<(NotePage Page, string Path)> KeptOff = new();
    public readonly List<RecordingTake> DecidedCallbacks = new();
    public readonly List<string> Deleted = new();
    public readonly List<RecordingTake> AllTakes = new();
    public int ChangedCalls;

    // ---- the platform, faked (every gate is a TaskCompletionSource the test opens)
    public TaskCompletionSource<bool>? StartGate;
    public Exception? StartFails;
    public int HeaderBytesOnFail;
    public Exception? PathThrows;
    public string? ForcedPath;
    public bool DeleteThrows;
    public int StartCalls, StopCalls, FinishCalls, ReleaseCalls;
    public int FinishBytes = 500;
    /// <summary>When true the finish step writes its bytes only AFTER its gate opens (the file is a 0-byte placeholder while the stop is held).</summary>
    public bool WriteAfterGate;
    public bool FinishThrows, StopThrows, ReleaseThrows;
    /// <summary>When true the three platform steps complete without ever yielding, so a stop that is run INLINE on the caller's thread releases the
    /// capture on that thread (audit F12: the release must not run on the UI thread).</summary>
    public bool SyncSteps;
    public TaskCompletionSource? StopGate, FinishGate, ReleaseGate;
    public readonly List<int> ReleaseThreads = new();
    public readonly List<int> StopThreads = new();
    /// <summary>When set, the host's Post (the UI thread's queue) only queues; <see cref="DrainPosts"/> runs the queued actions.</summary>
    public bool PostToQueue;
    /// <summary>Round 9: when set, the host's PathFor ignores the machine's in-use test (a host that hands in a file an earlier take may still write to).</summary>
    public bool IgnoreInUse;
    /// <summary>Round 9: when set (with <see cref="StartFails"/>), the start throws before it has looked at its file (the real start: the audio folder cannot be created).</summary>
    public bool FailBeforeLook;
    /// <summary>Round 9: called after every view the machine renders, on the machine's thread and inside its lock (the DecidedOnItsOwn check uses it
    /// to hold open the moment between a shutdown's first step and its look at the phase). The window's Render never calls back into the machine.</summary>
    public Action<TakeView>? OnRender;
    /// <summary>Round 10: called after the machine told the host a take was decided (the host's Decided, under the machine's lock, like the window's AfterTakeDecided).</summary>
    public Action<RecordingTake>? OnDecided;
    private readonly Queue<Action> _posts = new();

    public MachineRig(string dir, Library? lib = null)
    {
        Dir = dir;
        Directory.CreateDirectory(dir);
        if (lib == null)
        {
            lib = new Library();
            var nb = new Notebook { Name = "RIG" };
            var sec = new Section { Name = "Section" };
            sec.Pages.Add(PageA); sec.Pages.Add(PageB); sec.Pages.Add(PageC); sec.Pages.Add(PageD);
            nb.Sections.Add(sec);
            lib.Notebooks.Add(nb);
        }
        Lib = lib;
        M = new TakeMachine(Rec, new TakeHost
        {
            PathFor = (page, inUse) =>
            {
                if (PathThrows != null) throw PathThrows;
                return ForcedPath ?? (IgnoreInUse ? AudioRecorder.NextTakePath(Dir, page.Id) : AudioRecorder.NextTakePath(Dir, page.Id, inUse));
            },
            StartDevice = StartDevice,
            Render = v => { lock (Views) Views.Add(v); OnRender?.Invoke(v); },
            KeepOff = (p, path) => { lock (KeptOff) KeptOff.Add((p, path)); KeptOffNotice.Keep(Lib, p.Id, path); },
            Changed = () => Interlocked.Increment(ref ChangedCalls),
            Note = s => { lock (Notes) Notes.Add(s); },
            DeleteFile = p =>
            {
                lock (Deleted) Deleted.Add(p);
                if (DeleteThrows) throw new IOException("the file is held by another process");
                if (File.Exists(p)) File.Delete(p);
            },
            Decided = t => { lock (DecidedCallbacks) DecidedCallbacks.Add(t); OnDecided?.Invoke(t); },
            Post = a => { if (PostToQueue) { lock (_posts) _posts.Enqueue(a); } else a(); },
        });
    }

    /// <summary>What the screen shows: the last view the machine rendered.</summary>
    public TakeView Ui { get { lock (Views) return Views.Count == 0 ? default : Views[^1]; } }
    public int ViewCount { get { lock (Views) return Views.Count; } }
    public bool NoteContains(string s) { lock (Notes) return Notes.Any(n => n.Contains(s, StringComparison.Ordinal)); }
    public int NoteCount { get { lock (Notes) return Notes.Count; } }

    public void DrainPosts()
    {
        while (true)
        {
            Action? a;
            lock (_posts) { if (_posts.Count == 0) return; a = _posts.Dequeue(); }
            a();
        }
    }
    public int QueuedPosts { get { lock (_posts) return _posts.Count; } }

    private async Task StartDevice(string path)
    {
        Interlocked.Increment(ref StartCalls);
        if (FailBeforeLook && StartFails != null) throw StartFails;
        if (File.Exists(path)) { if (new FileInfo(path).Length != 0) throw new TakeFileOccupiedException(); }
        else File.WriteAllBytes(path, Array.Empty<byte>());
        if (StartGate != null) await StartGate.Task;
        // round 9 (m4, probe P4): like the real start, the fake looks at the file once more after the microphone "opened", before it "hands the file to the platform"
        if (AudioRecorder.HasAudioContent(path)) throw new TakeFileOccupiedException();
        if (StartFails != null)
        {
            if (HeaderBytesOnFail > 0) File.WriteAllBytes(path, new byte[HeaderBytesOnFail]);
            throw StartFails;
        }
        Rec.AttachStepsForTest(
            async () =>
            {
                Interlocked.Increment(ref StopCalls);
                lock (StopThreads) StopThreads.Add(Environment.CurrentManagedThreadId);
                if (!SyncSteps) await Task.Yield();
                if (StopGate != null) await StopGate.Task;
                if (StopThrows) throw new InvalidOperationException(RecorderRig.DeadCapture);
            },
            async () =>
            {
                Interlocked.Increment(ref FinishCalls);
                if (!SyncSteps) await Task.Yield();
                if (!WriteAfterGate && FinishBytes > 0) File.WriteAllBytes(path, new byte[FinishBytes]);
                if (FinishGate != null) await FinishGate.Task;
                if (WriteAfterGate && FinishBytes > 0) File.WriteAllBytes(path, new byte[FinishBytes]);
                if (FinishThrows) throw new InvalidOperationException(RecorderRig.DeadCapture);
            },
            () =>
            {
                Interlocked.Increment(ref ReleaseCalls);
                lock (ReleaseThreads) ReleaseThreads.Add(Environment.CurrentManagedThreadId);
                ReleaseGate?.Task.Wait();
                if (ReleaseThrows) throw new InvalidOperationException(RecorderRig.DeadCapture);
            },
            TimeSpan.Zero);
    }

    // ---- driving
    public void Track()
    {
        var c = M.Current; var l = M.Last;
        lock (AllTakes)
        {
            if (c != null && !AllTakes.Contains(c)) AllTakes.Add(c);
            if (l != null && !AllTakes.Contains(l)) AllTakes.Add(l);
        }
    }

    public static bool Until(Func<bool> cond, int ms = 10000)
    {
        var end = Environment.TickCount64 + ms;
        while (!cond()) { if (Environment.TickCount64 > end) return false; Thread.Sleep(2); }
        return true;
    }

    public void WaitPhase(TakePhase p) { if (!Until(() => M.Phase == p)) throw new TimeoutException($"the machine did not reach {p} (it is {M.Phase})"); }

    /// <summary>Opens every gate (a hung step goes on) so no worker outlives its scenario.</summary>
    public void FreeAll()
    {
        StartGate?.TrySetResult(true);
        StopGate?.TrySetResult();
        FinishGate?.TrySetResult();
        ReleaseGate?.TrySetResult();
    }

    /// <summary>Opens every gate after <paramref name="ms"/> milliseconds on another thread (a start or a stop that takes a moment while a close waits for it).</summary>
    public Task FreeAfter(int ms) => Task.Run(() => { Thread.Sleep(ms); FreeAll(); });

    /// <summary>Gives the page a good, finished recording of its own (so a take whose finish fails is KEPT OFF it, OWNER RULING 2026-10-25).</summary>
    public string GiveGoodRecording(NotePage page, long ticks = 777)
    {
        var path = Path.Combine(Dir, $"{page.Id}-good.m4a");
        File.WriteAllBytes(path, new byte[2222]);
        page.AudioFile = path; page.AudioStartTicks = ticks;
        return path;
    }

    /// <summary>Records one take on <paramref name="page"/> and stops it with the button: a take that was decided earlier.</summary>
    public RecordingTake RecordAndStop(NotePage page)
    {
        M.Press(page).Sync();
        WaitPhase(TakePhase.Recording);
        var t = M.Current!;
        Track();
        M.Press(page).Sync();
        t.Decision.Sync();
        return t;
    }

    /// <summary>Settles the scenario: opens every gate, waits until nothing is in flight; a take that still records is NOT stopped here.</summary>
    public void Quiesce()
    {
        FreeAll();
        Track();
        if (!Until(() => { var p = M.Phase; return (p == TakePhase.Idle || p == TakePhase.Recording) && !M.LateStartPending; })) throw new TimeoutException("the machine did not settle: " + M.Phase);
        Track();
    }

    /// <summary>Waits (bounded, never throws) until every platform stop that began has released its capture (a worker that was abandoned at a shutdown).</summary>
    public void WaitWorkers() => Until(() => Volatile.Read(ref ReleaseCalls) >= Volatile.Read(ref StopCalls), 4000);

    /// <summary>Ends whatever still records with the button (the clean-up of a row), then waits for the decision.</summary>
    public void Cleanup()
    {
        FreeAll();
        var t = M.Current;
        if (t != null)
        {
            if (t.Phase == TakePhase.Recording) M.Press(PageA);
            try { t.Decision.Sync(); } catch { }
        }
        Track();
    }
}

/// <summary>Waits for a task for at most 10 seconds and throws TimeoutException when it has not completed, otherwise gives its result (or rethrows
/// its exception, type kept). The harness sections wait through this, so a hang is a red section, never a stuck run.</summary>
internal static class TaskSync
{
    public static void Sync(this Task t)
    {
        if (!((IAsyncResult)t).AsyncWaitHandle.WaitOne(10000)) throw new TimeoutException("a task that must complete did not complete in 10 seconds (hang)");
        t.GetAwaiter().GetResult();
    }

    public static T Sync<T>(this Task<T> t)
    {
        if (!((IAsyncResult)t).AsyncWaitHandle.WaitOne(10000)) throw new TimeoutException("a task that must complete did not complete in 10 seconds (hang)");
        return t.GetAwaiter().GetResult();
    }
}
