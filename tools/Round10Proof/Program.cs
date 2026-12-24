// CONCEPTS-REF 59.68 to 59.72 - SCREEN DEFECTS ROUNDS 10 AND 11, the decisions the models make, on the REAL models.
// See Round10Proof.csproj for what runs, what does not, and the list of negative controls.

using System.Globalization;
using System.Text.Json;
using Quill.Models;
using Quill.Services;
using QuillProof;

int fails = 0, checks = 0;
void Check(string name, bool ok, string detail = "")
{
    checks++;
    if (ok) return;
    fails++;
    Console.WriteLine($"  FAIL  {name}{(detail.Length > 0 ? "  :: " + detail : "")}");
}

// =====================================================================================================
// Part A - a cut deletes EXACTLY WHAT IT COPIED (the owner's ruling of 2026-10-19)
//
// MainWindow's Ctrl+X and the canvas menu's Cut copy the selection, capture WHAT they copied by identity
// (InkSurface.CaptureCutTarget, right after the copy took its clones), push the copy to the system
// clipboard - which can take up to about 600 ms when another program holds it - and, once it LANDED,
// delete (InkSurface.DeleteCutTarget). Before round 10 the deletion was DeleteSelection: whatever was
// selected WHEN IT RAN. The flow below is that sequence with a scripted push; the capture, the plan and
// the deletion are the SHIPPED CutTarget, the real RemoveMixedAction / RemoveShapesAction and the real
// UndoRedoManager, on a real NotePage. The surface's own live-selection bookkeeping is the one thing
// not run (InkSurface is Win2D): it is pinned in tools/PasteProof part D.
//
// ROUND 11 (59.72): the round 10 review found that "exactly what it copied" was false with an active shape AND a
// multi-selection both set (a table clicked, then "Select this row"): the copy cloned the row's cells, the cut
// captured the table. WHAT a copy holds is now ONE decision (CanvasSubject.Of) that the copy clones from
// (CanvasSubject.Copy) and the cut captures (CutTarget.Capture(subject)); A10b is corrected and A12 to A14 run the
// copy and the cut side by side over every selection state.
// =====================================================================================================
Console.WriteLine("Part A: a cut deletes exactly what it copied (round 10, 59.68; round 11, 59.72)");

PenStroke St(float x, bool locked = false)
{
    var s = new PenStroke { Color = "#1A1A1A", Locked = locked };
    s.Points.Add(new StrokePoint(x, 0, 0.5f));
    s.Points.Add(new StrokePoint(x + 10, 5, 0.5f));
    return s;
}
string Words(string w) => @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\f0\fs32 " + w + @"\par}";

(NotePage Page, PenStroke[] S, ShapeElement[] H, TextElement[] T) World()
{
    var page = new NotePage();
    var s = Enumerable.Range(0, 5).Select(i => St(i * 100)).ToArray();
    var h = new[]
    {
        new ShapeElement { Kind = ShapeKind.Rect, X = 0, Y = 200, W = 50, H = 50 },
        new ShapeElement { Kind = ShapeKind.Ellipse, X = 100, Y = 200, W = 50, H = 50 },
        new ShapeElement { Kind = ShapeKind.Image, X = 200, Y = 200, W = 50, H = 50 },
    };
    var t = new[]
    {
        new TextElement { Rtf = Words("one"), X = 0, Y = 400 },
        new TextElement { Rtf = Words("two"), X = 100, Y = 400 },
        new TextElement { Rtf = Words("three"), X = 200, Y = 400 },
    };
    page.Strokes.AddRange(s); page.Shapes.AddRange(h); page.Texts.AddRange(t);
    return (page, s, h, t);
}

CutTarget.CutPlan? PlanFor(CutTarget t, NotePage page)
{
#if NEGATIVE_CUTNOPAGE
    // the deletion does not ask whether a captured element is still on the page (its Undo then puts back
    // an element the user had already deleted)
    if (t.Active != null) return new CutTarget.CutPlan(new RemoveShapesAction(new List<(int, ShapeElement)> { (Math.Max(0, page.Shapes.IndexOf(t.Active)), t.Active) }),
        Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), t.Active);
    if (t.IsEmpty) return null;
    return new CutTarget.CutPlan(new RemoveMixedAction(t.Strokes.ToList(), t.Shapes.ToList(), t.Texts.ToList()), t.Strokes, t.Shapes, t.Texts, null);
#elif NEGATIVE_CUTIGNORELOCK
    // the padlock is not asked
    if (t.Active != null)
    {
        int idx = page.Shapes.IndexOf(t.Active);
        return idx < 0 ? null : new CutTarget.CutPlan(new RemoveShapesAction(new List<(int, ShapeElement)> { (idx, t.Active) }),
            Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), t.Active);
    }
    var ls = new HashSet<PenStroke>(page.Strokes); var lh = new HashSet<ShapeElement>(page.Shapes); var lt = new HashSet<TextElement>(page.Texts);
    var ss = t.Strokes.Where(ls.Contains).ToList(); var hh = t.Shapes.Where(lh.Contains).ToList(); var tt = t.Texts.Where(lt.Contains).ToList();
    return ss.Count + hh.Count + tt.Count == 0 ? null : new CutTarget.CutPlan(new RemoveMixedAction(ss, hh, tt), ss, hh, tt, null);
#elif NEGATIVE_CUTBYVALUE
    // elements that LOOK ALIKE (same pen, colour and points) are one element
    bool Alike(PenStroke a, PenStroke b) => a.Color == b.Color && a.Pen == b.Pen && a.Points.Count == b.Points.Count
        && a.Points.Zip(b.Points, (p, q) => p.X == q.X && p.Y == q.Y).All(x => x);
    var ss = page.Strokes.Where(p => t.Strokes.Any(c => Alike(c, p))).ToList();
    var lh = new HashSet<ShapeElement>(page.Shapes); var lt = new HashSet<TextElement>(page.Texts);
    var hh = t.Shapes.Where(lh.Contains).ToList(); var tt = t.Texts.Where(lt.Contains).ToList();
    if (t.Active != null) return t.Plan(page);
    return ss.Count + hh.Count + tt.Count == 0 ? null : new CutTarget.CutPlan(new RemoveMixedAction(ss, hh, tt), ss, hh, tt, null);
#else
    return t.Plan(page);
#endif
}

// ROUND 11 (59.72): the two sides of one cut, each from the ONE subject the surface's CopySelection made.
CanvasSubject SubjectOf(Sel s) => CanvasSubject.Of(s.S, s.H, s.T, s.Active);
// the copy side: what the canvas clipboard is filled with (CanvasSubject.Copy)
CanvasSubject.Held? CopySideOf(CanvasSubject subject, IReadOnlyList<TextElement>? pageTexts = null)
{
    var held = subject.Copy(pageTexts);
#if NEGATIVE_COPYDROPS
    // the review's mutant X9: the copy leaves its first stroke out (the cut still deletes it)
    if (held?.Strokes is { Count: > 0 }) held = held with { Strokes = held.Strokes.Skip(1).ToList() };
#endif
    return held;
}
// the cut side: what the cut captures at the key press
CutTarget CutSideOf(Sel s, CanvasSubject subject)
{
#if NEGATIVE_COPYACTIVEFIRST
    // round 10's capture: the Delete key's order - an active shape beats a multi-selection - while the copy above
    // took the multi-selection first
    if (s.Active != null)
        return CutTarget.Capture(CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), s.Active));
#endif
    return CutTarget.Capture(subject);
}

