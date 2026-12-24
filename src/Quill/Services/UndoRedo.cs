using Quill.Models;
using Windows.Foundation;

namespace Quill.Services;

public interface IPageAction
{
    string Description { get; }
    void Do(NotePage page);
    void Undo(NotePage page);
    // Whether Do/Undo can change the page's Texts (so the XAML text layer must
    // be rebuilt). Defaults to true for safety; pure ink/shape actions say false
    // so undoing a stroke no longer tears down every text box (#perf-roadmap).
    bool TouchesText => true;
    // World-space bounds of what this action touched, so undo/redo can flash a
    // highlight over the affected element (#roadmap). null = no highlight.
    Rect? AffectedBounds(NotePage page) => null;
}

// Marks an undo action that carries raster paint blobs, so the manager can cap
// the paint-undo history (OILPAINT-SPEC §6.1) by weight without ever bounding
// vector undo — vector actions carry no PaintBytes and so read as zero here.
public interface IPaintUndo
{
    long PaintBytes { get; }
}

// Bounds helpers shared by the AffectedBounds implementations (#roadmap).
internal static class ActionBounds
{
    public static Rect? Of(IEnumerable<PenStroke> strokes)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;
        foreach (var s in strokes)
        {
            if (s.Points.Count == 0) continue;
            s.GetBounds(out float x0, out float y0, out float x1, out float y1);
            any = true;
            minX = Math.Min(minX, x0); minY = Math.Min(minY, y0);
            maxX = Math.Max(maxX, x1); maxY = Math.Max(maxY, y1);
        }
        return any ? new Rect(minX, minY, maxX - minX, maxY - minY) : (Rect?)null;
    }
    public static Rect Of(ShapeElement s) =>
        new(Math.Min(s.X, s.X + s.W), Math.Min(s.Y, s.Y + s.H), Math.Abs(s.W), Math.Abs(s.H));
    public static Rect Of(TextElement t) => new(t.X, t.Y, Math.Max(60, t.Width), 40);
    public static Rect? Union(params Rect?[] rects)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;
        foreach (var r in rects)
        {
            if (r is not { } rr) continue;
            any = true;
            minX = Math.Min(minX, rr.Left); minY = Math.Min(minY, rr.Top);
            maxX = Math.Max(maxX, rr.Right); maxY = Math.Max(maxY, rr.Bottom);
        }
        return any ? new Rect(minX, minY, maxX - minX, maxY - minY) : (Rect?)null;
    }
}

public class AddStrokeAction : IPageAction
{
    public bool TouchesText => false;

    private readonly PenStroke _stroke;
    public AddStrokeAction(PenStroke stroke) => _stroke = stroke;
    public PenStroke Stroke => _stroke;   // pen-repair needs to identify its stroke
    public string Description => "Draw stroke";
    public void Do(NotePage page) => page.Strokes.Add(_stroke);
    public void Undo(NotePage page) => page.Strokes.Remove(_stroke);
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(new[] { _stroke });
}

public class AddStrokesAction : IPageAction
{
    public bool TouchesText => false;

    private readonly List<PenStroke> _strokes;
    public AddStrokesAction(List<PenStroke> strokes) => _strokes = strokes;
    public string Description => "Paste";
    public void Do(NotePage page) => page.Strokes.AddRange(_strokes);
    public void Undo(NotePage page) { foreach (var s in _strokes) page.Strokes.Remove(s); }
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_strokes);
}

public class RemoveStrokesAction : IPageAction
{
    public bool TouchesText => false;

    private readonly List<(int Index, PenStroke Stroke)> _items;
    public RemoveStrokesAction(List<(int, PenStroke)> items, string description = "Erase strokes")
    {
        _items = items;
        Description = description;
    }
    public string Description { get; }
    public void Do(NotePage page)
    {
        foreach (var (_, s) in _items) page.Strokes.Remove(s);
    }
    public void Undo(NotePage page)
    {
        foreach (var (idx, s) in _items.OrderBy(i => i.Index))
            page.Strokes.Insert(Math.Min(idx, page.Strokes.Count), s);
    }
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_items.Select(i => i.Stroke));
}

public class ReplaceStrokesAction : IPageAction
{
    public bool TouchesText => false;

    private readonly List<(int Index, PenStroke Stroke)> _removed;
    private readonly List<PenStroke> _added;
    public ReplaceStrokesAction(List<(int, PenStroke)> removed, List<PenStroke> added)
    {
        _removed = removed;
        _added = added;
    }
    public string Description => "Point erase";
    public void Do(NotePage page)
    {
        foreach (var (_, s) in _removed) page.Strokes.Remove(s);
        foreach (var s in _added) if (!page.Strokes.Contains(s)) page.Strokes.Add(s);
    }
    public void Undo(NotePage page)
    {
        foreach (var s in _added) page.Strokes.Remove(s);
        foreach (var (idx, s) in _removed.OrderBy(i => i.Index))
            page.Strokes.Insert(Math.Min(idx, page.Strokes.Count), s);
    }
    public Rect? AffectedBounds(NotePage page) =>
        ActionBounds.Union(ActionBounds.Of(_removed.Select(i => i.Stroke)), ActionBounds.Of(_added));
}

public class MoveStrokesAction : IPageAction
{
    public bool TouchesText => false;

    private readonly List<PenStroke> _strokes;
    private readonly float _dx, _dy;
    public MoveStrokesAction(List<PenStroke> strokes, float dx, float dy)
    {
        _strokes = strokes; _dx = dx; _dy = dy;
    }
    public string Description => "Move selection";
    public void Do(NotePage page) => Shift(_dx, _dy);
    public void Undo(NotePage page) => Shift(-_dx, -_dy);
    private void Shift(float dx, float dy)
    {
        foreach (var s in _strokes)
            foreach (var p in s.Points) { p.X += dx; p.Y += dy; }
    }
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_strokes);
}

public class InsertSpaceAction : IPageAction
{
    private readonly double _y;
    private readonly double _delta;
    private List<PenStroke>? _strokes;
    private List<TextElement>? _texts;
    public InsertSpaceAction(double y, double delta) { _y = y; _delta = delta; }
    public string Description => _delta >= 0 ? "Insert space" : "Remove space";
    public bool TouchesText => _texts == null || _texts.Count > 0;
    public void Do(NotePage page)
    {
        _strokes ??= page.Strokes.Where(s => s.Points.Count > 0 && s.MinY >= _y).ToList();
        _texts ??= page.Texts.Where(t => t.Y >= _y).ToList();
        Shift(_delta);
    }
    public void Undo(NotePage page) => Shift(-_delta);
    private void Shift(double d)
    {
        if (_strokes != null)
            foreach (var s in _strokes)
                foreach (var p in s.Points) p.Y += (float)d;
        if (_texts != null)
            foreach (var t in _texts) t.Y += d;
    }
}

public class AddShapeAction : IPageAction
{
    public bool TouchesText => false;

    private readonly ShapeElement _shape;
    public AddShapeAction(ShapeElement shape) => _shape = shape;
    public string Description => "Insert shape";
    public void Do(NotePage page) => page.Shapes.Add(_shape);
    public void Undo(NotePage page) => page.Shapes.Remove(_shape);
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_shape);
}

/// <summary>TABLE DELETE (owner ruling 2026-12-20, TODO 8.47): A DELETED TABLE TAKES ITS CELLS WITH IT.
/// A table is one object split across two lists (its frame in Shapes, its cells in Texts). The frame
/// alone going left every cell's text on the page as free text. So the cells of every table among the
/// removed shapes go in the SAME action: Do removes them with the frame, Undo puts frame and cells back
/// (the very objects - text, formatting, row heights - never copies) in one step.</summary>
internal static class TableCellSweep
{
    /// <summary>The cells (index on the page, cell) of every table among <paramref name="shapes"/>, except
    /// those in <paramref name="alreadyTaken"/> (a caller that removes some of them itself).</summary>
    public static List<(int Index, TextElement Cell)> CellsOf(NotePage page, IEnumerable<ShapeElement> shapes,
                                                              IEnumerable<TextElement>? alreadyTaken = null)
    {
        var found = new List<(int, TextElement)>();
        var ids = new HashSet<Guid>();
        foreach (var s in shapes) if (s.Kind == ShapeKind.Table) ids.Add(s.Id);
        if (ids.Count == 0) return found;
        var skip = alreadyTaken == null ? null : new HashSet<TextElement>(alreadyTaken);
        for (int i = 0; i < page.Texts.Count; i++)
        {
            var t = page.Texts[i];
            if (t.TableId is Guid g && ids.Contains(g) && (skip == null || !skip.Contains(t))) found.Add((i, t));
        }
        return found;
    }

    public static bool HasTable(IEnumerable<ShapeElement> shapes) => shapes.Any(s => s.Kind == ShapeKind.Table);

    public static void Restore(NotePage page, List<(int Index, TextElement Cell)> cells)
    {
        foreach (var (idx, c) in cells.OrderBy(x => x.Index))
            page.Texts.Insert(Math.Clamp(idx, 0, page.Texts.Count), c);
    }
}

public class RemoveShapesAction : IPageAction
{
    // A table among the shapes takes its cells (Texts) with it, so the text layer must be rebuilt.
    public bool TouchesText => TableCellSweep.HasTable(_items.Select(i => i.Shape));

    private readonly List<(int Index, ShapeElement Shape)> _items;
    // the cells that went with the tables; Do finds them again each time, so a Redo takes exactly what is there
    private List<(int Index, TextElement Cell)> _cells = new();
    public RemoveShapesAction(List<(int, ShapeElement)> items) => _items = items;
    public string Description => "Delete shape";
    public void Do(NotePage page)
    {
        _cells = TableCellSweep.CellsOf(page, _items.Select(i => i.Shape));
        foreach (var (_, s) in _items) page.Shapes.Remove(s);
        foreach (var (_, c) in _cells) page.Texts.Remove(c);
    }
    public void Undo(NotePage page)
    {
        foreach (var (idx, s) in _items.OrderBy(i => i.Index))
            page.Shapes.Insert(Math.Min(idx, page.Shapes.Count), s);
        TableCellSweep.Restore(page, _cells);
    }
    public Rect? AffectedBounds(NotePage page) =>
        ActionBounds.Union(_items.Select(i => (Rect?)ActionBounds.Of(i.Shape)).ToArray());
}

public class MoveResizeShapeAction : IPageAction
{
    public bool TouchesText => _shape.Kind == ShapeKind.Table;

    private readonly ShapeElement _shape;
    public ShapeElement Shape => _shape;
    private readonly (double X, double Y, double W, double H) _from, _to;
    public MoveResizeShapeAction(ShapeElement shape,
        (double, double, double, double) from, (double, double, double, double) to)
    {
        _shape = shape; _from = from; _to = to;
    }
    public string Description => "Adjust shape";
    public void Do(NotePage page) => Apply(_to);
    public void Undo(NotePage page) => Apply(_from);
    private void Apply((double X, double Y, double W, double H) v)
    {
        _shape.X = v.X; _shape.Y = v.Y; _shape.W = v.W; _shape.H = v.H;
    }
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_shape);
}

