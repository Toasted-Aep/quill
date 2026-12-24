using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Quill.Models;

namespace Quill.Services;

/// <summary>Pure table cell operations, RTF plain-text extraction, RTF escaping,
/// and header-row bold resolution shared by the canvas, live editor, exporters,
/// and headless verification harnesses.</summary>
public static class TableOps
{
    static TableOps()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        CellMergeAction.RtfToPlainTextHook = RtfToPlainText;
        CellMergeAction.PlainTextToRtfHook = PlainTextToRtf;
        CellMergeAction.MergeRtfHook = BuildMergedRtf;
        CellMergeAction.AppendPlainHook = AppendPlainToRtf;
        CellMergeAction.PrependPlainHook = PrependPlainToRtf;
        CellMergeAction.HasPictureHook = HasPicture;
    }

    public static Encoding EncodingFromCharset(int fcharset) => fcharset switch
    {
        0 or 1 or 2 => Encoding.GetEncoding(1252),
        77 => Encoding.GetEncoding(10000), // Mac Roman
        128 => Encoding.GetEncoding(932),  // Shift-JIS (Japanese)
        129 => Encoding.GetEncoding(949),  // Unified Hangul (Korean)
        130 => Encoding.GetEncoding(1361), // Johab (Korean)
        134 => Encoding.GetEncoding(936),  // GBK / GB2312 (Simplified Chinese)
        136 => Encoding.GetEncoding(950),  // Big5 (Traditional Chinese)
        161 => Encoding.GetEncoding(1253), // Greek
        162 => Encoding.GetEncoding(1254), // Turkish
        163 => Encoding.GetEncoding(1258), // Vietnamese
        177 => Encoding.GetEncoding(1255), // Hebrew
        178 => Encoding.GetEncoding(1256), // Arabic
        186 => Encoding.GetEncoding(1257), // Baltic
        204 => Encoding.GetEncoding(1251), // Russian / Cyrillic
        222 => Encoding.GetEncoding(874),  // Thai
        238 => Encoding.GetEncoding(1250), // Eastern European / Latin-2 (WinUIEdit Turkish)
        254 => Encoding.GetEncoding(437),  // IBM PC OEM
        255 => Encoding.GetEncoding(850),  // OEM Multilingual Latin 1
        _ => Encoding.GetEncoding(1252)
    };

    public static Dictionary<int, (string Family, int Charset)> ParseFontTableWithCharset(string? rtf)
    {
        var map = new Dictionary<int, (string Family, int Charset)>();
        if (string.IsNullOrEmpty(rtf)) return map;
        int at = rtf.IndexOf("{\\fonttbl", StringComparison.Ordinal);
        if (at < 0) return map;

        int end = RtfGroupEnd(rtf, at);
        if (end < 0) return map;

        int i = at + "{\\fonttbl".Length;
        while (i < end)
        {
            if (rtf[i] == '\\' && i + 2 < end && rtf[i + 1] == 'f' && char.IsAsciiDigit(rtf[i + 2]))
            {
                int ds = i + 2, de = ds;
                while (de < end && char.IsAsciiDigit(rtf[de])) de++;
                if (!int.TryParse(rtf.AsSpan(ds, de - ds), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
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
                        int ge = RtfGroupEnd(rtf, i);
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
                        if (word == "fcharset" && int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cs))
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

    public static string RtfToPlainText(string? rtf)
        => RtfToPlainText(rtf, out _, out _);

    /// <summary>Extracts plain text from RTF with <c>\par</c> and <c>\line</c>
    /// mapped to <c>'\n'</c>, skipping <c>{\fonttbl</c>, <c>{\colortbl</c>,
    /// <c>{\stylesheet</c>, and <c>{\*</c> groups, decoding <c>\{</c>, <c>\}</c>,
    /// <c>\\</c>, <c>\'xx</c> (via the active run's <c>\fcharset</c> code page,
    /// including DBCS pairs), and <c>\uN?</c>, preserving leading/trailing spaces,
    /// and ignoring NUL (<c>'\0'</c>).</summary>
    public static string RtfToPlainText(string? rtf, out float fontSize, out string fontFamily)
        => RtfToPlainTextCore(rtf, includePictSentinel: false, pictGroups: null, out fontSize, out fontFamily);

    private static string RtfToPlainTextCore(
        string? rtf,
        bool includePictSentinel,
        List<(int SbIndex, string Raw)>? pictGroups,
        out float fontSize,
        out string fontFamily)
    {
        fontSize = 16f;
        fontFamily = "Lora";
        if (string.IsNullOrEmpty(rtf)) return "";
        if (!rtf.StartsWith(@"{\rtf", StringComparison.Ordinal))
            return rtf.Replace("\0", "").Trim('\r', '\n');

        var fonts = ParseFontTableWithCharset(rtf);
        int defaultFontIdx = Math.Max(0, RtfRunParser.DefaultFontIndex(rtf));

        int currentFontIdx = defaultFontIdx;
        int ucCount = 1;
        var fontStack = new Stack<(int FontIdx, int Uc)>();
        string? firstBodyCharset0Font = null;
        string? firstBodyFont = null;
        var pendingBytes = new List<byte>();
        var sb = new StringBuilder();
        bool sizeFound = false;

        void RecordActiveBodyFont()
        {
            if (fonts.TryGetValue(currentFontIdx, out var fe) && !string.IsNullOrEmpty(fe.Family))
            {
                firstBodyFont ??= fe.Family;
                if (fe.Charset == 0)
                    firstBodyCharset0Font ??= fe.Family;
            }
        }

        void FlushPendingBytes()
        {
            if (pendingBytes.Count == 0) return;
            RecordActiveBodyFont();
            int cs = fonts.TryGetValue(currentFontIdx, out var fe) ? fe.Charset : 0;
            sb.Append(EncodingFromCharset(cs).GetString(pendingBytes.ToArray()));
            pendingBytes.Clear();
        }

        for (int i = 0; i < rtf.Length; i++)
        {
            char c = rtf[i];
            if (c == '\0' || c == '\r' || c == '\n') continue;
            if (c == '{')
            {
                FlushPendingBytes();
                if (IsRtfPictGroup(rtf, i, rtf.Length))
                {
                    int ge = RtfGroupEnd(rtf, i);
                    if (includePictSentinel && ge >= 0)
                    {
                        RecordActiveBodyFont();
                        pictGroups?.Add((sb.Length, rtf[i..(ge + 1)]));
                        sb.Append('\uFFFC');
                    }
                    i = ge >= 0 ? ge : rtf.Length - 1;
                    continue;
                }
                if (includePictSentinel && IsRtfWordGroup(rtf, i, rtf.Length, "{\\*\\shppict"))
                {
                    if (pictGroups != null)
                    {
                        int ge = RtfGroupEnd(rtf, i);
                        if (ge >= 0 && HasPictGroupInRange(rtf, i + 1, ge))
                        {
                            int endRaw = ge;
                            int nxt = ge + 1;
                            while (nxt < rtf.Length && rtf[nxt] is '\r' or '\n') nxt++;
                            if (nxt < rtf.Length && IsRtfWordGroup(rtf, nxt, rtf.Length, "{\\nonshppict"))
                            {
                                int nge = RtfGroupEnd(rtf, nxt);
                                if (nge >= 0) endRaw = nge;
                            }
                            RecordActiveBodyFont();
                            pictGroups.Add((sb.Length, rtf[i..(endRaw + 1)]));
                            sb.Append('\uFFFC');
                            i = endRaw;
                            continue;
                        }
                    }
                    fontStack.Push((currentFontIdx, ucCount));
                    continue;
                }
                bool skippedHeader = IsRtfWordGroup(rtf, i, rtf.Length, "{\\nonshppict");
                if (!skippedHeader)
                {
                    foreach (var head in new[] { "{\\fonttbl", "{\\colortbl", "{\\stylesheet", "{\\*" })
                    {
                        if (i + head.Length <= rtf.Length && rtf.AsSpan(i, head.Length).SequenceEqual(head))
                        {
                            skippedHeader = true;
                            break;
                        }
                    }
                }
                if (skippedHeader)
                {
                    int ge = RtfGroupEnd(rtf, i);
                    i = ge >= 0 ? ge : rtf.Length - 1;
                }
                else
                {
                    fontStack.Push((currentFontIdx, ucCount));
                }
                continue;
            }
            if (c == '}')
            {
                FlushPendingBytes();
                if (fontStack.Count > 0)
                    (currentFontIdx, ucCount) = fontStack.Pop();
                continue;
            }
            if (c == '\\')
            {
                if (i + 1 >= rtf.Length) break;
                char next = rtf[i + 1];
                if (i + 3 < rtf.Length && next == '\'' &&
                    byte.TryParse(rtf.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte bv))
                {
                    pendingBytes.Add(bv);
                    i += 3;
                    continue;
                }
                FlushPendingBytes();
                if (next is '{' or '}' or '\\')
                {
                    RecordActiveBodyFont();
                    sb.Append(next);
                    i++;
                    continue;
                }
                if (next == '~') { RecordActiveBodyFont(); sb.Append(' '); i++; continue; }
                if (next == '_') { RecordActiveBodyFont(); sb.Append('-'); i++; continue; }
                if (next == '-') { i++; continue; }
                if (next is '\r' or '\n') { sb.Append('\n'); i++; continue; }
                if (!char.IsLetter(next))
                {
                    i++;
                    continue;
                }

                i++;
                int ws = i;
                while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                string word = rtf[ws..i];
                int ns = i;
                while (i < rtf.Length && (rtf[i] == '-' || char.IsDigit(rtf[i]))) i++;
                string num = rtf[ns..i];
                if (i >= rtf.Length || rtf[i] != ' ') i--;

                switch (word)
                {
                    case "par":
                    case "line":
                        sb.Append('\n');
                        break;
                    case "tab":
                        RecordActiveBodyFont();
                        sb.Append('\t');
                        break;
                    case "emdash":
                        RecordActiveBodyFont();
                        sb.Append('\u2014');
                        break;
                    case "endash":
                        RecordActiveBodyFont();
                        sb.Append('\u2013');
                        break;
                    case "lquote":
                        RecordActiveBodyFont();
                        sb.Append('\u2018');
                        break;
                    case "rquote":
                        RecordActiveBodyFont();
                        sb.Append('\u2019');
                        break;
                    case "ldblquote":
                        RecordActiveBodyFont();
                        sb.Append('\u201C');
                        break;
                    case "rdblquote":
                        RecordActiveBodyFont();
                        sb.Append('\u201D');
                        break;
                    case "bullet":
                        RecordActiveBodyFont();
                        sb.Append('\u2022');
                        break;
                    case "f" when int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fi):
                        currentFontIdx = fi;
                        RecordActiveBodyFont();
                        break;
                    case "fs" when !sizeFound && int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hp) && hp > 4:
                        fontSize = hp / 2f;
                        sizeFound = true;
                        break;
                    case "uc" when int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ucn) && ucn >= 0:
                        ucCount = ucn;
                        break;
                    case "bin":
                        if (int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bn) && bn > 0)
                            i = Math.Min(rtf.Length - 1, i + bn);
                        break;
                    case "u" when int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int uc):
                        RecordActiveBodyFont();
                        sb.Append(uc < 0 ? (char)(uc + 65536) : (char)uc);
                        for (int skip = 0; skip < ucCount && i + 1 < rtf.Length; skip++)
                        {
                            if (i + 4 < rtf.Length && rtf[i + 1] == '\\' && rtf[i + 2] == '\'')
                                i += 4;
                            else if (i + 2 < rtf.Length && rtf[i + 1] == '\\' && (rtf[i + 2] is '{' or '}' or '\\'))
                                i += 2;
                            else if (rtf[i + 1] is '{' or '}')
                                break;
                            else
                                i++;
                        }
                        break;
                }
                continue;
            }
            FlushPendingBytes();
            RecordActiveBodyFont();
            sb.Append(c);
        }
        FlushPendingBytes();

        if (!string.IsNullOrEmpty(firstBodyCharset0Font))
            fontFamily = firstBodyCharset0Font;
        else if (!string.IsNullOrEmpty(firstBodyFont))
            fontFamily = firstBodyFont;
        else if (fonts.TryGetValue(defaultFontIdx, out var defFont) && !string.IsNullOrEmpty(defFont.Family))
            fontFamily = defFont.Family;
        else if (fonts.Values.FirstOrDefault(v => !string.IsNullOrEmpty(v.Family)) is var anyFont && !string.IsNullOrEmpty(anyFont.Family))
            fontFamily = anyFont.Family;

        return sb.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>Escapes a plain-text string for direct insertion into an RTF body.</summary>
    public static string EscapeRtf(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        var sb = new StringBuilder(plain.Length + 8);
        for (int i = 0; i < plain.Length; i++)
        {
            char c = plain[i];
            switch (c)
            {
                case '\0':
                case '\r':
                    break;
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '{':
                    sb.Append("\\{");
                    break;
                case '}':
                    sb.Append("\\}");
                    break;
                case '\n':
                    sb.Append("\\par ");
                    break;
                case '\t':
                    sb.Append("\\tab ");
                    break;
                default:
                    if (c > 127)
                        sb.Append("\\u").Append(((short)c).ToString(CultureInfo.InvariantCulture)).Append('?');
                    else
                        sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    public static string PlainTextToRtf(string? plain, string fontFamily = "Lora", float fontSize = 12f)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        string safeFont = string.IsNullOrWhiteSpace(fontFamily) ? "Lora" : fontFamily;
        int halfPoints = Math.Max(8, (int)Math.Round(fontSize * 2f));
        return $@"{{\rtf1\ansi\deff0{{\fonttbl{{\f0 {safeFont};}}}}\fs{halfPoints} {EscapeRtf(plain)}\par}}";
    }

    /// <summary>Returns <paramref name="rtf"/> with <paramref name="plain"/> inserted right where the
    /// plain reading of the document ends — before any trailing empty paragraphs — so it stays on the
    /// same line and inherits the formatting at the end of the last non-empty paragraph. Null when the
    /// document is not an RTF this can edit, in which case the caller rebuilds the text flat.</summary>
    public static string? AppendPlainToRtf(string? rtf, string plain)
    {
        if (SplitRtfBodySpan(rtf) is not var (bodyStart, end)) return null;
        string s = rtf!;
        var (_, lastVisibleTopEnd) = FindVisibleBodyBounds(s, bodyStart, end);
        if (lastVisibleTopEnd == -2) return null; // unbalanced groups

        int cut;
        if (lastVisibleTopEnd < 0)
        {
            int p = end;
            while (p > bodyStart && s[p - 1] is '\r' or '\n' or ' ') p--;
            cut = end;
            if (p >= bodyStart + 4 && string.CompareOrdinal(s, p - 4, @"\par", 0, 4) == 0) cut = p - 4;
        }
        else
        {
            cut = lastVisibleTopEnd;
            int j = lastVisibleTopEnd;
            while (j < end)
            {
                char ch = s[j];
                if (ch is '\r' or '\n' or '\0') { j++; continue; }
                if (ch == '\\' && j + 1 < end)
                {
                    if (s[j + 1] is '\r' or '\n') break;
                    if (char.IsAsciiLetter(s[j + 1]))
                    {
                        int ws = j + 1, wi = ws;
                        while (wi < end && char.IsAsciiLetter(s[wi])) wi++;
                        string word = s[ws..wi];
                        int k = wi;
                        if (k < end && s[k] == '-') k++;
                        while (k < end && char.IsAsciiDigit(s[k])) k++;
                        if (k < end && s[k] == ' ') k++;
                        if (word == "par") break; // owner ruling 2026-11-24: typing after a trailing \line goes AFTER that break
                        cut = k;
                        j = k;
                        continue;
                    }
                    break;
                }
                break;
            }
        }
        string head = s[..cut];
        // a control word with no delimiter at the cut would swallow the first characters typed
        string lead = Regex.IsMatch(head, @"(?<!\\)(?:\\\\)*\\[a-zA-Z]+-?\d*$") ? " " : "";
        return head + lead + EscapeRtf(plain) + s[cut..];
    }

    /// <summary>Insert-at-start twin of <see cref="AppendPlainToRtf"/>: inserts <paramref name="plain"/>
    /// right before the first visible item of <paramref name="rtf"/>, wrapped in a group that resets
    /// character emphasis so bold, italic, underline and colour on the first run stay intact.</summary>
    public static string? PrependPlainToRtf(string? rtf, string plain)
    {
        if (SplitRtfBodySpan(rtf) is not var (bodyStart, end)) return null;
        if (string.IsNullOrEmpty(plain)) return rtf;
        string s = rtf!;
        var (firstVisibleTopStart, _) = FindVisibleBodyBounds(s, bodyStart, end);
        if (firstVisibleTopStart == -2) return null; // unbalanced groups
        int cut = firstVisibleTopStart >= 0 ? firstVisibleTopStart : bodyStart;
        string prefix = "{\\b0\\i0\\ulnone\\strike0\\cf0 " + EscapeRtf(plain) + "}";
        return s[..cut] + prefix + s[cut..];
    }

    /// <summary>Finds the start index (at top level) of the first visible item and the end index
    /// (at top level) of the last visible item in <paramref name="rtf"/>[<paramref name="bodyStart"/>..<paramref name="end"/>).
    /// Returns (-2, -2) when braces are unbalanced, or (-1, -1) when there is no visible content.</summary>
    private static (int FirstVisibleTopStart, int LastVisibleTopEnd) FindVisibleBodyBounds(string rtf, int bodyStart, int end)
    {
        int depth = 0;
        int topGroupStart = -1;
        bool topGroupHasVisible = false;
        int firstVisibleTopStart = -1;
        int lastVisibleTopEnd = -1;
        int uc = RtfHeaderParam(rtf[..bodyStart], "uc", 1);
        var ucStack = new Stack<int>();

        void MarkVisible(int startIdx, int endIdx)
        {
            if (depth == 0)
            {
                if (firstVisibleTopStart < 0) firstVisibleTopStart = startIdx;
                lastVisibleTopEnd = endIdx;
            }
            else
            {
                topGroupHasVisible = true;
            }
        }

        for (int i = bodyStart; i < end; i++)
        {
            char c = rtf[i];
            if (c is '\r' or '\n' or '\0') continue;
            if (c == '{')
            {
                if (IsRtfPictGroup(rtf, i, end))
                {
                    int ge = RtfGroupEnd(rtf, i);
                    if (ge < 0 || ge >= end) return (-2, -2);
                    MarkVisible(i, ge + 1);
                    i = ge;
                    continue;
                }
                if (IsSkippedBodyGroup(rtf, i, end))
                {
                    int ge = RtfGroupEnd(rtf, i);
                    if (ge < 0 || ge >= end) return (-2, -2);
                    i = ge;
                    continue;
                }
                if (depth == 0)
                {
                    topGroupStart = i;
                    topGroupHasVisible = false;
                }
                ucStack.Push(uc);
                depth++;
                continue;
            }
            if (c == '}')
            {
                if (depth == 0) return (-2, -2);
                depth--;
                if (ucStack.Count > 0) uc = ucStack.Pop();
                if (depth == 0 && topGroupHasVisible)
                {
                    if (firstVisibleTopStart < 0) firstVisibleTopStart = topGroupStart;
                    lastVisibleTopEnd = i + 1;
                }
                continue;
            }
            if (c == '\\')
            {
                if (i + 1 >= end) break;
                char next = rtf[i + 1];
                if (next == '\'' && i + 3 < end && Uri.IsHexDigit(rtf[i + 2]) && Uri.IsHexDigit(rtf[i + 3]))
                {
                    MarkVisible(i, i + 4);
                    i += 3;
                    continue;
                }
                if (next is '{' or '}' or '\\' or '~' or '_')
                {
                    MarkVisible(i, i + 2);
                    i++;
                    continue;
                }
                if (!char.IsAsciiLetter(next))
                {
                    i++;
                    continue;
                }
                int ws = i + 1, wi = ws;
                while (wi < end && char.IsAsciiLetter(rtf[wi])) wi++;
                string word = rtf[ws..wi];
                int ns = wi;
                if (wi < end && rtf[wi] == '-') wi++;
                while (wi < end && char.IsAsciiDigit(rtf[wi])) wi++;
                string num = rtf[ns..wi];
                int tokEnd = wi < end && rtf[wi] == ' ' ? wi + 1 : wi;
                if (word == "bin")
                {
                    int bn = int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bv) ? Math.Max(0, bv) : 0;
                    tokEnd = Math.Min(end, tokEnd + bn);
                }
                else if (word == "uc" && int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ucn) && ucn >= 0)
                {
                    uc = ucn;
                }
                else if (word == "u" && int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    int cur = tokEnd;
                    for (int skip = 0; skip < uc && cur < end; skip++)
                    {
                        if (cur + 3 < end && rtf[cur] == '\\' && rtf[cur + 1] == '\'') cur += 4;
                        else if (cur + 1 < end && rtf[cur] == '\\' && (rtf[cur + 1] is '{' or '}' or '\\')) cur += 2;
                        else if (rtf[cur] is '{' or '}') break;
                        else cur++;
                    }
                    tokEnd = cur;
                    MarkVisible(i, tokEnd);
                }
                else if (word is "tab" or "emdash" or "endash" or "lquote" or "rquote" or "ldblquote" or "rdblquote" or "bullet")
                {
                    MarkVisible(i, tokEnd);
                }
                i = tokEnd - 1;
                continue;
            }
            MarkVisible(i, i + 1);
        }
        if (depth != 0) return (-2, -2);
        return (firstVisibleTopStart, lastVisibleTopEnd);
    }

    private static bool IsRtfPictGroup(string s, int at, int limit)
        => IsRtfWordGroup(s, at, limit, "{\\pict");

    private static bool IsRtfWordGroup(string s, int at, int limit, string prefix)
        => at + prefix.Length <= limit &&
           string.CompareOrdinal(s, at, prefix, 0, prefix.Length) == 0 &&
           (at + prefix.Length == limit || !char.IsAsciiLetter(s[at + prefix.Length]));

    /// <summary>True when <paramref name="rtf"/> contains an inline RTF picture group (<c>{\pict ...}</c>)
    /// inside its body (including <c>{\*\shppict{\pict ...}}</c>).</summary>
    public static bool HasPicture(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf) || !rtf.StartsWith(@"{\rtf", StringComparison.Ordinal)) return false;
        int start, end;
        if (SplitRtfBodySpan(rtf) is var (bodyStart, bodyEnd))
        {
            start = bodyStart;
            end = bodyEnd;
        }
        else
        {
            start = 1;
            end = rtf.Length;
        }
        return HasPictGroupInRange(rtf, start, end);
    }

    private static bool HasPictGroupInRange(string s, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (s[i] == '\\' && i + 1 < end)
            {
                if (s[i + 1] is '{' or '}' or '\\') { i++; continue; }
                if (i + 4 <= end && string.CompareOrdinal(s, i + 1, "bin", 0, 3) == 0 &&
                    (i + 4 == end || !char.IsAsciiLetter(s[i + 4])))
                {
                    int j = i + 4;
                    if (j < end && s[j] == '-') j++;
                    int ds = j;
                    while (j < end && char.IsAsciiDigit(s[j])) j++;
                    int n = j > ds && int.TryParse(s.AsSpan(i + 4, j - (i + 4)), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Max(0, v) : 0;
                    if (j < end && s[j] == ' ') j++;
                    i = Math.Min(end - 1, j + n - 1);
                    continue;
                }
            }
            if (s[i] == '{' && IsRtfPictGroup(s, i, end) && RtfGroupEnd(s, i) >= 0) return true;
        }
        return false;
    }

    /// <summary>Owner ruling 2026-11-24 (merge safety net): fallback plain-text join
    /// that still keeps every cell's <c>{\pict ...}</c> groups next to that cell's
    /// text, in cell order, byte-identical.</summary>
    private static string BuildPlainFallbackWithPictures(
        IReadOnlyList<TextElement> cells,
        string fontFamily,
        float fontSize)
    {
        var pieces = new List<string>(cells.Count);
        foreach (var c in cells)
        {
            var picts = new List<(int SbIndex, string Raw)>();
            string raw = RtfToPlainTextCore(c.Rtf, includePictSentinel: true, picts, out _, out _);
            int lead = 0;
            while (lead < raw.Length && char.IsWhiteSpace(raw[lead])) lead++;
            int tail = raw.Length;
            while (tail > lead && char.IsWhiteSpace(raw[tail - 1])) tail--;
            if (lead >= tail && picts.Count == 0) continue;

            var sb = new StringBuilder();
            int pos = lead;
            foreach (var (sbIdx, pictRaw) in picts)
            {
                if (sbIdx < pos || sbIdx >= tail) continue;
                if (sbIdx > pos) sb.Append(EscapeRtf(raw[pos..sbIdx]));
                sb.Append(pictRaw);
                pos = sbIdx + 1;
            }
            if (pos < tail) sb.Append(EscapeRtf(raw[pos..tail]));
            if (sb.Length > 0) pieces.Add(sb.ToString());
        }
        if (pieces.Count == 0) return "";
        string safeFont = string.IsNullOrWhiteSpace(fontFamily) ? "Lora" : fontFamily;
        int halfPoints = Math.Max(8, (int)Math.Round(fontSize * 2f));
        return $@"{{\rtf1\ansi\deff0{{\fonttbl{{\f0 {safeFont};}}}}\fs{halfPoints} {string.Join(" ", pieces)}\par}}";
    }

    private static bool IsSkippedBodyGroup(string s, int at, int limit)
    {
        if (at + 3 <= limit && string.CompareOrdinal(s, at, "{\\*", 0, 3) == 0)
            return !(at + 11 <= limit && string.CompareOrdinal(s, at, "{\\*\\shppict", 0, 11) == 0);
        foreach (var head in new[] { "{\\fonttbl", "{\\colortbl", "{\\stylesheet", "{\\info", "{\\listtable", "{\\listoverridetable" })
            if (at + head.Length <= limit && string.CompareOrdinal(s, at, head, 0, head.Length) == 0) return true;
        return false;
    }

    public static string BuildMergedPlainText(IReadOnlyList<TextElement> cells)
    {
        if (cells == null || cells.Count == 0) return "";
        var pieces = cells
            .Where(c => c != null)
            .OrderBy(c => c.TableRow)
            .ThenBy(c => c.TableCol)
            .Select(c => RtfToPlainText(c.Rtf).Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        return string.Join(" ", pieces);
    }

    public static string BuildMergedRtf(IReadOnlyList<TextElement> cells, TextElement topLeft, string fontFamily = "Lora")
    {
        if (cells == null || cells.Count == 0) return topLeft.Rtf ?? "";
        var ordered = cells
            .Where(c => c != null)
            .OrderBy(c => c.TableRow)
            .ThenBy(c => c.TableCol)
            .ToList();
        var nonEmpty = new List<(TextElement Cell, string Plain, string PlainWithPict, float FontSize, string FontFamily, bool HasPict)>();
        foreach (var c in ordered)
        {
            bool hasFontTbl = !string.IsNullOrEmpty(c.Rtf) && c.Rtf.Contains("{\\fonttbl", StringComparison.Ordinal);
            string plain = RtfToPlainText(c.Rtf, out float cellFs, out string cellFont).Trim();
            bool hasPict = HasPicture(c.Rtf);
            string plainWithPict = hasPict
                ? RtfToPlainTextCore(c.Rtf, includePictSentinel: true, pictGroups: null, out _, out _).Trim()
                : plain;
            if (!string.IsNullOrWhiteSpace(plain) || hasPict)
                nonEmpty.Add((c, plain, plainWithPict, cellFs, hasFontTbl ? cellFont : fontFamily, hasPict));
        }
        if (nonEmpty.Count > 1)
        {
            string expectedRichPlain = string.Join(" ", nonEmpty.Select(p => p.PlainWithPict));
            string joined = string.Join(" ", nonEmpty.Where(p => p.Plain.Length > 0).Select(p => p.Plain));
            bool anyPict = nonEmpty.Any(p => p.HasPict);
            var richInputs = anyPict
                ? nonEmpty.Select(p =>
                    !string.IsNullOrEmpty(p.Cell.Rtf) && p.Cell.Rtf.StartsWith(@"{\rtf", StringComparison.Ordinal)
                        ? p.Cell
                        : new TextElement { Rtf = PlainTextToRtf(p.Plain, p.FontFamily, p.FontSize) }).ToList()
                : nonEmpty.Select(p => p.Cell).ToList();
            // Owner rulings 2026-11-23 & 2026-11-24 (merge style, pictures & safety net):
            // every cell keeps its own bold, italic, colour, links and inline pictures.
            // The rich join is accepted only when its plain-text + picture-sentinel reading
            // matches expectedRichPlain; any fallback still keeps every {\pict ...} group
            // next to its cell's text, in cell order, byte-identical.
            string? rich = TryBuildRichMerge(richInputs);
            if (rich != null && string.Equals(RtfToPlainTextCore(rich, includePictSentinel: anyPict, pictGroups: null, out _, out _), expectedRichPlain, StringComparison.Ordinal))
                return rich;
            string chosenFont = string.IsNullOrWhiteSpace(nonEmpty[0].FontFamily) ? fontFamily : nonEmpty[0].FontFamily;
            if (anyPict)
                return BuildPlainFallbackWithPictures(nonEmpty.Select(p => p.Cell).ToList(), chosenFont, nonEmpty[0].FontSize);
            return PlainTextToRtf(joined, chosenFont, nonEmpty[0].FontSize);
        }
        if (nonEmpty.Count == 1)
            return nonEmpty[0].Cell.Rtf ?? "";
        return topLeft.Rtf ?? "";
    }

    // ------------------------------------------------------------------
    // Rich merge (owner ruling 2026-11-23): joins the RTF bodies of several
    // cells into one document so each cell keeps its own bold, italic, colour,
    // underline and link runs. Pure string work, no engine: a body token walk
    // that renumbers \fN and the colour-table references into the first cell's
    // tables and wraps each later cell in its own group so a trailing format
    // can never leak into the next cell.
    // ------------------------------------------------------------------
    private enum RtfTokKind { Open, Close, Word, Symbol, Hex, Text, Pict, Bin }

    private readonly record struct RtfTok(RtfTokKind Kind, string Name, int Param, bool HasParam, bool Delim, string Raw);

    private static readonly HashSet<string> RtfHeaderWords = new(StringComparer.Ordinal)
    {
        "rtf", "ansi", "mac", "pc", "pca", "ansicpg", "deff", "deflang", "deflangfe",
        "nouicompat", "viewkind", "uc", "fbidis", "themelang", "themelangfe", "themelangcs"
    };

    // Paragraph-level words: only the first cell's paragraph settings survive a merge.
    private static readonly HashSet<string> RtfParagraphWords = new(StringComparer.Ordinal)
    {
        "pard", "ql", "qr", "qc", "qj", "sa", "sb", "sl", "slmult", "li", "ri", "fi", "lin", "rin",
        "tx", "widctlpar", "nowidctlpar", "ltrpar", "rtlpar"
    };

    private static readonly HashSet<string> RtfColourWords = new(StringComparer.Ordinal)
    {
        "cf", "cb", "highlight", "ulc", "cbpat", "chcbpat", "cfpat"
    };

    private static readonly HashSet<string> RtfVisibleWords = new(StringComparer.Ordinal)
    {
        "u", "emdash", "endash", "lquote", "rquote", "ldblquote", "rdblquote", "bullet"
    };

    private static int RtfGroupEnd(string s, int at)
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
                    int n = j > ds && int.TryParse(s.AsSpan(i + 4, j - (i + 4)), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Max(0, v) : 0;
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

    private static (int BodyStart, int BodyEnd)? SplitRtfBodySpan(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf) || !rtf.StartsWith(@"{\rtf", StringComparison.Ordinal)) return null;
        int end = rtf.Length - 1;
        while (end >= 0 && rtf[end] is '\r' or '\n' or ' ' or '\0') end--;
        if (end < 1 || rtf[end] != '}') return null;
        int i = 1;
        while (i < end)
        {
            char c = rtf[i];
            if (c is '\r' or '\n') { i++; continue; }
            if (c == '{')
            {
                bool header = false;
                if (string.CompareOrdinal(rtf, i, "{\\*\\shppict", 0, 11) != 0)
                {
                    foreach (var head in new[] { "{\\fonttbl", "{\\colortbl", "{\\stylesheet", "{\\info", "{\\listtable", "{\\listoverridetable", "{\\*" })
                        if (string.CompareOrdinal(rtf, i, head, 0, head.Length) == 0) { header = true; break; }
                }
                if (!header) break;
                int ge = RtfGroupEnd(rtf, i);
                if (ge < 0 || ge >= end) return null;
                i = ge + 1;
                continue;
            }
            if (c == '\\' && i + 1 < end && char.IsAsciiLetter(rtf[i + 1]))
            {
                int j = i + 1;
                while (j < end && char.IsAsciiLetter(rtf[j])) j++;
                string word = rtf[(i + 1)..j];
                if (!RtfHeaderWords.Contains(word)) break;
                if (j < end && rtf[j] == '-') j++;
                while (j < end && char.IsAsciiDigit(rtf[j])) j++;
                if (j < end && rtf[j] == ' ') j++;
                i = j;
                continue;
            }
            break;
        }
        return (i, end);
    }

    /// <summary>Splits a RichEdit RTF document into its header (everything up to
    /// the first body item) and its body (without the document's closing brace).</summary>
    private static (string Header, string Body)? SplitRtfHeaderBody(string? rtf)
    {
        if (SplitRtfBodySpan(rtf) is not var (bodyStart, end)) return null;
        return (rtf![..bodyStart], rtf[bodyStart..end]);
    }

    private static List<RtfTok> TokeniseRtf(string s)
    {
        var list = new List<RtfTok>();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '\r' or '\n') continue;
            if (c == '{')
            {
                if (IsRtfPictGroup(s, i, s.Length))
                {
                    int ge = RtfGroupEnd(s, i);
                    if (ge >= 0)
                    {
                        list.Add(new RtfTok(RtfTokKind.Pict, "pict", 0, false, false, s[i..(ge + 1)]));
                        i = ge;
                        continue;
                    }
                }
                list.Add(new RtfTok(RtfTokKind.Open, "", 0, false, false, "{"));
                continue;
            }
            if (c == '}') { list.Add(new RtfTok(RtfTokKind.Close, "", 0, false, false, "}")); continue; }
            if (c != '\\')
            {
                list.Add(new RtfTok(RtfTokKind.Text, "", 0, false, false, c.ToString()));
                continue;
            }
            if (i + 1 >= s.Length) break;
            char n = s[i + 1];
            if (n == '\'' && i + 3 < s.Length && Uri.IsHexDigit(s[i + 2]) && Uri.IsHexDigit(s[i + 3]))
            {
                list.Add(new RtfTok(RtfTokKind.Hex, "'", 0, false, false, s.Substring(i, 4)));
                i += 3;
                continue;
            }
            if (!char.IsAsciiLetter(n))
            {
                if (n is '\r' or '\n')
                    list.Add(new RtfTok(RtfTokKind.Word, "par", 0, false, false, "\\par "));
                else
                    list.Add(new RtfTok(RtfTokKind.Symbol, n.ToString(), 0, false, false, "\\" + n));
                i++;
                continue;
            }
            int j = i + 1;
            while (j < s.Length && char.IsAsciiLetter(s[j])) j++;
            string name = s[(i + 1)..j];
            int k = j;
            if (k < s.Length && s[k] == '-') k++;
            int ds = k;
            while (k < s.Length && char.IsAsciiDigit(s[k])) k++;
            bool has = k > ds;
            int param = 0;
            if (has) int.TryParse(s.AsSpan(j, k - j), NumberStyles.Integer, CultureInfo.InvariantCulture, out param);
            bool spaceDelim = k < s.Length && s[k] == ' ';
            bool nlDelim = k < s.Length && s[k] is '\r' or '\n';
            bool delim = spaceDelim || nlDelim;
            if (name == "bin")
            {
                int dataStart = k + (spaceDelim ? 1 : 0);
                int dataEnd = Math.Min(s.Length, dataStart + Math.Max(0, param));
                list.Add(new RtfTok(RtfTokKind.Bin, name, param, has, spaceDelim, s[i..dataEnd]));
                i = dataEnd - 1;
                continue;
            }
            list.Add(new RtfTok(RtfTokKind.Word, name, param, has, delim, s[i..k] + (delim ? " " : "")));
            i = k + (spaceDelim ? 1 : 0) - 1;
        }
        return list;
    }

    private enum TokRole { Format, Blank, Visible }

    private static int FindMatchingCloseToken(List<RtfTok> toks, int openIndex)
    {
        int depth = 0;
        for (int i = openIndex; i < toks.Count; i++)
        {
            if (toks[i].Kind == RtfTokKind.Open) depth++;
            else if (toks[i].Kind == RtfTokKind.Close && --depth == 0) return i;
        }
        return -1;
    }

    private static bool IsSkippedDestGroup(List<RtfTok> toks, int openIndex)
    {
        if (openIndex + 1 >= toks.Count) return false;
        var next = toks[openIndex + 1];
        if (next.Kind == RtfTokKind.Word && next.Name is "nonshppict" or "fonttbl" or "colortbl" or "stylesheet")
            return true;
        if (next.Kind == RtfTokKind.Symbol && next.Name == "*")
        {
            bool isShppict = openIndex + 2 < toks.Count &&
                             toks[openIndex + 2].Kind == RtfTokKind.Word &&
                             toks[openIndex + 2].Name == "shppict";
            return !isShppict;
        }
        return false;
    }

    /// <summary>Drops leading and trailing whitespace tokens — every <see cref="char.IsWhiteSpace(char)"/>
    /// character in any RTF form (literal whitespace, <c>\~</c>, <c>\par</c>, <c>\line</c>, <c>\tab</c>,
    /// whitespace <c>\uN</c> with its <c>\uc</c> fallback tokens, and single- or multi-byte <c>\'xx</c>
    /// sequences decoding to whitespace in the active font's code page) — outside the first and last
    /// visible items (including inline <c>{\pict ...}</c> groups), matching
    /// <c>RtfToPlainTextCore(..., includePictSentinel: true).Trim()</c>.</summary>
    private static List<RtfTok>? TrimRtfTokens(
        List<RtfTok> toks,
        Dictionary<int, (string Family, int Charset)> pieceFonts,
        int pieceDeff,
        int baseUc)
    {
        var units = new List<(int Start, int Length, TokRole Role)>(toks.Count);
        int fontIdx = pieceDeff;
        int uc = baseUc;
        var stateStack = new Stack<(int FontIdx, int Uc)>();
        var oneByte = new byte[1];
        var charBuf = new char[4];

        for (int i = 0; i < toks.Count;)
        {
            var t = toks[i];
            switch (t.Kind)
            {
                case RtfTokKind.Open:
                    if (IsSkippedDestGroup(toks, i))
                    {
                        int close = FindMatchingCloseToken(toks, i);
                        if (close >= 0)
                        {
                            units.Add((i, close - i + 1, TokRole.Format));
                            i = close + 1;
                            break;
                        }
                    }
                    stateStack.Push((fontIdx, uc));
                    units.Add((i, 1, TokRole.Format));
                    i++;
                    break;
                case RtfTokKind.Close:
                    if (stateStack.Count > 0) (fontIdx, uc) = stateStack.Pop();
                    units.Add((i, 1, TokRole.Format));
                    i++;
                    break;
                case RtfTokKind.Pict:
                    units.Add((i, 1, TokRole.Visible));
                    i++;
                    break;
                case RtfTokKind.Bin:
                    units.Add((i, 1, TokRole.Format));
                    i++;
                    break;
                case RtfTokKind.Text:
                    units.Add((i, 1, t.Raw.Length > 0 && char.IsWhiteSpace(t.Raw[0]) ? TokRole.Blank : TokRole.Visible));
                    i++;
                    break;
                case RtfTokKind.Symbol:
                    if (t.Name == "~")
                        units.Add((i, 1, TokRole.Blank));
                    else if (t.Name is "{" or "}" or "\\" or "_")
                        units.Add((i, 1, TokRole.Visible));
                    else
                        units.Add((i, 1, TokRole.Format));
                    i++;
                    break;
                case RtfTokKind.Word:
                    if (t.Name == "f" && t.HasParam) fontIdx = t.Param;
                    else if (t.Name == "uc" && t.HasParam && t.Param >= 0) uc = t.Param;

                    if (t.Name is "par" or "line" or "tab")
                    {
                        units.Add((i, 1, TokRole.Blank));
                        i++;
                    }
                    else if (t.Name == "u" && t.HasParam)
                    {
                        char decoded = t.Param < 0 ? (char)(t.Param + 65536) : (char)t.Param;
                        int end = i + 1;
                        for (int skip = 0; skip < uc && end < toks.Count; skip++)
                        {
                            if (toks[end].Kind is RtfTokKind.Open or RtfTokKind.Close) break;
                            end++;
                        }
                        units.Add((i, end - i, char.IsWhiteSpace(decoded) ? TokRole.Blank : TokRole.Visible));
                        i = end;
                    }
                    else if (RtfVisibleWords.Contains(t.Name))
                    {
                        units.Add((i, 1, TokRole.Visible));
                        i++;
                    }
                    else
                    {
                        units.Add((i, 1, TokRole.Format));
                        i++;
                    }
                    break;
                case RtfTokKind.Hex:
                {
                    int runEnd = i;
                    while (runEnd < toks.Count && toks[runEnd].Kind == RtfTokKind.Hex) runEnd++;
                    int cs = pieceFonts.TryGetValue(fontIdx, out var fe) ? fe.Charset : 0;
                    var dec = EncodingFromCharset(cs).GetDecoder();
                    int unitStart = i;
                    for (int k = i; k < runEnd; k++)
                    {
                        oneByte[0] = byte.Parse(toks[k].Raw.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        int chars = dec.GetChars(oneByte, 0, 1, charBuf, 0, flush: k == runEnd - 1);
                        if (chars > 0)
                        {
                            bool allWs = true;
                            for (int ci = 0; ci < chars; ci++)
                                if (!char.IsWhiteSpace(charBuf[ci])) { allWs = false; break; }
                            units.Add((unitStart, k - unitStart + 1, allWs ? TokRole.Blank : TokRole.Visible));
                            unitStart = k + 1;
                        }
                    }
                    if (unitStart < runEnd)
                        units.Add((unitStart, runEnd - unitStart, TokRole.Visible));
                    i = runEnd;
                    break;
                }
                default:
                    units.Add((i, 1, TokRole.Format));
                    i++;
                    break;
            }
        }

        int firstVisible = -1, lastVisible = -1;
        for (int ui = 0; ui < units.Count; ui++)
        {
            if (units[ui].Role == TokRole.Visible)
            {
                if (firstVisible < 0) firstVisible = ui;
                lastVisible = ui;
            }
        }
        if (firstVisible < 0) return null;

        var res = new List<RtfTok>(toks.Count);
        for (int ui = 0; ui < units.Count; ui++)
        {
            var u = units[ui];
            if (u.Role == TokRole.Blank && (ui < firstVisible || ui > lastVisible)) continue;
            for (int k = u.Start; k < u.Start + u.Length; k++) res.Add(toks[k]);
        }
        return res;
    }

    private static List<string?> ParseColourEntries(string? header)
    {
        var list = new List<string?>();
        if (string.IsNullOrEmpty(header)) return list;
        int at = header.IndexOf("{\\colortbl", StringComparison.Ordinal);
        if (at < 0) return list;
        int end = RtfGroupEnd(header, at);
        if (end < 0) return list;
        string body = header[(at + "{\\colortbl".Length)..end];
        var entries = body.Split(';');
        for (int i = 0; i < entries.Length - 1; i++)
        {
            var m = Regex.Match(entries[i], @"\\red(\d+)\\green(\d+)\\blue(\d+)");
            list.Add(m.Success ? $"\\red{m.Groups[1].Value}\\green{m.Groups[2].Value}\\blue{m.Groups[3].Value}" : null);
        }
        return list;
    }

    private static int RtfHeaderParam(string header, string word, int fallback)
    {
        var m = Regex.Match(header, @"\\" + word + @"(-?\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
    }

    private static string InsertIntoRtfGroup(string header, string groupStart, string text)
    {
        int at = header.IndexOf(groupStart, StringComparison.Ordinal);
        if (at < 0) return header + "{" + groupStart[1..] + text + "}";
        int end = RtfGroupEnd(header, at);
        return end < 0 ? header : header.Insert(end, text);
    }

    /// <summary>Joins the cells' RTF into one document with every cell's runs
    /// intact. Returns null when any cell is not a document this joiner
    /// understands; the caller then falls back to the flat plain-text join.</summary>
    internal static string? TryBuildRichMerge(IReadOnlyList<TextElement> cells)
    {
        if (cells == null || cells.Count < 2) return null;
        var splits = new List<(string Header, string Body)>();
        foreach (var c in cells)
        {
            var s = SplitRtfHeaderBody(c.Rtf);
            if (s == null) return null;
            splits.Add(s.Value);
        }

        string header = splits[0].Header;
        int baseUc = RtfHeaderParam(header, "uc", 1);
        var fontIndex = new Dictionary<(string, int), int>();
        int nextFont = 0;
        foreach (var kv in ParseFontTableWithCharset(header))
        {
            fontIndex.TryAdd((kv.Value.Family.ToLowerInvariant(), kv.Value.Charset), kv.Key);
            nextFont = Math.Max(nextFont, kv.Key + 1);
        }
        var colourEntries = ParseColourEntries(header);
        if (colourEntries.Count == 0) colourEntries.Add(null);
        bool hadColourTable = header.Contains("{\\colortbl", StringComparison.Ordinal);
        int baseColourCount = colourEntries.Count;
        var newFonts = new StringBuilder();
        int baseDeff = RtfHeaderParam(header, "deff", 0);

        var outBody = new StringBuilder();
        bool sepNeedsExtra = false;
        for (int p = 0; p < cells.Count; p++)
        {
            string pieceHeader = splits[p].Header;
            if (RtfHeaderParam(pieceHeader, "uc", 1) != baseUc) return null;
            var pieceFonts = ParseFontTableWithCharset(pieceHeader);
            var pieceColours = ParseColourEntries(pieceHeader);
            int pieceDeff = RtfHeaderParam(pieceHeader, "deff", 0);
            var toks = TokeniseRtf(splits[p].Body);
            var trimmed = TrimRtfTokens(toks, pieceFonts, pieceDeff, baseUc);
            if (trimmed == null) return null;
            int balance = 0;
            foreach (var t in trimmed)
            {
                if (t.Kind == RtfTokKind.Open) balance++;
                else if (t.Kind == RtfTokKind.Close && --balance < 0) return null;
            }
            if (balance != 0) return null;

            var fontMap = new Dictionary<int, int>();
            int MapFont(int idx)
            {
                if (p == 0) return idx;
                if (fontMap.TryGetValue(idx, out int hit)) return hit;
                if (!pieceFonts.TryGetValue(idx, out var fe)) return fontMap[idx] = idx;
                var key = (fe.Family.ToLowerInvariant(), fe.Charset);
                if (!fontIndex.TryGetValue(key, out int to))
                {
                    to = nextFont++;
                    fontIndex[key] = to;
                    newFonts.Append("{\\f").Append(to.ToString(CultureInfo.InvariantCulture))
                        .Append("\\fnil\\fcharset").Append(fe.Charset.ToString(CultureInfo.InvariantCulture))
                        .Append(' ').Append(fe.Family).Append(";}");
                }
                return fontMap[idx] = to;
            }
            int MapColour(int idx)
            {
                if (p == 0 || idx <= 0 || idx >= pieceColours.Count || pieceColours[idx] == null) return idx;
                int at = colourEntries.IndexOf(pieceColours[idx]);
                if (at < 0) { colourEntries.Add(pieceColours[idx]); at = colourEntries.Count - 1; }
                return at;
            }

            var sb = new StringBuilder();
            if (p > 0)
            {
                // One literal space between cells. After a bare control word (no delimiter of its
                // own) the first space is that word's delimiter, so a second one is needed.
                sb.Append(sepNeedsExtra ? "  " : " ").Append('{');
                int mapped = MapFont(pieceDeff);
                if (mapped != baseDeff)
                    sb.Append("\\f").Append(mapped.ToString(CultureInfo.InvariantCulture)).Append(' ');
            }
            RtfTok? lastEmitted = null;
            bool needDelim = false;
            foreach (var t in trimmed)
            {
                if (t.Kind == RtfTokKind.Word)
                {
                    if (p > 0 && RtfParagraphWords.Contains(t.Name))
                    {
                        if (lastEmitted is { Kind: RtfTokKind.Word, Delim: false })
                            needDelim = true;
                        continue;
                    }
                    needDelim = false;
                    if (t.HasParam && t.Name == "f")
                    {
                        sb.Append("\\f").Append(MapFont(t.Param).ToString(CultureInfo.InvariantCulture));
                        if (t.Delim) sb.Append(' ');
                        lastEmitted = t;
                        continue;
                    }
                    if (t.HasParam && RtfColourWords.Contains(t.Name))
                    {
                        sb.Append('\\').Append(t.Name).Append(MapColour(t.Param).ToString(CultureInfo.InvariantCulture));
                        if (t.Delim) sb.Append(' ');
                        lastEmitted = t;
                        continue;
                    }
                }
                else
                {
                    if (needDelim && t.Kind == RtfTokKind.Text)
                        sb.Append(' ');
                    needDelim = false;
                }
                sb.Append(t.Raw);
                lastEmitted = t;
            }
            if (p > 0)
            {
                sb.Append('}');
                lastEmitted = new RtfTok(RtfTokKind.Close, "", 0, false, false, "}");
            }
            sepNeedsExtra = lastEmitted is { Kind: RtfTokKind.Word, Delim: false };
            outBody.Append(sb);
        }

        if (newFonts.Length > 0) header = InsertIntoRtfGroup(header, "{\\fonttbl", newFonts.ToString());
        if (colourEntries.Count > baseColourCount || !hadColourTable)
        {
            var add = new StringBuilder();
            if (!hadColourTable) add.Append(" ;");
            for (int i = hadColourTable ? baseColourCount : 1; i < colourEntries.Count; i++)
                add.Append(colourEntries[i]).Append(';');
            if (hadColourTable || add.Length > 2)
                header = InsertIntoRtfGroup(header, "{\\colortbl", add.ToString());
        }
        return header + outBody + "\\par}";
    }

    public static double[] TableColWidths(ShapeElement t)
    {
        int cols = Math.Max(1, t.TCols);
        var w = new double[cols];
        double sum = 0;
        for (int i = 0; i < cols; i++)
        {
            w[i] = t.TColW != null && i < t.TColW.Count && t.TColW[i] > 4 ? t.TColW[i] : t.W / cols;
            sum += w[i];
        }
        if (sum > 1 && Math.Abs(sum - t.W) > 0.5)
        {
            double f = t.W / sum;
            for (int i = 0; i < cols; i++) w[i] *= f;
        }
        return w;
    }

    // Font single-line metrics (e.g. Lora ~1.28em, Segoe UI ~1.33em) multiplied by
    // BuildTextUi's 1.25x line spacing need ~1.60-1.66em so line 1 is never clipped.
    public const double CellLineHeightFactor = 1.65;
    public const double CellBoxPaddingHorizontal = 12.0;
    public const double CellBoxPaddingTop = 8.0;
    public const double CellBoxPaddingBottom = 10.0;
    public const double CellGridVerticalInset = 4.0;
    public const double DefaultCellVerticalPadding = CellBoxPaddingTop + CellBoxPaddingBottom + CellGridVerticalInset;

    /// <summary>Initial height for a newly created table row: one line of text
    /// at <paramref name="fontSize"/> (matching RichEdit's 1.25x line spacing)
    /// plus the cell's own vertical padding, with no fixed minimum floor.</summary>
    public static double NewRowHeight(double fontSize, double verticalPadding = DefaultCellVerticalPadding)
    {
        double fs = double.IsFinite(fontSize) && fontSize > 0 ? fontSize : 16.0;
        double pad = double.IsFinite(verticalPadding) && verticalPadding >= 0 ? verticalPadding : DefaultCellVerticalPadding;
        return fs * CellLineHeightFactor + pad;
    }

    /// <summary>Height of the cell's inner RichEditBox inside a row/span of
    /// height <paramref name="spanHeight"/>, with no fixed minimum floor.</summary>
    public static double CellBoxHeight(double spanHeight)
        => Math.Max(0.0, spanHeight - CellGridVerticalInset);

    /// <summary>Minimum height row <paramref name="targetRow"/> must keep so no
    /// cell covering it (single-row or multi-row merged) is ever shrunk below
    /// the height its text needs. Returns 0 when no cells cover the row.</summary>
    public static double MinRowHeightForCells(
        IReadOnlyList<double> rowHeights,
        int targetRow,
        IEnumerable<(int Row, int RowSpan, double RequiredHeight)> cells)
    {
        if (rowHeights == null || targetRow < 0 || targetRow >= rowHeights.Count || cells == null)
            return 0.0;
        double minH = 0.0;
        foreach (var (r0, rawSpan, reqH) in cells)
        {
            int span = Math.Clamp(Math.Max(1, rawSpan), 1, Math.Max(1, rowHeights.Count - Math.Clamp(r0, 0, rowHeights.Count - 1)));
            int start = Math.Clamp(r0, 0, rowHeights.Count - 1);
            if (targetRow < start || targetRow >= start + span) continue;
            if (!double.IsFinite(reqH) || reqH <= 0) continue;
            if (span == 1)
            {
                if (reqH > minH) minH = reqH;
            }
            else
            {
                double otherSum = 0.0;
                for (int i = start; i < start + span; i++)
                    if (i != targetRow) otherSum += rowHeights[i];
                double neededHere = Math.Max(0.0, reqH - otherSum);
                if (neededHere > minH) minH = neededHere;
            }
        }
        return minH;
    }

    /// <summary>Clamps a dragged or auto-fit row height to at least the height
    /// its text needs (never below <paramref name="minForText"/>), with no fixed
    /// minimum DIP floor.</summary>
    public static double ClampRowHeight(double desired, double minForText, double max = 4000.0)
    {
        double floor = double.IsFinite(minForText) && minForText > 0 ? minForText : 1.0;
        double ceil = Math.Max(max, floor);
        if (!double.IsFinite(desired)) return floor;
        return Math.Clamp(desired, floor, ceil);
    }

    /// <summary>Minimum total table height when scaling a table proportionally
    /// via its outer resize handles so no single-row or multi-row cell shrinks
    /// below the height its text needs.</summary>
    public static double MinTableHeightForProportionalResize(
        IReadOnlyList<double> currentRowHeights,
        IReadOnlyList<double> minRowHeights,
        IEnumerable<(int Row, int RowSpan, double RequiredHeight)>? cells = null)
    {
        if (currentRowHeights == null || minRowHeights == null || currentRowHeights.Count == 0)
            return 0.0;
        double sum = 0.0;
        double maxScale = 0.0;
        int n = Math.Min(currentRowHeights.Count, minRowHeights.Count);
        for (int i = 0; i < currentRowHeights.Count; i++) sum += currentRowHeights[i];
        if (sum <= 0) return 0.0;
        for (int i = 0; i < n; i++)
        {
            if (currentRowHeights[i] > 0 && minRowHeights[i] > 0)
            {
                double ratio = minRowHeights[i] / currentRowHeights[i];
                if (ratio > maxScale) maxScale = ratio;
            }
        }
        if (cells != null)
        {
            foreach (var (r0, rawSpan, reqH) in cells)
            {
                if (!double.IsFinite(reqH) || reqH <= 0) continue;
                int start = Math.Clamp(r0, 0, currentRowHeights.Count - 1);
                int span = Math.Clamp(Math.Max(1, rawSpan), 1, currentRowHeights.Count - start);
                double spanSum = 0.0;
                for (int k = start; k < start + span; k++) spanSum += currentRowHeights[k];
                if (spanSum > 0)
                {
                    double ratio = reqH / spanSum;
                    if (ratio > maxScale) maxScale = ratio;
                }
            }
        }
        return sum * maxScale;
    }

    /// <summary>Grows row heights after a layout change so no single-row or
    /// multi-row cell is shorter than its text (<c>RequiredHeight</c>). Rows
    /// only grow here; no row ever shrinks below its height in
    /// <paramref name="rowHeights"/>.</summary>
    public static bool GrowRowsToFitCells(
        IReadOnlyList<double> rowHeights,
        IEnumerable<(int Row, int RowSpan, double RequiredHeight)> cells,
        out double[] grownRowHeights)
    {
        if (rowHeights == null || rowHeights.Count == 0)
        {
            grownRowHeights = Array.Empty<double>();
            return false;
        }
        var h = new double[rowHeights.Count];
        for (int i = 0; i < rowHeights.Count; i++) h[i] = rowHeights[i];
        if (cells == null)
        {
            grownRowHeights = h;
            return false;
        }

        var spans = new List<(int Start, int Span, double Req)>();
        foreach (var (r0, rawSpan, reqH) in cells)
        {
            if (!double.IsFinite(reqH) || reqH <= 0) continue;
            int start = Math.Clamp(r0, 0, h.Length - 1);
            int span = Math.Clamp(Math.Max(1, rawSpan), 1, h.Length - start);
            if (span == 1)
            {
                if (reqH > h[start] + 0.5) h[start] = reqH;
            }
            else
            {
                spans.Add((start, span, reqH));
            }
        }
        foreach (var (start, span, reqH) in spans.OrderBy(s => s.Start + s.Span).ThenBy(s => s.Span))
        {
            double spanSum = 0.0;
            for (int k = start; k < start + span; k++) spanSum += h[k];
            if (reqH > spanSum + 0.5)
                h[start + span - 1] += reqH - spanSum;
        }

        bool grew = false;
        for (int i = 0; i < h.Length; i++)
        {
            if (h[i] - rowHeights[i] > 0.5) { grew = true; break; }
        }
        grownRowHeights = h;
        return grew;
    }

    /// <summary>True when a table cell holds text, a picture, or user-typed
    /// blank lines that row re-fitting must keep unclipped; false for a
    /// completely empty 1-line cell so empty rows with a compact user-set
    /// height are not inflated by unrelated column changes.</summary>
    public static bool CellHasContentForRowRefit(string? rtf, string? liveStoryPlain = null)
    {
        if (HasPicture(rtf)) return true;
        if (liveStoryPlain != null) return liveStoryPlain.Length > 1;
        if (string.IsNullOrEmpty(rtf)) return false;
        if (RtfToPlainText(rtf, out _, out _).Length > 0) return true;
        return CountRtfBodyLineBreaks(rtf) > 1;
    }

    private static int CountRtfBodyLineBreaks(string rtf)
    {
        if (!rtf.TrimStart().StartsWith("{\\rtf", StringComparison.Ordinal))
        {
            int nl = 0;
            foreach (char ch in rtf) if (ch == '\n') nl++;
            return nl + 1;
        }
        int breaks = 0;
        for (int i = 0; i < rtf.Length; i++)
        {
            char c = rtf[i];
            if (c == '{')
            {
                foreach (var head in new[] { "{\\fonttbl", "{\\colortbl", "{\\stylesheet", "{\\*", "{\\nonshppict", "{\\pict" })
                {
                    if (i + head.Length <= rtf.Length && rtf.AsSpan(i, head.Length).SequenceEqual(head))
                    {
                        int ge = RtfGroupEnd(rtf, i);
                        i = ge >= 0 ? ge : rtf.Length - 1;
                        break;
                    }
                }
                continue;
            }
            if (c == '\\' && i + 1 < rtf.Length)
            {
                char next = rtf[i + 1];
                if (!char.IsAsciiLetter(next)) { i++; continue; }
                int ws = i + 1, wi = ws;
                while (wi < rtf.Length && char.IsAsciiLetter(rtf[wi])) wi++;
                string word = rtf[ws..wi];
                if (word is "par" or "line") breaks++;
                i = wi - 1;
            }
        }
        return breaks;
    }

    /// <summary>Snaps every cell of <paramref name="table"/> onto its current
    /// column/row grid so cell positions and widths match <c>TColW</c>/<c>TRowH</c>.</summary>
    public static void SyncTableCellsToGrid(NotePage? page, ShapeElement? table)
    {
        if (page == null || table == null || table.Kind != ShapeKind.Table) return;
        var cw = TableColWidths(table);
        var rh = TableRowHeights(table);
        double[] px = new double[cw.Length + 1];
        for (int i = 0; i < cw.Length; i++) px[i + 1] = px[i] + cw[i];
        double[] py = new double[rh.Length + 1];
        for (int i = 0; i < rh.Length; i++) py[i + 1] = py[i] + rh[i];

        foreach (var t in page.Texts)
        {
            if (t.TableId != table.Id) continue;
            int c = Math.Clamp(t.TableCol, 0, cw.Length - 1);
            int r = Math.Clamp(t.TableRow, 0, rh.Length - 1);
            int colSpan = Math.Clamp(Math.Max(1, t.CellColSpan), 1, cw.Length - c);
            double widthSum = 0;
            for (int i = 0; i < colSpan; i++) widthSum += cw[c + i];
            t.X = table.X + px[c] + 6;
            t.Y = table.Y + py[r] + 2;
            t.Width = Math.Max(48, widthSum - 16);
        }
    }

    public static void SyncAllTablesToGrid(NotePage? page)
    {
        if (page == null) return;
        foreach (var s in page.Shapes)
            if (s.Kind == ShapeKind.Table)
                SyncTableCellsToGrid(page, s);
    }

    /// <summary>Returns the live tables on <paramref name="page"/> whose cell
    /// layout can be affected by undoing or redoing <paramref name="action"/>.</summary>
    public static List<ShapeElement> CollectLayoutAffectedTables(NotePage? page, IPageAction? action)
    {
        var result = new List<ShapeElement>();
        if (page == null || action == null) return result;
        void AddTable(ShapeElement? t)
        {
            if (t != null && t.Kind == ShapeKind.Table && page.Shapes.Contains(t) && !result.Contains(t))
                result.Add(t);
        }
        void AddByTableId(Guid? id)
        {
            if (id is Guid gid)
                AddTable(page.Shapes.FirstOrDefault(s => s.Id == gid && s.Kind == ShapeKind.Table));
        }
        void Walk(IPageAction? act)
        {
            switch (act)
            {
                case TableLayoutAction tla:
                    AddTable(tla.Table);
                    break;
                case TableGridAction tga:
                    AddTable(tga.Table);
                    break;
                case MoveResizeShapeAction mrsa:
                    AddTable(mrsa.Shape);
                    break;
                case ScaleMixedAction sma:
                    foreach (var sh in sma.Shapes) AddTable(sh);
                    break;
                case CellMergeAction cma:
                    AddByTableId(cma.Cell.TableId);
                    break;
                case CellSplitAction csa:
                    AddByTableId(csa.Cell.TableId);
                    break;
                case HeaderRowAction hra:
                    AddTable(hra.Table);
                    break;
                case CompositeAction ca:
                    foreach (var child in ca.Actions) Walk(child);
                    break;
            }
        }
        Walk(action);
        return result;
    }

    public static double[] TableRowHeights(ShapeElement t)
    {
        int rows = Math.Max(1, t.TRows);
        var h = new double[rows];
        double sum = 0;
        for (int i = 0; i < rows; i++)
        {
            h[i] = t.TRowH != null && i < t.TRowH.Count && t.TRowH[i] > 0 ? t.TRowH[i] : t.H / rows;
            sum += h[i];
        }
        if (sum > 1 && Math.Abs(sum - t.H) > 0.5)
        {
            double f = t.H / sum;
            for (int i = 0; i < rows; i++) h[i] *= f;
        }
        return h;
    }

    public static (double X, double Y, double Width, double Height) CellGeometry(
        ShapeElement table, int row, int col, int colSpan, int rowSpan)
    {
        var cw = TableColWidths(table);
        var rh = TableRowHeights(table);
        int c = Math.Clamp(col, 0, cw.Length - 1);
        int r = Math.Clamp(row, 0, rh.Length - 1);
        int cs = Math.Clamp(Math.Max(1, colSpan), 1, cw.Length - c);
        int rs = Math.Clamp(Math.Max(1, rowSpan), 1, rh.Length - r);
        double px = 0;
        for (int i = 0; i < c; i++) px += cw[i];
        double py = 0;
        for (int i = 0; i < r; i++) py += rh[i];
        double widthSum = 0;
        for (int i = 0; i < cs; i++) widthSum += cw[c + i];
        double heightSum = 0;
        for (int i = 0; i < rs; i++) heightSum += rh[r + i];
        return (table.X + px + 6, table.Y + py + 2, Math.Max(48, widthSum - 16), heightSum);
    }

    /// <summary>True when <paramref name="selectedCells"/> forms an exact full
    /// rectangle of at least two cells of <paramref name="table"/> with no gaps,
    /// overlaps, or unselected cells inside its bounding box.</summary>
    public static bool IsRectangularCellSelection(
        NotePage? page,
        ShapeElement? table,
        IReadOnlyList<TextElement>? selectedCells)
    {
        if (page == null || table == null || table.Kind != ShapeKind.Table || selectedCells == null)
            return false;

        var cells = selectedCells
            .Where(c => c != null && c.TableId == table.Id && page.Texts.Contains(c))
            .Distinct()
            .ToList();
        if (cells.Count <= 1) return false;

        int minRow = int.MaxValue, maxRow = int.MinValue;
        int minCol = int.MaxValue, maxCol = int.MinValue;
        foreach (var c in cells)
        {
            int r0 = c.TableRow;
            int c0 = c.TableCol;
            if (r0 < 0 || c0 < 0) return false;
            int r1 = r0 + Math.Max(1, c.CellRowSpan) - 1;
            int c1 = c0 + Math.Max(1, c.CellColSpan) - 1;
            if (r0 < minRow) minRow = r0;
            if (r1 > maxRow) maxRow = r1;
            if (c0 < minCol) minCol = c0;
            if (c1 > maxCol) maxCol = c1;
        }
        int rows = maxRow - minRow + 1;
        int cols = maxCol - minCol + 1;
        if (rows <= 0 || cols <= 0) return false;
        if (rows * cols > 100000) return false;

        var covered = new bool[rows, cols];
        int coveredSlots = 0;
        bool hasTopLeft = false;
        foreach (var c in cells)
        {
            if (c.TableRow == minRow && c.TableCol == minCol) hasTopLeft = true;
            int rs = Math.Max(1, c.CellRowSpan);
            int cs = Math.Max(1, c.CellColSpan);
            for (int r = c.TableRow; r < c.TableRow + rs; r++)
            {
                for (int k = c.TableCol; k < c.TableCol + cs; k++)
                {
                    int lr = r - minRow, lc = k - minCol;
                    if (lr < 0 || lr >= rows || lc < 0 || lc >= cols) return false;
                    if (covered[lr, lc]) return false;
                    covered[lr, lc] = true;
                    coveredSlots++;
                }
            }
        }
        return hasTopLeft && coveredSlots == rows * cols;
    }

    public static bool MergeCells(
        NotePage page,
        ShapeElement table,
        IReadOnlyList<TextElement> selectedCells,
        UndoRedoManager undo,
        string fontFamily = "Lora",
        Func<bool>? flushLiveTexts = null)
    {
        if (page == null || table == null || table.Locked || undo == null || selectedCells == null) return false;

        var initial = selectedCells
            .Where(c => c != null && c.TableId == table.Id && page.Texts.Contains(c))
            .Distinct()
            .ToList();
        if (!IsRectangularCellSelection(page, table, initial)) return false;

        int minRow = initial.Min(x => x.TableRow);
        int maxRow = initial.Max(x => x.TableRow + Math.Max(1, x.CellRowSpan) - 1);
        int minCol = initial.Min(x => x.TableCol);
        int maxCol = initial.Max(x => x.TableCol + Math.Max(1, x.CellColSpan) - 1);

        var cells = initial
            .OrderBy(c => c.TableRow)
            .ThenBy(c => c.TableCol)
            .ToList();
        var topLeft = cells.FirstOrDefault(x => x.TableRow == minRow && x.TableCol == minCol);
        if (topLeft == null) return false;

        if (flushLiveTexts != null && !flushLiveTexts()) return false;

        var hidden = cells.Where(x => x != topLeft).ToList();
        int fromColSpan = Math.Max(1, topLeft.CellColSpan);
        int fromRowSpan = Math.Max(1, topLeft.CellRowSpan);
        string fromRtf = topLeft.Rtf ?? "";
        double fromWidth = topLeft.Width;

        int toColSpan = maxCol - minCol + 1;
        int toRowSpan = maxRow - minRow + 1;
        string toRtf = BuildMergedRtf(cells, topLeft, fontFamily);
        double toWidth = CellGeometry(table, topLeft.TableRow, topLeft.TableCol, toColSpan, toRowSpan).Width;

        undo.Push(new CellMergeAction(
            topLeft, fromColSpan, fromRowSpan, toColSpan, toRowSpan,
            hidden, fromRtf, toRtf, fromWidth, toWidth, fontFamily), page);
        return true;
    }

    public static bool SplitCell(
        NotePage page,
        ShapeElement table,
        IReadOnlyList<TextElement> selectedCells,
        UndoRedoManager undo,
        Func<bool>? flushLiveTexts = null)
    {
        if (page == null || table == null || table.Locked || undo == null || selectedCells == null) return false;
        if (selectedCells.Count != 1) return false;
        var cell = selectedCells[0];
        if (cell == null || cell.TableId != table.Id) return false;
        if (cell.CellColSpan <= 1 && cell.CellRowSpan <= 1) return false;

        if (flushLiveTexts != null && !flushLiveTexts()) return false;

        int fromColSpan = Math.Max(1, cell.CellColSpan);
        int fromRowSpan = Math.Max(1, cell.CellRowSpan);
        double fromWidth = cell.Width;

        var createdCells = new List<TextElement>();
        for (int r = 0; r < fromRowSpan; r++)
        {
            for (int c = 0; c < fromColSpan; c++)
            {
                if (r == 0 && c == 0) continue;
                int row = cell.TableRow + r;
                int col = cell.TableCol + c;
                var (cx, cy, cw, _) = CellGeometry(table, row, col, 1, 1);
                createdCells.Add(new TextElement
                {
                    TableId = table.Id,
                    TableRow = row,
                    TableCol = col,
                    CellColSpan = 1,
                    CellRowSpan = 1,
                    X = cx,
                    Y = cy,
                    Width = cw,
                    LayerKey = table.LayerKey,
                    Rtf = ""
                });
            }
        }

        double toWidth = CellGeometry(table, cell.TableRow, cell.TableCol, 1, 1).Width;
        undo.Push(new CellSplitAction(cell, fromColSpan, fromRowSpan, createdCells, fromWidth, toWidth), page);
        return true;
    }

    public static bool ToggleHeaderRow(
        NotePage page,
        ShapeElement table,
        UndoRedoManager undo,
        Func<bool>? flushLiveTexts = null)
    {
        if (page == null || table == null || undo == null || table.Kind != ShapeKind.Table) return false;
        if (flushLiveTexts != null && !flushLiveTexts()) return false;
        undo.Push(new HeaderRowAction(table, table.HeaderRow, !table.HeaderRow), page);
        return true;
    }

    /// <summary>Gives the selected cells a fill. The live boxes are flushed into
    /// their models FIRST (before the selection is resolved and before the action
    /// is pushed), so a word typed a moment ago is stored before the action that
    /// can rebuild the text layer around it. Stops without mutating or pushing if
    /// the guarded flush returns false. Flushes even when nothing is selected, as
    /// the editor always did. Returns whether an action was pushed.</summary>
    public static bool SetSelectedCellsFill(
        Func<bool> flushLiveTexts,
        Func<IReadOnlyList<TextElement>> resolveSelected,
        string? fillHex,
        Action<IPageAction> push)
    {
        if (!flushLiveTexts()) return false;
        var selected = resolveSelected();
        if (selected.Count == 0) return false;
        var actions = new List<IPageAction>();
        foreach (var cell in selected)
            actions.Add(new CellStyleAction(cell, cell.FillColor, fillHex, cell.BorderColor, cell.BorderColor, cell.BorderWidth, cell.BorderWidth));
        push(new CompositeAction(actions, "Change cell fill"));
        return true;
    }

    /// <summary>Border twin of <see cref="SetSelectedCellsFill"/>, same order.</summary>
    public static bool SetSelectedCellsBorder(
        Func<bool> flushLiveTexts,
        Func<IReadOnlyList<TextElement>> resolveSelected,
        string? borderHex,
        float? borderWidth,
        Action<IPageAction> push)
    {
        if (!flushLiveTexts()) return false;
        var selected = resolveSelected();
        if (selected.Count == 0) return false;
        var actions = new List<IPageAction>();
        foreach (var cell in selected)
            actions.Add(new CellStyleAction(cell, cell.FillColor, cell.FillColor, cell.BorderColor, borderHex, cell.BorderWidth, borderWidth));
        push(new CompositeAction(actions, "Change cell border"));
        return true;
    }

    /// <summary>The flush that runs before Undo and before Redo: an action that
    /// writes RTF into the models (a table action, a text recolour) disarms the live
    /// boxes, every other action takes the ordinary guarded flush so in-progress
    /// typing survives the rebuild.
    /// Returns false when the guarded flush refused so the caller stops.</summary>
    public static bool FlushBeforeUndoRedo(IPageAction? action, Func<bool> flushAndDisarm, Func<bool> flush)
        => ShouldDisarmBeforeUndoRedo(action) ? flushAndDisarm() : flush();

    /// <summary>True only for actions whose Undo or Redo writes RTF into the models:
    /// table actions that mutate or replace cell models
    /// (<see cref="CellMergeAction"/>, <see cref="CellSplitAction"/>,
    /// <see cref="HeaderRowAction"/>, <see cref="ClearTableCellsAction"/>),
    /// <see cref="RecolourTextsAction"/>, or a <see cref="CompositeAction"/>
    /// containing one. Every other action (such as <see cref="AddTextAction"/>) must
    /// use ordinary <c>FlushTexts()</c> so <c>RebuildTextLayer()</c> preserves
    /// in-progress typing made after the action.
    ///
    /// <para>78.2: a recolour was not here, so the rebuild after its undo flushed the
    /// still recoloured boxes over the RTF the undo had just put back, and the old
    /// colour never returned. It could not simply be added while its Undo restored the
    /// captured RTF whole, because that lost words typed since; it can now, because
    /// <see cref="RecolourTextsAction.Undo"/> keeps them.</para></summary>
    public static bool ShouldDisarmBeforeUndoRedo(IPageAction? action)
        => action is CellMergeAction or CellSplitAction or HeaderRowAction or ClearTableCellsAction or RecolourTextsAction
           || (action is CompositeAction ca && ca.Actions.Any(ShouldDisarmBeforeUndoRedo));

    /// <summary>True when <paramref name="texts"/> includes at least one table
    /// cell whose owning table is NOT itself in <paramref name="shapes"/> (so
    /// Delete/Cut clears those cells' contents instead of removing them).</summary>
    public static bool HasSurvivingTableCells(
        IReadOnlyList<ShapeElement>? shapes,
        IReadOnlyList<TextElement>? texts)
        => CutTarget.HasSurvivingTableCells(shapes, texts);

    /// <summary>Builds the undoable action for Delete or Cut of a multi-selection:
    /// selected cells of any surviving table have their RTF contents cleared
    /// (<see cref="ClearTableCellsAction"/>) so they stay typable at once, while
    /// strokes, shapes (including whole selected tables and their cells), and free
    /// text boxes are removed (<see cref="RemoveMixedAction"/>).</summary>
    public static IPageAction BuildDeleteOrClearSelectionAction(
        IReadOnlyList<PenStroke> strokes,
        IReadOnlyList<ShapeElement> shapes,
        IReadOnlyList<TextElement> texts)
        => CutTarget.BuildDeleteOrClearSelectionAction(strokes, shapes, texts);

    /// <summary>Decides whether keyboard input belongs to a focused text control
    /// (never firing canvas Delete/Cut/Copy/Undo/Redo shortcuts) from real
    /// keyboard focus, not only from <c>ActiveTextBox</c>.</summary>
    public static bool IsUserTypingInTextBox(
        bool activeTextBoxFocused,
        bool anyLiveTextBoxFocused,
        bool otherTextInputFocused)
        => activeTextBoxFocused || anyLiveTextBoxFocused || otherTextInputFocused;

    /// <summary>True when <paramref name="candidate"/> is painted above
    /// <paramref name="target"/> under <paramref name="plan"/> (higher drawn
    /// layer, or same layer and later index in <c>page.Shapes</c>).</summary>
    public static bool IsShapeAbove(
        NotePage? page,
        DrawPlan? plan,
        ShapeElement? candidate,
        ShapeElement? target)
    {
        if (page == null || plan == null || candidate == null || target == null || ReferenceEquals(candidate, target))
            return false;
        int stepCand = plan.StepOf(DrawStepKind.Shapes, candidate.LayerKey);
        int stepTarget = plan.StepOf(DrawStepKind.Shapes, target.LayerKey);
        int idxCand = page.Shapes.IndexOf(candidate);
        int idxTarget = page.Shapes.IndexOf(target);
        if (idxCand < 0 || idxTarget < 0) return false;
        return DrawPlan.IsAbove(stepCand, idxCand, stepTarget, idxTarget);
    }

    /// <summary>Resolves the selected cells belonging to <paramref name="table"/>,
    /// prioritizing multi-cell selection (<paramref name="selectedTexts"/>) over
    /// the currently focused text element (<paramref name="activeText"/>).</summary>
    public static List<TextElement> ResolveSelectedTableCells(
        ShapeElement? table,
        IEnumerable<TextElement>? selectedTexts,
        TextElement? activeText = null)
    {
        var list = new List<TextElement>();
        if (table == null) return list;
        if (selectedTexts != null)
        {
            foreach (var t in selectedTexts)
            {
                if (t != null && t.TableId == table.Id)
                    list.Add(t);
            }
        }
        if (list.Count == 0 && activeText != null && activeText.TableId == table.Id)
        {
            list.Add(activeText);
        }
        return list;
    }

    /// <summary>Clears stale multi-text selection (<paramref name="selectedTexts"/>)
    /// when keyboard focus moves to a <see cref="TextElement"/> outside that
    /// selection, without clearing stroke or shape selections.</summary>
    public static bool ClearStaleTextSelectionOnFocus(
        ICollection<TextElement>? selectedTexts,
        TextElement? focusedText)
    {
        if (selectedTexts == null || focusedText == null) return false;
        if (selectedTexts.Count > 0 && !selectedTexts.Contains(focusedText))
        {
            selectedTexts.Clear();
            return true;
        }
        return false;
    }

    /// <summary>Selects all cells in <paramref name="row"/> of <paramref name="table"/>
    /// into <paramref name="selectedTexts"/> and invokes <paramref name="clearActiveText"/>.</summary>
    public static void SelectTableRowCells(
        NotePage? page,
        ShapeElement? table,
        int row,
        ICollection<TextElement>? selectedTexts,
        Action? clearActiveText = null)
    {
        if (page == null || table == null || selectedTexts == null) return;
        selectedTexts.Clear();
        clearActiveText?.Invoke();
        foreach (var t in page.Texts)
        {
            if (t != null && t.TableId == table.Id && t.TableRow == row)
                selectedTexts.Add(t);
        }
    }

    /// <summary>Selects all cells in <paramref name="col"/> of <paramref name="table"/>
    /// into <paramref name="selectedTexts"/> and invokes <paramref name="clearActiveText"/>.</summary>
    public static void SelectTableColumnCells(
        NotePage? page,
        ShapeElement? table,
        int col,
        ICollection<TextElement>? selectedTexts,
        Action? clearActiveText = null)
    {
        if (page == null || table == null || selectedTexts == null) return;
        selectedTexts.Clear();
        clearActiveText?.Invoke();
        foreach (var t in page.Texts)
        {
            if (t != null && t.TableId == table.Id && t.TableCol == col)
                selectedTexts.Add(t);
        }
    }

    /// <summary>Heals duplicate cell/text IDs on a loaded page (such as duplicate
    /// cells persisted by the pre-fix split bug): removes exact duplicate table-slot
    /// entries sharing an ID and assigns fresh GUIDs to any remaining duplicate IDs.</summary>
    public static int HealDuplicateTextIds(NotePage? page)
    {
        if (page?.Texts == null) return 0;
        int healed = 0;
        var seenIds = new HashSet<Guid>();
        var seenTableSlots = new HashSet<(Guid TableId, int Row, int Col)>();
        for (int i = 0; i < page.Texts.Count; i++)
        {
            var t = page.Texts[i];
            if (t == null) continue;
            bool dupId = !seenIds.Add(t.Id);
            if (t.TableId is Guid tid)
            {
                bool dupSlot = !seenTableSlots.Add((tid, t.TableRow, t.TableCol));
                if (dupId && dupSlot)
                {
                    page.Texts.RemoveAt(i);
                    i--;
                    healed++;
                    continue;
                }
            }
            if (dupId)
            {
                t.Id = Guid.NewGuid();
                seenIds.Add(t.Id);
                healed++;
            }
        }
        return healed;
    }

    public static bool IsHeaderCell(ShapeElement? table, TextElement? cell)
        => table != null && cell != null &&
           table.Kind == ShapeKind.Table &&
           table.HeaderRow &&
           cell.TableId == table.Id &&
           cell.TableRow == 0;

    public static bool IsHeaderCell(NotePage? page, TextElement? cell)
    {
        if (page == null || cell?.TableId == null || cell.TableRow != 0) return false;
        var table = page.Shapes.FirstOrDefault(s => s.Id == cell.TableId && s.Kind == ShapeKind.Table);
        return IsHeaderCell(table, cell);
    }

    public static bool HasBoldRuns(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf)) return false;
        foreach (var line in RtfRunParser.Parse(rtf, 16f, "Lora"))
            foreach (var run in line)
                if (run.Bold) return true;
        return false;
    }

    public static void ApplyHeaderBold(List<List<PdfVectorTextRun>>? lines, bool isHeaderCell)
    {
        if (!isHeaderCell || lines == null) return;
        for (int li = 0; li < lines.Count; li++)
        {
            var line = lines[li];
            for (int ri = 0; ri < line.Count; ri++)
            {
                var r = line[ri];
                if (!r.Bold)
                    line[ri] = r with { Bold = true };
            }
        }
    }

    public static List<List<PdfVectorTextRun>> ParseCellRuns(
        NotePage? page, TextElement cell, float defaultSize = 16f, string defaultFont = "Lora")
    {
        var lines = RtfRunParser.Parse(cell.Rtf, defaultSize, defaultFont);
        RtfRunParser.ResolveChosenColours(lines, cell.TextColor is { Length: > 0 });
        ApplyHeaderBold(lines, IsHeaderCell(page, cell));
        return lines;
    }

    public static (double X, double Y) ToTableLocal(ShapeElement table, double worldX, double worldY)
    {
        if (Math.Abs(table.Rotation) < 0.001) return (worldX, worldY);
        double cx = Math.Min(table.X, table.X + table.W) + Math.Abs(table.W) / 2.0;
        double cy = Math.Min(table.Y, table.Y + table.H) + Math.Abs(table.H) / 2.0;
        double rad = -table.Rotation * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double dx = worldX - cx, dy = worldY - cy;
        return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }

    /// <summary>Grid cell (Row, Col) containing world point (worldX, worldY),
    /// rotation-aware. When <paramref name="clampToGrid"/> is true, points
    /// outside the table clamp to the nearest edge cell (used while dragging a
    /// cell-range selection).</summary>
    public static (int Row, int Col)? TableCellAt(
        ShapeElement? table, double worldX, double worldY, bool clampToGrid = false)
    {
        if (table == null || table.Kind != ShapeKind.Table) return null;
        var (localX, localY) = ToTableLocal(table, worldX, worldY);
        double lx = localX - table.X, ly = localY - table.Y;
        if (!clampToGrid && (lx < 0 || ly < 0 || lx > table.W || ly > table.H)) return null;
        lx = Math.Clamp(lx, 0, table.W);
        ly = Math.Clamp(ly, 0, table.H);
        var cw = TableColWidths(table);
        var rh = TableRowHeights(table);
        int col = 0, row = 0;
        double acc = 0;
        for (int i = 0; i < cw.Length; i++) { acc += cw[i]; if (lx <= acc) { col = i; break; } col = i; }
        acc = 0;
        for (int i = 0; i < rh.Length; i++) { acc += rh[i]; if (ly <= acc) { row = i; break; } row = i; }
        return (row, col);
    }

    /// <summary>Full grid rectangle of a cell in table-local coordinates.</summary>
    public static (double X, double Y, double Width, double Height) CellRectLocal(
        ShapeElement table, int row, int col, int colSpan, int rowSpan)
    {
        var cw = TableColWidths(table);
        var rh = TableRowHeights(table);
        int c = Math.Clamp(col, 0, cw.Length - 1);
        int r = Math.Clamp(row, 0, rh.Length - 1);
        int cs = Math.Clamp(Math.Max(1, colSpan), 1, cw.Length - c);
        int rs = Math.Clamp(Math.Max(1, rowSpan), 1, rh.Length - r);
        double px = 0;
        for (int i = 0; i < c; i++) px += cw[i];
        double py = 0;
        for (int i = 0; i < r; i++) py += rh[i];
        double widthSum = 0;
        for (int i = 0; i < cs; i++) widthSum += cw[c + i];
        double heightSum = 0;
        for (int i = 0; i < rs; i++) heightSum += rh[r + i];
        return (table.X + px, table.Y + py, widthSum, heightSum);
    }

    /// <summary>Returns the cell covering grid slot (row, col), including merged spans.</summary>
    public static TextElement? CellCovering(NotePage? page, ShapeElement? table, int row, int col)
    {
        if (page == null || table == null || table.Kind != ShapeKind.Table) return null;
        foreach (var t in page.Texts)
        {
            if (t == null || t.TableId != table.Id) continue;
            int r0 = t.TableRow;
            int r1 = r0 + Math.Max(1, t.CellRowSpan) - 1;
            int c0 = t.TableCol;
            int c1 = c0 + Math.Max(1, t.CellColSpan) - 1;
            if (row >= r0 && row <= r1 && col >= c0 && col <= c1)
                return t;
        }
        return null;
    }

    /// <summary>Selects all cells in the rectangular closure spanning
    /// (r0, c0)..(r1, c1) of <paramref name="table"/> (expanding across any
    /// overlapping merged cells to match <see cref="MergeCells"/>).</summary>
    public static void SelectTableCellRange(
        NotePage? page,
        ShapeElement? table,
        int r0, int c0, int r1, int c1,
        ICollection<TextElement>? selectedTexts,
        Action? clearActiveText = null)
    {
        if (page == null || table == null || table.Kind != ShapeKind.Table || selectedTexts == null) return;
        int minRow = Math.Min(r0, r1), maxRow = Math.Max(r0, r1);
        int minCol = Math.Min(c0, c1), maxCol = Math.Max(c0, c1);

        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var t in page.Texts)
            {
                if (t == null || t.TableId != table.Id) continue;
                int tr0 = t.TableRow;
                int tr1 = tr0 + Math.Max(1, t.CellRowSpan) - 1;
                int tc0 = t.TableCol;
                int tc1 = tc0 + Math.Max(1, t.CellColSpan) - 1;
                if (tr0 <= maxRow && tr1 >= minRow && tc0 <= maxCol && tc1 >= minCol)
                {
                    if (tr0 < minRow) { minRow = tr0; grew = true; }
                    if (tr1 > maxRow) { maxRow = tr1; grew = true; }
                    if (tc0 < minCol) { minCol = tc0; grew = true; }
                    if (tc1 > maxCol) { maxCol = tc1; grew = true; }
                }
            }
        }

        selectedTexts.Clear();
        clearActiveText?.Invoke();
        foreach (var t in page.Texts
            .Where(t => t != null && t.TableId == table.Id &&
                        t.TableRow >= minRow && t.TableRow <= maxRow &&
                        t.TableCol >= minCol && t.TableCol <= maxCol)
            .OrderBy(t => t.TableRow)
            .ThenBy(t => t.TableCol))
        {
            selectedTexts.Add(t);
        }
    }

    /// <summary>Ctrl-click toggle of a single cell in <paramref name="selectedTexts"/>.
    /// Drops any previously selected items that do not belong to <paramref name="table"/>.</summary>
    public static void ToggleTableCellSelection(
        ShapeElement? table,
        TextElement? cell,
        ICollection<TextElement>? selectedTexts,
        Action? clearActiveText = null)
    {
        if (table == null || cell == null || cell.TableId != table.Id || selectedTexts == null) return;
        var keep = selectedTexts.Where(t => t != null && t.TableId == table.Id).ToList();
        selectedTexts.Clear();
        bool existed = false;
        foreach (var t in keep)
        {
            if (ReferenceEquals(t, cell)) { existed = true; continue; }
            selectedTexts.Add(t);
        }
        if (!existed) selectedTexts.Add(cell);
        clearActiveText?.Invoke();
    }

    /// <summary>True when world point (worldX, worldY) lies inside the full grid
    /// rectangle of any selected table cell in <paramref name="selectedTexts"/>.</summary>
    public static bool IsPointInSelectedCells(
        NotePage? page,
        IReadOnlyList<TextElement>? selectedTexts,
        double worldX,
        double worldY)
    {
        if (page == null || selectedTexts == null || selectedTexts.Count == 0) return false;
        foreach (var t in selectedTexts)
        {
            if (t?.TableId is not Guid tid) continue;
            var table = page.Shapes.FirstOrDefault(s => s.Id == tid && s.Kind == ShapeKind.Table);
            if (table == null) continue;
            var (lx, ly) = ToTableLocal(table, worldX, worldY);
            var (rx, ry, rw, rh) = CellRectLocal(table, t.TableRow, t.TableCol,
                Math.Max(1, t.CellColSpan), Math.Max(1, t.CellRowSpan));
            if (lx >= rx && lx <= rx + rw && ly >= ry && ly <= ry + rh)
                return true;
        }
        return false;
    }

    /// <summary>Resolves which table should populate the canvas context menu.
    /// Multi-cell selection in <paramref name="selectedTexts"/> takes priority
    /// even when <paramref name="activeShape"/> is null, so right-clicking a
    /// multi-cell selection always opens the table cell menu with Merge enabled.</summary>
    public static ShapeElement? ResolveContextMenuTable(
        NotePage? page,
        ShapeElement? activeShape,
        IReadOnlyList<TextElement>? selectedTexts,
        IReadOnlyList<ShapeElement>? selectedShapes,
        TextElement? activeText = null)
    {
        if (page != null && selectedTexts != null)
        {
            Guid? cellTableId = null;
            bool mixedTables = false;
            foreach (var t in selectedTexts)
            {
                if (t?.TableId is not Guid tid) continue;
                if (cellTableId == null) cellTableId = tid;
                else if (cellTableId.Value != tid) { mixedTables = true; break; }
            }
            if (cellTableId is Guid id && !mixedTables)
            {
                var found = page.Shapes.FirstOrDefault(s => s.Id == id && s.Kind == ShapeKind.Table);
                if (found != null) return found;
            }
        }
        if (activeShape is { Kind: ShapeKind.Table }) return activeShape;
        if (selectedShapes != null)
        {
            ShapeElement? single = null;
            foreach (var sh in selectedShapes)
            {
                if (sh?.Kind != ShapeKind.Table) continue;
                if (single == null) single = sh;
                else { single = null; break; }
            }
            if (single != null) return single;
        }
        if (page != null && activeText?.TableId is Guid atid)
            return page.Shapes.FirstOrDefault(s => s.Id == atid && s.Kind == ShapeKind.Table);
        return null;
    }

    /// <summary>Owner ruling 2026-11-29: padlocks apply to the WHOLE TABLE ONLY;
    /// single cells never get their own padlock. Maps any table cells in
    /// <paramref name="texts"/> onto their owning table in <c>Shapes</c> and
    /// leaves only free text boxes in <c>Texts</c>.</summary>
    public static (List<PenStroke> Strokes, List<ShapeElement> Shapes, List<TextElement> Texts) ResolveLockTargets(
        NotePage? page,
        IReadOnlyList<PenStroke> strokes,
        IReadOnlyList<ShapeElement> shapes,
        IReadOnlyList<TextElement> texts)
    {
        var outStrokes = strokes?.ToList() ?? new List<PenStroke>();
        var outShapes = shapes?.ToList() ?? new List<ShapeElement>();
        var outTexts = new List<TextElement>();
        if (texts != null)
        {
            foreach (var t in texts)
            {
                if (t == null) continue;
                if (t.TableId is Guid tid)
                {
                    var table = page?.Shapes.FirstOrDefault(s => s.Id == tid && s.Kind == ShapeKind.Table);
                    if (table != null && !outShapes.Contains(table))
                        outShapes.Add(table);
                }
                else
                {
                    outTexts.Add(t);
                }
            }
        }
        return (outStrokes, outShapes, outTexts);
    }
}
