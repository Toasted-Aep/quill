using System.Text.RegularExpressions;
using Quill.Models;

namespace Quill.Services;

// =============================================================================
// DATA-SAFETY WAVE A  (cloud data-safety audit, findings 8, 10, 11, 12, 17;
// docs/CONCEPTS-REF-2026-08-07.md section 62)
//
// This file holds the DECISIONS of the wave as plain static functions over
// strings, numbers and files, with no reference to WinUI, so tools/DataSafetyProof
// links the shipping code instead of restating it. The WIRING (the timer, the
// window message, the veil's buttons) is in MainWindow and is NOT reachable from
// a console: the screen run is the gate for it.
//
// Defaults 1-5 below are the orchestrator's (DATA-SAFETY-DEFAULTS-FOR-OWNER,
// 2026-10-14), labelled so where they are applied; THE OWNER ACCEPTED ALL FIVE ON
// 2026-10-19. Two defaults were added in the fix round and THE OWNER ACCEPTED BOTH
// ON 2026-10-19 TOO: a page whose audio path moved with the data folder is
// re-pointed at the same file name in this library's audio folder with its start
// tick kept (AudioTakeAdoption), and library writes coalesce to one in flight plus
// the latest snapshot (LibraryStore.EnqueueWrite).
// =============================================================================

/// <summary>Finding 10: a MAXIMUM DELAY on top of the autosave debounce.
///
/// <para><b>The defect.</b> <c>ScheduleSave</c> restarted the debounce timer on
/// every change, so steady handwriting with no pause as long as the debounce
/// (1.5 s by default) never saved at all. <i>Orchestrator default 1:</i> while
/// changes are pending, the library is saved at least every
/// <see cref="MaxDelay"/> (10 s), measured from the FIRST unsaved change.</para>
///
/// <para>The caller keeps when the first unsaved change arrived and asks here
/// how long to wait from NOW: the debounce, or what is left of the cap if that
/// is shorter. It never returns less than <see cref="MinDelay"/> so the timer is
/// never armed with zero (a tick inside the event handler that scheduled it).</para></summary>
public static class AutosavePolicy
{
    /// <summary>Orchestrator default 1: the longest a change may wait for a save.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan MinDelay = TimeSpan.FromMilliseconds(1);

    /// <param name="debounce">The user's autosave interval (0.5 to 10 s).</param>
    /// <param name="pendingFor">How long ago the oldest unsaved change was made.</param>
    public static TimeSpan NextDelay(TimeSpan debounce, TimeSpan pendingFor)
    {
        if (pendingFor < TimeSpan.Zero) pendingFor = TimeSpan.Zero;
        var untilCap = MaxDelay - pendingFor;
        var d = debounce < untilCap ? debounce : untilCap;
        return d < MinDelay ? MinDelay : d;
    }
}

/// <summary>What the window does with the two Windows session-end messages
/// (finding 10: nothing handled logoff or shutdown, and at a plain logoff no
/// WM_CLOSE is sent, so <c>Window.Closed</c> most likely never ran).
///
/// <para><b>WM_QUERYENDSESSION</b> asks whether the session MAY end. Quill never
/// vetoes it; it saves the library there, because that is the first and surest
/// warning, and the session can still be cancelled by another program, so the
/// recording is NOT stopped yet. <b>WM_ENDSESSION</b> with wParam non-zero says the
/// session IS ending (the process can be killed as soon as the handler returns):
/// finish a recording that is running, then save whatever is still unsaved.
/// With wParam zero the end was cancelled and nothing is done.</para>
///
/// <para><i>Orchestrator default 1</i>, which also asks for a ShutdownBlockReason
/// only while a library write is actually in flight (that is wired from
/// <see cref="LibraryStore.WriteInFlightChanged"/>, not decided here). The paint
/// store's own session-end hook belongs to another branch and is deliberately NOT
/// duplicated: this is the library save only.</para></summary>
public enum SessionEndAction { Ignore, SaveLibrary, EndSession }

public static class SessionEnd
{
    public const uint WM_QUERYENDSESSION = 0x0011;
    public const uint WM_ENDSESSION = 0x0016;

    public static SessionEndAction Decide(uint message, long wParam) => message switch
    {
        WM_QUERYENDSESSION => SessionEndAction.SaveLibrary,
        WM_ENDSESSION => wParam != 0 ? SessionEndAction.EndSession : SessionEndAction.Ignore,
        _ => SessionEndAction.Ignore,
    };

    /// <summary>Follow-up (screen step 9): what a session that IS ending does, as one function so that no step can
    /// stop the next. Finish a running recording, then save what is still unsaved, then flush the write queue. The
    /// save and the flush run whether or not the recording step threw (on screen the stop threw inside the
    /// cross-process SendMessage Windows uses at a real logoff, and nothing was saved); the first exception is
    /// rethrown at the END, for the caller to log.</summary>
    /// <param name="commitRecording">Stops a running recording and commits its take to its page.</param>
    /// <param name="unsaved">True when a change is waiting for a save (the commit itself is one).</param>
    /// <param name="save">Queues the library write.</param>
    /// <param name="flush">Waits (bounded) for the write queue to drain.</param>
    public static void Finish(Action commitRecording, Func<bool> unsaved, Action save, Action flush)
    {
        Exception? first = null;
        try { commitRecording(); } catch (Exception ex) { first = ex; }
        try { if (unsaved()) save(); } catch (Exception ex) { first ??= ex; }
        try { flush(); } catch (Exception ex) { first ??= ex; }
        if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
    }
}

/// <summary>The bookkeeping behind the ShutdownBlockReason (finding 10, round 2).
///
/// <para><b>Two faults in round 1.</b> (1) <c>ShutdownBlockReasonDestroy</c> was
/// called from LibraryStore's writer thread when the last write landed. The Win32
/// documentation says both calls work only on the thread that created the window
/// (otherwise ERROR_ACCESS_DENIED); on build 26300 the call happened to succeed from
/// another thread, so the fault was latent, not absent. (2) The new state was
/// recorded whether or not the call succeeded, so a refused Destroy left the reason
/// registered while the hook believed it was cleared - Windows would then wait for
/// Quill at every shutdown, with no write in flight.</para>
///
/// <para><b>Now.</b> The state changes ONLY when the call reports success, a failed
/// call is retried by the next reconcile, and a call made off the window's own
/// thread is refused (the window marshals the notification to its UI thread, so
/// this is the seatbelt, not the route). The Win32 calls are passed in as
/// delegates, so tools/DataSafetyProof runs this exact class against fakes that
/// fail, and against the real API with a window handle that does not exist.</para></summary>
public sealed class ShutdownBlockState
{
    private readonly Func<bool> _create, _destroy, _onOwnThread;
    private readonly object _lock = new();
    private bool _blocked;

    /// <param name="create">Registers the block reason; true on success.</param>
    /// <param name="destroy">Removes it; true on success.</param>
    /// <param name="onOwnThread">True on the thread that owns the window.</param>
    public ShutdownBlockState(Func<bool> create, Func<bool> destroy, Func<bool> onOwnThread)
    {
        _create = create; _destroy = destroy; _onOwnThread = onOwnThread;
    }

    /// <summary>What the state says is registered right now (only ever changed by a call that succeeded).</summary>
    public bool Blocked { get { lock (_lock) return _blocked; } }

    /// <summary>Brings the registered reason in line with a FRESH reading of
    /// <paramref name="wanted"/>. Returns true when it now matches; false when the
    /// call failed or was refused (the state is then unchanged and the next call
    /// tries again).</summary>
    public bool Reconcile(Func<bool> wanted)
    {
        lock (_lock)
        {
            bool onThread;
            try { onThread = _onOwnThread(); } catch { onThread = false; }
            if (!onThread) return false;
            bool want = wanted();
            if (want == _blocked) return true;
            bool ok;
            try { ok = want ? _create() : _destroy(); }
            catch { ok = false; }
            if (ok) _blocked = want;
            return ok;
        }
    }
}

/// <summary>Round 3 (fix-round reviewer, minor 4): what the load-stop veil shows, as a function of WHY the load
/// stopped and of three facts about the stop. The decision used to be a run of one-line assignments inside
/// MainWindow.ShowLibraryError that only text pins could see, so inverting the unreadable-copy test
/// (<c>parked &amp;&amp; !ParkedCopyUnreadable</c>) stayed green. The window now asks
/// <see cref="LibraryStore.VeilFor"/> (which reads the store's own facts and calls <see cref="LoadStopVeil.Decide"/>)
/// and only maps the answer onto controls and words; tools/DataSafetyProof drives it over every real load-stop
/// state. No decision here writes anything: whatever is offered, Quill changes nothing on disk until the user picks.</summary>
public enum VeilTitle { CouldNotOpen, FolderNotFound, NewerCopy, CouldNotReadNow }