public class RotateShapeAction : IPageAction
{
    // tables carry cell text boxes that must re-place on rotation (#tablerot)
    public bool TouchesText => true;

    private readonly ShapeElement _s;
    private readonly double _from, _to;
    public RotateShapeAction(ShapeElement s, double from, double to) { _s = s; _from = from; _to = to; }
    public string Description => "Rotate";
    public void Do(NotePage page) => _s.Rotation = _to;
    public void Undo(NotePage page) => _s.Rotation = _from;
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_s);
}

public class AddTextAction : IPageAction
{
    private readonly TextElement _text;
    public TextElement Text => _text;
    public AddTextAction(TextElement text) => _text = text;
    public string Description => "Add text box";
    public void Do(NotePage page) => page.Texts.Add(_text);
    public void Undo(NotePage page) => page.Texts.Remove(_text);
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_text);
}

public class RemoveTextAction : IPageAction
{
    private readonly TextElement _text;
    private int _index;
    public RemoveTextAction(TextElement text) => _text = text;
    public string Description => "Delete text box";
    public void Do(NotePage page)
    {
        _index = page.Texts.IndexOf(_text);
        page.Texts.Remove(_text);
    }
    public void Undo(NotePage page) =>
        page.Texts.Insert(Math.Clamp(_index, 0, page.Texts.Count), _text);
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_text);
}

public class MoveTextAction : IPageAction
{
    private readonly TextElement _text;
    private readonly double _fx, _fy, _tx, _ty;
    public MoveTextAction(TextElement text, double fromX, double fromY, double toX, double toY)
    {
        _text = text; _fx = fromX; _fy = fromY; _tx = toX; _ty = toY;
    }
    public string Description => "Move text box";
    public void Do(NotePage page) { _text.X = _tx; _text.Y = _ty; }
    public void Undo(NotePage page) { _text.X = _fx; _text.Y = _fy; }
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_text);
}

// Bundles several actions into one undo/redo step (e.g. moving a mixed
// selection of strokes, shapes and text boxes together).
public class CompositeAction : IPageAction, IPaintUndo
{
    private readonly List<IPageAction> _actions;
    public IReadOnlyList<IPageAction> Actions => _actions;
    public CompositeAction(IEnumerable<IPageAction> actions, string description)
    {
        _actions = actions.ToList();
        Description = description;
    }
    public string Description { get; }
    public bool TouchesText => _actions.Any(a => a.TouchesText);
    // A composite (e.g. the eraser's vector+paint bundle) weighs whatever paint
    // its children hold, so it is trimmed on the same budget as a lone paint action.
    public long PaintBytes => _actions.Sum(a => (a as IPaintUndo)?.PaintBytes ?? 0);
    public void Do(NotePage page) { foreach (var a in _actions) a.Do(page); }
    public void Undo(NotePage page) { for (int i = _actions.Count - 1; i >= 0; i--) _actions[i].Undo(page); }
    public Rect? AffectedBounds(NotePage page) =>
        ActionBounds.Union(_actions.Select(a => a.AffectedBounds(page)).ToArray());
}

// Moves a set of shapes by a delta (used in mixed-selection moves).
public class MoveShapesAction : IPageAction
{
    public bool TouchesText => false;

    private readonly List<ShapeElement> _shapes;
    private readonly double _dx, _dy;
    public MoveShapesAction(List<ShapeElement> shapes, double dx, double dy)
    {
        _shapes = shapes; _dx = dx; _dy = dy;
    }
    public string Description => "Move shapes";
    public void Do(NotePage page) => Shift(_dx, _dy);
    public void Undo(NotePage page) => Shift(-_dx, -_dy);
    private void Shift(double dx, double dy)
    {
        foreach (var s in _shapes) { s.X += dx; s.Y += dy; }
    }
    public Rect? AffectedBounds(NotePage page) =>
        ActionBounds.Union(_shapes.Select(s => (Rect?)ActionBounds.Of(s)).ToArray());
}

// Moves a set of text boxes by a delta.
public class MoveTextsAction : IPageAction
{
    private readonly List<TextElement> _texts;
    private readonly double _dx, _dy;
    public MoveTextsAction(List<TextElement> texts, double dx, double dy)
    {
        _texts = texts; _dx = dx; _dy = dy;
    }
    public string Description => "Move text";
    public void Do(NotePage page) => Shift(_dx, _dy);
    public void Undo(NotePage page) => Shift(-_dx, -_dy);
    private void Shift(double dx, double dy)
    {
        foreach (var t in _texts) { t.X += dx; t.Y += dy; }
    }
    public Rect? AffectedBounds(NotePage page) =>
        ActionBounds.Union(_texts.Select(t => (Rect?)ActionBounds.Of(t)).ToArray());
}

// Adds a batch of strokes, shapes and texts (used by mixed paste).
public class AddMixedAction : IPageAction
{
    private readonly List<PenStroke> _strokes;
    private readonly List<ShapeElement> _shapes;
    private readonly List<TextElement> _texts;
    public AddMixedAction(List<PenStroke> strokes, List<ShapeElement> shapes, List<TextElement> texts)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts;
    }
    public string Description => "Paste";
    public bool TouchesText => _texts.Count > 0;
    public void Do(NotePage page)
    {
        page.Strokes.AddRange(_strokes);
        page.Shapes.AddRange(_shapes);
        page.Texts.AddRange(_texts);
    }
    public void Undo(NotePage page)
    {
        foreach (var s in _strokes) page.Strokes.Remove(s);
        foreach (var s in _shapes) page.Shapes.Remove(s);
        foreach (var t in _texts) page.Texts.Remove(t);
    }
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Union(
        ActionBounds.Of(_strokes),
        ActionBounds.Union(_shapes.Select(s => (Rect?)ActionBounds.Of(s)).ToArray()),
        ActionBounds.Union(_texts.Select(t => (Rect?)ActionBounds.Of(t)).ToArray()));
}

// Removes a batch of strokes, shapes and texts (used by mixed delete).
public class RemoveMixedAction : IPageAction
{
    private readonly List<PenStroke> _strokes;
    private readonly List<ShapeElement> _shapes;
    private readonly List<TextElement> _texts;
    // pre-removal indices captured in Do so Undo restores strokes, shapes, selected texts and swept table cells in exact z-order
    private List<(int Index, PenStroke Item)> _removedStrokes = new();
    private List<(int Index, ShapeElement Item)> _removedShapes = new();
    private List<(int Index, TextElement Cell)> _removedTexts = new();
    public RemoveMixedAction(List<PenStroke> strokes, List<ShapeElement> shapes, List<TextElement> texts)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts;
    }
    public string Description => "Delete selection";
    // a table among the shapes takes ALL its cells with it (owner ruling 2026-12-20, TODO 8.47), selected or not
    public bool TouchesText => _texts.Count > 0 || TableCellSweep.HasTable(_shapes);
    public void Do(NotePage page)
    {
        _removedStrokes.Clear();
        _removedShapes.Clear();
        _removedTexts.Clear();
        var strokeSet = new HashSet<PenStroke>(_strokes);
        var shapeSet = new HashSet<ShapeElement>(_shapes);
        var textSet = new HashSet<TextElement>(_texts);
        var extraCells = TableCellSweep.CellsOf(page, _shapes, _texts);
        foreach (var (_, c) in extraCells) textSet.Add(c);
        for (int i = 0; i < page.Strokes.Count; i++)
            if (strokeSet.Contains(page.Strokes[i])) _removedStrokes.Add((i, page.Strokes[i]));
        for (int i = 0; i < page.Shapes.Count; i++)
            if (shapeSet.Contains(page.Shapes[i])) _removedShapes.Add((i, page.Shapes[i]));
        for (int i = 0; i < page.Texts.Count; i++)
            if (textSet.Contains(page.Texts[i])) _removedTexts.Add((i, page.Texts[i]));
        foreach (var (_, s) in _removedStrokes) page.Strokes.Remove(s);
        foreach (var (_, s) in _removedShapes) page.Shapes.Remove(s);
        foreach (var (_, t) in _removedTexts) page.Texts.Remove(t);
    }
    public void Undo(NotePage page)
    {
        foreach (var (idx, s) in _removedStrokes) page.Strokes.Insert(Math.Clamp(idx, 0, page.Strokes.Count), s);
        foreach (var (idx, s) in _removedShapes) page.Shapes.Insert(Math.Clamp(idx, 0, page.Shapes.Count), s);
        TableCellSweep.Restore(page, _removedTexts);
    }
    public Rect? AffectedBounds(NotePage page) => ActionBounds.Union(
        ActionBounds.Of(_strokes),
        ActionBounds.Union(_shapes.Select(s => (Rect?)ActionBounds.Of(s)).ToArray()),
        ActionBounds.Union(_texts.Select(t => (Rect?)ActionBounds.Of(t)).ToArray()));
}

// Clears the RTF contents of selected table cells without removing the cell
// TextElements from the page, so emptied cells stay typable at once and Undo
// restores each cell's prior RTF verbatim.
public class ClearTableCellsAction : IPageAction
{
    private readonly List<(TextElement Cell, string BeforeRtf)> _cells;
    public ClearTableCellsAction(IEnumerable<TextElement> cells)
    {
        _cells = cells.Select(c => (c, c.Rtf ?? "")).ToList();
    }
    public IReadOnlyList<TextElement> Cells => _cells.Select(x => x.Cell).ToList();
    public string Description => "Clear table cells";
    public bool TouchesText => _cells.Count > 0;
    public void Do(NotePage page)
    {
        foreach (var (cell, _) in _cells) cell.Rtf = "";
    }
    public void Undo(NotePage page)
    {
        foreach (var (cell, before) in _cells) cell.Rtf = before;
    }
    public Rect? AffectedBounds(NotePage page) =>
        ActionBounds.Union(_cells.Select(x => (Rect?)ActionBounds.Of(x.Cell)).ToArray());
}

// Repositions table cell text boxes after their table moves or resizes (#40).
public class RepositionTextsAction : IPageAction
{
    private readonly List<(TextElement T, double FromX, double FromY, double ToX, double ToY)> _items;
    public RepositionTextsAction(List<(TextElement, double, double, double, double)> items) => _items = items;
    public string Description => "Reflow table";
    public void Do(NotePage page) { foreach (var (t, _, _, tx, ty) in _items) { t.X = tx; t.Y = ty; } }
    public void Undo(NotePage page) { foreach (var (t, fx, fy, _, _) in _items) { t.X = fx; t.Y = fy; } }
}

