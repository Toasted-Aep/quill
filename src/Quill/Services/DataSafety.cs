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

/// <summary>Round 8 (OWNER RULING 2026-11-10: replace the flags with ONE per-take state machine). The phases of ONE take. <see cref="Idle"/>
/// is "no take" (the machine's phase when nothing is starting, recording or stopping); <see cref="Decided"/> is the take's last
/// phase (linked, kept off, discarded, or its start failed).</summary>
public enum TakePhase { Idle, Starting, Recording, Stopping, Decided }

/// <summary>Why a take was asked to stop. Only the FIRST request of a take counts (it words the status line); every later request,
/// from any entry point, joins the same stop.</summary>
public enum StopReason { Button, PageSwitch, PageDelete, WindowClose, SessionEnd, MicLost }

/// <summary>How a take was decided. <see cref="Left"/> is a take a shutdown did not commit and whose file was kept.</summary>
public enum TakeOutcome { Pending, Committed, KeptOff, Discarded, StartFailed, Left }

/// <summary>What the platform stop of a take reported: its length and its OWN report (never the recorder's mutable flags).</summary>
public readonly record struct PlatformStopResult(TimeSpan Duration, RecorderStopReport Report);

/// <summary>Round 8: everything the user sees of the recorder, as ONE value. The window's Render(view) writes the Record button, the red dot,
/// the live ink tick, the timer, the status line and the dial's record cell from it and from nothing else; no continuation sets those
/// directly. <see cref="ButtonOn"/> is true while the take starts (and no stop was asked) or records; <see cref="DotRecording"/> while the
/// device runs (recording or stopping); <see cref="LiveTicks"/> is the take's start tick while the device runs; <see cref="Status"/> is the
/// last line the machine said and <see cref="StatusSerial"/> counts the lines, so the window shows each exactly once.</summary>
public readonly record struct TakeView(TakePhase Phase, bool ButtonOn, bool DotRecording, long? LiveTicks, TimeSpan Elapsed, string? Status, int StatusSerial)
{
    /// <summary>The tick the canvas syncs ink by: the live take's while one runs, else the page's recording (playback), else none. A playback
    /// continuation that finishes late can therefore never overwrite a newer take's tick (audit F8).</summary>
    public long? SurfaceTicks(long? playbackTicks) => LiveTicks ?? playbackTicks;
}

/// <summary>Round 8: what the window gives the machine. Everything defaults to a harmless no-op so tools/DataSafetyProof supplies only what it
/// observes. <see cref="Render"/>, <see cref="KeepOff"/>, <see cref="Changed"/>, <see cref="Note"/> and <see cref="Decided"/> are called while
/// the machine holds its lock and must not call back into it.</summary>
public sealed class TakeHost
{
    /// <summary>The file a new take on a page records to (the window creates the audio folder here: a folder that cannot be created is a
    /// failed start with a status line, audit F6).</summary>
    public Func<NotePage, string> PathFor { get; init; } = _ => throw new InvalidOperationException("no PathFor");
    /// <summary>The platform start. Null: the recorder's real start. tools/DataSafetyProof hands in a start it can hold open.</summary>
    public Func<string, Task>? StartDevice { get; init; }
    public Action<TakeView> Render { get; init; } = _ => { };
    public Func<string, bool> HasContent { get; init; } = AudioRecorder.HasAudioContent;
    public Action<string> DeleteFile { get; init; } = p => { if (File.Exists(p)) File.Delete(p); };
    /// <summary>The durable record of a take kept off its page (KeptOffNotice.Keep and the save).</summary>
    public Action<NotePage, string> KeepOff { get; init; } = (_, _) => { };
    /// <summary>The model changed (the window schedules the save).</summary>
    public Action Changed { get; init; } = () => { };
    public Action<string> Note { get; init; } = _ => { };
    /// <summary>Runs an action on the UI thread (the microphone-lost event arrives on another thread).</summary>
    public Action<Action> Post { get; init; } = a => a();
    /// <summary>Runs the platform stop off the UI thread (audit F12: the release no longer runs on it).</summary>
    public Func<Func<Task<PlatformStopResult>>, Task<PlatformStopResult>> RunOffUi { get; init; } = f => Task.Run(f);
    /// <summary>A take was decided by an ordinary stop (not at a shutdown).</summary>
    public Action<RecordingTake> Decided { get; init; } = _ => { };
}

