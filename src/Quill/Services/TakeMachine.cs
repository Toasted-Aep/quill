using Quill.Models;

namespace Quill.Services;

// =============================================================================
// ROUND 8 OF THE DATA-SAFETY WAVE A FOLLOW-UP (docs/CONCEPTS-REF-2026-08-07.md
// section 62.20): the ONE per-take state machine that replaces the flags of
// rounds 5 to 7. It lives in its own file, apart from DataSafety.cs, because it
// drives the recorder (AudioRecorder, WinRT) and the other harnesses that link
// DataSafety.cs have no business with that. tools/DataSafetyProof and the
// skeptic harness link this file and AudioRecorder.cs and drive the real machine
// against a faked platform; the window (MainWindow) is its only other user.
// =============================================================================

/// <summary>Round 8 (OWNER RULING 2026-11-10: replace the flags with ONE per-take state machine). The phases of ONE take. <see cref="Idle"/>
/// is "no take" (the machine's phase when nothing is starting, recording or stopping); <see cref="Decided"/> is the take's last
/// phase (linked, kept off, discarded, or its start failed).</summary>
public enum TakePhase { Idle, Starting, Recording, Stopping, Decided }

/// <summary>Why a take was asked to stop. Only the FIRST request of a take counts (it words the status line); every later request,
/// from any entry point, joins the same stop.</summary>
public enum StopReason { Button, PageSwitch, PageDelete, WindowClose, SessionEnd, MicLost }

/// <summary>How a take was decided. <see cref="Left"/> is a take a shutdown did not commit and whose file was kept.</summary>
public enum TakeOutcome { Pending, Committed, KeptOff, Discarded, StartFailed, Left }

/// <summary>Round 9: how a delete that went down the one road ended (<see cref="TakeMachine.RunDeleteAsync"/>). <see cref="Deleted"/>: the
/// delete callback ran and said yes. <see cref="DeleteRefused"/>: it ran and said no (the store could not move the item). <see cref="StopUndecided"/>:
/// a take on an affected page was not decided within the bound, so the delete callback was NEVER called and nothing was moved.</summary>
public enum DeleteRun { Deleted, DeleteRefused, StopUndecided }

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
    /// failed start with a status line, audit F6). Round 9 (review m4, probe P5): the second argument says whether a file may still be
    /// written to by an earlier take of this process; the host passes such a file over (<see cref="AudioRecorder.NextTakePath(string, Guid, Func{string, bool})"/>).</summary>
    public Func<NotePage, Func<string, bool>, string> PathFor { get; init; } = (_, _) => throw new InvalidOperationException("no PathFor");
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
    /// <summary>The words of a string key (the window hands in Loc.T; the harness gets the English of <see cref="TakeWords"/>).</summary>
    public Func<string, string> Word { get; init; } = TakeWords.English;
}

/// <summary>CONCEPTS-REF 77: the two lines the machine says when a recording goes on. The words shown are the .resw ones.</summary>
public static class TakeWords
{
    public const string Continuing = "Status.RecordContinuing";
    public const string Added = "Status.RecordAdded";
    public static string English(string key) => key switch
    {
        Continuing => "Continuing this page's recording…",
        Added => "Added {0} to this page's recording.",
        _ => key,
    };
    /// <summary>A length as the recorder shows it: 0:07, 12:34, and with hours from one hour up (m:ss alone started again at 0:00).</summary>
    public static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.ToString(@"m\:ss");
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

    /// <summary>Round 9: the one wording of "an earlier take's device job is not over" for the two new refusals (a start that a shutdown gave up
    /// on and that has not been released yet; a file an earlier take may still write to). It is <see cref="BusyStatus"/>, on purpose.</summary>
    private const string StillFinishing = BusyStatus;

    private readonly object _lock = new();
    private int _visitScopes;
    // Round 9 (round 8 review M1, m1): the deletes that are under way. Each entry says which pages its delete moves to the trash; while it is
    // here a Record press on such a page begins nothing (RunDeleteAsync).
    private readonly List<Func<NotePage, bool>> _deletes = new();
    // Round 9 (review m3, probes P2, P2b): the take whose start a shutdown gave up on while the platform start was still in flight. Until that
    // start has ended and its capture has been released, no new take begins (never a second capture beside an unreleased first).
    private RecordingTake? _orphan;
    // Round 9 (review m4, probe P5): the files a take of this process may still write to: from the moment the take begins until its start
    // has failed, its platform stop has returned, or its late start has been released. A new take is never given one of them.
    private readonly HashSet<string> _writing = new(StringComparer.OrdinalIgnoreCase);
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
                if (DeletePendingLocked(page)) return RefuseBeginLocked();                    // round 9 (M1, m1), round 10 (OWNER RULING 2026-11-19): this page is on its way to the trash: the busy line, and a render
                if (_orphan != null) return RefuseBeginLocked();                              // round 9 (m3): an earlier start is not released yet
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