public enum VeilHint { Generic, Folder, ParkedUnreadable, Parked, SafetyCopy }

public readonly record struct VeilChoices(
    VeilTitle Title, VeilHint Hint, bool Retry, bool Choose, bool Adopt, bool Keep, bool Folder);

public static class LoadStopVeil
{
    /// <param name="folder">The stop is "the storage folder is missing or holds no library" (finding 12).</param>
    /// <param name="parked">The stop is "a newer parked copy was found" (finding 8).</param>
    /// <param name="readError">The stop is "the library or settings file exists but could not be READ" (finding 17).</param>
    /// <param name="parkedHasLibrary">A library.json sits beside the parked copy, so "keep library.json" means something.</param>
    /// <param name="parkedUnreadable">The parked copy is not a readable library (round 2, K4): adopting it would be refused.</param>
    /// <param name="folderStopExists">The folder the folder stop is about exists (so it can be opened).</param>
    /// <param name="safetyCopy">Follow-up (round 3 minor 3): the load made (or found) a safety copy of an unparsable
    /// library.json before asking, so "nothing has been changed on disk" would no longer be true.</param>
    public static VeilChoices Decide(bool folder, bool parked, bool readError,
                                     bool parkedHasLibrary, bool parkedUnreadable, bool folderStopExists,
                                     bool safetyCopy = false)
    {
        bool unreadableCopy = parked && parkedUnreadable;
        return new VeilChoices(
            Title: folder ? VeilTitle.FolderNotFound
                 : parked ? VeilTitle.NewerCopy
                 : readError ? VeilTitle.CouldNotReadNow
                 : VeilTitle.CouldNotOpen,
            Hint: folder ? VeilHint.Folder
                : unreadableCopy ? VeilHint.ParkedUnreadable
                : parked ? VeilHint.Parked
                : safetyCopy ? VeilHint.SafetyCopy
                : VeilHint.Generic,
            // a parked copy WITH a library.json to keep is a choice between two files, and Try again would only ask
            // again; with no library.json (or an unreadable copy) Try again is the way back in after the user has put
            // a library.json there by hand
            Retry: !(parked && parkedHasLibrary),
            Choose: folder,
            Adopt: parked && !unreadableCopy,
            Keep: parked && parkedHasLibrary,
            // there is no folder to open when it is missing; when it exists but holds no library the user needs to look
            // inside it (snapshots in backups)
            Folder: !(folder && !folderStopExists));
    }

    /// <summary>The veil's title. Follow-up (item 4): the words moved here from MainWindow.ShowLibraryError, so that the
    /// harness reads them (a swap of two titles in the window used to build and stay green).</summary>
    public static string TitleText(VeilTitle title) => title switch
    {
        VeilTitle.FolderNotFound => "Quill could not find your notebooks folder",
        VeilTitle.NewerCopy => "A newer saved copy was found",
        VeilTitle.CouldNotReadNow => "Quill could not read your library right now",
        _ => "Quill could not open your library",
    };

    /// <summary>The veil's hint line, with the same reason as <see cref="TitleText"/>. Every variant is true of the
    /// state it is shown for: only <see cref="VeilHint.SafetyCopy"/> admits that a file was added.</summary>
    public static string HintText(VeilHint hint) => hint switch
    {
        VeilHint.Folder => "Nothing has been created or changed. Quill will not start a new library in that folder while this message is showing. Choosing a folder tells Quill where to look from now on.",
        VeilHint.ParkedUnreadable => "Nothing has been changed on disk. Quill will not write to your library until a library.json is in that folder and you press Try again.",
        VeilHint.Parked => "Nothing has been changed on disk yet. Quill will not write to your library until you choose.",
        VeilHint.SafetyCopy => "Quill has not changed or removed any of your files. At most it added a safety copy of the unreadable library.json, named above; an earlier safety copy is never replaced. Quill will not write to your library while this message is showing, so your notes are safe — restore a copy from the backups folder, or try again.",
        _ => "Nothing has been changed on disk. Quill will not write to your library while this message is showing, so your notes are safe — restore a copy from the backups folder, or try again.",
    };
}

/// <summary>Round 3 (fix-round reviewer, minor 2): WHERE a call that must run on the window's thread
/// runs. The block-reason notification arrives on LibraryStore's writer thread (the "write over"
/// signal) or on the UI thread (the "write started" signal), and both Win32 calls may be made only
/// on the window's thread, so: on the owning thread the call runs inline, anywhere else it is
/// POSTED to the owner's dispatcher and never run here. The decision used to be an
/// <c>if (DispatcherQueue.HasThreadAccess)</c> inside MainWindow, which nothing could drive: with
/// <c>|| true</c> the writer thread's "write over" call ran on the writer thread, was refused by
/// <see cref="ShutdownBlockState"/>, and left the reason registered for good. It is a function of
/// three things now, so tools/DataSafetyProof drives it with a fake dispatcher; MainWindow's one
/// call to it is pinned, and the screen run observes the real reason (ShutdownBlockReasonQuery).</summary>
public enum UiRoute { RanHere, Posted, PostRefused }

public static class UiThreadCall
{
    /// <param name="onOwnerThread">True on the thread that owns the window (DispatcherQueue.HasThreadAccess).</param>
    /// <param name="call">What must run on the owner thread.</param>
    /// <param name="post">Queues the call on the owner's dispatcher; false when the dispatcher refused it.</param>
    public static UiRoute Dispatch(bool onOwnerThread, Action call, Func<Action, bool> post)
    {
        if (onOwnerThread) { call(); return UiRoute.RanHere; }
        return post(call) ? UiRoute.Posted : UiRoute.PostRefused;
    }
}

/// <summary>Follow-up (screen step 9): ONE recorder stop, each step guarded on its own.
///
/// <para><b>The defect.</b> <c>AudioRecorder.StopRecordingAsync</c> guarded <c>StopAsync</c> and <c>FinishAsync</c>
/// (one swallowed catch) but not <c>Cleanup</c>, whose <c>MediaCapture.Dispose()</c> is the only other step that can
/// throw. A WM_ENDSESSION sent while a recording ran finalised the file (71 KB on disk 19 ms later), then the dispose
/// threw "The specified object or value does not exist." on the worker thread; the exception left
/// <c>StopRecordingAsync</c>, <c>CommitRecordingForShutdown</c> caught it, <c>CommitRecordedTake</c> never ran, nothing
/// was saved and the Record toggle stayed on. Why the dispose throws there and not at a polite close is NOT established
/// by reading (the stop runs inside a cross-process SendMessage); the fix does not depend on it.</para>
///
/// <para><b>Now.</b> The stop and the finish are one guarded step whose success is <see cref="RecorderStopReport.Finalised"/>
/// (the file is complete); the release always runs after it; and nothing thrown by any step leaves this method, so
/// <c>AudioRecorder.StopRecordingAsync</c> NEVER throws (a failure is only in <c>TakeFinalised</c> / <c>LastStopProblem</c>).
/// What went wrong is returned as text so the window can log which step it was. <i>Follow-up fix round:</i> the outcome of
/// the stop-and-finish step is handed to <c>finished</c> BEFORE the release starts, so a release that throws or never
/// returns cannot hide that the file was finished.</para></summary>
public readonly record struct RecorderStopReport(bool Finalised, string? Problem);

public static class RecorderStop
{
    /// <param name="stopAsync">Stops the capture (null when there is no recording object).</param>
    /// <param name="finishAsync">Finalises the file (null when there is no recording object).</param>
    /// <param name="release">Releases the timer and the MediaCapture; may throw or never return.</param>
    /// <param name="finished">Told the outcome of stop-and-finish before <paramref name="release"/> starts (it must not throw; if it does, nothing changes).</param>
    public static async Task<RecorderStopReport> Run(Func<Task>? stopAsync, Func<Task>? finishAsync, Action release,
                                                     Action<RecorderStopReport>? finished = null)
    {
        bool finalised = false;
        var problems = new List<string>();
        if (stopAsync != null && finishAsync != null)
        {
            try { await stopAsync(); await finishAsync(); finalised = true; }
            catch (Exception ex) { problems.Add($"finishing the file: {ex.GetType().Name}: {ex.Message}"); }
        }
        // the outcome of stop-and-finish is known NOW; it is reported before the release, which is the step that may hang
        try { finished?.Invoke(new RecorderStopReport(finalised, problems.Count == 0 ? null : string.Join("; ", problems))); } catch { }
        try { release(); }
        catch (Exception ex) { problems.Add($"releasing the capture: {ex.GetType().Name}: {ex.Message}"); }
        return new RecorderStopReport(finalised, problems.Count == 0 ? null : string.Join("; ", problems));
    }
}

