// Round 10 (the round 9 review, rv9\verdict.md: MINOR 1, 3, 5, 6, 7 and the owner's rulings of 2026-11-19). All driven through the real TakeMachine and
// the real library model (see MachineRig for what is faked).
//   OverlapDeletes - MINOR 5 / rm12, rm13, MINOR 6 / rm14: two deletes at once; a press on a page of a delete still under way begins nothing, says
//                    the busy line and renders, also when the delete's page test throws
//   SecondLook     - MINOR 7: a take that began on a page that is moved into the delete during the stop is stopped and decided before the move
//   PlayerReopen   - MINOR 1: a page-switch stop whose page the user came back to reopens the player once the take is decided
//   ItemScopes     - MINOR 3 and the locked-notebook ruling: the pages a delete moves and the notebook that holds an item NOW, on real model objects
using Quill.Models;
using Quill.Services;

namespace Quill.Tools;

internal static partial class MachineChecks
{
    /// <summary>Round 9 review MINOR 5 (rm12), MINOR 6 (rm14), rm13 and OWNER RULING 2026-11-19: a Record press on a page whose delete is under way.</summary>
    public static void OverlapDeletes(string scratch, CheckFn check)
    {
        // delete A (page A, its take decided) is still inside its callback while delete B (page B) runs and finishes first
        var r = new MachineRig(Path.Combine(scratch, "r10-overlap"));
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var tA = r.M.Current!;
        using var inA = new ManualResetEventSlim(false);
        using var relA = new ManualResetEventSlim(false);
        var runA = Task.Run(() => r.M.RunDeleteAsync(p => ReferenceEquals(p, r.PageA), 5000, () => { inA.Set(); relA.Wait(8000); return true; }));
        bool aInside = inA.Wait(5000);
        bool aDecided = tA.Decided && tA.Outcome == TakeOutcome.Committed && r.PageA.AudioFile == tA.Path;
        int bCalls = 0;
        var outB = r.M.RunDeleteAsync(p => ReferenceEquals(p, r.PageB), 2000, () => { bCalls++; return true; }).Sync();
        bool aStillPending = r.M.DeletePending;
        int startsBefore = Volatile.Read(ref r.StartCalls), serialBefore = r.Ui.StatusSerial, viewsBefore = r.ViewCount;
        var pressA = r.M.Press(r.PageA);
        bool pressReturned = pressA.Wait(3000);
        check("overlapping deletes (round 9 review MINOR 5, rm12): while delete A is still inside its callback, delete B finishing first does NOT release A - a Record press on A's page begins nothing (no take, no platform start)",
              aInside && aDecided && outB == DeleteRun.Deleted && bCalls == 1 && aStillPending && pressReturned && Volatile.Read(ref r.StartCalls) == startsBefore && r.M.Current == null && r.M.Phase == TakePhase.Idle,
              $"A inside {aInside}, A decided {aDecided}, B {outB}, A still pending {aStillPending}, starts {startsBefore}->{r.StartCalls}, phase {r.M.Phase}");
        check("overlapping deletes (OWNER RULING 2026-11-19; MINOR 6, rm14): that refused press says the busy line, once, and RENDERS (the button and the dot are written off, so the Record toggle pops back up)",
              pressReturned && r.Ui.Status == TakeMachine.BusyStatus && r.Ui.StatusSerial == serialBefore + 1 && r.ViewCount >= viewsBefore + 1 && !r.Ui.ButtonOn && !r.Ui.DotRecording,
              $"status {r.Ui.Status}, serial {serialBefore}->{r.Ui.StatusSerial}, renders {viewsBefore}->{r.ViewCount}, button {r.Ui.ButtonOn}");
        if (r.M.Current != null) { r.M.Press(r.PageA).Wait(3000); r.M.Current?.Decision.Wait(3000); r.WaitWorkers(); }   // (only when the check above is red: a take that began on A's page is ended)
        var pressB2 = r.M.Press(r.PageB);
        bool bUp = pressB2.Wait(3000) && MachineRig.Until(() => r.M.Phase == TakePhase.Recording, 3000);
        var tB = r.M.Current;
        check("overlapping deletes: the page of the delete that FINISHED is free again - a Record press on it begins its take while A is still pending", bUp && tB != null && tB.Page == r.PageB && r.M.DeletePending);
        if (tB != null) { r.M.Press(r.PageB).Wait(3000); tB.Decision.Wait(3000); r.WaitWorkers(); }
        relA.Set();
        var outA = runA.Sync();
        bool pendingGone = !r.M.DeletePending;
        r.M.Press(r.PageA).Sync();
        bool aAgain = MachineRig.Until(() => r.M.Phase == TakePhase.Recording, 3000);
        check("overlapping deletes: when A has returned nothing is pending any more and a Record press on A's page begins a take again",
              outA == DeleteRun.Deleted && pendingGone && aAgain);
        r.Cleanup();

        // rm13: a delete whose page test throws counts as pending (it cannot say a page is NOT being moved)
        var rt = new MachineRig(Path.Combine(scratch, "r10-throw"));
        using var inT = new ManualResetEventSlim(false);
        using var relT = new ManualResetEventSlim(false);
        var runT = Task.Run(() => rt.M.RunDeleteAsync(p => throw new InvalidOperationException("the page test fails"), 2000, () => { inT.Set(); relT.Wait(8000); return true; }));
        bool tInside = inT.Wait(5000);
        var pressT = rt.M.Press(rt.PageC);
        bool pressTReturned = pressT.Wait(3000);
        check("a delete whose page test throws counts as pending (review rm13): a Record press begins nothing and says the busy line",
              tInside && pressTReturned && Volatile.Read(ref rt.StartCalls) == 0 && rt.M.Current == null && rt.Ui.Status == TakeMachine.BusyStatus,
              $"inside {tInside}, returned {pressTReturned}, starts {rt.StartCalls}, status {rt.Ui.Status}");
        relT.Set();
        runT.Sync();
        check("a delete whose page test throws: when it has returned nothing is pending any more", !rt.M.DeletePending);
    }

