// Round 9 (the round 8 review's findings M1, R1, m1-m6; verdict-round8.md). Each finding's own check, and the reviewers' probes P2, P2b, P3, P4,
// P5, P7 and P8 turned into checks, all driven through the real TakeMachine and the real AudioRecorder seam (see MachineRig for what is faked).
//   DeleteRoad      - M1 + m1: the ONE road of every delete (TakeMachine.RunDeleteAsync): pending, stop and decide, THEN the delete callback, release
//   SamePage        - R1: a visit to the page the take is ON never stops the take (OWNER RULING 2026-11-11)
//   MicBound        - m2 / P3: a microphone-lost stop acts on the take whose capture failed, never on a later take
//   LateStart       - m3 / P2, P2b: never a live device with an idle machine; never a second capture beside an unreleased first
//   Paths           - m4 / P4, P5: a new take never gets a file an earlier take may still write to; a refused start never deletes audio
//   DecidedOnItsOwn - m5 / rv_m17: a take decided on its own while a shutdown waits is not judged twice
using Quill.Models;
using Quill.Services;

namespace Quill.Tools;

internal static partial class MachineChecks
{
    private static TaskCompletionSource<bool> HeldStart() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Round 8 review M1 and m1 (OWNER RULING 2026-11-10 item 1: stop, link, THEN trash). The window's six delete commands all go through
    /// MainWindow.DeleteThroughRecorderAsync, whose core is this machine method; the callback is where LibraryStore.Delete* is called.</summary>
    public static void DeleteRoad(string scratch, CheckFn check)
    {
        // (a) the ORDER: the delete callback is not called while the take's stop is still running
        var r = new MachineRig(Path.Combine(scratch, "road-a")) { FinishGate = Gate() };
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var t = r.M.Current!;
        int calls = 0; bool decidedAtCall = false, linkedAtCall = false;
        var run = r.M.RunDeleteAsync(p => ReferenceEquals(p, r.PageA), 5000, () => { calls++; decidedAtCall = t.Decided; linkedAtCall = r.PageA.AudioFile == t.Path; return true; });
        if (!MachineRig.Until(() => Volatile.Read(ref r.FinishCalls) == 1)) throw new TimeoutException("the finish did not begin");
        Thread.Sleep(100);
        check("delete road (M1): while the take's stop is still running the delete callback has NOT been called, the delete is pending and the road has not returned",
              calls == 0 && !run.IsCompleted && r.M.DeletePending && t.Reason == StopReason.PageDelete && r.M.Phase == TakePhase.Stopping, $"calls {calls}, phase {r.M.Phase}");
        r.FinishGate!.TrySetResult();
        var outcome = run.Sync(); r.WaitWorkers();
        check("delete road (M1): the delete callback ran exactly once, AFTER the take was decided and linked to its page (stop, link, then trash), and the road says Deleted",
              outcome == DeleteRun.Deleted && calls == 1 && decidedAtCall && linkedAtCall && t.Outcome == TakeOutcome.Committed && t.Applications == 1 && Volatile.Read(ref r.StopCalls) == 1,
              $"{outcome}, calls {calls}, decided at the call {decidedAtCall}, linked at the call {linkedAtCall}");
        check("delete road: the pending state is released when the road has returned", !r.M.DeletePending);

        // (b) m1 / probe P8: a Record press on a page that is on its way to the trash begins nothing. The press lands inside the delete callback:
        // after the take was decided, before and while the page is moved (in the window: a click queued in the dispatcher hop between the
        // decision and LibraryStore.Delete*, or during the command's own tail).
        var rb = new MachineRig(Path.Combine(scratch, "road-b"));
        var secB = rb.Lib.Notebooks[0].Sections[0];
        rb.M.Press(rb.PageA).Sync(); rb.WaitPhase(TakePhase.Recording);
        var tb = rb.M.Current!;
        int startsAtCall = -1, startsAfterPress = -1, serialBefore = -1, serialAfter = -1, viewsBefore = -1, viewsAfter = -1; string? statusAfter = null; bool idleAfterPress = false, offAfterPress = false, pressesDone = false;
        var runB = rb.M.RunDeleteAsync(p => secB.Pages.Contains(p), 5000, () =>
        {
            startsAtCall = Volatile.Read(ref rb.StartCalls); serialBefore = rb.Ui.StatusSerial; viewsBefore = rb.ViewCount;
            var p1 = rb.M.Press(rb.PageA);            // the page whose take was just stopped
            var p2 = rb.M.Press(rb.PageC);            // another page of the section that is being moved
            pressesDone = p1.IsCompleted && p2.IsCompleted;
            startsAfterPress = Volatile.Read(ref rb.StartCalls); serialAfter = rb.Ui.StatusSerial; viewsAfter = rb.ViewCount; statusAfter = rb.Ui.Status;
            idleAfterPress = rb.M.Current == null && rb.M.Phase == TakePhase.Idle; offAfterPress = !rb.Ui.ButtonOn && !rb.Ui.DotRecording;
            return true;
        });
        var outB = runB.Sync(); rb.WaitWorkers();
        check("delete road (m1, probe P8; OWNER RULING 2026-11-19): a Record press on a page that is on its way to the trash - after its take was decided, before and while it is moved - begins NOTHING (no take, no platform start, the button and the dot off) and says the busy line, once per press, and renders each time",
              outB == DeleteRun.Deleted && tb.Decided && startsAtCall == 1 && startsAfterPress == 1 && pressesDone && idleAfterPress && offAfterPress &&
              serialAfter == serialBefore + 2 && statusAfter == TakeMachine.BusyStatus && viewsAfter >= viewsBefore + 2,
              $"{outB}, starts {startsAtCall}->{startsAfterPress}, idle {idleAfterPress}, status lines {serialBefore}->{serialAfter} ({statusAfter}), renders {viewsBefore}->{viewsAfter}");
        rb.M.Press(rb.PageA).Sync(); rb.WaitPhase(TakePhase.Recording);
        check("delete road: once the delete has finished the pending state is gone and a Record press begins a take again",
              rb.M.Phase == TakePhase.Recording && Volatile.Read(ref rb.StartCalls) == 2 && !rb.M.DeletePending);
        rb.Cleanup();

        // ...and a page that is NOT being moved can still be recorded on while a delete of another page is under way
        var ro = new MachineRig(Path.Combine(scratch, "road-o"));
        bool begunInside = false;
        var outO = ro.M.RunDeleteAsync(p => ReferenceEquals(p, ro.PageB), 2000, () => { ro.M.Press(ro.PageA); begunInside = ro.M.Current != null && ReferenceEquals(ro.M.Current.Page, ro.PageA); return true; }).Sync();
        check("delete road: the pending state holds back only the pages that are being moved - a Record press on another page begins its take", outO == DeleteRun.Deleted && begunInside);
        ro.WaitPhase(TakePhase.Recording); ro.Cleanup();

        // (c) a take that is not decided within the bound: the delete callback is NEVER called
        var rc = new MachineRig(Path.Combine(scratch, "road-c")) { StopGate = Gate() };
        rc.M.Press(rc.PageA).Sync(); rc.WaitPhase(TakePhase.Recording);
        var tc = rc.M.Current!;
        int callsC = 0;
        var outC = rc.M.RunDeleteAsync(p => true, 300, () => { callsC++; return true; }).Sync();
        check("delete road: a take that is NOT decided within the bound means the delete callback is NEVER called (nothing is moved); the road says StopUndecided and releases the pending state",
              outC == DeleteRun.StopUndecided && callsC == 0 && !rc.M.DeletePending && rc.M.Phase == TakePhase.Stopping && !tc.Decided, $"{outC}, calls {callsC}");
        rc.FreeAll(); tc.Decision.Sync(); rc.WaitWorkers();
        check("delete road: ...and that take is then decided on its own, once, with its page", tc.Applications == 1 && tc.Outcome == TakeOutcome.Committed && rc.PageA.AudioFile == tc.Path && callsC == 0);

        // (d) the store refuses the delete; (e) the callback throws: the pending state is released either way
        var rd = new MachineRig(Path.Combine(scratch, "road-d"));
        int callsD = 0;
        var outD = rd.M.RunDeleteAsync(p => true, 300, () => { callsD++; return false; }).Sync();
        bool threw = false;
        try { rd.M.RunDeleteAsync(p => true, 300, () => throw new IOException("the disk is full")).Sync(); } catch (IOException) { threw = true; }
        bool pendingGone = !rd.M.DeletePending;
        rd.M.Press(rd.PageA).Sync(); rd.WaitPhase(TakePhase.Recording);
        check("delete road: a delete the store refuses is reported as DeleteRefused, one that throws lets its exception through, and both release the pending state (Record works again)",
              outD == DeleteRun.DeleteRefused && callsD == 1 && threw && pendingGone && rd.M.Phase == TakePhase.Recording, $"{outD}, threw {threw}, pending gone {pendingGone}");
        rd.Cleanup();

        // (f) deleting ANOTHER page does not touch the take
        var rf = new MachineRig(Path.Combine(scratch, "road-f"));
        rf.M.Press(rf.PageA).Sync(); rf.WaitPhase(TakePhase.Recording);
        var tf = rf.M.Current!;
        int callsF = 0; bool pendingInside = false;
        var outF = rf.M.RunDeleteAsync(p => ReferenceEquals(p, rf.PageB), 2000, () => { callsF++; pendingInside = rf.M.DeletePending; return true; }).Sync();
        check("delete road: deleting ANOTHER page does not touch the take (no stop requested, still recording), and the delete goes straight on",
              outF == DeleteRun.Deleted && callsF == 1 && pendingInside && tf.Reason == null && rf.M.Phase == TakePhase.Recording && Volatile.Read(ref rf.StopCalls) == 0);
        rf.Cleanup();

        // (g) probe P7: a delete during a START waits for the start, the stop and the decision
        var rg = new MachineRig(Path.Combine(scratch, "road-g")) { StartGate = HeldStart() };
        rg.M.Press(rg.PageA);
        var tg = rg.M.Current!;
        int callsG = 0; bool decidedG = false;
        var runG = rg.M.RunDeleteAsync(p => ReferenceEquals(p, rg.PageA), 5000, () => { callsG++; decidedG = tg.Decided && rg.PageA.AudioFile == tg.Path; return true; });
        Thread.Sleep(100);
        bool waited = callsG == 0 && !runG.IsCompleted && rg.M.Phase == TakePhase.Starting && tg.Reason == StopReason.PageDelete;
        rg.StartGate!.TrySetResult(true);
        var outG = runG.Sync(); rg.WaitWorkers();
        check("delete road (probe P7): a delete during a START waits; the take stops the moment it has started (stop wins), is linked, and only then the delete callback runs",
              waited && outG == DeleteRun.Deleted && callsG == 1 && decidedG && tg.Outcome == TakeOutcome.Committed && Volatile.Read(ref rg.StopCalls) == 1, $"waited {waited}, {outG}, calls {callsG}");

        // (h) nothing records: the delete goes straight on
        var rh = new MachineRig(Path.Combine(scratch, "road-h"));
        int callsH = 0;
        var outH = rh.M.RunDeleteAsync(p => true, 100, () => { callsH++; return true; }).Sync();
        check("delete road: with nothing recording the delete goes straight on", outH == DeleteRun.Deleted && callsH == 1 && rh.ViewCount == 0 && !rh.M.DeletePending);
    }

