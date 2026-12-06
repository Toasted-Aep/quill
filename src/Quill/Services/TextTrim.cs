using Microsoft.UI.Text;

namespace Quill.Services;

/// <summary>CONCEPTS-REF 56: the trim itself, the half of "trim on next edit
/// only" that has to touch the live document.
///
/// <para>Lives in its own file, over <see cref="RichEditTextDocument"/> and
/// nothing else of WinUI, so that a harness can compile THIS file and drive it
/// against the RichEdit engine Quill ships (<c>WinUIEdit.dll</c>) instead of
/// against a restatement of it. <c>InkSurface.FlushTexts</c> calls it with
/// <c>box.Document</c>; before 56.8 it was a private method of
/// <c>InkSurface</c>, which no harness can link.</para></summary>
public static class TextTrim
{
    /// <summary>What <see cref="FlushBox"/> decided for one box.</summary>
    public enum FlushOutcome
    {
        /// <summary>Nothing has been near the box; its document was not read.</summary>
        NotRead,
        /// <summary>Read, and section 50 refused the write: not edited.</summary>
        NotWritten,
        /// <summary>56.9: the live document is exactly what a refused trim's
        /// restore left behind earlier in this release, so the model, which
        /// already holds the untrimmed edit, is left alone.</summary>
        RefusalKept,
        /// <summary>Written, untrimmed.</summary>
        Written,
        /// <summary>Written, trimmed.</summary>
        Trimmed,
        /// <summary>59.41: the live document is back at the one the box was
        /// reached with, and an earlier flush had written an edit over the
        /// model; the model gets what the box shows - its pre-edit text when
        /// that is what the box shows, else the box's own serialisation
        /// (<see cref="TextFlushPolicy.StoredToRestore"/>, round 7).</summary>
        Restored,
    }

    /// <summary>CONCEPTS-REF 56.9: ONE BOX'S PART OF <c>InkSurface.FlushTexts</c>,
    /// in the order it runs - moved here, like the trim in 56.8, so that
    /// tools/TrimEngineProof can compile it and replay the flush order against
    /// the engine instead of restating it.
    ///
    /// <list type="number">
    /// <item><description><see cref="TextFlushPolicy.NeedsTheDocument"/> - a box
    /// nothing has been near is not even read.</description></item>
    /// <item><description><see cref="TextFlushPolicy.ShouldWriteBack"/>, on the
    /// UNTRIMMED document, so the trim is never the difference that makes a
    /// box look edited.</description></item>
    /// <item><description><b>The refused-trim latch (56.9).</b> A refused trim
    /// whose post-check fired has put the document back with
    /// <c>SetText(FormatRtf)</c>, and section 50's non-idempotence means that
    /// restore leaves the live box one empty paragraph longer than the edit
    /// this same flush stored. <c>InkSurface.RecolourSelection</c> flushes the
    /// same live boxes twice, both releasing (its own flush, then
    /// <c>RebuildTextLayer</c>'s, before the reach latches are cleared), and
    /// so does a page switch that reloads the same page; the second flush
    /// would see a document that differs from the baseline and store the
    /// restored one. So the live serialisation left by a refusal is
    /// remembered in <paramref name="refusedLive"/>, and while the live
    /// document is still exactly that, nothing is written: the model already
    /// holds the untrimmed edit. Any other document - the user typed
    /// something - clears the latch and is written as usual.</description></item>
    /// <item><description><see cref="TextFlushPolicy.MayTrim"/>, then
    /// <see cref="TrimTrailingEmptyParagraphs"/>.</description></item>
    /// </list>
    ///
    /// <para><paramref name="live"/> is the serialisation read (null when the
    /// document was not read); <paramref name="toStore"/> is what the caller
    /// stores in the model, or null to leave the model as it is.</para></summary>
    public static FlushOutcome FlushBox(
        RichEditTextDocument doc, string? stored, bool reached, bool touched, string? baseline, bool releasing,
        ref string? refusedLive, out string? live, out string? toStore)
        => FlushBox(doc, stored, reached, touched, baseline, releasing, isTableCell: false,
                    ref refusedLive, out live, out toStore);