    /// <summary>Round 9 review MINOR 7: a take that began on a page that is moved into the delete while the first stop was running.</summary>
    public static void SecondLook(string scratch, CheckFn check)
    {
        var r = new MachineRig(Path.Combine(scratch, "r10-second")) { FinishGate = Gate() };
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var tA = r.M.Current!;
        var gateA = r.FinishGate!;
        var moved = new HashSet<NotePage> { r.PageA };          // the pages the delete moves (read and written under the machine's lock only)
        RecordingTake? tX = null; bool hooked = false;
        r.OnDecided = t =>
        {
            if (hooked || !ReferenceEquals(t, tA)) return;
            hooked = true;
            r.FinishGate = null;                                 // the new take's finish is not held
            r.M.Press(r.PageB);                                  // the user starts a take on page B, which is not one of the pages yet...
            tX = r.M.Current;
            moved.Add(r.PageB);                                  // ...and "Move to..." puts page B into the section that is being deleted
        };
        int calls = 0; bool xDecidedAtCall = false, xLinkedAtCall = false;
        var run = r.M.RunDeleteAsync(p => moved.Contains(p), 5000, () =>
        {
            calls++;
            xDecidedAtCall = tX != null && tX.Decided;
            xLinkedAtCall = tX != null && r.PageB.AudioFile == tX.Path;
            return true;
        });
        bool began = MachineRig.Until(() => Volatile.Read(ref r.FinishCalls) == 1, 5000);
        gateA.TrySetResult();
        var outcome = run.Sync(); r.WaitWorkers();
        r.Track();
        check("delete road, second look (round 9 review MINOR 7): a take that began on a page moved into the delete during the first stop is stopped and DECIDED (linked to its page) before the callback moves anything",
              began && hooked && tX != null && outcome == DeleteRun.Deleted && calls == 1 && xDecidedAtCall && xLinkedAtCall && tX.Reason == StopReason.PageDelete && tX.Outcome == TakeOutcome.Committed,
              $"began {began}, hooked {hooked}, {outcome}, calls {calls}, B's take decided at the call {xDecidedAtCall}, linked {xLinkedAtCall}, reason {tX?.Reason}");
        check("delete road, second look: nothing is left recording and nothing pending", r.M.Current == null && !r.M.DeletePending && r.M.Phase == TakePhase.Idle);

        // ...and when that second take is NOT decided in time, nothing is moved: the callback is never called
        var r2 = new MachineRig(Path.Combine(scratch, "r10-second-hung")) { FinishGate = Gate() };
        r2.M.Press(r2.PageA).Sync(); r2.WaitPhase(TakePhase.Recording);
        var tA2 = r2.M.Current!;
        var gateA2 = r2.FinishGate!;
        var moved2 = new HashSet<NotePage> { r2.PageA };
        TaskCompletionSource? gateX2 = null; bool hooked2 = false;
        r2.OnDecided = t =>
        {
            if (hooked2 || !ReferenceEquals(t, tA2)) return;
            hooked2 = true;
            gateX2 = Gate(); r2.FinishGate = gateX2;             // this take's finish hangs
            r2.M.Press(r2.PageB);
            moved2.Add(r2.PageB);
        };
        int calls2 = 0;
        var run2 = r2.M.RunDeleteAsync(p => moved2.Contains(p), 600, () => { calls2++; return true; });
        MachineRig.Until(() => Volatile.Read(ref r2.FinishCalls) == 1, 5000);
        gateA2.TrySetResult();
        var out2 = run2.Sync();
        gateX2?.TrySetResult(); r2.WaitWorkers();
        check("delete road, second look: a take that began on a moved page and is not decided in time (its finish hangs) refuses the delete - the callback is NEVER called",
              hooked2 && out2 == DeleteRun.StopUndecided && calls2 == 0, $"hooked {hooked2}, {out2}, calls {calls2}");
    }