    /// <summary>Round 8 review R1 (OWNER RULING 2026-11-11: only the user LEAVING the page stops a recording).</summary>
    public static void SamePage(string scratch, CheckFn check)
    {
        foreach (var ph in new[] { "Starting", "Recording", "Stopping" })
        {
            var r = new MachineRig(Path.Combine(scratch, "same-" + ph));
            Task? startTask = null;
            if (ph == "Starting") { r.StartGate = HeldStart(); startTask = r.M.Press(r.PageA); }
            else
            {
                if (ph == "Stopping") r.StopGate = Gate();
                r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
                if (ph == "Stopping") { r.M.Press(r.PageA); r.WaitPhase(TakePhase.Stopping); MachineRig.Until(() => Volatile.Read(ref r.StopCalls) == 1); }
            }
            var t = r.M.Current!;
            var phase0 = r.M.Phase; var reason0 = t.Reason; int views0 = r.ViewCount; var ui0 = r.Ui; int stops0 = Volatile.Read(ref r.StopCalls);
            int requests = 0;
            for (int i = 0; i < 5; i++) { if (r.M.PageVisit(r.PageA) != null) requests++; }
            check($"same-page visit during {ph} (R1): five visits to the page the take is ON request NO stop - the phase, the take's reason, the button, the dot, the timer and the live ink tick are exactly as they were, nothing was rendered, no platform stop ran",
                  requests == 0 && r.M.Phase == phase0 && t.Reason == reason0 && r.ViewCount == views0 && r.Ui.Equals(ui0) && Volatile.Read(ref r.StopCalls) == stops0,
                  $"requests {requests}, phase {r.M.Phase}, views +{r.ViewCount - views0}");
            bool own = r.M.VisitLeavesTake(r.PageA), other = r.M.VisitLeavesTake(r.PageB), none = r.M.VisitLeavesTake(null), exported;
            using (r.M.BeginProgrammaticVisits()) exported = r.M.VisitLeavesTake(r.PageB) && r.M.VisitLeavesTake(r.PageA);
            check($"same-page visit during {ph}: the window's page-switch tail is told to leave the player and the recorder's UI alone for the take's OWN page (and for an export's visit to any page), never for another page or for no page",
                  own && !other && !none && exported, $"own {own}, other {other}, none {none}, export {exported}");
            r.FreeAll();
            if (ph == "Starting") { startTask!.Sync(); r.WaitPhase(TakePhase.Recording); }
            var away = r.M.PageVisit(r.PageB);
            away?.Sync(); t.Decision.Sync(); r.WaitWorkers();
            check($"same-page visit during {ph}: a visit to ANOTHER page is still the user leaving - the take is stopped, decided once and linked to its own page",
                  away != null && t.Reason == (ph == "Stopping" ? StopReason.Button : StopReason.PageSwitch) && t.Applications == 1 && t.Outcome == TakeOutcome.Committed &&
                  r.PageA.AudioFile == t.Path && Volatile.Read(ref r.StopCalls) == 1 && !r.M.VisitLeavesTake(r.PageA), $"reason {t.Reason}, {t.Outcome}");
        }

        var rn = new MachineRig(Path.Combine(scratch, "same-nopage"));
        rn.M.Press(rn.PageA).Sync(); rn.WaitPhase(TakePhase.Recording);
        var tn = rn.M.Current!;
        var gone = rn.M.PageVisit(null);
        gone?.Sync(); rn.WaitWorkers();
        check("same-page visit: no page on screen at all is leaving the page too (the take is stopped as a page switch)", gone != null && tn.Reason == StopReason.PageSwitch && tn.Outcome == TakeOutcome.Committed);

        var ri = new MachineRig(Path.Combine(scratch, "same-idle"));
        check("same-page visit while idle: a visit asks nothing, renders nothing, and nothing is 'left alone' (the tail opens the page's player as before)",
              ri.M.PageVisit(ri.PageA) == null && ri.M.PageVisit(null) == null && !ri.M.VisitLeavesTake(ri.PageA) && ri.ViewCount == 0);
    }