/// <summary>Round 5 (review major K62; orchestrator, no choice): ONE recording take, with the page, the file and the start tick it
/// was recorded with, fixed when it began, and a flag that says whether it has been DECIDED yet (linked, kept off or discarded).
/// A take is decided exactly once, by whichever path gets there first (a Stop, a page switch, a close, a session end);
/// <see cref="TryDecide"/> is true for that one caller only. The object itself is the recording's generation: a newer take is a
/// different object. <b>Round 8:</b> the take also carries its PHASE and its single <see cref="Decision"/> task; the machine
/// (<see cref="TakeMachine"/>) is the only writer.</summary>
public sealed class RecordingTake
{
    private int _decided;
    private int _phase = (int)TakePhase.Starting;
    internal int StartHandled;
    internal int KeptOffRecorded;
    /// <summary>Set when a window close or a session end has taken the decision of this take (<see cref="TakeMachine.StopForShutdown"/>): the stop's own
    /// tail then decides nothing, so one decision, one crash.log line and, at a shutdown, no empty placeholder deleted (skeptic re-mirror, K36 / K47).</summary>
    internal int ShutdownOwned;
    internal DateTime StartedUtc;
    internal TimeSpan Frozen;
    internal Task? DeviceStart;
    internal Task<PlatformStopResult>? PlatformStop;
    internal readonly TaskCompletionSource DecisionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RecordingTake(NotePage page, string path, long startTicks) { Page = page; Path = path; StartTicks = startTicks; }
    public NotePage Page { get; }
    public string Path { get; }
    /// <summary>The recorder's start tick: set when the start has ended (0 before).</summary>
    public long StartTicks { get; internal set; }
    public bool Decided => System.Threading.Volatile.Read(ref _decided) != 0;
    /// <summary>True exactly once, for the caller that decides this take; false for every later caller.</summary>
    public bool TryDecide() => System.Threading.Interlocked.Exchange(ref _decided, 1) == 0;

    public TakePhase Phase { get => (TakePhase)System.Threading.Volatile.Read(ref _phase); internal set => System.Threading.Volatile.Write(ref _phase, (int)value); }
    /// <summary>The reason of the FIRST stop request; null while none was made.</summary>
    public StopReason? Reason { get; internal set; }
    public bool StopRequested => Reason != null;
    /// <summary>True from the moment the platform start has ended until the take is decided (the device runs, or is being stopped).</summary>
    public bool DeviceRunning { get; internal set; }
    /// <summary>The file already held audio when the take began (then a failed start never deletes it).</summary>
    public bool OccupiedBefore { get; internal set; }
    public TakeOutcome Outcome { get; internal set; }
    /// <summary>How many times this take's decision reached <see cref="TakeCommit.Apply"/> (the harness asserts: at most once, whoever asks).</summary>
    public int Applications { get => System.Threading.Volatile.Read(ref _applications); }
    private int _applications;
    internal void CountApplication() => System.Threading.Interlocked.Increment(ref _applications);
    /// <summary>Completes when the take is decided; the SAME task for every stop request, whoever makes it.</summary>
    public Task Decision => DecisionSource.Task;
}

/// <summary>Round 8 (OWNER RULING 2026-11-10): the ONE owner of "is something starting, recording or stopping". Seven rounds each found one more
/// timing gap because that question had two owners (the take book and the recorder), neither knew a take was STARTING or STOPPING, every entry
/// point inferred the phase from the recorder's IsRecording (false while starting, true while stopping), and the UI was written by whichever
/// continuation finished last. Now there is ONE take at a time, with a phase, and:
///
/// <para><b>Phases.</b> Idle (no take) -> Starting (the platform start is in flight) -> Recording -> Stopping (the platform stop is in flight)
/// -> Decided (the take is linked to its page, kept off it, discarded, or its start failed; the machine is Idle again). A request to stop
/// made while Starting is remembered, and the take stops the moment it has started (OWNER RULING 2026-11-10: STOP WINS).</para>
///
/// <para><b>One idempotent stop.</b> <see cref="RequestStop"/> may be called by any entry point in any phase: the Record/Stop button, a page
/// switch, deleting a page, the window closing, a Windows session end, the microphone being lost. The FIRST request starts the take's single
/// stop-and-decide; every later request gets the SAME <see cref="RecordingTake.Decision"/> task and runs no second platform stop, no second
/// Cleanup and no second decision. A take is decided exactly once (<see cref="RecordingTake.TryDecide"/>), with the page, the file and the
/// tick it began with. The shutdown paths (<see cref="StopForShutdown"/>) wait, within their bounds, on the same platform stop.</para>
///
/// <para><b>One start at a time.</b> A Record press while a take is Starting, Recording (that press is a stop) or Stopping begins nothing:
/// while a stop is requested it says <see cref="BusyStatus"/>, so two takes never share a file.</para>
///
/// <para><b>One Render.</b> Every transition calls <see cref="TakeHost.Render"/> with a <see cref="TakeView"/>; nothing else writes the
/// Record button, the dot, the live ink tick, the timer or the status line. The recorder (<see cref="AudioRecorder"/>) is the device this
/// machine drives; its own flags are the device's private business and nothing here decides by them.</para>
///
/// <para>Thread rules: every state change is under one lock; the machine's own continuations run on the caller's context (the window's UI
/// thread); the platform start and stop run off it, so a blocked UI thread (a close) can still wait on them within a bound.</para></summary>
public sealed class TakeMachine
{
    /// <summary>What the window says when a Record press arrives while a stop is already requested or running. One wording for a start
    /// being stopped and for a stop in flight (a different one for the starting case is PARKED for the owner).</summary>
    public const string BusyStatus = "The last recording is still being finished. Try again in a moment.";

