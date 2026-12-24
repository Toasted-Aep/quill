using Microsoft.UI.Text;
using Windows.UI;

namespace Quill.Services;

/// <summary>CONCEPTS-REF 78.10: writing a colour or a whole stored document into a live
/// text box without losing what the words look like. Over <see cref="RichEditTextDocument"/>
/// and nothing else of WinUI, so the harnesses run it on the engine and on the real control.
///
/// <para><b>Measured on both.</b> <c>SetDefaultCharacterFormat</c> on a document that has
/// words in it can put EVERY word back to the default: bold, italic and sizes go, not only
/// the colour that was being changed. And the first time a box loads, its template puts
/// every word at the box's own font size.</para></summary>
public static class TextStamp
{
    /// <summary>One colour across the whole document, and nothing else about it changed. The
    /// default format, which the next character typed into an EMPTY box takes, is only set
    /// when the box is empty; in a box with words the new character takes its neighbour's.</summary>
    public static void Colour(RichEditTextDocument doc, Color ink)
    {
        try
        {
            doc.GetText(TextGetOptions.None, out string words);
            if (words.All(c => c is '\r' or '\n' or '\0'))
            {
                var dcf = doc.GetDefaultCharacterFormat();
                dcf.ForegroundColor = ink;
                doc.SetDefaultCharacterFormat(dcf);
            }
        }
        catch { }
        try { doc.GetRange(0, int.MaxValue).CharacterFormat.ForegroundColor = ink; }
        catch { }
    }

    /// <summary>Puts the document a box was built from back into it, after the template has
    /// flattened it. <paramref name="ink"/> is the page's ink, or the box's own colour, for a
    /// document with no run colours of its own to keep; null leaves the colours it names.
    /// A header cell's bold is the control's and not the document's, so it is given again.</summary>
    public static void PutBack(RichEditTextDocument doc, string rtf, bool cell, Color? ink, bool header)
    {
        if (cell) TextTrim.LoadCellDocument(doc, rtf);
        else doc.SetText(TextSetOptions.FormatRtf, rtf);
        if (ink is { } c) Colour(doc, c);
        if (header) doc.GetRange(0, int.MaxValue).CharacterFormat.Bold = FormatEffect.On;
    }
}
