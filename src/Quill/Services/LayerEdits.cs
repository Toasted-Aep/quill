using Quill.Models;

namespace Quill.Services;

/// <summary>CONCEPTS-REF 74: WHAT THE LAYERS PANEL'S BUTTONS DO, without the panel.
///
/// <para>Each method answers the undoable action a button would run, or NULL when
/// the button would change nothing. Null matters: <see cref="UndoRedoManager.Push"/>
/// records whatever it is handed and empties the redo stack, so a drag dropped where
/// it started, or a name confirmed unchanged, would cost the user a dead Ctrl+Z and
/// everything they could still redo.</para>
///
/// <para>No UI types, so <c>tools/LayerRoundTrip</c> runs these and the drag
/// arithmetic below, not a copy of them.</para></summary>
public static class LayerEdits
{
    /// <summary>A new layer directly above the one being drawn on. The action makes
    /// it the active layer.</summary>
    public static IPageAction Add(NotePage page) => new AddLayerAction("", PageLayers.Active(page).Key);

    /// <summary>The page's first layer (key 0) stays: it is where content with no
    /// layer, or an unknown one, belongs (18.7).</summary>
    public static bool CanDelete(NotePage page, int key) =>
        key != PageLayers.BaseKey && page.Layers is { Count: > 1 } ls && ls.Exists(l => l.Key == key);

    public static IPageAction? Delete(NotePage page, int key) =>
        CanDelete(page, key) ? new RemoveLayerAction(key) : null;

    /// <summary><paramref name="newIndex"/> counts from the bottom, 0 first, as the
    /// list does.</summary>
    public static IPageAction? Move(NotePage page, int key, int newIndex)
    {
        if (page.Layers is not { Count: > 1 } ls) return null;
        int from = ls.FindIndex(l => l.Key == key);
        if (from < 0 || Math.Clamp(newIndex, 0, ls.Count - 1) == from) return null;
        return new MoveLayerAction(key, newIndex);
    }

    public static IPageAction? Rename(NotePage page, int key, string? text)
    {
        string to = RenameLayerAction.Normalise(text);
        var all = PageLayers.All(page);
        for (int i = 0; i < all.Count; i++)
            if (all[i].Key == key) return all[i].Name == to ? null : new RenameLayerAction(key, to);
        return null;
    }
}

/// <summary>CONCEPTS-REF 74.3: where a dragged row lands. Rows are listed TOP LAYER
/// FIRST, each with its own height (the chosen layer's row is taller), so the answer
/// cannot come from dividing by one row height.</summary>
public static class LayerDrag
{
    /// <summary>The row the dragged one would take if it were let go now. It passes a
    /// neighbour once its leading edge crosses that neighbour's middle.</summary>
    public static int TargetRow(IReadOnlyList<double> tops, IReadOnlyList<double> heights, int from, double dy)
    {
        int target = from;
        double top = tops[from] + dy, bottom = top + heights[from];
        for (int i = from + 1; i < tops.Count; i++)
            if (bottom > tops[i] + heights[i] / 2) target = i;
        for (int i = from - 1; i >= 0; i--)
            if (top < tops[i] + heights[i] / 2) target = i;
        return target;
    }

    /// <summary>How far row <paramref name="i"/> steps aside while the dragged row
    /// hovers over <paramref name="target"/>. <paramref name="step"/> is the dragged
    /// row's height plus the gap between rows.</summary>
    public static double Shift(int i, int from, int target, double step) =>
        i > from && i <= target ? -step : i < from && i >= target ? step : 0;

    /// <summary>A row counted from the top as an index in <see cref="NotePage.Layers"/>,
    /// which is counted from the bottom.</summary>
    public static int IndexOfRow(int count, int row) => count - 1 - row;
}

/// <summary>CONCEPTS-REF 74.4: ONE NAME BEING TYPED.
///
/// <para><b>It holds the page it was opened on</b>, never "the page open now": an
/// export, a merge or a click in the tree can turn the page while the box is open, and
/// both lost-words bugs of 71.4 were an editor that asked again.</para>
///
/// <para><b>Every keystroke reaches the model at once</b>, and marks that page's saved
/// bytes as out of date, so an autosave, a page switch or closing the window in the
/// middle of a name keeps what was typed. When the typing ends, one undoable rename
/// replaces it, so Ctrl+Z gives back the old name in one step rather than a letter at a
/// time.</para></summary>
public sealed class LayerRename
{
    private readonly string _before;
    private readonly bool _wasImplicit;

    public NotePage Page { get; }
    public int Key { get; }
    public string Text { get; private set; }

    public LayerRename(NotePage page, int key)
    {
        Page = page;
        Key = key;
        _wasImplicit = PageLayers.IsImplicit(page);
        _before = Text = PageLayers.Of(page, key).Name;
    }

    public void Type(string text)
    {
        Text = text;
        PageWrites.SetLayerName(Page, Key, RenameLayerAction.Normalise(text));
    }

    /// <summary>Puts the old name back. Nothing reaches the undo stack.</summary>
    public void Cancel()
    {
        PageWrites.SetLayerName(Page, Key, _before);
        if (_wasImplicit && AddLayerAction.IsPristineBase(Page.Layers)) Page.Layers = null;
    }

    /// <summary>Ends the typing and keeps the name. <paramref name="apply"/> runs the
    /// action on the page's undo stack; it is null when the page is no longer open,
    /// because the stack belongs to the open page. The name is checked afterwards and
    /// written directly if it is not there, so no refusal can drop it.</summary>
    public void Finish(Action<IPageAction>? apply)
    {
        string text = Text;
        if (apply != null)
        {
            Cancel();   // the action has to see the name as it was before the typing
            if (LayerEdits.Rename(Page, Key, text) is { } action) apply(action);
        }
        string want = RenameLayerAction.Normalise(text);
        var layer = PageLayers.Of(Page, Key);
        if (layer.Key == Key && layer.Name != want) PageWrites.SetLayerName(Page, Key, want);
    }
}

/// <summary>CONCEPTS-REF 74.5: PASTED CONTENT LANDS ON THE LAYER BEING DRAWN ON.
///
/// <para>A layer key means something only on its own page (18.3). Paste used to keep
/// the key an element was copied with, so on another page it landed on whichever layer
/// happened to carry that number, or on one that did not exist (18.10).</para></summary>
public static class LayerPaste
{
    /// <summary>At the COPY, on the page copied from: puts the held elements in the
    /// order they are drawn, bottom layer first. Pasted onto one layer they then stack
    /// as they did across several. Stable, and a page with one layer is not touched.</summary>
    public static void StackAsDrawn<T>(NotePage? page, List<T>? held, Func<T, int> keyOf)
    {
        if (page?.Layers is not { Count: > 1 } || held is not { Count: > 1 }) return;
        var plan = DrawPlan.For(page);
        var sorted = held.OrderBy(e => plan.BucketOf(keyOf(e))).ToList();
        held.Clear();
        held.AddRange(sorted);
    }

    /// <summary>At the PASTE: everything takes <paramref name="key"/>, a table's cells
    /// with their table (18.10).</summary>
    public static void LandOn(int key, List<PenStroke> strokes, List<ShapeElement> shapes, List<TextElement> texts)
    {
        foreach (var s in strokes) s.LayerKey = key;
        foreach (var s in shapes) s.LayerKey = key;
        foreach (var t in texts) t.LayerKey = key;
    }
}
