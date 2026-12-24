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
}