    public static FlushOutcome FlushBox(
        RichEditTextDocument doc, string? stored, bool reached, bool touched, string? baseline, bool releasing,
        bool isTableCell, ref string? refusedLive, out string? live, out string? toStore)
    {
        live = null;
        toStore = null;
        // An empty table cell is normal and persists on the page; do not flush
        // an empty WinUIEdit RTF stub (which carries a trailing \par) into an
        // untouched or unedited empty cell.
        if (isTableCell && string.IsNullOrEmpty(stored) && !touched && !reached)
            return FlushOutcome.NotRead;
        if (!TextFlushPolicy.NeedsTheDocument(stored, reached, touched)) return FlushOutcome.NotRead;
        doc.GetText(TextGetOptions.FormatRtf, out string rtf);
        live = rtf;
        if (isTableCell && string.IsNullOrEmpty(stored) && !touched && baseline != null &&
            string.Equals(baseline, rtf, System.StringComparison.Ordinal))
            return FlushOutcome.NotWritten;
        if (!TextFlushPolicy.ShouldWriteBack(stored, reached, touched, baseline, rtf)) return FlushOutcome.NotWritten;
        // 56.9: the restore's extra paragraph is not an edit.
        if (refusedLive != null && string.Equals(refusedLive, rtf, System.StringComparison.Ordinal))
            return FlushOutcome.RefusalKept;
        refusedLive = null;
        if (TextFlushPolicy.MayTrim(stored, reached, touched, baseline, rtf, releasing))
        {
            string? trimmed = TrimTrailingEmptyParagraphs(doc);
            if (trimmed != null)
            {
                toStore = trimmed;
                return FlushOutcome.Trimmed;
            }
            // Refused, or nothing to drop. If the live document is no longer
            // the one just read, a post-check put it back, and what the restore
            // left is remembered so a second flush in this release cannot store
            // it over the untrimmed edit stored below.
            string now;
            try { doc.GetText(TextGetOptions.FormatRtf, out now); }
            catch { now = rtf; }
            if (!string.Equals(now, rtf, System.StringComparison.Ordinal)) refusedLive = now;
        }
        toStore = rtf;
        return FlushOutcome.Written;
    }

    /// <summary>CONCEPTS-REF 59.41 (round 6): <see cref="FlushBox"/> with the
    /// one thing it cannot do alone - remember what the model held BEFORE the
    /// first edit this reach wrote over it, so that an Undo (or a deleted
    /// keystroke) that brings the live box back to the document it was reached
    /// with puts the same text back into the model. <c>InkSurface.FlushTexts</c>
    /// carries <paramref name="storedBeforeEdit"/> per box, beside the refused-
    /// trim latch, and clears it with the reach latches.
    ///
    /// <para>A flush that writes (<see cref="FlushOutcome.Written"/> or
    /// <see cref="FlushOutcome.Trimmed"/>) keeps the model's previous text the
    /// first time - an EMPTY text too, which is what a new box's model holds, so
    /// that a write having happened is remembered; whether that text may ever be
    /// put back is <see cref="TextFlushPolicy.StoredToRestore"/>'s question, not
    /// this one's. A flush section 50 would refuse as "not edited"
    /// (<see cref="FlushOutcome.NotWritten"/>) instead writes, once, what
    /// <see cref="TextFlushPolicy.StoredToRestore"/> answers when the document is
    /// the baseline and the model is not what the box shows: the pre-edit text
    /// when THAT is what the box shows, else the box's own serialisation
    /// (round 7: never an empty or older text over a box that shows words).
    /// <paramref name="toStore"/> is then that text and
    /// <paramref name="storedBeforeEdit"/> is cleared, so the next edit remembers
    /// the model afresh. Nothing else changes: the refusal stays a refusal for a
    /// box that was never written.</para></summary>
    public static FlushOutcome FlushBox(
        RichEditTextDocument doc, string? stored, bool reached, bool touched, string? baseline, bool releasing,
        ref string? refusedLive, ref string? storedBeforeEdit, out string? live, out string? toStore)
        => FlushBox(doc, stored, reached, touched, baseline, releasing, isTableCell: false,
                    ref refusedLive, ref storedBeforeEdit, out live, out toStore);

    public static FlushOutcome FlushBox(
        RichEditTextDocument doc, string? stored, bool reached, bool touched, string? baseline, bool releasing,
        bool isTableCell, ref string? refusedLive, ref string? storedBeforeEdit, out string? live, out string? toStore)
    {
        var outcome = FlushBox(doc, stored, reached, touched, baseline, releasing, isTableCell, ref refusedLive, out live, out toStore);
        switch (outcome)
        {
            case FlushOutcome.Written:
            case FlushOutcome.Trimmed:
                storedBeforeEdit ??= stored ?? string.Empty;
                break;
            case FlushOutcome.NotWritten when live != null:
                string? back = TextFlushPolicy.StoredToRestore(storedBeforeEdit, stored, baseline, live);
                if (back != null)
                {
                    toStore = back;
                    storedBeforeEdit = null;
                    return FlushOutcome.Restored;
                }
                break;
        }
        return outcome;
    }

