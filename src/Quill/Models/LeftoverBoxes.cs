using Quill.Services;

namespace Quill.Models;

/// <summary>ROUND 10 (CONCEPTS-REF 59.68, the owner's ruling of 2026-10-19): ON PAGE LOAD, THE
/// COMPLETELY EMPTY TEXT BOXES THE OLD BUG LEFT BEHIND ARE REMOVED.
///
/// <para><b>What they are.</b> Before round 8 a Text-tool box that one Ctrl+Z emptied and that was
/// closed while it still had the focus was saved as an empty text element: invisible on the page,
/// counted in it, and restored on every reopen (screen run 30 step 1 h2). Round 8 stopped new ones
/// being saved; libraries written before it still hold them.</para>
///
/// <para><b>The rule, and how narrow it is.</b> A box is removed only when it is a FREE box (never a
/// table cell: the table needs a text element in every slot), holds NOTHING (<see
/// cref="RtfPlainText.HoldsNothing"/>: no character at all - not a space, not a tab, not more than
/// the story's one final paragraph mark, no picture or field), is not padlocked, and has no fill and
/// no border of its own (a coloured empty box is something the user can see). Anything else stays,
/// exactly as it was saved.</para>
///
/// <para>A pre-existing box the user empties BY HAND and closes while it is focused is KEPT by the
/// release (the owner's ruling of 2026-10-19; <see cref="PasteRoute.DiscardEmptyOnRelease"/>): it is
/// saved empty. On the NEXT load it is, by this rule, indistinguishable from a leftover and is
/// removed then.</para></summary>
public static class LeftoverBoxes
{
    /// <summary>Whether this saved text element is a leftover empty box.</summary>
    public static bool IsLeftover(TextElement t)
        => t.TableId == null
           && !t.Locked
           && string.IsNullOrEmpty(t.FillColor)
           && string.IsNullOrEmpty(t.BorderColor)
           && !(t.BorderWidth is > 0)
           && RtfPlainText.HoldsNothing(t.Rtf);

    /// <summary>The page's leftover boxes, in the page's order.</summary>
    public static List<TextElement> Find(IEnumerable<TextElement> texts) => texts.Where(IsLeftover).ToList();

    /// <summary>The line the removal logs for one box (what it was and where it was; never its words,
    /// it has none).</summary>
    public static string LogLine(DateTime now, Guid pageId, TextElement t)
        => FormattableString.Invariant(
            $"[{now:yyyy-MM-dd HH:mm:ss}] removed an empty text box on load: page {pageId:N}, box {t.Id:N}, x {t.X:0.#}, y {t.Y:0.#}, width {t.Width:0.#}, layer {t.LayerKey}, created {t.CreatedTicks}");
}
