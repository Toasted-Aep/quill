using System.Text;

namespace Quill.Services;

/// <summary>
/// §59.5 (TODO 8.22): THE WORDS OF A TEXT BOX, AND NOTHING OF ITS RTF.
///
/// <para><b>What was wrong.</b> Screen run 26 found a gallery card that drew
/// <c>Segoe UI;Segoe UI; ;; *Riched20 3.1.0008 alpha notes!!</c>. The card
/// (<c>InkSurface.RenderPageThumbnail</c>) took its text from
/// <c>InkSurface.StripRtf</c>, which dropped braces and control words and kept
/// EVERY other character - so the font names in <c>{\fonttbl}</c>, the
/// semicolons of <c>{\colortbl}</c> and the generator string in
/// <c>{\*\generator}</c> all came out as words. The run guessed that a font
/// table without <c>\fcharset</c> was the trigger; it is not. Any font table
/// leaked, <c>\fcharset0</c> or not, and every RTF RichEdit writes has one.
/// <c>MainWindow.RtfToText</c> - search, the Markdown export and the AI page
/// context - was the same walker and leaked the same way.</para>
///
/// <para><b>What this does instead.</b> It reads RTF as RTF: groups nest,
/// a destination group (<c>\fonttbl</c>, <c>\colortbl</c>,
/// <c>\stylesheet</c>, <c>\info</c>, <c>\pict</c>, any <c>{\* ...}</c>, and
/// the rest of <see cref="SkippedDestinations"/>) is skipped with everything
/// inside it, <c>\uN</c> honours <c>\ucN</c>, <c>\'hh</c> is decoded in the
/// code page of the font in force (from the font table's <c>\fcharset</c>,
/// else <c>\ansicpg</c>, else 1252), <c>\binN</c> skips its bytes, and
/// <c>\par</c>/<c>\line</c> become line breaks. List markers
/// (<c>{\pntext ...}</c>) are kept: the page draws them, so the card may.</para>
///
/// <para><b>Pure on purpose.</b> No WinUI, no Win2D: <c>tools/PasteProof</c>
/// links this file and runs it over the RTF shapes Quill and RichEdit
/// actually write.</para>
/// </summary>
public static class RtfPlainText
{
    /// <summary>Destination control words whose whole group is not text. Any
    /// group opened with <c>\*</c> is skipped as well, whatever its word.</summary>
    public static readonly IReadOnlySet<string> SkippedDestinations = new HashSet<string>(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "objdata", "result",
        "header", "headerl", "headerr", "headerf", "footer", "footerl", "footerr", "footerf",
        "footnote", "annotation", "atnid", "atnauthor", "listtable", "listoverridetable",
        "rsidtbl", "generator", "xmlnstbl", "mmathPr", "themedata",
        "colorschememapping", "latentstyles", "datastore", "fldinst", "bkmkstart", "bkmkend",
        "filetbl", "revtbl", "docvar", "nonshppict", "shp", "shpinst", "sp", "sn", "sv",
        "background", "userprops", "title", "subject", "author", "operator", "keywords",
        "comment", "doccomm", "company", "creatim", "revtim", "printim", "buptim",
        "template", "xe", "tc", "pnseclvl", "pntxta", "pntxtb", "pn",
        "falt", "panose", "fontemb", "fontfile", "private", "protusertbl", "wgrffmtfilter",
        "pgdsctbl", "ud",
    };

