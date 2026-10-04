using Microsoft.UI.Text;

namespace Quill.Services;

/// <summary>What one <see cref="BoxPaste.Insert"/> put in the box.</summary>
public enum BoxPasteOutcome
{
    /// <summary>Nothing went in (no text, or the engine refused every insert).</summary>
    Nothing,
    /// <summary>The words, in the box's own format.</summary>
    Text,
    /// <summary>The clipboard's RTF, formatting and all.</summary>
    Rtf,
    /// <summary>Markdown converted to rich text.</summary>
    Markdown,
    /// <summary>The RTF or markdown insert did not go in, so the words did.</summary>
    FellBackToText,
}

/// <summary>
/// CONCEPTS-REF §59.19 (round 3): THE ONE PLACE CLIPBOARD TEXT GOES INTO A BOX.
/// <c>MainWindow.PasteTextIntoBoxAsync</c> reads the clipboard, asks
/// <see cref="PasteRoute.ForText"/> which kind of insert it is, and calls
/// <see cref="Insert"/> once with <c>box.Document</c>.
///
/// <para><b>Why not <c>Selection.Paste(0)</c>.</b> Round 2 sent every
/// non-markdown, non-plain text through RichEdit's own best-format paste. On
/// the engine Quill ships that paste takes a clipboard's BITMAP over its text
/// whenever there is no RTF (an Excel range as other apps put it, a browser
/// selection with an image): the box got an inline picture and the text was
/// lost. The review's headless probe showed it; tools/PasteEngineProof now
/// measures it. So Quill chooses the format itself and never calls
/// <c>Paste</c>: RTF through <c>SetText(FormatRtf)</c>, words through
/// <c>SetText(None)</c>, markdown through <see cref="MarkdownRtf.Convert"/>.</para>
///
/// <para><b>Markdown blocks (the owner's ruling).</b> A block - text with a
/// heading or a list line (<see cref="MarkdownRtf.HasBlock"/>) - goes on lines
/// of its own: pasted mid-line it starts on a new line, and the text after the
/// caret moves to the line below it. The user's own line is split with a
/// paragraph mark the engine inserts, so both halves keep the user's own
/// paragraph format and are never turned into a bullet or a heading. Every
/// block line keeps its format, the last included; when nothing follows the
/// caret, the last line takes the place of the (empty) rest of the line
/// instead of leaving an extra empty paragraph, and keeps its own paragraph
/// format. Inline-only markdown (<c>**b**</c>, a code span) pasted mid-line
/// stays inline. After any markdown insert the caret sits at the end of the
/// pasted text and gets the caret's own character format back, so what is
/// typed next looks as it did before the paste (round 2's restore).</para>
///
/// <para><b>Exactly once.</b> Every insert happens in one <c>SetText</c>, and
/// "inserted" is known only after it returns. A failed RTF or markdown insert
/// falls back to the words ONCE, and only when nothing went in; nothing is
/// inserted after a successful insert. The whole paste is one undo group where
/// the engine offers one. <i>(Round 4: round 3's "one undo step" was false
/// for a block whose last line is a list item pasted onto an EMPTY line - one
/// Undo left that line a bullet. Now measured on the engine at every
/// position: one Undo gives back the text and every paragraph's and
/// character's format, and a second Undo undoes exactly the edit before the
/// paste - tools/PasteEngineProof part G.)</i></para>
///
/// <para>Over <see cref="RichEditTextDocument"/> and nothing else of WinUI, so
/// tools/PasteEngineProof compiles THIS file and runs it against
/// <c>WinUIEdit.dll</c>.</para>
/// </summary>
public static class BoxPaste
{
    /// <summary>Inserts <paramref name="text"/> (or <paramref name="rtf"/>)
    /// at the document's selection, once, the way <paramref name="how"/> says.</summary>
    public static BoxPasteOutcome Insert(RichEditTextDocument doc, TextInsert how, string? text, string? rtf,
                                         string font, double defaultFontSize)
    {
        bool grouped = false;
        try { doc.BeginUndoGroup(); grouped = true; } catch { }
        try
        {
            switch (how)
            {
                case TextInsert.Rtf when rtf != null:
                    if (InsertRtf(doc, rtf)) return BoxPasteOutcome.Rtf;
                    return InsertWords(doc, text) ? BoxPasteOutcome.FellBackToText : BoxPasteOutcome.Nothing;
                case TextInsert.Markdown when text != null:
                    if (InsertMarkdown(doc, text, font, defaultFontSize)) return BoxPasteOutcome.Markdown;
                    return InsertWords(doc, text) ? BoxPasteOutcome.FellBackToText : BoxPasteOutcome.Nothing;
                default:
                    // Text, PlainText, and an RTF clipboard whose RTF could not be read
                    return InsertWords(doc, text) ? BoxPasteOutcome.Text : BoxPasteOutcome.Nothing;
            }
        }
        finally
        {
            if (grouped) try { doc.EndUndoGroup(); } catch { }
        }
    }

    /// <summary>The words, at the selection, in its format; the caret after
    /// them. <c>SetText</c>, not <c>TypeText</c>: typing is subject to
    /// overtype and would eat the characters after the caret.</summary>
    private static bool InsertWords(RichEditTextDocument doc, string? text)
    {
        if (text == null) return false;
        ITextSelection sel;
        try
        {
            sel = doc.Selection;
            sel.SetText(TextSetOptions.None, PasteRoute.ForTyping(text));
        }
        catch { return false; }
        try { sel.Collapse(false); } catch { }
        return true;
    }

