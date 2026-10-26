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
/// take stays on disk, unlinked and never deleted; the next launch says it is there (<c>AudioTakeAdoption</c> reports a newer
/// take beside an existing recording, and its <c>Announce</c> status names the page and says the newer take may be
/// unfinished). A page with NO recording still gets the take committed with its real tick, and a take whose finish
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
/// stays on disk, unlinked (the next launch says it is there)</c>, where what happened is <c>the recording stopped at
/// shutdown, but finishing the file: ...</c>, <c>... but releasing the capture: ...</c>, or <c>the recording did not stop
/// within N ms at shutdown (finishing the file was done, but releasing the capture did not return)</c> / <c>(finishing the
/// file was not done[; the finishing problem])</c>.</para></summary>
public static class RecordingShutdown
{
    /// <param name="pageRecording">The file NAME of the recording the take's page already links, when that file has audio; null when
    /// the page has none (owner ruling 2026-10-25).</param>
    /// <param name="markRecorderStopped">Makes the recorder count as stopped after a stop was attempted, whatever its outcome.</param>
    /// <param name="forgetTake">Settles a take that is left (the window forgets its page, path and tick).</param>
    public static ShutdownTakeVerdict Run(
        bool recorderRunning, bool takePending, string? takeName, TimeSpan elapsedBeforeStop,
        Func<Task<TimeSpan>> startStop, Func<bool> takeFinalised, Func<bool> takeHasContent, Func<bool> stillRecording,
        Func<string?> stopProblem, Func<string?> pageRecording, Action markRecorderStopped, Action forgetTake,
        int timeoutMs, Action<string> note)
    {
        if (!recorderRunning)
        {
            // a take that was started but whose recorder has already stopped (an error) is decided by its file, exactly as for a
            // stop that has just ended; its finish counts as failed unless the recorder said it finished
            bool finalisedEarlier;
            try { finalisedEarlier = takeFinalised(); } catch { finalisedEarlier = false; }
            return takePending
                ? Decide(null, TimeSpan.Zero, true, !finalisedEarlier, takeName, takeHasContent, pageRecording, forgetTake, note)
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
        return Decide(cause, duration, !Still(stillRecording), failure != null || !finalised, takeName, takeHasContent, pageRecording, forgetTake, note);
    }

    /// <summary>The verdict, and the one place a left take is settled: a Leave is forgotten (<paramref name="forgetTake"/>) so that
    /// a later close finds nothing pending and decides nothing a second time.</summary>
    private static ShutdownTakeVerdict Decide(string? cause, TimeSpan duration, bool resetUi, bool finishFailed, string? takeName,
                                              Func<bool> takeHasContent, Func<string?> pageRecording, Action forgetTake, Action<string> note)
    {
        var verdict = Judge(cause, duration, resetUi, finishFailed, takeName, takeHasContent, pageRecording, note);
        if (verdict.Action == ShutdownTakeAction.Leave) Safe(forgetTake);
        return verdict;
    }

    private static ShutdownTakeVerdict Judge(string? cause, TimeSpan duration, bool resetUi, bool finishFailed, string? takeName,
                                             Func<bool> takeHasContent, Func<string?> pageRecording, Action<string> note)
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
                           $"so the page keeps that recording and {takeName} stays on disk, unlinked (the next launch says it is there)");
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

public enum TakeCommitKind { NoTake, Discarded, Committed }

/// <param name="HadRecording">The page already named a recording before this take.</param>
public readonly record struct TakeCommitResult(TakeCommitKind Kind, bool Replaced, string? Previous, bool HadRecording);

/// <summary>Points a page at a take only once it is on disk with content in it (moved here from
/// <c>MainWindow.CommitRecordedTake</c> so the shutdown path can be driven by the harness). A take that captured nothing is
/// discarded and the page keeps whatever recording it already had: the previous file is never deleted. A take that is
/// committed keeps the start tick it was recorded with, because the ink follows the audio by it. <b>At a session end
/// (<c>atSessionEnd</c>) nothing is deleted at all</b>: a take with no content is neither committed nor removed.</summary>
public static class TakeCommit
{
    public static TakeCommitResult Apply(NotePage? page, string? path, long startTicks,
                                         Func<string, bool> hasContent, Action<string> discardEmpty, bool atSessionEnd)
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
        bool replaced = !string.IsNullOrEmpty(previous) && previous != path;
        page.AudioFile = path;
        page.AudioStartTicks = startTicks;
        return new TakeCommitResult(TakeCommitKind.Committed, replaced, previous, had);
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
/// same on disk. <i>OWNER RULING 2026-10-25:</i> this is also how the next launch tells the
/// user about a take a session end kept OFF a page that already had a recording (the take's
/// finish failed or timed out): <see cref="StatusLine"/> names the page and says the newer
/// take may be unfinished.</item>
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
        /// <summary>True when the load changed the model (the window must save).</summary>
        public bool ChangedModel => Adopted.Count > 0 || Repointed.Count > 0;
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
                        result.Unattached.Add(new AdoptedTake(page.Id, page.Name, newer.Path));
                }
        return result;
    }

    /// <summary>What the status line says about what the load really did, or null
    /// when it did nothing the user needs told (owner ruling 2026-10-25: a newer take left beside a recording is something the user needs told). "Recovered" is only ever said of a
    /// take that was attached to a page that had none; a page whose path merely
    /// moved with the folder is "re-linked", because nothing was lost there.</summary>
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
        // OWNER RULING 2026-10-25: a newer take beside the recording a page already has is not attached, and the user is told
        if (r.Unattached.Count == 1)
            parts.Add($"A newer recording for \"{r.Unattached[0].PageName}\" was found beside the one the page already has. It may be unfinished, so the page keeps its recording; the newer file is still in the audio folder.");
        else if (r.Unattached.Count > 1)
            parts.Add($"Found {r.Unattached.Count} newer recordings (for example for \"{r.Unattached[0].PageName}\") beside the ones their pages already have. They may be unfinished, so the pages keep their recordings; the newer files are still in the audio folder.");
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
