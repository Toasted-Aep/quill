namespace Quill.Models;

/// <summary>Review 147b (CONCEPTS-REF 71.4): the edits that can reach a page the user has already
/// left. A comment flyout or a dialog stays open while an export or another await turns the page
/// under it, so "the page open now" is not always the page being edited.
///
/// <para>The caller takes the owning page when the flyout or dialog OPENS and passes it here. Every
/// write marks THAT page's cached save bytes as out of date. Without the mark the next incremental
/// save writes the page's old bytes: the words show on screen and are missing from the file.</para>
///
/// <para>No UI types, so <c>tools/IncrementalSaveProof</c> compiles and runs this file itself.</para></summary>
internal static class PageWrites
{
    public static void AddComment(NotePage owner, PageComment c)
    {
        owner.Comments.Add(c);
        owner.InvalidateSaveCache();
    }

    public static void SetCommentText(NotePage owner, PageComment c, string text)
    {
        c.Text = text;
        owner.InvalidateSaveCache();
    }

    public static void SetCommentResolved(NotePage owner, PageComment c, bool resolved)
    {
        c.Resolved = resolved;
        owner.InvalidateSaveCache();
    }

    public static void RemoveComment(NotePage owner, PageComment c)
    {
        owner.Comments.Remove(c);
        owner.InvalidateSaveCache();
    }

    public static void SetAxisLabels(NotePage owner, ShapeElement axes, string? x, string? y, string? z)
    {
        axes.AxisLabelX = x;
        axes.AxisLabelY = y;
        axes.AxisLabelZ = z;
        owner.InvalidateSaveCache();
    }

    public static void SetName(NotePage owner, string name)
    {
        owner.Name = name;
        owner.InvalidateSaveCache();
    }

    public static void SetCreated(NotePage owner, long utcTicks)
    {
        owner.CreatedTicks = utcTicks;
        owner.InvalidateSaveCache();
    }

    // CONCEPTS-REF 74.4: the Layers panel's direct writes. The panel can still show the page the
    // user has just left, for the moment before it is rebuilt.

    public static void SetLayerName(NotePage owner, int key, string name)
    {
        if (LayerToEdit(owner, key) is not { } l) return;
        l.Name = name;
        owner.InvalidateSaveCache();
    }

    public static void SetLayerHidden(NotePage owner, int key, bool hidden)
    {
        if (LayerToEdit(owner, key) is not { } l) return;
        l.Hidden = hidden;
        owner.InvalidateSaveCache();
    }

    public static void SetLayerOpacity(NotePage owner, int key, float opacity)
    {
        if (LayerToEdit(owner, key) is not { } l) return;
        l.Opacity = opacity;
        owner.InvalidateSaveCache();
    }

    public static void SetActiveLayer(NotePage owner, int key)
    {
        PageLayers.SetActive(owner, key);
        owner.InvalidateSaveCache();
    }

    /// <summary>Resolves a layer for WRITING, and it is deliberately NOT <see cref="PageLayers.Of"/>:
    /// for a page that has never carried a Layers array, <see cref="PageLayers.All"/> hands out a
    /// FRESH stand-in on every call, so a write to it lands nowhere. Only
    /// <see cref="PageLayers.Materialise"/> gives a page a real list. An unknown key writes to no
    /// layer, rather than to the base one a read would fall back to.</summary>
    private static Layer? LayerToEdit(NotePage page, int key) =>
        PageLayers.Materialise(page).Find(l => l.Key == key);
}