// the sequence of a cut: the key press (capture), the push, the window in which the user may change things,
// the push landing, the deletion. `window` changes the live selection and the page.
(CutResult Result, NotePage Page, UndoRedoManager Undo, CutTarget.CutPlan? Plan, Sel Live) RunCut(
    NotePage page, Sel selectedAtPress, Action<Sel, NotePage> window, PushOutcome outcome = PushOutcome.Landed)
{
    var undo = new UndoRedoManager();
    var live = selectedAtPress.Copy();
    var captured = CutSideOf(live, SubjectOf(live));    // the key press
    CutTarget.CutPlan? plan = null;
    var landing = new TaskCompletionSource<PushOutcome>();
    bool Delete()
    {
#if NEGATIVE_CUTCURRENT
        var target = CutTarget.Capture(live.S, live.H, live.T, live.Active);  // the old DeleteSelection: whatever is selected NOW
#else
        var target = captured;
#endif
        plan = PlanFor(target, page);
        if (plan != null) undo.Push(plan.Action, page);
        return plan != null;
    }
    var cut = ClipboardFlow.CutAsync(() => landing.Task, () => true, Delete);
    window(live, page);                                                         // the copy is still being written
    landing.SetResult(outcome);
    return (cut.GetAwaiter().GetResult(), page, undo, plan, live);
}
bool Same<T>(IEnumerable<T> a, params T[] b) => a.SequenceEqual(b);