/// <summary>What the window does with a recording that is still running (or still pending) when the session or the window ends.</summary>
public enum ShutdownTakeAction { None, Commit, Leave }

/// <param name="Action">None: nothing was recording. Commit: commit the take to its page now. Leave: do not commit, delete nothing,
/// and the take is SETTLED (the window forgets it, so a later close never decides it a second time); the file stays on disk for the
/// next launch.</param>
/// <param name="Duration">The length to report for a committed take.</param>
/// <param name="ResetRecorderUi">The recorder is no longer running, so the Record toggle, the dot and the timer must say so.</param>
public readonly record struct ShutdownTakeVerdict(ShutdownTakeAction Action, TimeSpan Duration, bool ResetRecorderUi);

/// <summary>Follow-up fix round (screen step 9) and round 3. <b>ORCHESTRATOR DEFAULT</b> (from the follow-up brief; the owner
/// may overrule it) narrowed by <b>OWNER RULING 2026-10-25</b> (keep the good recording).
///
/// <para><b>The rule.</b> At a session end (WM_ENDSESSION) or when the window closes, a take whose file EXISTS WITH AUDIO
/// CONTENT is committed to its page with the start tick it was recorded with, whether or not finishing the file threw,
/// releasing the capture threw, or the stop did not return within the bound. A take whose file holds no audio is never
/// committed, and its file is never deleted at a session end. Leaving a take for the next launch to adopt always loses its tick
/// (an adopted take gets tick 0), and the file is kept either way, so committing is never worse than leaving.</para>
///
/// <para><b>OWNER RULING 2026-10-25, the one exception (it replaces the orchestrator default for this case).</b> When the page
/// ALREADY links a recording whose file has audio, and the new take's FINISH failed or timed out (<c>finishFailed</c>: the stop
/// threw, or <c>TakeFinalised</c> is false), the page KEEPS its old link (file and <c>AudioStartTicks</c> unchanged). The new
/// take stays on disk, unlinked and never deleted. <b>OWNER RULINGS 2026-10-29 (round 4):</b> the rule is the same at every
/// way a recording can end (Stop, a page switch, a close, a session end: <see cref="TakeCommit.Apply"/> for the first two), and the
/// take is written into the library as a <see cref="KeptOffTake"/> the moment it is kept off (<c>keptOff</c> below; never inferred
/// from file names), so that the next launch says it is there EVERY time this happens and only ONCE for each take
/// (<see cref="KeptOffNotice"/>). A page with NO recording still gets the take committed with its real tick, and a take whose finish
/// SUCCEEDED (a release that threw or hung does not count as a failed finish) still replaces the old link as it always did.</para>
///
/// <para><b>One stop, one decision.</b> Whatever the stop did, the recorder counts as STOPPED afterwards
/// (<c>markRecorderStopped</c>; for a finish that hangs the platform objects are abandoned to the worker), and a take that
/// was decided here is settled (committed by the caller, or forgotten through <c>forgetTake</c> for a Leave). A later close
/// therefore starts no second stop on the same platform objects, waits for nothing, and writes nothing that contradicts the
/// first line.</para>
///
/// <para>The decision rests on the file (<c>takeHasContent</c> is <c>AudioRecorder.HasAudioContent</c>), not on the stop's own
/// report, except for the finish-failed exception above: <c>TakeFinalised</c> and the stop's problem text otherwise only word
/// the crash.log line. Never throws. The stop itself runs on a worker with a bounded wait, because this is called from a
/// closing window and from a Windows shutdown, where waiting for ever is the one thing that must not happen.</para>
///
/// <para>crash.log: a clean stop writes nothing. Otherwise one line, <c>audio: {what happened}; {take} holds audio, so the take is
/// committed to its page</c>, or <c>holds no audio, so nothing is committed and the file is kept</c>, or (owner ruling
/// 2026-10-25) <c>holds audio, but the page already has a recording ({file}), so the page keeps that recording and {take}
/// stays on disk, unlinked (the next launch says it is there, once)</c>, where what happened is <c>the recording stopped at
/// shutdown, but finishing the file: ...</c>, <c>... but releasing the capture: ...</c>, or <c>the recording did not stop
/// within N ms at shutdown (finishing the file was done, but releasing the capture did not return)</c> / <c>(finishing the
/// file was not done[; the finishing problem])</c>.</para></summary>
public static class RecordingShutdown
{
    /// <param name="pageRecording">The file NAME of the recording the take's page already links, when that file has audio; null when
    /// the page has none (owner ruling 2026-10-25).</param>
    /// <param name="markRecorderStopped">Makes the recorder count as stopped after a stop was attempted, whatever its outcome.</param>
    /// <param name="forgetTake">Settles a take that is left (the window forgets its page, path and tick).</param>
    /// <param name="keptOff">Round 4 (owner rulings 2026-10-29): called exactly once, BEFORE <paramref name="forgetTake"/>, when the
    /// take is kept off a page that already has a recording; the window writes the take into the library there (<see cref="KeptOffNotice.Keep"/>)
    /// and schedules the save. Never called for a take that holds no audio, nor for one that is committed.</param>
    public static ShutdownTakeVerdict Run(
        bool recorderRunning, bool takePending, string? takeName, TimeSpan elapsedBeforeStop,
        Func<Task<TimeSpan>> startStop, Func<bool> takeFinalised, Func<bool> takeHasContent, Func<bool> stillRecording,
        Func<string?> stopProblem, Func<string?> pageRecording, Action markRecorderStopped, Action forgetTake,
        int timeoutMs, Action<string> note, Action? keptOff = null)
    {
        if (!recorderRunning)
        {
            // a take that was started but whose recorder has already stopped (an error) is decided by its file, exactly as for a
            // stop that has just ended; its finish counts as failed unless the recorder said it finished
            bool finalisedEarlier;
            try { finalisedEarlier = takeFinalised(); } catch { finalisedEarlier = false; }
            return takePending
                ? Decide(null, TimeSpan.Zero, true, !finalisedEarlier, takeName, takeHasContent, pageRecording, forgetTake, note, keptOff)
                : new ShutdownTakeVerdict(ShutdownTakeAction.None, TimeSpan.Zero, false);
        }

        TimeSpan duration = elapsedBeforeStop;
        bool timedOut = false;
        Exception? failure = null;
        try
        {
            var stop = startStop();
            if (stop.Wait(timeoutMs)) duration = stop.Result;
            else timedOut = true;
        }
        catch (Exception ex) { failure = ex.GetBaseException(); }   // Wait / Result wrap the worker's exception

        // round 3 (item 2): a stop was attempted, so the recorder counts as stopped whatever happened (a finish that hangs
        // leaves the platform objects with the worker); a later close then starts no second stop
        Safe(markRecorderStopped);

        string? problem = null;
        try { problem = stopProblem(); } catch { }
        bool finalised;
        try { finalised = takeFinalised(); } catch { finalised = false; }
        string? cause =
            failure != null ? $"stopping the recording at shutdown threw ({failure.GetType().Name}: {failure.Message}{(problem == null ? "" : "; " + problem)})"
            : timedOut ? $"the recording did not stop within {timeoutMs} ms at shutdown " +
                         (finalised ? "(finishing the file was done, but releasing the capture did not return)"
                                    : $"(finishing the file was not done{(problem == null ? "" : "; " + problem)})")
            : problem != null ? $"the recording stopped at shutdown, but {problem}"
            : null;
        return Decide(cause, duration, !Still(stillRecording), failure != null || !finalised, takeName, takeHasContent, pageRecording, forgetTake, note, keptOff);
    }