    /// <summary>Loads a table cell's stored RTF into <paramref name="doc"/> and
    /// removes the phantom trailing empty paragraph that
    /// <c>RichEditTextDocument.SetText(FormatRtf)</c> adds after a trailing
    /// <c>\par</c> (and any pure-default empty-cell paragraph accumulation),
    /// while leaving every character, picture, list item, alignment, inline
    /// formatting run, and user-typed blank line intact, and keeping the
    /// control's undo buffer clean (<c>CanUndo() == false</c>).</summary>
    public static bool LoadCellDocument(RichEditTextDocument doc, string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return false;
        doc.SetText(TextSetOptions.FormatRtf, rtf);
        return TrimLoadedCellTrailingParagraph(doc, rtf);
    }

    /// <summary>Post-<c>SetText(FormatRtf)</c> companion for table cells: strips
    /// only the default trailing empty paragraph added by <c>SetText</c> for
    /// RTF ending in <c>\par</c> (or all extra default blank paragraphs on an
    /// empty cell with no characters, pictures, or formatting changes).</summary>
    public static bool TrimLoadedCellTrailingParagraph(RichEditTextDocument doc, string rtf)
    {
        if (!TextFlushPolicy.RtfEndsWithTrailingPar(rtf)) return false;
        if (TextFlushPolicy.ContainsTableStructure(rtf)) return false;
        try
        {
            var story = doc.GetRange(0, 0);
            story.Expand(TextRangeUnit.Story);
            story.GetText(TextGetOptions.None, out string plain);
            if (story.StartPosition != 0 || story.EndPosition - story.StartPosition != plain.Length) return false;
            if (TextFlushPolicy.PlainTextShowsTable(plain)) return false;
            if (plain.Length < 2 || plain[^1] != '\r' || plain[^2] != '\r') return false;

            // The final mark added by SetText after \par must be a plain empty paragraph.
            var phantom = doc.GetRange(plain.Length - 1, plain.Length);
            if (phantom.ParagraphFormat.ListType != MarkerType.None) return false;

            bool allEmptyMarks = true;
            for (int i = 0; i < plain.Length; i++)
            {
                if (plain[i] != '\r') { allEmptyMarks = false; break; }
            }

            int cutStart;
            int cutLen;
            ITextParagraphFormat keepPara;
            ITextCharacterFormat keepChar;

            if (allEmptyMarks)
            {
                var first = doc.GetRange(0, 1);
                var p0Para = first.ParagraphFormat.GetClone();
                var p0Char = first.CharacterFormat.GetClone();

                // Only collapse multiple empty paragraphs on an empty cell when every
                // trailing empty paragraph is pure app default (no list marker and no
                // formatting differences from paragraph 0).
                bool allDefaultEmpty = true;
                for (int i = 1; i < plain.Length - 1; i++)
                {
                    var r = doc.GetRange(i, i + 1);
                    if (r.ParagraphFormat.ListType != MarkerType.None ||
                        !r.ParagraphFormat.IsEqual(p0Para) ||
                        !r.CharacterFormat.IsEqual(p0Char))
                    {
                        allDefaultEmpty = false;
                        break;
                    }
                }

                if (allDefaultEmpty)
                {
                    cutStart = 0;
                    cutLen = plain.Length - 1;
                    keepPara = p0Para;
                    keepChar = p0Char;
                }
                else
                {
                    // Preserve user-formatted blank paragraphs; drop only SetText's 1 phantom mark.
                    var prev = doc.GetRange(plain.Length - 2, plain.Length - 1);
                    cutStart = plain.Length - 2;
                    cutLen = 1;
                    keepPara = prev.ParagraphFormat.GetClone();
                    keepChar = prev.CharacterFormat.GetClone();
                }
            }
            else
            {
                // Non-empty cell: drop ONLY the 1 phantom paragraph mark SetText added after \par.
                // Any blank line the user typed (e.g. "abc\r\r" saved as "abc\par\par}" -> loaded as
                // "abc\r\r\r") keeps its blank line ("abc\r\r") untouched.
                var prev = doc.GetRange(plain.Length - 2, plain.Length - 1);
                cutStart = plain.Length - 2;
                cutLen = 1;
                keepPara = prev.ParagraphFormat.GetClone();
                keepChar = prev.CharacterFormat.GetClone();
            }

            string expectedAfter = plain.Remove(cutStart, cutLen);
            uint prevUndo = doc.UndoLimit;
            doc.UndoLimit = 0;
            try
            {
                var cut = doc.GetRange(cutStart, cutStart + cutLen);
                cut.GetText(TextGetOptions.None, out string doomed);
                if (doomed != new string('\r', cutLen)) return false;

                cut.Text = string.Empty;

                var check = doc.GetRange(0, 0);
                check.Expand(TextRangeUnit.Story);
                check.GetText(TextGetOptions.None, out string after);
                if (after != expectedAfter || after.Length < 1)
                {
                    try { doc.SetText(TextSetOptions.FormatRtf, rtf); } catch { }
                    return false;
                }

                var newLast = doc.GetRange(after.Length - 1, after.Length);
                if (!newLast.ParagraphFormat.IsEqual(keepPara)) newLast.ParagraphFormat = keepPara;
                if (!newLast.CharacterFormat.IsEqual(keepChar)) newLast.CharacterFormat = keepChar;

                var recheck = doc.GetRange(0, 0);
                recheck.Expand(TextRangeUnit.Story);
                recheck.GetText(TextGetOptions.None, out string afterCopy);
                var verifiedLast = afterCopy.Length == after.Length && after.Length > 0
                    ? doc.GetRange(after.Length - 1, after.Length)
                    : null;
                if (afterCopy != expectedAfter || verifiedLast == null ||
                    !verifiedLast.ParagraphFormat.IsEqual(keepPara) ||
                    !verifiedLast.CharacterFormat.IsEqual(keepChar))
                {
                    try { doc.SetText(TextSetOptions.FormatRtf, rtf); } catch { }
                    return false;
                }
                return true;
            }
            finally
            {
                doc.UndoLimit = prevUndo;
            }
        }
        catch
        {
            try { doc.SetText(TextSetOptions.FormatRtf, rtf); } catch { }
            return false;
        }
    }