{
    var (page, s, h, t) = World();
    var r = RunCut(page, new Sel(new[] { s[1], s[2] }, new[] { h[0] }, new[] { t[0] }, null), (_, _) => { });
    Check("A1 a selection that does not change: exactly the captured strokes, shape and text leave the page, as ONE history entry (RemoveMixedAction); the rest stays, in order",
          r.Result == CutResult.Cut && Same(page.Strokes, s[0], s[3], s[4]) && Same(page.Shapes, h[1], h[2]) && Same(page.Texts, t[1], t[2])
          && r.Undo.CanUndo && r.Undo.PeekUndo is RemoveMixedAction,
          $"{r.Result}: strokes {page.Strokes.Count}, shapes {page.Shapes.Count}, texts {page.Texts.Count}");
}
{
    var (page, s, h, t) = World();
    var r = RunCut(page, new Sel(new[] { s[1], s[2] }, new[] { h[0] }, Array.Empty<TextElement>(), null),
                   (live, _) => { live.S.Clear(); live.S.Add(s[3]); live.H.Clear(); live.H.Add(h[1]); });   // a click on another stroke and shape inside the window
    Check("A2 THE OWNER'S CASE: the selection changes while the copy is landing (another stroke and shape are selected) - the elements that were COPIED are deleted and the newly selected ones stay on the page",
          r.Result == CutResult.Cut && Same(page.Strokes, s[0], s[3], s[4]) && Same(page.Shapes, h[1], h[2]) && r.Plan != null && Same(r.Plan.Strokes, s[1], s[2]) && Same(r.Plan.Shapes, h[0]),
          $"strokes left {string.Join(",", page.Strokes.Select(p => (int)p.Points[0].X))}, shapes left {page.Shapes.Count}");
}
{
    var (page, s, h, t) = World();
    var r = RunCut(page, new Sel(new[] { s[1], s[2], s[3] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null),
                   (_, p) => p.Strokes.Remove(s[2]));      // one of them is deleted by hand while the copy lands
    bool afterCut = Same(page.Strokes, s[0], s[4]);
    r.Undo.Undo(page);
    bool afterUndo = page.Strokes.Count == 4 && page.Strokes.Contains(s[1]) && page.Strokes.Contains(s[3]) && !page.Strokes.Contains(s[2]);
    Check("A3 an element deleted by hand while the copy lands is simply not there to delete: the others go, and ONE Ctrl+Z puts back the two that were cut - not the one that was already gone",
          r.Result == CutResult.Cut && afterCut && afterUndo, $"after the cut {page.Strokes.Count}, after undo {page.Strokes.Count}");
}
{
    var (page, s, h, t) = World();
    var r = RunCut(page, new Sel(new[] { s[1] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), (_, p) => p.Strokes.Remove(s[1]));
    Check("A4 every captured element is gone by the time the copy lands: nothing is deleted, no history entry is made, and the cut says it removed NOTHING (NothingRemoved: the copy did land, so it is not NotCut, and it must not say 'Cut.' - round 11, 59.72)",
          r.Result == CutResult.NothingRemoved && r.Plan == null && !r.Undo.CanUndo && Same(page.Strokes, s[0], s[2], s[3], s[4]));
}
{
    var (page, s, h, t) = World();
    s[2].Locked = true;
    var r = RunCut(page, new Sel(new[] { s[1], s[2] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), (_, _) => { });
    Check("A5 a padlocked element in the cut: NOTHING is deleted and no history entry is made (the Delete key's rule: a lock that stops a drag but not a delete is not a lock), and the cut says it removed nothing instead of 'Cut.'",
          r.Plan == null && !r.Undo.CanUndo && page.Strokes.Count == 5 && r.Result == CutResult.NothingRemoved);
    var (page2, s2, h2, t2) = World();
    t2[1].Locked = true; h2[2].Locked = true;
    var r2 = RunCut(page2, new Sel(Array.Empty<PenStroke>(), new[] { h2[2] }, new[] { t2[0] }, null), (_, _) => { });
    var r3 = RunCut(page2, new Sel(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), new[] { t2[1] }, null), (_, _) => { });
    var r4 = RunCut(page2, new Sel(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), new[] { t2[2] }, null), (_, _) => { });
    Check("A5b a padlocked shape or text box refuses the same way, and an unlocked box beside it is cut on its own",
          r2.Plan == null && r3.Plan == null && r4.Plan != null && page2.Texts.Count == 2 && page2.Shapes.Count == 3);
}
{
    var (page, s, h, t) = World();
    var r = RunCut(page, new Sel(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), h[1]),
                   (live, _) => { live.Active = h[2]; live.S.Add(s[0]); });   // another shape becomes the active one
    bool gone = Same(page.Shapes, h[0], h[2]) && Same(page.Strokes, s) && r.Plan != null && r.Plan.Active == h[1];
    r.Undo.Undo(page);
    Check("A6 a single active shape (an image, a table, a drawn shape): the captured shape is deleted, the one selected meanwhile and the strokes stay, and Ctrl+Z puts it back at its place in the list",
          gone && Same(page.Shapes, h[0], h[1], h[2]) && r.Undo.PeekRedo is RemoveShapesAction);
}
{
    var (page, s, h, t) = World();
    h[1].Locked = true;
    var r = RunCut(page, new Sel(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), h[1]), (_, _) => { });
    Check("A5c a padlocked single active shape is not cut either: nothing is deleted and no history entry is made",
          r.Plan == null && !r.Undo.CanUndo && page.Shapes.Count == 3);
}
{
    var (page, s, h, t) = World();
    var twin = St(0); page.Strokes.Add(twin);       // looks exactly like s[0]
    var r = RunCut(page, new Sel(new[] { s[0] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), (_, _) => { });
    Check("A7 two strokes that look exactly alike are two elements: the copied one is deleted, its twin stays (identity, not likeness)",
          Same(page.Strokes, s[1], s[2], s[3], s[4], twin) && r.Plan != null && Same(r.Plan.Strokes, s[0]));
}
{
    var (page, s, h, t) = World();
    var failed = RunCut(page, new Sel(new[] { s[1] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), (_, _) => { }, PushOutcome.Failed);
    var superseded = RunCut(page, new Sel(new[] { s[1] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), (_, _) => { }, PushOutcome.Superseded);
    Check("A8 a copy that did not land (Failed) or was superseded deletes nothing at all, whatever was captured (the round 8 rule, still)",
          failed.Result == CutResult.NotCut && superseded.Result == CutResult.Superseded && page.Strokes.Count == 5 && !failed.Undo.CanUndo && !superseded.Undo.CanUndo);
}
{
    var (page, s, h, t) = World();
    var r = RunCut(page, new Sel(new[] { s[1] }, new[] { h[0] }, new[] { t[0] }, null), (_, _) => { });
    r.Undo.Undo(page);
    bool back = page.Strokes.Contains(s[1]) && page.Shapes.Contains(h[0]) && page.Texts.Contains(t[0]) && page.Strokes.Count == 5 && page.Shapes.Count == 3 && page.Texts.Count == 3;
    r.Undo.Redo(page);
    Check("A9 one Ctrl+Z restores exactly what was cut (a stroke, a shape and a text box in one step) and Ctrl+Y cuts it again",
          back && Same(page.Strokes, s[0], s[2], s[3], s[4]) && Same(page.Shapes, h[1], h[2]) && Same(page.Texts, t[1], t[2]));
}
{
    var (page, s, h, t) = World();
    var live = new Sel(new[] { s[1], s[2] }, new[] { h[0] }, new[] { t[0] }, null);
    var target = CutTarget.Capture(live.S, live.H, live.T, live.Active);
    live.S.Clear(); live.H.Clear(); live.T.Clear();      // the surface clears its selection lists when the user clicks elsewhere
    Check("A10 the capture is a SNAPSHOT: clearing or changing the live selection afterwards leaves the captured elements as they were (2 strokes, 1 shape, 1 text box)",
          target.Strokes.Count == 2 && target.Shapes.Count == 1 && target.Texts.Count == 1 && !target.IsEmpty && target.Plan(page) != null);
    var none = CutTarget.Capture(CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null));
    var both = CutTarget.Capture(CanvasSubject.Of(new[] { s[0] }, new[] { h[0] }, new[] { t[0] }, h[1]));
    var alone = CutTarget.Capture(CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), h[1]));
    Check("A10b (corrected in round 11, 59.72 - round 10 asserted the opposite) nothing selected is an empty target with no plan; a multi-selection is the subject whatever the active shape is, exactly as the COPY holds it (1 stroke, 1 shape, 1 text box, no active shape); an active shape is the subject only when nothing is multi-selected",
          none.IsEmpty && none.Plan(page) == null
          && both.Active == null && both.Strokes.Count == 1 && both.Shapes.Count == 1 && both.Texts.Count == 1 && Same(both.Shapes, h[0])
          && alone.Active == h[1] && alone.Strokes.Count == 0 && alone.Shapes.Count == 0 && alone.Texts.Count == 0);
}
{
    // the whole matrix: which of 5 strokes are captured x what happens to the page meanwhile x who is selected at landing
    int n = 0, bad = 0; string first = "";
    for (int cap = 1; cap < 32; cap++)
    for (int gone = 0; gone < 32; gone++)
    for (int sel = 0; sel < 4; sel++)
    {
        var (page, s, h, t) = World();
        var captured = Enumerable.Range(0, 5).Where(i => ((cap >> i) & 1) != 0).Select(i => s[i]).ToArray();
        var r = RunCut(page, new Sel(captured, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), (live, p) =>
        {
            for (int i = 0; i < 5; i++) if (((gone >> i) & 1) != 0) p.Strokes.Remove(s[i]);
            live.S.Clear();
            if (sel > 0) live.S.Add(s[sel]);
        });
        var expectLeft = Enumerable.Range(0, 5).Where(i => ((gone >> i) & 1) == 0 && ((cap >> i) & 1) == 0).Select(i => s[i]).ToArray();
        n++;
        if (!page.Strokes.SequenceEqual(expectLeft) && bad++ == 0)
            first = $"captured {Convert.ToString(cap, 2).PadLeft(5, '0')}, gone {Convert.ToString(gone, 2).PadLeft(5, '0')}, selected {sel}: {page.Strokes.Count} left, want {expectLeft.Length}";
    }
    Check($"A11 every set of captured strokes x every set deleted by hand meanwhile x any selection at landing ({n} runs): the strokes left are exactly those that were neither captured nor already gone - the selection at landing never decides what is deleted",
          bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
}

// ---- ROUND 11 (59.72): the copy and the cut hold the SAME elements, in every selection state ----
string Fp(object e) => e switch
{
    PenStroke s => $"S|{s.Color}|{s.Points[0].X}|{s.Points[0].Y}",
    ShapeElement h => $"H|{h.Kind}|{h.X}|{h.Y}|{h.W}|{h.H}",
    TextElement x => $"T|{x.X}|{x.Y}|{x.Rtf}",
    _ => "?",
};
List<string> HeldFps(CanvasSubject.Held? h) => h == null ? new()
    : (h.Strokes ?? new()).Select(Fp).Concat((h.Shapes ?? new()).Select(Fp)).Concat((h.Texts ?? new()).Select(Fp)).ToList();
List<string> PlanFps(CutTarget.CutPlan p)
{
    var l = p.Strokes.Select(Fp).Concat(p.Shapes.Select(Fp)).ToList();
    if (p.Active != null) l.Add(Fp(p.Active));
    l.AddRange(p.Texts.Select(Fp));
    return l;
}
// a page with 3 strokes, 2 loose shapes, a 2 x 2 table (the shape and its four cell boxes) and 2 loose text boxes;
// every element differs from every other in its position, so a fingerprint names exactly one of them
(NotePage Page, PenStroke[] S, ShapeElement[] H, ShapeElement Table, TextElement[] T, TextElement[] Cells) World2()
{
    var page = new NotePage();
    var s = Enumerable.Range(0, 3).Select(i => St(i * 100)).ToArray();
    var h = new[]
    {
        new ShapeElement { Kind = ShapeKind.Rect, X = 0, Y = 200, W = 50, H = 50 },
        new ShapeElement { Kind = ShapeKind.Ellipse, X = 100, Y = 200, W = 50, H = 50 },
    };
    var table = new ShapeElement { Kind = ShapeKind.Table, X = 300, Y = 200, W = 200, H = 100, TRows = 2, TCols = 2 };
    var t = new[]
    {
        new TextElement { Rtf = Words("one"), X = 0, Y = 400 },
        new TextElement { Rtf = Words("two"), X = 100, Y = 400 },
    };
    var cells = new[]
    {
        new TextElement { Rtf = Words("a"), X = 304, Y = 202, TableId = table.Id, TableRow = 0, TableCol = 0 },
        new TextElement { Rtf = Words("b"), X = 404, Y = 202, TableId = table.Id, TableRow = 0, TableCol = 1 },
        new TextElement { Rtf = Words("c"), X = 304, Y = 252, TableId = table.Id, TableRow = 1, TableCol = 0 },
        new TextElement { Rtf = Words("d"), X = 404, Y = 252, TableId = table.Id, TableRow = 1, TableCol = 1 },
    };
    page.Strokes.AddRange(s); page.Shapes.AddRange(h); page.Shapes.Add(table); page.Texts.AddRange(t); page.Texts.AddRange(cells);
    return (page, s, h, table, t, cells);
}
{
    // the review's reachable state, run for real: click a table (it is the active shape), canvas menu "Select this row"
    // (the table stays active, the row's two cell boxes are the multi-selection), Ctrl+X
    var (page, s, h, table, t, cells) = World2();
    var live = new Sel(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), new[] { cells[0], cells[1] }, table);
    var subject = SubjectOf(live);
    var held = CopySideOf(subject);
    var r = RunCut(page, live, (_, _) => { });
    bool cutOk = r.Result == CutResult.Cut && page.Shapes.Contains(table)
        && page.Texts.Contains(cells[0]) && page.Texts.Contains(cells[1])
        && cells[0].Rtf == "" && cells[1].Rtf == ""
        && page.Texts.Contains(cells[2]) && page.Texts.Contains(cells[3])
        && cells[2].Rtf == Words("c") && cells[3].Rtf == Words("d")
        && page.Texts.Count == 6 && page.Shapes.Count == 3;
    r.Undo.Undo(page);
    bool undoOk = page.Texts.Count == 6 && page.Texts.Contains(cells[0]) && page.Texts.Contains(cells[1])
        && cells[0].Rtf == Words("a") && cells[1].Rtf == Words("b") && page.Shapes.Contains(table);
    Check("A12 THE REVIEW'S CASE: a table is the active shape and 'Select this row' made its two cells the multi-selection - the copy holds the TWO CELLS (no table), and Ctrl+X clears those two cells' contents (leaving the cells typable on the page) and leaves the table and the other two cells untouched; one Ctrl+Z restores the two cells' RTF",
          held != null && held.Texts is { Count: 2 } && held.Shapes is { Count: 0 } && held.Strokes is { Count: 0 }
          && r.Plan != null && r.Plan.Active == null && r.Plan.Texts.Count == 2 && cutOk && undoOk,
          $"{r.Result}: held texts {held?.Texts?.Count}, shapes {held?.Shapes?.Count}; page shapes {page.Shapes.Count}, texts {page.Texts.Count}");
}
{
    // the matrix: every combination of what is multi-selected x which shape is active x which element is padlocked,
    // 3 x 2 x 5 x 3 x 5 = 450 states, each run through the copy side and the cut side side by side
    int n = 0, bad = 0; string first = "";
    var strokeSets = new int[][] { new int[0], new[] { 0 }, new[] { 0, 1 } };
    var shapeSets = new int[][] { new int[0], new[] { 0 } };
    // text sets: none, one loose box, two loose boxes, a table's row 0 ("Select this row"), a table's column 0
    var textSets = new (string Name, int[] Loose, int[] Cells)[]
    {
        ("none", new int[0], new int[0]), ("one box", new[] { 0 }, new int[0]), ("two boxes", new[] { 0, 1 }, new int[0]),
        ("the table's row", new int[0], new[] { 0, 1 }), ("the table's column", new int[0], new[] { 0, 2 }),
    };
    var actives = new[] { "none", "a loose shape", "the table" };
    var locks = new[] { "none", "a stroke", "a shape", "a text box", "the active shape" };
    foreach (var sk in strokeSets) foreach (var hs in shapeSets) foreach (var ts in textSets) foreach (var act in actives) foreach (var lk in locks)
    {
        var (page, s, h, table, t, cells) = World2();
        var sel = new Sel(sk.Select(i => s[i]), hs.Select(i => h[i]), ts.Loose.Select(i => t[i]).Concat(ts.Cells.Select(i => cells[i])),
                          act == "a loose shape" ? h[1] : act == "the table" ? table : null);
        if (lk == "a stroke" && sel.S.Count > 0) sel.S[0].Locked = true;
        if (lk == "a shape" && sel.H.Count > 0) sel.H[0].Locked = true;
        if (lk == "a text box" && sel.T.Count > 0) sel.T[0].Locked = true;
        if (lk == "the active shape" && sel.Active != null) sel.Active.Locked = true;

        // the independent expectation: a multi-selection is the subject; else the active shape; else nothing;
        // owner ruling 2026-12-20 (TODO 8.47): a whole table takes its cells with it in BOTH copy and cut
        var expected = sel.S.Select(Fp).Concat(sel.H.Select(Fp)).Concat(sel.T.Select(Fp)).ToList();
        bool multi = expected.Count > 0;
        if (!multi && sel.Active != null)
        {
            expected.Add(Fp(sel.Active));
            if (sel.Active.Kind == ShapeKind.Table)
                expected.AddRange(page.Texts.Where(tx => tx.TableId == sel.Active.Id).Select(Fp));
        }
        else if (multi)
        {
            var tableIds = sel.H.Where(sh => sh.Kind == ShapeKind.Table).Select(sh => sh.Id).ToHashSet();
            if (tableIds.Count > 0)
            {
                var inSel = new HashSet<TextElement>(sel.T);
                expected.AddRange(page.Texts.Where(tx => tx.TableId is Guid g && tableIds.Contains(g) && !inSel.Contains(tx)).Select(Fp));
            }
        }
        bool anyLocked = sel.S.Any(x => x.Locked) || sel.H.Any(x => x.Locked) || sel.T.Any(x => LayerPick.IsTextLocked(page, x)) || (!multi && sel.Active is { Locked: true });

        var subject = SubjectOf(sel);
        var held = CopySideOf(subject, page.Texts);
        var target = CutSideOf(sel, subject);
        var plan = PlanFor(target, page);
        var heldFps = HeldFps(held);

        string why = "";
        if (!heldFps.SequenceEqual(expected)) why = $"the copy holds [{string.Join(", ", heldFps)}], expected [{string.Join(", ", expected)}]";
        else if (expected.Count == 0) { if (plan != null || held != null) why = "nothing selected but something is copied or cut"; }
        else if (anyLocked) { if (plan != null) why = "a padlocked element was cut"; }
        else if (plan == null) why = "nothing is cut although the copy holds elements";
        else if (!PlanFps(plan).SequenceEqual(heldFps)) why = $"the cut deletes [{string.Join(", ", PlanFps(plan))}] but the copy holds [{string.Join(", ", heldFps)}]";
        else
        {
            // and on the page: non-cell elements (and whole-table cuts) are removed, while selected
            // cells of a surviving table stay on the page with cleared RTF ("") and Undo restores them
            var origCellRtf = cells.ToDictionary(c => c, c => c.Rtf);
            var undo = new UndoRedoManager();
            undo.Push(plan.Action, page);
            var left = page.Strokes.Select(Fp).Concat(page.Shapes.Select(Fp))
                .Concat(page.Texts.Where(tx => tx.TableId == null || !string.IsNullOrEmpty(tx.Rtf)).Select(Fp)).ToHashSet();
            var all = World2();
            var before = all.Page.Strokes.Select(Fp).Concat(all.Page.Shapes.Select(Fp)).Concat(all.Page.Texts.Select(Fp)).ToList();
            var affected = before.Where(f => !left.Contains(f)).ToList();
            bool survivingCellsKept = sel.T.Where(tx => tx.TableId is Guid tid && !sel.H.Any(sh => sh.Kind == ShapeKind.Table && sh.Id == tid))
                .All(tx => page.Texts.Contains(tx) && tx.Rtf == "");
            undo.Undo(page);
            bool cellsRestored = cells.All(c => c.Rtf == origCellRtf[c]);
            if (!affected.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(heldFps.OrderBy(x => x, StringComparer.Ordinal)))
                why = $"the page affected [{string.Join(", ", affected)}] but the copy holds [{string.Join(", ", heldFps)}]";
            else if (!survivingCellsKept || !cellsRestored)
                why = $"survivingCellsKept={survivingCellsKept} cellsRestored={cellsRestored}";
        }
        n++;
        if (why.Length > 0 && bad++ == 0)
            first = $"strokes {sk.Length}, shapes {hs.Length}, texts '{ts.Name}', active '{act}', padlock '{lk}': {why}";
    }
    Check($"A13 ({n} selection states) THE COPY AND THE CUT HOLD THE SAME ELEMENTS: for every mix of strokes, shapes, text boxes and a table's row or column, with and without an active shape, with and without a padlock (and the empty selection): the canvas copy holds exactly the multi-selection (else the single active shape, else nothing); the cut deletes exactly the copy's elements, as the copy holds them, and nothing else on the page; a padlock or an empty selection cuts nothing",
          bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
}
{
    // the copy's own shape: a multi-selection fills all three lists (an empty one stays an empty list), a single active
    // shape fills the shape list alone - what the canvas clipboard and the paste have always been given
    var (page, s, h, table, t, cells) = World2();
    var multi = CopySideOf(CanvasSubject.Of(new[] { s[0] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), table));
    var alone = CopySideOf(CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), table));
    var aloneWithCells = CopySideOf(CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), table), page.Texts);
    var nothing = CopySideOf(CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), page.Texts);
    Check("A14 the copy holds clones, not the originals: a multi-selection fills all three lists (a stroke here, an empty shape list and an empty text list - the active table is NOT in it); a single active table with pageTexts carries its 4 cells re-linked to the table clone (TODO 8.47), while without pageTexts it carries the shape alone; nothing selected copies nothing (null)",
          multi != null && multi.Strokes is { Count: 1 } && multi.Shapes is { Count: 0 } && multi.Texts is { Count: 0 } && !ReferenceEquals(multi.Strokes[0], s[0])
          && alone != null && alone.Strokes == null && alone.Texts == null && alone.Shapes is { Count: 1 } && !ReferenceEquals(alone.Shapes[0], table) && alone.Shapes[0].Kind == ShapeKind.Table && alone.Shapes[0].TRows == 2
          && aloneWithCells != null && aloneWithCells.Strokes == null && aloneWithCells.Shapes is { Count: 1 } && aloneWithCells.Texts is { Count: 4 }
          && aloneWithCells.Texts.All(c => c.TableId == aloneWithCells.Shapes[0].Id && !cells.Contains(c))
          && nothing == null);
}