// Changes a table's grid dimensions undoably (#40).
public class TableGridAction : IPageAction
{
    private readonly ShapeElement _s;
    public ShapeElement Table => _s;
    private readonly int _fr, _fc, _tr, _tc;
    public TableGridAction(ShapeElement s, int fromRows, int fromCols, int toRows, int toCols)
    {
        _s = s; _fr = fromRows; _fc = fromCols; _tr = toRows; _tc = toCols;
    }
    public string Description => "Resize table grid";
    public void Do(NotePage page) { _s.TRows = _tr; _s.TCols = _tc; }
    public void Undo(NotePage page) { _s.TRows = _fr; _s.TCols = _fc; }
}

// Changes a table's column widths / row heights (and outer size) undoably (#49).
public class TableLayoutAction : IPageAction
{
    private readonly ShapeElement _s;
    public ShapeElement Table => _s;
    private readonly List<double> _fcw, _frh, _tcw, _trh;
    private readonly double _fw, _fh, _tw, _th;
    public TableLayoutAction(ShapeElement s,
        List<double> fromColW, List<double> fromRowH, double fromW, double fromH,
        List<double> toColW, List<double> toRowH, double toW, double toH)
    {
        _s = s;
        _fcw = fromColW.ToList(); _frh = fromRowH.ToList(); _fw = fromW; _fh = fromH;
        _tcw = toColW.ToList(); _trh = toRowH.ToList(); _tw = toW; _th = toH;
    }
    public string Description => "Resize table cells";
    public void Do(NotePage page) { _s.TColW = _tcw.ToList(); _s.TRowH = _trh.ToList(); _s.W = _tw; _s.H = _th; }
    public void Undo(NotePage page) { _s.TColW = _fcw.ToList(); _s.TRowH = _frh.ToList(); _s.W = _fw; _s.H = _fh; }
}

// Shifts table cells' row/column indices (used when inserting/deleting) (#49).
public class ShiftTableCellsAction : IPageAction
{
    private readonly List<TextElement> _cells;
    private readonly int _dRow, _dCol;
    public ShiftTableCellsAction(List<TextElement> cells, int dRow, int dCol)
    {
        _cells = cells; _dRow = dRow; _dCol = dCol;
    }
    public string Description => "Reindex table cells";
    public void Do(NotePage page) { foreach (var c in _cells) { c.TableRow += _dRow; c.TableCol += _dCol; } }
    public void Undo(NotePage page) { foreach (var c in _cells) { c.TableRow -= _dRow; c.TableCol -= _dCol; } }
}

// Uniformly scales a mixed selection about an anchor point (#54).
// Snapshots the original geometry, so Undo restores it exactly.
public class ScaleMixedAction : IPageAction
{
    private readonly List<(PenStroke S, float[] Xs, float[] Ys)> _strokes;
    private readonly List<(ShapeElement S, double X, double Y, double W, double H)> _shapes;
    public IEnumerable<ShapeElement> Shapes => _shapes.Select(x => x.S);
    private readonly List<(TextElement T, double X, double Y, double W)> _texts;
    private readonly float _ax, _ay, _factor;
    // 17.9's Scale is "on/off, and STRETCH", so the factor is per axis. The
    // parameter is optional and defaults to the uniform case, which is why every
    // existing caller is untouched and an old undo entry cannot change meaning.
    private readonly float _factorY;
    public ScaleMixedAction(List<(PenStroke, float[], float[])> strokes,
                            List<(ShapeElement, double, double, double, double)> shapes,
                            List<(TextElement, double, double, double)> texts,
                            float ax, float ay, float factor, float factorY = float.NaN)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts;
        _ax = ax; _ay = ay; _factor = factor;
        _factorY = float.IsNaN(factorY) ? factor : factorY;
    }
    public string Description => "Scale selection";
    public bool TouchesText => _texts.Count > 0 || _shapes.Any(x => x.S.Kind == ShapeKind.Table);
    public void Do(NotePage page) => Apply(_factor, _factorY);
    public void Undo(NotePage page) => Apply(1f, 1f);
    private void Apply(float f, float g)
    {
        foreach (var (s, xs, ys) in _strokes)
            for (int i = 0; i < s.Points.Count && i < xs.Length; i++)
            {
                s.Points[i].X = _ax + (xs[i] - _ax) * f;
                s.Points[i].Y = _ay + (ys[i] - _ay) * g;
            }
        foreach (var (s, x, y, w, h) in _shapes)
        {
            s.X = _ax + (x - _ax) * f;
            s.Y = _ay + (y - _ay) * g;
            s.W = w * f;
            s.H = h * g;
        }
        foreach (var (t, x, y, w) in _texts)
        {
            // A text box reflows: it has a width and no height, so the y factor
            // MOVES it and only the x factor resizes it. Same rule as the live
            // drag in InkSurface.ApplyScaleLive, and it has to be, or the commit
            // would put the box somewhere other than where the user watched it
            // go - which is the failure the two-copies-of-the-arithmetic shape
            // of this file makes easy and this comment exists to prevent.
            t.X = _ax + (x - _ax) * f;
            t.Y = _ay + (y - _ay) * g;
            t.Width = Math.Max(60, w * f);
        }
    }
}

/// <summary>CONCEPTS-REF 16.2: the selection bar's flip-horizontal and
/// flip-vertical, for a selection of any mixture of kinds.
///
/// <para><b>Its own inverse.</b> Mirroring about a fixed axis twice is the
/// identity, so Do and Undo are the same call and there is no snapshot to hold
/// or to get out of step with the page. That is worth more than it looks: the
/// alternative - storing every original coordinate, as
/// <see cref="ScaleMixedAction"/> must - keeps a second copy of every point in
/// the selection alive in the undo stack for as long as the page is open.</para>
///
/// <para>The axis is captured at construction from the selection's bounds and
/// never recomputed, because undoing must mirror about the SAME line the flip
/// used, not about wherever the selection's bounds happen to be later.</para></summary>
public class MirrorMixedAction : IPageAction
{
    private readonly List<PenStroke> _strokes;
    private readonly List<ShapeElement> _shapes;
    private readonly List<TextElement> _texts;
    private readonly double _axis;
    private readonly bool _horizontal;

    public MirrorMixedAction(List<PenStroke> strokes, List<ShapeElement> shapes,
                             List<TextElement> texts, double axis, bool horizontal)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts;
        _axis = axis; _horizontal = horizontal;
    }

    public string Description => _horizontal ? "Flip horizontal" : "Flip vertical";
    public bool TouchesText => _texts.Count > 0;
    public void Do(NotePage page) => Apply();
    public void Undo(NotePage page) => Apply();

    private void Apply()
    {
        double a2 = _axis * 2;
        foreach (var s in _strokes)
            foreach (var p in s.Points)
            {
                if (_horizontal) p.X = (float)(a2 - p.X);
                else p.Y = (float)(a2 - p.Y);
            }
        foreach (var s in _shapes)
        {
            // X/Y is the top-left of the bounds for every kind except Line, where
            // it is the START point and W/H are a SIGNED delta. Mirroring the
            // start and negating the delta is right for both readings at once:
            // for a box, X + W is the far edge, and reflecting the far edge to
            // become the near one is exactly what a flip does.
            if (_horizontal) { s.X = a2 - s.X - s.W; s.W = s.W; }
            else { s.Y = a2 - s.Y - s.H; s.H = s.H; }
            // A rotation reflects too, or a tilted shape would come back tilted
            // the same way and the flip would look like a translation.
            if (Math.Abs(s.Rotation) > 0.001) s.Rotation = -s.Rotation;
        }
        foreach (var t in _texts)
        {
            // Text is NOT mirrored glyph-for-glyph - reversed writing is not what
            // "flip" means for a text box. Its BOX is reflected so it lands where
            // the mirrored layout puts it, and it stays readable.
            if (_horizontal) t.X = a2 - t.X - Math.Max(60, t.Width);
            else t.Y = a2 - t.Y - 40;
            if (Math.Abs(t.Rotation) > 0.001) t.Rotation = -t.Rotation;
        }
    }

    public Rect? AffectedBounds(NotePage page) => ActionBounds.Union(
        ActionBounds.Of(_strokes),
        _shapes.Count > 0 ? ActionBounds.Union(_shapes.Select(s => (Rect?)ActionBounds.Of(s)).ToArray()) : null,
        _texts.Count > 0 ? ActionBounds.Union(_texts.Select(t => (Rect?)ActionBounds.Of(t)).ToArray()) : null);
}

/// <summary>CONCEPTS-REF 16.2's bottom row: Rotate. A quarter turn clockwise
/// about the selection's centre, for a selection of any mixture of kinds.
///
/// <para>Undo turns the other way rather than restoring a snapshot, for the same
/// reason <see cref="MirrorMixedAction"/> holds none: four presses return the
/// selection to where it started EXACTLY, because a quarter turn about a fixed
/// centre is exact in floating point for the axis-swap form used here (the
/// coordinates are exchanged and negated, never multiplied by a sine).</para></summary>
public class RotateQuarterMixedAction : IPageAction
{
    private readonly List<PenStroke> _strokes;
    private readonly List<ShapeElement> _shapes;
    private readonly List<TextElement> _texts;
    private readonly double _cx, _cy;
    // 17.11's rotate tool turns BOTH ways. One flag rather than three clockwise
    // turns for one anticlockwise one: three turns is three undo entries for a
    // gesture the user made once, and the arithmetic below is already symmetric
    // - Undo has always been the opposite turn.
    private readonly bool _cw;

    public RotateQuarterMixedAction(List<PenStroke> strokes, List<ShapeElement> shapes,
                                    List<TextElement> texts, double cx, double cy,
                                    bool clockwise = true)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts;
        _cx = cx; _cy = cy; _cw = clockwise;
    }

    public string Description => "Rotate selection";
    public bool TouchesText => _texts.Count > 0;
    public void Do(NotePage page) => Apply(_cw);
    public void Undo(NotePage page) => Apply(!_cw);

    private (double X, double Y) Turn(double x, double y, bool cw)
    {
        double dx = x - _cx, dy = y - _cy;
        return cw ? (_cx - dy, _cy + dx) : (_cx + dy, _cy - dx);
    }

    private void Apply(bool cw)
    {
        foreach (var s in _strokes)
            foreach (var p in s.Points)
            {
                var (nx, ny) = Turn(p.X, p.Y, cw);
                p.X = (float)nx; p.Y = (float)ny;
            }
        foreach (var s in _shapes)
        {
            // Turn the corner that BECOMES the new top-left, then swap the
            // extents. Taking the stored X/Y through the turn instead would put
            // a box a width away from where the user watched it go.
            double x0 = Math.Min(s.X, s.X + s.W), y0 = Math.Min(s.Y, s.Y + s.H);
            double w = Math.Abs(s.W), h = Math.Abs(s.H);
            var (nx, ny) = cw ? Turn(x0, y0 + h, true) : Turn(x0 + w, y0, false);
            s.X = nx; s.Y = ny; s.W = h; s.H = w;
            s.Rotation += cw ? 90 : -90;
            if (s.Rotation >= 360) s.Rotation -= 360;
            if (s.Rotation <= -360) s.Rotation += 360;
        }
        foreach (var t in _texts)
        {
            double w = Math.Max(60, t.Width), h = 40;
            var (nx, ny) = cw ? Turn(t.X, t.Y + h, true) : Turn(t.X + w, t.Y, false);
            t.X = nx; t.Y = ny;
            // The box does NOT swap width for height: a text box's height comes
            // from its wrapped content, so trading them would reflow the text and
            // a second press would not put it back.
            t.Rotation += cw ? 90 : -90;
            if (t.Rotation >= 360) t.Rotation -= 360;
            if (t.Rotation <= -360) t.Rotation += 360;
        }
    }
}