    /// <summary>§56: deletes a released box's trailing empty paragraphs past
    /// the first THROUGH ITS OWN DOCUMENT MODEL and returns the control's own
    /// serialisation of the result, or null when nothing was dropped.
    ///
    /// <para>No RTF is edited as a string: the characters to delete are chosen
    /// by <see cref="TextFlushPolicy.EmptyParagraphMarksToDrop"/> over the
    /// story's plain text, deleted with <c>ITextRange</c>, and what is stored is
    /// whatever <c>GetText(FormatRtf)</c> then says — bytes the control emitted,
    /// which is §50.2's condition.</para>
    ///
    /// <para>Every step refuses rather than guesses: the story's text must map
    /// one character to one position (no hidden or object text that would
    /// shift the indices), the range must be nothing but paragraph marks
    /// immediately before it is deleted, and afterwards the story must read
    /// exactly as the old text with that range removed. If the last check
    /// fails the document is put back from the serialisation read at the start
    /// of this flush — the box is being released, so the only cost is §50's
    /// one extra paragraph, and nothing the user wrote is lost.</para>
    ///
    /// <para><b>56.8, TABLES.</b> The range function sees only plain text and
    /// cannot tell a table's marks from paragraph marks; were a cell mark or a
    /// row end a bare carriage return, it would delete an empty cell and a row
    /// end. Quill writes no table RTF, but MainWindow's two
    /// <c>Document.Selection.Paste(0)</c> calls have no sanitiser in front of
    /// them. So a box with table structure is not trimmed at all, and two
    /// independent refusals say so: the control's own serialisation is put to
    /// <see cref="TextFlushPolicy.ContainsTableStructure"/> before anything
    /// else, and the story's plain text to
    /// <see cref="TextFlushPolicy.PlainTextShowsTable"/> before any range is
    /// chosen. Both are tests over a string, never a parse and never an
    /// edit.</para>
    ///
    /// <para><b>56.8, THE SURVIVOR'S FORMATTING.</b> The mark that has to
    /// survive is the story's last, but the blank line the USER left is the
    /// FIRST of the trailing run. Its paragraph formatting, and its mark's
    /// character formatting, are captured before the delete and copied onto the
    /// survivor after it - and only when they differ, so the ordinary case puts
    /// no extra edit through the control. The copy is verified exactly as the
    /// delete is, with <c>IsEqual</c> and an unchanged plain text; if it does
    /// not take, the document goes back and the edit is stored
    /// untrimmed.</para>
    ///
    /// <para><b>56.9, LIST ITEMS.</b> An empty list item shows a bullet or a
    /// number; the section 50 growth never creates one. So the engine is asked,
    /// mark by mark, which paragraphs from the range's start onward are list
    /// items (<c>ParagraphFormat.ListType</c>), and the range is cut to the
    /// marks after the last of them
    /// (<see cref="TextFlushPolicy.EmptyParagraphMarksToDrop(string?, IEnumerable{int}?)"/>).
    /// Plain empty paragraphs after an empty list item may still go; the item
    /// never does.</para></summary>
    public static string? TrimTrailingEmptyParagraphs(RichEditTextDocument doc) =>
        TrimTrailingEmptyParagraphs(doc, out _);

