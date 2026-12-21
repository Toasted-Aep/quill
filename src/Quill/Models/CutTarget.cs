using Quill.Services;

namespace Quill.Models;

/// <summary>ROUND 10 (CONCEPTS-REF 59.68, the owner's ruling of 2026-10-19): A CUT DELETES EXACTLY
/// WHAT IT COPIED.
///
/// <para><b>What was wrong.</b> A cut copies the selection and deletes it once the copy has LANDED
/// on the system clipboard (<see cref="ClipboardFlow.CutAsync"/>, round 8). The copy can take up to
/// about 600 ms when another program holds the clipboard, and the deletion was
/// <c>InkSurface.DeleteSelection</c> - which deletes whatever is selected WHEN IT RUNS. A selection
/// that changed inside that window (a click on another stroke, a new lasso) made the cut delete the
/// wrong elements, and the ones that were copied stayed on the page.</para>
///
/// <para><b>The rule now.</b> The elements are captured by IDENTITY at the key press, right after
/// the copy takes its clones (<see cref="Capture"/>); once the copy has landed,
/// <see cref="Plan"/> says what to delete: exactly those elements that are still on the page, as the
/// one undoable action the Delete key makes. An element that has since left the page (deleted by
/// hand, or the page was switched) is simply not there to delete; a padlocked one is not deleted
/// (the Delete key's own rule); anything selected since is not touched.</para>
///
/// <para>ROUND 11 (59.72): WHAT was copied is decided in one place, <see cref="CanvasSubject"/>, and
/// this captures that subject - the copy and the cut cannot disagree (round 10 had them in opposite
/// orders for an active shape plus a multi-selection).</para>
///
/// <para>Pure on purpose: it works on the page's lists and the undo actions, with no WinUI, so
/// tools/Round10Proof runs it on a real <see cref="NotePage"/>.</para></summary>
public sealed class CutTarget
{
    public IReadOnlyList<PenStroke> Strokes { get; }
    public IReadOnlyList<ShapeElement> Shapes { get; }
    public IReadOnlyList<TextElement> Texts { get; }
    /// <summary>The single active shape (an image, a table, a drawn shape), when the subject was one.</summary>
    public ShapeElement? Active { get; }

    private CutTarget(IReadOnlyList<PenStroke> strokes, IReadOnlyList<ShapeElement> shapes,
                      IReadOnlyList<TextElement> texts, ShapeElement? active)
    { Strokes = strokes; Shapes = shapes; Texts = texts; Active = active; }

    /// <summary>Nothing was selected.</summary>
    public bool IsEmpty => Active == null && Strokes.Count == 0 && Shapes.Count == 0 && Texts.Count == 0;