    /// <summary>PARKED FOR THE OWNER (OWNER RULING 2026-11-10 item 3 fixes the behaviour, the wording is a default): the microphone was lost.</summary>
    public const string MicLostKept = "The microphone was lost. The recording was stopped and kept.";
    public const string MicLostEmpty = "The microphone was lost. Nothing was captured.";
    public const string MicLostKeptOff = "The microphone was lost, and the recording could not be finished, so this page keeps the recording it already had. The new take is still in the audio folder; Quill tells you about it once, the next time it starts.";
    public const string KeptOffStatus = "The recording could not be finished, so this page keeps the recording it already had. The new take is still in the audio folder; Quill tells you about it once, the next time it starts.";

    /// <summary>PARKED FOR THE OWNER (the wording is a default): a Record press while an export is walking through the pages begins nothing.</summary>
    public const string ExportBusyStatus = "A page export is running. Press Record again when it has finished.";

    private readonly object _lock = new();
    private int _visitScopes;
    private readonly AudioRecorder _device;
    private readonly TakeHost _host;
    private RecordingTake? _current;
    private RecordingTake? _last;
    private string? _status;
    private int _statusSerial;

    public TakeMachine(AudioRecorder device, TakeHost host)
    {
        _device = device;
        _host = host;
        _device.DeviceLost += OnDeviceLost;
    }

    /// <summary>The take that is starting, recording or stopping, or null (Idle).</summary>
    public RecordingTake? Current { get { lock (_lock) return _current; } }

    /// <summary>The take decided last (kept for the harness and the window's logs).</summary>
    public RecordingTake? Last { get { lock (_lock) return _last; } }

    public TakePhase Phase { get { lock (_lock) return _current?.Phase ?? TakePhase.Idle; } }

    public TakeView View { get { lock (_lock) return BuildView(); } }

    /// <summary>Renders the current state now (the window calls it when something Render shows changed without a transition).</summary>
    public void Refresh() { lock (_lock) RenderLocked(); }

    /// <summary>One tick of the recorder's timer: the elapsed time is rendered while a take records, never otherwise.</summary>
    public void OnTick() { lock (_lock) { if (_current?.Phase == TakePhase.Recording) RenderLocked(); } }

    // ---- the entry points ------------------------------------------------------------------------------------------------

    /// <summary>The Record button and the dial's record cell. Idle: begins a take on <paramref name="page"/> (null page: nothing begins and
    /// the button is rendered off, audit F7). Starting or Recording: this press is a STOP (stop wins). A stop already requested or in flight:
    /// begins nothing and says <see cref="BusyStatus"/>. The task ends when the start has ended (a begin) or the take is decided (a stop).</summary>
    public Task Press(NotePage? page)
    {
        lock (_lock)
        {
            var t = _current;
            if (t == null)
            {
                if (page == null) { RenderLocked(); return Task.CompletedTask; }
                if (_visitScopes > 0) { Say(ExportBusyStatus); RenderLocked(); return Task.CompletedTask; }   // the page on screen is only visited, never recorded on
                return BeginLocked(page);
            }
            if (t.StopRequested || t.Phase == TakePhase.Stopping)
            {
                Say(BusyStatus);
                RenderLocked();
                return Task.CompletedTask;
            }
            RequestStopLocked(t, StopReason.Button);
            return t.Decision;
        }
    }

