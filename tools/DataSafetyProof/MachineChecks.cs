// Round 8 (OWNER RULING 2026-11-10: ONE per-take state machine). The checks that drive the real TakeMachine through MachineRig:
//   Table      - the TABLE-DRIVEN transition test: every phase x every event of the audit's event list that is reachable headless.
//   Findings   - each audit finding's own headless check (the audits sketch them), the owner rulings of 2026-11-10 and 2026-11-11.
// A check here fails the section it is in; a section that throws is a red section (Program.Run), a hang is a TimeoutException (TaskSync).
using Quill.Models;
using Quill.Services;

namespace Quill.Tools;

internal delegate void CheckFn(string label, bool ok, string detail = "");

internal static partial class MachineChecks
{
    public static readonly string[] Phases = { "Idle", "Starting", "Recording", "Stopping", "Decided" };

    /// <summary>The events of the audit's list that can be driven headless. Press = the Record/Stop button pressed once; Press3 = three presses in a row
    /// (Record-Record-Record when idle); ExportPress = a Record press while an export holds the programmatic-visit scope; PageSwitch = a USER page switch to ANOTHER page; SamePageVisit = (round 9, review R1) a "switch" to the page the take is ON (gallery Continue, the page's own chip, a tree click on the current page);
    /// PageDelete = deleting or trashing the page (its stop); StopAgain = a second and a third stop request from other entry points; Close = the window
    /// closing, the step it waits for takes a moment; SessionEnd = the same for a Windows session end; CloseHung = a close whose bound runs out because
    /// the platform step never returns; MicLost = the microphone lost; ExportVisit = an export walking N pages (a scope, then page visits); StartFails =
    /// the platform start throws; StopFailsGood / StopFailsBare = the platform finish throws, on a page that already has a good recording / on a page that has none; StopThrows = the platform StopAsync itself throws (the finish is then never attempted); ReleaseThrows = disposing the capture throws after a good finish.</summary>
    public static readonly string[] Events =
        { "Press", "Press3", "ExportPress", "PageSwitch", "SamePageVisit", "PageDelete", "StopAgain", "Close", "SessionEnd", "CloseHung", "MicLost", "ExportVisit", "StartFails", "StopFailsGood", "StopFailsBare", "StopThrows", "ReleaseThrows" };

    private static string E(string next, string btnNext = "off", string busy = "no", string renders = "+", string final = "Idle", int stops = 1, int rel = 1,
                            string outc = "Committed", string link = "yes", string applied = "1", int kept = 0, string btn = "off", string dot = "off", int starts = 1,
                            string file = "audio") =>
        $"next={next} btn@next={btnNext} busy={busy} renders={renders} final={final} stops={stops} rel={rel} out={outc} link={link} applied={applied} kept={kept} btn={btn} dot={dot} starts={starts} file={file}";

    private const string NoTake = "no take: nothing to stop";

