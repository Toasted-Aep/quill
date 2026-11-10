// Round 8: each audit finding's own headless check, the owner rulings of 2026-11-10 and 2026-11-11, driven through the real TakeMachine
// (see MachineRig for what is real and what is faked). The sketches are the audits' own (audit.md F1-F14, recording-audit-argon.md F1-F12).
using Quill.Models;
using Quill.Services;

namespace Quill.Tools;

internal static partial class MachineChecks
{
    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Audit F1 (blocker) and the second audit's F3: no entry point can start a second platform stop on a take that is already stopping.</summary>
    public static void DoubleStop(string scratch, CheckFn check)
    {
        // (a) the audit's sketch: a finish held on a gate, the file still a 0-byte placeholder while it is held, then EVERY other entry point
        var r = new MachineRig(Path.Combine(scratch, "f1a")) { WriteAfterGate = true, FinishGate = Gate() };
        r.M.Press(r.PageA).Sync();
        r.WaitPhase(TakePhase.Recording);
        var t = r.M.Current!;
        var stop = r.M.Press(r.PageA);                                   // the Stop press
        if (!MachineRig.Until(() => Volatile.Read(ref r.FinishCalls) == 1)) throw new TimeoutException("the finish did not begin");
        var s2 = r.M.PageVisit();                                        // a page switch while it finishes
        var s3 = r.M.PageVisit();                                        // a second quick page switch (or an export's repeated switches)
        var s4 = r.M.RequestStop(StopReason.PageDelete);                 // the page deleted
        var again = r.M.Press(r.PageB);                                  // Record pressed while it finishes (the round-6 m5 case)
        int startsBefore = Volatile.Read(ref r.StartCalls);
        var close = Task.Run(() => r.M.StopForShutdown(StopReason.WindowClose, 5000));   // "stop and close"
        Thread.Sleep(200);
        check("F1: while the finish is held, EVERY entry point (page switch twice, delete, Record, close) is answered with the SAME stop - no second platform stop ran",
              Volatile.Read(ref r.StopCalls) == 1 && Volatile.Read(ref r.FinishCalls) == 1 && ReferenceEquals(s2, stop) && ReferenceEquals(s3, stop) && ReferenceEquals(s4, stop),
              $"stops {r.StopCalls}, finishes {r.FinishCalls}");
        check("F1: ...nothing released the capture under the first stop's finish, and no empty placeholder was discarded while the finish was held",
              Volatile.Read(ref r.ReleaseCalls) == 0 && r.Deleted.Count == 0 && File.Exists(t.Path), $"releases {r.ReleaseCalls}, deleted {r.Deleted.Count}");
        check("F1: ...the take is still Stopping, undecided, and its page is not linked yet; a Record press during the stop began nothing (one start, one file)",
              r.M.Phase == TakePhase.Stopping && !t.Decided && t.Outcome == TakeOutcome.Pending && r.PageA.AudioFile == null && Volatile.Read(ref r.StartCalls) == startsBefore && again.IsCompleted
              && r.Ui.Status == TakeMachine.BusyStatus && !close.IsCompleted);
        r.FinishGate!.TrySetResult();
        stop.Sync(); var verdict = close.Sync();
        r.WaitWorkers();
        check("F1: when the finish completes the take is linked to ITS page with its file (finish succeeded: finishFailed false), decided exactly once",
              t.Outcome == TakeOutcome.Committed && r.PageA.AudioFile == t.Path && t.Applications == 1 && new FileInfo(t.Path).Length == r.FinishBytes && r.KeptOff.Count == 0 &&
              verdict.Action is ShutdownTakeAction.Commit or ShutdownTakeAction.None, $"{t.Outcome}, applied {t.Applications}");
        check("F1: ...and the platform ran one stop, one finish and one release for the whole take",
              Volatile.Read(ref r.StopCalls) == 1 && Volatile.Read(ref r.FinishCalls) == 1 && Volatile.Read(ref r.ReleaseCalls) == 1 && Volatile.Read(ref r.StartCalls) == 1);

        // (b) the close as the SECOND entry, on a page that already has a good recording (the 'kept off although the first stop finishes fine' hazard)
        var r2 = new MachineRig(Path.Combine(scratch, "f1b")) { FinishGate = Gate() };
        r2.GiveGoodRecording(r2.PageA);
        r2.M.Press(r2.PageA).Sync(); r2.WaitPhase(TakePhase.Recording);
        var t2 = r2.M.Current!;
        r2.M.Press(r2.PageA);
        if (!MachineRig.Until(() => Volatile.Read(ref r2.FinishCalls) == 1)) throw new TimeoutException("finish b");
        var free = r2.FreeAfter(150);
        r2.M.StopForShutdown(StopReason.SessionEnd, 4000);
        free.Wait(); r2.WaitWorkers();
        check("F1 (close as the second entry): the close waits for the first stop's finish, the take is judged by THAT finish (it succeeded), so it replaces the page's recording and nothing is kept off",
              t2.Outcome == TakeOutcome.Committed && r2.PageA.AudioFile == t2.Path && r2.KeptOff.Count == 0 && Volatile.Read(ref r2.StopCalls) == 1 && Volatile.Read(ref r2.ReleaseCalls) == 1 && t2.Applications == 1,
              $"{t2.Outcome}, stops {r2.StopCalls}, releases {r2.ReleaseCalls}");

        // (c) two takes never share a file: the file of a take that is still stopping is not offered again
        var r3 = new MachineRig(Path.Combine(scratch, "f1c")) { WriteAfterGate = true, FinishGate = Gate() };
        r3.M.Press(r3.PageA).Sync(); r3.WaitPhase(TakePhase.Recording);
        var t3 = r3.M.Current!;
        r3.M.Press(r3.PageA);
        if (!MachineRig.Until(() => Volatile.Read(ref r3.FinishCalls) == 1)) throw new TimeoutException("finish c");
        string offered = AudioRecorder.NextTakePath(r3.Dir, r3.PageA.Id);
        r3.M.Press(r3.PageA);   // busy
        check("F1 (I3): a Record press while the stop is held begins no take, so no second take can be given the first take's still-empty file",
              r3.StartCalls == 1 && offered == t3.Path && r3.M.Current == t3 && r3.M.Phase == TakePhase.Stopping);
        r3.FreeAll(); t3.Decision.Sync(); r3.WaitWorkers();

        // (d) a close or a session end that arrives while the stop is running OWNS the decision: it is made once, with ONE crash.log line, and an empty
        //     placeholder is never deleted at a shutdown (the skeptic's K36 and K47, found when the stop's own tail raced the shutdown's)
        int badLines = 0, badFile = 0, badOutcome = 0; string firstBad = "";
        for (int i = 0; i < 25; i++)
        {
            bool withAudio = i % 2 == 0;
            var rd = new MachineRig(Path.Combine(scratch, "f1d" + i)) { FinishGate = Gate(), FinishThrows = true, FinishBytes = withAudio ? 500 : 0 };
            rd.GiveGoodRecording(rd.PageA);
            rd.M.Press(rd.PageA).Sync(); rd.WaitPhase(TakePhase.Recording);
            var td = rd.M.Current!;
            rd.M.Press(rd.PageA);
            if (!MachineRig.Until(() => Volatile.Read(ref rd.FinishCalls) == 1)) throw new TimeoutException("finish d");
            var closeD = Task.Run(() => rd.M.StopForShutdown(StopReason.SessionEnd, 5000));
            Thread.Sleep(30);
            rd.FinishGate!.TrySetResult();
            closeD.Sync(); rd.WaitWorkers();
            int lines; lock (rd.Notes) lines = rd.Notes.Count(n => n.Contains(Path.GetFileName(td.Path), StringComparison.Ordinal));
            if (lines != 1) { badLines++; if (firstBad == "") firstBad = $"iteration {i}: {lines} crash.log lines"; }
            if (!File.Exists(td.Path) || rd.Deleted.Count != 0) { badFile++; if (firstBad == "") firstBad = $"iteration {i}: the placeholder was deleted"; }
            if (td.Outcome != (withAudio ? TakeOutcome.KeptOff : TakeOutcome.Left) || rd.KeptOff.Count != (withAudio ? 1 : 0) || td.Applications != 0) { badOutcome++; if (firstBad == "") firstBad = $"iteration {i}: {td.Outcome}, kept {rd.KeptOff.Count}, applied {td.Applications}"; }
            try { Directory.Delete(rd.Dir, true); } catch { }
        }
        check("F1 (close racing the stop's own completion, 25 runs, with and without audio): the shutdown owns the decision - ONE crash.log line, no empty placeholder deleted at a session end, the take kept off or left exactly as RecordingShutdown judged it, never also decided by the stop's own tail",
              badLines == 0 && badFile == 0 && badOutcome == 0, firstBad);
    }