/// <summary>CONCEPTS-REF 17.11a requirement 2: <i>"I want every rotatable object
/// to freely rotate."</i> An ARBITRARY angle about an arbitrary pivot, for a
/// selection of any mixture of kinds.
///
/// <para><b>This is what the rotate tool's sweep commits now.</b> 17.11a's
/// reason for quarter steps was that <c>TextElement</c> "is an axis-aligned box
/// and takes no rotation at all" - a claim that was false when it was written
/// and is corrected in CONCEPTS-REF 17.11a.1. The field has been there since
/// #20: the Win2D path draws it, the editing overlay carries it as a
/// RenderTransform, and its grip bar has had a free-drag rotate handle all
/// along. So the third subject kind honours an arbitrary angle and the reason
/// for rounding to 90 is gone. <see cref="RotateQuarterMixedAction"/> STAYS: it
/// is what the mode bar's Rotate BUTTON commits, and a discrete quarter turn is
/// a different thing to want than a free drag, not a degraded one.</para>
///
/// <para><b>Why the before-state is held for shapes and text but not for ink.</b>
/// A free angle is a sine and a cosine, so unlike the quarter turn it is not
/// exactly invertible in floating point. A shape or a text box is three numbers
/// and a selection holds a handful of them, so the exact before-state is simply
/// kept - an angle that crept a fraction of a degree per undo would eventually
/// be a visible tilt on a box nobody touched. A stroke is thousands of points,
/// and a copy of all of them per action would put the undo stack in the same
/// size class as the page; ink is turned back by the opposite rotation instead,
/// whose error is a rounding step of a float per cycle and is orders below the
/// width of the thinnest nib at any zoom this app offers.</para></summary>
public class RotateFreeMixedAction : IPageAction
{
    /// <summary>A text box and the RENDERED size it was turned about.
    ///
    /// <para>A text box's height is not in the model - it comes from the wrapped
    /// content, and only the live XAML container knows it. So the caller
    /// measures once and the action HOLDS that measurement: reading it again on
    /// undo could give a different number (the text layer may have been rebuilt,
    /// or the box re-wrapped) and the box would come back a few units from where
    /// it left.</para></summary>
    public readonly record struct SizedText(TextElement T, double W, double H);

    private readonly List<PenStroke> _strokes;
    private readonly List<ShapeElement> _shapes;
    private readonly List<SizedText> _texts;
    private readonly double _cx, _cy;
    private readonly double _deg;
    private readonly List<(double X, double Y, double Rot)> _shapeFrom = new();
    private readonly List<(double X, double Y, double Rot)> _textFrom = new();

    public RotateFreeMixedAction(List<PenStroke> strokes, List<ShapeElement> shapes,
                                 List<SizedText> texts, double cx, double cy, double degrees)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts;
        _cx = cx; _cy = cy; _deg = degrees;
        foreach (var s in _shapes) _shapeFrom.Add((s.X, s.Y, s.Rotation));
        foreach (var e in _texts) _textFrom.Add((e.T.X, e.T.Y, e.T.Rotation));
    }

    public string Description => "Rotate selection";
    public bool TouchesText => _texts.Count > 0;

    /// <summary>The angle committed, in degrees. The drag reads it back so a
    /// gesture that ended where it started can be dropped rather than pushed -
    /// an undo entry for a rotation of nothing is noise in the stack.</summary>
    public double Degrees => _deg;

    private (double X, double Y) Turn(double x, double y, double cos, double sin)
    {
        double dx = x - _cx, dy = y - _cy;
        return (_cx + dx * cos - dy * sin, _cy + dx * sin + dy * cos);
    }

    public void Do(NotePage page)
    {
        double r = _deg * Math.PI / 180.0;
        double cos = Math.Cos(r), sin = Math.Sin(r);
        SpinInk(cos, sin);
        for (int i = 0; i < _shapes.Count; i++)
        {
            var s = _shapes[i];
            var f = _shapeFrom[i];
            // A shape renders as its box turned about the box's OWN centre, so a
            // rotation about an outside pivot is exactly two things: carry the
            // centre round the pivot, and add the angle. W and H are untouched -
            // the quarter turn's extent swap has no meaning at 37 degrees, and
            // the renderer would double-count it.
            double hw = s.W / 2, hh = s.H / 2;
            var (nx, ny) = Turn(f.X + hw, f.Y + hh, cos, sin);
            s.X = nx - hw; s.Y = ny - hh;
            s.Rotation = Wrap(f.Rot + _deg);
        }
        for (int i = 0; i < _texts.Count; i++)
        {
            var e = _texts[i];
            var f = _textFrom[i];
            // The same arithmetic, and it is only right because a text box turns
            // about its own centre too - RenderTransformOrigin 0.5,0.5 on the
            // container, mirrored by the Win2D path. A box that rotated about its
            // top-left would need the CORNER carried instead of the centre.
            double hw = e.W / 2, hh = e.H / 2;
            var (nx, ny) = Turn(f.X + hw, f.Y + hh, cos, sin);
            e.T.X = nx - hw; e.T.Y = ny - hh;
            e.T.Rotation = Wrap(f.Rot + _deg);
        }
    }

    public void Undo(NotePage page)
    {
        double r = -_deg * Math.PI / 180.0;
        SpinInk(Math.Cos(r), Math.Sin(r));
        for (int i = 0; i < _shapes.Count; i++)
        {
            var f = _shapeFrom[i];
            _shapes[i].X = f.X; _shapes[i].Y = f.Y; _shapes[i].Rotation = f.Rot;
        }
        for (int i = 0; i < _texts.Count; i++)
        {
            var f = _textFrom[i];
            _texts[i].T.X = f.X; _texts[i].T.Y = f.Y; _texts[i].T.Rotation = f.Rot;
        }
    }

    private void SpinInk(double cos, double sin)
    {
        foreach (var s in _strokes)
            foreach (var p in s.Points)
            {
                var (nx, ny) = Turn(p.X, p.Y, cos, sin);
                p.X = (float)nx; p.Y = (float)ny;
            }
    }

    /// <summary>Into (-180, 180], the same window
    /// <c>InkSurface.WrapDegrees</c> keeps the page angle in, so a stored object
    /// angle and a stored page angle read the same way.</summary>
    private static double Wrap(double deg)
    {
        deg %= 360;
        if (deg > 180) deg -= 360;
        if (deg <= -180) deg += 360;
        return deg;
    }

    public Rect? AffectedBounds(NotePage page) => ActionBounds.Union(
        ActionBounds.Of(_strokes),
        _shapes.Count > 0 ? ActionBounds.Union(_shapes.Select(s => (Rect?)ActionBounds.Of(s)).ToArray()) : null,
        _texts.Count > 0 ? ActionBounds.Union(_texts.Select(e => (Rect?)ActionBounds.Of(e.T)).ToArray()) : null);
}

/// <summary>CONCEPTS-REF 16.9: "the controls stay usable and EDITING THEM EDITS
/// THE SELECTION." The dial's size / stability / opacity / colour, written to a
/// selection of strokes instead of to the active pen.
///
/// <para>One action per property rather than one per stroke, so a scrub across
/// the dial does not bury the undo stack.</para></summary>
public class RestyleStrokesAction : IPageAction
{
    public enum Field { Size, Stability, Opacity, Colour }

    private readonly List<PenStroke> _strokes;
    private readonly Field _field;
    private readonly List<(float Size, float Sens, float? Opacity, string Colour)> _before = new();
    private readonly float _value;
    private readonly string _colour;

    public RestyleStrokesAction(List<PenStroke> strokes, Field field, float value, string colour = "")
    {
        _strokes = strokes; _field = field; _value = value; _colour = colour;
        foreach (var s in strokes) _before.Add((s.Size, s.Sens, s.Opacity, s.Color));
    }

    public string Description => _field switch
    {
        Field.Size => "Stroke size",
        Field.Stability => "Stroke stability",
        Field.Opacity => "Stroke opacity",
        _ => "Stroke colour",
    };
    public bool TouchesText => false;

    public void Do(NotePage page)
    {
        foreach (var s in _strokes)
            switch (_field)
            {
                case Field.Size: s.Size = _value; break;
                case Field.Stability: s.Sens = _value; break;
                // null IS the opaque value on the wire (see PenStroke.Opacity):
                // writing 1f instead would add a field to every restyled stroke
                // in a 53 MB library for no change in appearance.
                case Field.Opacity: s.Opacity = _value >= 0.999f ? null : _value; break;
                default: s.Color = _colour; break;
            }
    }

    public void Undo(NotePage page)
    {
        for (int i = 0; i < _strokes.Count && i < _before.Count; i++)
        {
            var b = _before[i];
            _strokes[i].Size = b.Size;
            _strokes[i].Sens = b.Sens;
            _strokes[i].Opacity = b.Opacity;
            _strokes[i].Color = b.Colour;
        }
    }

    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_strokes);
}

/// <summary>CONCEPTS-REF 25: RestyleStrokesAction's opposite number for typed
/// text. One colour across each whole box - 25.3 argues why the unit is the box
/// and not the run.
///
/// <para><b>It restores the RTF as well as the field, and that is not
/// belt-and-braces.</b> InkSurface.BuildTextUi stamps a box's TextColor across
/// its whole document, so a box that HAS a colour has that colour written into
/// its RTF the moment it is rebuilt. Undoing back to "no colour of its own"
/// therefore has to put the words back the way they were, or the field would say
/// null while the document still said red - the box would keep showing red while
/// the canvas and both exporters went back to the page's ink. That is precisely
/// the on-screen/in-file split 25 exists to close, so the RTF is captured
/// here.</para>
///
/// <para>TouchesText is TRUE: the live text is a XAML overlay, and only a
/// rebuild re-reads what this changed.</para>
///
/// <para><b>78.2: undo takes back the COLOUR, never the words.</b> Typing in a
/// box is not on this history, so by the time this is undone the box may hold
/// words the captured RTF does not. The captured RTF goes back only while it is
/// still the same document but for its colours; otherwise the document stays as
/// it is and only the colour this action wrote is taken off it
/// (<see cref="RtfColourUndo"/>).</para></summary>
public class RecolourTextsAction : IPageAction
{
    private readonly List<TextElement> _texts;
    private readonly List<(string? Colour, string Rtf)> _before = new();
    private readonly string? _to;
    private readonly string? _pageInk;