    /// <summary>The expected result of a cell, or (null, reason) when the pair cannot be reached.</summary>
    private static (string? Expect, string? NotReachable) Expect(string phase, string ev)
    {
        string none = E("Idle", renders: "0", final: "Idle", stops: 0, rel: 0, outc: "-", link: "-", applied: "-", starts: 0, file: "-");
        string nothingHappens(string next, string btn, string file) => E(next, btnNext: btn, renders: "0", final: next == "Starting" || next == "Recording" ? "Recording" : "Idle",
                                                                      stops: 0, rel: 0, outc: "Pending", link: "no", applied: "0", btn: "on", dot: "on", file: file);
        switch (phase)
        {
            case "Idle":
                switch (ev)
                {
                    case "Press": return (E("Starting", btnNext: "on", final: "Recording", stops: 0, rel: 0, outc: "Pending", link: "no", applied: "0", btn: "on", dot: "on", file: "empty"), null);
                    case "Press3": return (E("Starting", btnNext: "off", busy: "yes"), null);
                    case "ExportPress": return (E("Idle", renders: "+", final: "Idle", stops: 0, rel: 0, outc: "-", link: "-", applied: "-", starts: 0, file: "-"), null);
                    case "StartFails": case "StopFailsGood": case "StopFailsBare": case "StopThrows": case "ReleaseThrows": return (null, NoTake);
                    default: return (none, null);
                }
            case "Starting":
                switch (ev)
                {
                    case "Press": case "ExportPress": case "PageSwitch": case "PageDelete": case "StopAgain": return (E("Starting", btnNext: "off"), null);
                    case "Press3": return (E("Starting", btnNext: "off", busy: "yes"), null);
                    case "Close": case "SessionEnd": return (E("Idle", btnNext: "off"), null);
                    // round 9 (review m3): when the row's gates open, the start that the close gave up on lands - the device is stopped and released at once (one stop, one release), the take stays kept off, its file holds what was caught
                    case "CloseHung": return (E("Idle", btnNext: "off", outc: "KeptOff", link: "no", applied: "0", kept: 1), null);
                    case "MicLost": case "ExportVisit": case "SamePageVisit": return (nothingHappens("Starting", "on", "empty"), null);
                    case "StartFails": return (E("Idle", btnNext: "off", stops: 0, rel: 0, outc: "StartFailed", link: "no", applied: "0", file: "gone"), null);
                    default: return (null, "the platform stop (and so its failure) cannot happen before the take is recording");
                }
            case "Recording":
                switch (ev)
                {
                    case "Press": case "ExportPress": case "PageSwitch": case "PageDelete": case "StopAgain": case "MicLost": case "StopFailsBare": case "ReleaseThrows": return (E("Stopping", btnNext: "off"), null);
                    case "Press3": return (E("Stopping", btnNext: "off", busy: "yes"), null);
                    case "Close": case "SessionEnd": return (E("Idle", btnNext: "off"), null);
                    case "CloseHung": return (E("Idle", btnNext: "off", outc: "Left", link: "no", applied: "0"), null);
                    case "ExportVisit": case "SamePageVisit": return (nothingHappens("Recording", "on", "empty"), null);
                    case "StopFailsGood": return (E("Stopping", btnNext: "off", outc: "KeptOff", link: "no", applied: "1", kept: 1), null);
                    case "StopThrows": return (E("Stopping", btnNext: "off", outc: "Discarded", link: "no", applied: "1", file: "gone"), null);
                    default: return (null, "the start is over: it cannot fail now");
                }
            case "Stopping":
                switch (ev)
                {
                    case "Press": case "ExportPress": return (E("Stopping", btnNext: "off", busy: "yes"), null);
                    case "Press3": return (E("Stopping", btnNext: "off", busy: "yes"), null);
                    case "PageSwitch": case "SamePageVisit": case "PageDelete": case "StopAgain": case "MicLost": case "ExportVisit": return (E("Stopping", btnNext: "off", renders: "0"), null);
                    case "Close": case "SessionEnd": return (E("Idle", btnNext: "off"), null);
                    case "CloseHung": return (E("Idle", btnNext: "off", outc: "Left", link: "no", applied: "0"), null);
                    default: return (null, "the stop that is running already has its outcome set (the Recording row drives its failure)");
                }
            case "Decided":
                string decided(string next = "Idle", string renders = "0", string final = "Idle", int stops = 1, int rel = 1, string busy = "no", int starts = 1, string btnNext = "off",
                               string btn = "off", string dot = "off") =>
                    E(next, btnNext: btnNext, busy: busy, renders: renders, final: final, stops: stops, rel: rel, outc: "KeptOff", link: "no", applied: "1", kept: 1, btn: btn, dot: dot, starts: starts, file: "audio");
                switch (ev)
                {
                    case "Press": return (decided("Starting", "+", "Recording", btnNext: "on", btn: "on", dot: "on", starts: 2), null);
                    case "Press3": return (decided("Starting", "+", "Idle", stops: 2, rel: 2, busy: "yes", starts: 2), null);
                    case "ExportPress": return (decided(renders: "+"), null);
                    case "StartFails": case "StopFailsGood": case "StopFailsBare": case "StopThrows": case "ReleaseThrows": return (null, "the decided take has nothing left that can fail");
                    default: return (decided(), null);
                }
        }
        return (null, "?");
    }