    /// <summary>Round 9 (round 8 review M1 and m1; OWNER RULING 2026-11-10 item 1: stop, link, THEN trash) - THE ONE ROAD OF EVERY DELETE. The
    /// window's six delete commands (tree and gallery; page, section, notebook) all come here and nowhere else; <paramref name="delete"/> is the
    /// only place the page is moved to the trash. In this order: (a) the delete is recorded as PENDING for the pages <paramref name="within"/>
    /// names, so from this moment a Record press on such a page begins nothing; (b) a take that is starting, recording or stopping on such a page
    /// is stopped through the ONE stop (<see cref="StopReason.PageDelete"/>) and waited for, at most <paramref name="timeoutMs"/>, until it is
    /// DECIDED (linked to its page, kept off, or discarded); (c) only then <paramref name="delete"/> runs (outside the lock, on the caller's
    /// context) - when the take was not decided in time it is NEVER called and nothing is moved (ORCHESTRATOR DEFAULT, round 8); (d) the pending
    /// entry is released, whatever happened. Restoring the page from the trash therefore brings the recording back, and no new take can begin
    /// on a page between its stop and its move.</summary>
    public async Task<DeleteRun> RunDeleteAsync(Func<NotePage, bool> within, int timeoutMs, Func<bool> delete)
    {
        lock (_lock) _deletes.Add(within);
        try
        {
            Task? stop = null;
            lock (_lock)
            {
                var t = _current;
                if (t != null && within(t.Page)) { RequestStopLocked(t, StopReason.PageDelete); stop = t.Decision; }
            }
            if (stop != null)
            {
                var first = await Task.WhenAny(stop, Task.Delay(timeoutMs));
                if (!ReferenceEquals(first, stop)) return DeleteRun.StopUndecided;
            }
            // Round 10 (round 9 review MINOR 7): a second look, right before the move. During the wait a take can have begun on a page that
            // is now one of the pages moved (a "Move to..." into the section being deleted): it is stopped and decided too, never trashed live. (The take the
            // first wait was for is not looked at again: when it was not decided in time the road has already returned.)
            Task? stop2 = null;
            lock (_lock)
            {
                var t2 = _current;
                if (t2 != null && !ReferenceEquals(t2.Decision, stop) && within(t2.Page)) { RequestStopLocked(t2, StopReason.PageDelete); stop2 = t2.Decision; }
            }
            if (stop2 != null)
            {
                var second = await Task.WhenAny(stop2, Task.Delay(timeoutMs));
                if (!ReferenceEquals(second, stop2)) return DeleteRun.StopUndecided;
            }
            return delete() ? DeleteRun.Deleted : DeleteRun.DeleteRefused;
        }
        finally { lock (_lock) _deletes.Remove(within); }
    }

    /// <summary>True while a delete that moves <paramref name="page"/> is under way (<see cref="RunDeleteAsync"/>). A test that throws counts as yes.</summary>
    private bool DeletePendingLocked(NotePage page)
    {
        foreach (var within in _deletes)
        {
            try { if (within(page)) return true; } catch { return true; }
        }
        return false;
    }

    /// <summary>Round 9: true while a delete is under way (<see cref="RunDeleteAsync"/> has not returned).</summary>
    public bool DeletePending { get { lock (_lock) return _deletes.Count > 0; } }

    /// <summary>Round 9 (review m3): true while a start that a shutdown gave up on has not ended, or has ended and its capture is not released yet.</summary>
    public bool LateStartPending { get { lock (_lock) return _orphan != null; } }

    /// <summary>Round 9 (review m4, probe P5): true while a take of this process may still write to <paramref name="path"/>.</summary>
    public bool MayStillWrite(string path) { lock (_lock) return _writing.Contains(path); }