    /// <summary>Round 8 review m2, probe P3: the posted microphone-lost stop is bound to the take whose capture failed.</summary>
    public static void MicBound(string scratch, CheckFn check)
    {
        var r = new MachineRig(Path.Combine(scratch, "mic-bound")) { PostToQueue = true };
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var a = r.M.Current!;
        r.Rec.RaiseDeviceLostForTest("the microphone was unplugged");   // A's capture failed: its stop is posted to the UI thread's queue...
        int queued = r.QueuedPosts;
        r.M.Press(r.PageA).Sync(); a.Decision.Sync(); r.WaitWorkers();   // ...but A is stopped by the button and decided before the queue runs
        r.M.Press(r.PageB).Sync(); r.WaitPhase(TakePhase.Recording);     // and a NEW take B records
        var b = r.M.Current!;
        r.DrainPosts();                                                  // now the queued stop of A runs
        Thread.Sleep(50);
        check("mic lost is bound to its take (m2, probe P3): a microphone-lost stop that runs after ITS take was decided does not stop the take that records now",
              queued == 1 && a.Reason == StopReason.Button && a.Outcome == TakeOutcome.Committed && b.Reason == null && r.M.Phase == TakePhase.Recording && ReferenceEquals(r.M.Current, b) &&
              Volatile.Read(ref r.StopCalls) == 1, $"queued {queued}, B's reason {b.Reason}, phase {r.M.Phase}, stops {r.StopCalls}");
        r.Rec.RaiseDeviceLostForTest("unplugged again"); r.DrainPosts();
        b.Decision.Sync(); r.WaitWorkers();
        check("mic lost is bound to its take: the take whose OWN capture fails is stopped by it, kept on its page, and the status line says the microphone was lost",
              b.Reason == StopReason.MicLost && b.Outcome == TakeOutcome.Committed && r.PageB.AudioFile == b.Path && r.Ui.Status == TakeMachine.MicLostKept && Volatile.Read(ref r.StopCalls) == 2);
    }

