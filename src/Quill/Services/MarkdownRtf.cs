using System.Text;

namespace Quill.Services;

/// <summary>
/// §59.4 / §59.10 (TODO 8.20): markdown-shaped clipboard text as rich text.
/// Moved out of <c>MainWindow.MarkdownToRtf</c>; it converts headings
/// (<c># </c>, <c>## </c>, <c>### </c>), <c>- </c>/<c>* </c> bullets, and inline
/// bold, italic, strike and code. Put right on the way:
/// <list type="number">
/// <item>Lines are SEPARATED by <c>\par</c> instead of each being ended by one,
/// so the insert no longer adds a paragraph mark the clipboard did not have.
/// A trailing newline in the clipboard still gives one. <i>(§59.19: now for
/// inline-only text; a block ends every line, see below.)</i></item>
/// <item>A plain line after a bullet line starts a fresh paragraph
/// (<c>\pard\sl300\slmult1</c>, the spacing RichEdit itself writes for these
/// boxes); the bullet properties used to run on into every later line.
/// <i>(§59.19: every block line now starts with that <c>\pard</c>.)</i></item>
/// <item>Characters above U+7FFF are written as RTF's signed 16-bit
/// <c>\uN</c>, as the specification requires.</item>
/// <item>The unknown word <c>\pars</c> is gone, and body text starts in the
/// default size the headings already returned to.</item>
/// <item>(§59.10) A mark converts only as a CLOSED PAIR around non-empty
/// content (<see cref="Pairs"/>); an unpaired mark stays literal. Emphasis
/// marks must hug their content (<c>2 * 3 * 4</c> keeps its stars), an
/// underscore inside a word is never emphasis (<c>snake_case_name</c> keeps
/// its underscores), and a code span's content is literal - no emphasis
/// inside it, and no space added after it (the old <c>" }"</c> closed the code
/// group with a space that became text).</item>
/// </list>
/// Pure: <c>tools/PasteProof</c> links it and reads the output back with
/// <see cref="RtfPlainText"/>; <c>tools/PasteEngineProof</c> inserts it into
/// the RichEdit engine Quill ships through <see cref="BoxPaste"/>.
///
/// <para><b>§59.19 (round 3): BLOCKS.</b> Text with a heading or a list line
/// (<see cref="HasBlock"/>) is a block. In a block EVERY line is ended by its
/// own <c>\par</c> and starts with <c>\pard</c> and its own paragraph
/// properties, so the last line keeps its bullet like every other (round 1
/// and 2 separated the lines, and RichEdit gave the last one the paragraph
/// format of whatever it landed in: <c>- only</c> was never a bullet). A
/// trailing line break in the clipboard is that last line's own mark, not an
/// extra empty paragraph. <see cref="BoxPaste"/> puts a block on lines of its
/// own. Text with inline marks only (<c>**b**</c>, a code span) is not a
/// block: its lines are still separated, so a single line pasted mid-line
/// stays inline.</para>
/// </summary>
public static class MarkdownRtf
{
    /// <summary>The paragraph properties every block line starts from: the
    /// spacing RichEdit itself writes for Quill's boxes.</summary>
    public const string BlockPard = @"\pard\sl300\slmult1";