    /// <summary>The page on screen changed. A USER page switch (a tree click, the gallery, a search hit, a link, the command list, a new page,
    /// the page after a delete) ends the take: it is the ONE stop, <see cref="RequestStop"/> with <see cref="StopReason.PageSwitch"/>, so two
    /// quick switches, a switch during a Stop or during a start run no second platform stop. A PROGRAMMATIC visit (the export loops hold a
    /// <see cref="BeginProgrammaticVisits"/> scope) requests nothing. Null when nothing stops: no take, or a visit.
    /// <para>Round 9 (round 8 review R1; OWNER RULING 2026-11-11: ONLY THE USER LEAVING THE PAGE STOPS A RECORDING): <paramref name="page"/> is
    /// the page that is on screen now. A visit to the page the take is ON is not leaving it (the gallery's Continue after opening the gallery
    /// mid-recording, the page's own chip, a tree click on the current page, the command list's Open of the same page, the gallery's export of
    /// the recording page itself): it requests nothing, whatever the phase, and the take goes on.</para></summary>
    public Task? PageVisit(NotePage? page)
    {
        lock (_lock)
        {
            if (_visitScopes > 0) return null;
            var t = _current;
            if (t == null) return null;
            if (ReferenceEquals(t.Page, page)) return null;   // round 9 (R1): the user is still on the take's page
            RequestStopLocked(t, StopReason.PageSwitch);
            return t.Decision;
        }
    }

    /// <summary>Round 10 (round 9 review MINOR 1): true when the window must reopen the player of the page on screen after a take was decided.
    /// An ordinary stop (the Record button, the microphone lost) always did. A PAGE-SWITCH stop does too when the user has come back to the
    /// take's own page before the stop finished (click Q, then P again): that return asked nothing (round 9, R1) and the switch's own tail
    /// was overtaken, so without this the new take was linked but the player was never reopened. A switch that stays on another page does
    /// not (that page's tail does the player work).</summary>
    public static bool ReopensPlayerAfter(StopReason? reason, NotePage? takePage, NotePage? shown)
        => reason is StopReason.Button or StopReason.MicLost or StopReason.PageSwitch && takePage != null && ReferenceEquals(takePage, shown);