    /// <summary>The verdict, and the one place a left take is settled: a Leave is forgotten (<paramref name="forgetTake"/>) so that
    /// a later close finds nothing pending and decides nothing a second time.</summary>
    private static ShutdownTakeVerdict Decide(string? cause, TimeSpan duration, bool resetUi, bool finishFailed, string? takeName,
                                              Func<bool> takeHasContent, Func<string?> pageRecording, Action forgetTake, Action<string> note, Action? keptOff)
    {
        var verdict = Judge(cause, duration, resetUi, finishFailed, takeName, takeHasContent, pageRecording, note, keptOff);
        if (verdict.Action == ShutdownTakeAction.Leave) Safe(forgetTake);
        return verdict;
    }

    private static ShutdownTakeVerdict Judge(string? cause, TimeSpan duration, bool resetUi, bool finishFailed, string? takeName,
                                             Func<bool> takeHasContent, Func<string?> pageRecording, Action<string> note, Action? keptOff)
    {
        bool content;
        try { content = takeHasContent(); } catch { content = false; }
        if (content)
        {
            // OWNER RULING 2026-10-25: a take whose finish failed or timed out never replaces a recording the page already has
            string? kept = null;
            if (finishFailed)
            {
                try { kept = pageRecording(); } catch { kept = "an earlier recording"; }   // cannot tell: the safe direction is to keep the old link
            }
            if (kept != null)
            {
                Safe(note, $"audio: {cause ?? "the recording stopped at shutdown"}; {takeName} holds audio, but the page already has a recording ({kept}), " +
                           $"so the page keeps that recording and {takeName} stays on disk, unlinked (the next launch says it is there, once)");
                // round 4 (owner rulings 2026-10-29): the durable record is written HERE, when the take is kept off, not worked
                // out from file names at the next launch
                if (keptOff != null) Safe(keptOff);
                return new ShutdownTakeVerdict(ShutdownTakeAction.Leave, TimeSpan.Zero, resetUi);
            }
            if (cause != null) Safe(note, $"audio: {cause}; {takeName} holds audio, so the take is committed to its page");
            return new ShutdownTakeVerdict(ShutdownTakeAction.Commit, duration, resetUi);
        }
        Safe(note, $"audio: {cause ?? "the recording stopped at shutdown"}; {takeName} holds no audio, so nothing is committed and the file is kept");
        return new ShutdownTakeVerdict(ShutdownTakeAction.Leave, TimeSpan.Zero, resetUi);
    }

    private static bool Still(Func<bool> stillRecording) { try { return stillRecording(); } catch { return true; } }

    private static void Safe(Action act) { try { act(); } catch { } }

    private static void Safe(Action<string> note, string text) { try { note(text); } catch { } }
}

public enum TakeCommitKind { NoTake, Discarded, Committed, KeptOff }

/// <param name="HadRecording">The page already named a recording before this take.</param>
public readonly record struct TakeCommitResult(TakeCommitKind Kind, bool Replaced, string? Previous, bool HadRecording);

/// <summary>Points a page at a take only once it is on disk with content in it (moved here from
/// <c>MainWindow.CommitRecordedTake</c> so the shutdown path can be driven by the harness). A take that captured nothing is
/// discarded and the page keeps whatever recording it already had: the previous file is never deleted. A take that is
/// committed keeps the start tick it was recorded with, because the ink follows the audio by it. <b>At a session end
/// (<c>atSessionEnd</c>) nothing is deleted at all</b>: a take with no content is neither committed nor removed.
///
/// <para><b>OWNER RULING 2026-10-29 (round 4): keep the good recording EVERYWHERE.</b> When the take's FINISH failed
/// (<c>finishFailed</c>: the stop threw or did not complete) and the page already links a recording whose file has audio, the page
/// KEEPS that recording (file and tick unchanged) and the result is <see cref="TakeCommitKind.KeptOff"/>: nothing is linked,
/// nothing is deleted, and the caller records the take (<see cref="KeptOffNotice.Keep"/>) so the next launch says it is there.
/// This is the Stop and the page-switch half of a rule that <see cref="RecordingShutdown"/> already applied at a close and a
/// session end. A page with no recording still gets the take; a take whose finish succeeded still replaces.</para></summary>
public static class TakeCommit
{
    /// <summary>The crash.log line for a take kept off a page at an ordinary Stop or a page switch (the shutdown paths write theirs
    /// from <see cref="RecordingShutdown"/>).</summary>
    public static string KeptOffLine(string takeName, string keptName, string? problem) =>
        $"audio: the recording stopped, but finishing the file did not complete{(string.IsNullOrEmpty(problem) ? "" : " (" + problem + ")")}; {takeName} holds audio, " +
        $"but the page already has a recording ({keptName}), so the page keeps that recording and {takeName} stays on disk, unlinked (the next launch says it is there, once)";

    public static TakeCommitResult Apply(NotePage? page, string? path, long startTicks,
                                         Func<string, bool> hasContent, Action<string> discardEmpty, bool atSessionEnd,
                                         bool finishFailed = false)
    {
        if (page == null || path == null) return new TakeCommitResult(TakeCommitKind.NoTake, false, null, false);
        bool had = page.AudioFile != null;
        if (!hasContent(path))
        {
            // nothing captured: drop only the empty placeholder the recording created, and never at a session end
            if (!atSessionEnd) { try { discardEmpty(path); } catch { } }
            return new TakeCommitResult(TakeCommitKind.Discarded, false, page.AudioFile, had);
        }
        var previous = page.AudioFile;
        // OWNER RULING 2026-10-29: a take whose finish failed never replaces a good recording (cannot tell: hasContent errs towards
        // "occupied", so the old link is kept)
        if (finishFailed && !string.IsNullOrWhiteSpace(previous) && previous != path && hasContent(previous))
            return new TakeCommitResult(TakeCommitKind.KeptOff, false, previous, true);
        bool replaced = !string.IsNullOrEmpty(previous) && previous != path;
        page.AudioFile = path;
        page.AudioStartTicks = startTicks;
        return new TakeCommitResult(TakeCommitKind.Committed, replaced, previous, had);
    }
}

/// <summary>Round 5 (review major K62; orchestrator, no choice): ONE recording take, with the page, the file and the start tick it
/// was recorded with, fixed when it began, and a flag that says whether it has been DECIDED yet (linked, kept off or discarded).
/// A take is decided exactly once, by whichever path gets there first (a Stop, a page switch, a close, a session end);
/// <see cref="TryDecide"/> is true for that one caller only. The object itself is the recording's generation: a newer take is a
/// different object.</summary>
public sealed class RecordingTake
{
    private int _decided;
    public RecordingTake(NotePage page, string path, long startTicks) { Page = page; Path = path; StartTicks = startTicks; }
    public NotePage Page { get; }
    public string Path { get; }
    public long StartTicks { get; }
    public bool Decided => System.Threading.Volatile.Read(ref _decided) != 0;
    /// <summary>True exactly once, for the caller that decides this take; false for every later caller.</summary>
    public bool TryDecide() => System.Threading.Interlocked.Exchange(ref _decided, 1) == 0;
}

/// <summary>Round 5 (review major K62): the window's "take being captured". Before this, a Stop that returned late (the stop hung in
/// FinishAsync, a session end in a process that survived kept the take off, the user recorded a NEW take, and then the old Stop
/// came back) read <c>_recordingPage</c> / <c>_recordingPath</c> AFTER its await, so it classified, linked and forgot the NEWER take
/// with the old stop's verdict. Now every stop takes the <see cref="RecordingTake"/> at the click (<see cref="Current"/>, before
/// it awaits anything) and settles THAT take with <see cref="Settle"/>: a take that was already decided is left alone, and the book
/// forgets the take only while it is still the current one, so a newer take is never nulled. The recorder's own flag
/// (<c>TakeFinalised</c>) belongs to the CURRENT recording only, so <see cref="FinishFailedFor"/> counts the finish of a take that
/// is no longer the current one as failed (the safe direction: the file stays, the page keeps its good recording, the take is
/// announced once).
///
/// <para><b>Round 6 (review major K74; orchestrator, no choice).</b> The Stop click had the guard, the page-switch stop did not: a
/// page-switch stop that returned late ran its UI tail (button off, red dot, live ink tick cleared) over a newer take that was
/// recording, and the next press then began a phantom take (the recorder returns silently while it is busy). Now every stop asks
/// <see cref="StopTailMayRun"/> before it touches the UI, and a Record press begins a take only when the recorder says it started
/// (<see cref="BeginRecordingAsync"/>). A late stop still decides its OWN take (<see cref="Settle"/>, once) and nothing of a newer one.
/// (<c>Forget</c> is gone: the window always settled the specific take, so it was dead code.)</para></summary>
public sealed class TakeBook
{
    /// <summary>The take being captured, or null.</summary>
    public RecordingTake? Current { get; private set; }