    /// <summary>OWNER RULING 2026-11-11 - AN EXPORT DOES NOT TOUCH A RECORDING. The export loops (PDF, SVG, HTML, PNGs, Markdown) walk the live
    /// surface through pages and back in a <c>finally</c>; that is a programmatic VISIT, not the user leaving the page. While a scope returned
    /// here is held, <see cref="PageVisit"/> requests no stop, so a take that is starting, recording or stopping goes on, untouched, on its own
    /// page, and a Record press begins nothing (<see cref="ExportBusyStatus"/>). Dispose the scope AFTER the visit back to the page the user
    /// was on. Scopes nest.</summary>
    public IDisposable BeginProgrammaticVisits()
    {
        lock (_lock) _visitScopes++;
        return new VisitScope(this);
    }

    /// <summary>True while a programmatic-visit scope is held (the window's page-switch tail leaves the player and the recorder's UI alone).</summary>
    public bool ProgrammaticVisit { get { lock (_lock) return _visitScopes > 0; } }

    private sealed class VisitScope : IDisposable
    {
        private TakeMachine? _owner;
        public VisitScope(TakeMachine owner) { _owner = owner; }
        public void Dispose()
        {
            var owner = System.Threading.Interlocked.Exchange(ref _owner, null);
            if (owner == null) return;
            lock (owner._lock) { if (owner._visitScopes > 0) owner._visitScopes--; }
        }
    }

    /// <summary>OWNER RULING 2026-11-10 item 1: deleting or trashing a page, its section or its notebook WHILE it records. When the take belongs to
    /// a page <paramref name="within"/> says is about to be moved, the take is stopped through the ONE stop (<see cref="StopReason.PageDelete"/>)
    /// and waited for, so it is decided (linked to its page, kept off, or discarded) BEFORE the page is serialised into the trash and restoring
    /// the page brings the recording back. True when the caller may go on (no such take, or it was decided); false when the decision did not
    /// come within <paramref name="timeoutMs"/> (nothing must then be moved: ORCHESTRATOR DEFAULT).</summary>
    public async Task<bool> StopForDeleteAsync(Func<NotePage, bool> within, int timeoutMs)
    {
        var take = Current;
        if (take == null || !within(take.Page)) return true;
        var stop = RequestStop(StopReason.PageDelete);
        if (stop == null) return true;
        var first = await Task.WhenAny(stop, Task.Delay(timeoutMs));
        return ReferenceEquals(first, stop);
    }

    /// <summary>The page on screen changed. A USER page switch (a tree click, the gallery, a search hit, a link, the command list, a new page,
    /// the page after a delete) ends the take: it is the ONE stop, <see cref="RequestStop"/> with <see cref="StopReason.PageSwitch"/>, so two
    /// quick switches, a switch during a Stop or during a start run no second platform stop. A PROGRAMMATIC visit (the export loops hold a
    /// <see cref="BeginProgrammaticVisits"/> scope) requests nothing. Null when nothing stops: no take, or a visit.</summary>
    public Task? PageVisit()
    {
        lock (_lock)
        {
            if (_visitScopes > 0) return null;
            var t = _current;
            if (t == null) return null;
            RequestStopLocked(t, StopReason.PageSwitch);
            return t.Decision;
        }
    }

    /// <summary>The ONE stop. Null when no take is starting, recording or stopping. Otherwise the take's single stop-and-decide task: the first
    /// request starts it (Recording) or notes it (Starting: the take stops the moment it has started); every later request, in any phase, is
    /// answered with the same task and does nothing else.</summary>
    public Task? RequestStop(StopReason reason)
    {
        lock (_lock)
        {
            var t = _current;
            if (t == null) return null;
            RequestStopLocked(t, reason);
            return t.Decision;
        }
    }