    /// <summary>Round 9 (R1): true when a take is starting, recording or stopping AND the page shown now is one the take is not left by - an
    /// export's programmatic visit, or the take's own page. The window's page-switch tail then leaves the player, the timer and the recorder's
    /// UI exactly as they are (everything the recorder shows is written by Render alone).</summary>
    public bool VisitLeavesTake(NotePage? page)
    {
        lock (_lock)
        {
            var t = _current;
            return t != null && (_visitScopes > 0 || ReferenceEquals(t.Page, page));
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
                pageRecording: () => TakeCommit.GoodRecording(t.Page, t.Path, _host.HasContent) is { } earlier ? System.IO.Path.GetFileName(earlier) : null,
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
        try { path = _host.PathFor(page, p => _writing.Contains(p)); }
        catch (Exception ex)
        {
            Say($"Failed to start recording: {ex.Message}");
            RenderLocked();
            return Task.CompletedTask;
        }
        // round 9 (review m4, probe P5): the host passes over a file an earlier take may still write to; one that hands it in anyway begins nothing
        if (_writing.Contains(path)) return RefuseBeginLocked();
        var t = new RecordingTake(page, path, 0) { OccupiedBefore = SafeHasContent(path) };
        _current = t;
        _writing.Add(path);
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
        if (t.Decided)
        {
            // A shutdown gave up on this start (AbandonStart) and the process is still here. Round 9 (review m3, probes P2 and P2b): never a live
            // device with an idle machine - a start that landed is stopped and released at once, off the UI thread; the take stays what it was
            // decided as (kept off: its file, with whatever it caught, is the next launch's to tell), and until the release no new take begins.
            if (failure == null) _ = ReleaseLateStartAsync(t, RunDeviceStop());
            else EndDeviceJobLocked(t);
            return;
        }
        if (failure != null)
        {
            t.TryDecide();
            t.Outcome = TakeOutcome.StartFailed;
            t.Phase = TakePhase.Decided;
            if (ReferenceEquals(_current, t)) _current = null;
            _last = t;
            // audit F11 (Argon): a start that failed leaves no half-written file behind, unless the file held audio before this take began.
            // Round 9 (review m4, probe P4): ...or holds a recording NOW - a start that was refused because its own look at the file found
            // content in it (TakeFileOccupiedException: somebody's audio got there after the take began) never deletes or empties that file.
            if (failure is not TakeFileOccupiedException)
            {
                if (!t.OccupiedBefore) DiscardFailedStartFile(t.Path);
            }
            EndDeviceJobLocked(t);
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
        Say(PageAudio.Of(t.Page).Any(p => p.File != t.Path) ? _host.Word(TakeWords.Continuing) : "Recording started…");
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
        t.PlatformStop = RunDeviceStop();
        _ = FinishStopAsync(t);
    }

    /// <summary>The platform stop of whatever the device records now, off the UI thread (audit F12). Never throws: a stop that cannot even be
    /// begun is a stop that did not finish the file.</summary>
    private Task<PlatformStopResult> RunDeviceStop()
    {
        try
        {
            return _host.RunOffUi(async () =>
            {
                var (duration, report) = await _device.StopForTakeAsync();
                return new PlatformStopResult(duration, report);
            });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new PlatformStopResult(TimeSpan.Zero, new RecorderStopReport(false, $"starting the stop threw: {ex.GetType().Name}: {ex.Message}")));
        }
    }

    /// <summary>Round 9 (review m3): the device of a start that landed after a shutdown had given up on it has been stopped; its capture is
    /// released, so a new take may begin again. Nothing is decided here: the take was decided (kept off) when the shutdown gave up.</summary>
    private async Task ReleaseLateStartAsync(RecordingTake t, Task<PlatformStopResult> stop)
    {
        string? problem;
        try { problem = (await stop.ConfigureAwait(false)).Report.Problem; }
        catch (Exception ex) { problem = $"{ex.GetType().Name}: {ex.Message}"; }
        lock (_lock)
        {
            EndDeviceJobLocked(t);
            try { _host.Note($"audio: a recording whose start ended after the shutdown had given up on it was stopped and its microphone released; {System.IO.Path.GetFileName(t.Path)} stays recorded as kept off{(problem == null ? "" : " (" + problem + ")")}"); } catch { }
        }
    }

    /// <summary>Round 9 (review m3, m4): the device has nothing more to do with this take - its start failed, its platform stop returned, or its
    /// late start was released. Its file can no longer be written to by it, and it no longer holds back a new take.</summary>
    private void EndDeviceJobLocked(RecordingTake t)
    {
        _writing.Remove(t.Path);
        if (ReferenceEquals(_orphan, t)) _orphan = null;
    }

    private Task RefuseBeginLocked()
    {
        Say(StillFinishing);
        RenderLocked();
        return Task.CompletedTask;
    }

    private async Task FinishStopAsync(RecordingTake t)
    {
        PlatformStopResult result;
        try { result = await t.PlatformStop!; }
        catch (Exception ex) { result = new PlatformStopResult(TimeSpan.Zero, new RecorderStopReport(false, $"stopping the recording threw: {ex.GetType().Name}: {ex.Message}")); }
        lock (_lock)
        {
            EndDeviceJobLocked(t);              // round 9 (m4): the platform stop has returned, whoever decides the take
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
                    : done.Continued
                        ? string.Format(_host.Word(TakeWords.Added), TakeWords.Clock(duration))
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
            // round 9 (review m3): the platform start is still in flight. If the process outlives this shutdown and the start lands, the device
            // is stopped and released at once (OnStartedLocked); until then no new take begins.
            if (System.Threading.Volatile.Read(ref t.StartHandled) == 0) _orphan = t;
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
        // Round 9 (review m2, probe P3): the stop is BOUND TO THE TAKE whose capture failed - the one take the device belongs to at this moment.
        // The posted stop runs later, on the UI thread; by then that take may be decided and a newer one recording, which this must not touch.
        RecordingTake? lost;
        lock (_lock) lost = _current;
        if (lost == null) return;
        try
        {
            _host.Post(() => { lock (_lock) { if (ReferenceEquals(_current, lost)) RequestStopLocked(lost, StopReason.MicLost); } });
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

/// <summary>Round 10 (round 9 review MINOR 3 and 13; OWNER RULING 2026-11-19, locked notebooks): what a delete or a move touches, as plain functions
/// over the library model, so the harness drives the very code the window runs. <see cref="Within"/> names the pages an item moves to the trash
/// (the pages the machine stops a take on and refuses a Record press on); <see cref="OwnerNow"/> names the notebook that holds the item NOW (the
/// notebook whose lock the window asks about before a delete or a move out of it).</summary>
public static class ItemScope
{
    /// <summary>The pages a delete of <paramref name="item"/> (a Notebook, a Section or a NotePage) moves; null for anything else.</summary>
    public static Func<NotePage, bool>? Within(object item)
    {
        switch (item)
        {
            case Notebook nb: return p => nb.Sections.Any(s => s.Pages.Contains(p));
            case Section sec: return p => sec.Pages.Contains(p);
            case NotePage pg: return p => ReferenceEquals(p, pg);
            default: return null;
        }
    }

    /// <summary>The notebook that holds <paramref name="item"/> in <paramref name="library"/> right now (a notebook is its own owner); null when
    /// the item is in none (already trashed, or not a library item).</summary>
    public static Notebook? OwnerNow(Library library, object item)
    {
        switch (item)
        {
            case Notebook nb: return library.Notebooks.Contains(nb) ? nb : null;
            case Section sec: return library.Notebooks.FirstOrDefault(n => n.Sections.Contains(sec));
            case NotePage pg: return library.Notebooks.FirstOrDefault(n => n.Sections.Any(s => s.Pages.Contains(pg)));
            default: return null;
        }
    }
}