    /// <summary>A new recording started: a new take, and the current one from now on. An earlier take that is still undecided stays
    /// undecided: its own stop settles it.</summary>
    public RecordingTake Begin(NotePage page, string path, long startTicks) => Current = new RecordingTake(page, path, startTicks);

    public bool IsCurrent(RecordingTake? take) => take != null && ReferenceEquals(Current, take);

    /// <summary>The caller that decides <paramref name="take"/>: returns it when this is the first to decide it, otherwise null (it
    /// was decided already, or there is no take). The book forgets it only while it is still the current take.</summary>
    public RecordingTake? Settle(RecordingTake? take)
    {
        if (take == null || !take.TryDecide()) return null;
        if (ReferenceEquals(Current, take)) Current = null;
        return take;
    }

    private int _startsInFlight;

    /// <summary>Round 6 (review major K74): true while a Record press is starting a recording (it awaits the recorder). The take that is
    /// about to begin has no <see cref="Current"/> yet, so a late stop's tail must hold off then too.</summary>
    public bool StartInFlight => System.Threading.Volatile.Read(ref _startsInFlight) > 0;

    /// <summary>What the window says when the Record button is pressed while the recorder is still busy: with a stop that has not
    /// finished, or (round 7, K75) with a start that has not finished. One wording for both (a different one for the starting case is
    /// PARKED for the owner).</summary>
    public const string RecorderBusyStatus = "The last recording is still being finished. Try again in a moment.";

    private int _stopWished;

    /// <summary>Round 7 (review major K75, OWNER RULING 2026-11-10 "stop wins"): the Stop press arrived while a start is still in flight
    /// (the microphone is warming up and there is no take to stop yet). Returns true when it was noted: the window then does nothing
    /// else for this press, and stops the take the moment the start has ended (<see cref="ConsumeStopWish"/>), so the second or so it
    /// caught is settled like any short recording. Returns false when no start is in flight (the Stop press stops the current take).</summary>
    public bool WishStopWhileStarting()
    {
        if (!StartInFlight) return false;
        System.Threading.Volatile.Write(ref _stopWished, 1);
        return true;
    }

    /// <summary>Round 7 (K75): true exactly once after <see cref="WishStopWhileStarting"/> noted a Stop press, for whoever asks first
    /// (the Start branch once its start has ended, or a Stop click that finds the take first); false otherwise. A start that fails or
    /// is refused clears the wish, so it never stops a later take.</summary>
    public bool ConsumeStopWish() => System.Threading.Interlocked.Exchange(ref _stopWished, 0) != 0;

    /// <summary>Round 6 (review major K74): the Record press. Starts the recording through <paramref name="start"/> (the recorder's
    /// StartRecordingAsync: true when it started, false when it is still busy and did NOTHING) and only then begins the take.
    /// Returns the new take, or null when the recorder was busy: then the book is not touched at all (before this, a phantom take
    /// was begun for a file that never got a recording, and the press after it stopped the real recorder and discarded the phantom).
    /// <see cref="StartInFlight"/> holds while it awaits. An exception from <paramref name="start"/> reaches the caller, with the
    /// flag cleared.
    ///
    /// <para><b>Round 7 (review major K75; orchestrator, no choice):</b> only ONE start is ever in flight. A press that arrives while
    /// another press is still starting begins NOTHING: it returns null without calling <paramref name="start"/> and without touching the
    /// book or the flag (before this, the second start began on the same recorder and the same 0-byte placeholder file, and the first
    /// take was replaced as the current one and never decided).</para></summary>
    public async Task<RecordingTake?> BeginRecordingAsync(NotePage page, string path, Func<Task<bool>> start, Func<long> startTicks)
    {
        if (System.Threading.Interlocked.CompareExchange(ref _startsInFlight, 1, 0) != 0) return null;
        System.Threading.Volatile.Write(ref _stopWished, 0);
        RecordingTake? begun = null;
        try
        {
            if (!await start()) return null;
            return begun = Begin(page, path, startTicks());
        }
        finally
        {
            if (begun == null) System.Threading.Volatile.Write(ref _stopWished, 0);
            System.Threading.Interlocked.Decrement(ref _startsInFlight);
        }
    }

    /// <summary>Round 6 (review major K74; orchestrator, no choice): whether the UI tail of a stop that has just returned (the Record
    /// button off, the red dot, the live ink tick, the page-switch player reset) may run. It may not when a newer recording is running
    /// (<paramref name="recorderRunning"/>), is starting (<see cref="StartInFlight"/>) or is the book's current take: that tail would
    /// switch off the button, the dot and the ink sync of a take that is recording. Ask it right after the stop returns, before the commit
    /// settles the take; <paramref name="stopped"/> is the take the stop was asked to end, captured at the click.</summary>
    public bool StopTailMayRun(RecordingTake? stopped, bool recorderRunning) =>
        !recorderRunning && !StartInFlight && (Current == null || ReferenceEquals(Current, stopped));

    /// <summary>Whether the finish of <paramref name="take"/> counts as failed, given the recorder's flag: the flag is this take's only
    /// while it is the current one.</summary>
    public bool FinishFailedFor(RecordingTake? take, bool recorderFinalised) => !IsCurrent(take) || !recorderFinalised;
}

/// <summary>Finding 8: a save that <c>File.Replace</c> could not land is PARKED
/// as <c>library.pending.json</c> (a flushed, complete copy). Nothing used to
/// read it back, and the next good save deleted it.
///
/// <para><i>Orchestrator default 4.</i> At load, a parked copy NEWER than
/// library.json (or beside no library.json at all) fails the load closed and
/// offers to adopt it. A parked copy that is not newer is left alone. A parked
/// file is deleted only by the session that parked it.</para>
///
/// <para>Newer means a strictly later last-write time: the parked copy is the
/// temp file that was renamed into place, so it carries the moment it was
/// written, which is after the write library.json last took. If the times cannot
/// be read the copy is treated as newer, because showing the question is safe
/// and silence is not.</para></summary>
public enum ParkedCopyKind { None, Older, Newer }

public readonly record struct ParkedCopyState(
    ParkedCopyKind Kind, DateTime PendingWrittenUtc, DateTime? LibraryWrittenUtc);

public static class ParkedCopy
{
    public static ParkedCopyState Inspect(string libraryPath, string pendingPath)
    {
        try
        {
            if (!File.Exists(pendingPath))
                return new ParkedCopyState(ParkedCopyKind.None, DateTime.MinValue, null);
        }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, DateTime.MinValue, null); }

        DateTime pending;
        try { pending = File.GetLastWriteTimeUtc(pendingPath); }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, DateTime.MinValue, null); }

        bool libExists;
        try { libExists = File.Exists(libraryPath); }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, pending, null); }
        if (!libExists) return new ParkedCopyState(ParkedCopyKind.Newer, pending, null);

        DateTime lib;
        try { lib = File.GetLastWriteTimeUtc(libraryPath); }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, pending, null); }
        return new ParkedCopyState(pending > lib ? ParkedCopyKind.Newer : ParkedCopyKind.Older, pending, lib);
    }
}