    /// <summary>The box's words, one line per paragraph, with trailing blanks
    /// and empty trailing paragraphs removed. What a card draws.</summary>
    public static string Extract(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return "";
        var raw = Walk(rtf);
        var lines = raw.Split('\n').Select(l => l.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        return string.Join("\n", lines);
    }

    /// <summary>ROUND 10 (59.68): whether a saved box holds NOTHING AT ALL - the test the load-time
    /// removal of leftover empty boxes rests on (<c>LeftoverBoxes</c>). Stricter than "no words":
    /// <see cref="Extract"/> drops blanks and empty paragraphs, so it calls a box holding only a
    /// space or three blank lines empty too, and those are something the user typed. Here the
    /// walked text may be nothing but the story's one final paragraph mark (or empty), and the
    /// RTF must carry no picture, object, shape, field, bookmark or note - whose content the walk
    /// skips as "not text".</summary>
    public static bool HoldsNothing(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return true;
        foreach (var marker in NotTextContent)
            if (rtf.Contains(marker, StringComparison.Ordinal)) return false;
        int breaks = 0;
        foreach (char c in Walk(rtf))
        {
            if (c != '\n') return false;
            breaks++;
        }
        return breaks <= 1;
    }

    // Content the walk skips as "not text" that is nevertheless something in the box.
    private static readonly string[] NotTextContent =
    {
        "\\pict", "\\object", "\\shp", "\\nonshppict", "\\field", "\\fldinst",
        "\\bkmkstart", "\\footnote", "\\annotation",
    };

    /// <summary>The box's words on one line, paragraphs joined by a space and
    /// runs of blanks squashed. What the table fit, the cell merge and the
    /// bounds test measure (the old <c>StripRtf</c>'s contract, minus the
    /// leak).</summary>
    public static string OneLine(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return "";
        var parts = Walk(rtf).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        var joined = string.Join(" ", parts);
        var sb = new StringBuilder(joined.Length);
        bool lastBlank = false;
        foreach (char c in joined)
        {
            bool blank = c == ' ';
            if (blank && lastBlank) continue;
            sb.Append(c);
            lastBlank = blank;
        }
        return sb.ToString().Trim();
    }

    private sealed class Group
    {
        public bool Skip;
        public int Uc = 1;
        public int Font = -1;
        public bool AtStart = true;
        public bool InFontTable;
        public Group Clone() => new() { Skip = Skip, Uc = Uc, Font = Font, AtStart = true, InFontTable = InFontTable };
    }

    private static string Walk(string rtf)
    {
        var sb = new StringBuilder(rtf.Length / 2);
        var stack = new Stack<Group>();
        var g = new Group();
        var fontCp = new Dictionary<int, int>();
        int docCp = 1252;
        int ucPending = 0;               // characters still to skip after a \uN
        var bytes = new List<byte>();    // consecutive \'hh, decoded together (DBCS)
        int fontTableFont = -1;          // the \fN being defined inside \fonttbl

        void FlushBytes()
        {
            if (bytes.Count == 0) return;
            if (!g.Skip) sb.Append(Decode(bytes, CodePageFor(g.Font, fontCp, docCp)));
            bytes.Clear();
        }

        void Emit(char c)
        {
            FlushBytes();
            if (g.Skip) return;
            if (ucPending > 0) { ucPending--; return; }
            sb.Append(c);
        }

        int i = 0;
        while (i < rtf.Length)
        {
            char c = rtf[i];
            if (c == '{')
            {
                FlushBytes();
                stack.Push(g);
                g = g.Clone();
                i++;
                continue;
            }
            if (c == '}')
            {
                FlushBytes();
                g = stack.Count > 0 ? stack.Pop() : new Group();
                ucPending = 0;
                i++;
                continue;
            }
            if (c != '\\')
            {
                i++;
                if (c is '\r' or '\n') continue;          // raw line breaks are not text
                if (c < ' ' && c != '\t') continue;       // NUL and other controls (Quill's RTF ends in \0)
                if (g.InFontTable) continue;              // font names are not text
                g.AtStart = false;
                if (ucPending > 0 && !g.Skip) { FlushBytes(); ucPending--; continue; }
                Emit(c == '\t' ? ' ' : c);
                continue;
            }

            // a backslash: a control symbol or a control word
            if (i + 1 >= rtf.Length) break;
            char n = rtf[i + 1];
            if (n == '\'')
            {
                // \'hh - a byte in the current code page
                if (i + 4 <= rtf.Length &&
                    byte.TryParse(rtf.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte bv))
                {
                    i += 4;
                    g.AtStart = false;
                    if (g.Skip || g.InFontTable) continue;
                    if (ucPending > 0) { ucPending--; continue; }
                    bytes.Add(bv);
                    continue;
                }
                i += 2;
                continue;
            }
            if (!char.IsLetter(n))
            {
                i += 2;
                switch (n)
                {
                    case '\\': case '{': case '}': g.AtStart = false; if (!g.InFontTable) Emit(n); break;
                    case '~': g.AtStart = false; Emit(' '); break;          // non-breaking space
                    case '_': g.AtStart = false; Emit('-'); break;          // non-breaking hyphen
                    case '-': break;                                        // optional hyphen
                    case '*': if (g.AtStart) g.Skip = true; break;         // {\* ...}: an ignorable destination
                    case '\r': case '\n': g.AtStart = false; Emit('\n'); break;   // \<newline> is \par
                    default: break;
                }
                continue;
            }

            // a control word: letters, an optional signed number, an optional space
            int ws = i + 1, we = ws;
            while (we < rtf.Length && char.IsLetter(rtf[we])) we++;
            string word = rtf[ws..we];
            int ns = we, ne = ns;
            if (ne < rtf.Length && rtf[ne] == '-') ne++;
            while (ne < rtf.Length && char.IsDigit(rtf[ne])) ne++;
            bool hasNum = ne > ns && !(ne == ns + 1 && rtf[ns] == '-');
            int num = 0;
            if (hasNum) int.TryParse(rtf.AsSpan(ns, ne - ns), out num);
            else ne = ns;
            i = ne;
            if (i < rtf.Length && rtf[i] == ' ') i++;

            bool first = g.AtStart;
            g.AtStart = false;
            if (first && SkippedDestinations.Contains(word))
            {
                FlushBytes();
                if (word == "fonttbl") { g.InFontTable = true; }
                else g.Skip = true;
                continue;
            }
            if (g.InFontTable)
            {
                // read the charset of each font, so \'hh decodes in the right code page
                if (word == "f" && hasNum) fontTableFont = num;
                else if (word == "fcharset" && hasNum && fontTableFont >= 0)
                {
                    int cp = CharsetCodePage(num);
                    if (cp > 0) fontCp[fontTableFont] = cp;
                }
                else if (word == "cpg" && hasNum && fontTableFont >= 0 && num > 0) fontCp[fontTableFont] = num;
                continue;
            }
            switch (word)
            {
                case "ansicpg": if (hasNum && num > 0) docCp = num; break;
                case "f": FlushBytes(); if (hasNum) g.Font = num; break;
                case "uc": if (hasNum && num >= 0) g.Uc = num; break;
                case "u":
                    if (!hasNum) break;
                    FlushBytes();
                    if (!g.Skip) sb.Append((char)(num < 0 ? num + 65536 : num));
                    ucPending = g.Skip ? 0 : g.Uc;
                    break;
                case "bin":
                    FlushBytes();
                    if (hasNum && num > 0) i = Math.Min(rtf.Length, i + num);
                    break;
                case "par": case "line": case "sect": case "page": case "row":
                    Emit('\n');
                    break;
                case "tab": case "cell": Emit(' '); break;
                case "emdash": Emit('—'); break;
                case "endash": Emit('–'); break;
                case "bullet": Emit('•'); break;
                case "lquote": Emit('‘'); break;
                case "rquote": Emit('’'); break;
                case "ldblquote": Emit('“'); break;
                case "rdblquote": Emit('”'); break;
                case "emspace": case "enspace": case "qmspace": Emit(' '); break;
                default: FlushBytes(); break;
            }
        }
        FlushBytes();
        return sb.ToString();
    }

    private static int CodePageFor(int font, Dictionary<int, int> fontCp, int docCp)
        => font >= 0 && fontCp.TryGetValue(font, out int cp) ? cp : docCp;

    /// <summary>\fcharsetN to a Windows code page. 2 (Symbol) is read as 1252:
    /// its bullet \'B7 comes out as a middle dot, which is what a card needs.</summary>
    public static int CharsetCodePage(int charset) => charset switch
    {
        0 => 1252, 1 => 0, 2 => 1252, 77 => 10000, 128 => 932, 129 => 949, 130 => 1361,
        134 => 936, 136 => 950, 161 => 1253, 162 => 1254, 163 => 1258, 177 => 1255,
        178 => 1256, 186 => 1257, 204 => 1251, 222 => 874, 238 => 1250, 255 => 437,
        _ => 0,
    };

    private static readonly char[] Cp1252High =
    {
        '€', '\u0081', '‚', 'ƒ', '„', '…', '†', '‡',
        'ˆ', '‰', 'Š', '‹', 'Œ', '\u008D', 'Ž', '\u008F',
        '\u0090', '‘', '’', '“', '”', '•', '–', '—',
        '˜', '™', 'š', '›', 'œ', '\u009D', 'ž', 'Ÿ',
    };

    private static string Decode(List<byte> bytes, int codePage)
    {
        if (codePage != 1252)
        {
            try
            {
                var enc = CodePagesEncodingProvider.Instance.GetEncoding(codePage);
                if (enc != null) return enc.GetString(bytes.ToArray());
            }
            catch { }
        }
        var sb = new StringBuilder(bytes.Count);
        foreach (byte b in bytes)
            sb.Append(b >= 0x80 && b <= 0x9F ? Cp1252High[b - 0x80] : (char)b);
        return sb.ToString();
    }
}