// =====================================================================================================
// Part B - WHICH empty boxes are leftovers: the COMPLETELY EMPTY free text boxes the old bug left behind (round 10: removed on
// page load; round 11: swept ONCE per library, see Part D)
// =====================================================================================================
Console.WriteLine("Part B: which empty text boxes are leftovers, and nothing else (round 10, 59.68; swept once since round 11)");

const string NL = "\r\n";
string Head = @"{\rtf1\fbidis\ansi\ansicpg1252\deff0\nouicompat\deflang2057{\fonttbl{\f0\fnil Segoe UI;}}" + NL +
              @"{\colortbl ;\red40\green40\blue40;}" + NL + @"{\*\generator Riched20 3.1.0008}\viewkind4\uc1 " + NL;
string Tail = "}" + NL + "\0";
// what RichEdit writes for a story with nothing in it: the one final paragraph mark
string emptiedRich = Head + @"\pard\sl300\slmult1\cf1\f0\fs24\par" + NL + Tail;
string emptiedRich2 = Head + @"\pard\sl300\slmult1\par" + NL + Tail;
string plainToRtfEmpty = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}{\colortbl ;\red20\green20\blue19;}\f0\cf1\fs32 }";
string cellLike = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil Lora;}}\viewkind4\uc1\pars }";
string withWords = Head + @"\pard\sl300\slmult1\cf1\f0\fs24 alpha notes\par" + NL + Tail;
string oneSpace = Head + @"\pard\sl300\slmult1\cf1\f0\fs24  \par" + NL + Tail;
string oneTab = Head + @"\pard\sl300\slmult1\cf1\f0\fs24\tab\par" + NL + Tail;
// a lone space or tab with NO paragraph mark (the shape Quill's own PlainToRtf writes): the walk gives " " and nothing else
string plainSpace = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}{\colortbl ;\red20\green20\blue19;}\f0\cf1\fs32  }";
string plainTab = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}{\colortbl ;\red20\green20\blue19;}\f0\cf1\fs32\tab}";
string twoParagraphs = Head + @"\pard\sl300\slmult1\cf1\f0\fs24\par" + NL + @"\par" + NL + Tail;
string nbsp = Head + @"\pard\sl300\slmult1\cf1\f0\fs24\~\par" + NL + Tail;
string zeroWidth = Head + @"\pard\sl300\slmult1\cf1\f0\fs24" + "\u200B" + @"\par" + NL + Tail;   // a real U+200B
string bulletOnly = Head + @"\pard{\pntext\f2\'B7\tab}{\*\pn\pnlvlblt\pnf2\pnindent0{\pntxtb\'B7}}\fi-360\li720\par" + NL + Tail;
string withPicture = Head + @"\pard\sl300\slmult1\cf1\f0\fs24{\pict\pngblip\picw10\pich10 89504e47}\par" + NL + Tail;
string withField = Head + @"\pard\sl300\slmult1\cf1\f0\fs24{\field{\*\fldinst HYPERLINK ""x""}{\fldrslt}}\par" + NL + Tail;