/// <summary>Finding 11: closing the window while recording lost the take.
/// The page was linked to a take only when Stop was pressed or the page was
/// switched, so a take that was running when the window closed (or Quill was
/// killed, or the session ended) sat in audio\ with nothing pointing at it, and
/// <c>AudioRecorder.NextTakePath</c> then skipped it for ever.
///
/// <para><i>Orchestrator default 2 (accepted by the owner, 2026-10-19).</i> The
/// close stops the recording and commits the take BEFORE the close save (that is
/// wired in MainWindow). This is the other half: at load, an audio take on disk
/// that NO PAGE POINTS AT is re-attached to its page by its FILE NAME (a take's name
/// starts with the page's id). No audio file is ever deleted or renamed.</para>
///
/// <para><b>Round-2 rules (the first version of this class got them wrong).</b>
/// <c>page.AudioFile</c> is an ABSOLUTE path, and playback opens exactly that path
/// (<c>File.Exists(_curPage.AudioFile)</c>, on this branch and on main): a
/// dangling path does not play, and nothing looks the file up by name. So
/// "the file the page names is not on disk" does NOT mean "the page has no
/// recording"; it is what a moved data folder (OneDrive folder move, a second PC
/// with another user name, a copied folder) looks like. The rules are:</para>
/// <list type="number">
/// <item>A page that names NO recording at all (null, empty or blank) and has an
/// unattached take with content gets the highest-numbered one, and its start tick
/// is 0 (there was none). This is the only way a take is ever attached.</item>
/// <item>A page that names a recording that exists is left alone. A NEWER
/// unattached take beside it is reported (<see cref="Result.Unattached"/>), never
/// attached: an older take that was replaced and an interrupted newer one look the
/// same on disk. <i>OWNER RULINGS 2026-10-25 and 2026-10-29 (round 4):</i> a take kept OFF a page that already had a recording (its
/// finish failed or timed out) is NOT found by this scan: the window wrote it into the library when it was kept off
/// (<see cref="KeptOffTake"/>), and <see cref="KeptOffNotice"/> tells the user once, whatever the file's name (the scan compares names,
/// and a page whose recording lives in another folder, or is not a take name, hides a newer take from it). What this rule still
/// finds is a take a KILLED process left beside a recording; it is noted in the same record, so that it too is said once.</item>
/// <item>A page that names a recording whose path is gone, where THE SAME FILE NAME
/// is in this library's audio folder with content, is re-pointed at that file
/// (<see cref="Result.Repointed"/>) and its <c>AudioStartTicks</c> is KEPT, so the
/// ink still follows the audio. <i>Orchestrator default (round 2), accepted by the
/// owner on 2026-10-19.</i> It never picks another take.</item>
/// <item>Anything else - a name that is not in the audio folder, a zero-length
/// file of that name - is LEFT UNTOUCHED and reported
/// (<see cref="Result.LeftAlone"/>); the page keeps its path and its ticks.
/// <c>AudioStartTicks</c> of a page that names a recording is never changed
/// except by rule 3, which keeps it.</item>
/// </list>
/// <para>A zero-length file is the placeholder a recording creates before the
/// microphone opens; it is never adopted and never deleted.</para></summary>
public static class AudioTakeAdoption
{
    // {pageId}.m4a | {pageId}-take{n}.m4a | {pageId}-take{yyyyMMdd-HHmmss-fff}.m4a
    // exactly the three names AudioRecorder.NextTakePath hands out.
    private static readonly Regex TakeName = new(
        @"^(?<id>[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})(?:-take(?:(?<ts>\d{8}-\d{6}-\d{3})|(?<n>\d{1,4})))?\.m4a$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Position of a take among one page's takes: the plain name is
    /// first, then take2, take3 ..., then the timestamped fallback names.</summary>
    public readonly record struct TakeOrder(int Number, string Stamp) : IComparable<TakeOrder>
    {
        public int CompareTo(TakeOrder o) =>
            Number != o.Number ? Number.CompareTo(o.Number) : string.CompareOrdinal(Stamp, o.Stamp);
    }

    public sealed record AdoptedTake(Guid PageId, string PageName, string FilePath);

    /// <summary>A page whose recording could not be found and was left exactly as it was.</summary>
    public sealed record LeftAlone(Guid PageId, string PageName, string AudioFile, string Reason);

    public sealed class Result
    {
        /// <summary>Takes nothing pointed at, attached to a page that named no recording.</summary>
        public List<AdoptedTake> Adopted { get; } = new();
        /// <summary>Pages whose absolute path was gone and which now name the SAME file
        /// in this library's audio folder; their start ticks were kept.</summary>
        public List<AdoptedTake> Repointed { get; } = new();
        /// <summary>Takes NEWER than the recording their page already has: kept
        /// on disk, not attached, reported so the owner can decide.</summary>
        public List<AdoptedTake> Unattached { get; } = new();
        /// <summary>Pages naming a recording that is not on disk and not in this
        /// library's audio folder either: untouched.</summary>
        public List<LeftAlone> LeftAlone { get; } = new();
        /// <summary>Round 4: the load changed <see cref="Library.KeptOffTakes"/> (a stale entry pruned, or a take a killed process left
        /// beside a recording noted for the one-time notice).</summary>
        public bool RecordsChanged { get; set; }
        /// <summary>True when the load changed the model (the window must save).</summary>
        public bool ChangedModel => Adopted.Count > 0 || Repointed.Count > 0 || RecordsChanged;
    }

    public static bool TryParseTake(string fileName, out Guid pageId, out TakeOrder order)
    {
        pageId = Guid.Empty; order = default;
        var m = TakeName.Match(fileName ?? "");
        if (!m.Success || !Guid.TryParse(m.Groups["id"].Value, out pageId)) return false;
        if (m.Groups["ts"].Success) order = new TakeOrder(1000, m.Groups["ts"].Value);
        else if (m.Groups["n"].Success) order = new TakeOrder(int.Parse(m.Groups["n"].Value), "");
        else order = new TakeOrder(1, "");
        return true;
    }

    private static bool HasContent(string path)
    {
        try { return new FileInfo(path).Length > 0; }
        catch { return false; }   // cannot tell: do not adopt, do not touch
    }

    private static bool Exists(string? path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && File.Exists(path); }
        catch { return true; }    // cannot tell: assume it is there, never replace it
    }

    public static Result Adopt(Library lib, string audioDir)
    {
        var result = new Result();
        bool haveDir;
        try { haveDir = Directory.Exists(audioDir); } catch { haveDir = false; }
        // round 4: an entry whose file is gone has nothing left to tell
        try { if (KeptOffNotice.Prune(lib, audioDir)) result.RecordsChanged = true; } catch { }

        // the best (highest-numbered) take with content, per page id
        var best = new Dictionary<Guid, (TakeOrder Order, string Path)>();
        if (haveDir)
        {
            string[] files;
            try { files = Directory.GetFiles(audioDir, "*.m4a"); }
            catch { files = Array.Empty<string>(); }
            foreach (var f in files)
            {
                if (!TryParseTake(System.IO.Path.GetFileName(f), out var id, out var order)) continue;
                if (!HasContent(f)) continue;
                if (!best.TryGetValue(id, out var cur) || order.CompareTo(cur.Order) > 0) best[id] = (order, f);
            }
        }

        var attachedIds = new HashSet<Guid>();   // an id shared by two pages is attached to the first only
        foreach (var nb in lib.Notebooks)
            foreach (var sec in nb?.Sections ?? new List<Section>())
                foreach (var page in sec?.Pages ?? new List<NotePage>())
                {
                    if (page == null) continue;
                    var named = page.AudioFile;
                    if (string.IsNullOrWhiteSpace(named))
                    {
                        // rule 1: names no recording at all
                        if (haveDir && best.TryGetValue(page.Id, out var take) && attachedIds.Add(page.Id))
                        {
                            page.AudioFile = take.Path;
                            page.AudioStartTicks = 0;
                            result.Adopted.Add(new AdoptedTake(page.Id, page.Name, take.Path));
                        }
                        continue;
                    }

                    if (!Exists(named))
                    {
                        // rule 3 or 4: the absolute path is gone
                        string? sameName = null;
                        string why = "the file is not in this library's audio folder";
                        try
                        {
                            var fileName = System.IO.Path.GetFileName(named);
                            if (haveDir && !string.IsNullOrEmpty(fileName))
                            {
                                var candidate = System.IO.Path.Combine(audioDir, fileName);
                                if (File.Exists(candidate))
                                {
                                    if (HasContent(candidate)) sameName = candidate;
                                    else why = "a file of that name is in this library's audio folder but it is empty";
                                }
                            }
                            else if (!haveDir) why = "this library has no audio folder";
                        }
                        catch { }
                        if (sameName == null)
                        {
                            result.LeftAlone.Add(new LeftAlone(page.Id, page.Name, named, why));
                            continue;
                        }
                        page.AudioFile = sameName;     // AudioStartTicks is deliberately NOT touched
                        result.Repointed.Add(new AdoptedTake(page.Id, page.Name, sameName));
                        named = sameName;
                    }

                    // rule 2 (and after rule 3): report a NEWER unattached take, never attach it
                    if (best.TryGetValue(page.Id, out var newer) &&
                        TryParseTake(System.IO.Path.GetFileName(named), out var curId, out var curOrder) &&
                        curId == page.Id && newer.Order.CompareTo(curOrder) > 0)
                    {
                        result.Unattached.Add(new AdoptedTake(page.Id, page.Name, newer.Path));
                        // round 4: noted ONCE in the library (a take already recorded, announced or not, is left as it is)
                        try { if (KeptOffNotice.Note(lib, page.Id, newer.Path)) result.RecordsChanged = true; } catch { }
                    }
                }
        return result;
    }