    public static string Convert(string md, string font, double defaultFontSize)
    {
        int bodyHalfPts = Math.Max(2, (int)(defaultFontSize * 2));
        var sb = new StringBuilder();
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\deflang1033{\fonttbl{\f0\fnil\fcharset0 ")
          .Append(font)
          .Append(@";}{\f1\fnil\fcharset0 Courier New;}}");
        sb.Append(@"{\colortbl ;\red26\green26\blue26;}");
        sb.Append(@"\viewkind4\uc1\f0\fs").Append(bodyHalfPts).Append(' ');

        var lines = new List<string>(md.Split('\n'));
        if (HasBlock(md))
        {
            // §59.19: every line its own paragraph, the last one included.
            if (lines.Count > 1 && lines[^1].TrimEnd('\r').Length == 0) lines.RemoveAt(lines.Count - 1);
            foreach (var raw in lines)
            {
                var line = raw.TrimEnd('\r');
                int h = HeadingLevel(line);
                if (IsListItem(line))
                    sb.Append(BlockPard).Append(@"{\pntext\f0\'B7\tab}{\*\pn\pnlvlblt\pnf0\pnindent0{\pntxtb\'B7}}\fi-360\li360 ")
                      .Append(FormatInline(line[2..]));
                else if (h > 0)
                {
                    sb.Append(BlockPard).Append(' ');
                    Heading(sb, line[(h + 1)..], h == 1 ? 40 : h == 2 ? 32 : 28, bodyHalfPts);
                }
                else if (string.IsNullOrWhiteSpace(line))
                    sb.Append(BlockPard).Append(' ');
                else
                    sb.Append(BlockPard).Append(' ').Append(FormatInline(line));
                sb.Append(@"\par ");
            }
            sb.Append('}');
            return sb.ToString();
        }

        // Inline marks only: the lines are SEPARATED (round 2), so one line
        // pasted mid-line stays in the user's line.
        for (int n = 0; n < lines.Count; n++)
        {
            if (n > 0) sb.Append(@"\par ");
            var line = lines[n].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            sb.Append(FormatInline(line));
        }
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>§59.19: the text has a line <see cref="Convert"/> turns into a
    /// heading or a list item - a BLOCK, which goes on lines of its own.</summary>
    public static bool HasBlock(string md)
    {
        foreach (var raw in md.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (HeadingLevel(line) > 0 || IsListItem(line)) return true;
        }
        return false;
    }

    /// <summary>The clipboard text ends with a line break: in a block, that
    /// break is the last line's own paragraph mark.</summary>
    public static bool EndsWithLineBreak(string md) => md.EndsWith('\n');

    /// <summary>1 to 3 for a heading line <see cref="Convert"/> turns into a
    /// heading - that many <c>#</c>, a space, then text that is not all
    /// blank - else 0. <c>#</c>, <c>#tag</c> and <c>#### x</c> are 0.</summary>
    public static int HeadingLevel(string line)
    {
        int k = 0;
        while (k < line.Length && line[k] == '#') k++;
        if (k < 1 || k > 3 || k >= line.Length || line[k] != ' ') return 0;
        return string.IsNullOrWhiteSpace(line[(k + 1)..]) ? 0 : k;
    }

    /// <summary>A bullet line <see cref="Convert"/> turns into a bullet:
    /// <c>- </c> or <c>* </c> followed by text that is not all blank.</summary>
    public static bool IsListItem(string line)
        => line.Length > 2 && (line[0] == '-' || line[0] == '*') && line[1] == ' '
           && !string.IsNullOrWhiteSpace(line[2..]);

    private static void Heading(StringBuilder sb, string text, int halfPts, int bodyHalfPts)
        => sb.Append(@"\fs").Append(halfPts).Append(@"\b ")
             .Append(Escape(text))
             .Append(@"\b0\fs").Append(bodyHalfPts).Append(' ');

    /// <summary>RTF-escapes plain text: <c>\ { }</c> backslashed, anything above
    /// ASCII as a signed 16-bit <c>\uN?</c>.</summary>
    public static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '\\' || c == '{' || c == '}') sb.Append('\\').Append(c);
            else if (c > 127) sb.Append(@"\u").Append((int)(short)c).Append('?');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// §59.10: the CLOSED pairs of <paramref name="mark"/> in one line, as
    /// (opening index, closing index), left to right, never overlapping, each
    /// around at least one character. Ordinal. For every mark but the backtick
    /// an opening mark must be followed by a non-space and a closing one
    /// preceded by one; for <c>_</c> and <c>__</c> neither may touch a letter
    /// or digit on its outer side, so an underscore inside a word never pairs.
    /// A backtick pairs with the next backtick, whatever lies between. A mark
    /// counts only as a whole run of its character of exactly its own length:
    /// <c>***</c> is no <c>**</c> and no <c>*</c>, and the <c>*</c> pass never
    /// takes a star out of an unpaired <c>**</c>.
    /// </summary>
    public static List<(int Open, int Close)> Pairs(string text, string mark)
    {
        var pairs = new List<(int, int)>();
        bool code = mark == "`";
        bool wordBound = mark[0] == '_';
        int len = mark.Length, open = -1;
        char m = mark[0];
        for (int run = 0; run < text.Length; )
        {
            if (text[run] != m) { run++; continue; }
            int end = run;
            while (end < text.Length && text[end] == m) end++;
            int i = run;
            run = end;
            if (end - i != len) continue;           // a longer or shorter run is literal
            char before = i > 0 ? text[i - 1] : ' ';
            char after = i + len < text.Length ? text[i + len] : ' ';
            bool canOpen = code || (!char.IsWhiteSpace(after) && !(wordBound && char.IsLetterOrDigit(before)));
            bool canClose = code || (!char.IsWhiteSpace(before) && !(wordBound && char.IsLetterOrDigit(after)));
            if (open >= 0 && canClose && i > open + len)
            {
                pairs.Add((open, i));
                open = -1;
            }
            else if (open < 0 && canOpen)
                open = i;
        }
        return pairs;
    }

    // A piece of one line on its way to RTF: Plain text may still hold marks,
    // Literal text (a code span's content) may not be touched again, Rtf is
    // control words already written.
    private enum Kind { Plain, Literal, Rtf }

    /// <summary>One line's inline marks as RTF (code, bold, strike, italic),
    /// the rest escaped. Public so tools/PasteEngineProof's round-2
    /// restatement converts inline marks exactly as the app does.</summary>
    public static string FormatInline(string s)
    {
        var parts = new List<(string Text, Kind Kind)> { (s, Kind.Plain) };
        // Code first, on the raw text, so nothing inside a code span is read as
        // emphasis. Then the emphasis marks, longest first.
        parts = Mark(parts, "`", @"{\f1 ", "}", literalInside: true);
        parts = Mark(parts, "**", @"\b ", @"\b0 ");
        parts = Mark(parts, "__", @"\b ", @"\b0 ");
        parts = Mark(parts, "~~", @"\strike ", @"\strike0 ");
        parts = Mark(parts, "*", @"\i ", @"\i0 ");
        parts = Mark(parts, "_", @"\i ", @"\i0 ");
        var sb = new StringBuilder();
        foreach (var (text, kind) in parts)
            sb.Append(kind == Kind.Rtf ? text : Escape(text));
        return sb.ToString();
    }

    private static List<(string, Kind)> Mark(List<(string Text, Kind Kind)> parts, string mark,
                                             string on, string off, bool literalInside = false)
    {
        var result = new List<(string, Kind)>();
        foreach (var (text, kind) in parts)
        {
            if (kind != Kind.Plain) { result.Add((text, kind)); continue; }
            int pos = 0;
            foreach (var (o, c) in Pairs(text, mark))
            {
                if (o > pos) result.Add((text[pos..o], Kind.Plain));
                result.Add((on, Kind.Rtf));
                result.Add((text[(o + mark.Length)..c], literalInside ? Kind.Literal : Kind.Plain));
                result.Add((off, Kind.Rtf));
                pos = c + mark.Length;
            }
            if (pos < text.Length) result.Add((text[pos..], Kind.Plain));
        }
        return result;
    }
}
