using System.Text;

namespace Quill.Services;

/// <summary>
/// §59.4 (TODO 8.20): markdown-looking clipboard text as rich text. Moved out of
/// <c>MainWindow.MarkdownToRtf</c> unchanged in what it converts - headings
/// (<c>#</c>, <c>##</c>, <c>###</c>), <c>- </c>/<c>* </c> bullets, and inline
/// bold, italic, strike and code - with five things put right (the fifth: an
/// unpaired mark, such as the one backtick in <c>don`t</c>, stays literal
/// instead of opening a group that never closes):
/// <list type="number">
/// <item>Lines are SEPARATED by <c>\par</c> instead of each being ended by one,
/// so the insert no longer adds a paragraph mark the clipboard did not have
/// (run 26 pasted <c>#</c> and got <c>#</c> plus a new paragraph). A trailing
/// newline in the clipboard still gives one.</item>
/// <item>A plain line after a bullet line starts a fresh paragraph
/// (<c>\pard\sl300\slmult1</c>, the spacing RichEdit itself writes for these
/// boxes); the bullet properties used to run on into every later line.</item>
/// <item>Characters above U+7FFF are written as RTF's signed 16-bit
/// <c>\uN</c>, as the specification requires; they were written unsigned.</item>
/// <item>The unknown word <c>\pars</c> (a typo for <c>\pard</c>, which RTF
/// readers ignore) is gone, and body text starts in the default size the
/// headings already returned to.</item>
/// </list>
/// Pure: <c>tools/PasteProof</c> links it and reads the output back with
/// <see cref="RtfPlainText"/>.
/// </summary>
public static class MarkdownRtf
{
    public static string Convert(string md, string font, double defaultFontSize)
    {
        int bodyHalfPts = Math.Max(2, (int)(defaultFontSize * 2));
        var sb = new StringBuilder();
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\deflang1033{\fonttbl{\f0\fnil\fcharset0 ")
          .Append(font)
          .Append(@";}{\f1\fnil\fcharset0 Courier New;}}");
        sb.Append(@"{\colortbl ;\red26\green26\blue26;}");
        sb.Append(@"\viewkind4\uc1\f0\fs").Append(bodyHalfPts).Append(' ');

        var lines = md.Split('\n');
        bool inList = false;
        for (int n = 0; n < lines.Length; n++)
        {
            if (n > 0) sb.Append(@"\par ");
            var line = lines[n].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;

            bool isList = line.StartsWith("- ") || line.StartsWith("* ");
            if (inList && !isList) sb.Append(@"\pard\sl300\slmult1 ");
            inList = isList;

            if (line.StartsWith("# ")) { Heading(sb, line[2..], 40, bodyHalfPts); continue; }
            if (line.StartsWith("## ")) { Heading(sb, line[3..], 32, bodyHalfPts); continue; }
            if (line.StartsWith("### ")) { Heading(sb, line[4..], 28, bodyHalfPts); continue; }

            string content = line;
            if (isList)
            {
                content = line[2..];
                sb.Append(@"{\pntext\f0\'B7\tab}{\*\pn\pnlvlblt\pnf0\pnindent0{\pntxtb\'B7}}\fi-360\li360 ");
            }
            sb.Append(FormatInline(content));
        }
        sb.Append('}');
        return sb.ToString();
    }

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

    private static string FormatInline(string s)
    {
        string r = Escape(s);
        r = ReplacePattern(r, "**", @"\b ", @"\b0 ");
        r = ReplacePattern(r, "__", @"\b ", @"\b0 ");
        r = ReplacePattern(r, "*", @"\i ", @"\i0 ");
        r = ReplacePattern(r, "_", @"\i ", @"\i0 ");
        r = ReplacePattern(r, "~~", @"\strike ", @"\strike0 ");
        r = ReplacePattern(r, "`", @"{\f1 ", @" }");
        return r;
    }

    // Pairs the marks up. An UNPAIRED last mark stays literal: a lone backtick
    // used to open {\f1 and never close it, leaving the whole insert's braces
    // unbalanced.
    private static string ReplacePattern(string text, string pattern, string startRtf, string endRtf)
    {
        int count = 0;
        for (int at = text.IndexOf(pattern, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(pattern, at + pattern.Length, StringComparison.Ordinal))
            count++;
        int usable = count - (count % 2);
        var sb = new StringBuilder();
        int pos = 0;
        bool state = false;
        while (pos < text.Length)
        {
            int idx = usable > 0 ? text.IndexOf(pattern, pos, StringComparison.Ordinal) : -1;
            if (idx >= 0) usable--;
            if (idx < 0)
            {
                sb.Append(text[pos..]);
                break;
            }
            sb.Append(text[pos..idx]);
            sb.Append(state ? endRtf : startRtf);
            state = !state;
            pos = idx + pattern.Length;
        }
        return sb.ToString();
    }
}