    /// <summary>The window closes or the Windows session ends: the take is decided before the process goes, within <paramref name="timeoutMs"/>
    /// in all, on the SAME platform stop as every other request (never a second one). A start still in flight is waited for, then stopped
    /// (stop wins); what cannot be finished in time is decided from its file (<see cref="RecordingShutdown"/>) or, if the start itself has not
    /// ended, recorded as kept off for the next launch. Blocks the calling (UI) thread for at most the bound. Never throws.</summary>
    public ShutdownTakeVerdict StopForShutdown(StopReason reason, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        RecordingTake? t;
        lock (_lock)
        {
            t = _current;
            if (t == null) return new ShutdownTakeVerdict(ShutdownTakeAction.None, TimeSpan.Zero, false);
            RequestStopLocked(t, reason);
            t.ShutdownOwned = 1;
        }
        try
        {
            if (t.Phase == TakePhase.Starting)
            {
                bool ended;
                try { ended = t.DeviceStart!.Wait(Math.Max(0, timeoutMs)); } catch { ended = true; }
                if (!ended) return AbandonStart(t);
                lock (_lock) OnStartedLocked(t, FailureOf(t.DeviceStart!));
                if (t.Outcome == TakeOutcome.StartFailed) return new ShutdownTakeVerdict(ShutdownTakeAction.None, TimeSpan.Zero, true);
            }
            lock (_lock)
            {
                if (t.Decided) return new ShutdownTakeVerdict(ShutdownTakeAction.None, TimeSpan.Zero, true);   // decided on its own meanwhile: nothing to judge twice
                if (t.PlatformStop == null) BeginPlatformStopLocked(t);
            }
            int left = Math.Max(0, timeoutMs - (int)sw.ElapsedMilliseconds);
            var verdict = RecordingShutdown.Run(
                recorderRunning: t.DeviceRunning,
                takePending: true,
                takeName: System.IO.Path.GetFileName(t.Path),
                elapsedBeforeStop: t.Phase == TakePhase.Stopping ? t.Frozen : DateTime.UtcNow - t.StartedUtc,
                startStop: () => t.PlatformStop is { } shared ? Unwrap(shared) : Task.FromResult(TimeSpan.Zero),
                takeFinalised: () => _device.TakeFinalised,
                takeHasContent: () => _host.HasContent(t.Path),
                stillRecording: () => false,
                stopProblem: () => _device.LastStopProblem,
                pageRecording: () => t.Page.AudioFile is { } earlier && !string.IsNullOrWhiteSpace(earlier) && earlier != t.Path && _host.HasContent(earlier)
                    ? System.IO.Path.GetFileName(earlier) : null,
                markRecorderStopped: () => _device.MarkStoppedAtShutdown(),
                forgetTake: () => { lock (_lock) DecideLeftLocked(t); },
                timeoutMs: left,
                note: _host.Note,
                keptOff: () => { lock (_lock) { t.KeptOffRecorded = 1; _host.KeepOff(t.Page, t.Path); } });
            if (verdict.Action == ShutdownTakeAction.Commit) lock (_lock) DecideLocked(t, verdict.Duration, finishFailed: false, problem: null, atSessionEnd: true);
            return verdict;
        }
        catch (Exception ex)
        {
            try { _host.Note($"audio: stopping the recording at shutdown failed: {ex.GetType().Name}: {ex.Message}"); } catch { }
            try { lock (_lock) { t.ShutdownOwned = 0; if (!t.Decided && t.Phase != TakePhase.Starting) DecideLocked(t, t.Frozen, finishFailed: true, problem: ex.Message, atSessionEnd: true); } } catch { }
            return new ShutdownTakeVerdict(ShutdownTakeAction.None, TimeSpan.Zero, true);
        }
    }

    // ---- the machine ------------------------------------------------------------------------------------------------------

    private Task BeginLocked(NotePage page)
    {
        string path;
        try { path = _host.PathFor(page); }
        catch (Exception ex)
        {
            Say($"Failed to start recording: {ex.Message}");
            RenderLocked();
            return Task.CompletedTask;
        }
        var t = new RecordingTake(page, path, 0) { OccupiedBefore = SafeHasContent(path) };
        _current = t;
        RenderLocked();
        try { t.DeviceStart = (_host.StartDevice ?? (p => _device.StartRecordingAsync(p)))(path); }
        catch (Exception ex) { t.DeviceStart = Task.FromException(ex); }
        return StartFlowAsync(t);
    }

    private async Task StartFlowAsync(RecordingTake t)
    {
        Exception? failure = null;
        try { await t.DeviceStart!; } catch (Exception ex) { failure = ex; }
        lock (_lock) OnStartedLocked(t, failure);
    }

    private static Exception? FailureOf(Task done) =>
        done.IsFaulted ? done.Exception!.GetBaseException() : done.IsCanceled ? new OperationCanceledException() : null;