    /// <summary>What the status line says about what the load really did, or null
    /// when it did nothing the user needs told. "Recovered" is only ever said of a
    /// take that was attached to a page that had none; a page whose path merely
    /// moved with the folder is "re-linked", because nothing was lost there. <b>Round 4 (owner rulings 2026-10-29):</b> a newer take
    /// beside a recording is NOT said here any more: a status line fades after about three seconds and this is said only once, so it
    /// is a dialog the user dismisses (<see cref="KeptOffNotice"/>).</summary>
    public static string? StatusLine(Result r)
    {
        var parts = new List<string>();
        if (r.Adopted.Count == 1)
            parts.Add($"Recovered a recording for \"{r.Adopted[0].PageName}\" that was not saved when Quill last stopped.");
        else if (r.Adopted.Count > 1)
            parts.Add($"Recovered {r.Adopted.Count} recordings that were not saved when Quill last stopped.");
        if (r.Repointed.Count == 1)
            parts.Add($"Re-linked the recording for \"{r.Repointed[0].PageName}\" to this notebooks folder (its saved location no longer existed).");
        else if (r.Repointed.Count > 1)
            parts.Add($"Re-linked {r.Repointed.Count} recordings to this notebooks folder (their saved locations no longer existed).");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    /// <summary>Round 3 (fix-round reviewer, minor 4): the decision to SHOW the status line, apart from its words.
    /// Calls <paramref name="show"/> exactly once with <see cref="StatusLine"/> when there is something to say, and
    /// never otherwise. Returns whether it did. (Muting the line with <c>said.Length &lt; 0</c> inside MainWindow stayed
    /// green because only the words were ever checked.)</summary>
    public static bool Announce(Result? r, Action<string> show)
    {
        if (r == null) return false;
        var said = StatusLine(r);
        if (said != null) { show(said); return true; }
        return false;
    }
}

/// <summary>Round 4 (OWNER RULINGS 2026-10-29): the next-launch notice for a recording that was KEPT OFF a page.
///
/// <para><b>The rulings.</b> (1) Such a take is announced at the next launch EVERY time it happens. Round 3 inferred it at launch from
/// file names (a take whose name sorted after the page's linked recording), so it stayed silent when the page's recording lived in
/// another folder (a changed storage folder, the LectureInk migration), was not a take name, or sorted after the new take. Now a
/// durable record, <see cref="KeptOffTake"/>, is written into the library AT THE MOMENT the take is kept off
/// (<see cref="Keep"/>), and the notice is driven by the record alone. (2) It is said ONCE, at the next launch only, never again for that
/// take; the file stays and nothing is deleted. <see cref="KeptOffTake.Announced"/> persists that it was said, written only when true.</para>
///
/// <para><b>ORCHESTRATOR DEFAULT</b> (the owner may overrule it): because it is said only once and a status line fades after about three
/// seconds, it is shown the way the backup notice is, as a dialog the user dismisses (<see cref="AnnounceAsync"/>, wired in
/// MainWindow.BeginLibraryLoadAsync).</para>
///
/// <para><b>OWNER RULINGS 2026-11-04 (round 5).</b> (1) The notice counts as SAID only once its dialog has actually appeared
/// (<see cref="AnnounceAsync"/> marks it only after <c>show</c> reports that the dialog opened and was dismissed). If it cannot open
/// (another ContentDialog is open: About, Insert Table, a rename, within the first second), Quill tries again until it can, so it
/// appears as soon as that dialog closes, in the same session; a fading status line is not "said". If the app closes first, the take
/// stays unsaid and the next launch shows it. (2) A record is NEVER dropped before it has been said: <see cref="Prune"/> drops an
/// entry only when the folder it was kept in can be seen AND the file is really gone; an unreachable drive or old storage folder keeps
/// the record. (4) With several kept-off takes the ONE notice lists every page with its recording's file name.</para>
///
/// <para><b>OWNER RULINGS 2026-11-08 (round 6, answers to the round-5 review).</b> (1) A take kept off DURING a session is told at the
/// NEXT launch only: the launch notice, retry loop included, lists only the records that existed at launch (<see cref="TakesAtLaunch"/>)
/// and never absorbs or marks said a take of this session. (2) "Said" means DISMISSED: closing Quill while the notice is on screen
/// leaves it unsaid and it is shown again at the next launch. (3) Orchestrator, from the review: <see cref="Prune"/> drops an unsaid
/// record only when the file is CONFIRMED missing (the owner's "really gone"): a file the user cannot read, or a path that is too long,
/// in a folder that can be seen keeps its record.</para>
///
/// <para>The record is also the dedupe table for <see cref="AudioTakeAdoption"/>'s scan, which still finds a take a KILLED process left
/// beside a recording and notes it with <see cref="Note"/>: whether it was said is the entry, not the scan. An entry whose file is gone
/// is pruned at load (<see cref="Prune"/>); a reused file name is a NEW take (<see cref="Keep"/> replaces the entry, unannounced).</para></summary>
public static class KeptOffNotice
{
    /// <summary>The dialog's title.</summary>
    public const string Title = "A newer recording was kept off its page";

    /// <summary>What <see cref="Prepare"/> found: the words, and the entries to mark once they have been shown.</summary>
    public sealed class Plan
    {
        public string Text { get; init; } = "";
        public List<KeptOffTake> Entries { get; init; } = new();
    }

    private static string NameOf(string? path)
    {
        try { return System.IO.Path.GetFileName(path ?? "") ?? ""; } catch { return ""; }
    }

    /// <summary>File.Exists NEVER throws: it answers false for a missing file, a missing folder and an unreachable drive alike, so a
    /// false here means "not found", never "gone". (The round-4 version wrapped it in a try/catch that returned true, "cannot tell:
    /// assume it is there"; that catch could never run, and a take on an unplugged drive was forgotten before it was said.)</summary>
    private static bool Exists(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    /// <summary>True when the folder that holds <paramref name="path"/> can be seen. Directory.Exists never throws either, so this
    /// tests the folder itself: an unplugged drive, an offline share and a storage folder that has been moved all answer false, and
    /// for them "the file is not there" proves nothing.</summary>
    private static bool FolderThere(string? path)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(path ?? "");
            return !string.IsNullOrEmpty(dir) && Directory.Exists(dir);
        }
        catch { return false; }
    }

    private static bool HasContent(string path)
    {
        try { return new FileInfo(path).Length > 0; }
        catch { return false; }
    }