    private sealed class Run
    {
        public MachineRig R = null!;
        public RecordingTake? Subject;
        public Task? StartTask;
    }

    private static Run Setup(string phase, string ev, string dir)
    {
        var run = new Run { R = new MachineRig(dir) };
        var r = run.R;
        switch (phase)
        {
            case "Idle":
                r.StartGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);   // held: the start is observable as Starting
                break;
            case "Starting":
                r.StartGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                run.StartTask = r.M.Press(r.PageA);
                run.Subject = r.M.Current;
                r.WaitPhase(TakePhase.Starting);
                break;
            case "Recording":
                r.M.Press(r.PageA).Sync();
                r.WaitPhase(TakePhase.Recording);
                run.Subject = r.M.Current;
                break;
            case "Stopping":
                r.StopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                r.M.Press(r.PageA).Sync();
                r.WaitPhase(TakePhase.Recording);
                run.Subject = r.M.Current;
                r.M.Press(r.PageA);
                r.WaitPhase(TakePhase.Stopping);
                if (!MachineRig.Until(() => Volatile.Read(ref r.StopCalls) == 1)) throw new TimeoutException("the platform stop did not begin");
                break;
            case "Decided":
                r.GiveGoodRecording(r.PageA);
                r.FinishThrows = true;
                run.Subject = r.RecordAndStop(r.PageA);
                r.FinishThrows = false;
                r.StartGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);   // held: a new start is observable as Starting
                break;
        }
        r.Track();
        return run;
    }

    private static string Observe(string phase, string ev, Run run)
    {
        var r = run.R;
        int views0 = r.ViewCount;
        Task? pending = null;
        IDisposable? scope = null;
        string next, btnNext, busy;
        try
        {
            switch (ev)
            {
                case "Press": pending = r.M.Press(r.PageA); break;
                case "Press3": for (int i = 0; i < 3; i++) pending = r.M.Press(r.PageA); break;
                case "ExportPress": scope = r.M.BeginProgrammaticVisits(); pending = r.M.Press(r.PageA); break;
                case "PageSwitch": pending = r.M.PageVisit(r.PageB); break;
                case "SamePageVisit": pending = r.M.PageVisit(r.PageA); break;
                case "PageDelete": pending = r.M.RequestStop(StopReason.PageDelete); break;
                case "StopAgain":
                    pending = r.M.RequestStop(StopReason.Button);
                    r.M.RequestStop(StopReason.PageSwitch);
                    r.M.RequestStop(StopReason.WindowClose);
                    break;
                case "Close":
                case "SessionEnd":
                    {
                        var free = phase is "Starting" or "Stopping" ? r.FreeAfter(80) : null;
                        r.M.StopForShutdown(ev == "Close" ? StopReason.WindowClose : StopReason.SessionEnd, 2000);
                        free?.Wait();
                        break;
                    }
                case "CloseHung":
                    if (phase == "Recording") r.StopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    r.M.StopForShutdown(StopReason.WindowClose, 300);
                    break;
                case "MicLost": r.Rec.RaiseDeviceLostForTest("the microphone was unplugged"); break;
                case "ExportVisit":
                    scope = r.M.BeginProgrammaticVisits();
                    foreach (var visited in new[] { r.PageB, r.PageA, r.PageC }) pending = r.M.PageVisit(visited);
                    break;
                case "StartFails":
                    r.StartFails = new InvalidOperationException("no microphone");
                    r.HeaderBytesOnFail = 32;
                    r.StartGate!.TrySetResult(true);
                    run.StartTask!.Sync();
                    break;
                case "StopFailsGood":
                    r.GiveGoodRecording(r.PageA);
                    r.FinishThrows = true;
                    pending = r.M.Press(r.PageA);
                    break;
                case "StopFailsBare":
                    r.FinishThrows = true;
                    pending = r.M.Press(r.PageA);
                    break;
                case "StopThrows":
                    r.StopThrows = true;
                    pending = r.M.Press(r.PageA);
                    break;
                case "ReleaseThrows":
                    r.ReleaseThrows = true;
                    pending = r.M.Press(r.PageA);
                    break;
                default: throw new InvalidOperationException("event " + ev);
            }
            r.Track();
            next = r.M.Phase.ToString();
            var ui = r.Ui;
            btnNext = ui.ButtonOn ? "on" : "off";
            busy = ui.Status == TakeMachine.BusyStatus ? "yes" : "no";
            int delta = r.ViewCount - views0;
            string renders = delta == 0 ? "0" : "+";

            // settle: every gate opens, every started stop is waited for
            r.FreeAll();
            r.Quiesce();
            r.WaitWorkers();
            scope?.Dispose(); scope = null;
            _ = pending;
            var subj = run.Subject ?? r.AllTakes.FirstOrDefault();
            string file = subj == null ? "-" : !File.Exists(subj.Path) ? "gone" : AudioRecorder.HasAudioContent(subj.Path) ? "audio" : "empty";
            string link = subj == null ? "-" : subj.Page.AudioFile == subj.Path ? "yes" : "no";
            var fin = r.Ui;
            return $"next={next} btn@next={btnNext} busy={busy} renders={renders} final={r.M.Phase} stops={Volatile.Read(ref r.StopCalls)} rel={Volatile.Read(ref r.ReleaseCalls)} " +
                   $"out={(subj == null ? "-" : subj.Outcome.ToString())} link={link} applied={(subj == null ? "-" : subj.Applications.ToString())} kept={r.KeptOff.Count} " +
                   $"btn={(fin.ButtonOn ? "on" : "off")} dot={(fin.DotRecording ? "on" : "off")} starts={Volatile.Read(ref r.StartCalls)} file={file}";
        }
        finally { scope?.Dispose(); }
    }

    /// <summary>The TABLE-DRIVEN transition test. Every cell builds the phase, applies the event, and compares the whole observation to the table.</summary>
    public static void Table(string scratch, CheckFn check, Action<string, string> note)
    {
        int cells = 0, na = 0, bad = 0;
        foreach (var phase in Phases)
        {
            foreach (var ev in Events)
            {
                var (expect, notReachable) = Expect(phase, ev);
                if (expect == null) { na++; continue; }
                string dir = Path.Combine(scratch, $"{phase}-{ev}");
                Run? run = null;
                string actual;
                try
                {
                    run = Setup(phase, ev, dir);
                    actual = Observe(phase, ev, run);
                }
                catch (Exception ex) { actual = "EXCEPTION " + ex.GetType().Name + ": " + ex.Message; }
                finally
                {
                    try { run?.R.Cleanup(); } catch { }
                    try { Directory.Delete(dir, true); } catch { }
                }
                cells++;
                bool ok = actual == expect;
                if (!ok) bad++;
                check($"transition table: [{phase}] x [{ev}] -> the next state, at most ONE platform stop, ONE decision with its own page and file, and what Render showed", ok,
                      ok ? "" : $"expected {{{expect}}} got {{{actual}}}");
            }
        }
        check($"transition table: {cells} reachable cells were driven ({na} cells are not reachable headless and are listed in the source with their reason), none was skipped by accident",
              cells + na == Phases.Length * Events.Length && cells >= 55, $"{cells} driven, {na} not reachable, {bad} red");
        note("transition table", $"{Phases.Length} phases x {Events.Length} events = {Phases.Length * Events.Length} cells; {cells} driven, {na} not reachable (each with its reason in MachineChecks.Expect)");
    }
}