    /// <summary>The machine under concurrency: stop requests from every entry point at once still make ONE platform stop and ONE decision.</summary>
    public static void Race(string scratch, CheckFn check)
    {
        int bad = 0; string first = "";
        for (int i = 0; i < 40; i++)
        {
            var r = new MachineRig(Path.Combine(scratch, "race" + i));
            if (i % 2 == 1) { r.StartGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
            var begin = r.M.Press(r.PageA);
            var t = r.M.Current!;
            if (i % 2 == 0) r.WaitPhase(TakePhase.Recording);
            var racers = new Action[]
            {
                () => r.M.PageVisit(), () => r.M.RequestStop(StopReason.PageDelete), () => r.M.RequestStop(StopReason.Button),
                () => r.M.StopForShutdown(StopReason.WindowClose, 5000), () => r.Rec.RaiseDeviceLostForTest("x"), () => r.M.PageVisit(),
                () => r.M.StopForShutdown(StopReason.SessionEnd, 5000), () => { if (r.StartGate != null && i % 4 == 1) r.FreeAll(); },
            };
            var free = i % 2 == 1 ? r.FreeAfter(30) : null;
            Parallel.Invoke(racers);
            free?.Wait();
            r.FreeAll();
            if (!MachineRig.Until(() => r.M.Phase == TakePhase.Idle, 8000)) { bad++; first = first == "" ? $"iteration {i}: still {r.M.Phase}" : first; continue; }
            r.WaitWorkers();
            bool ok = Volatile.Read(ref r.StopCalls) == 1 && Volatile.Read(ref r.ReleaseCalls) == 1 && t.Applications == 1 && Volatile.Read(ref r.StartCalls) == 1 && t.Outcome == TakeOutcome.Committed && r.PageA.AudioFile == t.Path;
            if (!ok) { bad++; if (first == "") first = $"iteration {i}: stops {r.StopCalls}, releases {r.ReleaseCalls}, applied {t.Applications}, outcome {t.Outcome}"; }
            try { Directory.Delete(r.Dir, true); } catch { }
        }
        check("race: 40 takes, each hit by page switches, deletes, button stops, a window close, a session end and a lost microphone AT ONCE (during a start and during a recording) - each made exactly ONE platform stop, ONE release and ONE decision, committed to its own page",
              bad == 0, first);
    }

    /// <summary>OWNER RULING 2026-11-10 item 2 (audit F5): the microphone lost mid-take.</summary>
    public static void MicLost(string scratch, CheckFn check)
    {
        // (a) the take on a page with no recording: stopped at that moment, what was caught stays on the page, the status line says so
        var r = new MachineRig(Path.Combine(scratch, "mic-a"));
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var t = r.M.Current!;
        r.Rec.RaiseDeviceLostForTest("the capture device was removed");
        t.Decision.Sync(); r.WaitWorkers();
        check("mic lost: the take is stopped AT THAT MOMENT (one platform stop), decided once, and what was caught stays on the page",
              Volatile.Read(ref r.StopCalls) == 1 && t.Outcome == TakeOutcome.Committed && r.PageA.AudioFile == t.Path && t.Applications == 1 && t.Reason == StopReason.MicLost && r.M.Phase == TakePhase.Idle);
        check("mic lost: a status line says so (wording PARKED for the owner), the button and the dot are off, and the log names the cause",
              r.Ui.Status == TakeMachine.MicLostKept && !r.Ui.ButtonOn && !r.Ui.DotRecording && r.NoteContains("the microphone was lost: the capture device was removed"), r.Ui.Status ?? "(null)");

        // (b) a take whose finish also failed, on a page that already has a good recording: kept off it, and the line says so
        var rb = new MachineRig(Path.Combine(scratch, "mic-b"));
        string good = rb.GiveGoodRecording(rb.PageA);
        rb.M.Press(rb.PageA).Sync(); rb.WaitPhase(TakePhase.Recording);
        var tb = rb.M.Current!;
        rb.FinishThrows = true;
        rb.Rec.RaiseDeviceLostForTest("unplugged");
        tb.Decision.Sync(); rb.WaitWorkers();
        check("mic lost + the finish failing on a page with a good recording: the page KEEPS its recording, the new take is kept off (written for the next launch), the status line says both",
              tb.Outcome == TakeOutcome.KeptOff && rb.PageA.AudioFile == good && rb.KeptOff.Count == 1 && rb.Ui.Status == TakeMachine.MicLostKeptOff && File.Exists(tb.Path));

        // (c) nothing captured
        var rc = new MachineRig(Path.Combine(scratch, "mic-c")) { FinishBytes = 0 };
        rc.M.Press(rc.PageA).Sync(); rc.WaitPhase(TakePhase.Recording);
        var tc = rc.M.Current!;
        rc.Rec.RaiseDeviceLostForTest("unplugged");
        tc.Decision.Sync(); rc.WaitWorkers();
        check("mic lost with nothing captured: the empty placeholder is discarded, no link, and the status line says nothing was captured",
              tc.Outcome == TakeOutcome.Discarded && rc.PageA.AudioFile == null && !File.Exists(tc.Path) && rc.Ui.Status == TakeMachine.MicLostEmpty);

        // (d) an event of an OLDER capture is ignored; an event of the live one stops the live take, once
        var rd = new MachineRig(Path.Combine(scratch, "mic-d"));
        rd.M.Press(rd.PageA).Sync(); rd.WaitPhase(TakePhase.Recording);
        var g1 = rd.Rec.LiveGenerationForTest!;
        rd.M.Press(rd.PageA).Sync();
        rd.M.Current?.Decision.Sync();
        int notesReleased = rd.NoteCount;
        rd.Rec.RaiseDeviceLostForTest(g1, "the first take's capture, after it was released");
        check("mic lost: an event of a capture that has been RELEASED raises nothing (no log line, no stop): the recorder forgets the live capture when it releases it",
              rd.NoteCount == notesReleased && rd.M.Phase == TakePhase.Idle);
        rd.M.Press(rd.PageA).Sync(); rd.WaitPhase(TakePhase.Recording);
        var t2 = rd.M.Current!;
        rd.Rec.RaiseDeviceLostForTest(g1, "the first take's capture, long released");
        rd.Rec.RaiseDeviceLostForTest(new object(), "a capture that never went live");
        Thread.Sleep(50);
        check("mic lost: an event of an OLDER or never-live capture is ignored (the newer take keeps recording, no stop ran for it)",
              rd.M.Phase == TakePhase.Recording && t2.Reason == null && Volatile.Read(ref rd.StopCalls) == 1);
        rd.Rec.RaiseDeviceLostForTest("now the live one");
        rd.Rec.RaiseDeviceLostForTest("and again (Failed and RecordLimitationExceeded can both fire)");
        t2.Decision.Sync(); rd.WaitWorkers();
        check("mic lost: the live capture's event stops the live take, and a second event for it runs no second stop",
              Volatile.Read(ref rd.StopCalls) == 2 && t2.Applications == 1 && t2.Outcome == TakeOutcome.Committed);

        // (e) the event arrives on a platform thread: it is posted to the UI queue, and nothing is decided before the UI thread runs it
        var re = new MachineRig(Path.Combine(scratch, "mic-e")) { PostToQueue = true };
        re.M.Press(re.PageA).Sync(); re.WaitPhase(TakePhase.Recording);
        var te = re.M.Current!;
        Task.Run(() => re.Rec.RaiseDeviceLostForTest("from a platform thread")).Sync();
        check("mic lost: the platform's thread only POSTS the stop; the take is untouched until the UI queue runs it",
              re.QueuedPosts == 1 && re.M.Phase == TakePhase.Recording && te.Reason == null && Volatile.Read(ref re.StopCalls) == 0);
        re.DrainPosts();
        te.Decision.Sync(); re.WaitWorkers();
        check("mic lost: ...and then the one stop runs", te.Outcome == TakeOutcome.Committed && Volatile.Read(ref re.StopCalls) == 1);

        // (f) during a start nothing is live: the event is dropped (a start that loses its microphone fails by itself)
        var rf = new MachineRig(Path.Combine(scratch, "mic-f")) { StartGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) };
        var press = rf.M.Press(rf.PageA);
        rf.Rec.RaiseDeviceLostForTest(new object(), "during the start");
        check("mic lost during a start: no capture is live yet, so the event is dropped and the start goes on", rf.M.Phase == TakePhase.Starting && rf.M.Current!.Reason == null);
        rf.FreeAll(); press.Sync(); rf.WaitPhase(TakePhase.Recording);
        rf.Cleanup();
    }