    private static bool Has(Library lib, Guid pageId, string name) =>
        lib.KeptOffTakes != null && lib.KeptOffTakes.Any(t => t != null && t.PageId == pageId && string.Equals(NameOf(t.File), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Writes the record: <paramref name="path"/> was kept off the page <paramref name="pageId"/>. Replaces an entry for the
    /// same page and file name (a name that is free again is a NEW take, said again). Returns true when the model changed (the caller
    /// schedules the save). Never throws.</summary>
    public static bool Keep(Library? lib, Guid pageId, string? path)
    {
        try
        {
            if (lib == null || pageId == Guid.Empty || string.IsNullOrWhiteSpace(path)) return false;
            var name = NameOf(path);
            if (name.Length == 0) return false;
            var list = lib.KeptOffTakes ??= new List<KeptOffTake>();
            list.RemoveAll(t => t != null && t.PageId == pageId && string.Equals(NameOf(t.File), name, StringComparison.OrdinalIgnoreCase));
            list.Add(new KeptOffTake { PageId = pageId, File = path!, Announced = false });
            return true;
        }
        catch { return false; }
    }

    /// <summary>The scan's entry point: records a newer take found beside a recording ONLY when no entry for that page and file name
    /// exists yet (an announced one stays announced). Returns true when it added one.</summary>
    public static bool Note(Library lib, Guid pageId, string path)
    {
        var name = NameOf(path);
        if (name.Length == 0 || Has(lib, pageId, name)) return false;
        return Keep(lib, pageId, path);
    }

    /// <summary>Round 7 (review minor m4): the one place a file name is put under the audio folder. Path.Combine on this runtime never throws
    /// for a non-null pair (measured: NUL, pipes and wildcards all combine), so the two catches below could not be reached by any input and
    /// the mutant that made the one in <see cref="IsGone"/> drop a record stayed unseen. tools/DataSafetyProof swaps in a combiner that
    /// throws, to prove a record that cannot be judged is KEPT. Nothing in the app assigns it.</summary>
    internal static Func<string, string, string> CombineForTest = System.IO.Path.Combine;

    private static string? Resolve(KeptOffTake t, string audioDir)
    {
        if (Exists(t.File)) return t.File;
        var name = NameOf(t.File);
        if (name.Length == 0) return null;
        string candidate;
        try { candidate = CombineForTest(audioDir ?? "", name); } catch { return null; }
        return Exists(candidate) ? candidate : null;
    }

    /// <summary>What a look at a path could tell (round 6, review minor IsGone): <see cref="Missing"/> only when the system itself says
    /// "no such file" (or the path is a folder); <see cref="Unknown"/> for everything else, such as a file the user may not read or a path
    /// that is too long, where File.Exists also answers false although the file is there.</summary>
    private enum FileState { Present, Missing, Unknown }

    private static FileState StateOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return FileState.Missing;
        try
        {
            return (File.GetAttributes(path) & FileAttributes.Directory) != 0 ? FileState.Missing : FileState.Present;
        }
        catch (FileNotFoundException) { return FileState.Missing; }
        catch (DirectoryNotFoundException) { return FileState.Missing; }
        catch { return FileState.Unknown; }
    }

    /// <summary>OWNER RULING 2026-11-04 (and "really gone", round 6): an entry is GONE only when its file is CONFIRMED missing at its
    /// recorded path AND under this library's audio folder by name, AND the folder it was kept in can be seen. A file that cannot be
    /// found in a folder that cannot be seen (an unplugged drive, an old storage folder that moved, an offline share), or that the system
    /// cannot tell about (not readable, a path that is too long), is not gone, so its record stays and the take is said when it can be.
    /// An entry with no path at all can never be said and is dropped.</summary>
    private static bool IsGone(KeptOffTake? t, string audioDir)
    {
        if (t == null || string.IsNullOrWhiteSpace(t.File)) return true;
        if (Resolve(t, audioDir) != null) return false;
        if (!FolderThere(t.File)) return false;
        if (StateOf(t.File) != FileState.Missing) return false;
        var name = NameOf(t.File);
        if (name.Length == 0) return true;
        string candidate;
        try { candidate = CombineForTest(audioDir ?? "", name); } catch { return false; }
        return StateOf(candidate) == FileState.Missing;
    }

    /// <summary>Drops entries that are GONE (<see cref="IsGone"/>), said or not, and turns an empty list back into null so the library
    /// is byte-identical to one that never had any. Returns true when something changed. Nothing on disk is touched.</summary>
    public static bool Prune(Library? lib, string audioDir)
    {
        var list = lib?.KeptOffTakes;
        if (lib == null || list == null) return false;
        int before = list.Count;
        list.RemoveAll(t => IsGone(t, audioDir));
        if (list.Count == before) return false;
        if (list.Count == 0) lib.KeptOffTakes = null;
        return true;
    }

    private static NotePage? FindPage(Library lib, Guid id)
    {
        foreach (var nb in lib.Notebooks ?? new List<Notebook>())
            foreach (var sec in nb?.Sections ?? new List<Section>())
                foreach (var page in sec?.Pages ?? new List<NotePage>())
                    if (page != null && page.Id == id) return page;
        return null;
    }

    /// <summary>OWNER ANSWER 2026-11-08 (round 6): the records that exist NOW, by reference. The launch takes this snapshot once, before
    /// the session can add any, and hands it to <see cref="AnnounceAsync"/>: the launch notice (and its retry loop) lists only these. A
    /// take kept off later in the session is not among them, so it is neither listed nor marked said; it is told at the NEXT launch.</summary>
    public static HashSet<KeptOffTake> TakesAtLaunch(Library? lib) =>
        lib?.KeptOffTakes == null ? new HashSet<KeptOffTake>() : new HashSet<KeptOffTake>(lib.KeptOffTakes.Where(t => t != null));

    /// <summary>What is due to be said NOW: every entry not yet announced whose file is still there with content, whose page still
    /// exists, and that the page does not link (a take the page links is not kept off anything). With <paramref name="launchTakes"/>
    /// only those records (round 6, OWNER ANSWER 2026-11-08: a take kept off during this session is told at the next launch only).
    /// Null when there is nothing. Writes nothing.</summary>
    public static Plan? Prepare(Library? lib, string audioDir, HashSet<KeptOffTake>? launchTakes = null)
    {
        var list = lib?.KeptOffTakes;
        if (lib == null || list == null) return null;
        var entries = new List<KeptOffTake>();
        var names = new List<string>();
        var files = new List<string>();
        foreach (var t in list)
        {
            if (t == null || t.Announced) continue;
            if (launchTakes != null && !launchTakes.Contains(t)) continue;
            var file = Resolve(t, audioDir);
            if (file == null || !HasContent(file)) continue;
            var page = FindPage(lib, t.PageId);
            if (page == null) continue;
            if (string.Equals(page.AudioFile, file, StringComparison.OrdinalIgnoreCase)) continue;
            entries.Add(t); names.Add(page.Name); files.Add(NameOf(file));
        }
        if (entries.Count == 0) return null;
        // OWNER RULING 2026-11-04: with several takes the ONE notice lists every page with its recording's file name (the dialog scrolls)
        string text = entries.Count == 1
            ? $"A newer recording for \"{names[0]}\" was kept off the page. It may be unfinished, so the page keeps the recording it already had. " +
              $"The newer file, {files[0]}, is still in the audio folder, and nothing was deleted. Quill tells you this only once."
            : $"{entries.Count} newer recordings were kept off their pages. They may be unfinished, so the pages keep the recordings " +
              "they already had. The newer files are still in the audio folder, and nothing was deleted. Quill tells you this only once.\n\n" +
              string.Join("\n", names.Select((n, i) => $"Page \"{n}\": {files[i]}"));
        return new Plan { Text = text, Entries = entries };
    }

    /// <summary>Persists that the entries of <paramref name="plan"/> were shown: <see cref="KeptOffTake.Announced"/> becomes true.</summary>
    public static void MarkShown(Library lib, Plan plan)
    {
        foreach (var t in plan.Entries) t.Announced = true;
    }

    /// <summary>The whole decision: says what is due ONCE and marks it said, <b>only after the dialog has actually appeared</b> (OWNER
    /// RULING 2026-11-04; review major K61). <paramref name="show"/> opens the window's dialog and returns true once it has been shown
    /// and dismissed; false (or an exception) means it could not open, for instance because another ContentDialog was open, and
    /// NOTHING is marked: a fading status line is not "said". Then <paramref name="waitToRetry"/> is awaited and the dialog is tried
    /// again (a second look at what is due) for as long as it returns true; the
    /// window waits a second and stops when it is closing. With no <paramref name="waitToRetry"/>, or once it returns false, the take
    /// stays unsaid and the next launch shows it. <paramref name="changed"/> is told the model changed (the window schedules the save).
    /// Returns whether the dialog was shown. A second call, in this process or after a reload of the saved library, shows nothing
    /// for the same take.
    ///
    /// <para><b>OWNER ANSWERS 2026-11-08 (round 6).</b> (1) A take kept off DURING this session is told at the NEXT launch only (the
    /// 2026-10-29 ruling stands): the notice and its retry loop list only <paramref name="launchTakes"/>, the records that existed at
    /// launch (the window takes the snapshot itself, before anything can be recorded; without one the snapshot is taken here, once, at
    /// the first look). A session's take is never listed and never marked said (before this the retry looked again and let it join).
    /// (2) "Said" means DISMISSED: <c>show</c> returns only after the user closed the dialog, and nothing is marked before that, so
    /// closing Quill while the notice is on screen leaves it unsaid and it is shown again at the next launch.</para></summary>
    public static async Task<bool> AnnounceAsync(Library? lib, string audioDir, Func<string, Task<bool>> show, Action? changed,
                                                 Func<Task<bool>>? waitToRetry = null, HashSet<KeptOffTake>? launchTakes = null)
    {
        if (lib == null) return false;
        launchTakes ??= TakesAtLaunch(lib);
        while (true)
        {
            Plan? plan;
            try { plan = Prepare(lib, audioDir, launchTakes); } catch { return false; }
            if (plan == null) return false;
            bool shown;
            try { shown = await show(plan.Text); } catch { shown = false; }
            if (shown)
            {
                MarkShown(lib, plan);
                try { changed?.Invoke(); } catch { }
                return true;
            }
            bool again;
            try { again = waitToRetry != null && await waitToRetry(); } catch { again = false; }
            if (!again) return false;
        }
    }
}