bool Leftover(TextElement x)
{
#if NEGATIVE_LEFTOVERNEVER
    return false;
#elif NEGATIVE_LEFTOVERWS
    return x.TableId == null && !x.Locked && string.IsNullOrEmpty(x.FillColor) && string.IsNullOrEmpty(x.BorderColor) && !(x.BorderWidth is > 0)
           && RtfPlainText.Extract(x.Rtf).Length == 0;                   // blanks and blank lines count as empty
#elif NEGATIVE_LEFTOVERTABLE
    return !x.Locked && string.IsNullOrEmpty(x.FillColor) && string.IsNullOrEmpty(x.BorderColor) && !(x.BorderWidth is > 0) && RtfPlainText.HoldsNothing(x.Rtf);
#elif NEGATIVE_LEFTOVERFILL
    return x.TableId == null && !x.Locked && RtfPlainText.HoldsNothing(x.Rtf);
#elif NEGATIVE_LEFTOVERLOCK
    return x.TableId == null && string.IsNullOrEmpty(x.FillColor) && string.IsNullOrEmpty(x.BorderColor) && !(x.BorderWidth is > 0) && RtfPlainText.HoldsNothing(x.Rtf);
#else
    return LeftoverBoxes.IsLeftover(x);
#endif
}
List<TextElement> FindLeftovers(IEnumerable<TextElement> texts) => texts.Where(Leftover).ToList();