    /// <summary>Round 8 review m3, probes P2 and P2b: a start that lands after a shutdown gave up on its take (the process outlived the shutdown).</summary>
    public static void LateStart(string scratch, CheckFn check)
    {
        var r = new MachineRig(Path.Combine(scratch, "late")) { StartGate = HeldStart() };
        var press = r.M.Press(r.PageA);
        var t = r.M.Current!;
        r.M.StopForShutdown(StopReason.SessionEnd, 200);        // the start outlasts the shutdown's bound: the take is given up (kept off)
        bool abandoned = t.Decided && t.Outcome == TakeOutcome.KeptOff && r.M.Phase == TakePhase.Idle && r.M.LateStartPending && r.KeptOff.Count == 1;
        var pressA = r.M.Press(r.PageA); var pressB = r.M.Press(r.PageB);   // the process is still here and the user presses Record, on that page and on another
        // round 10: a press that BEGAN a take would wait for the held start; that is this check going red by name, not the section hanging
        bool pressesReturned = pressA.Wait(3000) && pressB.Wait(3000);
        check("late start (m3, probe P2b): while a start that a shutdown gave up on has not ended, a Record press begins NOTHING (still one platform start, no take) and says the last recording is still being finished",
              abandoned && pressesReturned && Volatile.Read(ref r.StartCalls) == 1 && r.M.Current == null && r.Ui.Status == TakeMachine.BusyStatus && !r.Ui.ButtonOn,
              $"abandoned {abandoned}, presses returned {pressesReturned}, starts {r.StartCalls}, status {r.Ui.Status}");
        r.StartGate!.TrySetResult(true);                        // the start lands after all: the device is live
        press.Sync();
        bool released = MachineRig.Until(() => !r.M.LateStartPending, 5000);
        check("late start (m3, probe P2): a start that lands after its take was given up is stopped and its capture released at once - never a live device with an idle machine",
              released && !r.Rec.IsRecording && Volatile.Read(ref r.StopCalls) == 1 && Volatile.Read(ref r.ReleaseCalls) == 1 && r.M.Phase == TakePhase.Idle &&
              r.NoteContains("was stopped and its microphone released"), $"released {released}, device live {r.Rec.IsRecording}, stops {r.StopCalls}, releases {r.ReleaseCalls}");
        check("late start: the take stays what it was decided as - kept off, never applied to the page, on record for the next launch - its file holds what was caught and is no longer reserved",
              t.Outcome == TakeOutcome.KeptOff && t.Applications == 0 && r.PageA.AudioFile == null && r.KeptOff.Count == 1 && AudioRecorder.HasAudioContent(t.Path) && !r.M.MayStillWrite(t.Path));
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var n = r.M.Current!;
        check("late start: after the release a Record press begins a take again, on a NEW file, and exactly one capture is live",
              Volatile.Read(ref r.StartCalls) == 2 && n.Path != t.Path && Volatile.Read(ref r.ReleaseCalls) == 1 && r.Rec.IsRecording);
        r.M.Press(r.PageA).Sync(); n.Decision.Sync(); r.WaitWorkers();
        check("late start: ...and that take is decided with its own page and file (two starts, two stops, two releases in all)",
              n.Outcome == TakeOutcome.Committed && r.PageA.AudioFile == n.Path && Volatile.Read(ref r.StopCalls) == 2 && Volatile.Read(ref r.ReleaseCalls) == 2);

        var rf = new MachineRig(Path.Combine(scratch, "late-fails")) { StartGate = HeldStart() };
        var pf = rf.M.Press(rf.PageA);
        rf.M.StopForShutdown(StopReason.WindowClose, 100);
        rf.StartFails = new InvalidOperationException("no microphone");
        rf.StartGate!.TrySetResult(true); pf.Sync();
        bool cleared = MachineRig.Until(() => !rf.M.LateStartPending, 5000);
        rf.StartFails = null;
        var pressF = rf.M.Press(rf.PageA);
        bool againUp = pressF.Wait(3000) && MachineRig.Until(() => rf.M.Phase == TakePhase.Recording, 3000);   // round 10: a refused press is this check going red by name
        check("late start that FAILS: nothing went live, nothing is stopped, and a Record press begins a take again",
              cleared && againUp && Volatile.Read(ref rf.StopCalls) == 0 && Volatile.Read(ref rf.StartCalls) == 2 && rf.M.Phase == TakePhase.Recording,
              $"cleared {cleared}, a new take began {againUp}, stops {rf.StopCalls}, starts {rf.StartCalls}");
        rf.Cleanup();
    }