    /// <summary>OWNER RULING 2026-11-11 (item B4, the second audit's F4): AN EXPORT DOES NOT TOUCH A RECORDING.</summary>
    public static void Export(string scratch, CheckFn check)
    {
        var pages = new List<NotePage>();
        foreach (var ph in new[] { "Recording", "Starting", "Stopping", "Idle" })
        {
            var r = new MachineRig(Path.Combine(scratch, "export-" + ph));
            pages.Clear(); pages.AddRange(new[] { r.PageA, r.PageB, r.PageC, r.PageD, r.PageA, r.PageB, r.PageC, r.PageD, r.PageA });
            RecordingTake? t = null;
            Task? startTask = null;
            if (ph == "Starting") { r.StartGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); startTask = r.M.Press(r.PageA); t = r.M.Current; }
            if (ph == "Recording" || ph == "Stopping")
            {
                if (ph == "Stopping") r.StopGate = Gate();
                r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording); t = r.M.Current;
                if (ph == "Stopping") { r.M.Press(r.PageA); r.WaitPhase(TakePhase.Stopping); MachineRig.Until(() => Volatile.Read(ref r.StopCalls) == 1); }
            }
            var phase0 = r.M.Phase; var reason0 = t?.Reason; int views0 = r.ViewCount; var ui0 = r.Ui; int stops0 = Volatile.Read(ref r.StopCalls);
            int requests = 0;
            // the export loop: a scope, N visits (the first and the last are the page the user was on), the visit back, the scope ends
            using (var scope = r.M.BeginProgrammaticVisits())
            {
                foreach (var pg in pages) { if (r.M.PageVisit() != null) requests++; }
                bool refused = true;
                if (ph == "Idle") { r.M.Press(r.PageA); refused = r.M.Current == null && r.Ui.Status == TakeMachine.ExportBusyStatus; }
                if (ph == "Idle") views0 = r.ViewCount;   // the refusal rendered its status line; nothing else may render
                check($"export during {ph}: a loop over {pages.Count} pages makes ZERO stop requests, the phase and the take's reason are untouched, Render is unchanged, no platform stop ran",
                      requests == 0 && r.M.Phase == phase0 && t?.Reason == reason0 && r.ViewCount == views0 && Volatile.Read(ref r.StopCalls) == stops0 &&
                      (ph == "Idle" ? refused : r.Ui.Equals(ui0)), $"requests {requests}, phase {r.M.Phase}, views +{r.ViewCount - views0}");
            }
            r.FreeAll();
            if (ph == "Starting") { startTask!.Sync(); }
            // after the export the user is back on the page: the take goes on and is decided later, once, with its own page
            if (ph == "Recording" || ph == "Starting")
            {
                r.WaitPhase(TakePhase.Recording);
                check($"export during {ph}: afterwards the take still RECORDS (not stopped, no stop ever requested) on its own page",
                      r.M.Phase == TakePhase.Recording && t!.Reason == null && Volatile.Read(ref r.StopCalls) == 0 && r.M.Current == t && r.PageA.AudioFile == null);
                r.M.Press(r.PageA).Sync();
            }
            if (t != null) t.Decision.Sync();
            r.WaitWorkers();
            if (t != null)
                check($"export during {ph}: the take is then decided EXACTLY once, with its own page and file, by the button",
                      t.Applications == 1 && t.Outcome == TakeOutcome.Committed && r.PageA.AudioFile == t.Path && t.Page == r.PageA && Volatile.Read(ref r.StopCalls) == 1 && t.Reason == StopReason.Button);
            else
            {
                r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
                check("export (idle): once the scope has ended a Record press begins a take again", r.M.Phase == TakePhase.Recording);
                r.Cleanup();
            }
            try { Directory.Delete(r.Dir, true); } catch { }
        }

        // the scope: nested scopes hold until the last ends, a scope that is disposed twice does not release an outer one, and after the last a USER switch stops again
        var rn = new MachineRig(Path.Combine(scratch, "export-nest"));
        rn.M.Press(rn.PageA).Sync(); rn.WaitPhase(TakePhase.Recording);
        var tn = rn.M.Current!;
        var outer = rn.M.BeginProgrammaticVisits();
        var inner = rn.M.BeginProgrammaticVisits();
        inner.Dispose(); inner.Dispose();
        bool heldByOuter = rn.M.ProgrammaticVisit && rn.M.PageVisit() == null && tn.Reason == null;
        outer.Dispose();
        bool released = !rn.M.ProgrammaticVisit;
        var userSwitch = rn.M.PageVisit();
        check("export scope: scopes nest, a scope disposed twice releases once (the outer one still holds), and after the last one a USER page switch is the one stop again",
              heldByOuter && released && userSwitch != null && tn.Reason == StopReason.PageSwitch);
        userSwitch!.Sync(); rn.WaitWorkers();
        check("export scope: ...and that switch decides the take once, on its own page", tn.Applications == 1 && tn.Outcome == TakeOutcome.Committed && rn.PageA.AudioFile == tn.Path && Volatile.Read(ref rn.StopCalls) == 1);

        // a scope that ends through an exception (the export's finally) still releases
        var rx = new MachineRig(Path.Combine(scratch, "export-throw"));
        try { using var s = rx.M.BeginProgrammaticVisits(); throw new InvalidOperationException("the export failed"); } catch (InvalidOperationException) { }
        check("export scope: a scope left by an exception (the export's finally) is released", !rx.M.ProgrammaticVisit);
    }

    /// <summary>Audit F6, F7, F11 (and the second audit's F9, F11), F12, F13, F8 (the machine's half) and the one Render.</summary>
    public static void Misc(string scratch, CheckFn check)
    {
        // F6: the audio folder cannot be created (an unreachable drive): a failed start with a status line, nothing begun, the button off
        var r6 = new MachineRig(Path.Combine(scratch, "f6")) { PathThrows = new IOException("the drive is not ready") };
        var p6 = r6.M.Press(r6.PageA);
        check("F6: a folder that cannot be created is a failed start - status line, no take, the button off, nothing started (no crash out of an async void handler)",
              p6.IsCompleted && r6.M.Phase == TakePhase.Idle && r6.M.Current == null && !r6.Ui.ButtonOn && (r6.Ui.Status ?? "").StartsWith("Failed to start recording: the drive is not ready") && r6.StartCalls == 0);

        // F7: no page: nothing begins and the button is rendered OFF
        var r7 = new MachineRig(Path.Combine(scratch, "f7"));
        r7.M.Press(null).Sync();
        check("F7 (second audit F9): a Record press with no page open begins nothing and Render shows the button off (the toggle is not left on)",
              r7.M.Phase == TakePhase.Idle && r7.ViewCount == 1 && !r7.Ui.ButtonOn && r7.StartCalls == 0);

        // F11 (second audit): a start that throws AFTER the platform wrote the header leaves no file that can be mistaken for a take
        var r11 = new MachineRig(Path.Combine(scratch, "f11")) { StartFails = new InvalidOperationException("StartAsync failed"), HeaderBytesOnFail = 32 };
        r11.M.Press(r11.PageA).Sync();
        var t11 = r11.M.Last!;
        var rec11 = AudioTakeAdoption.Adopt(r11.Lib, r11.Dir);
        check("F11 (second audit): a failed start whose file already holds header bytes leaves NO file behind, so the next launch has nothing to adopt or announce",
              t11.Outcome == TakeOutcome.StartFailed && !File.Exists(t11.Path) && r11.PageA.AudioFile == null && rec11.Adopted.Count == 0 && KeptOffNotice.Prepare(r11.Lib, r11.Dir) == null && !r11.Ui.ButtonOn
              && (r11.Ui.Status ?? "").StartsWith("Failed to start recording: StartAsync failed"));
        // ... and when the file cannot be removed (held), it is emptied
        var r11b = new MachineRig(Path.Combine(scratch, "f11b")) { StartFails = new InvalidOperationException("StartAsync failed"), HeaderBytesOnFail = 32, DeleteThrows = true };
        r11b.M.Press(r11b.PageA).Sync();
        var t11b = r11b.M.Last!;
        check("F11 (second audit): a failed start whose file cannot be deleted is EMPTIED, so it still cannot be mistaken for a take", File.Exists(t11b.Path) && new FileInfo(t11b.Path).Length == 0);
        // ... but a file that held audio BEFORE this start is never touched
        var r11c = new MachineRig(Path.Combine(scratch, "f11c"));
        string old = Path.Combine(r11c.Dir, "earlier.m4a");
        File.WriteAllBytes(old, new byte[1234]);
        r11c.ForcedPath = old;
        r11c.M.Press(r11c.PageA).Sync();
        check("F11 (second audit): a start that fails on a file that held audio before it began NEVER deletes or empties that file",
              r11c.M.Last!.Outcome == TakeOutcome.StartFailed && File.Exists(old) && new FileInfo(old).Length == 1234 && r11c.Deleted.Count == 0);
        // ... a start that fails with no header (the common case) removes the empty placeholder it created
        var r11d = new MachineRig(Path.Combine(scratch, "f11d")) { StartFails = new InvalidOperationException("no microphone") };
        r11d.M.Press(r11d.PageA).Sync();
        check("F11: a start that fails with no bytes written removes the 0-byte placeholder it made", !File.Exists(r11d.M.Last!.Path));

        // F12: the release of the capture no longer runs on the thread that asked for the stop (the UI thread)
        var r12 = new MachineRig(Path.Combine(scratch, "f12")) { SyncSteps = true };
        r12.M.Press(r12.PageA).Sync(); r12.WaitPhase(TakePhase.Recording);
        int me = Environment.CurrentManagedThreadId;
        var t12 = r12.M.Current!;
        r12.M.Press(r12.PageA).Sync();
        r12.WaitWorkers();
        check("F12: the platform stop, finish and release run OFF the thread that pressed Stop (even when every step completes at once)",
              r12.StopThreads.Count == 1 && r12.ReleaseThreads.Count == 1 && r12.StopThreads[0] != me && r12.ReleaseThreads[0] != me && t12.Outcome == TakeOutcome.Committed);
        var r12b = new MachineRig(Path.Combine(scratch, "f12b")) { ReleaseGate = Gate() };
        r12b.M.Press(r12b.PageA).Sync(); r12b.WaitPhase(TakePhase.Recording);
        var t12b = r12b.M.Current!;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stopTask = r12b.M.Press(r12b.PageA);
        bool returned = sw.ElapsedMilliseconds < 1000;
        Thread.Sleep(150);
        bool heldWhileBlocked = !stopTask.IsCompleted && r12b.M.Phase == TakePhase.Stopping;
        r12b.FreeAll();
        stopTask.Sync(); r12b.WaitWorkers();
        check("F12: a release that blocks (MediaCapture.Dispose never returning) does NOT block the caller of Stop (it returned at once); the take is decided when the release returns (PARKED: a watchdog for a stop that never returns in a live session is a new design choice)",
              returned && heldWhileBlocked && t12b.Outcome == TakeOutcome.Committed && t12b.Applications == 1);

        // F13: a worker that was abandoned at a shutdown and returns late touches nothing of a newer take, and writes no line about it
        var r13 = new MachineRig(Path.Combine(scratch, "f13"));
        r13.GiveGoodRecording(r13.PageA);
        r13.M.Press(r13.PageA).Sync(); r13.WaitPhase(TakePhase.Recording);
        var old13 = r13.M.Current!;
        var oldStopGate = Gate();
        r13.StopGate = oldStopGate; r13.FinishThrows = true;
        r13.M.StopForShutdown(StopReason.WindowClose, 250);               // the stop hangs: left for the next launch
        r13.StopGate = null;
        r13.M.Press(r13.PageB).Sync(); r13.WaitPhase(TakePhase.Recording); // a NEWER take (the process survived the end of the session)
        var new13 = r13.M.Current!;
        int notes0 = r13.NoteCount, changed0 = r13.ChangedCalls, views13 = r13.ViewCount, keptOff0 = r13.KeptOff.Count;
        oldStopGate.TrySetResult();                                       // the old worker goes on: its finish FAILS, late
        MachineRig.Until(() => Volatile.Read(ref r13.ReleaseCalls) >= 1);
        r13.FinishThrows = false;
        Thread.Sleep(100);
        check("F13 (K59/K62/K74): the late-returning old worker decides nothing, logs nothing and renders nothing, and the newer take goes on recording undisturbed",
              r13.M.Current == new13 && r13.M.Phase == TakePhase.Recording && new13.Applications == 0 && old13.Applications == 0 && r13.NoteCount == notes0 &&
              r13.ChangedCalls == changed0 && r13.ViewCount == views13 && r13.KeptOff.Count == keptOff0 && r13.Ui.ButtonOn && r13.PageB.AudioFile == null);
        r13.Cleanup();

        // F13 (the log line): a take kept off at an ordinary stop logs ITS OWN stop's problem
        var r13b = new MachineRig(Path.Combine(scratch, "f13b"));
        r13b.GiveGoodRecording(r13b.PageA);
        r13b.FinishThrows = true;
        var tk = r13b.RecordAndStop(r13b.PageA);
        check("F13: the kept-off line in crash.log carries the problem of the take's own stop",
              tk.Outcome == TakeOutcome.KeptOff && r13b.NoteContains("finishing the file: InvalidOperationException: " + RecorderRig.DeadCapture) && r13b.NoteContains(Path.GetFileName(tk.Path)));

        // the ONE Render: what the screen shows through a whole take
        var rr = new MachineRig(Path.Combine(scratch, "render"));
        rr.M.Press(rr.PageA).Sync(); rr.WaitPhase(TakePhase.Recording);
        var tr = rr.M.Current!;
        rr.M.Press(rr.PageA).Sync();
        rr.WaitWorkers();
        string seq;
        lock (rr.Views) seq = string.Join(" > ", rr.Views.Select(v => $"{v.Phase}:{(v.ButtonOn ? "on" : "off")}/{(v.DotRecording ? "dot" : "-")}/{(v.LiveTicks != null ? "tick" : "-")}"));
        check("Render: a whole take shows exactly Starting (button on) > Recording (button on, dot, the live ink tick) > Stopping (button off, dot and tick still on) > Idle (everything off), one render per transition",
              seq == "Starting:on/-/- > Recording:on/dot/tick > Stopping:off/dot/tick > Idle:off/-/-", seq);
        check("Render: the live tick is the take's own start tick", rr.Views.Count == 4 && rr.Views[1].LiveTicks == tr.StartTicks && rr.Views[2].LiveTicks == tr.StartTicks && tr.StartTicks != 0);

        // F8 (this audit) and the second audit's F6: a playback continuation that lands late can never overwrite a newer take's tick
        var live = new TakeView(TakePhase.Recording, true, true, 424242L, TimeSpan.FromSeconds(3), null, 0);
        var idle = new TakeView(TakePhase.Idle, false, false, null, TimeSpan.Zero, null, 0);
        check("F8 / second audit F6: the ink tick the surface shows is the LIVE take's while a take runs and the page's recording's otherwise - a late playback continuation (it only sets the page's tick) cannot win",
              live.SurfaceTicks(99L) == 424242L && live.SurfaceTicks(null) == 424242L && idle.SurfaceTicks(99L) == 99L && idle.SurfaceTicks(null) == null);

        // second audit F8: a timer tick queued before the stop renders nothing once the take is not recording any more
        var rt = new MachineRig(Path.Combine(scratch, "tick"));
        rt.M.Press(rt.PageA).Sync(); rt.WaitPhase(TakePhase.Recording);
        int v0 = rt.ViewCount;
        rt.M.OnTick();
        bool ticksWhileRecording = rt.ViewCount == v0 + 1 && rt.Ui.Phase == TakePhase.Recording;
        rt.M.Press(rt.PageA).Sync(); rt.WaitWorkers();
        int v1 = rt.ViewCount;
        rt.M.OnTick(); rt.M.OnTick();
        check("second audit F8: a tick renders the elapsed time while a take records and NEVER afterwards (a tick queued before the stop cannot put a stale time on screen)",
              ticksWhileRecording && rt.ViewCount == v1 && rt.Ui.Phase == TakePhase.Idle && rt.Ui.Elapsed == TimeSpan.Zero);

        // stop-for-delete (the machine's half of OWNER RULING 2026-11-10 item 1)
        var rd = new MachineRig(Path.Combine(scratch, "delete"));
        rd.M.Press(rd.PageA).Sync(); rd.WaitPhase(TakePhase.Recording);
        var td = rd.M.Current!;
        bool other = rd.M.StopForDeleteAsync(p => ReferenceEquals(p, rd.PageB), 2000).Sync();
        check("delete while recording: deleting ANOTHER page does not touch the take", other && td.Reason == null && rd.M.Phase == TakePhase.Recording && Volatile.Read(ref rd.StopCalls) == 0);
        bool mine = rd.M.StopForDeleteAsync(p => ReferenceEquals(p, rd.PageA), 5000).Sync();
        check("delete while recording: deleting the take's page (or its section or notebook) stops the take FIRST and returns only once it is decided and linked",
              mine && td.Decided && td.Outcome == TakeOutcome.Committed && rd.PageA.AudioFile == td.Path && td.Reason == StopReason.PageDelete && td.Applications == 1);
        bool none = rd.M.StopForDeleteAsync(p => true, 100).Sync();
        check("delete with nothing recording goes straight on", none);
        var rh = new MachineRig(Path.Combine(scratch, "delete-hung")) { StopGate = Gate() };
        rh.M.Press(rh.PageA).Sync(); rh.WaitPhase(TakePhase.Recording);
        bool timedOut = !rh.M.StopForDeleteAsync(p => true, 300).Sync();
        check("delete while the stop hangs: the wait is bounded and says NO (the window then moves nothing to the trash)", timedOut && rh.M.Phase == TakePhase.Stopping);
        rh.FreeAll(); rh.M.Current?.Decision.Sync(); rh.WaitWorkers();
    }
}