    /// <summary>Round 9 review MINOR 1: record on P, click Q, click P again before the stop finishes.</summary>
    public static void PlayerReopen(string scratch, CheckFn check)
    {
        var r = new MachineRig(Path.Combine(scratch, "r10-reopen")) { FinishGate = Gate() };
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var t = r.M.Current!;
        var leave = r.M.PageVisit(r.PageB);                      // click page Q: the page-switch stop starts
        bool stopping = MachineRig.Until(() => Volatile.Read(ref r.FinishCalls) == 1, 5000);
        var back = r.M.PageVisit(r.PageA);                       // click page P again before the stop is decided: asks nothing
        bool leavesTake = r.M.VisitLeavesTake(r.PageA);
        r.FinishGate!.TrySetResult();
        bool decidedInTime = leave != null && leave.Wait(5000);
        r.WaitWorkers();
        // the take's Decision completes just BEFORE the machine tells the host (both inside its lock): wait for the host's callback
        MachineRig.Until(() => { lock (r.DecidedCallbacks) return r.DecidedCallbacks.Contains(t); }, 5000);
        RecordingTake? last; lock (r.DecidedCallbacks) last = r.DecidedCallbacks.LastOrDefault();
        check("player reopen (round 9 review MINOR 1): record on P, click Q, click P before the stop has finished - the return asks nothing, the take is decided by the page-switch stop and linked to P, and the window is told to reopen P's player",
              stopping && leave != null && back == null && leavesTake && decidedInTime && ReferenceEquals(last, t) && t.Reason == StopReason.PageSwitch && t.Outcome == TakeOutcome.Committed &&
              r.PageA.AudioFile == t.Path && TakeMachine.ReopensPlayerAfter(t.Reason, t.Page, r.PageA),
              $"stopping {stopping}, back {(back == null ? "null" : "a stop")}, decided {decidedInTime}, reason {t.Reason}, outcome {t.Outcome}");
        check("player reopen: the same page-switch stop with the user on ANOTHER page (the ordinary click on Q) does not reopen anything - that page's own tail does the player work",
              !TakeMachine.ReopensPlayerAfter(t.Reason, t.Page, r.PageB) && !TakeMachine.ReopensPlayerAfter(t.Reason, t.Page, null));
        var nA = new NotePage(); var nB = new NotePage();
        check("player reopen: by reason, for the take's own page - the Record button, the lost microphone and a page switch reopen it; a delete, a close and a session end do not; nothing when no page is shown or the take has no reason",
              TakeMachine.ReopensPlayerAfter(StopReason.Button, nA, nA) && TakeMachine.ReopensPlayerAfter(StopReason.MicLost, nA, nA) && TakeMachine.ReopensPlayerAfter(StopReason.PageSwitch, nA, nA) &&
              !TakeMachine.ReopensPlayerAfter(StopReason.PageDelete, nA, nA) && !TakeMachine.ReopensPlayerAfter(StopReason.WindowClose, nA, nA) && !TakeMachine.ReopensPlayerAfter(StopReason.SessionEnd, nA, nA) &&
              !TakeMachine.ReopensPlayerAfter(null, nA, nA) && !TakeMachine.ReopensPlayerAfter(StopReason.Button, nA, null) && !TakeMachine.ReopensPlayerAfter(StopReason.Button, nA, nB));
    }