{
    var removed = new (string Name, string? Rtf)[]
    {
        ("no RTF at all (null)", null), ("an empty string", ""),
        ("RichEdit's emptied story: the one final paragraph mark (Segoe UI 12 pt)", emptiedRich),
        ("RichEdit's emptied story, no font size", emptiedRich2),
        ("Quill's PlainToRtf of nothing", plainToRtfEmpty), ("an empty merged-cell shape", cellLike),
    };
    var kept = new (string Name, string Rtf)[]
    {
        ("words", withWords), ("one space", oneSpace), ("one tab", oneTab), ("one space and no paragraph mark", plainSpace), ("one tab and no paragraph mark", plainTab), ("two paragraphs (a blank line)", twoParagraphs),
        ("a no-break space", nbsp), ("a zero-width space", zeroWidth), ("a bullet with no words", bulletOnly),
        ("a picture", withPicture), ("a field", withField),
    };
    int bad = 0; string first = "";
    foreach (var (name, rtf) in removed)
        if (!Leftover(new TextElement { Rtf = rtf! }) && bad++ == 0) first = $"NOT removed: {name}";
    foreach (var (name, rtf) in kept)
        if (Leftover(new TextElement { Rtf = rtf }) && bad++ == 0) first = $"REMOVED: {name}";
    Check($"B1 a free box is a leftover only when it holds NOTHING AT ALL: nothing, an emptied RichEdit story (one final paragraph mark) and Quill's own empty shapes go ({removed.Length}); words, a space or a tab (with or without a paragraph mark), a blank line, a no-break or zero-width space, a bare bullet, a picture and a field stay ({kept.Length})",
          bad == 0, bad == 0 ? "" : first);
    var e = emptiedRich;
    var cases = new (string Name, TextElement Box, bool Removed)[]
    {
        ("a table cell", new TextElement { Rtf = e, TableId = Guid.NewGuid(), TableRow = 1, TableCol = 2 }, false),
        ("a padlocked box", new TextElement { Rtf = e, Locked = true }, false),
        ("a box with a fill of its own", new TextElement { Rtf = e, FillColor = "#FFE082" }, false),
        ("a box with a border colour", new TextElement { Rtf = e, BorderColor = "#000000" }, false),
        ("a box with a border width", new TextElement { Rtf = e, BorderWidth = 2f }, false),
        ("the same box with nothing special", new TextElement { Rtf = e }, true),
        ("a rotated, wide, layered empty box (position and look do not matter)", new TextElement { Rtf = e, Rotation = 30, Width = 600, LayerKey = 2, X = -4000, Y = 9000 }, true),
        ("a box with a zero border width", new TextElement { Rtf = e, BorderWidth = 0f }, true),
    };
    int bad2 = 0; string first2 = "";
    foreach (var (name, box, wantRemoved) in cases)
        if (Leftover(box) != wantRemoved && bad2++ == 0) first2 = $"{name}: {(wantRemoved ? "not removed" : "REMOVED")}";
    Check("B2 an empty box is kept when it is a table cell, padlocked, or has a fill or a border of its own (something the user can see or a table needs); position, rotation, width and layer do not matter",
          bad2 == 0, bad2 == 0 ? "" : first2);
}
{
    // a whole page
    var words = new TextElement { Rtf = withWords };
    var left1 = new TextElement { Rtf = emptiedRich, X = 10 };
    var cell = new TextElement { Rtf = emptiedRich, TableId = Guid.NewGuid() };
    var left2 = new TextElement { Rtf = emptiedRich2, X = 20 };
    var blank = new TextElement { Rtf = oneSpace };
    var filled = new TextElement { Rtf = emptiedRich, FillColor = "#FFF8E1" };
    var page = new NotePage();
    page.Texts.AddRange(new[] { words, left1, cell, left2, blank, filled });
    var found = FindLeftovers(page.Texts);
    page.Texts.RemoveAll(new HashSet<TextElement>(found).Contains);
    var again = FindLeftovers(page.Texts);
    Check("B3 a page with words, two leftovers, an empty table cell, a box of one space and a filled empty box: exactly the two leftovers are found, in page order, and removed; the other four stay in their order; a second load finds nothing more",
          Same(found, left1, left2) && Same(page.Texts, words, cell, blank, filled) && again.Count == 0);
}
{
    var box = new TextElement { Rtf = emptiedRich, X = 12.5, Y = -7, Width = 280, LayerKey = 3, CreatedTicks = 638000000000000000L };
    var pageId = Guid.NewGuid();
    var before = CultureInfo.CurrentCulture;
    string line;
    try { CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR"); line = LeftoverBoxes.LogLine(new DateTime(2026, 10, 19, 14, 5, 9), pageId, box); }
    finally { CultureInfo.CurrentCulture = before; }
    Check("B4 the removal's log line names the page and the box, where it was (x 12.5, y -7, width 280, layer 3) and when it was made - one line, the decimal point whatever the culture, no RTF in it",
          line.StartsWith("[2026-10-19 14:05:09] removed an empty text box in the one-time sweep: ") && line.Contains(pageId.ToString("N")) && line.Contains(box.Id.ToString("N"))
          && line.Contains("x 12.5, y -7, width 280, layer 3") && line.Contains("created 638000000000000000") && !line.Contains('\n') && !line.Contains("rtf") && !line.Contains("fonttbl"),
          line);
}
{
    // saved and loaded through the real serialiser: a leftover is a leftover after a round trip, words are words
    var page = new NotePage();
    page.Texts.Add(new TextElement { Rtf = withWords, X = 1 });
    page.Texts.Add(new TextElement { Rtf = emptiedRich, X = 2 });
    string json = JsonSerializer.Serialize(page);
    var back = JsonSerializer.Deserialize<NotePage>(json)!;
    var found = FindLeftovers(back.Texts);
    Check("B5 through System.Text.Json (the library's serialiser): the leftover is still exactly the one box with nothing in it, and the box with words is not",
          back.Texts.Count == 2 && found.Count == 1 && found[0].X == 2);
}
{
    // the owner's second ruling and what it means next to the first
    bool keptOnRelease = !PasteRoute.DiscardEmptyOnRelease(tableCell: false, madeThisVisit: false, livePlain: "");
    bool discardedWhenMade = PasteRoute.DiscardEmptyOnRelease(tableCell: false, madeThisVisit: true, livePlain: "");
    var savedEmpty = new TextElement { Rtf = emptiedRich };     // what the kept box is saved as
    Check("B6 the owner's ruling of 2026-10-19: a box that was already on the page and that the user empties by hand, closed while focused, is KEPT by the release (saved empty); a box made this visit and empty is discarded as before. And why the removal is ONE sweep (round 11): that kept, saved-empty box cannot be told from a leftover by its content (the rule alone would take it), so only a record that the sweep is done keeps it (D2)",
          keptOnRelease && discardedWhenMade && LeftoverBoxes.IsLeftover(savedEmpty));
}

// =====================================================================================================
// Part C - A BRAND-NEW LIBRARY STARTS WITH THE INK PEN (the owner's ruling of 2026-10-19)
// =====================================================================================================
Console.WriteLine("Part C: a brand-new library starts on Ink; an existing library keeps its pens (round 10, 59.68)");

void Seed(Library lib)
{
#if NEGATIVE_SEEDOILFIRST
    PenSeeding.SeedOilOnce(lib);                            // round 9: the Oil seed first ...
    if (lib.Pens.Count == 0) lib.Pens.AddRange(PenSeeding.FirstRunPens());      // ... then "no pens yet?" is already false
#elif NEGATIVE_SEEDRESET
    lib.Pens.Clear();
    PenSeeding.Seed(lib);
#else
    PenSeeding.Seed(lib);
#endif
}
{
    var lib = new Library();
    Seed(lib);
    var first = lib.Pens[0];
    Check("C1 a brand-new library (no pens): Pens[0] - the pen the launch selects - is Ink (Standard pen, #141413), followed by Sky note, Red fountain, Marker, Oil, Charcoal and Airbrush",
          lib.Pens.Count == 7 && first.Name == "Ink" && first.Pen == PenType.Standard && first.Color == "#141413"
          && lib.Pens.Select(p => p.Name).SequenceEqual(new[] { "Ink", "Sky note", "Red fountain", "Marker", "Oil", "Charcoal", "Airbrush" })
          && lib.OilPenSeeded && lib.OverhaulPensSeeded && lib.Pens.Count(p => p.Pen == PenType.Oil) == 1,
          string.Join(", ", lib.Pens.Select(p => p.Name)));
    Seed(lib);
    Check("C2 seeding again changes nothing (7 pens, the one Oil, Ink first)", lib.Pens.Count == 7 && lib.Pens[0].Name == "Ink" && lib.Pens.Count(p => p.Pen == PenType.Oil) == 1);
}
{
    // an existing library that the old order made: Oil alone - it keeps its choice
    var lib = new Library { OilPenSeeded = true, OverhaulPensSeeded = true, TrialMarkersSeeded = true };
    lib.Pens.Add(PenSeeding.OilPreset());
    var id = lib.Pens[0].Id;
    Seed(lib);
    Check("C3 an existing library whose only pen is Oil (what the old order made) keeps it: Oil stays Pens[0], nothing is added, nothing is replaced",
          lib.Pens.Count == 1 && lib.Pens[0].Id == id && lib.Pens[0].Pen == PenType.Oil);
}
{
    // an existing library with the user's own pens and no Oil/Charcoal/Airbrush yet: appended once at the end, the first pen stays
    var lib = new Library();
    var mine = new PenPreset { Name = "Mine", Pen = PenType.Fountain, Color = "#123456" };
    var other = new PenPreset { Name = "Other", Pen = PenType.Pencil };
    lib.Pens.AddRange(new[] { mine, other });
    Seed(lib);
    Check("C4 an existing library with its own pens and no Oil yet: Oil, Charcoal, Airbrush and Marker 1 to 3 are appended once at the end; the user's first pen stays Pens[0] and no first-run pen is added",
          lib.Pens.Count == 8 && ReferenceEquals(lib.Pens[0], mine) && ReferenceEquals(lib.Pens[1], other)
          && lib.Pens[2].Pen == PenType.Oil && lib.Pens[3].Pen == PenType.Charcoal && lib.Pens[4].Pen == PenType.Airbrush
          && lib.Pens.Skip(5).Select(p => p.Pen).SequenceEqual(new[] { PenType.Marker1, PenType.Marker2, PenType.Marker3 })
          && lib.OilPenSeeded && lib.OverhaulPensSeeded && lib.TrialMarkersSeeded);
    var lib2 = new Library { OilPenSeeded = true, OverhaulPensSeeded = true, TrialMarkersSeeded = true };
    lib2.Pens.AddRange(new[] { new PenPreset { Name = "Only", Pen = PenType.Pencil } });
    Seed(lib2);
    Check("C5 an existing library that already had the one-time seeds and deleted them does not get them back, and does not get the first-run pens either",
          lib2.Pens.Count == 1 && lib2.Pens[0].Name == "Only");
}
{
    // saved and reloaded
    var lib = new Library();
    Seed(lib);
    var back = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(lib))!;
    Seed(back);
    Check("C6 through System.Text.Json: a fresh library saved and loaded again still starts on Ink and is not seeded a second time (7 pens)",
          back.Pens.Count == 7 && back.Pens[0].Name == "Ink" && back.OilPenSeeded && back.OverhaulPensSeeded && back.TrialMarkersSeeded);
}