    /// <summary>Round 8 review m4, probes P4 and P5.</summary>
    public static void Paths(string scratch, CheckFn check)
    {
        // P5: a session end leaves a take whose finish still hangs; its file is a 0-byte placeholder that looks free
        var r = new MachineRig(Path.Combine(scratch, "p5")) { WriteAfterGate = true, FinishGate = Gate() };
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var a = r.M.Current!;
        var gateA = r.FinishGate!;
        r.M.StopForShutdown(StopReason.SessionEnd, 300);
        r.FinishGate = null;                                    // (a later take's finish is not held)
        bool left = a.Decided && r.M.Phase == TakePhase.Idle && !AudioRecorder.HasAudioContent(a.Path) && r.M.MayStillWrite(a.Path);
        r.IgnoreInUse = true;                                   // the belt: a host that ignores the in-use test hands the machine the same file
        r.M.Press(r.PageA).Sync();
        bool belt = r.M.Current == null && Volatile.Read(ref r.StartCalls) == 1 && r.Ui.Status == TakeMachine.BusyStatus;
        r.IgnoreInUse = false;
        var pressP = r.M.Press(r.PageA);
        bool bUp = pressP.Wait(3000) && MachineRig.Until(() => r.M.Phase == TakePhase.Recording, 3000);   // round 10: a refused press is this check going red by name
        var b = r.M.Current;
        check("file in use (m4, probe P5): after a session end left a take whose finish still hangs (its file is empty and looks free), a NEW take on the same page is given ANOTHER file",
              left && bUp && b != null && !string.Equals(b.Path, a.Path, StringComparison.OrdinalIgnoreCase) && b.Path == Path.Combine(r.Dir, $"{r.PageA.Id}-take2.m4a"),
              $"left {left}, a new take began {bUp}, old {Path.GetFileName(a.Path)}, new {(b == null ? "none" : Path.GetFileName(b.Path))}");
        if (b == null) { gateA.TrySetResult(); r.FreeAll(); return; }   // nothing more to say about this scenario; the check above is red
        check("file in use: a host that hands the machine the file in use anyway begins nothing - no take, no platform start, the busy line", belt);
        gateA.TrySetResult();                                   // the old finish returns at last and writes ITS audio into ITS file
        bool freed = MachineRig.Until(() => !r.M.MayStillWrite(a.Path), 5000);
        long aLength = new FileInfo(a.Path).Length;
        r.M.Press(r.PageA).Sync(); b.Decision.Sync(); r.WaitWorkers();
        check("file in use: the old finish then wrote into its own file only; the new take was not disturbed and is decided with its own file - the two takes never shared one",
              freed && aLength == r.FinishBytes && b.Outcome == TakeOutcome.Committed && r.PageA.AudioFile == b.Path && new FileInfo(b.Path).Length == r.FinishBytes && b.Applications == 1 && a.Applications == 0,
              $"freed {freed}, old file {aLength} B, new take {b.Outcome}");

        // a file is reserved while its take lives and free again afterwards
        var rp = new MachineRig(Path.Combine(scratch, "free")) { FinishBytes = 0 };
        rp.M.Press(rp.PageC).Sync(); rp.WaitPhase(TakePhase.Recording);
        var c1 = rp.M.Current!;
        bool reserved = rp.M.MayStillWrite(c1.Path);
        rp.M.Press(rp.PageC).Sync(); c1.Decision.Sync(); rp.WaitWorkers();
        bool freeAgain = !rp.M.MayStillWrite(c1.Path);
        rp.M.Press(rp.PageC).Sync(); rp.WaitPhase(TakePhase.Recording);
        var c2 = rp.M.Current!;
        check("file in use: a file is reserved from the moment its take begins and free again once the take's platform stop has returned - a take that caught nothing leaves its name to the next take",
              reserved && freeAgain && c1.Outcome == TakeOutcome.Discarded && c2.Path == c1.Path && rp.M.MayStillWrite(c2.Path), $"reserved {reserved}, free again {freeAgain}, {Path.GetFileName(c2.Path)}");
        rp.FinishBytes = 500; rp.Cleanup();

        var rs = new MachineRig(Path.Combine(scratch, "free-failed")) { StartFails = new InvalidOperationException("no microphone") };
        rs.M.Press(rs.PageA).Sync();
        var s1 = rs.M.Last!;
        bool failedFree = s1.Outcome == TakeOutcome.StartFailed && !rs.M.MayStillWrite(s1.Path);
        rs.StartFails = null;
        rs.M.Press(rs.PageA).Sync(); rs.WaitPhase(TakePhase.Recording);
        check("file in use: a start that failed releases its file at once (the next take gets the same name)", failedFree && rs.M.Current!.Path == s1.Path);
        rs.Cleanup();

        // the name picker the window hands the machine's test to
        string dir = Path.Combine(scratch, "names"); Directory.CreateDirectory(dir);
        var id = Guid.NewGuid();
        string first = Path.Combine(dir, $"{id}.m4a"), second = Path.Combine(dir, $"{id}-take2.m4a"), third = Path.Combine(dir, $"{id}-take3.m4a");
        check("NextTakePath (in-use overload): with nothing in use it hands out the same names as before", AudioRecorder.NextTakePath(dir, id, _ => false) == first && AudioRecorder.NextTakePath(dir, id) == first);
        check("NextTakePath (in-use overload): the plain name is passed over while it is in use, although it is missing or empty", AudioRecorder.NextTakePath(dir, id, p => p == first) == second);
        check("NextTakePath (in-use overload): so is a numbered name in use", AudioRecorder.NextTakePath(dir, id, p => p == first || p == second) == third);
        File.WriteAllBytes(first, new byte[9]);
        check("NextTakePath (in-use overload): a name with content is passed over as before, in use or not",
              AudioRecorder.NextTakePath(dir, id, p => p == second) == third && AudioRecorder.NextTakePath(dir, id, _ => false) == second);

        // P4: the file was empty when the take began; another writer puts audio into it while the microphone is still opening
        var r4 = new MachineRig(Path.Combine(scratch, "p4")) { StartGate = HeldStart() };
        var p4 = r4.M.Press(r4.PageA);
        var t4 = r4.M.Current!;
        bool emptyAtBegin = !t4.OccupiedBefore && File.Exists(t4.Path) && new FileInfo(t4.Path).Length == 0;
        File.WriteAllBytes(t4.Path, new byte[4321]);
        r4.StartGate!.TrySetResult(true); p4.Sync();
        check("failed start (m4, probe P4): a start that is refused because its file holds a recording BY THEN (the file was empty when the take began) deletes nothing and empties nothing - the audio is still there, the start failed and the status line says so",
              emptyAtBegin && t4.Outcome == TakeOutcome.StartFailed && File.Exists(t4.Path) && new FileInfo(t4.Path).Length == 4321 && r4.Deleted.Count == 0 &&
              (r4.Ui.Status ?? "").StartsWith("Failed to start recording: A recording already exists") && r4.M.Phase == TakePhase.Idle && !r4.M.MayStillWrite(t4.Path) && Volatile.Read(ref r4.StopCalls) == 0,
              $"empty at begin {emptyAtBegin}, {t4.Outcome}, file {(File.Exists(t4.Path) ? new FileInfo(t4.Path).Length : -1)} B, deleted {r4.Deleted.Count}, status {r4.Ui.Status}");
        r4.M.Press(r4.PageA).Sync(); r4.WaitPhase(TakePhase.Recording);
        check("failed start: ...and the next take on that page goes to a new file", r4.M.Current!.Path == Path.Combine(r4.Dir, $"{r4.PageA.Id}-take2.m4a"));
        r4.Cleanup();

        // the round-8 rule (audit F11's exception) where the start never got to look at its file: a file that held audio BEFORE the take began is
        // not touched by a start that fails for another reason (since round 9 a start that DOES look refuses an occupied file by itself, so this
        // is the one road on which the take's own memory of the file, OccupiedBefore, is what keeps it)
        var rob = new MachineRig(Path.Combine(scratch, "occupied-before")) { StartFails = new IOException("the audio folder is not ready"), FailBeforeLook = true };
        string held = Path.Combine(rob.Dir, "held.m4a");
        File.WriteAllBytes(held, new byte[777]);
        rob.ForcedPath = held;
        rob.M.Press(rob.PageA).Sync();
        var tob = rob.M.Last;
        check("failed start: a file that held audio BEFORE the take began is never deleted or emptied by a start that fails before it could look at the file",
              tob != null && tob.OccupiedBefore && tob.Outcome == TakeOutcome.StartFailed && File.Exists(held) && new FileInfo(held).Length == 777 && rob.Deleted.Count == 0 &&
              (rob.Ui.Status ?? "").StartsWith("Failed to start recording: the audio folder is not ready"),
              $"{tob?.Outcome}, file {(File.Exists(held) ? new FileInfo(held).Length : -1)} B, deleted {rob.Deleted.Count}");
    }