    /// <summary>The clipboard's RTF, formatting and all; the caret after it.
    /// §59.19 (round 4): false - and the caller inserts the plain words, or
    /// reports that nothing went in - when the payload is not RTF
    /// (<see cref="PasteRoute.IsRtf"/>; round 3 put a non-RTF payload into the
    /// box as literal text) or when the engine inserted nothing from it
    /// (round 3 then reported an RTF paste and the words were lost).
    /// §59.38 (round 5): <see cref="PasteRoute.IsRtf"/> now asks for what the
    /// engine asks for (<c>{\rtf1</c>); and if the engine still took a payload
    /// as literal text (the box now holds the raw payload,
    /// <see cref="PasteRoute.InsertedAsLiteral"/>), that text is taken back
    /// out - inside the paste's one undo group - and the words go in instead.</summary>
    private static bool InsertRtf(RichEditTextDocument doc, string rtf)
    {
        if (!PasteRoute.IsRtf(rtf)) return false;
        ITextSelection sel;
        try
        {
            sel = doc.Selection;
            sel.SetText(TextSetOptions.FormatRtf, rtf);
            if (sel.StartPosition == sel.EndPosition) return false;
            sel.GetText(TextGetOptions.None, out string put);
            if (PasteRoute.InsertedAsLiteral(put, rtf)) { sel.SetText(TextSetOptions.None, ""); return false; }
        }
        catch { return false; }
        try { sel.Collapse(false); } catch { }
        return true;
    }

    /// <summary>True once the converted text is in the box; false only when
    /// nothing of it went in (the caller then inserts the words instead).</summary>
    private static bool InsertMarkdown(RichEditTextDocument doc, string md, string font, double defaultFontSize)
    {
        ITextSelection sel;
        ITextCharacterFormat? caretFormat = null;
        try { sel = doc.Selection; } catch { return false; }
        try { caretFormat = sel.CharacterFormat.GetClone(); } catch { }
        string rtf = MarkdownRtf.Convert(md, font, defaultFontSize);

        if (!MarkdownRtf.HasBlock(md))
        {
            // Inline marks only: in the user's line, where the caret is.
            try { sel.SetText(TextSetOptions.FormatRtf, rtf); }
            catch { return false; }
            try { sel.Collapse(false); } catch { }
            Restore(sel, caretFormat);
            return true;
        }

        // A BLOCK. What was selected is replaced, as by any paste.
        int split = -1;
        try
        {
            if (sel.StartPosition != sel.EndPosition) sel.SetText(TextSetOptions.None, "");
            sel.Collapse(true);
            if (!AtParagraphStart(doc, sel.StartPosition))
            {
                // The block starts on a new line: the engine splits the user's
                // line, so both halves keep the user's paragraph format.
                split = sel.StartPosition;
                sel.SetText(TextSetOptions.None, "\r");
                sel.Collapse(false);
            }
        }
        catch { Unsplit(doc, split); return false; }

        int start;
        try
        {
            start = sel.StartPosition;
            sel.SetText(TextSetOptions.FormatRtf, rtf);
        }
        catch { Unsplit(doc, split); return false; }

        // In the box. Nothing below inserts; each step only tidies.
        int caret;
        try
        {
            int end = sel.EndPosition;
            caret = end;
            if (!MarkdownRtf.EndsWithLineBreak(md) && end > start && CharAt(doc, end - 1) == '\r')
            {
                // The block's last paragraph mark is Quill's, not the user's:
                // the caret goes before it, at the end of the pasted text.
                caret = end - 1;
                if (CharAt(doc, end) == '\r')
                {
                    // Nothing followed the caret: the last line takes the
                    // place of the empty rest of the line and keeps its own
                    // paragraph format (its bullet), instead of leaving an
                    // extra empty paragraph behind.
                    // §59.20 (round 4): the empty paragraph's mark is given
                    // the last line's paragraph format BEFORE the block's own
                    // mark is deleted. Round 3 deleted first and set the
                    // format after (a no-op: the engine had already kept it),
                    // and then ONE Undo put the text back but left the empty
                    // line a bullet, and the next Undo undid the user's
                    // previous edit. Measured at every position by
                    // tools/PasteEngineProof part G; a deletion of the empty
                    // paragraph instead cannot work on the story's final
                    // paragraph, whose mark the engine never deletes.
                    var own = doc.GetRange(end - 1, end).ParagraphFormat.GetClone();
                    doc.GetRange(end, end + 1).ParagraphFormat.SetClone(own);
                    doc.GetRange(end - 1, end).SetText(TextSetOptions.None, "");
                }
            }
        }
        catch { try { caret = sel.EndPosition; } catch { caret = 0; } }
        try { sel.SetRange(caret, caret); } catch { }
        Restore(sel, caretFormat);
        return true;
    }

    private static void Restore(ITextSelection sel, ITextCharacterFormat? caretFormat)
    {
        try { if (caretFormat != null) sel.CharacterFormat.SetClone(caretFormat); } catch { }
    }

    private static void Unsplit(RichEditTextDocument doc, int split)
    {
        if (split < 0) return;
        try
        {
            var r = doc.GetRange(split, split + 1);
            r.GetText(TextGetOptions.None, out string c);
            if (c == "\r") r.SetText(TextSetOptions.None, "");
            doc.Selection.SetRange(split, split);
        }
        catch { }
    }

    private static bool AtParagraphStart(RichEditTextDocument doc, int at) => at <= 0 || CharAt(doc, at - 1) == '\r';

    private static char CharAt(RichEditTextDocument doc, int at)
    {
        try
        {
            doc.GetRange(at, at + 1).GetText(TextGetOptions.None, out string c);
            return c.Length > 0 ? c[0] : '\0';
        }
        catch { return '\0'; }
    }
}