// =====================================================================================================
// Part D - ROUND 11 (59.72), the owner's ruling of 2026-10-20: the leftover boxes are swept ONCE per library, never on a load
//
// The first time a build with the sweep opens a library (no record) it removes the old completely empty, non-table
// free boxes across EVERY page, logs each removal, records in the library that it is done, and the window saves.
// After that an empty box is never removed: one emptied by hand stays. The sweep is LeftoverBoxes.SweepOnce, run here
// on real Library / Notebook / Section / NotePage objects and through the library's serialiser. That nothing ELSE removes
// a box (no load, no sync merge, no export) is pinned in tools/PasteProof part D, and the screen run is the wiring gate.
// =====================================================================================================
Console.WriteLine("Part D: the empty-box sweep runs once per library, and nothing else removes an empty box (round 11, 59.72)");

LeftoverBoxes.SweepResult Sweep(Library lib, Action<IReadOnlyList<string>> log)
{
    var now = new DateTime(2026, 10, 21, 9, 0, 0);
#if NEGATIVE_SWEEPEVERY
    lib.EmptyBoxSweepDone = false;       // round 10's every-load removal: the record is not asked
    return LeftoverBoxes.SweepOnce(lib, now, log);
#elif NEGATIVE_SWEEPNORECORD
    var r = LeftoverBoxes.SweepOnce(lib, now, log);
    lib.EmptyBoxSweepDone = false;       // swept, but never recorded
    return r;
#elif NEGATIVE_SWEEPFIRSTPAGE
    // sweeps only the first page of the first section of the first notebook (the page that happens to be open)
    var lines = new List<string>();
    var pg = lib.Notebooks.FirstOrDefault()?.Sections.FirstOrDefault()?.Pages.FirstOrDefault();
    if (pg != null)
    {
        var found = LeftoverBoxes.Find(pg.Texts);
        lines.AddRange(found.Select(b => LeftoverBoxes.LogLine(now, pg.Id, b)));
        if (lines.Count > 0) log(lines);
        pg.Texts.RemoveAll(new HashSet<TextElement>(found).Contains);
    }
    if (lib.EmptyBoxSweepDone) return new LeftoverBoxes.SweepResult(false, 0, Array.Empty<string>());
    lib.EmptyBoxSweepDone = true;
    return new LeftoverBoxes.SweepResult(true, lines.Count, lines);
#elif NEGATIVE_SWEEPLOGLAST
    // removes first and logs afterwards: a log that fails leaves boxes gone and unlogged
    if (lib.EmptyBoxSweepDone) return new LeftoverBoxes.SweepResult(false, 0, Array.Empty<string>());
    var lines = new List<string>();
    foreach (var nb in lib.Notebooks) foreach (var sec in nb.Sections) foreach (var pg in sec.Pages)
    {
        var found = LeftoverBoxes.Find(pg.Texts);
        pg.Texts.RemoveAll(new HashSet<TextElement>(found).Contains);
        lines.AddRange(found.Select(b => LeftoverBoxes.LogLine(now, pg.Id, b)));
    }
    if (lines.Count > 0) log(lines);
    lib.EmptyBoxSweepDone = true;
    return new LeftoverBoxes.SweepResult(true, lines.Count, lines);
#else
    return LeftoverBoxes.SweepOnce(lib, now, log);
#endif
}

// an old library: 2 notebooks, 3 sections, 3 pages; 4 leftovers (one on each of two pages, two on the third) and 5 boxes the sweep must keep
(Library Lib, NotePage[] Pages, TextElement[] Leftovers, TextElement[] Keep) OldLibrary()
{
    var lib = new Library();
    var nb1 = new Notebook(); var nb2 = new Notebook();
    var sec1 = new Section(); var sec2 = new Section(); var sec3 = new Section();
    var p1 = new NotePage(); var p2 = new NotePage(); var p3 = new NotePage();
    nb1.Sections.Add(sec1); nb1.Sections.Add(sec2); nb2.Sections.Add(sec3);
    sec1.Pages.Add(p1); sec2.Pages.Add(p2); sec3.Pages.Add(p3);
    lib.Notebooks.Add(nb1); lib.Notebooks.Add(nb2);
    var l1 = new TextElement { Rtf = emptiedRich, X = 1 };
    var l2 = new TextElement { Rtf = emptiedRich2, X = 2 };
    var l3 = new TextElement { Rtf = plainToRtfEmpty, X = 3 };
    var l4 = new TextElement { Rtf = "", X = 4 };
    var words = new TextElement { Rtf = withWords, X = 5 };
    var cellBox = new TextElement { Rtf = emptiedRich, X = 6, TableId = Guid.NewGuid(), TableRow = 0, TableCol = 0 };
    var locked = new TextElement { Rtf = emptiedRich, X = 7, Locked = true };
    var space = new TextElement { Rtf = oneSpace, X = 8 };
    var filled = new TextElement { Rtf = emptiedRich, X = 9, FillColor = "#FFF8E1" };
    p1.Texts.AddRange(new[] { words, l1 });
    p2.Texts.AddRange(new[] { cellBox, l2, locked });
    p3.Texts.AddRange(new[] { l3, space, l4, filled });
    return (lib, new[] { p1, p2, p3 }, new[] { l1, l2, l3, l4 }, new[] { words, cellBox, locked, space, filled });
}
int Boxes(NotePage[] pages) => pages.Sum(p => p.Texts.Count);

