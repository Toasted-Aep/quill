// CONCEPTS-REF 59.68 to 59.70 - SCREEN DEFECTS ROUND 10, the decisions the models make, on the REAL models.
// See Round10Proof.csproj for what runs, what does not, and the list of negative controls.

using System.Globalization;
using System.Text.Json;
using Quill.Models;
using Quill.Services;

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
// =====================================================================================================
Console.WriteLine("Part A: a cut deletes exactly what it copied (round 10, 59.68)");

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

// the sequence of a cut: the key press (capture), the push, the window in which the user may change things,
// the push landing, the deletion. `window` changes the live selection and the page.
(CutResult Result, NotePage Page, UndoRedoManager Undo, CutTarget.CutPlan? Plan, Sel Live) RunCut(
    NotePage page, Sel selectedAtPress, Action<Sel, NotePage> window, PushOutcome outcome = PushOutcome.Landed)
{
    var undo = new UndoRedoManager();
    var live = selectedAtPress.Copy();
    var captured = CutTarget.Capture(live.S, live.H, live.T, live.Active);    // the key press
    CutTarget.CutPlan? plan = null;
    var landing = new TaskCompletionSource<PushOutcome>();
    void Delete()
    {
#if NEGATIVE_CUTCURRENT
        var target = CutTarget.Capture(live.S, live.H, live.T, live.Active);  // the old DeleteSelection: whatever is selected NOW
#else
        var target = captured;
#endif
        plan = PlanFor(target, page);
        if (plan != null) undo.Push(plan.Action, page);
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
    Check("A4 every captured element is gone by the time the copy lands: nothing is deleted, no history entry is made, the cut still reports Cut (the copy did land)",
          r.Result == CutResult.Cut && r.Plan == null && !r.Undo.CanUndo && Same(page.Strokes, s[0], s[2], s[3], s[4]));
}
{
    var (page, s, h, t) = World();
    s[2].Locked = true;
    var r = RunCut(page, new Sel(new[] { s[1], s[2] }, Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null), (_, _) => { });
    Check("A5 a padlocked element in the cut: NOTHING is deleted and no history entry is made (the Delete key's rule: a lock that stops a drag but not a delete is not a lock)",
          r.Plan == null && !r.Undo.CanUndo && page.Strokes.Count == 5);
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
    var none = CutTarget.Capture(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null);
    var active = CutTarget.Capture(new[] { s[0] }, new[] { h[0] }, new[] { t[0] }, h[1]);
    Check("A10b nothing selected is an empty target with no plan; an active shape is the subject whatever else is in the lists (the Delete key's own order)",
          none.IsEmpty && none.Plan(page) == null && active.Active == h[1] && active.Strokes.Count == 0 && active.Shapes.Count == 0 && active.Texts.Count == 0);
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

// =====================================================================================================
// Part B - ON PAGE LOAD the COMPLETELY EMPTY free text boxes the old bug left behind are removed
// =====================================================================================================
Console.WriteLine("Part B: leftover empty text boxes are removed on load, and nothing else (round 10, 59.68)");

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
          line.StartsWith("[2026-10-19 14:05:09] removed an empty text box on load: ") && line.Contains(pageId.ToString("N")) && line.Contains(box.Id.ToString("N"))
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
    Check("B6 the owner's ruling of 2026-10-19: a box that was already on the page and that the user empties by hand, closed while focused, is KEPT by the release (saved empty); a box made this visit and empty is discarded as before. And the two rulings together: that kept, saved-empty box is by this rule a leftover on the NEXT load (it cannot be told from one)",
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
    Check("C1 a brand-new library (no pens): Pens[0] - the pen the launch selects - is Ink (Standard pen, #141413), followed by Sky note, Red fountain, Marker and Oil",
          lib.Pens.Count == 5 && first.Name == "Ink" && first.Pen == PenType.Standard && first.Color == "#141413"
          && lib.Pens.Select(p => p.Name).SequenceEqual(new[] { "Ink", "Sky note", "Red fountain", "Marker", "Oil" })
          && lib.OilPenSeeded && lib.Pens.Count(p => p.Pen == PenType.Oil) == 1,
          string.Join(", ", lib.Pens.Select(p => p.Name)));
    Seed(lib);
    Check("C2 seeding again changes nothing (5 pens, the one Oil, Ink first)", lib.Pens.Count == 5 && lib.Pens[0].Name == "Ink" && lib.Pens.Count(p => p.Pen == PenType.Oil) == 1);
}
{
    // an existing library that the old order made: Oil alone - it keeps its choice
    var lib = new Library { OilPenSeeded = true };
    lib.Pens.Add(PenSeeding.OilPreset());
    var id = lib.Pens[0].Id;
    Seed(lib);
    Check("C3 an existing library whose only pen is Oil (what the old order made) keeps it: Oil stays Pens[0], nothing is added, nothing is replaced",
          lib.Pens.Count == 1 && lib.Pens[0].Id == id && lib.Pens[0].Pen == PenType.Oil);
}
{
    // an existing library with the user's own pens and no Oil yet: Oil is appended once, the first pen stays
    var lib = new Library();
    var mine = new PenPreset { Name = "Mine", Pen = PenType.Fountain, Color = "#123456" };
    var other = new PenPreset { Name = "Other", Pen = PenType.Pencil };
    lib.Pens.AddRange(new[] { mine, other });
    Seed(lib);
    Check("C4 an existing library with its own pens and no Oil yet: Oil is appended once at the end; the user's first pen stays Pens[0] and no first-run pen is added",
          lib.Pens.Count == 3 && ReferenceEquals(lib.Pens[0], mine) && ReferenceEquals(lib.Pens[1], other) && lib.Pens[2].Pen == PenType.Oil && lib.OilPenSeeded);
    var lib2 = new Library { OilPenSeeded = true };
    lib2.Pens.AddRange(new[] { new PenPreset { Name = "Only", Pen = PenType.Pencil } });
    Seed(lib2);
    Check("C5 an existing library that already had the one-time Oil seed and has no Oil (the user deleted it) does not get it back, and does not get the first-run pens either",
          lib2.Pens.Count == 1 && lib2.Pens[0].Name == "Only");
}
{
    // saved and reloaded
    var lib = new Library();
    Seed(lib);
    var back = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(lib))!;
    Seed(back);
    Check("C6 through System.Text.Json: a fresh library saved and loaded again still starts on Ink and is not seeded a second time (5 pens)",
          back.Pens.Count == 5 && back.Pens[0].Name == "Ink" && back.OilPenSeeded);
}

Console.WriteLine();
Console.WriteLine($"{checks} checks, {fails} failed");
return fails == 0 ? 0 : 1;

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