    /// <summary>Round 9 review MINOR 3 and OWNER RULING 2026-11-19 (locked notebooks, "ask everywhere"): what a delete moves and which notebook holds an item NOW.</summary>
    public static void ItemScopes(string scratch, CheckFn check)
    {
        var p1 = new NotePage { Name = "P1" }; var p2 = new NotePage { Name = "P2" }; var p3 = new NotePage { Name = "P3" }; var p4 = new NotePage { Name = "P4" };
        var s1 = new Section { Name = "S1" }; s1.Pages.Add(p1); s1.Pages.Add(p2);
        var s2 = new Section { Name = "S2" }; s2.Pages.Add(p3);
        var n1 = new Notebook { Name = "N1", PasswordHash = "locked" }; n1.Sections.Add(s1); n1.Sections.Add(s2);
        var s3 = new Section { Name = "S3" }; s3.Pages.Add(p4);
        var n2 = new Notebook { Name = "N2" }; n2.Sections.Add(s3);
        var lib = new Library(); lib.Notebooks.Add(n1); lib.Notebooks.Add(n2);

        var wn = ItemScope.Within(n1); var ws = ItemScope.Within(s1); var wp = ItemScope.Within(p1);
        check("item scope (round 9 review MINOR 3): a notebook's delete moves every page of every section of that notebook and no other page",
              wn != null && wn(p1) && wn(p2) && wn(p3) && !wn(p4), "");
        check("item scope: a section's delete moves the pages of that section only",
              ws != null && ws(p1) && ws(p2) && !ws(p3) && !ws(p4));
        check("item scope: a page's delete moves that page only; anything that is not a notebook, a section or a page moves nothing",
              wp != null && wp(p1) && !wp(p2) && !wp(p3) && ItemScope.Within("not an item") == null && ItemScope.Within(null!) == null);

        check("item scope (OWNER RULING 2026-11-19): the notebook that holds a notebook, a section or a page is found from the library - the locked one for its own sections and pages",
              ReferenceEquals(ItemScope.OwnerNow(lib, n1), n1) && ReferenceEquals(ItemScope.OwnerNow(lib, s2), n1) && ReferenceEquals(ItemScope.OwnerNow(lib, p3), n1) &&
              ReferenceEquals(ItemScope.OwnerNow(lib, p4), n2) && ReferenceEquals(ItemScope.OwnerNow(lib, s3), n2) &&
              ItemScope.OwnerNow(lib, p3)!.PasswordHash != null && ItemScope.OwnerNow(lib, p4)!.PasswordHash == null);
        s1.Pages.Remove(p1); s3.Pages.Add(p1);                   // a stale card: the page is not where the card says
        check("item scope: the owner is looked up where the item is NOW (a page moved to another notebook belongs to that notebook; an item already in the trash or not in the library has none)",
              ReferenceEquals(ItemScope.OwnerNow(lib, p1), n2) && ReferenceEquals(ItemScope.OwnerNow(lib, p2), n1));
        lib.Notebooks.Remove(n2);
        check("item scope: a notebook that has left the library, and what was in it, have no owner; an unknown object has none",
              ItemScope.OwnerNow(lib, n2) == null && ItemScope.OwnerNow(lib, s3) == null && ItemScope.OwnerNow(lib, p4) == null && ItemScope.OwnerNow(lib, "x") == null);

        // the machine with the real scopes: a take on a page of the notebook is stopped, a take on a page outside it is not
        var r = new MachineRig(Path.Combine(scratch, "r10-scope"));
        var nb = r.Lib.Notebooks[0];
        r.M.Press(r.PageA).Sync(); r.WaitPhase(TakePhase.Recording);
        var t = r.M.Current!;
        var outOther = r.M.RunDeleteAsync(ItemScope.Within(r.PageB)!, 2000, () => true).Sync();
        bool untouched = t.Reason == null && r.M.Phase == TakePhase.Recording;
        int calls = 0; bool decidedAtCall = false;
        var outNb = r.M.RunDeleteAsync(ItemScope.Within(nb)!, 5000, () => { calls++; decidedAtCall = t.Decided && r.PageA.AudioFile == t.Path; return true; }).Sync();
        r.WaitWorkers();
        check("item scope on the road: deleting another page leaves the take alone; deleting the notebook that holds its page stops it, links it, and only then calls the move",
              outOther == DeleteRun.Deleted && untouched && outNb == DeleteRun.Deleted && calls == 1 && decidedAtCall && t.Reason == StopReason.PageDelete && t.Outcome == TakeOutcome.Committed,
              $"other {outOther}, untouched {untouched}, notebook {outNb}, calls {calls}, decided at the call {decidedAtCall}, reason {t.Reason}");
    }
}
