using Quill.Services;

namespace Quill.Models;

/// <summary>ROUND 11 (CONCEPTS-REF 59.72, the owner's ruling of 2026-10-20): THE COMPLETELY EMPTY TEXT
/// BOXES THE OLD BUG LEFT BEHIND ARE SWEPT ONCE PER LIBRARY - never on a page load, never again.
///
/// <para><b>What they are.</b> Before round 8 a Text-tool box that one Ctrl+Z emptied and that was
/// closed while it still had the focus was saved as an empty text element: invisible on the page,
/// counted in it, and restored on every reopen (screen run 30 step 1 h2). Round 8 stopped new ones
/// being saved; libraries written before it still hold them.</para>
///
/// <para><b>What round 10 did, and why it is gone.</b> Round 10 removed them in <c>InkSurface.LoadPage</c>.
/// LoadPage also runs on a sync tick that brings another PC's change for the current page, in the
/// export loops (they switch through every page and back) and on a click on the current page in the
/// tree - so a box the user had emptied by hand, which the owner's ruling of 2026-10-19 says is KEPT,
/// was removed in the middle of the visit (even while focused), and each removal then synced to the
/// owner's other PCs as a delete. Nothing in LoadPage removes anything now.</para>
///
/// <para><b>The ruling.</b> <see cref="SweepOnce"/> is run by the window the first time a build that has
/// it opens a library (<see cref="Library.EmptyBoxSweepDone"/> false): it removes the leftovers across
/// EVERY page, logs each removal, and records in the library that the sweep is done; the window then saves.
/// After that an empty box is never removed - a box emptied by hand stays, saved empty, whatever
/// happens next (a reload, a sync merge, an export). A library written by an older build has no record
/// and is swept once.</para>
///
/// <para><b>The rule, and how narrow it is.</b> A box is removed only when it is a FREE box (never a
/// table cell: the table needs a text element in every slot), holds NOTHING (<see
/// cref="RtfPlainText.HoldsNothing"/>: no character at all - not a space, not a tab, not more than
/// the story's one final paragraph mark, no picture or field), is not padlocked, and has no fill and
/// no border of its own (a coloured empty box is something the user can see). Anything else stays,
/// exactly as it was saved.</para></summary>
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

    /// <summary>What a call of <see cref="SweepOnce"/> did.</summary>
    public sealed record SweepResult(bool Ran, int Removed, IReadOnlyList<string> LogLines);

    /// <summary>THE ONE-TIME SWEEP of a library (the owner's ruling of 2026-10-20). Does nothing when
    /// <see cref="Library.EmptyBoxSweepDone"/> is already true (<c>Ran</c> false). Otherwise: finds the
    /// leftover boxes on every page of every section of every notebook, hands their log lines to
    /// <paramref name="log"/> BEFORE anything is removed (a log that throws stops the sweep with the
    /// library untouched and the record unset, so a later open tries again), removes exactly them, and
    /// sets the record. Removes nothing else, and never runs a second time on the same library.</summary>
    public static SweepResult SweepOnce(Library lib, DateTime now, Action<IReadOnlyList<string>> log)
    {
        if (lib.EmptyBoxSweepDone) return new SweepResult(false, 0, Array.Empty<string>());
        var found = new List<(NotePage Page, List<TextElement> Boxes)>();
        foreach (var nb in lib.Notebooks)
            foreach (var sec in nb.Sections)
                foreach (var page in sec.Pages)
                {
                    var boxes = Find(page.Texts);
                    if (boxes.Count > 0) found.Add((page, boxes));
                }
        var lines = found.SelectMany(f => f.Boxes.Select(b => LogLine(now, f.Page.Id, b))).ToList();
        if (lines.Count > 0) log(lines);
        foreach (var (page, boxes) in found)
        {
            page.Texts.RemoveAll(new HashSet<TextElement>(boxes).Contains);
            page.InvalidateSaveCache();
        }
        lib.EmptyBoxSweepDone = true;
        return new SweepResult(true, lines.Count, lines);
    }

    /// <summary>The line the removal logs for one box (what it was and where it was; never its words,
    /// it has none).</summary>
    public static string LogLine(DateTime now, Guid pageId, TextElement t)
        => FormattableString.Invariant(
            $"[{now:yyyy-MM-dd HH:mm:ss}] removed an empty text box in the one-time sweep: page {pageId:N}, box {t.Id:N}, x {t.X:0.#}, y {t.Y:0.#}, width {t.Width:0.#}, layer {t.LayerKey}, created {t.CreatedTicks}");
}