    /// <param name="pageInk">The ink a box with no colour of its own is written in on
    /// this page, for an undo that has to take the colour off newer words. Null leaves
    /// those words with no named colour, which reads as the box's own.</param>
    public RecolourTextsAction(List<TextElement> texts, string? to, string? pageInk = null)
    {
        _texts = texts; _to = to; _pageInk = pageInk;
        Capture();
    }

    private void Capture()
    {
        _before.Clear();
        foreach (var t in _texts) _before.Add((t.TextColor, t.Rtf));
    }

    public string Description => "Text colour";
    public bool TouchesText => _texts.Count > 0;

    public void Do(NotePage page)
    {
        Capture();   // 78.2: a Redo starts from the words as they are now, not as they were at the first Do
        foreach (var t in _texts) t.TextColor = _to;
    }

    public void Undo(NotePage page)
    {
        for (int i = 0; i < _texts.Count && i < _before.Count; i++)
        {
            _texts[i].TextColor = _before[i].Colour;
            _texts[i].Rtf = RtfColourUndo.Restore(_texts[i].Rtf, _before[i].Rtf, _to, _before[i].Colour ?? _pageInk);
        }
    }

    public Rect? AffectedBounds(NotePage page) =>
        ActionBounds.Union(_texts.Select(t => (Rect?)ActionBounds.Of(t)).ToArray());
}

/// <summary>CONCEPTS-REF 78.2: what a box's stored RTF becomes when a whole-box
/// recolour is undone. Plain functions over strings.
///
/// <para>Two answers. If the document now is the document before with nothing but
/// colours changed, the one before goes back exactly, run colours included. If
/// anything else differs (words typed since, a word made bold) the document stays
/// and only the colour the recolour wrote is replaced, in its colour table. Any
/// doubt takes the second answer: it can cost an old run colour, never a word.</para></summary>
public static class RtfColourUndo
{
    public static string Restore(string? now, string? before, string? stamped, string? backTo)
    {
        if (string.IsNullOrEmpty(now)) return now ?? "";
        if (!string.IsNullOrEmpty(before) && SameButForColour(now, before)) return before;
        return ReplaceColour(now, stamped, backTo);
    }

    /// <summary>True when the two documents have the same characters and the same
    /// formatting and differ at most in their colour tables, in which run names which
    /// colour, and in the empty paragraphs after their last character (the text engine
    /// adds one of those each time a document is opened and stored, section 50).</summary>
    public static bool SameButForColour(string a, string b) =>
        string.Equals(WithoutColour(a), WithoutColour(b), StringComparison.Ordinal);

    // Control words are kept as \x01word\x02 so that text can never read as one.
    private static string WithoutColour(string rtf)
    {
        var sb = new System.Text.StringBuilder(rtf.Length);
        int i = 0, end = 0;   // end: past the last character of the text itself
        while (i < rtf.Length)
        {
            char c = rtf[i];
            if (c is '\r' or '\n' or '\0') { i++; continue; }
            if (c == '{' && string.CompareOrdinal(rtf, i, "{\\colortbl", 0, 10) == 0)
            {
                int close = GroupEnd(rtf, i);
                if (close < 0) return rtf;   // not a shape this reads: nothing is "the same"
                i = close + 1;
                continue;
            }
            if (c != '\\' || i + 1 >= rtf.Length) { sb.Append(c); i++; if (c is not '{' and not '}') end = sb.Length; continue; }
            char n = rtf[i + 1];
            if (n is not (>= 'a' and <= 'z') and not (>= 'A' and <= 'Z'))
            {
                // a control symbol; \'hh carries its two digits as the next characters
                sb.Append('\u0001').Append(n).Append('\u0002');
                end = sb.Length;
                i += 2;
                continue;
            }
            int s = i + 1, e = s;
            while (e < rtf.Length && rtf[e] is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')) e++;
            int w = e;
            if (e < rtf.Length && rtf[e] == '-') e++;
            while (e < rtf.Length && rtf[e] is >= '0' and <= '9') e++;
            if (!(w - s == 2 && rtf[s] == 'c' && rtf[s + 1] == 'f'))
                sb.Append('\u0001').Append(rtf, s, e - s).Append('\u0002');
            i = e < rtf.Length && rtf[e] == ' ' ? e + 1 : e;
        }
        return sb.ToString(0, end);
    }

    /// <summary>Every colour-table entry that is <paramref name="from"/> becomes
    /// <paramref name="to"/> (null: the table's "no colour named"). The runs keep the
    /// numbers they name, so nothing outside the table is touched.</summary>
    public static string ReplaceColour(string rtf, string? from, string? to)
    {
        if (!TryRgb(from, out var f)) return rtf;
        int at = rtf.IndexOf("{\\colortbl", StringComparison.Ordinal);
        int end = at < 0 ? -1 : GroupEnd(rtf, at);
        if (end < 0) return rtf;
        int body = at + "{\\colortbl".Length;
        var entries = rtf[body..end].Split(';');
        string put = TryRgb(to, out var t) ? $"\\red{t.R}\\green{t.G}\\blue{t.B}" : "";
        bool any = false;
        for (int k = 0; k < entries.Length - 1; k++)
        {
            var m = System.Text.RegularExpressions.Regex.Match(entries[k], @"\\red(\d+)\s*\\green(\d+)\s*\\blue(\d+)");
            if (!m.Success || m.Groups[1].Value != f.R.ToString() || m.Groups[2].Value != f.G.ToString() || m.Groups[3].Value != f.B.ToString()) continue;
            entries[k] = entries[k][..m.Index] + put + entries[k][(m.Index + m.Length)..];
            any = true;
        }
        return any ? rtf[..body] + string.Join(';', entries) + rtf[end..] : rtf;
    }

    private static int GroupEnd(string rtf, int open)
    {
        int depth = 0;
        for (int i = open; i < rtf.Length; i++)
        {
            if (rtf[i] == '\\') { i++; continue; }
            if (rtf[i] == '{') depth++;
            else if (rtf[i] == '}' && --depth == 0) return i;
        }
        return -1;
    }

    private static bool TryRgb(string? hex, out (int R, int G, int B) rgb)
    {
        rgb = default;
        if (string.IsNullOrEmpty(hex)) return false;
        string h = hex.TrimStart('#');
        if (h.Length == 8) h = h[2..];   // #AARRGGBB
        if (h.Length != 6 || !int.TryParse(h, System.Globalization.NumberStyles.HexNumber,
                                           System.Globalization.CultureInfo.InvariantCulture, out int v)) return false;
        rgb = ((v >> 16) & 255, (v >> 8) & 255, v & 255);
        return true;
    }
}

/// <summary>CONCEPTS-REF 16.2's padlock. Its own inverse in the same sense the
/// mirror is: the flag's previous value is captured per element, so unlocking a
/// mixed selection restores exactly what each element had.</summary>
public class LockMixedAction : IPageAction
{
    private readonly List<PenStroke> _strokes;
    private readonly List<ShapeElement> _shapes;
    private readonly List<TextElement> _texts;
    private readonly List<bool> _sBefore = new(), _hBefore = new(), _tBefore = new();
    private readonly bool _to;

    public LockMixedAction(List<PenStroke> strokes, List<ShapeElement> shapes,
                           List<TextElement> texts, bool to)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts; _to = to;
        foreach (var s in strokes) _sBefore.Add(s.Locked);
        foreach (var s in shapes) _hBefore.Add(s.Locked);
        foreach (var t in texts) _tBefore.Add(t.Locked);
    }

    public string Description => _to ? "Lock selection" : "Unlock selection";
    public bool TouchesText => false;

    public void Do(NotePage page)
    {
        foreach (var s in _strokes) s.Locked = _to;
        foreach (var s in _shapes) s.Locked = _to;
        foreach (var t in _texts) t.Locked = _to;
    }

    public void Undo(NotePage page)
    {
        for (int i = 0; i < _strokes.Count && i < _sBefore.Count; i++) _strokes[i].Locked = _sBefore[i];
        for (int i = 0; i < _shapes.Count && i < _hBefore.Count; i++) _shapes[i].Locked = _hBefore[i];
        for (int i = 0; i < _texts.Count && i < _tBefore.Count; i++) _texts[i].Locked = _tBefore[i];
    }
}

/// <summary>CONCEPTS-REF 18: move a selection to another layer.
///
/// <para>Modelled on <see cref="LockMixedAction"/>, and for the same reason: the
/// per-element state it changes is a single field, so the undo record is the
/// list of elements plus their previous values and nothing is cloned.</para>
///
/// <para>Recording the BEFORE keys individually rather than one shared value is
/// the whole point — a selection can span layers, and an undo that put
/// everything back on one of them would quietly merge two layers' worth of
/// drawing.</para></summary>
public class AssignLayerAction : IPageAction
{
    private readonly List<PenStroke> _strokes;
    private readonly List<ShapeElement> _shapes;
    private readonly List<TextElement> _texts;
    private readonly List<int> _sBefore = new(), _hBefore = new(), _tBefore = new();
    private readonly int _to;

    public AssignLayerAction(List<PenStroke> strokes, List<ShapeElement> shapes,
                             List<TextElement> texts, int toLayerKey)
    {
        _strokes = strokes; _shapes = shapes; _texts = texts; _to = toLayerKey;
        foreach (var s in strokes) _sBefore.Add(s.LayerKey);
        foreach (var s in shapes) _hBefore.Add(s.LayerKey);
        foreach (var t in texts) _tBefore.Add(t.LayerKey);
    }

    public string Description => "Move to layer";
    // The Texts' LAYER changes, not their content or geometry, so the XAML text
    // layer does not need tearing down and rebuilding.
    public bool TouchesText => false;

    public void Do(NotePage page)
    {
        foreach (var s in _strokes) s.LayerKey = _to;
        foreach (var s in _shapes) s.LayerKey = _to;
        foreach (var t in _texts) t.LayerKey = _to;
    }

    public void Undo(NotePage page)
    {
        for (int i = 0; i < _strokes.Count && i < _sBefore.Count; i++) _strokes[i].LayerKey = _sBefore[i];
        for (int i = 0; i < _shapes.Count && i < _hBefore.Count; i++) _shapes[i].LayerKey = _hBefore[i];
        for (int i = 0; i < _texts.Count && i < _tBefore.Count; i++) _texts[i].LayerKey = _tBefore[i];
    }

    public Rect? AffectedBounds(NotePage page)
    {
        Rect? r = ActionBounds.Of(_strokes);
        foreach (var s in _shapes) r = ActionBounds.Union(r, ActionBounds.Of(s));
        foreach (var t in _texts) r = ActionBounds.Union(r, ActionBounds.Of(t));
        return r;
    }
}

