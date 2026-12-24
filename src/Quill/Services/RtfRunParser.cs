using System.Text;
using Quill.Helpers;
using System.Text.RegularExpressions;

namespace Quill.Services;

/// <summary>
/// Walks RichEditBox RTF into formatting runs, one list of runs per paragraph.
/// RtfToPlainText only reports the first \fs it meets, which is why vector export
/// used to flatten a mixed-size box to a single size; this keeps \fs, \b, \i and
/// \f per run so the SVG/PDF emitters can honour each one.
/// </summary>
public static class RtfRunParser
{
    static RtfRunParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private struct Fmt
    {
        public float Size;
        public int FontIdx;
        public bool Bold;
        public bool Italic;
        /// <summary>CONCEPTS-REF 43: the run's own colour, "#RRGGBB", or null for
        /// RTF's "auto" (<c>\cf0</c>, or no <c>\cf</c> at all) which means "take
        /// the box's answer". Null is the whole of the pre-41 behaviour, so a run
        /// that names no colour still comes out exactly as it did.</summary>
        public string? Colour;
        /// <summary>Sanitized http/https/mailto URL from an enclosing RTF HYPERLINK field, or null.</summary>
        public string? Link;
        public bool InField;
        public int Uc;
    }

    /// <summary>Paragraphs of runs. An empty inner list is a blank line: it still
    /// occupies a baseline, matching how the RichEditBox lays the box out.</summary>
    public static List<List<PdfVectorTextRun>> Parse(string rtf, float defaultSize, string defaultFont)
    {
        var lines = new List<List<PdfVectorTextRun>>();
        var cur = new List<PdfVectorTextRun>();
        lines.Add(cur);
        if (string.IsNullOrEmpty(rtf)) return lines;

        var fonts = ParseFontTable(rtf);
        var fontsWithCharset = ParseFontTableWithCharset(rtf);
        var colours = ParseColorTable(rtf);
        // \deffN is the font every run that names no \f of its own is set in, and its
        // \fcharset is the code page its \'xx bytes decode through. It sits in the
        // document header, before the font table, so a body text that happens to
        // spell "\deff3" (escaped as \\deff3) cannot be mistaken for it.
        var fmt = new Fmt { Size = defaultSize, FontIdx = DefaultFontIndex(rtf) };
        fmt.Uc = 1;
        var stack = new Stack<Fmt>();
        var pendingBytes = new List<byte>();
        var sb = new StringBuilder();

        void FlushPendingBytes()
        {
            if (pendingBytes.Count == 0) return;
            int cs = fontsWithCharset.TryGetValue(fmt.FontIdx >= 0 ? fmt.FontIdx : 0, out var fe) ? fe.Charset : 0;
            sb.Append(EncodingFromCharset(cs).GetString(pendingBytes.ToArray()));
            pendingBytes.Clear();
        }

        void Flush()
        {
            FlushPendingBytes();
            if (sb.Length == 0) return;
            var name = fonts.TryGetValue(fmt.FontIdx, out var n) && n.Length > 0 ? n : defaultFont;
            cur.Add(new PdfVectorTextRun(sb.ToString(), fmt.Size, name, fmt.Bold, fmt.Italic, fmt.Colour, fmt.Link));
            sb.Clear();
        }

        void NewLine()
        {
            Flush();
            cur = new List<PdfVectorTextRun>();
            lines.Add(cur);
        }

        for (int i = 0; i < rtf.Length; i++)
        {
            char c = rtf[i];
            if (c is '\r' or '\n' or '\0') continue;
            if (c == '{')
            {
                FlushPendingBytes();
                // Field instruction group inside {\field ...}: extract HYPERLINK URL onto the
                // enclosing field's fmt so the sibling {\fldrslt ...} inherits it, then skip the
                // instruction text itself (never emitted as visible body text).
                if (IsWordGroup(rtf, i, "{\\*\\fldinst") || IsWordGroup(rtf, i, "{\\fldinst"))
                {
                    int ge = SkipGroupEnd(rtf, i);
                    if (fmt.InField && ge >= 0 &&
                        TryParseHyperlinkInstruction(rtf, i, ge, fontsWithCharset, fmt.FontIdx, fmt.Uc, out string? rawUrl))
                    {
                        Flush();
                        fmt.Link = ExportLinks.SanitizeUrl(rawUrl);
                    }
                    i = ge >= 0 ? ge : rtf.Length - 1;
                    continue;
                }
                // header, ignorable and picture groups carry no body text: skip them whole
                bool skipped = IsWordGroup(rtf, i, "{\\pict") || IsWordGroup(rtf, i, "{\\nonshppict");
                if (!skipped)
                {
                    foreach (var head in new[] { "{\\fonttbl", "{\\colortbl", "{\\stylesheet", "{\\*" })
                    {
                        if (i + head.Length <= rtf.Length && rtf.AsSpan(i, head.Length).SequenceEqual(head))
                        {
                            skipped = true;
                            break;
                        }
                    }
                }
                if (skipped)
                {
                    int ge = SkipGroupEnd(rtf, i);
                    i = ge >= 0 ? ge : rtf.Length - 1;
                }
                else
                {
                    Flush();
                    stack.Push(fmt);
                    fmt.InField = IsWordGroup(rtf, i, "{\\field");
                }
                continue;
            }
            if (c == '}')
            {
                Flush();
                if (stack.Count > 0) fmt = stack.Pop();
                continue;
            }
            if (c == '\\')
            {
                if (i + 3 < rtf.Length && rtf[i + 1] == '\'' &&
                    byte.TryParse(rtf.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte bv))
                {
                    pendingBytes.Add(bv);
                    i += 3;
                    continue;
                }
                FlushPendingBytes();
                if (i + 1 < rtf.Length && (rtf[i + 1] is '{' or '}' or '\\'))
                {
                    sb.Append(rtf[i + 1]);
                    i++;
                    continue;
                }
                // Same readings as TableOps.RtfToPlainText: \~ is a (non-breaking) space,
                // \_ a (non-breaking) hyphen, \- an optional hyphen that is not shown.
                if (i + 1 < rtf.Length && rtf[i + 1] == '~') { sb.Append(' '); i++; continue; }
                if (i + 1 < rtf.Length && rtf[i + 1] == '_') { sb.Append('-'); i++; continue; }
                if (i + 1 < rtf.Length && rtf[i + 1] == '-') { i++; continue; }
                i++;
                int ws = i;
                while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                string word = rtf[ws..i];
                int ns = i;
                while (i < rtf.Length && (rtf[i] == '-' || char.IsDigit(rtf[i]))) i++;
                string num = rtf[ns..i];
                if (i >= rtf.Length || rtf[i] != ' ') i--;

                // a format switch ends the current run, never the current line
                switch (word)
                {
                    case "par":
                    case "line":
                        NewLine();
                        break;
                    case "tab":
                        sb.Append(' ');
                        break;
                    case "emdash":
                        sb.Append('\u2014');
                        break;
                    case "endash":
                        sb.Append('\u2013');
                        break;
                    case "lquote":
                        sb.Append('\u2018');
                        break;
                    case "rquote":
                        sb.Append('\u2019');
                        break;
                    case "ldblquote":
                        sb.Append('\u201C');
                        break;
                    case "rdblquote":
                        sb.Append('\u201D');
                        break;
                    case "bullet":
                        sb.Append('\u2022');
                        break;
                    case "fs":
                        if (int.TryParse(num, out int hp) && hp > 4) { Flush(); fmt.Size = hp / 2f; }
                        break;
                    case "b":
                        Flush(); fmt.Bold = num != "0";
                        break;
                    case "i":
                        Flush(); fmt.Italic = num != "0";
                        break;
                    case "f":
                        if (int.TryParse(num, out int fi)) { Flush(); fmt.FontIdx = fi; }
                        break;
                    case "cf":
                        // 43: the run's colour. \cf0 is RTF's "auto" and is not in
                        // the table - it means "whatever the control's default
                        // is", which for Quill is the box's own answer, so null.
                        Flush();
                        fmt.Colour = int.TryParse(num, out int ci) && colours.TryGetValue(ci, out var ch)
                            ? ch : null;
                        break;
                    case "plain":
                        // \plain resets CHARACTER formatting, colour included.
                        Flush(); fmt.Bold = false; fmt.Italic = false; fmt.Colour = null;
                        break;
                    case "uc":
                        if (int.TryParse(num, out int ucn) && ucn >= 0) fmt.Uc = ucn;
                        break;
                    case "bin":
                        if (int.TryParse(num, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int bn) && bn > 0)
                            i = Math.Min(rtf.Length - 1, i + bn);
                        break;
                    case "u":
                        if (int.TryParse(num, out int uc))
                        {
                            sb.Append(uc < 0 ? (char)(uc + 65536) : (char)uc);
                            for (int skip = 0; skip < fmt.Uc && i + 1 < rtf.Length; skip++)
                            {
                                if (i + 4 < rtf.Length && rtf[i + 1] == '\\' && rtf[i + 2] == '\'')
                                    i += 4;
                                else if (i + 2 < rtf.Length && rtf[i + 1] == '\\' && (rtf[i + 2] is '{' or '}' or '\\'))
                                    i += 2;
                                else if (rtf[i + 1] is '{' or '}')
                                    break;
                                else
                                    i++;   // skip the '?' substitute
                            }
                        }
                        break;
                }
                continue;
            }
            FlushPendingBytes();
            sb.Append(c);
        }
        Flush();

        Normalise(lines);
        return lines;
    }

