// Round 7 (review major K75, OWNER RULING 2026-11-10 "stop wins"): the Record button of MainWindow as a small mirror that DataSafetyProof can drive.
//
// WHAT IS REAL AND WHAT IS NOT. The AudioRecorder (its busy guard, its stop, its Cleanup), the TakeBook, TakeCommit, KeptOffNotice and
// RecorderStop are the compiled shipping classes. Only what Windows does is replaced: the platform start (MediaCapture initialisation,
// which takes hundreds of milliseconds and is held open here by <see cref="Gate"/>), the three platform calls of a stop, and the UI (the toggle,
// the red dot, the status line) as plain fields. The window's own wiring (AudioRecord_Click, StopAndCommitAsync) cannot be compiled into a
// harness: this class repeats it statement for statement, and the harness' whole-member and text pins hold the window's text to the text
// this was written from. A change to the window that this mirror does not follow is therefore caught by a PIN, not by these behaviour checks;
// the OWNER'S SCREEN CHECK is the wiring gate.
using Quill.Models;
using Quill.Services;

namespace Quill.Tools;

internal sealed class RecordButtonMirror
{
    public readonly AudioRecorder Rec = new();
    public readonly TakeBook Takes = new();
    public readonly Library Lib;

    // ---- the UI, as fields
    public bool Toggle;                                   // AudioRecordBtn.IsChecked
    public string Dot = "Red";                            // RecordDot.Fill: Red = idle, DarkRed = recording
    public readonly List<string> Dots = new();            // every colour the dot was set to, in order
    public readonly List<string> Statuses = new();        // ShowStatus
    public long? SurfaceTicks;                            // Surface.RecordingStartTicks
    public int PlayerResets;                              // the page-switch player reset at the end of SyncAudioPlaybackStateForCurrentPage
    public readonly List<TakeCommitKind> Commits = new(); // what each CommitRecordedTake decided
    public readonly List<string> Offered = new();         // every path NextTakePath handed to a Record press

    // ---- the platform, faked
    /// <summary>When set, the platform start waits for it (the microphone warming up). Its result is what the start answers.</summary>
    public TaskCompletionSource<bool>? Gate;
    public int PlatformStarts, StopCalls, FinishCalls, ReleaseCalls;
    /// <summary>What the finish step leaves in the file.</summary>
    public int FinishBytes = 500;
    public bool FinishThrows;
    /// <summary>When set, the finish step waits for it (a stop that takes a moment).</summary>
    public TaskCompletionSource? FinishGate;

    public RecordButtonMirror(Library lib) { Lib = lib; }

    private void SetDot(string d) { Dot = d; Dots.Add(d); }

    /// <summary>StartCoreAsync's placeholder rule, then the platform start (held by <see cref="Gate"/>), then the recorder counts as
    /// recording (the test seam stands in for LowLagMediaRecording.StartAsync returning).</summary>
    private async Task<bool> PlatformStartAsync(string filePath)
    {
        Interlocked.Increment(ref PlatformStarts);
        if (File.Exists(filePath)) { if (new FileInfo(filePath).Length != 0) throw new InvalidOperationException("A recording already exists at this path."); }
        else File.WriteAllBytes(filePath, Array.Empty<byte>());
        if (Gate != null) { if (!await Gate.Task) return false; }
        Rec.AttachStepsForTest(
            async () => { Interlocked.Increment(ref StopCalls); await Task.Yield(); },
            async () =>
            {
                Interlocked.Increment(ref FinishCalls);
                await Task.Yield();
                if (FinishBytes > 0) File.WriteAllBytes(filePath, new byte[FinishBytes]);
                if (FinishGate != null) await FinishGate.Task;
                if (FinishThrows) throw new InvalidOperationException(RecorderRig.DeadCapture);
            },
            () => Interlocked.Increment(ref ReleaseCalls), TimeSpan.Zero);
        return true;
    }

    /// <summary>A click on the Record button: the toggle flips first, then AudioRecord_Click runs (an async void handler: the caller gets its task).</summary>
    public Task ClickAsync(NotePage page, string dir)
    {
        Toggle = !Toggle;
        return Toggle ? StartBranchAsync(page, dir) : StopBranchAsync();
    }