/// <summary>CONCEPTS-REF 18.12 item 3: DELETE A LAYER, AND ITS DRAWING WITH IT.
///
/// <para><b>This action exists because of the ruling, not beside it.</b> The
/// model's original default reassigned a deleted layer's content to the base
/// layer, which could not destroy work; the user ruled for Photoshop's
/// behaviour instead, and the moment deleting a layer can destroy a drawing the
/// deletion has to be undoable and <b>the undo has to bring the CONTENT
/// back</b>. A <c>Layer</c> row returning empty would be worse than the old
/// default: the user would believe their work was recoverable and find an empty
/// shell.</para>
///
/// <para>So this captures the elements themselves — not copies, the very
/// objects — together with the INDEX each held in its list, and puts them back
/// where they were. Their <c>LayerKey</c> is never touched on the way out
/// (<c>List.RemoveAll</c> does not modify what it removes), so every element
/// returns still naming the layer it belonged to, and the layer it names is
/// reinserted at its own old position in the stack. Undo therefore restores
/// z-order and membership together rather than dropping everything on top of
/// the base layer.</para>
///
/// <para>Nothing is cloned and nothing is serialised: an undo stack a hundred
/// layer-deletes deep costs the references it already held.</para></summary>
public class RemoveLayerAction : IPageAction
{
    private readonly int _key;
    private readonly LayerRemoval _mode;

    // DeleteContent: what was taken, and the index it occupied.
    private readonly List<(int Index, PenStroke Item)> _strokes = new();
    private readonly List<(int Index, ShapeElement Item)> _shapes = new();
    private readonly List<(int Index, TextElement Item)> _texts = new();
    // ReassignToBase: what was merely repointed. Their old key is _key.
    private readonly List<PenStroke> _movedStrokes = new();
    private readonly List<ShapeElement> _movedShapes = new();
    private readonly List<TextElement> _movedTexts = new();

    private Layer? _layer;
    private int _layerIndex = -1;
    private int _activeBefore;
    private bool _applied;

    public RemoveLayerAction(int layerKey, LayerRemoval mode = LayerRemoval.DeleteContent)
    {
        _key = layerKey;
        _mode = mode;
    }

    public string Description => _mode == LayerRemoval.DeleteContent
        ? "Delete layer" : "Remove layer, keep drawing";

    public void Do(NotePage page)
    {
        _strokes.Clear(); _shapes.Clear(); _texts.Clear();
        _movedStrokes.Clear(); _movedShapes.Clear(); _movedTexts.Clear();
        _layer = null; _layerIndex = -1;
        _activeBefore = page.ActiveLayer;

        var ls = page.Layers;
        if (ls != null)
            for (int i = 0; i < ls.Count; i++)
                if (ls[i].Key == _key) { _layer = ls[i]; _layerIndex = i; break; }

        // Ascending, so Undo can insert at the same indices in the same order.
        if (_mode == LayerRemoval.DeleteContent)
        {
            for (int i = 0; i < page.Strokes.Count; i++)
                if (page.Strokes[i].LayerKey == _key) _strokes.Add((i, page.Strokes[i]));
            for (int i = 0; i < page.Shapes.Count; i++)
                if (page.Shapes[i].LayerKey == _key) _shapes.Add((i, page.Shapes[i]));
            // a table's cells go with the table even when a cell carries another layer key
            var goneTables = new HashSet<Guid>();
            foreach (var (_, sh) in _shapes) if (sh.Kind == ShapeKind.Table) goneTables.Add(sh.Id);
            for (int i = 0; i < page.Texts.Count; i++)
                if (page.Texts[i].LayerKey == _key || (page.Texts[i].TableId is Guid cg && goneTables.Contains(cg))) _texts.Add((i, page.Texts[i]));
        }
        else
        {
            foreach (var s in page.Strokes) if (s.LayerKey == _key) _movedStrokes.Add(s);
            foreach (var s in page.Shapes) if (s.LayerKey == _key) _movedShapes.Add(s);
            foreach (var t in page.Texts) if (t.LayerKey == _key) _movedTexts.Add(t);
        }

        // PageLayers refuses the base layer and refuses to empty the list. When
        // it does, nothing was taken and Undo must not put anything back.
        _applied = PageLayers.Remove(page, _key, _mode);
    }

    public void Undo(NotePage page)
    {
        if (!_applied) return;
        var ls = PageLayers.Materialise(page);
        if (_layer != null && ls.All(l => l.Key != _key))
            ls.Insert(Math.Clamp(_layerIndex, 0, ls.Count), _layer);

        if (_mode == LayerRemoval.DeleteContent)
        {
            foreach (var (i, s) in _strokes) page.Strokes.Insert(Math.Clamp(i, 0, page.Strokes.Count), s);
            foreach (var (i, s) in _shapes) page.Shapes.Insert(Math.Clamp(i, 0, page.Shapes.Count), s);
            foreach (var (i, t) in _texts) page.Texts.Insert(Math.Clamp(i, 0, page.Texts.Count), t);
        }
        else
        {
            foreach (var s in _movedStrokes) s.LayerKey = _key;
            foreach (var s in _movedShapes) s.LayerKey = _key;
            foreach (var t in _movedTexts) t.LayerKey = _key;
        }
        page.ActiveLayer = _activeBefore;
    }

    public Rect? AffectedBounds(NotePage page)
    {
        Rect? r = ActionBounds.Of(_strokes.Select(p => p.Item).Concat(_movedStrokes));
        foreach (var s in _shapes.Select(p => p.Item).Concat(_movedShapes))
            r = ActionBounds.Union(r, ActionBounds.Of(s));
        foreach (var t in _texts.Select(p => p.Item).Concat(_movedTexts))
            r = ActionBounds.Union(r, ActionBounds.Of(t));
        return r;
    }
}

/// <summary>CONCEPTS-REF 18.9 seam 5 / 49.8: MAKE A SECOND LAYER.
///
/// <para>Until this existed nothing in the app called
/// <see cref="PageLayers.Add"/>, so the panel 49.5 built showed exactly one row
/// on every real page and hiding it hid the page. This is the other half.</para>
///
/// <para><b>The Layer object is built ONCE and re-inserted, never rebuilt.</b>
/// A redo that made a fresh layer would hand out a fresh key, and any element
/// that had been stamped with the old one would be orphaned by the very
/// operation that was supposed to bring its layer back. Same reasoning, and the
/// same shape, as <see cref="RemoveLayerAction"/>'s "the very objects, not
/// copies".</para>
///
/// <para><b>Undo puts an untouched page back to costing nothing.</b> Adding a
/// layer is the first thing that ever makes a page carry a <c>Layers</c> array
/// (18.4), so undoing the first add has to take the array away again - otherwise
/// "add a layer, change your mind" would leave a permanent record of a decision
/// the user reversed. Guarded on the list being a PRISTINE base layer, so an undo
/// can never discard a name, a hide or an opacity somebody else set.</para></summary>
public class AddLayerAction : IPageAction
{
    private readonly string _name;
    private readonly int? _above;

    private Layer? _layer;          // built once; redo re-inserts THIS object
    private int _index = -1;
    private int _activeBefore;
    private bool _wasImplicit;
    private bool _applied;

    public AddLayerAction(string name = "", int? aboveKey = null)
    {
        _name = name ?? "";
        _above = aboveKey;
    }

    public string Description => "Add layer";
    // A new layer is empty by construction, so no text box can have moved.
    public bool TouchesText => false;

    /// <summary>The key the new layer was given. Only meaningful after
    /// <see cref="Do"/>; the caller needs it to make the new layer active and to
    /// say its name in the status line.</summary>
    public int Key => _layer?.Key ?? PageLayers.BaseKey;

    public void Do(NotePage page)
    {
        _activeBefore = page.ActiveLayer;
        if (_layer == null)
        {
            _wasImplicit = PageLayers.IsImplicit(page);
            _layer = PageLayers.Add(page, _name, _above);
            _index = page.Layers!.IndexOf(_layer);
        }
        else
        {
            var ls = PageLayers.Materialise(page);
            if (ls.All(l => l.Key != _layer.Key))
                ls.Insert(Math.Clamp(_index, 0, ls.Count), _layer);
        }
        // New ink lands on what you just made - the only reading of "add a
        // layer" that does not require a second gesture to be useful.
        page.ActiveLayer = _layer.Key;
        _applied = true;
    }

    public void Undo(NotePage page)
    {
        if (!_applied || _layer == null) return;
        var ls = page.Layers;
        if (ls != null)
        {
            int i = ls.FindIndex(l => l.Key == _layer.Key);
            if (i >= 0) ls.RemoveAt(i);
            if (_wasImplicit && IsPristineBase(ls)) page.Layers = null;
        }
        page.ActiveLayer = _activeBefore;
    }

    /// <summary>A single base layer carrying not one thing anybody chose - which
    /// is precisely what <see cref="PageLayers.Materialise"/> synthesises, and so
    /// the only list it is safe to throw away again.</summary>
    internal static bool IsPristineBase(List<Layer>? ls)
        => ls is { Count: 1 } && ls[0].Key == PageLayers.BaseKey &&
           ls[0].Name.Length == 0 && !ls[0].Hidden && !ls[0].Locked &&
           Math.Abs(ls[0].Opacity - 1f) < 1e-6f;
}

/// <summary>CONCEPTS-REF 18 / 49.8: give a layer a name, or take one away.
///
/// <para><b>Clearing the box writes "", never the derived label.</b>
/// <see cref="PageLayers.DisplayName"/> answers "Layer 3" for a layer whose
/// <c>Name</c> is empty, and 18 is explicit that persisting that answer "would
/// make a derived label look like a decision" - so a user who clears the field
/// gets the empty string back on disk and the derived label back on screen, and
/// the two stay different things. Whitespace is the same case as empty:
/// a name of three spaces is not a name.</para>
///
/// <para>Renaming the base layer of a page that has never carried a
/// <c>Layers</c> array materialises one, and undoing back to "" takes it away
/// again for <see cref="AddLayerAction"/>'s reason.</para></summary>
public class RenameLayerAction : IPageAction
{
    private readonly int _key;
    private readonly string _to;
    private string _before = "";
    private bool _wasImplicit;
    private bool _applied;

    public RenameLayerAction(int layerKey, string? to)
    {
        _key = layerKey;
        _to = Normalise(to);
    }

    /// <summary>Null, empty and all-whitespace are ONE case, and it is the case
    /// that restores the derived name.</summary>
    public static string Normalise(string? s) => string.IsNullOrWhiteSpace(s) ? "" : s.Trim();

    public string Description => _to.Length == 0 ? "Clear layer name" : "Rename layer";
    public bool TouchesText => false;

    public void Do(NotePage page)
    {
        _wasImplicit = PageLayers.IsImplicit(page);
        var ls = PageLayers.Materialise(page);
        var l = ls.FirstOrDefault(x => x.Key == _key);
        if (l == null)
        {
            _applied = false;
            if (_wasImplicit && AddLayerAction.IsPristineBase(ls)) page.Layers = null;
            return;
        }
        _before = l.Name;
        l.Name = _to;
        _applied = true;
        // Setting a name to the empty string it already had must not leave a
        // Layers array behind on a page that had none.
        if (_wasImplicit && AddLayerAction.IsPristineBase(ls)) page.Layers = null;
    }