    /// <summary>The platform start has ended (<paramref name="failure"/> null: it started). Handled once, by whoever gets here first (the
    /// start's own continuation, or a shutdown that waited for it).</summary>
    private void OnStartedLocked(RecordingTake t, Exception? failure)
    {
        if (System.Threading.Interlocked.Exchange(ref t.StartHandled, 1) != 0) return;
        if (t.Decided) return;   // a shutdown gave up on this start
        if (failure != null)
        {
            t.TryDecide();
            t.Outcome = TakeOutcome.StartFailed;
            t.Phase = TakePhase.Decided;
            if (ReferenceEquals(_current, t)) _current = null;
            _last = t;
            // audit F11 (Argon): a start that failed leaves no half-written file behind, unless the file held audio before this take began
            if (!t.OccupiedBefore) DiscardFailedStartFile(t.Path);
            Say($"Failed to start recording: {failure.Message}");
            RenderLocked();
            t.DecisionSource.TrySetResult();
            return;
        }
        t.StartTicks = _device.RecordingStartTicks;
        t.StartedUtc = DateTime.UtcNow;
        t.DeviceRunning = true;
        t.Phase = TakePhase.Recording;
        if (t.StopRequested) { BeginPlatformStopLocked(t); return; }   // STOP WINS: the second it caught is settled like any short recording
        Say(t.Page.AudioFile != null && t.Path != t.Page.AudioFile
            ? "Recording a new take… the existing recording is kept."
            : "Recording started…");
        RenderLocked();
    }

    /// <summary>Second audit F11: a start that threw after the platform had written the container header leaves a file with bytes in it and no
    /// take, which the next launch would adopt or announce. The file did NOT hold audio before this take began (<see cref="RecordingTake.OccupiedBefore"/>
    /// is false, the caller checked), so it is removed; when it cannot be removed it is emptied. Never touches a file that held audio.</summary>
    private void DiscardFailedStartFile(string path)
    {
        try { _host.DeleteFile(path); } catch { }
        if (SafeHasContent(path))
        {
            try { File.WriteAllBytes(path, Array.Empty<byte>()); } catch { }
        }
    }

    private void RequestStopLocked(RecordingTake t, StopReason reason)
    {
        if (t.StopRequested) return;   // a later request joins the first one's stop
        t.Reason = reason;
        if (t.Phase == TakePhase.Recording) BeginPlatformStopLocked(t);
        else RenderLocked();           // Starting: remembered; the take stops the moment it has started
    }

    private void BeginPlatformStopLocked(RecordingTake t)
    {
        t.Phase = TakePhase.Stopping;
        t.Frozen = DateTime.UtcNow - t.StartedUtc;
        RenderLocked();
        try
        {
            t.PlatformStop = _host.RunOffUi(async () =>
            {
                var (duration, report) = await _device.StopForTakeAsync();
                return new PlatformStopResult(duration, report);
            });
        }
        catch (Exception ex)
        {
            t.PlatformStop = Task.FromResult(new PlatformStopResult(TimeSpan.Zero, new RecorderStopReport(false, $"starting the stop threw: {ex.GetType().Name}: {ex.Message}")));
        }
        _ = FinishStopAsync(t);
    }

    private async Task FinishStopAsync(RecordingTake t)
    {
        PlatformStopResult result;
        try { result = await t.PlatformStop!; }
        catch (Exception ex) { result = new PlatformStopResult(TimeSpan.Zero, new RecorderStopReport(false, $"stopping the recording threw: {ex.GetType().Name}: {ex.Message}")); }
        lock (_lock)
        {
            if (t.ShutdownOwned != 0) return;   // a close or a session end decides this take, once, on this same stop
            DecideLocked(t, result.Duration, finishFailed: !result.Report.Finalised, problem: result.Report.Problem, atSessionEnd: false);
        }
    }

    private static async Task<TimeSpan> Unwrap(Task<PlatformStopResult> shared) => (await shared.ConfigureAwait(false)).Duration;