    /// <summary>ROUND 11 (59.72): the cut's target IS the subject of the copy it belongs to
    /// (<see cref="CanvasSubject"/>, the one decision of what a canvas copy holds), by identity: the
    /// multi-selection when anything was multi-selected, the single active shape otherwise. Round 10
    /// read the live selection here in the Delete key's order (active shape first) while the copy read
    /// it the other way round, so a cut with a table active and its row selected deleted the table it
    /// had not copied.</summary>
    public static CutTarget Capture(CanvasSubject subject)
        => subject.Active != null
            ? new CutTarget(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), subject.Active)
            : new CutTarget(subject.Strokes.ToList(), subject.Shapes.ToList(), subject.Texts.ToList(), null);

    /// <summary>The same, from the live selection lists (the surface itself goes through the subject its
    /// copy kept; this is for a caller that holds only the lists). It asks <see cref="CanvasSubject.Of"/>,
    /// the one decision.</summary>
    public static CutTarget Capture(IEnumerable<PenStroke> selectedStrokes, IEnumerable<ShapeElement> selectedShapes,
                                    IEnumerable<TextElement> selectedTexts, ShapeElement? activeShape)
        => Capture(CanvasSubject.Of(selectedStrokes, selectedShapes, selectedTexts, activeShape));

    /// <summary>What a cut deletes from <paramref name="page"/>: the action to push, and the elements
    /// it removes (so the live selection can let go of exactly those).</summary>
    public sealed record CutPlan(IPageAction Action, IReadOnlyList<PenStroke> Strokes,
                                 IReadOnlyList<ShapeElement> Shapes, IReadOnlyList<TextElement> Texts,
                                 ShapeElement? Active);

    /// <summary>Null when there is nothing to delete: none of the captured elements is on the page
    /// any more, or one of them is padlocked.</summary>
    public CutPlan? Plan(NotePage page)
    {
        if (Active != null)
        {
            int idx = page.Shapes.IndexOf(Active);
            if (idx < 0 || Active.Locked) return null;
            // TODO 8.47: a removed table takes its cells with it in the same RemoveShapesAction; report
            // them in CutPlan.Texts so DeleteCutTarget drops any stale cell selection too.
            IReadOnlyList<TextElement> tableCells = Active.Kind == ShapeKind.Table
                ? TableCellSweep.CellsOf(page, new[] { Active }).Select(c => c.Cell).ToList()
                : Array.Empty<TextElement>();
            return new CutPlan(new RemoveShapesAction(new List<(int, ShapeElement)> { (idx, Active) }),
                               Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), tableCells, Active);
        }
        var strokes = StillOnPage(Strokes, page.Strokes);
        var shapes = StillOnPage(Shapes, page.Shapes);
        var texts = StillOnPage(Texts, page.Texts);
        if (strokes.Count + shapes.Count + texts.Count == 0) return null;
        if (strokes.Any(s => s.Locked) || shapes.Any(s => s.Locked) || texts.Any(t => LayerPick.IsTextLocked(page, t))) return null;
        var extraCells = TableCellSweep.CellsOf(page, shapes, texts);
        var affectedTexts = extraCells.Count == 0 ? texts : texts.Concat(extraCells.Select(c => c.Cell)).ToList();
        return new CutPlan(BuildDeleteOrClearSelectionAction(strokes, shapes, texts), strokes, shapes, affectedTexts, null);
    }

    /// <summary>True when <paramref name="texts"/> includes at least one table
    /// cell whose owning table is NOT itself in <paramref name="shapes"/> (so
    /// Delete/Cut clears those cells' contents instead of removing them).</summary>
    public static bool HasSurvivingTableCells(
        IReadOnlyList<ShapeElement>? shapes,
        IReadOnlyList<TextElement>? texts)
    {
        if (texts == null || texts.Count == 0) return false;
        HashSet<Guid>? removedTables = null;
        if (shapes != null)
        {
            foreach (var s in shapes)
                if (s.Kind == ShapeKind.Table)
                    (removedTables ??= new HashSet<Guid>()).Add(s.Id);
        }
        foreach (var t in texts)
            if (t.TableId is Guid tid && (removedTables == null || !removedTables.Contains(tid)))
                return true;
        return false;
    }

    /// <summary>Builds the undoable action for Delete or Cut of a multi-selection:
    /// selected cells of any surviving table have their RTF contents cleared
    /// (<see cref="ClearTableCellsAction"/>) so they stay typable at once, while
    /// strokes, shapes (including whole selected tables and their cells), and free
    /// text boxes are removed (<see cref="RemoveMixedAction"/>).</summary>
    public static IPageAction BuildDeleteOrClearSelectionAction(
        IReadOnlyList<PenStroke> strokes,
        IReadOnlyList<ShapeElement> shapes,
        IReadOnlyList<TextElement> texts)
    {
        var removedTables = new HashSet<Guid>();
        foreach (var s in shapes)
            if (s.Kind == ShapeKind.Table)
                removedTables.Add(s.Id);

        var cellsToClear = new List<TextElement>();
        var textsToRemove = new List<TextElement>();
        foreach (var t in texts)
        {
            if (t.TableId is Guid tid && !removedTables.Contains(tid))
                cellsToClear.Add(t);
            else
                textsToRemove.Add(t);
        }

        if (cellsToClear.Count == 0)
            return new RemoveMixedAction(strokes.ToList(), shapes.ToList(), texts.ToList());
        if (strokes.Count == 0 && shapes.Count == 0 && textsToRemove.Count == 0)
            return new ClearTableCellsAction(cellsToClear);

        return new CompositeAction(new IPageAction[]
        {
            new RemoveMixedAction(strokes.ToList(), shapes.ToList(), textsToRemove),
            new ClearTableCellsAction(cellsToClear),
        }, "Delete selection");
    }

    /// <summary>The captured elements that are still in the page's list, in the order they were
    /// captured. By reference: two elements that look alike are two elements.</summary>
    private static List<T> StillOnPage<T>(IReadOnlyList<T> captured, IEnumerable<T> onPage) where T : class
    {
        if (captured.Count == 0) return new List<T>();
        var live = new HashSet<T>(onPage, (IEqualityComparer<T>)ReferenceEqualityComparer.Instance);
        return captured.Where(live.Contains).ToList();
    }
}