    public void Undo(NotePage page)
    {
        if (!_applied) return;
        var ls = page.Layers;
        var l = ls?.FirstOrDefault(x => x.Key == _key);
        if (l != null) l.Name = _before;
        if (_wasImplicit && AddLayerAction.IsPristineBase(ls)) page.Layers = null;
    }
}

/// <summary>CONCEPTS-REF 18.2 / 49.8: MOVE A LAYER IN THE STACK.
///
/// <para><b>A list move, and nothing else.</b> There is deliberately no
/// <c>Order</c> integer beside <c>Key</c> - the list IS the order - so
/// reordering must not touch a single element. Anything that changed an
/// element's <c>LayerKey</c> here would be repointing content at a different
/// layer to express a change of position, which is the exact hazard 18.3 says
/// the key exists to prevent. <c>tools/LayerRoundTrip</c> section 33 runs THIS
/// action through the real undo stack and compares every stroke, shape and text
/// box before and after.</para>
///
/// <para><c>_applied</c> is set only when the index ACTUALLY moved.
/// <see cref="PageLayers.Move"/> clamps, so "move the top layer up" succeeds and
/// changes nothing; recording that as a done deed would put a no-op on the undo
/// stack and cost the user a press of Ctrl+Z to undo nothing.</para></summary>
public class MoveLayerAction : IPageAction
{
    private readonly int _key;
    private readonly int _to;
    private int _from = -1;
    private bool _applied;

    public MoveLayerAction(int layerKey, int newIndex)
    {
        _key = layerKey;
        _to = newIndex;
    }

    public string Description => "Reorder layers";
    // No text box changes, but the boxes stack among themselves in layer order
    // (74.6), and that order is set when the text layer is built.
    public bool TouchesText => true;

    public void Do(NotePage page)
    {
        _applied = false;
        var ls = page.Layers;
        if (ls == null) return;
        _from = ls.FindIndex(l => l.Key == _key);
        if (_from < 0) return;
        if (!PageLayers.Move(page, _key, _to)) return;
        _applied = ls.FindIndex(l => l.Key == _key) != _from;
    }

    public void Undo(NotePage page)
    {
        if (!_applied) return;
        PageLayers.Move(page, _key, _from);
    }
}

/// <summary>CONCEPTS-REF 16.2's PAPERCLIP: swap the file behind an attachment
/// and keep it exactly where it is.
///
/// <para>Position and WIDTH are preserved and only the HEIGHT moves, to the
/// new file's aspect. That is the one rule that makes this a replacement
/// rather than a delete-and-insert: the user placed and sized that rectangle,
/// and a swap that re-centred it or re-fitted it to 520 DIP would throw the
/// placement away. InkSurface.UpdateEquationImage makes the same choice for
/// the same reason.</para>
///
/// <para>Holds paths, not pixels: two strings and a double, whatever the file
/// weighs. The bitmap cache is keyed by path and rebuilt from disk on demand,
/// so an undo stack a hundred swaps deep costs nothing.</para></summary>
public class ReplaceImageAction : IPageAction
{
    public bool TouchesText => false;

    private readonly ShapeElement _shape;
    private readonly string? _fromPath, _toPath;
    private readonly string? _fromLatex;
    private readonly double _fromH, _toH;

    public ReplaceImageAction(ShapeElement shape, string toPath, double toH)
    {
        _shape = shape;
        _fromPath = shape.ImagePath;
        // An equation's image IS its rendering, so replacing the picture ends
        // the equation: leaving the LaTeX behind would make the next right-click
        // re-render over the file the user has just chosen.
        _fromLatex = shape.EquationLatex;
        _fromH = shape.H;
        _toPath = toPath;
        _toH = toH;
    }

    public string Description => "Replace attachment";

    public void Do(NotePage page)
    {
        _shape.ImagePath = _toPath;
        _shape.EquationLatex = null;
        _shape.H = _toH;
    }

    public void Undo(NotePage page)
    {
        _shape.ImagePath = _fromPath;
        _shape.EquationLatex = _fromLatex;
        _shape.H = _fromH;
    }

    public Rect? AffectedBounds(NotePage page) => ActionBounds.Of(_shape);
}

// Changes per-cell fill colour and border styling (#roadmap: table enhancements).
public class CellStyleAction : IPageAction
{
    private readonly TextElement _cell;
    private readonly string? _fromFill, _toFill;
    private readonly string? _fromBorder, _toBorder;
    private readonly float? _fromBorderW, _toBorderW;
    public CellStyleAction(TextElement cell,
        string? fromFill, string? toFill,
        string? fromBorder, string? toBorder,
        float? fromBorderW, float? toBorderW)
    {
        _cell = cell;
        _fromFill = fromFill; _toFill = toFill;
        _fromBorder = fromBorder; _toBorder = toBorder;
        _fromBorderW = fromBorderW; _toBorderW = toBorderW;
    }
    public string Description => "Cell style";
    public void Do(NotePage page) { _cell.FillColor = _toFill; _cell.BorderColor = _toBorder; _cell.BorderWidth = _toBorderW; }
    public void Undo(NotePage page) { _cell.FillColor = _fromFill; _cell.BorderColor = _fromBorder; _cell.BorderWidth = _fromBorderW; }
}

// Merges table cells by adjusting span properties, snapshotting/restoring the
// top-left cell's RTF and width, and removing/restoring the covered cells.
public class CellMergeAction : IPageAction
{
    public delegate string RtfToPlainDelegate(string? rtf, out float fontSize, out string fontFamily);
    public delegate string PlainToRtfDelegate(string? plain, string fontFamily, float fontSize);
    public static RtfToPlainDelegate? RtfToPlainTextHook;
    public static PlainToRtfDelegate? PlainTextToRtfHook;
    public delegate string MergeRtfDelegate(IReadOnlyList<TextElement> cells, TextElement topLeft, string fontFamily);
    public static MergeRtfDelegate? MergeRtfHook;
    public delegate string? AppendPlainDelegate(string? rtf, string plain);
    public static AppendPlainDelegate? AppendPlainHook;
    public static AppendPlainDelegate? PrependPlainHook;
    public static Func<string?, bool>? HasPictureHook;

    static CellMergeAction()
    {
        var tableOpsType = typeof(CellMergeAction).Assembly.GetType("Quill.Services.TableOps");
        if (tableOpsType != null)
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(tableOpsType.TypeHandle);
    }

    private static string ExtractPlain(string? rtf, out float fontSize, out string fontFamily)
    {
        if (RtfToPlainTextHook != null)
            return RtfToPlainTextHook(rtf, out fontSize, out fontFamily);
        fontSize = 16f;
        fontFamily = "Lora";
        return rtf ?? "";
    }

    private static string BuildRtf(string? plain, string fontFamily, float fontSize)
        => PlainTextToRtfHook != null ? PlainTextToRtfHook(plain, fontFamily, fontSize) : (plain ?? "");

    private readonly TextElement _cell;
    public TextElement Cell => _cell;
    private readonly int _fromColSpan, _toColSpan, _fromRowSpan, _toRowSpan;
    private string _fromRtf, _toRtf;
    private double _fromWidth;
    private readonly double _toWidth;
    private readonly List<TextElement> _hiddenTexts;
    private readonly string _mergeFont;
    private bool _applied;
    public CellMergeAction(
        TextElement cell,
        int fromColSpan,
        int fromRowSpan,
        int toColSpan,
        int toRowSpan,
        List<TextElement> hiddenTexts,
        string? fromRtf = null,
        string? toRtf = null,
        double? fromWidth = null,
        double? toWidth = null,
        string mergeFont = "Lora")
    {
        _mergeFont = mergeFont;
        _cell = cell;
        _fromColSpan = fromColSpan; _toColSpan = toColSpan;
        _fromRowSpan = fromRowSpan; _toRowSpan = toRowSpan;
        _hiddenTexts = hiddenTexts;
        _fromRtf = fromRtf ?? cell.Rtf ?? "";
        _toRtf = toRtf ?? cell.Rtf ?? "";
        _fromWidth = fromWidth ?? cell.Width;
        _toWidth = toWidth ?? cell.Width;
    }
    public string Description => "Merge cells";

    /// <summary>The first Do applies the merge the caller computed. Every later Do
    /// is a Redo, and a Redo is exactly what pressing Merge is: the cells are
    /// merged AGAIN from what they hold now (the first cell's current text, then
    /// the others in order), with no guessing about what the user typed in
    /// between. Before it runs it records the state of every affected cell, so the
    /// Undo that follows restores exactly that state (owner ruling 2026-11-23; a
    /// word typed into the merged cell after the Redo is kept by Undo as before,
    /// ruling 2026-10-26).</summary>
    public void Do(NotePage page)
    {
        if (_applied && MergeRtfHook != null)
        {
            _fromRtf = _cell.Rtf ?? "";
            _fromWidth = _cell.Width;
            var members = new List<TextElement>(_hiddenTexts.Count + 1) { _cell };
            members.AddRange(_hiddenTexts);
            _toRtf = MergeRtfHook(members, _cell, _mergeFont);
        }
        _applied = true;
        _cell.CellColSpan = _toColSpan;
        _cell.CellRowSpan = _toRowSpan;
        _cell.Width = _toWidth;
        foreach (var t in _hiddenTexts) page.Texts.Remove(t);
        _cell.Rtf = _toRtf;
    }
    public void Undo(NotePage page)
    {
        _cell.CellColSpan = _fromColSpan;
        _cell.CellRowSpan = _fromRowSpan;
        _cell.Width = _fromWidth;
        foreach (var t in _hiddenTexts)
        {
            if (!page.Texts.Contains(t))
                page.Texts.Add(t);
        }

        string currentRtf = _cell.Rtf ?? "";
        string toRtf = _toRtf ?? "";
        string fromRtf = _fromRtf ?? "";

        if (string.Equals(currentRtf, toRtf, StringComparison.Ordinal))
        {
            _cell.Rtf = fromRtf;
            return;
        }

        string plainNow = ExtractPlain(currentRtf, out float sizeNow, out string fontNow);
        string plainTo = ExtractPlain(toRtf, out _, out _);
        string plainFrom = ExtractPlain(fromRtf, out float sizeFrom, out string fontFrom);

        if (plainNow == plainTo && (HasPictureHook == null || HasPictureHook(currentRtf) == HasPictureHook(toRtf)))
        {
            _cell.Rtf = fromRtf;
            return;
        }

        bool hasFrom = !string.IsNullOrEmpty(fromRtf);
        bool hasFromContent = !string.IsNullOrEmpty(plainFrom) || HasPictureHook?.Invoke(fromRtf) == true;
        string font = hasFrom && !string.IsNullOrEmpty(fontFrom) ? fontFrom : (!string.IsNullOrEmpty(fontNow) ? fontNow : "Lora");
        float size = hasFrom && sizeFrom > 0 ? sizeFrom : (sizeNow > 0 ? sizeNow : 16f);

        if (string.IsNullOrEmpty(plainTo) && HasPictureHook?.Invoke(toRtf) != true)
        {
            _cell.Rtf = currentRtf;
        }
        else if (plainNow.StartsWith(plainTo, StringComparison.Ordinal))
        {
            string diff = plainNow.Substring(plainTo.Length);
            // Typing appended to the merged cell goes back onto the END of the first
            // cell's own document, so that cell keeps the bold, colour, links and pictures it had.
            if (hasFromContent && AppendPlainHook?.Invoke(fromRtf, diff) is { } kept)
            {
                _cell.Rtf = kept;
                return;
            }
            string newPlain = string.IsNullOrEmpty(plainFrom) ? diff.TrimStart() : plainFrom + diff;
            _cell.Rtf = BuildRtf(newPlain, font, size);
        }
        else if (plainNow.EndsWith(plainTo, StringComparison.Ordinal))
        {
            string diff = plainNow.Substring(0, plainNow.Length - plainTo.Length);
            if (hasFromContent && PrependPlainHook?.Invoke(fromRtf, diff) is { } kept)
            {
                _cell.Rtf = kept;
                return;
            }
            string newPlain = string.IsNullOrEmpty(plainFrom) ? diff.TrimEnd() : diff + plainFrom;
            _cell.Rtf = BuildRtf(newPlain, font, size);
        }
        else
        {
            _cell.Rtf = currentRtf;
        }
    }
}