{
    var (lib, pages, leftovers, keep) = OldLibrary();
    var logged = new List<string>(); int calls = 0;
    var r = Sweep(lib, l => { calls++; logged.AddRange(l); });
    bool orderKept = Same(pages[0].Texts, keep[0]) && Same(pages[1].Texts, keep[1], keep[2]) && Same(pages[2].Texts, keep[3], keep[4]);
    Check("D1 a library with no record (an old build's) is swept once, across EVERY page of every section of every notebook: the four leftovers go (one, one and two on three pages), the five other boxes stay in their order (words, a table cell, a padlocked empty box, a box of one space, a filled empty box), the record is set, and each removal is logged (4 lines in one call, naming the page and the box, no RTF)",
          r.Ran && r.Removed == 4 && Boxes(pages) == 5 && orderKept && lib.EmptyBoxSweepDone && calls == 1 && logged.Count == 4
          && logged.All(x => x.Contains("one-time sweep") && !x.Contains("rtf") && !x.Contains('\n'))
          && leftovers.All(l => logged.Any(x => x.Contains(l.Id.ToString("N")))) && pages.All(p => logged.Any(x => x.Contains(p.Id.ToString("N")))),
          $"{r.Removed} removed, {Boxes(pages)} left, record {lib.EmptyBoxSweepDone}, {logged.Count} log lines");
}
{
    var (lib, pages, leftovers, keep) = OldLibrary();
    Sweep(lib, _ => { });
    // after the sweep: a box the user empties by hand, an old-style leftover a sync brings back, and a page that is simply opened again
    var byHand = new TextElement { Rtf = emptiedRich, X = 100 };
    var syncedBack = new TextElement { Rtf = emptiedRich2, X = 101 };
    pages[0].Texts.Add(byHand); pages[2].Texts.Add(syncedBack);
    int before = Boxes(pages); int calls = 0;
    var again = Sweep(lib, _ => calls++);
    var third = Sweep(lib, _ => calls++);
    Check("D2 THE SWEEP RUNS ONCE AND ONLY ONCE: a second and a third call remove nothing, log nothing and change nothing - a box emptied by hand after the sweep, and an empty box a sync merge brought back, both stay (and a page being loaded again is not a call of it at all: PasteProof part D)",
          !again.Ran && !third.Ran && again.Removed == 0 && calls == 0 && Boxes(pages) == before && pages[0].Texts.Contains(byHand) && pages[2].Texts.Contains(syncedBack),
          $"ran {again.Ran}/{third.Ran}, {calls} log calls, {Boxes(pages)} boxes (was {before})");
}
{
    // the record in the library file: through the SAME serialiser the library uses (LibraryStore: default options, not indented)
    var (lib, pages, leftovers, keep) = OldLibrary();
    var before = new Library();
    string fresh = JsonSerializer.Serialize(before);
    Sweep(lib, _ => { });
    string json = JsonSerializer.Serialize(lib);
    var back = JsonSerializer.Deserialize<Library>(json)!;
    var byHand = new TextElement { Rtf = emptiedRich, X = 200 };
    back.Notebooks[0].Sections[0].Pages[0].Texts.Add(byHand);       // emptied by hand, in the reloaded library
    var again = Sweep(back, _ => { });
    Check("D3 THE RECORD SURVIVES A SAVE AND RELOAD (System.Text.Json, the library's serialiser): the swept library writes \"EmptyBoxSweepDone\":true, the reloaded one has it, a second sweep of it does nothing, and a box emptied by hand in it stays; a library that never had the record writes no such key (its file is byte-for-byte what an older build writes)",
          !fresh.Contains("EmptyBoxSweepDone") && json.Contains("\"EmptyBoxSweepDone\":true") && back.EmptyBoxSweepDone && !again.Ran
          && back.Notebooks[0].Sections[0].Pages[0].Texts.Contains(byHand) && back.Notebooks[0].Sections[0].Pages[0].Texts.Count == 2);
    // a file an older build wrote has no such key: loaded, it is swept once; and that sweep is then recorded
    var (old, oldPages, _, _) = OldLibrary();
    string oldJson = JsonSerializer.Serialize(old);
    var loaded = JsonSerializer.Deserialize<Library>(oldJson)!;
    var first = Sweep(loaded, _ => { });
    var second = Sweep(JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(loaded))!, _ => { });
    Check("D3b a library file without the record (what every older build wrote) is swept once on its first open by this build (4 leftovers removed from the 9 boxes it holds) and never again",
          !oldJson.Contains("EmptyBoxSweepDone") && !JsonSerializer.Deserialize<Library>(oldJson)!.EmptyBoxSweepDone
          && first.Ran && first.Removed == 4 && loaded.Notebooks.SelectMany(n => n.Sections).SelectMany(s => s.Pages).Sum(p => p.Texts.Count) == 5 && !second.Ran);
}
{
    // a log that cannot be written stops the sweep before it touches the library; the next open tries again
    var (lib, pages, leftovers, keep) = OldLibrary();
    bool threw = false;
    try { Sweep(lib, _ => throw new IOException("the log folder is read-only")); } catch (IOException) { threw = true; }
    bool untouched = Boxes(pages) == 9 && !lib.EmptyBoxSweepDone;
    var retry = Sweep(lib, _ => { });
    Check("D4 a log that cannot be written stops the sweep with the library untouched (9 boxes, no record) - nothing is removed unlogged - and the next open sweeps it normally (4 removed, 5 left, record set)",
          threw && untouched && retry.Ran && retry.Removed == 4 && Boxes(pages) == 5 && lib.EmptyBoxSweepDone);
}
{
    // nothing to sweep: the record is still set (so a box emptied by hand later is never taken), and no log is written
    var lib = new Library();
    var nb = new Notebook(); var sec = new Section(); var pg = new NotePage();
    pg.Texts.Add(new TextElement { Rtf = withWords });
    sec.Pages.Add(pg); nb.Sections.Add(sec); lib.Notebooks.Add(nb);
    int calls = 0;
    var r = Sweep(lib, _ => calls++);
    var fresh = new Library();
    var r2 = Sweep(fresh, _ => calls++);
    Check("D5 a library with no leftovers, and a brand-new empty one, are 'swept' too: the record is set on the first open (Ran, 0 removed), no log is written, the box with words stays - so from the first open on, an empty box is never taken",
          r.Ran && r.Removed == 0 && lib.EmptyBoxSweepDone && calls == 0 && pg.Texts.Count == 1 && r2.Ran && fresh.EmptyBoxSweepDone);
}
{
    // WHAT AN OLDER BUILD DOES TO THE RECORD (the owner asked): it does not know the field. System.Text.Json's default
    // reads an unknown member and drops it, and the library has no [JsonExtensionData], so the older build's save
    // writes the library WITHOUT the record. The next open by a build with the sweep then sweeps once more.
    // The stand-in below is a type that lacks the member, serialised with the library's own options.
    var (lib, pages, leftovers, keep) = OldLibrary();
    Sweep(lib, _ => { });
    string swept = JsonSerializer.Serialize(lib);
    var standIn = JsonSerializer.Deserialize<OlderBuildLibrary>(swept)!;            // an older build opening the swept file
    string resaved = JsonSerializer.Serialize(standIn);                             // ... and saving it
    var reopened = JsonSerializer.Deserialize<Library>(resaved)!;                   // the new build opens it again
    var byHand = new TextElement { Rtf = emptiedRich, X = 300 };
    var handPage = reopened.Notebooks[0].Sections[0].Pages[0];
    handPage.Texts.Add(byHand);                                                      // a box emptied by hand while the older build was in use
    bool recordAfterOlderBuild = reopened.EmptyBoxSweepDone;
    var resweep = Sweep(reopened, _ => { });
    string root = SourcePins.FindUp(Path.Combine("src", "Quill", "Models", "NoteModels.cs")) ?? "";
    string srcDir = root.Length > 0 ? Path.GetDirectoryName(Path.GetDirectoryName(root))! : "";
    var extFiles = srcDir.Length == 0 ? new List<string>() : Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories)
        .Where(f => { var x = File.ReadAllText(f); return x.Contains("JsonExtensionData") || x.Contains("UnmappedMemberHandling"); })
        .ToList();
    bool onlyNoteModelsKeepsUnknown = extFiles.Count == 1 &&
        Path.GetFileName(extFiles[0]).Equals("NoteModels.cs", StringComparison.OrdinalIgnoreCase) &&
        !File.ReadAllText(extFiles[0]).Contains("UnmappedMemberHandling");
    Check("D6 WHAT AN OLDER BUILD DOES TO THE RECORD: a pre-KeepsUnknownFields build ignores the unknown member on load and does not write it back on save (the re-saved file has no EmptyBoxSweepDone, so the next open by this build sweeps ONCE more and takes an empty box emptied by hand in between); this build now carries KeepsUnknownFields ([JsonExtensionData] in NoteModels.cs only, 0 UnmappedMemberHandling) from ds-waveA-followup (owner ruling 2026-11-04)",
          swept.Contains("\"EmptyBoxSweepDone\":true") && !resaved.Contains("EmptyBoxSweepDone") && !recordAfterOlderBuild && resweep.Ran && !handPage.Texts.Contains(byHand) && onlyNoteModelsKeepsUnknown,
          $"extension-data files {extFiles.Count}; resweep ran {resweep.Ran}");
}

Console.WriteLine();
Console.WriteLine($"{checks} checks, {fails} failed");
return fails == 0 ? 0 : 1;

// the stand-in for a build that does not know the record: the library's members as an older build had them (here only
// the two that matter), serialised with the default options every build uses
sealed class OlderBuildLibrary
{
    public List<Notebook> Notebooks { get; set; } = new();
    public bool OilPenSeeded { get; set; }
}

// ---- the model of the surface's live selection (one list per kind, and the active shape) ----
sealed class Sel
{
    public List<PenStroke> S { get; }
    public List<ShapeElement> H { get; }
    public List<TextElement> T { get; }
    public ShapeElement? Active { get; set; }
    public Sel(IEnumerable<PenStroke> s, IEnumerable<ShapeElement> h, IEnumerable<TextElement> t, ShapeElement? active)
    { S = s.ToList(); H = h.ToList(); T = t.ToList(); Active = active; }
    public Sel Copy() => new(S, H, T, Active);
}
