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

        int depth = 0, end = -1;
        for (int i = at; i < rtf.Length; i++)
        {
            if (rtf[i] == '\\' && i + 1 < rtf.Length && (rtf[i + 1] is '{' or '}' or '\\'))
            {
                i++;
                continue;
            }
            if (rtf[i] == '{') depth++;
            else if (rtf[i] == '}' && --depth == 0) { end = i; break; }
        }
        if (end < 0) return map;

        foreach (Match m in Regex.Matches(rtf[at..end], @"\\f(\d+)([^;]*?)\s([^;\\{}]+);"))
        {
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                continue;
            int charset = 0;
            var csMatch = Regex.Match(m.Groups[2].Value, @"\\fcharset(\d+)");
            if (csMatch.Success)
                int.TryParse(csMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out charset);
            map[idx] = (m.Groups[3].Value.Trim(), charset);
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
    {
        fontSize = 16f;
        fontFamily = "Lora";
        if (string.IsNullOrEmpty(rtf)) return "";
        if (!rtf.StartsWith(@"{\rtf", StringComparison.Ordinal))
            return rtf.Replace("\0", "").Trim('\r', '\n');

        var fonts = ParseFontTableWithCharset(rtf);
        int defaultFontIdx = 0;
        var deffMatch = Regex.Match(rtf, @"\\deff(\d+)");
        if (deffMatch.Success)
            int.TryParse(deffMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out defaultFontIdx);

        int currentFontIdx = defaultFontIdx;
        var fontStack = new Stack<int>();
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
                bool skippedHeader = false;
                foreach (var head in new[] { "{\\fonttbl", "{\\colortbl", "{\\stylesheet", "{\\*" })
                {
                    if (i + head.Length <= rtf.Length && rtf.AsSpan(i, head.Length).SequenceEqual(head))
                    {
                        int depth = 0;
                        for (; i < rtf.Length; i++)
                        {
                            if (rtf[i] == '\\' && i + 1 < rtf.Length && (rtf[i + 1] is '{' or '}' or '\\'))
                            {
                                i++;
                                continue;
                            }
                            if (rtf[i] == '{') depth++;
                            else if (rtf[i] == '}' && --depth == 0) break;
                        }
                        skippedHeader = true;
                        break;
                    }
                }
                if (!skippedHeader)
                    fontStack.Push(currentFontIdx);
                continue;
            }
            if (c == '}')
            {
                FlushPendingBytes();
                if (fontStack.Count > 0)
                    currentFontIdx = fontStack.Pop();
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
                    case "u" when int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int uc):
                        RecordActiveBodyFont();
                        sb.Append(uc < 0 ? (char)(uc + 65536) : (char)uc);
                        if (i + 1 < rtf.Length)
                        {
                            if (i + 4 < rtf.Length && rtf[i + 1] == '\\' && rtf[i + 2] == '\'')
                                i += 4;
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
        var nonEmpty = new List<(TextElement Cell, string Plain, float FontSize, string FontFamily)>();
        foreach (var c in ordered)
        {
            bool hasFontTbl = !string.IsNullOrEmpty(c.Rtf) && c.Rtf.Contains("{\\fonttbl", StringComparison.Ordinal);
            string plain = RtfToPlainText(c.Rtf, out float cellFs, out string cellFont).Trim();
            if (!string.IsNullOrWhiteSpace(plain))
                nonEmpty.Add((c, plain, cellFs, hasFontTbl ? cellFont : fontFamily));
        }
        if (nonEmpty.Count > 1)
        {
            string joined = string.Join(" ", nonEmpty.Select(p => p.Plain));
            string chosenFont = string.IsNullOrWhiteSpace(nonEmpty[0].FontFamily) ? fontFamily : nonEmpty[0].FontFamily;
            return PlainTextToRtf(joined, chosenFont, nonEmpty[0].FontSize);
        }
        if (nonEmpty.Count == 1)
            return nonEmpty[0].Cell.Rtf ?? "";
        return topLeft.Rtf ?? "";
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

    public static double[] TableRowHeights(ShapeElement t)
    {
        int rows = Math.Max(1, t.TRows);
        var h = new double[rows];
        double sum = 0;
        for (int i = 0; i < rows; i++)
        {
            h[i] = t.TRowH != null && i < t.TRowH.Count && t.TRowH[i] > 4 ? t.TRowH[i] : t.H / rows;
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

    public static bool MergeCells(
        NotePage page,
        ShapeElement table,
        IReadOnlyList<TextElement> selectedCells,
        UndoRedoManager undo,
        string fontFamily = "Lora",
        Action? flushLiveTexts = null)
    {
        if (page == null || table == null || undo == null || selectedCells == null) return false;

        var initial = selectedCells
            .Where(c => c != null && c.TableId == table.Id)
            .Distinct()
            .ToList();
        if (initial.Count <= 1) return false;

        int minRow = initial.Min(x => x.TableRow);
        int maxRow = initial.Max(x => x.TableRow + Math.Max(1, x.CellRowSpan) - 1);
        int minCol = initial.Min(x => x.TableCol);
        int maxCol = initial.Max(x => x.TableCol + Math.Max(1, x.CellColSpan) - 1);

        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var t in page.Texts)
            {
                if (t == null || t.TableId != table.Id) continue;
                int r0 = t.TableRow;
                int r1 = r0 + Math.Max(1, t.CellRowSpan) - 1;
                int c0 = t.TableCol;
                int c1 = c0 + Math.Max(1, t.CellColSpan) - 1;
                if (r0 <= maxRow && r1 >= minRow && c0 <= maxCol && c1 >= minCol)
                {
                    if (r0 < minRow) { minRow = r0; grew = true; }
                    if (r1 > maxRow) { maxRow = r1; grew = true; }
                    if (c0 < minCol) { minCol = c0; grew = true; }
                    if (c1 > maxCol) { maxCol = c1; grew = true; }
                }
            }
        }

        var cells = page.Texts
            .Where(t => t != null && t.TableId == table.Id &&
                        t.TableRow >= minRow && t.TableRow <= maxRow &&
                        t.TableCol >= minCol && t.TableCol <= maxCol)
            .Concat(initial)
            .Distinct()
            .OrderBy(c => c.TableRow)
            .ThenBy(c => c.TableCol)
            .ToList();
        if (cells.Count <= 1) return false;

        var topLeft = cells.FirstOrDefault(x => x.TableRow == minRow && x.TableCol == minCol);
        if (topLeft == null) return false;

        flushLiveTexts?.Invoke();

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
            hidden, fromRtf, toRtf, fromWidth, toWidth), page);
        return true;
    }

    public static bool SplitCell(
        NotePage page,
        ShapeElement table,
        IReadOnlyList<TextElement> selectedCells,
        UndoRedoManager undo,
        Action? flushLiveTexts = null)
    {
        if (page == null || table == null || undo == null || selectedCells == null) return false;
        if (selectedCells.Count != 1) return false;
        var cell = selectedCells[0];
        if (cell == null || cell.TableId != table.Id) return false;
        if (cell.CellColSpan <= 1 && cell.CellRowSpan <= 1) return false;

        flushLiveTexts?.Invoke();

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
        Action? flushLiveTexts = null)
    {
        if (page == null || table == null || undo == null || table.Kind != ShapeKind.Table) return false;
        flushLiveTexts?.Invoke();
        undo.Push(new HeaderRowAction(table, table.HeaderRow, !table.HeaderRow), page);
        return true;
    }

    /// <summary>True only for table actions that mutate or replace cell models
    /// (<see cref="CellMergeAction"/>, <see cref="CellSplitAction"/>,
    /// <see cref="HeaderRowAction"/>). Non-table actions (such as
    /// <see cref="RecolourTextsAction"/> or <see cref="AddTextAction"/>) must
    /// use ordinary <c>FlushTexts()</c> so <c>RebuildTextLayer()</c> preserves
    /// in-progress typing made after the action.</summary>
    public static bool ShouldDisarmBeforeUndoRedo(IPageAction? action)
        => action is CellMergeAction or CellSplitAction or HeaderRowAction;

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
}