    /// <summary>Which of <see cref="TrimTrailingEmptyParagraphs(RichEditTextDocument, out TrimRefusal)"/>'s
    /// refusals answered, or <see cref="TrimRefusal.None"/> when it trimmed.</summary>
    public enum TrimRefusal
    {
        /// <summary>Trimmed.</summary>
        None,
        /// <summary>The document could not be read.</summary>
        Unreadable,
        /// <summary>Either table refusal (56.8).</summary>
        Table,
        /// <summary>The story's span is not its plain text's length.</summary>
        Span,
        /// <summary>Nothing to drop, or only list items to drop (56.9).</summary>
        NothingToDrop,
        /// <summary>The doomed range was not all paragraph marks when re-read.</summary>
        NotAllMarks,
        /// <summary>After the delete the story was not the old text less the range;
        /// the document was put back.</summary>
        PostDeleteText,
        /// <summary>After the delete the survivor's formatting was not what it had
        /// been; the document was put back.</summary>
        SurvivorChanged,
        /// <summary>The first empty paragraph's formatting did not take on the
        /// survivor (56.8); the document was put back.</summary>
        CopyNotTaken,
        /// <summary>The engine threw.</summary>
        Threw,
    }

    /// <summary>56.9: the same trim, also saying WHICH refusal answered - so
    /// tools/TrimEngineProof can prove that a given shape is turned away by the
    /// check it is meant to be turned away by, and not by a later one that
    /// happens to catch it too. The behaviour is the one-argument form's; the
    /// value is set as each stage is entered, so a <c>return null</c> reports
    /// the stage it returned from.</summary>
    public static string? TrimTrailingEmptyParagraphs(RichEditTextDocument doc, out TrimRefusal refusal)
    {
        refusal = TrimRefusal.Unreadable;
        string before;
        try { doc.GetText(TextGetOptions.FormatRtf, out before); }
        catch { return null; }
        refusal = TrimRefusal.Table;
        // 56.8: TABLES. EmptyParagraphMarksToDrop cannot tell a table's marks
        // from paragraph marks - driven with a story whose cell mark and row
        // end are '\r' it answers with the empty cell AND the row end, and
        // deleting those would destroy the table rather than drop blank lines.
        // This is a gate and nothing else:
        // a substring test over the string the control has just produced. Any
        // doubt stores the untrimmed edit, which is 50's own behaviour.
        if (TextFlushPolicy.ContainsTableStructure(before)) return null;
        try
        {
            var story = doc.GetRange(0, 0);
            story.Expand(TextRangeUnit.Story);
            story.GetText(TextGetOptions.None, out string plain);
            refusal = TrimRefusal.Span;
            if (story.StartPosition != 0 || story.EndPosition - story.StartPosition != plain.Length) return null;
            refusal = TrimRefusal.Table;
            // 56.8: the second table refusal, over the very string the range is
            // taken from - on this engine a row reads U+FFF9 CR ... U+0007 ...
            // U+FFFB CR. Independent of the RTF gate above; either refuses.
            if (TextFlushPolicy.PlainTextShowsTable(plain)) return null;
            refusal = TrimRefusal.NothingToDrop;
            var (start, length) = TextFlushPolicy.EmptyParagraphMarksToDrop(plain);
            if (length <= 0) return null;
            // 56.9: LIST ITEMS ARE THE USER'S. An empty list item shows a bullet
            // or a number, and the section 50 growth never makes one, so the
            // run that may go stops at the last list item. The engine is asked
            // about every mark from the range's start to the story's end; any
            // answer but None (Undefined included) counts as a list item.
            var listItemMarks = new List<int>();
            for (int i = start; i < plain.Length; i++)
                if (plain[i] == '\r' && doc.GetRange(i, i + 1).ParagraphFormat.ListType != MarkerType.None)
                    listItemMarks.Add(i);
            (start, length) = TextFlushPolicy.EmptyParagraphMarksToDrop(plain, listItemMarks);
            if (length <= 0) return null;

            var cut = doc.GetRange(start, start + length);
            cut.GetText(TextGetOptions.None, out string doomed);
            refusal = TrimRefusal.NotAllMarks;
            if (doomed != new string('\r', length)) return null;

            // The paragraph that survives at the end must still be the one that
            // was there: its paragraph formatting and its mark's character
            // formatting are captured now and compared after the delete. Which
            // mark RichEdit keeps when marks are deleted is the engine's
            // behaviour: tools/TrimEngineProof measured that it keeps the last,
            // but an engine not measured there is checked here, not assumed.
            int last = plain.Length - 1;
            var finalBefore = doc.GetRange(last, last + 1);
            var paraBefore = finalBefore.ParagraphFormat.GetClone();
            var charBefore = finalBefore.CharacterFormat.GetClone();

            // 56.8: and the formatting of the FIRST trailing empty paragraph -
            // the range's own Start, which is the blank line the user typed if
            // any of them is theirs. The survivor is forced (the story's final
            // mark cannot be deleted); its formatting is not.
            var firstEmpty = doc.GetRange(start, start + 1);
            var paraFirst = firstEmpty.ParagraphFormat.GetClone();
            var charFirst = firstEmpty.CharacterFormat.GetClone();

            cut.Text = string.Empty;

            var check = doc.GetRange(0, 0);
            check.Expand(TextRangeUnit.Story);
            check.GetText(TextGetOptions.None, out string after);
            int lastAfter = after.Length - 1;
            var finalAfter = lastAfter >= 0 ? doc.GetRange(lastAfter, lastAfter + 1) : null;
            // 56.9: the post-delete PLAIN-TEXT check stands on its own, so
            // TrimRefusal can say it was this one that answered. On the engine
            // it is what turns away Add link after Ctrl+A (TrimEngineProof 8r),
            // where the delete would take the linked words with the marks.
            refusal = TrimRefusal.PostDeleteText;
            if (after != plain.Remove(start, length))
            {
                try { doc.SetText(TextSetOptions.FormatRtf, before); } catch { }
                return null;
            }
            refusal = TrimRefusal.SurvivorChanged;
            if (finalAfter == null ||
                !finalAfter.ParagraphFormat.IsEqual(paraBefore) ||
                !finalAfter.CharacterFormat.IsEqual(charBefore))
            {
                try { doc.SetText(TextSetOptions.FormatRtf, before); } catch { }
                return null;
            }
            // 56.8: the survivor now carries the LAST trailing mark's
            // formatting (the check above proves the control kept it). What the
            // user set on their own blank line is the FIRST one's, so it is
            // copied across - only when the two differ, so the ordinary case
            // makes no further edit - and then verified the same way: IsEqual
            // on both formats, and a plain text that has not moved. If it does
            // not take, the document goes back and the edit is stored
            // untrimmed, which is 50's behaviour and loses nothing the user
            // wrote.
            if (!finalAfter.ParagraphFormat.IsEqual(paraFirst) ||
                !finalAfter.CharacterFormat.IsEqual(charFirst))
            {
                refusal = TrimRefusal.CopyNotTaken;
                finalAfter.ParagraphFormat = paraFirst;
                finalAfter.CharacterFormat = charFirst;
                var recheck = doc.GetRange(0, 0);
                recheck.Expand(TextRangeUnit.Story);
                recheck.GetText(TextGetOptions.None, out string afterCopy);
                var copied = afterCopy.Length == after.Length && after.Length > 0
                    ? doc.GetRange(after.Length - 1, after.Length)
                    : null;
                if (afterCopy != after || copied == null ||
                    !copied.ParagraphFormat.IsEqual(paraFirst) ||
                    !copied.CharacterFormat.IsEqual(charFirst))
                {
                    try { doc.SetText(TextSetOptions.FormatRtf, before); } catch { }
                    return null;
                }
            }
            doc.GetText(TextGetOptions.FormatRtf, out string trimmed);
            refusal = TrimRefusal.None;
            return trimmed;
        }
        catch
        {
            refusal = TrimRefusal.Threw;
            return null;
        }
    }
}