    /// <summary>AudioRecord_Click, the Start branch (the button is checked).</summary>
    private async Task StartBranchAsync(NotePage page, string dir)
    {
        var recPage = page;
        var filePath = AudioRecorder.NextTakePath(dir, recPage.Id);
        Offered.Add(filePath);
        try
        {
            var started = await Takes.BeginRecordingAsync(recPage, filePath,
                () => Rec.StartGuardedAsync(() => PlatformStartAsync(filePath)), () => Rec.RecordingStartTicks);
            if (started == null)
            {
                Toggle = false;
                Statuses.Add(TakeBook.RecorderBusyStatus);
                return;
            }
            if (Takes.ConsumeStopWish())
            {
                await StopAndCommitAsync(started);
                return;
            }
            SurfaceTicks = started.StartTicks;
            SetDot("DarkRed");
            Statuses.Add("Recording started");
        }
        catch (Exception ex)
        {
            Toggle = false;
            Statuses.Add($"Failed to start recording: {ex.Message}");
        }
    }

    /// <summary>AudioRecord_Click, the Stop branch (the button is unchecked).</summary>
    private Task StopBranchAsync()
    {
        if (Takes.WishStopWhileStarting()) return Task.CompletedTask;
        Takes.ConsumeStopWish();
        return StopAndCommitAsync(Takes.Current);
    }

    /// <summary>MainWindow.StopAndCommitAsync.</summary>
    private async Task StopAndCommitAsync(RecordingTake? take)
    {
        try
        {
            var duration = await Rec.StopRecordingAsync();
            bool tail = Takes.StopTailMayRun(take, Rec.IsRecording);
            if (tail) SetDot("Red");
            CommitRecordedTake(take, duration, atSessionEnd: false, finishFailed: Takes.FinishFailedFor(take, Rec.TakeFinalised));
            if (tail) SyncAudioPlaybackStateForCurrentPage();
        }
        catch (Exception ex)
        {
            Statuses.Add($"Error saving recording: {ex.Message}");
        }
    }

    /// <summary>SyncAudioPlaybackStateForCurrentPage: the stop of a take that records while the page is switched, then the player reset.</summary>
    public async Task SyncAudioPlaybackStateForCurrentPageAsync()
    {
        if (Rec.IsRecording)
        {
            var take = Takes.Current;
            var switchDuration = await Rec.StopRecordingAsync();
            bool tail = Takes.StopTailMayRun(take, Rec.IsRecording);
            CommitRecordedTake(take, switchDuration, atSessionEnd: false, finishFailed: Takes.FinishFailedFor(take, Rec.TakeFinalised));
            if (!tail) return;
            Toggle = false;
            SetDot("Red");
        }
        SyncAudioPlaybackStateForCurrentPage();
    }

    private void SyncAudioPlaybackStateForCurrentPage() { PlayerResets++; SurfaceTicks = null; }

    /// <summary>MainWindow.CommitRecordedTake (status words shortened).</summary>
    private void CommitRecordedTake(RecordingTake? take, TimeSpan duration, bool atSessionEnd, bool finishFailed)
    {
        var settled = Takes.Settle(take);
        if (settled == null) { Commits.Add(TakeCommitKind.NoTake); return; }
        var done = TakeCommit.Apply(settled.Page, settled.Path, settled.StartTicks, AudioRecorder.HasAudioContent,
            empty => { if (File.Exists(empty)) File.Delete(empty); }, atSessionEnd, finishFailed);
        Commits.Add(done.Kind);
        if (done.Kind == TakeCommitKind.KeptOff) { KeptOffNotice.Keep(Lib, settled.Page.Id, settled.Path); Statuses.Add("kept off"); return; }
        if (done.Kind == TakeCommitKind.Discarded) { Statuses.Add("Nothing was captured"); return; }
        if (done.Kind == TakeCommitKind.Committed) Statuses.Add("Recording saved");
    }

    /// <summary>What the button, the dot and the recorder say must agree once everything has settled: the button is checked and the dot dark red
    /// exactly while something records.</summary>
    public bool Truthful => Toggle == Rec.IsRecording && (Dot == "DarkRed") == Rec.IsRecording;
}

/// <summary>Round 7: waits for a task for at most 10 seconds and throws TimeoutException when it has not completed, otherwise gives its result
/// (or rethrows its exception, type kept). The harness sections wait through this, so a hang is a red section, never a stuck run.</summary>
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