    /// <summary>The take's one decision: link it, keep it off its page, or discard it (<see cref="TakeCommit.Apply"/>), say so, render, and
    /// complete <see cref="RecordingTake.Decision"/>. The first caller wins; any later one finds the take decided and does nothing.</summary>
    private void DecideLocked(RecordingTake t, TimeSpan duration, bool finishFailed, string? problem, bool atSessionEnd)
    {
        if (!t.TryDecide()) return;
        TakeCommitResult done;
        try
        {
            t.CountApplication();
            done = TakeCommit.Apply(t.Page, t.Path, t.StartTicks, _host.HasContent, _host.DeleteFile, atSessionEnd, finishFailed);
        }
        catch (Exception ex)
        {
            done = new TakeCommitResult(TakeCommitKind.NoTake, false, null, false);
            Say($"Error saving recording: {ex.Message}");
        }
        bool mic = t.Reason == StopReason.MicLost;
        string? words = null;
        switch (done.Kind)
        {
            case TakeCommitKind.KeptOff:
                t.Outcome = TakeOutcome.KeptOff;
                t.KeptOffRecorded = 1;
                try { _host.KeepOff(t.Page, t.Path); } catch { }
                try { _host.Note(TakeCommit.KeptOffLine(System.IO.Path.GetFileName(t.Path) ?? "", System.IO.Path.GetFileName(done.Previous) ?? "", problem)); } catch { }
                words = mic ? MicLostKeptOff : KeptOffStatus;
                break;
            case TakeCommitKind.Discarded:
                t.Outcome = TakeOutcome.Discarded;
                words = mic ? MicLostEmpty : done.HadRecording ? "Nothing was captured — the existing recording is unchanged." : "Nothing was captured.";
                break;
            case TakeCommitKind.Committed:
                t.Outcome = TakeOutcome.Committed;
                try { _host.Changed(); } catch { }
                words = mic ? MicLostKept
                    : done.Replaced
                        ? $"New take saved ({duration.TotalSeconds:F0}s). The previous recording is kept at {System.IO.Path.GetFileName(done.Previous)}."
                        : $"Recording saved ({duration.TotalSeconds:F0}s).";
                break;
        }
        FinishLocked(t, words);
        if (!atSessionEnd) { try { _host.Decided(t); } catch { } }
    }

    /// <summary>A shutdown left the take: nothing is committed and its file stays (kept off for the next launch when the verdict said so).</summary>
    private void DecideLeftLocked(RecordingTake t)
    {
        if (!t.TryDecide()) return;
        t.Outcome = t.KeptOffRecorded != 0 ? TakeOutcome.KeptOff : TakeOutcome.Left;
        FinishLocked(t, null);
    }

    /// <summary>A start that had not ended within the shutdown's bound: the take is decided as kept off, for the next launch to tell (its file
    /// may hold audio by then; the next launch's scan and notice look at the file).</summary>
    private ShutdownTakeVerdict AbandonStart(RecordingTake t)
    {
        lock (_lock)
        {
            if (!t.TryDecide()) return new ShutdownTakeVerdict(ShutdownTakeAction.None, TimeSpan.Zero, true);
            t.KeptOffRecorded = 1;
            t.Outcome = TakeOutcome.KeptOff;
            try { _host.KeepOff(t.Page, t.Path); } catch { }
            try { _host.Note($"audio: the recording was still starting at shutdown; {System.IO.Path.GetFileName(t.Path)} is recorded as kept off, so the next launch looks at it"); } catch { }
            FinishLocked(t, null);
            return new ShutdownTakeVerdict(ShutdownTakeAction.Leave, TimeSpan.Zero, true);
        }
    }

    private void FinishLocked(RecordingTake t, string? words)
    {
        t.DeviceRunning = false;
        t.Phase = TakePhase.Decided;
        if (ReferenceEquals(_current, t)) _current = null;
        _last = t;
        if (words != null) Say(words);
        RenderLocked();
        t.DecisionSource.TrySetResult();
    }

    /// <summary>The microphone was lost (the recorder raised it, on any thread): the take stops at that moment, what was caught stays on the
    /// page, and the status line says so (OWNER RULING 2026-11-10 item 3; the wording is PARKED).</summary>
    private void OnDeviceLost(string detail)
    {
        try { _host.Note("audio: the microphone was lost: " + detail); } catch { }
        try
        {
            _host.Post(() => { lock (_lock) { var t = _current; if (t != null) RequestStopLocked(t, StopReason.MicLost); } });
        }
        catch { }
    }

    private void Say(string words) { _status = words; _statusSerial++; }

    private void RenderLocked() { try { _host.Render(BuildView()); } catch { } }

    private bool SafeHasContent(string path) { try { return _host.HasContent(path); } catch { return true; } }

    private TakeView BuildView()
    {
        var t = _current;
        if (t == null) return new TakeView(TakePhase.Idle, false, false, null, TimeSpan.Zero, _status, _statusSerial);
        bool on = t.Phase == TakePhase.Recording || (t.Phase == TakePhase.Starting && !t.StopRequested);
        TimeSpan elapsed = t.Phase == TakePhase.Recording ? DateTime.UtcNow - t.StartedUtc : t.Phase == TakePhase.Stopping ? t.Frozen : TimeSpan.Zero;
        return new TakeView(t.Phase, on, t.DeviceRunning, t.DeviceRunning ? t.StartTicks : null, elapsed, _status, _statusSerial);
    }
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

