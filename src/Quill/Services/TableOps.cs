using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Quill.Models;

namespace Quill.Services;

/// <summary>Pure table cell operations, RTF plain-text extraction, RTF escaping,
/// and header-row bold resolution shared by the canvas, live editor, exporters,
/// and headless verification harnesses.</summary>
public static class TableOps
{
    public static string RtfToPlainText(string? rtf)
        => RtfToPlainText(rtf, out _, out _);

    /// <summary>Extracts plain text from RTF with <c>\par</c> and <c>\line</c>
    /// mapped to <c>'\n'</c>, skipping <c>{\fonttbl</c>, <c>{\colortbl</c>,
    /// <c>{\stylesheet</c>, and <c>{\*</c> groups, decoding <c>\{</c>, <c>\}</c>,
    /// <c>\\</c>, <c>\'xx</c>, and <c>\uN?</c>, and ignoring NUL (<c>'\0'</c>).</summary>
    public static string RtfToPlainText(string? rtf, out float fontSize, out string fontFamily)
    {
        fontSize = 16f;
        fontFamily = "Lora";
        if (string.IsNullOrEmpty(rtf)) return "";
        if (!rtf.StartsWith(@"{\rtf", StringComparison.Ordinal))
            return rtf.Replace("\0", "").Trim('\r', '\n');

        int tblIdx = rtf.IndexOf("{\\fonttbl", StringComparison.Ordinal);
        if (tblIdx >= 0)
        {
            int depth = 0;
            int endTbl = -1;
            for (int k = tblIdx; k < rtf.Length; k++)
            {
                if (rtf[k] == '\\' && k + 1 < rtf.Length && (rtf[k + 1] is '{' or '}' or '\\'))
                {
                    k++;
                    continue;
                }
                if (rtf[k] == '{') depth++;
                else if (rtf[k] == '}' && --depth == 0) { endTbl = k; break; }
            }
            if (endTbl > tblIdx)
            {
                string tbl = rtf[tblIdx..endTbl];
                int sem = tbl.IndexOf(';');
                if (sem > 0)
                {
                    int bs = tbl.LastIndexOf('\\', sem - 1);
                    int brClose = tbl.LastIndexOf('}', sem - 1);
                    int start = 0;
                    if (brClose > bs)
                    {
                        start = brClose + 1;
                    }
                    else if (bs >= 0)
                    {
                        int p = bs + 1;
                        while (p < sem && char.IsLetter(tbl[p])) p++;
                        while (p < sem && (tbl[p] == '-' || char.IsDigit(tbl[p]))) p++;
                        if (p < sem && tbl[p] == ' ') p++;
                        start = p;
                    }
                    else
                    {
                        int brOpen = tbl.LastIndexOf('{', sem - 1);
                        if (brOpen >= 0) start = brOpen + 1;
                    }
                    string foundFont = tbl[start..sem].Trim();
                    if (!string.IsNullOrEmpty(foundFont)) fontFamily = foundFont;
                }
            }
        }

        var sb = new StringBuilder();
        bool sizeFound = false;
        for (int i = 0; i < rtf.Length; i++)
        {
            char c = rtf[i];
            if (c == '\0' || c == '\r' || c == '\n') continue;
            if (c == '{')
            {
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
                        break;
                    }
                }
                continue;
            }
            if (c == '}') continue;
            if (c == '\\')
            {
                if (i + 1 >= rtf.Length) break;
                char next = rtf[i + 1];
                if (next is '{' or '}' or '\\')
                {
                    sb.Append(next);
                    i++;
                    continue;
                }
                if (next == '~') { sb.Append(' '); i++; continue; }
                if (next == '_') { sb.Append('-'); i++; continue; }
                if (next == '-') { i++; continue; }
                if (next is '\r' or '\n') { sb.Append('\n'); i++; continue; }
                if (i + 3 < rtf.Length && next == '\'' &&
                    byte.TryParse(rtf.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte bv))
                {
                    sb.Append(DecodeCp1252Byte(bv));
                    i += 3;
                    continue;
                }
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
                        sb.Append('\t');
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
                    case "fs" when !sizeFound && int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hp) && hp > 4:
                        fontSize = hp / 2f;
                        sizeFound = true;
                        break;
                    case "u" when int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int uc):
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
            sb.Append(c);
        }

        string[] rawLines = sb.ToString().Split('\n');
        for (int li = 0; li < rawLines.Length; li++)
            rawLines[li] = rawLines[li].Trim();
        return string.Join('\n', rawLines).Trim('\n');
    }

    private static char DecodeCp1252Byte(byte b) => b switch
    {
        0x80 => '\u20AC',
        0x82 => '\u201A',
        0x83 => '\u0192',
        0x84 => '\u201E',
        0x85 => '\u2026',
        0x86 => '\u2020',
        0x87 => '\u2021',
        0x88 => '\u02C6',
        0x89 => '\u2030',
        0x8A => '\u0160',
        0x8B => '\u2039',
        0x8C => '\u0152',
        0x8E => '\u017D',
        0x91 => '\u2018',
        0x92 => '\u2019',
        0x93 => '\u201C',
        0x94 => '\u201D',
        0x95 => '\u2022',
        0x96 => '\u2013',
        0x97 => '\u2014',
        0x98 => '\u02DC',
        0x99 => '\u2122',
        0x9A => '\u0161',
        0x9B => '\u203A',
        0x9C => '\u0153',
        0x9E => '\u017E',
        0x9F => '\u0178',
        _ => (char)b
    };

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
            .Select(c => RtfToPlainText(c.Rtf))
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
            string plain = RtfToPlainText(c.Rtf, out float cellFs, out string cellFont);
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

    /// <summary>Removes machine-stamped <c>\b</c>/<c>\b0</c>/<c>\b1</c> control words
    /// emitted by <c>RichEditBox</c> on a header cell that had no user-authored bold
    /// runs prior to <c>StampHeaderBold</c>, preserving escaped <c>\\b</c>, braces,
    /// and header groups untouched.</summary>
    public static string StripHeaderStampedBoldFromRtf(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf) || !rtf.StartsWith(@"{\rtf", StringComparison.Ordinal))
            return rtf ?? "";

        var sb = new StringBuilder(rtf.Length);
        bool prevWasCtrlNoSpace = false;
        for (int i = 0; i < rtf.Length; i++)
        {
            char c = rtf[i];
            if (c == '{')
            {
                prevWasCtrlNoSpace = false;
                bool copiedGroup = false;
                foreach (var head in new[] { "{\\fonttbl", "{\\colortbl", "{\\stylesheet", "{\\*" })
                {
                    if (i + head.Length <= rtf.Length && rtf.AsSpan(i, head.Length).SequenceEqual(head))
                    {
                        int depth = 0;
                        for (; i < rtf.Length; i++)
                        {
                            if (rtf[i] == '\\' && i + 1 < rtf.Length && (rtf[i + 1] is '{' or '}' or '\\'))
                            {
                                sb.Append(rtf[i]).Append(rtf[i + 1]);
                                i++;
                                continue;
                            }
                            sb.Append(rtf[i]);
                            if (rtf[i] == '{') depth++;
                            else if (rtf[i] == '}' && --depth == 0) break;
                        }
                        copiedGroup = true;
                        break;
                    }
                }
                if (!copiedGroup) sb.Append(c);
                continue;
            }
            if (c == '}')
            {
                prevWasCtrlNoSpace = false;
                sb.Append(c);
                continue;
            }
            if (c == '\\')
            {
                if (i + 1 >= rtf.Length)
                {
                    sb.Append(c);
                    break;
                }
                char next = rtf[i + 1];
                if (!char.IsLetter(next))
                {
                    prevWasCtrlNoSpace = false;
                    if (next == '\'' && i + 3 < rtf.Length)
                    {
                        sb.Append(rtf, i, 4);
                        i += 3;
                    }
                    else
                    {
                        sb.Append(c).Append(next);
                        i++;
                    }
                    continue;
                }

                int ctrlStart = i;
                i++;
                int ws = i;
                while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                string word = rtf[ws..i];
                int ns = i;
                while (i < rtf.Length && (rtf[i] == '-' || char.IsDigit(rtf[i]))) i++;
                string num = rtf[ns..i];
                bool hasTrailingSpace = i < rtf.Length && rtf[i] == ' ';
                if (!hasTrailingSpace) i--;

                if (word == "b" && (num.Length == 0 || num == "0" || num == "1"))
                {
                    if (hasTrailingSpace && prevWasCtrlNoSpace)
                    {
                        sb.Append(' ');
                        prevWasCtrlNoSpace = false;
                    }
                    continue;
                }

                sb.Append(rtf, ctrlStart, i - ctrlStart + 1);
                prevWasCtrlNoSpace = !hasTrailingSpace;
                continue;
            }
            prevWasCtrlNoSpace = false;
            sb.Append(c);
        }
        return sb.ToString();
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