    /// <summary>Round 8 review m5 (reviewer mutant rv_m17): StopForShutdown's "decided on its own meanwhile" guard, by behaviour. The window in which
    /// a take can be decided on its own while a shutdown waits is between the shutdown's first step (it asks the stop and takes the take) and its
    /// look at the phase. The rig holds that window open: its Render hook - called by the machine inside that first step - lets the start fail and
    /// runs a second shutdown (a session end arriving during a window close), which handles the failed start and decides the take.</summary>
    public static void DecidedOnItsOwn(string scratch, CheckFn check)
    {
        var r = new MachineRig(Path.Combine(scratch, "own")) { StartGate = HeldStart(), StartFails = new InvalidOperationException("no microphone") };
        var press = r.M.Press(r.PageA);
        var t = r.M.Current!;
        bool armed = true, innerRan = false; int notesAfterInner = -1;
        r.OnRender = _ =>
        {
            if (!armed) return;
            armed = false;
            r.StartGate!.TrySetResult(true);
            r.M.StopForShutdown(StopReason.SessionEnd, 5000);
            innerRan = true; notesAfterInner = r.NoteCount;
        };
        var outer = r.M.StopForShutdown(StopReason.WindowClose, 5000);
        r.OnRender = null;
        press.Sync();
        check("shutdown guard (m5, reviewer mutant rv_m17): a take that was decided on its own while a shutdown was waiting is NOT judged a second time - it stays Decided (StartFailed), no platform stop is begun, no further crash.log line is written, nothing is kept off, and the shutdown says there is nothing to do",
              innerRan && t.Outcome == TakeOutcome.StartFailed && t.Phase == TakePhase.Decided && outer.Action == ShutdownTakeAction.None && Volatile.Read(ref r.StopCalls) == 0 &&
              r.NoteCount == notesAfterInner && r.KeptOff.Count == 0 && r.M.Phase == TakePhase.Idle,
              $"inner ran {innerRan}, {t.Outcome}, take phase {t.Phase}, verdict {outer.Action}, notes {notesAfterInner}->{r.NoteCount}");
    }
}