    /// <summary>Converts RTF to Markdown text, preserving safe http/https/mailto
    /// links as <c>[text](url)</c>. Falls back to <see cref="RtfPlainText.Extract"/>
    /// when no safe link is present so boxes without links export identically.</summary>
    public static string ToMarkdown(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return "";
        var lines = Parse(rtf, 16f, "");
        bool hasSafeLink = false;
        foreach (var line in lines)
        {
            foreach (var run in line)
            {
                if (ExportLinks.SanitizeUrl(run.Link) != null && !string.IsNullOrWhiteSpace(run.Text))
                {
                    hasSafeLink = true;
                    break;
                }
            }
            if (hasSafeLink) break;
        }
        if (!hasSafeLink) return RtfPlainText.Extract(rtf);

        var outLines = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            var sb = new StringBuilder();
            int ri = 0;
            while (ri < line.Count)
            {
                string? safeLink = ExportLinks.SanitizeUrl(line[ri].Link);
                var span = new StringBuilder();
                span.Append(line[ri].Text);
                int rj = ri + 1;
                while (rj < line.Count && string.Equals(ExportLinks.SanitizeUrl(line[rj].Link), safeLink, StringComparison.Ordinal))
                {
                    span.Append(line[rj].Text);
                    rj++;
                }
                string text = span.ToString();
                if (safeLink != null && !string.IsNullOrWhiteSpace(text))
                {
                    int lead = 0;
                    while (lead < text.Length && char.IsWhiteSpace(text[lead])) lead++;
                    int trail = text.Length;
                    while (trail > lead && char.IsWhiteSpace(text[trail - 1])) trail--;
                    if (lead > 0) sb.Append(text.AsSpan(0, lead));
                    sb.Append('[')
                      .Append(ExportLinks.EscapeMarkdownText(text[lead..trail]))
                      .Append("](")
                      .Append(ExportLinks.EscapeMarkdownUrl(safeLink))
                      .Append(')');
                    if (trail < text.Length) sb.Append(text.AsSpan(trail));
                }
                else
                {
                    sb.Append(text);
                }
                ri = rj;
            }
            outLines.Add(sb.ToString().TrimEnd());
        }
        while (outLines.Count > 0 && outLines[^1].Length == 0) outLines.RemoveAt(outLines.Count - 1);
        while (outLines.Count > 0 && outLines[0].Length == 0) outLines.RemoveAt(0);
        return string.Join("\n", outLines);
    }

    /// <summary>Decodes an RTF <c>{\*\fldinst ...}</c> or <c>{\fldinst ...}</c> group
    /// and extracts the target URL if it is a <c>HYPERLINK</c> field instruction.
    /// Returns true when the field IS a HYPERLINK instruction (even if the URL is empty
    /// or unsafe), and false for non-HYPERLINK fields (DATE, PAGE, etc.).</summary>
    private static bool TryParseHyperlinkInstruction(
        string rtf, int groupStart, int groupEnd,
        Dictionary<int, (string Family, int Charset)> fontsWithCharset,
        int initFontIdx, int initUc,
        out string? rawUrl)
    {
        rawUrl = null;
        if (groupEnd <= groupStart + 1) return false;

        int i = groupStart + 1; // skip opening '{'
        if (i + 1 < groupEnd && rtf[i] == '\\' && rtf[i + 1] == '*') i += 2;
        if (i + 8 <= groupEnd && string.CompareOrdinal(rtf, i, "\\fldinst", 0, 8) == 0 &&
            (i + 8 == groupEnd || !char.IsAsciiLetter(rtf[i + 8])))
        {
            i += 8;
            if (i < groupEnd && rtf[i] == ' ') i++;
        }

        var sb = new StringBuilder();
        var pendingBytes = new List<byte>();
        var stack = new Stack<(int FontIdx, int Uc)>();
        int fontIdx = initFontIdx;
        int uc = initUc;

        void FlushBytes()
        {
            if (pendingBytes.Count == 0) return;
            int cs = fontsWithCharset.TryGetValue(fontIdx >= 0 ? fontIdx : 0, out var fe) ? fe.Charset : 0;
            sb.Append(EncodingFromCharset(cs).GetString(pendingBytes.ToArray()));
            pendingBytes.Clear();
        }

        for (; i < groupEnd; i++)
        {
            char c = rtf[i];
            if (c is '\r' or '\n' or '\0') continue;
            if (c == '{')
            {
                FlushBytes();
                if (i + 2 < groupEnd && rtf[i + 1] == '\\' && rtf[i + 2] == '*')
                {
                    int ge = SkipGroupEnd(rtf, i);
                    i = ge >= 0 && ge < groupEnd ? ge : groupEnd - 1;
                }
                else
                {
                    stack.Push((fontIdx, uc));
                }
                continue;
            }
            if (c == '}')
            {
                FlushBytes();
                if (stack.Count > 0) (fontIdx, uc) = stack.Pop();
                continue;
            }
            if (c == '\\')
            {
                if (i + 3 < groupEnd && rtf[i + 1] == '\'' &&
                    byte.TryParse(rtf.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte bv))
                {
                    pendingBytes.Add(bv);
                    i += 3;
                    continue;
                }
                FlushBytes();
                if (i + 1 < groupEnd && (rtf[i + 1] is '{' or '}' or '\\'))
                {
                    sb.Append(rtf[i + 1]);
                    i++;
                    continue;
                }
                if (i + 1 < groupEnd && rtf[i + 1] == '~') { sb.Append(' '); i++; continue; }
                if (i + 1 < groupEnd && rtf[i + 1] == '_') { sb.Append('-'); i++; continue; }
                if (i + 1 < groupEnd && rtf[i + 1] == '-') { i++; continue; }
                i++;
                int ws = i;
                while (i < groupEnd && char.IsLetter(rtf[i])) i++;
                string word = rtf[ws..i];
                int ns = i;
                while (i < groupEnd && (rtf[i] == '-' || char.IsDigit(rtf[i]))) i++;
                string num = rtf[ns..i];
                if (i >= groupEnd || rtf[i] != ' ') i--;

                switch (word)
                {
                    case "f":
                        if (int.TryParse(num, out int fi)) fontIdx = fi;
                        break;
                    case "uc":
                        if (int.TryParse(num, out int ucn) && ucn >= 0) uc = ucn;
                        break;
                    case "bin":
                        if (int.TryParse(num, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int bn) && bn > 0)
                            i = Math.Min(groupEnd - 1, i + bn);
                        break;
                    case "u":
                        if (int.TryParse(num, out int ucode))
                        {
                            sb.Append(ucode < 0 ? (char)(ucode + 65536) : (char)ucode);
                            for (int skip = 0; skip < uc && i + 1 < groupEnd; skip++)
                            {
                                if (i + 4 < groupEnd && rtf[i + 1] == '\\' && rtf[i + 2] == '\'')
                                    i += 4;
                                else if (i + 2 < groupEnd && rtf[i + 1] == '\\' && (rtf[i + 2] is '{' or '}' or '\\'))
                                    i += 2;
                                else if (rtf[i + 1] is '{' or '}')
                                    break;
                                else
                                    i++;
                            }
                        }
                        break;
                }
                continue;
            }
            FlushBytes();
            sb.Append(c);
        }
        FlushBytes();

        string inst = sb.ToString().Trim();
        if (inst.Length <= 9 ||
            !inst.StartsWith("HYPERLINK", StringComparison.OrdinalIgnoreCase) ||
            !char.IsWhiteSpace(inst[9]))
            return false;

        int p = 9;
        static void SkipWs(string s, ref int idx)
        {
            while (idx < s.Length && char.IsWhiteSpace(s[idx])) idx++;
        }
        static string ReadArg(string s, ref int idx)
        {
            SkipWs(s, ref idx);
            if (idx >= s.Length) return "";
            if (s[idx] == '"')
            {
                idx++;
                int start = idx;
                while (idx < s.Length && s[idx] != '"') idx++;
                string val = s[start..idx];
                if (idx < s.Length && s[idx] == '"') idx++;
                return val;
            }
            int ustart = idx;
            while (idx < s.Length && !char.IsWhiteSpace(s[idx])) idx++;
            return s[ustart..idx];
        }

        while (p < inst.Length)
        {
            SkipWs(inst, ref p);
            if (p >= inst.Length) break;
            // Word/RTF HYPERLINK switches: \l, \t, \o take an argument; \m, \n, \h are flags
            if (inst[p] == '\\' && p + 1 < inst.Length && char.IsAsciiLetter(inst[p + 1]) &&
                (p + 2 == inst.Length || char.IsWhiteSpace(inst[p + 2])))
            {
                char sw = char.ToLowerInvariant(inst[p + 1]);
                p += 2;
                if (sw is 'l' or 't' or 'o') _ = ReadArg(inst, ref p);
                continue;
            }
            rawUrl = ReadArg(inst, ref p);
            return true;
        }
        return true;
    }

    private static bool IsWordGroup(string s, int at, string prefix)
        => at + prefix.Length <= s.Length &&
           string.CompareOrdinal(s, at, prefix, 0, prefix.Length) == 0 &&
           (at + prefix.Length == s.Length || !char.IsAsciiLetter(s[at + prefix.Length]));

    private static int SkipGroupEnd(string s, int at)
    {
        int depth = 0;
        for (int i = at; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                char next = s[i + 1];
                if (next is '{' or '}' or '\\') { i++; continue; }
                if (i + 4 <= s.Length && string.CompareOrdinal(s, i + 1, "bin", 0, 3) == 0 &&
                    (i + 4 == s.Length || !char.IsAsciiLetter(s[i + 4])))
                {
                    int j = i + 4;
                    if (j < s.Length && s[j] == '-') j++;
                    int ds = j;
                    while (j < s.Length && char.IsAsciiDigit(s[j])) j++;
                    int n = j > ds && int.TryParse(s.AsSpan(i + 4, j - (i + 4)), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) ? Math.Max(0, v) : 0;
                    if (j < s.Length && s[j] == ' ') j++;
                    i = Math.Min(s.Length - 1, j + n - 1);
                    continue;
                }
            }
            if (s[i] == '{') depth++;
            else if (s[i] == '}' && --depth == 0) return i;
        }
        return -1;
    }

    /// <summary>The document's <c>\deffN</c> index read from the header (the text
    /// before the font table), or -1 when the header names none.</summary>
    internal static int DefaultFontIndex(string rtf)
    {
        int stop = rtf.IndexOf("{\\fonttbl", StringComparison.Ordinal);
        if (stop < 0) stop = Math.Min(rtf.Length, 200);
        var m = Regex.Match(rtf[..stop], @"(?<!\\)\\deff(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out int idx) ? idx : -1;
    }

    /// <summary>The colour every non-empty run names, in document order. Null is
    /// RTF's "auto".</summary>
    public static List<string?> RunColours(string? rtf)
    {
        var list = new List<string?>();
        if (string.IsNullOrEmpty(rtf)) return list;
        foreach (var line in Parse(rtf, 16f, ""))
            foreach (var run in line)
                if (run.Text.Length > 0)
                    list.Add(run.Colour);
        return list;
    }

    /// <summary>CONCEPTS-REF 43.2: the inks that reach a stored document from the
    /// MACHINERY rather than from a person. A run wearing one of these named a
    /// colour, but nobody chose it.
    ///
    /// <para><b>Measured, not assumed.</b> 43.2 read all 106 stored notes in the
    /// library and every one of them carries an explicit run colour that nobody
    /// picked - 68 of them <c>#FAF9F5</c> and 38 <c>#FFFFFF</c>. Both arrive on
    /// their own: <c>BuildTextUi</c> writes the page's ink into the document's
    /// default character format, so RichEdit stores it as a <c>\colortbl</c>
    /// entry with <c>\cf1</c> on the runs; and <c>#FFFFFF</c> is the value
    /// 2.2/33 caught <c>TextControlForegroundFocused</c> resolving to under the
    /// dark theme, written into files before <c>PinEditorBrushes</c> closed
    /// it.</para>
    ///
    /// <para><b>Why this list and not a longer one.</b> Only values actually
    /// observed in stored documents are here. Reading a colour as machine-set
    /// when a person did choose it costs them their colour, so the list stays at
    /// what was measured. The cost of the three that ARE here is small and
    /// bounded: a run deliberately painted <c>#FFFFFF</c> comes out
    /// <c>#FAF9F5</c> on a dark page - five levels on one channel - and
    /// <c>#141413</c> on a light one, where the white it asked for would have
    /// been invisible.</para></summary>
    public static bool IsMachineInk(string? hex) =>
        hex is { Length: > 0 } &&
        (Same(hex, ColorUtil.ToHex(PageTheme.TextInkOnLight)) ||
         Same(hex, ColorUtil.ToHex(PageTheme.TextInkOnDark)) ||
         Same(hex, "#FFFFFF"));

    private static bool Same(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>CONCEPTS-REF 43.2: true when at least one run of this box names a
    /// colour a person chose - non-null, and not one of
    /// <see cref="IsMachineInk"/>'s.
    ///
    /// <para>A box that fails this behaves in every respect exactly as it did
    /// before per-run colour existed, which is the whole of the compatibility
    /// guarantee. 106 of the 106 notes 43.2 sampled fail it.</para></summary>
    public static bool HasChosenRunColour(string? rtf)
    {
        foreach (var c in RunColours(rtf))
            if (c is { Length: > 0 } && !IsMachineInk(c)) return true;
        return false;
    }

    /// <summary>CONCEPTS-REF 43.2: the runs of a parsed box with every colour
    /// nobody chose set back to null, so a run that named none and a run that
    /// wore a machine ink are the same thing to an emitter - <i>take the box's
    /// answer</i>.
    ///
    /// <para>Applied ONCE, where the model meets the export records, so the four
    /// emitters need no opinion about Quill's ink policy and cannot arrive at
    /// four different ones. <paramref name="boxHasOwnColour"/> is 25.2's
    /// field-wins-over-the-RTF rule reaching the exporters: a box carrying a
    /// whole-box colour has already had every run stamped on screen, so honouring
    /// a stale run colour here would put a different answer in the file from the
    /// one on the canvas - the exact split 25 closed.</para></summary>
    public static void ResolveChosenColours(List<List<PdfVectorTextRun>> lines, bool boxHasOwnColour)
    {
        for (int li = 0; li < lines.Count; li++)
            for (int ri = 0; ri < lines[li].Count; ri++)
            {
                var run = lines[li][ri];
                if (run.Colour is null) continue;
                if (boxHasOwnColour || IsMachineInk(run.Colour))
                    lines[li][ri] = run with { Colour = null };
            }
    }

    /// <summary>CONCEPTS-REF 43.3: each coloured run's character span inside a
    /// plain-text rendering of the same box, or <b>null</b> if any run cannot be
    /// placed.
    ///
    /// <para><c>DrawTextElement</c> lays its glyphs out from
    /// <c>RtfToPlainText</c>, which is a different walker from <see cref="Parse"/>
    /// and normalises whitespace differently. Colouring by run index would drop
    /// colour on the wrong characters wherever the two disagree. So the runs are
    /// matched INTO the text actually being drawn, left to right, and a run that
    /// cannot be found abandons the whole mapping.</para>
    ///
    /// <para>Returning null rather than a partial answer is the point: the caller
    /// then draws exactly what it drew before per-run colour existed. The failure
    /// mode of this function is "no change", which is the only failure mode a
    /// rendering path should be allowed to have.</para></summary>
    public static List<(int Start, int Length, string Colour)>? MapColourSpans(
        string? plain, List<List<PdfVectorTextRun>> lines)
    {
        var spans = new List<(int, int, string)>();
        if (string.IsNullOrEmpty(plain)) return null;
        int cursor = 0;
        foreach (var line in lines)
            foreach (var run in line)
            {
                if (run.Text.Length == 0) continue;
                int at = plain.IndexOf(run.Text, cursor, StringComparison.Ordinal);
                if (at < 0) return null;
                if (run.Colour is { Length: > 0 }) spans.Add((at, run.Text.Length, run.Colour));
                cursor = at + run.Text.Length;
            }
        return spans;
    }

    /// <summary>Every character of a box paired with the colour its run names,
    /// with paragraph breaks as one uncoloured '\n' each, so two copies of the
    /// same words line up index for index.</summary>
    private static (string Text, List<string?> Colours) ColourPerChar(string? rtf)
    {
        var text = new StringBuilder();
        var cols = new List<string?>();
        if (string.IsNullOrEmpty(rtf)) return ("", cols);

        var lines = Parse(rtf, 16f, "");
        for (int li = 0; li < lines.Count; li++)
        {
            if (li > 0) { text.Append('\n'); cols.Add(null); }
            foreach (var run in lines[li])
                foreach (char ch in run.Text) { text.Append(ch); cols.Add(run.Colour); }
        }
        return (text.ToString(), cols);
    }

    /// <summary>CONCEPTS-REF 43.1: true when <paramref name="live"/> is
    /// <paramref name="stored"/> with a CHOSEN run colour destroyed - the same
    /// characters in the same order, and at least one of them no longer carrying
    /// the colour the stored copy gave it.
    ///
    /// <para>43.1 measures what this is for: <c>RichEditBox.Foreground</c> is
    /// pushed into the RichEdit document when the control's template applies and
    /// flattens every run colour <c>SetText</c> has just put back. This is the
    /// question <c>BuildTextUi</c> asks on <c>Loaded</c> before restoring the
    /// document it was built from.</para>
    ///
    /// <para><b>Three refusals, each closing a way a restore could do harm.</b>
    /// A box with no CHOSEN colour answers false, so no existing note is touched
    /// and the flatten goes on doing the useful half of its job - repainting a
    /// machine-inked box in the CURRENT page's ink, which is what lets a note
    /// survive its page being recoloured. A box whose CHARACTERS have moved
    /// answers false, so a restore can never overwrite a keystroke that beat
    /// <c>Loaded</c>. And a document that has lost nothing answers false, so the
    /// common path does no work at all.</para></summary>
    /// <summary>CONCEPTS-REF 46.3: RichEdit's own trailing paragraph.
    /// <c>GetText(FormatRtf)</c> on a live box returns the document the box was
    /// built from plus ONE more paragraph break, so a straight character
    /// comparison against the stored copy disagreed every time and
    /// <see cref="RunColoursLost"/>'s "the characters have moved" refusal fired
    /// on every chosen-colour box, on every load. Trimming the tail off BOTH
    /// sides makes that guard answer the question it was written to ask — has
    /// the user typed — rather than the question the control's own formatting
    /// accidentally asked. A real keystroke still moves a non-trailing
    /// character and is still refused.</summary>
    private static void TrimTrailingBreaks(ref string text, List<string?> cols)
    {
        int n = text.Length;
        while (n > 0 && (text[n - 1] == '\n' || text[n - 1] == '\r' || text[n - 1] == '\0')) n--;
        if (n == text.Length) return;
        text = text[..n];
        if (cols.Count > n) cols.RemoveRange(n, cols.Count - n);
    }

    public static bool RunColoursLost(string? stored, string? live)
    {
        if (!HasChosenRunColour(stored)) return false;
        var (wantText, want) = ColourPerChar(stored);
        var (haveText, have) = ColourPerChar(live);
        TrimTrailingBreaks(ref wantText, want);
        TrimTrailingBreaks(ref haveText, have);
        if (want.Count != have.Count || wantText != haveText) return false;
        for (int i = 0; i < want.Count; i++)
            if (want[i] is { } w && !IsMachineInk(w) && !Same(w, have[i]))
                return true;
        return false;
    }

    /// <summary>CONCEPTS-REF 78.10: true when <paramref name="live"/> is
    /// <paramref name="stored"/> with a SIZE changed, or a bold or an italic gone: the same
    /// characters in the same order, as for <see cref="RunColoursLost"/> and for the same
    /// reason. Bold or italic that is new does not count (a header cell's bold comes from the
    /// control), and neither does a size where the stored copy names none.</summary>
    public static bool RunFormatLost(string? stored, string? live)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(live)) return false;
        var want = FormatPerChar(stored);
        var have = FormatPerChar(live);
        if (want.Count != have.Count) return false;
        for (int i = 0; i < want.Count; i++)
            if (want[i].Ch != have[i].Ch) return false;
        for (int i = 0; i < want.Count; i++)
        {
            var (w, h) = (want[i], have[i]);
            if (w.Ch == '\n') continue;
            if ((w.Bold && !h.Bold) || (w.Italic && !h.Italic)) return true;
            if (!float.IsNaN(w.Size) && w.Size != (float.IsNaN(h.Size) ? 12f : h.Size)) return true;   // RTF's own size when none is named
        }
        return false;
    }

    private static List<(char Ch, float Size, bool Bold, bool Italic)> FormatPerChar(string rtf)
    {
        var all = new List<(char Ch, float Size, bool Bold, bool Italic)>();
        var lines = Parse(rtf, float.NaN, "");
        for (int li = 0; li < lines.Count; li++)
        {
            if (li > 0) all.Add(('\n', 0, false, false));
            foreach (var run in lines[li])
                foreach (char ch in run.Text) all.Add((ch, run.Size, run.Bold, run.Italic));
        }
        while (all.Count > 0 && all[^1].Ch is '\n' or '\r' or '\0') all.RemoveAt(all.Count - 1);
        return all;
    }

    /// <summary>§46.2 PROBE ONLY: which of <see cref="RunColoursLost"/>'s
    /// refusals a given pair took. Same order, same tests, no side effects — it
    /// exists because "returned false" is not a diagnosis, and every call site
    /// is behind <c>GeometryProbe.On</c>.</summary>
    public static string RunColoursLostWhy(string? stored, string? live)
    {
        static string Q(string s) => "\"" +
            s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0") + "\"";

        if (!HasChosenRunColour(stored)) return "REFUSED: stored has no chosen run colour";
        var (wantText, want) = ColourPerChar(stored);
        var (haveText, have) = ColourPerChar(live);
        TrimTrailingBreaks(ref wantText, want);
        TrimTrailingBreaks(ref haveText, have);
        if (want.Count != have.Count)
            return $"REFUSED: colour-slot count differs, want={want.Count} have={have.Count} " +
                   $"wantText={Q(wantText)} haveText={Q(haveText)}";
        if (wantText != haveText)
            return $"REFUSED: characters differ, wantText={Q(wantText)} haveText={Q(haveText)}";
        for (int i = 0; i < want.Count; i++)
            if (want[i] is { } w && !IsMachineInk(w) && !Same(w, have[i]))
                return $"LOST at index {i}: {w} -> {have[i] ?? "(null)"}";
        return "REFUSED: every chosen colour is still present";
    }

    /// <summary>Collapses runs of spaces and trims each line's outer edges — the
    /// same tidy-up RtfToPlainText does, but applied across run boundaries.</summary>
    private static void Normalise(List<List<PdfVectorTextRun>> lines)
    {
        foreach (var line in lines)
        {
            for (int i = 0; i < line.Count; i++)
                line[i] = line[i] with { Text = Regex.Replace(line[i].Text, " {2,}", " ") };
            if (line.Count > 0)
            {
                line[0] = line[0] with { Text = line[0].Text.TrimStart() };
                int last = line.Count - 1;
                line[last] = line[last] with { Text = line[last].Text.TrimEnd() };
            }
            line.RemoveAll(r => r.Text.Length == 0);
        }
        while (lines.Count > 0 && lines[0].Count == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Count == 0) lines.RemoveAt(lines.Count - 1);
    }

    /// <summary>CONCEPTS-REF 43: \cfN index -> "#RRGGBB", from
    /// <c>{\colortbl ;\red0\green128\blue0;…}</c>.
    ///
    /// <para>Entries are semicolon-terminated and <b>index 0 is the blank one
    /// before the first semicolon</b> — RTF's "auto", which is why it is left out
    /// of the map rather than given a value. Any entry that is blank or that does
    /// not carry all three channels is skipped for the same reason: an index that
    /// is absent means "the box's own answer", which is exactly the behaviour
    /// every run had before this method existed.</para></summary>
    private static Dictionary<int, string> ParseColorTable(string rtf)
    {
        var map = new Dictionary<int, string>();
        int at = rtf.IndexOf("{\\colortbl", StringComparison.Ordinal);
        if (at < 0) return map;

        int depth = 0, end = -1;
        for (int i = at; i < rtf.Length; i++)
        {
            if (rtf[i] == '{') depth++;
            else if (rtf[i] == '}' && --depth == 0) { end = i; break; }
        }
        if (end < 0) return map;

        string body = rtf[(at + "{\\colortbl".Length)..end];
        var entries = body.Split(';');
        // The trailing split piece after the last ';' is not an entry.
        for (int idx = 0; idx < entries.Length - 1; idx++)
        {
            var m = Regex.Match(entries[idx], @"\\red(\d+)\\green(\d+)\\blue(\d+)");
            if (!m.Success) continue;                       // blank entry = auto
            if (byte.TryParse(m.Groups[1].Value, out byte r) &&
                byte.TryParse(m.Groups[2].Value, out byte g) &&
                byte.TryParse(m.Groups[3].Value, out byte b))
                map[idx] = $"#{r:X2}{g:X2}{b:X2}";
        }
        return map;
    }

    /// <summary>\fN index -> family name, e.g. {\fonttbl{\f0\fnil\fcharset0 Lora;}}.</summary>
    private static Dictionary<int, string> ParseFontTable(string rtf)
    {
        var map = new Dictionary<int, string>();
        foreach (var kv in ParseFontTableWithCharset(rtf))
            map[kv.Key] = kv.Value.Family;
        return map;
    }

    public static Encoding EncodingFromCharset(int fcharset) => fcharset switch
    {
        0 or 1 or 2 => Encoding.GetEncoding(1252),
        77 => Encoding.GetEncoding(10000),
        128 => Encoding.GetEncoding(932),
        129 => Encoding.GetEncoding(949),
        130 => Encoding.GetEncoding(1361),
        134 => Encoding.GetEncoding(936),
        136 => Encoding.GetEncoding(950),
        161 => Encoding.GetEncoding(1253),
        162 => Encoding.GetEncoding(1254),
        163 => Encoding.GetEncoding(1258),
        177 => Encoding.GetEncoding(1255),
        178 => Encoding.GetEncoding(1256),
        186 => Encoding.GetEncoding(1257),
        204 => Encoding.GetEncoding(1251),
        222 => Encoding.GetEncoding(874),
        238 => Encoding.GetEncoding(1250),
        254 => Encoding.GetEncoding(437),
        255 => Encoding.GetEncoding(850),
        _ => Encoding.GetEncoding(1252)
    };

    public static Dictionary<int, (string Family, int Charset)> ParseFontTableWithCharset(string? rtf)
    {
        var map = new Dictionary<int, (string Family, int Charset)>();
        if (string.IsNullOrEmpty(rtf)) return map;
        int at = rtf.IndexOf("{\\fonttbl", StringComparison.Ordinal);
        if (at < 0) return map;

        int end = SkipGroupEnd(rtf, at);
        if (end < 0) return map;

        int i = at + "{\\fonttbl".Length;
        while (i < end)
        {
            if (rtf[i] == '\\' && i + 2 < end && rtf[i + 1] == 'f' && char.IsAsciiDigit(rtf[i + 2]))
            {
                int ds = i + 2, de = ds;
                while (de < end && char.IsAsciiDigit(rtf[de])) de++;
                if (!int.TryParse(rtf.AsSpan(ds, de - ds), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int idx))
                {
                    i = de;
                    continue;
                }
                i = de;
                if (i < end && rtf[i] == ' ') i++;
                int charset = 0;
                var name = new StringBuilder();
                while (i < end)
                {
                    char c = rtf[i];
                    if (c == ';') { i++; break; }
                    if (c == '}') break;
                    if (c == '{')
                    {
                        int ge = SkipGroupEnd(rtf, i);
                        i = ge >= 0 && ge < end ? ge + 1 : end;
                        continue;
                    }
                    if (c is '\r' or '\n') { i++; continue; }
                    if (c == '\\')
                    {
                        if (i + 1 >= end) break;
                        char next = rtf[i + 1];
                        if (next is '{' or '}' or '\\') { name.Append(next); i += 2; continue; }
                        if (!char.IsAsciiLetter(next)) { i += 2; continue; }
                        int ws = i + 1, wi = ws;
                        while (wi < end && char.IsAsciiLetter(rtf[wi])) wi++;
                        string word = rtf[ws..wi];
                        int ns = wi;
                        if (wi < end && rtf[wi] == '-') wi++;
                        while (wi < end && char.IsAsciiDigit(rtf[wi])) wi++;
                        string num = rtf[ns..wi];
                        if (wi < end && rtf[wi] == ' ') wi++;
                        if (word == "fcharset" && int.TryParse(num, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int cs))
                            charset = cs;
                        i = wi;
                        continue;
                    }
                    name.Append(c);
                    i++;
                }
                string family = name.ToString().Trim();
                if (family.Length > 0)
                    map[idx] = (family, charset);
                continue;
            }
            i++;
        }
        return map;
    }
}