// Splits a merged table cell back into 1x1 cells; Do adds the newly created
// cells and Undo removes those exact cells while restoring the original span.
public class CellSplitAction : IPageAction
{
    private readonly TextElement _cell;
    public TextElement Cell => _cell;
    private readonly int _fromColSpan, _fromRowSpan;
    private readonly double _fromWidth, _toWidth;
    private readonly List<TextElement> _createdCells;
    public CellSplitAction(
        TextElement cell,
        int fromColSpan,
        int fromRowSpan,
        List<TextElement> createdCells,
        double? fromWidth = null,
        double? toWidth = null)
    {
        _cell = cell;
        _fromColSpan = fromColSpan;
        _fromRowSpan = fromRowSpan;
        _createdCells = createdCells;
        _fromWidth = fromWidth ?? cell.Width;
        _toWidth = toWidth ?? cell.Width;
    }
    public string Description => "Split cell";
    public void Do(NotePage page)
    {
        _cell.CellColSpan = 1;
        _cell.CellRowSpan = 1;
        _cell.Width = _toWidth;
        foreach (var t in _createdCells)
        {
            if (!page.Texts.Contains(t))
                page.Texts.Add(t);
        }
    }
    public void Undo(NotePage page)
    {
        _cell.CellColSpan = _fromColSpan;
        _cell.CellRowSpan = _fromRowSpan;
        _cell.Width = _fromWidth;
        foreach (var t in _createdCells)
            page.Texts.Remove(t);
    }
}

// Toggles bold header row on a table; TouchesText is true so Undo/Redo
// rebuilds the XAML text layer to reflect the updated header-row bold state.
public class HeaderRowAction : IPageAction
{
    public bool TouchesText => true;

    private readonly ShapeElement _table;
    public ShapeElement Table => _table;
    private readonly bool _from, _to;
    public HeaderRowAction(ShapeElement table, bool from, bool to)
    { _table = table; _from = from; _to = to; }
    public string Description => "Toggle header row";
    public void Do(NotePage page) => _table.HeaderRow = _to;
    public void Undo(NotePage page) => _table.HeaderRow = _from;
}

/// <summary>CONCEPTS-REF §12.4: picking a named preset REPLACES §12.6's
/// hand-placed vanishing points (or an earlier preset's) with no way back,
/// which is destructive the moment there was something on the page worth
/// keeping. This is the way back — the whole of what a preset overwrites, and
/// nothing else a grid-editor commit can also change in the same call:
/// spacing, weight, colour, density, confine, angle and orientation stay
/// exactly as undoable as they were before this action existed, which is to
/// say not at all. Wiring the rest of the grid editor into undo is a separate
/// job (see MainWindow.ApplyGridSpec's caller for what pushes this one, and
/// the docs write-up for why the rest is out of scope here).
///
/// <para><b>The captured <see cref="PerspectiveDef"/> instance is REATTACHED
/// to <c>page.Perspective</c> on every Do/Undo, not merely mutated in
/// place.</b> Normally it is the same object the page already holds — 12.5's
/// commit path only ever creates one via <c>??=</c> — but a perspective grid
/// can be switched off (<c>page.Perspective = null</c>) and back on between
/// this action being pushed and later being undone, which hands the page a
/// DIFFERENT instance. Setting <c>page.Perspective</c> explicitly, the same
/// way <c>RemoveLayerAction</c> reinserts the very <c>Layer</c> object it
/// removed rather than trusting it to still be there, is what keeps that
/// sequence from undoing into an orphaned object nobody draws.</para>
///
/// <para>Never pushed when the page had no points to lose — see the
/// constructor's caller — so turning a perspective kind on for the first time
/// is not itself an undo step, matching how switching ON any other grid kind
/// never has been.</para></summary>
public class SetPerspectivePresetAction : IPageAction
{
    private readonly PerspectiveDef _def;
    private readonly string? _fromPreset, _toPreset;
    private readonly double _fromHorizonY, _toHorizonY;
    private readonly double _fromAngle, _toAngle;
    private readonly List<CanvasPoint> _fromVps, _toVps;

    public SetPerspectivePresetAction(PerspectiveDef def, string? fromPreset, string? toPreset,
        double fromHorizonY, double fromAngle, List<CanvasPoint> fromVps,
        double toHorizonY, double toAngle, List<CanvasPoint> toVps)
    {
        _def = def;
        _fromPreset = fromPreset; _toPreset = toPreset;
        _fromHorizonY = fromHorizonY; _toHorizonY = toHorizonY;
        _fromAngle = fromAngle; _toAngle = toAngle;
        _fromVps = fromVps; _toVps = toVps;
    }

    public string Description => "Apply grid preset";
    public bool TouchesText => false;

    public void Do(NotePage page)
    {
        page.GridPreset = _toPreset;
        page.Perspective = _def;
        _def.HorizonY = _toHorizonY;
        _def.HorizonAngle = _toAngle;
        _def.Vps = _toVps.Select(v => new CanvasPoint(v.X, v.Y)).ToList();
    }

    public void Undo(NotePage page)
    {
        page.GridPreset = _fromPreset;
        _def.HorizonY = _fromHorizonY;
        _def.HorizonAngle = _fromAngle;
        _def.Vps = _fromVps.Select(v => new CanvasPoint(v.X, v.Y)).ToList();
    }
}

public class UndoRedoManager
{
    private readonly Stack<IPageAction> _undo = new();
    private readonly Stack<IPageAction> _redo = new();

    public event Action? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public IPageAction? PeekUndo => _undo.Count > 0 ? _undo.Peek() : null;
    public IPageAction? PeekRedo => _redo.Count > 0 ? _redo.Peek() : null;

    /// <summary>Push an action. If alreadyDone, the page was mutated live and Do() is skipped.</summary>
    public void Push(IPageAction action, NotePage page, bool alreadyDone = false)
    {
        if (!alreadyDone) action.Do(page);
        page.InvalidateSaveCache();
        _undo.Push(action);
        _redo.Clear();
        Changed?.Invoke();
    }

    public void Undo(NotePage page)
    {
        if (_undo.Count == 0) return;
        var a = _undo.Pop();
        a.Undo(page);
        page.InvalidateSaveCache();
        _redo.Push(a);
        Changed?.Invoke();
    }

    public void Redo(NotePage page)
    {
        if (_redo.Count == 0) return;
        var a = _redo.Pop();
        a.Do(page);
        page.InvalidateSaveCache();
        _undo.Push(a);
        Changed?.Invoke();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    /// <summary>
    /// If the most recent action matches, drop it from the history without
    /// undoing it. Used to retire the Add action of a text box that was
    /// created then immediately discarded empty, so it leaves no dead step.
    /// </summary>
    public bool TryDiscardTop(Func<IPageAction, bool> match)
    {
        if (_undo.Count > 0 && match(_undo.Peek()))
        {
            _undo.Pop();
            Changed?.Invoke();
            return true;
        }
        return false;
    }

    /// <summary>
    /// The inverse of <see cref="TryDiscardTop"/>: puts an action that was
    /// discarded from the top back where it was, re-applying it to the page,
    /// WITHOUT clearing the redo stack - so the history is exactly what it was
    /// before the discard. CONCEPTS-REF 58.11 (R4): the pen-repair bridge takes
    /// the previous stroke's entry off the stack at pen-down to resume that
    /// stroke; an undo that cancels the resumed stroke mid-gesture must leave
    /// history alone, so it puts that same entry back.
    /// </summary>
    public void PutBack(IPageAction action, NotePage page)
    {
        action.Do(page);
        page.InvalidateSaveCache();
        _undo.Push(action);
        Changed?.Invoke();
    }

    public IReadOnlyList<string> History => _undo.Select(a => a.Description).ToList();

    /// <summary>Running total of the paint blobs held in the undo stack, for the
    /// §6.1 budget. Vector actions contribute nothing.</summary>
    public long PaintUndoBytes
    {
        get { long t = 0; foreach (var a in _undo) t += PaintBytesOf(a); return t; }
    }

    /// <summary>
    /// Cap the paint-undo history at <paramref name="capBytes"/> (OILPAINT-SPEC
    /// §6.1). Paint blobs are heavy, so once they overflow the OLDEST paint
    /// actions are dropped from the BOTTOM of the stack until the total fits.
    /// Vector actions carry no PaintBytes and are therefore never trimmed — they
    /// stay in place even when a paint action below them is dropped, so ink undo
    /// is unbounded exactly as before.
    /// </summary>
    public void TrimBottom(long capBytes)
    {
        long total = PaintUndoBytes;
        if (total <= capBytes) return;
        // ToArray enumerates a Stack top-first: index 0 is the newest action and
        // the last index is the oldest. Drop paint weight from the oldest end.
        var items = _undo.ToArray();
        var drop = new bool[items.Length];
        bool any = false;
        for (int i = items.Length - 1; i >= 0 && total > capBytes; i--)
        {
            long b = PaintBytesOf(items[i]);
            if (b <= 0) continue;                 // vector action: never trimmed
            drop[i] = true;
            total -= b;
            any = true;
        }
        if (!any) return;
        _undo.Clear();
        // Re-push bottom -> top so the surviving order (and the top) is preserved.
        for (int i = items.Length - 1; i >= 0; i--)
            if (!drop[i]) _undo.Push(items[i]);
        Changed?.Invoke();
    }

    private static long PaintBytesOf(IPageAction a) => (a as IPaintUndo)?.PaintBytes ?? 0;
}