    /// <summary>Round 8 (audit F4b; ORCHESTRATOR DEFAULT 2026-11-10, the exact words are PARKED for the owner): finds the page of a record in the
    /// trash (a page, or a page inside a trashed section or notebook). Null when it is not there.</summary>
    private static NotePage? FindPageInTrash(IEnumerable<TrashEntry>? trashed, Guid id)
    {
        if (trashed == null) return null;
        foreach (var e in trashed)
        {
            if (e == null) continue;
            if (e.Page != null && e.Page.Id == id) return e.Page;
            foreach (var sec in e.Section != null ? new[] { e.Section } : e.Notebook?.Sections?.ToArray() ?? Array.Empty<Section>())
                foreach (var page in sec?.Pages ?? new List<NotePage>())
                    if (page != null && page.Id == id) return page;
        }
        return null;
    }

    /// <summary>What is due to be said NOW: every entry not yet announced whose file is still there with content and that the page does not
    /// link (a take the page links is not kept off anything). With <paramref name="launchTakes"/> only those records (round 6, OWNER ANSWER
    /// 2026-11-08: a take kept off during this session is told at the next launch only). <b>Round 8 (audit F4b; ORCHESTRATOR DEFAULT, the
    /// owner may overrule it, the words are PARKED):</b> a record whose page is in the trash (<paramref name="trashed"/>) or gone is STILL told:
    /// it names the page and says it is in the trash, or says the page no longer exists, and names the file (before this it was skipped for
    /// ever while its file stayed). Null when there is nothing. Writes nothing.</summary>
    public static Plan? Prepare(Library? lib, string audioDir, HashSet<KeptOffTake>? launchTakes = null, IEnumerable<TrashEntry>? trashed = null)
    {
        var list = lib?.KeptOffTakes;
        if (lib == null || list == null) return null;
        var entries = new List<KeptOffTake>();
        var names = new List<string?>();      // null: the page no longer exists
        var inTrash = new List<bool>();
        var files = new List<string>();
        foreach (var t in list)
        {
            if (t == null || t.Announced) continue;
            if (launchTakes != null && !launchTakes.Contains(t)) continue;
            var file = Resolve(t, audioDir);
            if (file == null || !HasContent(file)) continue;
            var page = FindPage(lib, t.PageId);
            bool trashedPage = false;
            if (page == null) { page = FindPageInTrash(trashed, t.PageId); trashedPage = page != null; }
            if (page != null && string.Equals(page.AudioFile, file, StringComparison.OrdinalIgnoreCase)) continue;
            entries.Add(t); names.Add(page?.Name); inTrash.Add(trashedPage); files.Add(NameOf(file));
        }
        if (entries.Count == 0) return null;
        // OWNER RULING 2026-11-04: with several takes the ONE notice lists every page with its recording's file name (the dialog scrolls)
        string text;
        if (entries.Count == 1)
        {
            string subject = names[0] == null ? "a page that no longer exists"
                : inTrash[0] ? $"\"{names[0]}\" (a page that is now in the trash)" : $"\"{names[0]}\"";
            text = names[0] == null
                ? $"A newer recording was kept off {subject}. It may be unfinished. " +
                  $"The newer file, {files[0]}, is still in the audio folder, and nothing was deleted. Quill tells you this only once."
                : $"A newer recording for {subject} was kept off the page. It may be unfinished, so the page keeps the recording it already had. " +
                  $"The newer file, {files[0]}, is still in the audio folder, and nothing was deleted. Quill tells you this only once.";
        }
        else
        {
            text = $"{entries.Count} newer recordings were kept off their pages. They may be unfinished, so the pages keep the recordings " +
                   "they already had. The newer files are still in the audio folder, and nothing was deleted. Quill tells you this only once.\n\n" +
                   string.Join("\n", names.Select((n, i) => n == null ? $"A page that no longer exists: {files[i]}"
                       : inTrash[i] ? $"Page \"{n}\" (in the trash): {files[i]}" : $"Page \"{n}\": {files[i]}"));
        }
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
                                                 Func<Task<bool>>? waitToRetry = null, HashSet<KeptOffTake>? launchTakes = null,
                                                 Func<IEnumerable<TrashEntry>>? trashed = null)
    {
        if (lib == null) return false;
        launchTakes ??= TakesAtLaunch(lib);
        while (true)
        {
            Plan? plan;
            try { plan = Prepare(lib, audioDir, launchTakes, trashed?.Invoke()); } catch { return false; }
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
