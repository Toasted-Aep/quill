using Quill.Services;

namespace Quill.Models;

/// <summary>ROUND 11 (CONCEPTS-REF 59.72, the review of round 10): ONE DECISION OF WHAT THE CANVAS COPY
/// HOLDS - and the copy and the cut both use it, so they cannot disagree.
///
/// <para><b>What was wrong.</b> The copy and the cut each decided "what is selected" by themselves, and
/// in opposite orders. <c>InkSurface.CopySelection</c> copied the multi-selection first and the active
/// shape only when there was no multi-selection; <c>CutTarget.Capture</c> (round 10) took the active shape
/// first, as the Delete key does. With an active shape AND a multi-selection both set - a table clicked
/// (it is the active shape) and then "Select this row" from the canvas menu (the row's cells become the
/// multi-selection and the table stays active) - Ctrl+X copied the row's cells and deleted the TABLE,
/// which it had not copied (its cells left on the page as orphans). Round 10's check A10b asserted that
/// order as right.</para>
///
/// <para><b>The rule, in one place.</b> <see cref="Of"/>: when anything is multi-selected (a stroke, a
/// shape or a text box), THAT is the subject and the active shape is not part of it; otherwise a single
/// active shape (an image, a table, a drawn shape) is the subject; otherwise there is none. The copy
/// (<see cref="Copy"/>) clones exactly the subject's elements, and the cut
/// (<see cref="CutTarget.Capture(CanvasSubject)"/>) takes exactly the subject's elements by identity: both
/// read the one <see cref="CanvasSubject"/> that <c>InkSurface.CopySelection</c> made, so what a cut
/// deletes is what the copy cloned, by construction.</para>
///
/// <para>Pure on purpose, like <see cref="CutTarget"/>: no WinUI and no Win2D, so tools/Round10Proof runs
/// the decision, the clones and the cut over every selection state. The Delete key
/// (<c>InkSurface.DeleteSelection</c>) is NOT changed by this: it still takes the active shape first (a
/// NEW design choice for the owner, parked: CONCEPTS-REF 59.72).</para></summary>
public sealed class CanvasSubject
{
    public IReadOnlyList<PenStroke> Strokes { get; }
    public IReadOnlyList<ShapeElement> Shapes { get; }
    public IReadOnlyList<TextElement> Texts { get; }
    /// <summary>The single active shape, when it is the whole subject (nothing is multi-selected).</summary>
    public ShapeElement? Active { get; }

    private CanvasSubject(IReadOnlyList<PenStroke> strokes, IReadOnlyList<ShapeElement> shapes,
                          IReadOnlyList<TextElement> texts, ShapeElement? active)
    { Strokes = strokes; Shapes = shapes; Texts = texts; Active = active; }

    /// <summary>Nothing is selected: the copy holds nothing new and the cut deletes nothing.</summary>
    public static CanvasSubject None { get; } =
        new(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), null);

    public bool IsEmpty => Active == null && Strokes.Count == 0 && Shapes.Count == 0 && Texts.Count == 0;

    /// <summary>THE decision. The lists are copied (a snapshot by identity): clearing or changing the
    /// live selection afterwards does not change the subject.</summary>
    public static CanvasSubject Of(IEnumerable<PenStroke> selectedStrokes, IEnumerable<ShapeElement> selectedShapes,
                                   IEnumerable<TextElement> selectedTexts, ShapeElement? activeShape)
    {
        var strokes = selectedStrokes.ToList();
        var shapes = selectedShapes.ToList();
        var texts = selectedTexts.ToList();
        if (strokes.Count + shapes.Count + texts.Count > 0) return new(strokes, shapes, texts, null);
        if (activeShape != null) return new(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), activeShape);
        return None;
    }

    /// <summary>What the canvas clipboard holds after a copy: clones of exactly the subject's elements,
    /// in the subject's order. As the copy has always filled it: a multi-selection fills all three
    /// lists (an empty one stays an empty list); a single active shape fills the shape list alone and
    /// leaves the other two null.</summary>
    public sealed record Held(List<PenStroke>? Strokes, List<ShapeElement>? Shapes, List<TextElement>? Texts);

    /// <summary>Null when there is nothing to copy.</summary>
    public Held? Copy()
    {
        if (Active != null) return new Held(null, new List<ShapeElement> { CloneShape(Active) }, null);
        if (IsEmpty) return null;
        return new Held(Strokes.Select(CloneStroke).ToList(), Shapes.Select(CloneShape).ToList(), Texts.Select(CloneText).ToList());
    }

    public static PenStroke CloneStroke(PenStroke s) =>
        s.CloneWithPoints(s.Points.Select(p => new StrokePoint(p.X, p.Y, p.Pressure)).ToList());

    /// <summary>The whole element but its Id, table geometry and styling included, so a pasted table keeps
    /// its grid rather than collapsing to an empty 0x0 one.</summary>
    public static ShapeElement CloneShape(ShapeElement s) => s.Clone();

    /// <summary>The clipboard's text copy, DETACHED from its table (a pasted cell is a free box; see
    /// <see cref="TextElement.CloneAsFreeBox"/>).</summary>
    public static TextElement CloneText(TextElement t) => t.CloneAsFreeBox();
}
