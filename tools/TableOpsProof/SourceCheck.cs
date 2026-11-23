using System.Text;
using System.Text.RegularExpressions;

namespace TableOpsSourceCheck;

/// <summary>Exact, method-scoped checks of how InkSurface.cs is wired to TableOps. Linked into both
/// table-ops harnesses so they cannot drift apart.</summary>
internal static class SourceCheck
{
    private static readonly (string Id, string Method, string[] Expect)[] Wiring =
    {
            ("merge", "public void TableMergeSelectedCells(ShapeElement table)", new[] {
                "var selected = GetSelectedTableCells(table); if (!TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts)) return;" }),
            ("split", "public void TableSplitSelectedCell(ShapeElement table)", new[] {
                "var selected = GetSelectedTableCells(table); if (!TableOps.SplitCell(_page, table, selected, UndoManager, FlushAndDisarmTexts)) return;" }),
            ("header", "public void TableToggleHeaderRow(ShapeElement table)", new[] {
                "if (!TableOps.ToggleHeaderRow(_page, table, UndoManager, FlushAndDisarmTexts)) return;" }),
            ("fill", "public void TableSetSelectedCellsFill(ShapeElement table, string? fillHex)", new[] {
                "if (_page == null) return; var page = _page; if (!TableOps.SetSelectedCellsFill(FlushTexts, () => GetSelectedTableCells(table), fillHex, a => PushAction(a, page))) return;" }),
            ("border", "public void TableSetSelectedCellsBorder(ShapeElement table, string? borderHex, float? borderWidth)", new[] {
                "if (_page == null) return; var page = _page; if (!TableOps.SetSelectedCellsBorder(FlushTexts, () => GetSelectedTableCells(table), borderHex, borderWidth, a => PushAction(a, page))) return;" }),
            ("undo", "public void Undo()", new[] {
                "var act = UndoManager.PeekUndo; bool touchesText = act?.TouchesText ?? true; TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, FlushTexts); UndoManager.Undo(_page);" }),
            ("redo", "public void Redo()", new[] {
                "var act = UndoManager.PeekRedo; bool touchesText = act?.TouchesText ?? true; TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, FlushTexts); UndoManager.Redo(_page);" }),
            ("disarm", "private void FlushAndDisarmTexts()", new[] {
                "FlushTexts(releasing: true); _textLayer.Children.Clear(); _textUi.Clear(); _textReached.Clear(); _textTouched.Clear(); _trimRefused.Clear(); ActiveTextBox = null; LastTextBox = null;" }),
            ("selcells", "public List<TextElement> GetSelectedTableCells(ShapeElement table)", new[] {
                "return TableOps.ResolveSelectedTableCells(table, _selTexts, activeText);" }),
            ("textui", "private void BuildTextUi(TextElement t)", new[] {
                "bool isHeaderCell = TableOps.IsHeaderCell(_page, t); if (t.TextColor is { Length: > 0 }) StampTextColour(box, boxInk); box.FontWeight = isHeaderCell ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;",
                "TableOps.ClearStaleTextSelectionOnFocus(_selTexts, t);" }),
            ("draw", "private void DrawTextElement(CanvasDrawingSession ds, TextElement t)", new[] {
                "FontWeight = TableOps.IsHeaderCell(_page, t) ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal, WordWrapping = CanvasWordWrapping.Wrap",
                "var runLines = TableOps.ParseCellRuns(_page, t, size, font);" }),
            ("thumb", "public static byte[]? RenderPageThumbnail(", new[] {
                "FontSize = 16f, FontWeight = TableOps.IsHeaderCell(page, t) ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal }, (float)Math.Max(24, t.Width), 4000);" }),
            ("vector", "public async Task<PdfVectorPage?> BuildVectorPageAsync(double marginPx)", new[] {
                "var logical = TableOps.ParseCellRuns(_page, t, 16f, \"Lora\");" }),
            ("rebuild", "public void RebuildTextLayer()", new[] {
                "if (_page == null) return; TableOps.HealDuplicateTextIds(_page);" }),
            ("load", "public void LoadPage(NotePage page)", new[] {
                "try { TableOps.HealDuplicateTextIds(page);" }),
            ("selrow", "public void SelectTableRow(ShapeElement table, int row)", new[] {
                "TableOps.SelectTableRowCells(_page, table, row, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });" }),
            ("selcol", "public void SelectTableColumn(ShapeElement table, int col)", new[] {
                "TableOps.SelectTableColumnCells(_page, table, col, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });" }),
        };

    public static List<string> Failures(string inkSurface, out int methods, out int statements)
    {
        methods = Wiring.Length;
        statements = Wiring.Sum(w => w.Expect.Length);
        var fails = new List<string>();
        foreach (var (id, method, expect) in Wiring)
        {
            string? body = MethodBodyNormalised(inkSurface, method);
            if (body == null) { fails.Add(id + ":method-not-found-or-ambiguous"); continue; }
            foreach (var e in expect)
            {
                int n = CountOccurrences(body, e);
                if (n != 1) fails.Add($"{id}:{n}x");
            }
        }
        return fails;
    }

    internal static int CountOccurrences(string hay, string needle)
    {
        int n = 0, i = 0;
        while ((i = hay.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }

    /// <summary>Body of the one method that starts with <paramref name="signature"/>, braces included,
    /// comments removed, whitespace collapsed to single spaces. Null when the signature is missing,
    /// not unique, or the body cannot be scanned.</summary>
    internal static string? MethodBodyNormalised(string src, string signature)
    {
        int at = src.IndexOf(signature, StringComparison.Ordinal);
        if (at < 0 || src.IndexOf(signature, at + 1, StringComparison.Ordinal) >= 0) return null;
        int open = src.IndexOf('{', at + signature.Length);
        if (open < 0) return null;
        var sb = new StringBuilder();
        int depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                while (i < src.Length && src[i] != '\n') i++;
                sb.Append(' ');
                continue;
            }
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
            {
                int e = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (e < 0) return null;
                i = e + 1;
                sb.Append(' ');
                continue;
            }
            if (c == '"')
            {
                bool verbatim = (i > 0 && src[i - 1] == '@') || (i > 1 && src[i - 1] == '$' && src[i - 2] == '@');
                sb.Append(c);
                for (i++; i < src.Length; i++)
                {
                    sb.Append(src[i]);
                    if (!verbatim && src[i] == '\\' && i + 1 < src.Length) { i++; sb.Append(src[i]); continue; }
                    if (src[i] == '"')
                    {
                        if (verbatim && i + 1 < src.Length && src[i + 1] == '"') { i++; sb.Append('"'); continue; }
                        break;
                    }
                }
                continue;
            }
            if (c == '\'')
            {
                int j = i + 1;
                if (j < src.Length && src[j] == '\\') j += 2;
                else j++;
                while (j < src.Length && src[j] != '\'') j++;
                if (j >= src.Length) return null;
                sb.Append(src, i, j - i + 1);
                i = j;
                continue;
            }
            sb.Append(c);
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) break;
        }
        if (depth != 0) return null;
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }
}
