// Engine-level proof harness for ag/table-ops. Drives the shipped TableOps,
// UndoRedo actions, RtfRunParser, TextTrim/TextFlushPolicy, and LibraryStore
// against the real RichEdit engine (WinUIEdit.dll) hosted in a message-only window.
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Text;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using WFontWeight = Windows.UI.Text.FontWeight;
using WColor = Windows.UI.Color;

namespace TableOpsEngineProof;

internal static class Program
{
    static Program()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    static int _fail, _pass, _info;
    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "   -- " + detail : "")}");
    }
    static void Info(string name, string detail)
    {
        _info++;
        Console.WriteLine($"  INFO  {name}   -- {detail}");
    }

    static string Esc(string? s) => s == null ? "(null)" : "\"" + string.Concat(s.Select(c => c switch
    {
        '\r' => "\\r", '\n' => "\\n", '\t' => "\\t", '\0' => "\\0",
        _ when c < 32 || c > 126 => $"\\u{(int)c:X4}",
        _ => c.ToString(),
    })) + "\"";

    // ---------------- engine helpers ----------------
    static RichEditTextDocument NewDoc(string font = "Lora", float size = 16f, int widthPx = 400)
    {
        var d = Engine.NewDoc(widthPx);
        var dcf = d.GetDefaultCharacterFormat();
        dcf.Name = font;
        dcf.Size = size;
        d.SetDefaultCharacterFormat(dcf);
        var dpf = d.GetDefaultParagraphFormat();
        dpf.SetLineSpacing(LineSpacingRule.Multiple, 1.25f);
        d.SetDefaultParagraphFormat(dpf);
        return d;
    }
    static double MeasureDocHeight(RichEditTextDocument d)
    {
        var full = d.GetRange(0, int.MaxValue);
        int end = full.EndPosition;
        var topR = d.GetRange(0, 0);
        topR.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Top,
                      PointOptions.NoHorizontalScroll | PointOptions.AllowOffClient, out Windows.Foundation.Point pTop);
        var botR = d.GetRange(end, end);
        botR.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Bottom,
                      PointOptions.NoHorizontalScroll | PointOptions.AllowOffClient, out Windows.Foundation.Point pBot);
        return Math.Max(0, pBot.Y - pTop.Y);
    }
    static string Rtf(RichEditTextDocument d) { d.GetText(TextGetOptions.FormatRtf, out string r); return r; }
    static string Story(RichEditTextDocument d)
    {
        var st = d.GetRange(0, 0);
        st.Expand(TextRangeUnit.Story);
        st.GetText(TextGetOptions.None, out string p);
        return p;
    }
    static string Plain(RichEditTextDocument d)
    {
        string p = Story(d);
        if (p.EndsWith('\r')) p = p[..^1];
        return p.Replace('\r', '\n');
    }
    static RichEditTextDocument Load(string rtf)
    {
        var d = NewDoc();
        if (!string.IsNullOrEmpty(rtf)) d.SetText(TextSetOptions.FormatRtf, rtf);
        return d;
    }
    static void TypeAtEnd(RichEditTextDocument d, string text)
    {
        string p = Story(d);
        int at = p.Length;
        while (at > 0 && p[at - 1] == '\r') at--;
        d.GetRange(at, at).Text = text;
    }
    static RichEditTextDocument Typed(string text, string font = "Lora")
    {
        var d = NewDoc(font);
        d.GetRange(0, 0).Text = text;
        return d;
    }
    static (int Bold, int Italic, int Coloured, int Linked, int Total) Fmt(RichEditTextDocument d)
    {
        string p = Story(d);
        int b = 0, it = 0, col = 0, ln = 0, tot = 0;
        for (int i = 0; i < p.Length; i++)
        {
            if (p[i] == '\r') continue;
            var r = d.GetRange(i, i + 1);
            var cf = r.CharacterFormat;
            tot++;
            if (cf.Bold == FormatEffect.On) b++;
            if (cf.Italic == FormatEffect.On) it++;
            var fc = cf.ForegroundColor;
            if (fc.R > 150 && fc.G < 80 && fc.B < 80) col++;
            try { if (!string.IsNullOrEmpty(r.Link)) ln++; } catch { }
        }
        return (b, it, col, ln, tot);
    }
    static FormatEffect StoryBold(RichEditTextDocument d)
    {
        var st = d.GetRange(0, 0);
        st.Expand(TextRangeUnit.Story);
        st.MoveEnd(TextRangeUnit.Character, -1);
        return st.CharacterFormat.Bold;
    }
    static void StampTextColour(RichEditTextDocument d, WColor c)
    {
        TextStamp.Colour(d, c);   // InkSurface.StampTextColour's own call
    }

    static (NotePage Page, ShapeElement Table, TextElement[,] Cells) Table(int rows, int cols)
    {
        var page = new NotePage { Name = "probe" };
        var table = new ShapeElement
        {
            Kind = ShapeKind.Table, X = 100, Y = 100, W = cols * 140, H = rows * 44, TRows = rows, TCols = cols,
            TColW = Enumerable.Repeat(140.0, cols).ToList(), TRowH = Enumerable.Repeat(44.0, rows).ToList()
        };
        page.Shapes.Add(table);
        var cells = new TextElement[rows, cols];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                var (x, y, w, _) = TableOps.CellGeometry(table, r, c, 1, 1);
                cells[r, c] = new TextElement
                {
                    TableId = table.Id, TableRow = r, TableCol = c, CellColSpan = 1, CellRowSpan = 1,
                    X = x, Y = y, Width = w, Rtf = ""
                };
                page.Texts.Add(cells[r, c]);
            }
        return (page, table, cells);
    }

    static string ModelPlain(TextElement t) => string.IsNullOrEmpty(t.Rtf) ? "" : Plain(Load(t.Rtf)).TrimEnd('\n');
    static string LoadedPlain(string rtf) => Plain(Load(rtf)).TrimEnd('\n');

    // ------------- Surface: drives the shipped TableOps + TextTrim + UndoRedo -------------
    sealed class Surface
    {
        public NotePage Page;
        public UndoRedoManager UndoManager = new();
        public readonly Dictionary<Guid, RichEditTextDocument> Ui = new();
        public readonly Dictionary<Guid, WFontWeight> BoxFontWeights = new();
        public readonly List<TextElement> SelTexts = new();
        public readonly List<PenStroke> SelStrokes = new();
        public readonly List<ShapeElement> SelShapes = new();
        public ShapeElement? ActiveShape;
        public RichEditTextDocument? ActiveTextBox;
        public bool HasMultiSelection => SelStrokes.Count > 0 || SelShapes.Count > 0 || SelTexts.Count > 0;
        public bool AnyLocked =>
            SelStrokes.Any(s => s.Locked) || SelShapes.Any(s => s.Locked) ||
            SelTexts.Any(t => LayerPick.IsTextLocked(Page, t)) || (ActiveShape?.Locked ?? false);

        public bool DeleteSelection()
        {
            if (AnyLocked) return false;
            if (!HasMultiSelection && ActiveShape != null)
            {
                int idx = Page.Shapes.IndexOf(ActiveShape);
                if (idx < 0) return false;
                bool wholeTable = ActiveShape.Kind == ShapeKind.Table;
                if (wholeTable && !FlushAndDisarm()) return false;
                UndoManager.Push(new RemoveShapesAction(new List<(int, ShapeElement)> { (idx, ActiveShape) }), Page);
                ActiveShape = null;
                if (wholeTable) Rebuild();
                return true;
            }
            if (!HasMultiSelection) return false;
            var strokes = SelStrokes.ToList();
            var shapes = SelShapes.ToList();
            var texts = SelTexts.ToList();
            if (TableOps.HasSurvivingTableCells(shapes, texts))
            {
                if (!FlushAndDisarm()) return false;
            }
            else FlushTexts();
            UndoManager.Push(TableOps.BuildDeleteOrClearSelectionAction(strokes, shapes, texts), Page);
            if (ActiveShape != null && !Page.Shapes.Contains(ActiveShape)) ActiveShape = null;
            SelStrokes.Clear(); SelShapes.Clear(); SelTexts.Clear();
            Rebuild();
            return true;
        }
        public int ActiveTextChangedNullCount;
        readonly Dictionary<Guid, string?> _reached = new();
        readonly HashSet<Guid> _touched = new();
        readonly Dictionary<Guid, string> _trimRefused = new();
        readonly Dictionary<Guid, string> _storedBeforeEdit = new();

        public Surface(NotePage page) { Page = page; }

        public void FlushTexts(bool releasing = false)
        {
            foreach (var (id, doc) in Ui)
            {
                var model = Page.Texts.FirstOrDefault(t => t.Id == id);
                if (model == null) continue;
                bool reached = _reached.ContainsKey(id);
                bool touched = _touched.Contains(id);
                _reached.TryGetValue(id, out string? baseline);
                _trimRefused.TryGetValue(id, out string? refusedLive);
                _storedBeforeEdit.TryGetValue(id, out string? storedBeforeEdit);
                TextTrim.FlushBox(doc, model.Rtf, reached, touched, baseline, releasing,
                                  model.TableId != null, ref refusedLive, ref storedBeforeEdit, out _, out string? toStore);
                if (refusedLive is null) _trimRefused.Remove(id); else _trimRefused[id] = refusedLive;
                if (storedBeforeEdit is null) _storedBeforeEdit.Remove(id); else _storedBeforeEdit[id] = storedBeforeEdit;
                if (toStore != null) model.Rtf = toStore;
            }
        }
        void ClearUi()
        {
            Ui.Clear();
            BoxFontWeights.Clear();
            _reached.Clear();
            _touched.Clear();
            _trimRefused.Clear();
            _storedBeforeEdit.Clear();
            ActiveTextBox = null;
        }
        public void Rebuild()
        {
            FlushTexts(releasing: true);
            ClearUi();
            TableOps.HealDuplicateTextIds(Page);
            foreach (var t in Page.Texts) Build(t);
        }
        void Build(TextElement t)
        {
            int wrapW = t.TableId != null
                ? Math.Max(16, (int)Math.Round(t.Width - TableOps.CellBoxPaddingHorizontal))
                : Math.Max(48, (int)Math.Round(t.Width));
            var d = NewDoc(widthPx: wrapW);
            if (!string.IsNullOrEmpty(t.Rtf))
            {
                if (t.TableId != null) TextTrim.LoadCellDocument(d, t.Rtf);
                else d.SetText(TextSetOptions.FormatRtf, t.Rtf);
            }
            bool isHeaderCell = TableOps.IsHeaderCell(Page, t);
            if (t.TextColor is { Length: > 0 }) StampTextColour(d, Quill.Helpers.ColorUtil.Parse(t.TextColor));
            // Display-only header bold: set XAML control FontWeight without mutating RichEditTextDocument
            BoxFontWeights[t.Id] = isHeaderCell ? FontWeights.Bold : FontWeights.Normal;
            Ui[t.Id] = d;
        }
        public double CellRequiredHeight(TextElement t)
        {
            if (Ui.TryGetValue(t.Id, out var d))
            {
                double ch = MeasureDocHeight(d);
                if (ch > 0) return ch + TableOps.DefaultCellVerticalPadding;
            }
            return TableOps.NewRowHeight(16.0);
        }
        public double TableResizeMinHeight(ShapeElement table)
        {
            var rh = TableOps.TableRowHeights(table);
            var cellReqs = Page.Texts.Where(x => x.TableId == table.Id)
                .Select(x => (x.TableRow, Math.Max(1, x.CellRowSpan), CellRequiredHeight(x)))
                .ToList();
            double emptyFloor = TableOps.NewRowHeight(16.0);
            var mins = new double[rh.Length];
            for (int r = 0; r < rh.Length; r++)
            {
                double m = TableOps.MinRowHeightForCells(rh, r, cellReqs);
                mins[r] = m > 0 ? m : emptyFloor;
            }
            return TableOps.MinTableHeightForProportionalResize(rh, mins, cellReqs);
        }
        public bool RefitTableRowsGrowOnly(ShapeElement table)
        {
            var rh = TableOps.TableRowHeights(table);
            var cellReqs = new List<(int Row, int RowSpan, double RequiredHeight)>();
            foreach (var x in Page.Texts.Where(x => x.TableId == table.Id))
            {
                string? livePlain = Ui.TryGetValue(x.Id, out var d) ? Story(d) : null;
                if (!TableOps.CellHasContentForRowRefit(x.Rtf, livePlain)) continue;
                cellReqs.Add((x.TableRow, Math.Max(1, x.CellRowSpan), CellRequiredHeight(x)));
            }
            if (!TableOps.GrowRowsToFitCells(rh, cellReqs, out var grown)) return false;
            table.TRowH = grown.ToList();
            table.H = grown.Sum();
            TableOps.SyncTableCellsToGrid(Page, table);
            return true;
        }
        public void CornerResizeTable(ShapeElement table, double desiredW, double desiredH)
        {
            FlushTexts();
            var origSnap = (table.X, table.Y, table.W, table.H);
            var origColW = TableOps.TableColWidths(table).ToList();
            var origRowH = TableOps.TableRowHeights(table).ToList();
            double minH = TableResizeMinHeight(table);
            table.W = desiredW;
            table.H = Math.Max(desiredH, minH);
            table.TColW = TableOps.TableColWidths(table).ToList();
            table.TRowH = TableOps.TableRowHeights(table).ToList();
            TableOps.SyncTableCellsToGrid(Page, table);
            Rebuild();
            RefitTableRowsGrowOnly(table);
            var nowSnap = (table.X, table.Y, table.W, table.H);
            var acts = new IPageAction[]
            {
                new MoveResizeShapeAction(table, origSnap, nowSnap),
                new TableLayoutAction(table, origColW, origRowH, origSnap.W, origSnap.H,
                    TableOps.TableColWidths(table).ToList(), TableOps.TableRowHeights(table).ToList(), table.W, table.H),
            };
            UndoManager.Push(new CompositeAction(acts, "Resize table"), Page, alreadyDone: true);
        }
        public void DragColumnDivider(ShapeElement table, int colIndex, double newColWidth)
        {
            FlushTexts();
            var origColW = TableOps.TableColWidths(table).ToList();
            var origRowH = TableOps.TableRowHeights(table).ToList();
            double origW = table.W, origH = table.H;
            table.TColW = origColW.ToList();
            table.TRowH = origRowH.ToList();
            table.TColW[colIndex] = Math.Clamp(newColWidth, 28, 4000);
            table.W = table.TColW.Sum();
            TableOps.SyncTableCellsToGrid(Page, table);
            Rebuild();
            RefitTableRowsGrowOnly(table);
            UndoManager.Push(new TableLayoutAction(table, origColW, origRowH, origW, origH,
                TableOps.TableColWidths(table).ToList(), TableOps.TableRowHeights(table).ToList(), table.W, table.H),
                Page, alreadyDone: true);
        }
        public bool FlushAndDisarm() { FlushTexts(releasing: true); ClearUi(); return true; }
        public void Reach(TextElement t)
        {
            TableOps.ClearStaleTextSelectionOnFocus(SelTexts, t);
            if (!_reached.ContainsKey(t.Id)) _reached[t.Id] = Rtf(Ui[t.Id]);
            ActiveTextBox = Ui[t.Id];
        }
        public void Type(TextElement t, string s) { Reach(t); TypeAtEnd(Ui[t.Id], s); }
        public void Undo()
        {
            var act = UndoManager.PeekUndo;
            bool touchesText = act?.TouchesText ?? true;
            if (TableOps.ShouldDisarmBeforeUndoRedo(act)) FlushAndDisarm();
            else FlushTexts();
            UndoManager.Undo(Page);
            if (touchesText)
            {
                TableOps.SyncAllTablesToGrid(Page);
                Rebuild();
                foreach (var tb in TableOps.CollectLayoutAffectedTables(Page, act))
                    RefitTableRowsGrowOnly(tb);
            }
        }
        public void Redo()
        {
            var act = UndoManager.PeekRedo;
            bool touchesText = act?.TouchesText ?? true;
            if (TableOps.ShouldDisarmBeforeUndoRedo(act)) FlushAndDisarm();
            else FlushTexts();
            UndoManager.Redo(Page);
            if (touchesText)
            {
                TableOps.SyncAllTablesToGrid(Page);
                Rebuild();
                foreach (var tb in TableOps.CollectLayoutAffectedTables(Page, act))
                    RefitTableRowsGrowOnly(tb);
            }
        }
        public void Recolour(List<TextElement> texts, string hex)
        {
            FlushTexts(releasing: true);
            UndoManager.Push(new RecolourTextsAction(texts, hex), Page);
            Rebuild();
            foreach (var t in texts) _touched.Add(t.Id);
        }
        // InkSurface.SetTextColour: the box under the caret, recoloured where it stands
        public void RecolourOpenBox(TextElement t, string hex)
        {
            FlushTexts();
            UndoManager.Push(new RecolourTextsAction(new List<TextElement> { t }, hex), Page);
            StampTextColour(Ui[t.Id], Quill.Helpers.ColorUtil.Parse(hex));
            _touched.Add(t.Id);
            FlushTexts();
        }
        public List<TextElement> GetSelectedTableCells(ShapeElement table)
        {
            TextElement? activeText = null;
            if (ActiveTextBox != null)
            {
                var pair = Ui.FirstOrDefault(x => ReferenceEquals(x.Value, ActiveTextBox));
                if (pair.Value != null)
                    activeText = Page.Texts.FirstOrDefault(x => x.Id == pair.Key);
            }
            return TableOps.ResolveSelectedTableCells(table, SelTexts, activeText);
        }
        public void SelectTableRow(ShapeElement table, int row)
        {
            SelTexts.Clear();
            SelStrokes.Clear();
            SelShapes.Clear();
            TableOps.SelectTableRowCells(Page, table, row, SelTexts, () => { ActiveTextBox = null; ActiveTextChangedNullCount++; });
        }
        public void SelectTableColumn(ShapeElement table, int col)
        {
            SelTexts.Clear();
            SelStrokes.Clear();
            SelShapes.Clear();
            TableOps.SelectTableColumnCells(Page, table, col, SelTexts, () => { ActiveTextBox = null; ActiveTextChangedNullCount++; });
        }
        public void Merge(ShapeElement table, List<TextElement> selected)
        {
            if (!TableOps.MergeCells(Page, table, selected, UndoManager, "Lora", FlushAndDisarm)) return;
            Rebuild();
        }
        public void ToggleHeader(ShapeElement table)
        {
            TableOps.ToggleHeaderRow(Page, table, UndoManager, FlushAndDisarm);
            Rebuild();
        }
    }

    // ------------------------------------------------------------------------
    [STAThread]
    public static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string dll = Path.Combine(AppContext.BaseDirectory, "WinUIEdit.dll");
        Engine.Init(dll);
        Console.WriteLine($"engine: {dll} sha256 {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dll)))[..16]}");

        string tempRoot = Path.Combine(Path.GetTempPath(), "QuillTableOpsEngineProof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", tempRoot);
        File.WriteAllText(Path.Combine(tempRoot, "settings.json"), "{\"DataFolder\":null,\"ImportedLegacy\":true}");
        if (!LibraryStore.FilePath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || !LibraryStore.IsIsolated)
        {
            Console.Error.WriteLine("ABORT: LibraryStore not isolated: " + LibraryStore.FilePath);
            return 2;
        }
        Console.WriteLine("isolated library: " + LibraryStore.FilePath);
        try
        {
            E1_RealRtfToPlain();
            E2_MergeFormatting();
            E3_HeaderDisplayOnly();
            E4_UndoReplay();
            E5_SplitMergeSequences();
            E6_ControlsAndWiring();
            E7_RedoRuling();
            E8_RandomRichMerges();
            E9_CellBlankLine();
            E10_RowHeightAndRefit();
            E11_TableDeleteRulings();
            E12_UndoRecolour();


        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
            Console.WriteLine("temp removed: " + !Directory.Exists(tempRoot));
        }
        Console.WriteLine($"\nENGINE PROOF SUMMARY: {_pass} pass, {_fail} fail, {_info} info");
        return _fail == 0 ? 0 : 1;
    }

    // ---------------- E9 ----------------
    static void E9_CellBlankLine()
    {
        Console.WriteLine("=== E9. Round 6: single-paragraph table cells, safe trailing-blank trim, and merge/split/Undo/Redo ===");

        static RichEditTextDocument LoadCell(string? rtf)
        {
            var d = NewDoc();
            TextTrim.LoadCellDocument(d, rtf);
            return d;
        }

        // 1. Brand-new cell has 1 paragraph; FlushBox(isTableCell:true) keeps untouched/unchanged empty cells as Rtf == ""
        {
            var (page, table, cells) = Table(2, 2);
            var s = new Surface(page);
            s.Rebuild();
            string s00 = Story(s.Ui[cells[0, 0].Id]);
            s.FlushTexts(releasing: false);
            bool untouchedStaysEmpty = cells[0, 0].Rtf == "" && cells[1, 1].Rtf == "";
            s.Reach(cells[0, 0]);
            s.FlushTexts(releasing: true);
            bool reachedUneditedStaysEmpty = cells[0, 0].Rtf == "";
            s.Rebuild();
            string s00After = Story(s.Ui[cells[0, 0].Id]);
            Check("[E9.newcell] New empty cell has 1 paragraph (\"\\r\"), untouched & reached-unedited flush keeps Rtf empty",
                s00 == "\r" && untouchedStaysEmpty && reachedUneditedStaysEmpty && s00After == "\r",
                $"s00={Esc(s00)} untouched={untouchedStaysEmpty} unedited={reachedUneditedStaysEmpty} after={Esc(s00After)}");
        }

        // 2. Owner ruling 2026-12-01: ONLY the single phantom trailing paragraph is removed in every cell;
        //    blank lines the user typed stay in empty cells too (1 \par -> "\r", 2 \par -> "\r\r", 3 \par -> "\r\r\r")
        {
            string oldEmpty1 = Rtf(NewDoc());        // 1 \par
            string oldEmpty2 = Rtf(Typed("\r"));     // 2 \par (1 typed Enter)
            string oldEmpty3 = Rtf(Typed("\r\r"));   // 3 \par (2 typed Enters)
            var d1 = LoadCell(oldEmpty1);
            var d2 = LoadCell(oldEmpty2);
            var d3 = LoadCell(oldEmpty3);
            string s1 = Story(d1), s2 = Story(d2), s3 = Story(d3);
            bool u1 = !d1.CanUndo(), u2 = !d2.CanUndo(), u3 = !d3.CanUndo();
            // Round-trip save & reload preserves exact paragraph count (never grows, never collapses)
            var d1rt = LoadCell(Rtf(d1));
            var d2rt = LoadCell(Rtf(d2));
            var d3rt = LoadCell(Rtf(d3));
            Check("[E9.existing.empty] Empty cell RTF drops only SetText's 1 phantom paragraph (1 \\par -> 1 line, 2 \\par -> 2 lines, 3 \\par -> 3 lines) with clean undo",
                s1 == "\r" && s2 == "\r\r" && s3 == "\r\r\r" &&
                u1 && u2 && u3 &&
                Story(d1rt) == "\r" && Story(d2rt) == "\r\r" && Story(d3rt) == "\r\r\r",
                $"s1={Esc(s1)} s2={Esc(s2)} s3={Esc(s3)} canUndo=({!u1},{!u2},{!u3})");
        }

        // 2b. Owner ruling 2026-12-01: empty cell with 2 and with 3 typed blank lines (and 1 typed Enter = 2 lines),
        //     both plain and centred, survive load, flush (non-releasing and releasing), save, and reload.
        {
            var fails = new List<string>();
            foreach (int typedEnters in new[] { 1, 2, 3 })
            {
                foreach (bool centred in new[] { false, true })
                {
                    string expectedStory = new string('\r', typedEnters + 1);
                    var (page, _, cells) = Table(1, 1);
                    var cell = cells[0, 0];
                    var s = new Surface(page);
                    s.Rebuild();
                    s.Type(cell, new string('\r', typedEnters));
                    var liveDoc = s.Ui[cell.Id];
                    if (centred)
                    {
                        var rAll = liveDoc.GetRange(0, expectedStory.Length);
                        rAll.ParagraphFormat.Alignment = ParagraphAlignment.Center;
                    }
                    // Non-releasing flush, then releasing flush + rebuild (LoadCellDocument)
                    s.FlushTexts(releasing: false);
                    s.FlushTexts(releasing: true);
                    s.Rebuild();
                    var loaded1 = s.Ui[cell.Id];
                    string st1 = Story(loaded1);
                    bool undo1Clean = !loaded1.CanUndo();
                    bool align1Ok = true;
                    for (int pIdx = 0; pIdx < expectedStory.Length; pIdx++)
                    {
                        var wantAlign = centred ? ParagraphAlignment.Center : loaded1.GetRange(0, 1).ParagraphFormat.Alignment;
                        var gotAlign = loaded1.GetRange(pIdx, pIdx + 1).ParagraphFormat.Alignment;
                        if (centred && gotAlign != ParagraphAlignment.Center) align1Ok = false;
                        if (!centred && gotAlign == ParagraphAlignment.Center) align1Ok = false;
                        _ = wantAlign;
                    }

                    // Reach again, releasing flush, LibraryStore save+reload into a fresh Surface
                    s.Reach(cell);
                    s.FlushTexts(releasing: true);
                    var reloadedPage = SaveReload(page);
                    var reloadedCell = reloadedPage.Texts.Single(t => t.Id == cell.Id);
                    var s2 = new Surface(reloadedPage);
                    s2.Rebuild();
                    var loaded2 = s2.Ui[reloadedCell.Id];
                    string st2 = Story(loaded2);
                    bool undo2Clean = !loaded2.CanUndo();
                    bool align2Ok = true;
                    for (int pIdx = 0; pIdx < expectedStory.Length; pIdx++)
                    {
                        var gotAlign = loaded2.GetRange(pIdx, pIdx + 1).ParagraphFormat.Alignment;
                        if (centred && gotAlign != ParagraphAlignment.Center) align2Ok = false;
                        if (!centred && gotAlign == ParagraphAlignment.Center) align2Ok = false;
                    }

                    if (st1 != expectedStory || !undo1Clean || !align1Ok ||
                        st2 != expectedStory || !undo2Clean || !align2Ok)
                    {
                        fails.Add($"enters={typedEnters},centred={centred}: st1={Esc(st1)} st2={Esc(st2)} u=({undo1Clean},{undo2Clean}) align=({align1Ok},{align2Ok})");
                    }
                }
            }
            Check("[E9.empty.blanklines] Owner ruling 2026-12-01: empty cells with 2 and 3 typed blank lines (plain and centred) survive load, flush, save, and reload",
                fails.Count == 0, string.Join(" | ", fails));
        }

        // 3. Typed 1-line cell stays 1 paragraph across 5 save/reload/edit round trips (no growth, clean undo)
        {
            var (page, table, cells) = Table(1, 1);
            var s = new Surface(page);
            s.Rebuild();
            s.Type(cells[0, 0], "Hello");
            bool allOnePara = true;
            for (int cycle = 0; cycle < 5; cycle++)
            {
                s.FlushTexts(releasing: true);
                string savedRtf = cells[0, 0].Rtf;
                if (!TextFlushPolicy.RtfEndsWithTrailingPar(savedRtf)) { allOnePara = false; break; }
                s.Rebuild();
                var d = s.Ui[cells[0, 0].Id];
                string st = Story(d);
                if (st != "Hello" + new string('!', cycle) + "\r" || d.CanUndo()) { allOnePara = false; break; }
                s.Type(cells[0, 0], "!");
            }
            s.FlushTexts(releasing: true);
            var reloaded = LoadCell(cells[0, 0].Rtf);
            Check("[E9.roundtrip.plain] 1-line typed cell stays 1 paragraph across 5 edit+save+reload cycles with clean undo",
                allOnePara && Story(reloaded) == "Hello!!!!!\r" && !reloaded.CanUndo(),
                $"final={Esc(Story(reloaded))}");
        }

        // 4. User-typed blank line, space on line 2, and formatted blank line 2 are NEVER removed
        {
            var userBlank = Typed("Hello\r");
            var ubLoaded = LoadCell(Rtf(userBlank));
            var ubRt2 = LoadCell(Rtf(ubLoaded));

            var spaceLine = Typed("Hello\r ");
            var slLoaded = LoadCell(Rtf(spaceLine));
            var slRt2 = LoadCell(Rtf(slLoaded));

            var fmtBlank = Typed("Hello\r");
            fmtBlank.GetRange(6, 7).ParagraphFormat.Alignment = ParagraphAlignment.Center;
            fmtBlank.GetRange(6, 7).CharacterFormat.Bold = FormatEffect.On;
            var fbLoaded = LoadCell(Rtf(fmtBlank));
            var fbRt2 = LoadCell(Rtf(fbLoaded));
            bool fbFmtOk =
                fbLoaded.GetRange(6, 7).ParagraphFormat.Alignment == ParagraphAlignment.Center &&
                fbLoaded.GetRange(6, 7).CharacterFormat.Bold == FormatEffect.On &&
                fbRt2.GetRange(6, 7).ParagraphFormat.Alignment == ParagraphAlignment.Center &&
                fbRt2.GetRange(6, 7).CharacterFormat.Bold == FormatEffect.On;

            // Empty cell whose 2nd blank line has explicit formatting also preserves it
            var fmtEmpty = Typed("\r");
            fmtEmpty.GetRange(1, 2).ParagraphFormat.Alignment = ParagraphAlignment.Center;
            fmtEmpty.GetRange(1, 2).CharacterFormat.Bold = FormatEffect.On;
            var feLoaded = LoadCell(Rtf(fmtEmpty));
            bool feOk = Story(feLoaded) == "\r\r" &&
                feLoaded.GetRange(1, 2).ParagraphFormat.Alignment == ParagraphAlignment.Center &&
                feLoaded.GetRange(1, 2).CharacterFormat.Bold == FormatEffect.On;

            Check("[E9.preserve.userblank] User-typed blank lines, spaces on line 2, and formatted blank lines survive load/save round trips",
                Story(ubLoaded) == "Hello\r\r" && Story(ubRt2) == "Hello\r\r" &&
                Story(slLoaded) == "Hello\r \r" && Story(slRt2) == "Hello\r \r" &&
                Story(fbLoaded) == "Hello\r\r" && Story(fbRt2) == "Hello\r\r" && fbFmtOk && feOk,
                $"ub={Esc(Story(ubRt2))} sl={Esc(Story(slRt2))} fb={Esc(Story(fbRt2))} fbFmt={fbFmtOk} fe={feOk}");
        }

        // 5. Centered, bullet list, rich runs+links, link-at-end, soft break, and inline pictures all stay 1 paragraph with zero formatting/picture loss
        {
            var centered = Typed("Center");
            centered.GetRange(0, 6).ParagraphFormat.Alignment = ParagraphAlignment.Center;
            var c1 = LoadCell(Rtf(centered));
            var c2 = LoadCell(Rtf(c1));
            bool centerOk = Story(c1) == "Center\r" && Story(c2) == "Center\r" &&
                            c1.GetRange(0, 0).ParagraphFormat.Alignment == ParagraphAlignment.Center &&
                            c2.GetRange(0, 0).ParagraphFormat.Alignment == ParagraphAlignment.Center;

            var bullet = Typed("Item");
            bullet.GetRange(0, 4).ParagraphFormat.ListType = MarkerType.Bullet;
            var b1 = LoadCell(Rtf(bullet));
            var b2 = LoadCell(Rtf(b1));
            bool bulletOk = Story(b1) == "Item\r" && Story(b2) == "Item\r" &&
                            b1.GetRange(0, 0).ParagraphFormat.ListType == MarkerType.Bullet &&
                            b2.GetRange(0, 0).ParagraphFormat.ListType == MarkerType.Bullet;

            var rich = Typed("Bold italic red link");
            rich.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            rich.GetRange(5, 11).CharacterFormat.Italic = FormatEffect.On;
            rich.GetRange(12, 15).CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30);
            try { rich.GetRange(16, 20).Link = "\"https://example.com\""; } catch { }
            var r0f = Fmt(rich);
            var r1 = LoadCell(Rtf(rich));
            var r2 = LoadCell(Rtf(r1));
            bool richOk = Story(r1) == Story(rich) && Story(r2) == Story(rich) && Fmt(r1) == r0f && Fmt(r2) == r0f;

            var soft = Typed("L1\vL2");
            var sf1 = LoadCell(Rtf(soft));
            bool softOk = Story(sf1) == "L1\vL2\r";

            var pic = NewDoc();
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
            pic.GetRange(0, 0).InsertImage(10, 10, 8, VerticalCharacterAlignment.Baseline, "p", new MemoryStream(png).AsRandomAccessStream());
            string picRtf0 = Rtf(pic);
            var pg0 = ExtractPictGroups(picRtf0);
            var p1 = LoadCell(picRtf0);
            string picRtf1 = Rtf(p1);
            var pg1 = ExtractPictGroups(picRtf1);
            var p2 = LoadCell(picRtf1);
            string picRtf2 = Rtf(p2);
            var pg2 = ExtractPictGroups(picRtf2);
            bool picOk = pg0.Count == 1 && pg1.Count == 1 && pg2.Count == 1 &&
                         Story(p1) == "\uFFFC\r" && Story(p2) == "\uFFFC\r" &&
                         picRtf1.Contains("89504e47") && picRtf2.Contains("89504e47") &&
                         pg1[0] == pg2[0];

            Check("[E9.preserve.rich] Centered, bullet, bold/italic/colour/link, soft-break, and picture cells load to 1 paragraph with zero formatting or picture loss",
                centerOk && bulletOk && richOk && softOk && picOk,
                $"center={centerOk} bullet={bulletOk} rich={richOk} soft={softOk} pic={picOk} (p1={Esc(Story(p1))} pg={pg0.Count}/{pg1.Count}/{pg2.Count} eq01={pg0.Count==1 && pg1.Count==1 && pg0[0]==pg1[0]} eq12={pg1.Count==1 && pg2.Count==1 && pg1[0]==pg2[0]})");
        }

        // 6. Hand-crafted no-\par RTF and escaped \\par RTF are untouched
        {
            var noPar = LoadCell(@"{\rtf1\ansi{\fonttbl{\f0 Lora;}}\fs24 Hi}");
            var escPar = LoadCell(@"{\rtf1\ansi{\fonttbl{\f0 Lora;}}\fs24 \\par}");
            Check("[E9.edge.rtf] Hand-crafted no-\\par and escaped \\\\par RTF keep exact text and 1 paragraph",
                Story(noPar) == "Hi\r" && Story(escPar) == "\\par\r",
                $"noPar={Esc(Story(noPar))} escPar={Esc(Story(escPar))}");
        }

        // 7. Merge, type, Undo, Redo, Split, Split-Undo, and LibraryStore save/reload never add a blank second line back
        {
            var (page, table, cells) = Table(1, 2);
            var s = new Surface(page);
            s.Rebuild();
            s.Type(cells[0, 0], "Alpha");
            s.Type(cells[0, 1], "Beta");

            s.Merge(table, new List<TextElement> { cells[0, 0], cells[0, 1] });
            string afterMerge = Story(s.Ui[cells[0, 0].Id]);

            s.Type(cells[0, 0], " Gamma");
            s.Undo();
            string afterUndoA = Story(s.Ui[cells[0, 0].Id]);
            string afterUndoB = Story(s.Ui[cells[0, 1].Id]);

            s.Redo();
            string afterRedo = Story(s.Ui[cells[0, 0].Id]);

            TableOps.SplitCell(page, table, new List<TextElement> { cells[0, 0] }, s.UndoManager, s.FlushAndDisarm);
            s.Rebuild();
            var splitNew = page.Texts.Single(t => t.TableId == table.Id && t.TableCol == 1);
            string afterSplitA = Story(s.Ui[cells[0, 0].Id]);
            string afterSplitB = Story(s.Ui[splitNew.Id]);

            s.Undo();
            string afterSplitUndo = Story(s.Ui[cells[0, 0].Id]);

            // Save + reload via LibraryStore
            s.FlushTexts(releasing: true);
            LibraryStore.EnableSaving();
            var lib = new Library();
            var nb = new Notebook { Name = "E9Nb" };
            var sec = new Section { Name = "E9Sec" };
            sec.Pages.Add(page);
            nb.Sections.Add(sec);
            lib.Notebooks.Add(nb);
            LibraryStore.Save(lib);
            LibraryStore.Flush();
            var loadedPage = LibraryStore.Load().Notebooks.Single().Sections.Single().Pages.Single();
            var sReload = new Surface(loadedPage);
            sReload.Rebuild();
            string afterDiskReload = Story(sReload.Ui[loadedPage.Texts.Single().Id]);

            Check("[E9.merge.split.undoredo] Merge, type, Undo, Redo, Split, Split-Undo, and save/reload never reintroduce a trailing blank line",
                afterMerge == "Alpha Beta\r" &&
                afterUndoA == "Alpha Gamma\r" && afterUndoB == "Beta\r" &&
                afterRedo == "Alpha Gamma Beta\r" &&
                afterSplitA == "Alpha Gamma Beta\r" && afterSplitB == "\r" &&
                afterSplitUndo == "Alpha Gamma Beta\r" &&
                afterDiskReload == "Alpha Gamma Beta\r",
                $"m={Esc(afterMerge)} uA={Esc(afterUndoA)} uB={Esc(afterUndoB)} r={Esc(afterRedo)} spA={Esc(afterSplitA)} spB={Esc(afterSplitB)} spU={Esc(afterSplitUndo)} disk={Esc(afterDiskReload)}");
        }
    }

    // ---------------- E1 ----------------
    static void E1_RealRtfToPlain()
    {
        Console.WriteLine("=== E1. Engine-written RTF -> TableOps.RtfToPlainText / RtfRunParser, and merge round-trip ===");
        var samples = new (string Name, string Text, string Font)[]
        {
            ("braces", "Name {x} a\\b c", "Lora"),
            ("turkish", "Öğrenci şık ıİ ğĞŞ çÇ", "Lora"),
            ("turkish-segoe", "Öğrenci şık ıİ ğĞŞ çÇ", "Segoe UI"),
            ("greek", "Ελληνικά αβγδεζηθ", "Lora"),
            ("cyrillic", "Русский текст проверка", "Lora"),
            ("chinese", "中文简体字测试", "Lora"),
            ("japanese", "日本語のテキスト", "Lora"),
            ("cp1252", "Café €5 – “q” ‘x’ … ™ œ", "Lora"),
            ("emoji", "ok \U0001F600 done", "Lora"),
            ("paragraphs", "Line1\rLine2", "Lora"),
            ("tab", "a\tb", "Lora"),
            ("scripts", "Ελληνικά Русский 中文", "Lora"),
            ("spaces", "  lead a   b trail  ", "Lora"),
        };
        foreach (var (name, text, font) in samples)
        {
            var d = Typed(text, font);
            string rtf = Rtf(d);
            string want = Plain(d);
            string got = TableOps.RtfToPlainText(rtf, out float fs, out string ff);
            var runs = RtfRunParser.Parse(rtf, 16f, font);
            string runPlain = string.Join("\n", runs.Select(l => string.Concat(l.Select(r => r.Text))));
            Check($"[E1.{name}] RtfToPlainText(engine RTF) == engine's own text", got == want,
                $"want {Esc(want)} got {Esc(got)} font={Esc(ff)} fs={fs}");
            if (name is not ("tab" or "spaces"))
                Check($"[E1.{name}] RtfRunParser(engine RTF) == engine's own text", runPlain == want,
                    $"want {Esc(want)} got {Esc(runPlain)}");
            else
                Info($"[E1.{name}] RtfRunParser plain vs engine text", runPlain == want ? "same" : $"normalised: {Esc(runPlain)}");

            var (page, table, cells) = Table(1, 2);
            cells[0, 0].Rtf = rtf;
            cells[0, 1].Rtf = Rtf(Typed("Second"));
            var undo = new UndoRedoManager();
            TableOps.MergeCells(page, table, new[] { cells[0, 0], cells[0, 1] }, undo, "Lora");
            string mergedPlain = ModelPlain(cells[0, 0]);
            string mergedWant = want.Trim() + " Second";
            Check($"[E1.{name}] merged cell, loaded by the engine, reads <cell text> + \" Second\"", mergedPlain == mergedWant,
                $"want {Esc(mergedWant)} got {Esc(mergedPlain)}");
            undo.Undo(page);
            Check($"[E1.{name}] undo puts the top-left RTF back byte-for-byte", cells[0, 0].Rtf == rtf);
        }

        // Also verify explicit DBCS CP936 (\fcharset134) and CP932 (\fcharset128) \'xx byte pairs
        // and active body run font extraction when \f0 in \fonttbl is a fallback font:
        string scriptsWithFallback =
            "{\\rtf1\\fbidis\\ansi\\ansicpg1252\\deff0\\nouicompat\\deflang1033" +
            "{\\fonttbl{\\f0\\fswiss\\fcharset161 Calibri;}{\\f1\\fswiss\\fcharset204 Calibri;}{\\f2\\fnil\\fcharset134 DengXian;}{\\f3\\fnil\\fcharset128 MS Gothic;}{\\f4\\fnil\\fcharset0 Lora;}}" +
            "\\pard\\f0 \\'c5\\'eb\\'eb\\'e7\\'ed\\'e9\\'ea\\'dc\\f4  \\f1 \\'d0\\'f3\\'f1\\'f1\\'ea\\'e8\\'e9\\f4  \\f2 \\'d6\\'d0\\'ce\\'c4\\f4  \\f3 \\'93\\'fa\\'96\\'7b\\f4\\par}";
        string gotDbcs = TableOps.RtfToPlainText(scriptsWithFallback, out _, out string gotFont);
        Check("[E1.dbcs-and-run-font] DBCS CP936/CP932 hex pairs decode accurately and active run font ('Lora') beats fallback \\f0 ('Calibri')",
            gotDbcs == "Ελληνικά Русский 中文 日本" && gotFont == "Lora",
            $"plain={Esc(gotDbcs)}, font={Esc(gotFont)}");
    }

    // ---------------- E2 ----------------
    static void E2_MergeFormatting()
    {
        Console.WriteLine("=== E2. Merge formatting retention (single-cell rich byte-for-byte, multi-cell plain join, Undo byte-for-byte) ===");
        RichEditTextDocument Rich()
        {
            var d = Typed("Bold italic red link tail");
            d.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            d.GetRange(5, 11).CharacterFormat.Italic = FormatEffect.On;
            d.GetRange(12, 15).CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30);
            try { d.GetRange(16, 20).Link = "\"https://example.com/x\""; } catch { }
            return d;
        }
        var src = Rich();
        string srcRtf = Rtf(src);
        var srcF = Fmt(src);

        // Two non-empty cells: keeps every visible character without leaking HYPERLINK URL, Undo restores byte-for-byte
        var (page, table, cells) = Table(1, 2);
        cells[0, 0].Rtf = srcRtf;
        string otherRtf = Rtf(Typed("other"));
        cells[0, 1].Rtf = otherRtf;
        var undo = new UndoRedoManager();
        TableOps.MergeCells(page, table, new[] { cells[0, 0], cells[0, 1] }, undo, "Lora");
        // The engine's story holds a link field's instruction text as characters, so "the same words" means: the engine
        // reads the merged cell exactly as it reads the source cell, then ' other' (the field is carried whole, not cut).
        Check("[E2a] two-cell merge: the engine reads the merged cell as the source cell's text followed by ' other', link field included",
            LoadedPlain(cells[0, 0].Rtf) == LoadedPlain(srcRtf) + " other" && TableOps.RtfToPlainText(cells[0, 0].Rtf) == TableOps.RtfToPlainText(srcRtf) + " other",
            Esc(LoadedPlain(cells[0, 0].Rtf)));
        var mergedF = Fmt(Load(cells[0, 0].Rtf));
        Check("[E2b] two-cell merge keeps the source's bold, italic, colour and link runs (owner ruling 2026-11-23)",
            mergedF.Bold == srcF.Bold && mergedF.Italic == srcF.Italic && mergedF.Coloured == srcF.Coloured && mergedF.Linked == srcF.Linked && srcF.Linked > 0,
            $"source {srcF} merged {mergedF}");
        string firstMergeRtf = cells[0, 0].Rtf;
        undo.Undo(page);
        Check("[E2c] undo restores both cells byte-for-byte", cells[0, 0].Rtf == srcRtf && cells[0, 1].Rtf == otherRtf && page.Texts.Contains(cells[0, 1]));
        undo.Redo(page);
        Check("[E2c] redo merges again to the identical RTF, with the same runs", cells[0, 0].Rtf == firstMergeRtf && Fmt(Load(cells[0, 0].Rtf)) == mergedF);
        undo.Undo(page);

        // both cells rich, each with its own runs: the merged cell has the runs of both, added up
        {
            var d2 = Typed("Second plain bold");
            d2.GetRange(13, 17).CharacterFormat.Bold = FormatEffect.On;
            d2.GetRange(0, 6).CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30);
            string rtf2 = Rtf(d2);
            var f2 = Fmt(d2);
            var (pg2, tb2, c2) = Table(1, 2);
            c2[0, 0].Rtf = srcRtf; c2[0, 1].Rtf = rtf2;
            var u2 = new UndoRedoManager();
            TableOps.MergeCells(pg2, tb2, new[] { c2[0, 0], c2[0, 1] }, u2, "Lora");
            var m2 = Fmt(Load(c2[0, 0].Rtf));
            Check("[E2e] two rich cells merged: bold, italic, colour and link counts of the merged cell are the sums of the two sources",
                m2.Bold == srcF.Bold + f2.Bold && m2.Italic == srcF.Italic + f2.Italic && m2.Coloured == srcF.Coloured + f2.Coloured && m2.Linked == srcF.Linked + f2.Linked &&
                LoadedPlain(c2[0, 0].Rtf) == LoadedPlain(srcRtf) + " Second plain bold" &&
                TableOps.RtfToPlainText(c2[0, 0].Rtf) == TableOps.RtfToPlainText(srcRtf) + " Second plain bold",
                $"a {srcF} b {f2} merged {m2} plain {Esc(LoadedPlain(c2[0, 0].Rtf))}");
        }

        // Single non-empty cell: keeps rich RTF byte-for-byte (including bold/italic/colour/link)
        var (page2, table2, cells2) = Table(1, 2);
        cells2[0, 0].Rtf = srcRtf;
        var undo2 = new UndoRedoManager();
        TableOps.MergeCells(page2, table2, new[] { cells2[0, 0], cells2[0, 1] }, undo2, "Lora");
        var singleMergedF = Fmt(Load(cells2[0, 0].Rtf));
        Check("[E2d] merge with ONE non-empty cell keeps that cell's RTF and all rich runs byte-for-byte",
            cells2[0, 0].Rtf == srcRtf && singleMergedF == srcF,
            $"src={srcF}, merged={singleMergedF}");
    }

    // ---------------- E3 ----------------
    static void E3_HeaderDisplayOnly()
    {
        Console.WriteLine("=== E3. Display-only header bold on the engine ===");
        // (a) a header cell with no bold of its own
        {
            string builtFrom = Rtf(Typed("Header {A} a\\b c"));
            var (page, table, cells) = Table(2, 1);
            table.HeaderRow = true;
            var cell = cells[0, 0];
            cell.Rtf = builtFrom;
            var s = new Surface(page);
            s.Rebuild();
            Check("[E3a] header cell XAML FontWeight is Bold while HeaderRow=true",
                s.BoxFontWeights[cell.Id].Weight == FontWeights.Bold.Weight);
            s.Type(cell, "!");
            s.FlushTexts();
            string stored = cell.Rtf;
            Check("[E3a] edited header cell is stored with no bold run in RTF", !TableOps.HasBoldRuns(stored));
            Check("[E3a] ...and the engine reading it back finds no bold", StoryBold(Load(stored)) == FormatEffect.Off, StoryBold(Load(stored)).ToString());
            Check("[E3a] ...and its words are intact", ModelPlain(cell) == "Header {A} a\\b c!", Esc(ModelPlain(cell)));
            Check("[E3a] ...and no default-format bold rides in a {\\*\\defchp group",
                !System.Text.RegularExpressions.Regex.IsMatch(stored, @"\\\*\\defchp[^}]*\\b(?![a-z])"));
            s.ToggleHeader(table);   // OFF
            var runsOff = TableOps.ParseCellRuns(page, cell).SelectMany(l => l).ToList();
            Check("[E3a] header OFF: the cell renders with no bold and normal FontWeight",
                runsOff.Count > 0 && runsOff.All(r => !r.Bold) && s.BoxFontWeights[cell.Id].Weight == FontWeights.Normal.Weight);
        }
        // (b) a header cell that already has one bold word ('Name' bold, ' (kg)' normal)
        {
            var d = Typed("Name (kg)");
            d.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            string builtFrom = Rtf(d);
            var (page, table, cells) = Table(2, 1);
            table.HeaderRow = true;
            var cell = cells[0, 0];
            cell.Rtf = builtFrom;
            var s = new Surface(page);
            s.Rebuild();
            s.Type(cell, "!");     // one keystroke at the end
            s.ToggleHeader(table); // header OFF (flushes first)
            var runsOff = TableOps.ParseCellRuns(page, cell).SelectMany(l => l).ToList();
            Check("[E3b] header cell with a bold word: after one keystroke and header OFF, 'Name' is bold and ' (kg)!' is NOT bold",
                runsOff.Any(r => r.Text.Contains("Name") && r.Bold) &&
                runsOff.Where(r => r.Text.Contains("(kg)")).All(r => !r.Bold),
                string.Join(" | ", runsOff.Select(r => $"{(r.Bold ? "B" : "-")}:{r.Text}")));
        }
        // (b2) same cell, no keystroke, only a recolour (touched path)
        {
            var d = Typed("Name (kg)");
            d.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            string builtFrom = Rtf(d);
            var (page, table, cells) = Table(2, 1);
            table.HeaderRow = true;
            var cell = cells[0, 0];
            cell.Rtf = builtFrom;
            var s = new Surface(page);
            s.Rebuild();
            s.Recolour(new List<TextElement> { cell }, "#C81E1E");
            s.ToggleHeader(table); // OFF
            var runsOff = TableOps.ParseCellRuns(page, cell).SelectMany(l => l).ToList();
            Check("[E3b2] same cell, recoloured (no typing), header OFF: ' (kg)' still NOT bold",
                runsOff.Where(r => r.Text.Contains("(kg)")).All(r => !r.Bold),
                string.Join(" | ", runsOff.Select(r => $"{(r.Bold ? "B" : "-")}:{r.Text}")));
        }
        // (c) user applies bold to one word while HeaderRow is ON, then turns HeaderRow OFF (Finding 7)
        {
            string builtFrom = Rtf(Typed("Alpha Beta"));
            var (page, table, cells) = Table(2, 1);
            table.HeaderRow = true;
            var cell = cells[0, 0];
            cell.Rtf = builtFrom;
            var s = new Surface(page);
            s.Rebuild();
            s.Reach(cell);
            s.Ui[cell.Id].GetRange(0, 5).CharacterFormat.Bold = FormatEffect.On;   // user bolds "Alpha"
            s.ToggleHeader(table); // OFF (flushes first)
            var runsOff = TableOps.ParseCellRuns(page, cell).SelectMany(l => l).ToList();
            Check("[E3c] user-applied bold on 'Alpha' while header ON survives turning header OFF ('Alpha' bold, ' Beta' normal)",
                runsOff.Any(r => r.Text.Contains("Alpha") && r.Bold) &&
                runsOff.Where(r => r.Text.Contains("Beta")).All(r => !r.Bold),
                string.Join(" | ", runsOff.Select(r => $"{(r.Bold ? "B" : "-")}:{r.Text}")));
        }
        // (d) legacy cell: bold baked by the pre-fix toggle (table now HeaderRow=false) - Owner Ruling: left as saved
        {
            string legacy = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil Lora;\b0}\b0}\viewkind4\uc1\pars \b Name\b0}";
            var (page, table, cells) = Table(2, 1);
            table.HeaderRow = false;
            cells[0, 0].Rtf = legacy;
            var runs = TableOps.ParseCellRuns(page, cells[0, 0]).SelectMany(l => l).ToList();
            Check("[E3d] legacy pre-fix row-0 cell with baked \\b is left as saved when HeaderRow=false",
                runs.Count == 1 && runs[0].Bold && runs[0].Text == "Name");
        }
    }

    // ---------------- E12 (CONCEPTS-REF 78.2) ----------------
    static void E12_UndoRecolour()
    {
        Console.WriteLine("=== E12. Undoing a text colour ===");
        const string Red = "#C81E1E", Green = "#2F9E44";
        static string Colours(TextElement t) => string.Join(" ", RtfRunParser.Parse(t.Rtf, 16f, "").SelectMany(l => l).Select(r => $"{r.Text}:{r.Colour ?? "-"}"));
        static bool Names(TextElement t, string hex) => RtfRunParser.RunColours(t.Rtf).Any(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase));
        (Surface S, TextElement Box) Page(bool ownColours, string? field = null)
        {
            var d = Typed("Hello there");
            if (ownColours) d.GetRange(6, 11).CharacterFormat.ForegroundColor = Quill.Helpers.ColorUtil.Parse(Green);
            var box = new TextElement { X = 10, Y = 10, Width = 200, Rtf = Rtf(d), TextColor = field };
            var page = new NotePage { Name = "c" };
            page.Texts.Add(box);
            page.Texts.Add(new TextElement { X = 10, Y = 90, Width = 200, Rtf = Rtf(Typed("bystander")) });
            var s = new Surface(page);
            s.Rebuild();
            return (s, box);
        }
        foreach (bool inPlace in new[] { false, true })
        {
            string how = inPlace ? "the open box" : "a selected box";
            void Recolour(Surface s, TextElement b) { if (inPlace) { s.Reach(b); s.RecolourOpenBox(b, Red); } else s.Recolour(new List<TextElement> { b }, Red); }

            var (s1, b1) = Page(ownColours: true);
            string before = b1.Rtf;
            Recolour(s1, b1);
            s1.FlushTexts();
            bool wasRed = Names(b1, Red) && !Names(b1, Green);
            s1.Undo();
            string shown = Rtf(s1.Ui[b1.Id]);
            s1.Rebuild(); s1.Rebuild();
            Check($"[E12a] {how}: red, then Undo: the words' own colours are back, on screen and stored, and stay back",
                wasRed && b1.TextColor == null && b1.Rtf == before && !shown.Contains("red200"), $"was red {wasRed}; {Colours(b1)}");
            s1.Redo(); s1.FlushTexts();
            bool redAgain = b1.TextColor == Red && Rtf(s1.Ui[b1.Id]).Contains("red200");
            s1.Undo();
            Check($"[E12b] {how}: Redo makes it red, Undo takes it back once more", redAgain && b1.TextColor == null && b1.Rtf == before);

            var (s2, b2) = Page(ownColours: false);
            Recolour(s2, b2);
            s2.Type(b2, " again");
            s2.Undo();
            Check($"[E12c] {how}: words typed after the colour stay, and lose only the colour",
                ModelPlain(b2) == "Hello there again" && b2.TextColor == null && !Names(b2, Red), Esc(ModelPlain(b2)) + " " + Colours(b2));

            var (s3, b3) = Page(ownColours: false);
            Recolour(s3, b3);
            s3.Reach(b3);
            s3.Ui[b3.Id].GetRange(0, 5).CharacterFormat.Bold = FormatEffect.On;
            s3.Undo();
            Check($"[E12d] {how}: a word made bold after the colour stays bold",
                RtfRunParser.Parse(b3.Rtf, 16f, "").SelectMany(l => l).Any(r => r.Bold && r.Text.StartsWith("Hello")) && !Names(b3, Red), Colours(b3));

            var (s4, b4) = Page(ownColours: false, field: Green);
            Recolour(s4, b4);
            s4.Undo(); s4.Rebuild();
            Check($"[E12e] {how}: a box that was green all over is green again", b4.TextColor == Green && !Names(b4, Red), (b4.TextColor ?? "null") + " " + Colours(b4));

            var (s8, b8) = Page(ownColours: true);
            Recolour(s8, b8);
            s8.Undo();
            s8.Type(b8, " later");
            s8.FlushTexts();
            s8.Redo();
            s8.Undo();
            Check($"[E12j] {how}: ...and the words' own colours come back with them",
                ModelPlain(b8) == "Hello there later" && Names(b8, Green) && !Names(b8, Red), Colours(b8));

            var (s5, b5) = Page(ownColours: false);
            Recolour(s5, b5);
            s5.Undo();
            s5.Type(b5, " later");
            s5.Redo();
            s5.Undo();
            Check($"[E12f] {how}: words typed between Undo and Redo are still there after the next Undo",
                ModelPlain(b5) == "Hello there later" && !Names(b5, Red), Esc(ModelPlain(b5)));
        }
        var (s6, b6) = Page(ownColours: false);
        s6.Reach(s6.Page.Texts[1]); TypeAtEnd(s6.Ui[s6.Page.Texts[1].Id], " typed in");
        s6.Recolour(new List<TextElement> { b6 }, Red);
        s6.Type(s6.Page.Texts[1], " twice");
        s6.Undo();
        Check("[E12g] words being typed in another box when the colour is undone are kept", ModelPlain(s6.Page.Texts[1]) == "bystander typed in twice", Esc(ModelPlain(s6.Page.Texts[1])));
        // several paragraphs, one bold, one ending in a blank line, colours of their own in two of them
        var dm = Typed("One\rTwo words\r\rFour\r");
        dm.GetRange(4, 7).CharacterFormat.ForegroundColor = Quill.Helpers.ColorUtil.Parse(Green);
        dm.GetRange(8, 13).CharacterFormat.Bold = FormatEffect.On;
        dm.GetRange(15, 19).CharacterFormat.ForegroundColor = Quill.Helpers.ColorUtil.Parse("#1971C2");
        var bm = new TextElement { X = 10, Y = 10, Width = 200, Rtf = Rtf(dm) };
        var pm = new NotePage { Name = "m" }; pm.Texts.Add(bm);
        var sm = new Surface(pm); sm.Rebuild();
        string bmBefore = bm.Rtf;
        sm.Recolour(new List<TextElement> { bm }, Red); sm.FlushTexts();
        bool redM = Names(bm, Red) && !Names(bm, Green);
        sm.Undo(); sm.Rebuild();
        Check("[E12i] several paragraphs with colours of their own come back exactly", redM && bm.Rtf == bmBefore, Colours(bm));
        // the first colour of two: each Undo takes back one
        var (s7, b7) = Page(ownColours: true);
        string b7Before = b7.Rtf;
        s7.Recolour(new List<TextElement> { b7 }, Red);
        s7.Recolour(new List<TextElement> { b7 }, "#1971C2");
        s7.Undo();
        bool red7 = b7.TextColor == Red;
        s7.Undo();
        Check("[E12h] two colours, two Undos: red, then the words' own colours", red7 && b7.TextColor == null && b7.Rtf == b7Before, Colours(b7));
    }

    // ---------------- E4 ----------------
    static void E4_UndoReplay()
    {
        Console.WriteLine("=== E4. Undo/Redo after later typing ===");
        // (a) recolour a box, type more, Undo (Finding 1 Blocker)
        {
            var page = new NotePage { Name = "c" };
            var box = new TextElement { X = 10, Y = 10, Width = 200, Rtf = Rtf(Typed("Hello")) };
            page.Texts.Add(box);
            var s = new Surface(page);
            s.Rebuild();
            s.Recolour(new List<TextElement> { box }, "#C81E1E");
            s.Type(box, " world");
            s.Undo();
            string afterUndo = ModelPlain(box);
            s.Redo();
            string afterRedo = ModelPlain(box);
            Check("[E4a.branch] recolour, type ' world', Undo: 'Hello world' survives (same as main eda57e2)",
                afterUndo == "Hello world",
                $"after Undo {Esc(afterUndo)} colour={box.TextColor ?? "null"}; after Redo {Esc(afterRedo)}");
        }

        // (b) merge A+B, type in the merged cell, Undo, Redo, Undo mirror (Finding 2 + Owner Ruling)
        {
            var (tp, table, cells) = Table(1, 2);
            cells[0, 0].Rtf = Rtf(Typed("Alpha"));
            cells[0, 1].Rtf = Rtf(Typed("Beta"));
            var m = new Surface(tp);
            m.Rebuild();
            m.Merge(table, new List<TextElement> { cells[0, 0], cells[0, 1] });
            m.Type(cells[0, 0], " Gamma");
            m.Undo();
            string a = ModelPlain(cells[0, 0]), b = ModelPlain(cells[0, 1]);
            Check("[E4b.branch] merge, type ' Gamma' in merged cell, Undo: 'Alpha Gamma' in A1 and 'Beta' in B1",
                a == "Alpha Gamma" && b == "Beta" && tp.Texts.Count == 2,
                $"after Undo A={Esc(a)} B={Esc(b)} texts={tp.Texts.Count}");
            m.Redo();
            string ar = ModelPlain(cells[0, 0]);
            // owner ruling 2026-11-23: Redo merges again from what the cells hold now: A1 'Alpha Gamma' then B1 'Beta'
            Check("[E4b.branch] ...and after Redo (merge again from the cells now) the merged cell has 'Alpha Gamma Beta'",
                ar == "Alpha Gamma Beta" && tp.Texts.Count == 1, Esc(ar));
            m.Undo();
            string aMirror = ModelPlain(cells[0, 0]), bMirror = ModelPlain(cells[0, 1]);
            Check("[E4b.mirror] ...and second Undo still preserves 'Alpha Gamma' in A1 and 'Beta' in B1",
                aMirror == "Alpha Gamma" && bMirror == "Beta",
                $"A={Esc(aMirror)} B={Esc(bMirror)}");
        }

        // (c) merge, Undo, type in A1, Redo, Undo mirror (Finding 2 + Owner Ruling)
        {
            var (tp2, table2, cells2) = Table(1, 2);
            cells2[0, 0].Rtf = Rtf(Typed("Alpha"));
            cells2[0, 1].Rtf = Rtf(Typed("Beta"));
            var m2 = new Surface(tp2);
            m2.Rebuild();
            m2.Merge(table2, new List<TextElement> { cells2[0, 0], cells2[0, 1] });
            m2.Undo();
            m2.Type(cells2[0, 0], " Delta");
            m2.Redo();
            string a2 = ModelPlain(cells2[0, 0]);
            Check("[E4c.branch] merge, Undo, type ' Delta' in A1, Redo: 'Delta' survives in merged cell",
                a2 == "Alpha Delta Beta" && tp2.Texts.Count == 1, Esc(a2));
            m2.Undo();
            string a2Undo = ModelPlain(cells2[0, 0]), b2Undo = ModelPlain(cells2[0, 1]);
            Check("[E4c.mirror] ...and Undo after Redo preserves 'Alpha Delta' in A1 and 'Beta' in B1",
                a2Undo == "Alpha Delta" && b2Undo == "Beta",
                $"A={Esc(a2Undo)} B={Esc(b2Undo)}");
        }

        // (d) live unflushed typing in A1 and B1 without leaving, merge, Undo
        {
            var (tp3, table3, cells3) = Table(1, 2);
            var m3 = new Surface(tp3);
            m3.Rebuild();
            m3.Type(cells3[0, 0], "Alpha {1}");
            m3.Type(cells3[0, 1], "Beta \\2");
            m3.Merge(table3, new List<TextElement> { cells3[0, 0], cells3[0, 1] });
            string merged3 = ModelPlain(cells3[0, 0]);
            Check("[E4d.branch] type in A1 and B1 without leaving, merge: merged cell reads 'Alpha {1} Beta \\2'",
                merged3 == "Alpha {1} Beta \\2", Esc(merged3));
            m3.Undo();
            Check("[E4d.branch] ...Undo: A1 'Alpha {1}', B1 'Beta \\2', 2 cells",
                ModelPlain(cells3[0, 0]) == "Alpha {1}" && ModelPlain(cells3[0, 1]) == "Beta \\2" && tp3.Texts.Count == 2,
                $"A1={Esc(ModelPlain(cells3[0, 0]))} B1={Esc(ModelPlain(cells3[0, 1]))} n={tp3.Texts.Count}");
        }
    }


    // ---------------- E7 ----------------
    static void E7_RedoRuling()
    {
        Console.WriteLine("=== E7. Redo = merge again from the cells now (owner ruling 2026-11-23), on the real engine ===");
        (NotePage P, ShapeElement T, TextElement[,] C, Surface S) Setup(string a, string b)
        {
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = a.Length == 0 ? "" : Rtf(Typed(a));
            c[0, 1].Rtf = b.Length == 0 ? "" : Rtf(Typed(b));
            var s = new Surface(p);
            s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            return (p, t, c, s);
        }
        string A(TextElement[,] c) => ModelPlain(c[0, 0]);
        string B(TextElement[,] c) => ModelPlain(c[0, 1]);

        // P1: a word typed in the MIDDLE of A1 after Undo, then five Undo/Redo cycles
        {
            var (p, t, c, s) = Setup("Alpha Beta", "Beta");
            s.Undo();
            s.Reach(c[0, 0]);
            s.Ui[c[0, 0].Id].GetRange(6, 6).Text = "MID ";
            var redo = new List<string>(); bool undoOk = true;
            for (int i = 0; i < 5; i++)
            {
                s.Redo(); redo.Add(A(c));
                s.Undo(); undoOk &= A(c) == "Alpha MID Beta" && B(c) == "Beta" && p.Texts.Count == 2;
            }
            Check("[E7.P1] middle edit after Undo: five Redo/Undo cycles all give 'Alpha MID Beta Beta' on Redo (no reordering) and 'Alpha MID Beta' / 'Beta' on Undo",
                redo.All(x => x == "Alpha MID Beta Beta") && undoOk, string.Join(" / ", redo.Select(Esc)));
        }
        // P2: A1 replaced after Undo: no growing duplicate over five cycles
        {
            var (p, t, c, s) = Setup("Alpha", "Beta");
            s.Undo();
            s.Reach(c[0, 0]);
            s.Ui[c[0, 0].Id].SetText(TextSetOptions.None, "Replaced");
            var redo = new List<string>(); var undo = new List<string>();
            for (int i = 0; i < 5; i++)
            {
                s.Redo(); redo.Add(A(c));
                s.Undo(); undo.Add(A(c) + "/" + B(c));
            }
            Check("[E7.P2] replacement after Undo: five cycles give 'Replaced Beta' on every Redo and 'Replaced'/'Beta' on every Undo (the donor text does not pile up)",
                redo.All(x => x == "Replaced Beta") && undo.All(x => x == "Replaced/Beta"),
                string.Join(" / ", redo.Select(Esc)) + " ## " + string.Join(" / ", undo));
        }
        // P3: empty A1, 'First' typed after Undo: A1 first
        {
            var (p, t, c, s) = Setup("", "Beta");
            s.Undo();
            s.Type(c[0, 0], "First");
            s.Redo();
            string r1 = A(c);
            s.Undo();
            string u1 = A(c) + "/" + B(c);
            Check("[E7.P3] empty A1 + 'Beta', merged, Undone, 'First' typed in A1: Redo gives 'First Beta' (not 'Beta First'), Undo gives 'First'/'Beta'",
                r1 == "First Beta" && u1 == "First/Beta", $"{Esc(r1)} {u1}");
        }
        // P4: 'First ' typed in front of the merged 'Beta'
        {
            var (p, t, c, s) = Setup("", "Beta");
            s.Reach(c[0, 0]);
            s.Ui[c[0, 0].Id].GetRange(0, 0).Text = "First ";
            s.Undo();
            string u1 = A(c) + "/" + B(c);
            s.Redo();
            string r1 = A(c);
            Check("[E7.P4] 'First ' typed in front of the merged 'Beta': Undo gives 'First'/'Beta' (typing kept, nothing lost), Redo gives 'First Beta'",
                u1 == "First/Beta" && r1 == "First Beta", $"{u1} {Esc(r1)}");
        }
        // P5: a bold first cell keeps its bold through Merge, typing and Undo (the typing is appended to the cell's own document)
        {
            var d = Typed("Bold plain");
            d.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = Rtf(d);
            c[0, 1].Rtf = Rtf(Typed("Beta"));
            var s = new Surface(p);
            s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            s.Type(c[0, 0], " Gamma");
            s.Undo();
            var f = Fmt(Load(c[0, 0].Rtf));
            Check("[E7.P5] bold 'Bold' + 'Beta' merged, ' Gamma' typed, Undo: A1 reads 'Bold plain Gamma' with 'Bold' still bold (4 bold characters), B1 'Beta'",
                A(c) == "Bold plain Gamma" && B(c) == "Beta" && f.Bold == 4, $"{Esc(A(c))} {Esc(B(c))} bold={f.Bold}");
        }
        // F2 (R17): A1 reloaded and edited once no longer grows an extra paragraph; AND a legacy A1 stored with an extra blank paragraph still merges + types + undoes to one line
        {
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = Rtf(Typed("Alpha"));
            c[0, 1].Rtf = Rtf(Typed("Beta"));
            var s = new Surface(p); s.Rebuild();
            s.Type(c[0, 0], "!");
            s.Rebuild();
            bool noExtraParaAfterEdit = !c[0, 0].Rtf.Contains("\\par\r\n\r\n\\pard") && Story(s.Ui[c[0, 0].Id]) == "Alpha!\r";
            // Also verify legacy stored RTF that already has an extra blank paragraph
            c[0, 0].Rtf = Rtf(Typed("Alpha!\r"));
            s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            s.Type(c[0, 0], " Gamma");
            s.Undo();
            string u = LoadedPlain(c[0, 0].Rtf);
            Check("[E7.R17] F2: A1 reloaded and edited once ('Alpha!') adds no extra blank paragraph, and legacy extra-para A1 merged with 'Beta', ' Gamma' typed, Undo reads 'Alpha! Gamma' on one line",
                noExtraParaAfterEdit && u == "Alpha! Gamma" && LoadedPlain(c[0, 1].Rtf) == "Beta",
                $"noExtra={noExtraParaAfterEdit} A1={Esc(u)} B1={Esc(LoadedPlain(c[0, 1].Rtf))}");
        }
        // F2 (R12): A1 stored with three empty paragraphs, merged, ' Gamma' typed, Undo -> one line
        {
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = Rtf(Typed("Alpha\r\r\r"));
            c[0, 1].Rtf = Rtf(Typed("Beta"));
            var s = new Surface(p); s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            s.Type(c[0, 0], " Gamma");
            s.Undo();
            string u = LoadedPlain(c[0, 0].Rtf);
            Check("[E7.R12] F2: A1 stored with three empty paragraphs, merged with 'Beta', ' Gamma' typed, Undo: A1 reads 'Alpha Gamma' on one line",
                u == "Alpha Gamma" && LoadedPlain(c[0, 1].Rtf) == "Beta", $"A1={Esc(u)}");
        }
        // F2 (R6): 12 cycles with typing in the merged cell (then Undo) and in a rotating cell (then Redo): one line every time
        {
            var (p, t, c) = Table(1, 3);
            c[0, 0].Rtf = Rtf(Typed("Alpha"));
            c[0, 1].Rtf = Rtf(Typed("Beta"));
            c[0, 2].Rtf = Rtf(Typed("Gamma"));
            var s = new Surface(p); s.Rebuild();
            var cur = new List<string> { "Alpha", "Beta", "Gamma" };
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1], c[0, 2] });
            bool ok = true; var notes = new List<string>();
            for (int i = 0; i < 12; i++)
            {
                string tok = $" m{i}";
                s.Type(c[0, 0], tok);
                s.Undo();
                cur[0] += tok;
                string gotU = string.Join(" | ", new[] { c[0, 0], c[0, 1], c[0, 2] }.Select(x => LoadedPlain(x.Rtf)));
                string wantU = string.Join(" | ", cur);
                if (gotU != wantU) { ok = false; notes.Add($"u{i}:{Esc(gotU)}!={Esc(wantU)}"); }
                int k = i % 3;
                string tk = $" u{i}";
                s.Type(c[0, k], tk);
                cur[k] += tk;
                s.Redo();
                string gotR = LoadedPlain(c[0, 0].Rtf);
                string wantR = string.Join(" ", cur);
                if (gotR != wantR) { ok = false; notes.Add($"r{i}:{Esc(gotR)}!={Esc(wantR)}"); }
            }
            Check("[E7.R6] F2: 12 Undo/Redo cycles with typing in merged cell and rotating cells: exact one-line text at every step",
                ok, string.Join("; ", notes.Take(3)));
        }
        // F4 (R11): typing at the START of a merged cell whose first cell has bold, then Undo keeps bold (4 bold chars)
        {
            var d = Typed("Bold plain");
            d.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = Rtf(d);
            c[0, 1].Rtf = Rtf(Typed("Beta"));
            var s = new Surface(p); s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            s.Reach(c[0, 0]);
            s.Ui[c[0, 0].Id].GetRange(0, 0).Text = "Pre ";
            s.Undo();
            var f = Fmt(Load(c[0, 0].Rtf));
            Check("[E7.R11] F4: rich A1 ('Bold' bold) merged, 'Pre ' typed at the START of the merged cell, Undo: A1 reads 'Pre Bold plain' with 'Bold' still bold (4 bold chars), B1 'Beta'",
                LoadedPlain(c[0, 0].Rtf) == "Pre Bold plain" && LoadedPlain(c[0, 1].Rtf) == "Beta" && f.Bold == 4,
                $"A1={Esc(LoadedPlain(c[0, 0].Rtf))} B1={Esc(LoadedPlain(c[0, 1].Rtf))} bold={f.Bold}");
        }
        // Padlock ruling: locked table refuses Merge while typing in cells still works
        {
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = Rtf(Typed("Alpha"));
            c[0, 1].Rtf = Rtf(Typed("Beta"));
            t.Locked = true;
            var s = new Surface(p); s.Rebuild();
            s.Type(c[0, 0], "!");
            s.FlushTexts();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            Check("[E7.padlock] Padlock: on a locked table, typing in cells still works ('Alpha!') and Merge is refused (2 cells stay separate, no undo pushed)",
                !s.UndoManager.CanUndo && p.Texts.Count == 2 && LoadedPlain(c[0, 0].Rtf) == "Alpha!" && LoadedPlain(c[0, 1].Rtf) == "Beta",
                $"canUndo={s.UndoManager.CanUndo} count={p.Texts.Count} A1={Esc(LoadedPlain(c[0, 0].Rtf))}");
        }
        // typing after a Redo: the 2026-10-26 rule again (typing kept, added to the first cell)
        {
            var (p, t, c, s) = Setup("Alpha", "Beta");
            s.Undo();
            s.Redo();
            s.Type(c[0, 0], " Z");
            s.Undo();
            Check("[E7.typing] merge, Undo, Redo, type ' Z' into the merged cell, Undo: 'Alpha Z' in A1 and 'Beta' in B1",
                A(c) == "Alpha Z" && B(c) == "Beta" && p.Texts.Count == 2, $"{Esc(A(c))} {Esc(B(c))}");
        }
        // rich cells through the Surface: Redo gives the identical runs
        {
            var d = Typed("Bold italic red");
            d.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            d.GetRange(5, 11).CharacterFormat.Italic = FormatEffect.On;
            d.GetRange(12, 15).CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30);
            var e = Typed("Other bold");
            e.GetRange(6, 10).CharacterFormat.Bold = FormatEffect.On;
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = Rtf(d); c[0, 1].Rtf = Rtf(e);
            var s = new Surface(p);
            s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            var f1 = Fmt(Load(c[0, 0].Rtf));
            s.Undo(); s.Redo();
            var f2 = Fmt(Load(c[0, 0].Rtf));
            Check("[E7.rich] two rich cells merged through the surface: bold 4+4, italic 6, colour 3 in the merged cell, and the same after Undo and Redo",
                f1.Bold == 8 && f1.Italic == 6 && f1.Coloured == 3 && f1 == f2, $"{f1} {f2}");
        }
        // P8/P10 (F5): build the unsigned sample from (char)92 so the backslash-u escapes are real ASCII bytes.
        // Measured on WinUIEdit.dll: the engine reads BOTH the unsigned form (\u39532?\u55357?\u56842?) and the
        // signed 16-bit form (\u-26004?\u-10179?\u-8694?) as U+9A6C U+D83D U+DE0A. R3 is killed by [7j]'s spec pin
        // (RTF 1.9 requires signed 16-bit \u-N?), not by an engine round-trip.
        {
            char bs = (char)92;
            string unsigned = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}" + $"{bs}u39532?{bs}u55357?{bs}u56842?" + @"\par}";
            string want = "\u9A6C\U0001F60A";
            string signed = TableOps.PlainTextToRtf(want, "Lora", 16f);
            string engUnsigned = LoadedPlain(unsigned);
            string engSigned = LoadedPlain(signed);
            int bodyAt = unsigned.IndexOf("}}", StringComparison.Ordinal) + 2;
            bool realBackslash = unsigned[bodyAt] == (char)92 && unsigned[bodyAt + 1] == 'u' && unsigned[bodyAt + 2] == '3';
            Info("[E7.P10] F5: real unsigned \\u39532?\\u55357?\\u56842? engine reading", Esc(engUnsigned));
            Check("[E7.P10] F5: WinUIEdit reads both real unsigned \\u39532?\\u55357?\\u56842? and EscapeRtf's signed \\u-26004?\\u-10179?\\u-8694? as U+9A6C U+D83D U+DE0A (R3 is a spec pin in [7j])",
                realBackslash && engUnsigned == want && engSigned == want &&
                signed.Contains($"{bs}u-26004?") && TableOps.RtfToPlainText(unsigned) == want,
                $"realBs={realBackslash} unsigned={Esc(engUnsigned)} signed={Esc(engSigned)}");
        }
    }

    // ---------------- E8 ----------------
    static void E8_RandomRichMerges()
    {
        Console.WriteLine("=== E8. 60 random rich pairs: the rich join is used (never the flat fallback) and every run survives ===");
        var rnd = new Random(20261123);
        string[] words = { "alpha", "Beta", "gamma", "dört", "şey", "x{y}", "a\\b", "مرحبا", "中文", "7", "café", "end." };
        string[] fonts = { "Lora", "Segoe UI", "Calibri" };
        RichEditTextDocument RandomDoc()
        {
            int n = rnd.Next(1, 6);
            var parts = new List<string>();
            for (int i = 0; i < n; i++) parts.Add(words[rnd.Next(words.Length)]);
            string text = string.Join(" ", parts);
            var d = Typed(text, fonts[rnd.Next(fonts.Length)]);
            int pos = 0;
            foreach (var w in parts)
            {
                var r = d.GetRange(pos, pos + w.Length);
                switch (rnd.Next(5))
                {
                    case 0: r.CharacterFormat.Bold = FormatEffect.On; break;
                    case 1: r.CharacterFormat.Italic = FormatEffect.On; break;
                    case 2: r.CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30); break;
                    case 3: r.CharacterFormat.Bold = FormatEffect.On; r.CharacterFormat.Italic = FormatEffect.On; break;
                }
                pos += w.Length + 1;
            }
            return d;
        }
        int rich = 0, plainOk = 0, countsOk = 0, undoOk = 0, total = 60;
        var bad = new List<string>();
        for (int k = 0; k < total; k++)
        {
            var da = RandomDoc(); var db = RandomDoc();
            string ra = Rtf(da), rb = Rtf(db);
            var fa = Fmt(da); var fb = Fmt(db);
            string? j = TableOps.TryBuildRichMerge(new[] { new TextElement { Rtf = ra }, new TextElement { Rtf = rb } });
            if (j != null) rich++;
            var (page, table, c) = Table(1, 2);
            c[0, 0].Rtf = ra; c[0, 1].Rtf = rb;
            var u = new UndoRedoManager();
            TableOps.MergeCells(page, table, new[] { c[0, 0], c[0, 1] }, u, "Lora");
            string merged = c[0, 0].Rtf;
            string want = Plain(da).Trim() + " " + Plain(db).Trim();
            string got = LoadedPlain(merged);
            if (got == want) plainOk++; else bad.Add($"#{k} plain want {Esc(want)} got {Esc(got)}");
            var fm = Fmt(Load(merged));
            if (fm.Bold == fa.Bold + fb.Bold && fm.Italic == fa.Italic + fb.Italic && fm.Coloured == fa.Coloured + fb.Coloured) countsOk++;
            else bad.Add($"#{k} counts a {fa} b {fb} merged {fm}");
            u.Undo(page);
            if (c[0, 0].Rtf == ra && c[0, 1].Rtf == rb) undoOk++;
            u.Redo(page);
            if (c[0, 0].Rtf != merged) bad.Add($"#{k} redo differs");
        }
        Check("[E8] 60 random pairs (random words incl. braces, backslash, Turkish, Arabic, CJK; random bold/italic/colour/font): the rich join is used every time",
            rich == total, $"rich={rich}/{total}");
        Check("[E8] ...the engine reads each merged cell as 'first cell, space, second cell' exactly", plainOk == total, $"{plainOk}/{total} {string.Join(" ; ", bad.Take(3))}");
        Check("[E8] ...bold, italic and colour counts of the merged cell are the sums of the sources, every time", countsOk == total, $"{countsOk}/{total}");
        Check("[E8] ...Undo restores both cells byte for byte and Redo gives the identical merged RTF, every time", undoOk == total && !bad.Any(b => b.Contains("redo differs")), $"{undoOk}/{total}");

        // F1(a): engine-written cells with multiple paragraphs and formatting in each paragraph (X3, X3b, W2, W1)
        {
            var d1 = Typed("Line one\rLine two");
            d1.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            d1.GetRange(9, 13).CharacterFormat.Italic = FormatEffect.On;
            d1.GetRange(14, 17).CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30);
            var d2 = Typed("M1\r\rM2");
            d2.GetRange(0, 2).CharacterFormat.Bold = FormatEffect.On;
            d2.GetRange(4, 6).CharacterFormat.ForegroundColor = WColor.FromArgb(255, 0, 128, 0);
            var dPlain = Typed("Beta");
            var dLeadTrail = Typed("\r\rmid\r\r  trail  \r");
            dLeadTrail.GetRange(2, 5).CharacterFormat.Bold = FormatEffect.On;

            var cases = new (string Name, RichEditTextDocument[] Docs)[]
            {
                ("X3b two-para + plain", new[] { d1, dPlain }),
                ("X3 bold + two-para", new[] { Typed("Bold"), d1 }),
                ("W2 two-para + three-para", new[] { d1, d2 }),
                ("W1 blank-para edges", new[] { Typed("  lead  "), dLeadTrail }),
            };
            cases[1].Docs[0].GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;

            int ok = 0;
            var notes = new List<string>();
            foreach (var (name, docs) in cases)
            {
                var rtfs = docs.Select(Rtf).ToArray();
                var fmts = docs.Select(Fmt).ToArray();
                var (page, table, c) = Table(1, docs.Length);
                for (int i = 0; i < docs.Length; i++) c[0, i].Rtf = rtfs[i];
                var richTry = TableOps.TryBuildRichMerge(Enumerable.Range(0, docs.Length).Select(i => c[0, i]).ToList());
                var u = new UndoRedoManager();
                TableOps.MergeCells(page, table, Enumerable.Range(0, docs.Length).Select(i => c[0, i]).ToList(), u, "Lora");
                string merged = c[0, 0].Rtf;
                string want = string.Join(" ", docs.Select(d => Plain(d).Trim()));
                string got = LoadedPlain(merged);
                var fm = Fmt(Load(merged));
                bool usedRich = richTry != null && merged == richTry;
                bool counts = fm.Bold == fmts.Sum(x => x.Bold) && fm.Italic == fmts.Sum(x => x.Italic) && fm.Coloured == fmts.Sum(x => x.Coloured);
                u.Undo(page);
                bool undoExact = Enumerable.Range(0, docs.Length).All(i => c[0, i].Rtf == rtfs[i]);
                if (usedRich && got == want && counts && undoExact) ok++;
                else notes.Add($"{name}: rich={usedRich} plain={Esc(got)}/{Esc(want)} fm={fm} undo={undoExact}");
            }
            Check("[E8.paragraphs] F1(a): multi-paragraph engine cells with per-paragraph bold/italic/colour (X3, X3b, W2, W1) use the rich join, match engine text and format counts, and Undo byte-exact",
                ok == cases.Length, $"{ok}/{cases.Length} {string.Join("; ", notes)}");
        }

        // F1(b): 3- and 4-cell rich merges where cell 1 ends in bold, a link, another font, another script, or reload-and-edit (X2, X4, X5, X7, S1, S3)
        {
            var re = Load(Rtf(Typed("Alpha")));
            string st = Story(re);
            int at = st.Length; while (at > 0 && st[at - 1] == '\r') at--;
            re.GetRange(at, at).Text = "!";

            var boldCell = Typed("Bold");
            boldCell.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
            var redCell = Typed("Red");
            redCell.GetRange(0, 3).CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30);
            var linkCell = Typed("see link");
            try { linkCell.GetRange(4, 8).Link = "\"https://example.com/x\""; } catch { }
            var segoeCell = Typed("Alpha seg");
            segoeCell.GetRange(6, 9).CharacterFormat.Name = "Segoe UI";

            var multiCases = new (string Name, RichEditTextDocument[] Docs, bool HasLink)[]
            {
                ("X2 reloaded-edited + Beta + Gamma", new[] { re, Typed("Beta"), Typed("Gamma") }, false),
                ("X4 bold + Red + go", new[] { boldCell, redCell, Typed("go") }, false),
                ("X5 link + Beta + Gamma", new[] { linkCell, Typed("Beta"), Typed("Gamma") }, true),
                ("X7 2x2 of bold cells", new[] { boldCell, boldCell, boldCell, boldCell }, false),
                ("Xfont Segoe-end + Red + Gamma", new[] { segoeCell, redCell, Typed("Gamma") }, false),
                ("S1 Turkish + Cyrillic + Greek + Japanese", new[] { Typed("\u00D6\u011Frenci \u015F\u0131k \u0131\u0130"), Typed("\u0420\u0443\u0441\u0441\u043A\u0438\u0439 \u0442\u0435\u043A\u0441\u0442"), Typed("\u0395\u03BB\u03BB\u03B7\u03BD\u03B9\u03BA\u03AC \u03B1\u03B2\u03B3"), Typed("\u65E5\u672C\u8A9E\u306E\u30C6\u30AD\u30B9\u30C8") }, false),
                ("S3 Chinese + Korean + Arabic + Hebrew", new[] { Typed("\u4E2D\u6587\u7B80\u4F53\u5B57"), Typed("\uD55C\uAD6D\uC5B4"), Typed("\u0645\u0631\u062D\u0628\u0627"), Typed("\u05E9\u05DC\u05D5\u05DD") }, false),
            };

            int ok = 0;
            var notes = new List<string>();
            foreach (var (name, docs, hasLink) in multiCases)
            {
                var rtfs = docs.Select(Rtf).ToArray();
                var fmts = docs.Select(Fmt).ToArray();
                var (page, table, c) = Table(1, docs.Length);
                for (int i = 0; i < docs.Length; i++) c[0, i].Rtf = rtfs[i];
                var list = Enumerable.Range(0, docs.Length).Select(i => c[0, i]).ToList();
                var richTry = TableOps.TryBuildRichMerge(list);
                var u = new UndoRedoManager();
                TableOps.MergeCells(page, table, list, u, "Lora");
                string merged = c[0, 0].Rtf;
                bool usedRich = richTry != null && merged == richTry;
                string wantReader = string.Join(" ", rtfs.Select(r => TableOps.RtfToPlainText(r).Trim()));
                string gotReader = TableOps.RtfToPlainText(merged);
                string wantEngine = string.Join(" ", docs.Select(d => Plain(d).Trim()));
                string gotEngine = LoadedPlain(merged);
                var fm = Fmt(Load(merged));
                bool counts = hasLink
                    ? merged.Contains("HYPERLINK \"https://example.com/x\"") && gotEngine == wantEngine
                    : gotEngine == wantEngine && fm.Bold == fmts.Sum(x => x.Bold) && fm.Italic == fmts.Sum(x => x.Italic) && fm.Coloured == fmts.Sum(x => x.Coloured);
                u.Undo(page);
                bool undoExact = Enumerable.Range(0, docs.Length).All(i => c[0, i].Rtf == rtfs[i]);
                if (usedRich && gotReader == wantReader && counts && undoExact) ok++;
                else notes.Add($"{name}: rich={usedRich} rdr={Esc(gotReader)}/{Esc(wantReader)} eng={Esc(gotEngine)}/{Esc(wantEngine)} fm={fm} undo={undoExact}");
            }
            Check("[E8.multi] F1(b): 3- and 4-cell rich merges (X2, X4, X5, X7, font-end, S1, S3) all use the rich join, keep every format/link/script, and Undo byte-exact",
                ok == multiCases.Length, $"{ok}/{multiCases.Length} {string.Join("; ", notes)}");
        }

        // F3 & picture ruling: real WinUIEdit InsertImage cell merged with one-line cell and two-paragraph cell, Undo, Redo, save/reload, CloneAsFreeBox, SVG/PDF exports
        {
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
            var imgDoc = Typed("pic x");
            var ras = new MemoryStream(png).AsRandomAccessStream();
            imgDoc.GetRange(4, 4).InsertImage(10, 10, 8, VerticalCharacterAlignment.Baseline, "img", ras);
            string imgRtf = Rtf(imgDoc);
            Check("[E8.pict.src] F3: WinUIEdit InsertImage produces a {\\pict ...} group with PNG hex, skipped by readers",
                imgRtf.Contains(@"{\pict") && imgRtf.Contains("89504e47") &&
                TableOps.RtfToPlainText(imgRtf) == "pic x" &&
                string.Concat(RtfRunParser.Parse(imgRtf, 16f, "Lora").SelectMany(l => l).Select(r => r.Text)) == "pic x",
                $"hasPict={imgRtf.Contains(@"{\pict")} rdr={Esc(TableOps.RtfToPlainText(imgRtf))}");

            var oneLine = Typed("Beta");
            var twoPara = Typed("L1\rL2");
            twoPara.GetRange(0, 2).CharacterFormat.Bold = FormatEffect.On;

            foreach (var (tag, otherDoc, wantEng, wantReader) in new[]
            {
                ("one-line", oneLine, "pic \uFFFCx Beta", "pic x Beta"),
                ("two-para", twoPara, "pic \uFFFCx L1\nL2", "pic x L1\nL2"),
            })
            {
                var (p, t, c) = Table(1, 2);
                c[0, 0].Rtf = imgRtf;
                c[0, 1].Rtf = Rtf(otherDoc);
                var s = new Surface(p); s.Rebuild();
                s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
                string merged = c[0, 0].Rtf;
                string eng = LoadedPlain(merged);
                string rdr = TableOps.RtfToPlainText(merged);
                var runs = TableOps.ParseCellRuns(p, c[0, 0], 16f, "Lora");
                string runPlain = string.Join("\n", runs.Select(l => string.Concat(l.Select(r => r.Text))));
                var reloaded = SaveReload(p);
                var rc = reloaded.Texts.Single(x => x.Id == c[0, 0].Id);
                var clone = c[0, 0].CloneAsFreeBox();
                var texts = runs.Where(l => l.Count > 0)
                    .Select(l => { var adj = l.Select(r => r with { Font = "QuillNoSuchFace" }).ToList(); return new PdfVectorText((float)c[0, 0].X, (float)c[0, 0].Y, 16f, "#141413", string.Concat(adj.Select(r => r.Text)), "QuillNoSuchFace", adj); })
                    .ToList();
                var vp = new PdfVectorPage(600, 400, 0, 0, "#FAF9F5", new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(), texts);
                string svg = HtmlSvgExporter.PageToSvg(vp);
                byte[] pdf = PdfExporter.CreateVector(new[] { vp });
                string pdfRaw = Encoding.Latin1.GetString(pdf);
                s.Undo();
                bool undoPict = c[0, 0].Rtf.Contains(@"{\pict") && LoadedPlain(c[0, 0].Rtf) == "pic \uFFFCx";
                s.Redo();
                bool redoPict = c[0, 0].Rtf.Contains(@"{\pict") && LoadedPlain(c[0, 0].Rtf) == wantEng;
                bool noHex = !eng.Contains("89504e47") && !rdr.Contains("89504e47") && !runPlain.Contains("89504e47") && !svg.Contains("89504e47") && !pdfRaw.Contains("89504e47");
                Check($"[E8.pict.{tag}] F3: engine InsertImage cell merged with {tag} cell keeps {{\\pict}} (rich path), survives Undo/Redo/save/CloneAsFreeBox, and emits zero hex in readers/SVG/PDF",
                    merged.Contains(@"{\pict") && eng == wantEng && rdr == wantReader && noHex &&
                    rc.Rtf == merged && clone.Rtf == merged && undoPict && redoPict,
                    $"pict={merged.Contains(@"{\pict")} eng={Esc(eng)} rdr={Esc(rdr)} noHex={noHex} u={undoPict} r={redoPict}");
            }
        }

        // F8, F9, F10 on WinUIEdit: C26 (glued font name), C2/C3 (\uc0/\uc2), C27 (no \deff) match the engine exactly
        {
            char bs = (char)92;
            var segDoc = Typed("Alpha seg");
            segDoc.GetRange(6, 9).CharacterFormat.Name = "Segoe UI";
            string glued = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset204Arial;}}\pard\f1\fs32 \'cf\'f0\'e8\'e2\'e5\'f2\par}";
            string mergedC26 = TableOps.BuildMergedRtf(new[] { new TextElement { Rtf = Rtf(segDoc), TableCol = 0 }, new TextElement { Rtf = glued, TableCol = 1 } }, new TextElement { Rtf = Rtf(segDoc) }, "Lora");
            string uc0 = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\uc0\pard\f0\fs32 A" + bs + "u1046 B\\par}";
            string uc2 = @"{\rtf1\ansi\deff0\uc2{\fonttbl{\f0 Lora;}}\pard\f0\fs32 a" + bs + @"u12354\'82\'a0b\par}";
            string noDeff = @"{\rtf1\ansi{\fonttbl{\f0\fnil\fcharset204 Arial;}}\pard\fs32 \'cf\'f0\par}";
            Check("[E8.minors] F8/F9/F10: C26 glued font name merge, C2/C3 \\uc0/\\uc2, and C27 no-\\deff all agree across WinUIEdit, RtfToPlainText and RtfRunParser",
                LoadedPlain(mergedC26) == "Alpha seg \u041F\u0440\u0438\u0432\u0435\u0442" &&
                LoadedPlain(uc0) == "A\u0416B" && TableOps.RtfToPlainText(uc0) == "A\u0416B" &&
                LoadedPlain(uc2) == "a\u3042b" && TableOps.RtfToPlainText(uc2) == "a\u3042b" &&
                LoadedPlain(noDeff) == "\u041F\u0440" &&
                string.Concat(RtfRunParser.Parse(noDeff, 16f, "Lora").SelectMany(l => l).Select(r => r.Text)) == "\u041F\u0440",
                $"c26={Esc(LoadedPlain(mergedC26))} uc0={Esc(LoadedPlain(uc0))} uc2={Esc(LoadedPlain(uc2))} c27={Esc(LoadedPlain(noDeff))}");
        }

        // Round 5 B1 & B2 on WinUIEdit: edge pictures, P2g Redo, NBSP/U+3000/\~ edges, legacy partner, fallback safety net, and P2j/P2k/P2l + leading spaces
        E8_Round5PicturesAndTrims();
    }

    static List<string> ExtractPictGroups(string? rtf)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(rtf)) return list;
        for (int i = 0; i < rtf.Length; i++)
        {
            if (rtf[i] == '\\' && i + 1 < rtf.Length)
            {
                if (rtf[i + 1] is '{' or '}' or '\\') { i++; continue; }
                if (i + 4 <= rtf.Length && string.CompareOrdinal(rtf, i + 1, "bin", 0, 3) == 0 &&
                    (i + 4 == rtf.Length || !char.IsAsciiLetter(rtf[i + 4])))
                {
                    int j = i + 4;
                    if (j < rtf.Length && rtf[j] == '-') j++;
                    int ds = j;
                    while (j < rtf.Length && char.IsAsciiDigit(rtf[j])) j++;
                    int n = j > ds && int.TryParse(rtf.AsSpan(i + 4, j - (i + 4)), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) ? Math.Max(0, v) : 0;
                    if (j < rtf.Length && rtf[j] == ' ') j++;
                    i = Math.Min(rtf.Length - 1, j + n - 1);
                    continue;
                }
            }
            if (rtf[i] == '{' && i + 6 <= rtf.Length && string.CompareOrdinal(rtf, i, "{\\pict", 0, 6) == 0 &&
                (i + 6 == rtf.Length || !char.IsAsciiLetter(rtf[i + 6])))
            {
                int depth = 0, ge = -1;
                for (int k = i; k < rtf.Length; k++)
                {
                    if (rtf[k] == '\\' && k + 1 < rtf.Length)
                    {
                        if (rtf[k + 1] is '{' or '}' or '\\') { k++; continue; }
                        if (k + 4 <= rtf.Length && string.CompareOrdinal(rtf, k + 1, "bin", 0, 3) == 0 &&
                            (k + 4 == rtf.Length || !char.IsAsciiLetter(rtf[k + 4])))
                        {
                            int j = k + 4;
                            if (j < rtf.Length && rtf[j] == '-') j++;
                            int ds = j;
                            while (j < rtf.Length && char.IsAsciiDigit(rtf[j])) j++;
                            int n = j > ds && int.TryParse(rtf.AsSpan(k + 4, j - (k + 4)), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) ? Math.Max(0, v) : 0;
                            if (j < rtf.Length && rtf[j] == ' ') j++;
                            k = Math.Min(rtf.Length - 1, j + n - 1);
                            continue;
                        }
                    }
                    if (rtf[k] == '{') depth++;
                    else if (rtf[k] == '}' && --depth == 0) { ge = k; break; }
                }
                if (ge >= 0) { list.Add(rtf[i..(ge + 1)]); i = ge; }
            }
        }
        return list;
    }

    static int CountEnginePics(string rtf) => LoadedPlain(rtf).Count(ch => ch == '\uFFFC');

    static void E8_Round5PicturesAndTrims()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
        string MakePicRtf(string text, int insertAt, int boldStart = -1, int boldEnd = -1)
        {
            var doc = Typed(text);
            if (boldStart >= 0 && boldEnd > boldStart)
                doc.GetRange(boldStart, boldEnd).CharacterFormat.Bold = FormatEffect.On;
            var ras = new MemoryStream(png).AsRandomAccessStream();
            doc.GetRange(insertAt, insertAt).InsertImage(10, 10, 8, VerticalCharacterAlignment.Baseline, "img", ras);
            return Rtf(doc);
        }

        string picCaptionRtf = MakePicRtf(" caption", 0, 1, 8);   // [pic] caption (caption bold)
        string figPicRtf = MakePicRtf("Figure 1 ", 9, 0, 6);      // Figure 1 [pic] (Figure bold)
        string picOnlyRtf = MakePicRtf("", 0);                    // [pic]
        string betaRtf = Rtf(Typed("Beta"));
        string nbspEndRtf = Rtf(Typed("Beta\u00A0"));
        string nbspStartRtf = Rtf(Typed("\u00A0Beta"));
        string u3000EndRtf = Rtf(Typed("Beta\u3000"));
        string tildeEndRtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\~\par}";

        bool VerifyPicMerge(string label, string r0, string r1, string wantEng, bool requireRich, int wantBold, out string detail)
        {
            var srcPicts = ExtractPictGroups(r0).Concat(ExtractPictGroups(r1)).ToList();
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = r0;
            c[0, 1].Rtf = r1;
            var s = new Surface(p); s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            string merged = c[0, 0].Rtf;
            var mPicts = ExtractPictGroups(merged);
            int mEngPics = CountEnginePics(merged);
            string mEng = LoadedPlain(merged);
            int mBold = Fmt(Load(merged)).Bold;

            var re = SaveReload(p);
            var rc = re.Texts.Single(x => x.Id == c[0, 0].Id);
            var rePicts = ExtractPictGroups(rc.Rtf);
            int reEngPics = CountEnginePics(rc.Rtf);

            s.Undo();
            var uPicts = ExtractPictGroups(c[0, 0].Rtf).Concat(ExtractPictGroups(c[0, 1].Rtf)).ToList();
            bool undoExact = c[0, 0].Rtf == r0 && c[0, 1].Rtf == r1 && uPicts.SequenceEqual(srcPicts);

            s.Redo();
            string redoMerged = c[0, 0].Rtf;
            var redoPicts = ExtractPictGroups(redoMerged);
            int redoEngPics = CountEnginePics(redoMerged);
            var re2 = SaveReload(p);
            var rc2 = re2.Texts.Single(x => x.Id == c[0, 0].Id);
            var re2Picts = ExtractPictGroups(rc2.Rtf);

            bool ok = srcPicts.Count > 0 &&
                      mPicts.SequenceEqual(srcPicts) && mEngPics == srcPicts.Count && mEng == wantEng &&
                      (!requireRich || mBold >= wantBold) &&
                      rePicts.SequenceEqual(srcPicts) && reEngPics == srcPicts.Count &&
                      undoExact &&
                      redoPicts.SequenceEqual(srcPicts) && redoEngPics == srcPicts.Count &&
                      re2Picts.SequenceEqual(srcPicts);
            detail = $"{label}: pics={mEngPics}/{srcPicts.Count} same={mPicts.SequenceEqual(srcPicts)} eng={Esc(mEng)}/{Esc(wantEng)} bold={mBold}/{wantBold} save={rePicts.SequenceEqual(srcPicts)} u={undoExact} r={redoPicts.SequenceEqual(srcPicts)}";
            return ok;
        }

        // B1(a): [pic] caption and Figure 1 [pic], picture cell first and second
        {
            var fails = new List<string>();
            var cases = new[]
            {
                ("P2a [pic] caption + Beta", picCaptionRtf, betaRtf, "\uFFFC caption Beta", true, 7),
                ("P2b Figure 1 [pic] + Beta", figPicRtf, betaRtf, "Figure 1 \uFFFC Beta", true, 6),
                ("P2c Beta + [pic] caption", betaRtf, picCaptionRtf, "Beta \uFFFC caption", true, 7),
                ("P2d Beta + Figure 1 [pic]", betaRtf, figPicRtf, "Beta Figure 1 \uFFFC", true, 6),
            };
            foreach (var (lbl, r0, r1, want, rich, b) in cases)
                if (!VerifyPicMerge(lbl, r0, r1, want, rich, b, out string d)) fails.Add(d);
            Check("[E8.pict.edge] B1: '[pic] caption' and 'Figure 1 [pic]' (first and second) keep rich bold, picture count, and byte-identical {\\pict} across merge, Undo, Redo, and save+reload",
                fails.Count == 0, string.Join(" | ", fails));
        }

        // B1(b): picture next to NBSP, U+3000, and \~ edges (PF1-PF4, PF7)
        {
            var fails = new List<string>();
            var cases = new[]
            {
                ("PF1 pic + NBSP-end", picCaptionRtf, nbspEndRtf, "\uFFFC caption Beta", true, 7),
                ("PF2 pic + U+3000-end", picCaptionRtf, u3000EndRtf, "\uFFFC caption Beta", true, 7),
                ("PF3 pic + NBSP-start", picCaptionRtf, nbspStartRtf, "\uFFFC caption Beta", true, 7),
                ("PF4 NBSP-end + pic-only", nbspEndRtf, picOnlyRtf, "Beta \uFFFC", true, 0),
                ("PF7 pic + tilde-end", picCaptionRtf, tildeEndRtf, "\uFFFC caption Beta", true, 7),
            };
            foreach (var (lbl, r0, r1, want, rich, b) in cases)
                if (!VerifyPicMerge(lbl, r0, r1, want, rich, b, out string d)) fails.Add(d);
            Check("[E8.pict.ws] B1: picture cell merged with NBSP, U+3000, or \\~ edge keeps picture count and byte-identical {\\pict} across merge, Undo, Redo, and save+reload",
                fails.Count == 0, string.Join(" | ", fails));
        }

        // B1(c): picture cell + legacy plain-text cell in either order (A2L, kills V10 & V13)
        {
            var fails = new List<string>();
            if (!VerifyPicMerge("A2L pic + legacy", picCaptionRtf, "LegacyBeta", "\uFFFC caption LegacyBeta", true, 7, out string d1)) fails.Add(d1);
            if (!VerifyPicMerge("A2L legacy + pic", "LegacyAlpha", figPicRtf, "LegacyAlpha Figure 1 \uFFFC", true, 6, out string d2)) fails.Add(d2);
            Check("[E8.pict.legacy] B1/V10: picture cell + legacy plain-text cell (either order) keeps rich bold, picture count, and byte-identical {\\pict} across merge, Undo, Redo, and save+reload",
                fails.Count == 0, string.Join(" | ", fails));
        }

        // B1(d): P2g — picture-only + Beta -> merge -> type ' Gamma' -> toolbar Undo -> toolbar REDO -> Undo -> save+reload
        {
            var srcPicts = ExtractPictGroups(picOnlyRtf);
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = picOnlyRtf;
            c[0, 1].Rtf = betaRtf;
            var s = new Surface(p); s.Rebuild();
            s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
            var m1Picts = ExtractPictGroups(c[0, 0].Rtf);
            int m1Eng = CountEnginePics(c[0, 0].Rtf);
            var re1 = SaveReload(p);
            var re1Picts = ExtractPictGroups(re1.Texts.Single(x => x.Id == c[0, 0].Id).Rtf);

            s.Type(c[0, 0], " Gamma");
            s.Undo();
            var u1Picts = ExtractPictGroups(c[0, 0].Rtf);
            int u1Eng = CountEnginePics(c[0, 0].Rtf);
            string u1Text = LoadedPlain(c[0, 0].Rtf);

            s.Redo();
            var r1Picts = ExtractPictGroups(c[0, 0].Rtf);
            int r1Eng = CountEnginePics(c[0, 0].Rtf);
            string r1Text = LoadedPlain(c[0, 0].Rtf);
            var re2 = SaveReload(p);
            var re2Picts = ExtractPictGroups(re2.Texts.Single(x => x.Id == c[0, 0].Id).Rtf);
            int re2Eng = CountEnginePics(re2.Texts.Single(x => x.Id == c[0, 0].Id).Rtf);

            s.Undo();
            var u2Picts = ExtractPictGroups(c[0, 0].Rtf);
            int u2Eng = CountEnginePics(c[0, 0].Rtf);

            Check("[E8.pict.P2g] B1: picture-only + Beta -> merge -> type ' Gamma' -> Undo -> Redo -> save+reload keeps picture count=1 and byte-identical {\\pict} at every step",
                srcPicts.Count == 1 &&
                m1Eng == 1 && m1Picts.SequenceEqual(srcPicts) && re1Picts.SequenceEqual(srcPicts) &&
                u1Eng == 1 && u1Picts.SequenceEqual(srcPicts) && u1Text == "\uFFFC Gamma" &&
                r1Eng == 1 && r1Picts.SequenceEqual(srcPicts) && r1Text == "\uFFFC Gamma Beta" &&
                re2Eng == 1 && re2Picts.SequenceEqual(srcPicts) &&
                u2Eng == 1 && u2Picts.SequenceEqual(srcPicts),
                $"m1={m1Eng} u1={u1Eng}({Esc(u1Text)}) r1={r1Eng}({Esc(r1Text)}) re2={re2Eng} u2={u2Eng}");
        }

        // B1(e): Merge safety net on real WinUIEdit picture cell when rich merge is refused (\uc2 mismatch, unbalanced braces, bad header)
        {
            var fails = new List<string>();
            string uc2Partner = @"{\rtf1\ansi\deff0\uc2{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}";
            string unbalPartner = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 {Beta\par}";
            string badHdrPartner = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta";
            if (!VerifyPicMerge("fallback uc2", picCaptionRtf, uc2Partner, "\uFFFC caption Beta", false, 0, out string df1)) fails.Add(df1);
            if (!VerifyPicMerge("fallback unbal", picCaptionRtf, unbalPartner, "\uFFFC caption Beta", false, 0, out string df2)) fails.Add(df2);
            if (!VerifyPicMerge("fallback badHdr", picCaptionRtf, badHdrPartner, "\uFFFC caption Beta", false, 0, out string df3)) fails.Add(df3);
            Check("[E8.pict.fallback] B1 safety net: WinUIEdit picture cell + \\ucN mismatch / unbalanced braces / unsplit header keeps picture count=1 and byte-identical {\\pict} through merge, Undo, Redo, and save+reload",
                fails.Count == 0, string.Join(" | ", fails));
        }

        // B2: P2j, P2k, P2l + NBSP and U+3000 at START of cell (and U+2003) — all take rich path and keep every bold, colour and link char
        {
            var red = WColor.FromArgb(255, 200, 30, 30);
            RichEditTextDocument StyledWord(string text, int boldStart, int boldEnd, bool withRed = true)
            {
                var d = Typed(text);
                d.GetRange(boldStart, boldEnd).CharacterFormat.Bold = FormatEffect.On;
                if (withRed) d.GetRange(boldStart, boldEnd).CharacterFormat.ForegroundColor = red;
                return d;
            }
            var dLinkEndNbsp = Typed("see link\u00A0");
            try { dLinkEndNbsp.GetRange(4, 8).Link = "\"https://example.com/x\""; } catch { }
            var dLinkStartNbsp = Typed("\u00A0see link");
            try { dLinkStartNbsp.GetRange(5, 9).Link = "\"https://example.com/y\""; } catch { }

            var trimCases = new (string Name, RichEditTextDocument A, RichEditTextDocument B, string WantPlain, int WantBold, int WantCol, string? WantLink)[]
            {
                ("P2j bold+NBSP-end + Beta", StyledWord("Bold\u00A0", 0, 4), Typed("Beta"), "Bold Beta", 4, 4, null),
                ("P2k bold+U+3000-end + Beta", StyledWord("Bold\u3000", 0, 4), Typed("Beta"), "Bold Beta", 4, 4, null),
                ("P2l Beta + link+NBSP-end", Typed("Beta"), dLinkEndNbsp, "Beta see link", 0, 0, "https://example.com/x"),
                ("NBSP-start+bold + Beta", StyledWord("\u00A0Bold", 1, 5), Typed("Beta"), "Bold Beta", 4, 4, null),
                ("U+3000-start+bold + Beta", StyledWord("\u3000Bold", 1, 5), Typed("Beta"), "Bold Beta", 4, 4, null),
                ("U+2003-edges+bold + Beta", StyledWord("\u2003Bold\u2003", 1, 5), Typed("Beta"), "Bold Beta", 4, 4, null),
                ("Beta + NBSP-start+link", Typed("Beta"), dLinkStartNbsp, "Beta see link", 0, 0, "https://example.com/y"),
            };

            var bad = new List<string>();
            foreach (var (name, da, db, wantPlain, wantBold, wantCol, wantLink) in trimCases)
            {
                string ra = Rtf(da), rb = Rtf(db);
                var (p, t, c) = Table(1, 2);
                c[0, 0].Rtf = ra; c[0, 1].Rtf = rb;
                string? richTry = TableOps.TryBuildRichMerge(new[] { c[0, 0], c[0, 1] });
                var u = new UndoRedoManager();
                TableOps.MergeCells(p, t, new[] { c[0, 0], c[0, 1] }, u, "Lora");
                string merged = c[0, 0].Rtf;
                bool usedRich = richTry != null && merged == richTry;
                var fm = Fmt(Load(merged));
                string gotPlain = TableOps.RtfToPlainText(merged);
                bool linkOk = wantLink == null || merged.Contains($"HYPERLINK \"{wantLink}\"");
                bool fmtOk = wantLink != null ? linkOk : (fm.Bold == wantBold && fm.Coloured == wantCol);
                u.Undo(p);
                bool undoOk = c[0, 0].Rtf == ra && c[0, 1].Rtf == rb;
                if (!usedRich || gotPlain != wantPlain || !fmtOk || !undoOk)
                    bad.Add($"{name}(rich={usedRich},plain={Esc(gotPlain)}/{Esc(wantPlain)},fm={fm},link={linkOk},u={undoOk})");
            }
            Check("[E8.trim] B2: P2j/P2k/P2l plus NBSP, U+3000 and U+2003 at cell start/end all take the rich path and keep every bold, colour and link character",
                bad.Count == 0, string.Join(" ; ", bad));
        }

        // B3: Padlocked table cell is skipped by LayerPick.Lasso (ignoreLocked=true), counts as locked when caught (ignoreLocked=false), and typing in it still works
        {
            var (p, t, c) = Table(1, 2);
            c[0, 0].Rtf = Rtf(Typed("LockedCell"));
            c[0, 1].Rtf = Rtf(Typed("Other"));
            t.Locked = true;
            var tIgn = new List<TextElement>();
            var tAll = new List<TextElement>();
            LayerPick.Lasso(p, true, LayerScope.AllLayers, null, _ => false, null, _ => false, x => ReferenceEquals(x, c[0, 0]), new List<PenStroke>(), new List<ShapeElement>(), tIgn);
            LayerPick.Lasso(p, false, LayerScope.AllLayers, null, _ => false, null, _ => false, x => ReferenceEquals(x, c[0, 0]), new List<PenStroke>(), new List<ShapeElement>(), tAll);
            var s = new Surface(p); s.Rebuild();
            s.Type(c[0, 0], " typed");
            s.FlushTexts();
            Check("[E8.padlock.cell] B3: padlocked table cell is skipped by lasso (ignoreLocked=true), counts as locked when caught (ignoreLocked=false), and typing in it still works",
                tIgn.Count == 0 && tAll.Count == 1 && LayerPick.IsTextLocked(p, c[0, 0]) && LoadedPlain(c[0, 0].Rtf) == "LockedCell typed",
                $"ign={tIgn.Count} all={tAll.Count} locked={LayerPick.IsTextLocked(p, c[0, 0])} text={Esc(LoadedPlain(c[0, 0].Rtf))}");
        }

        // m1 (soft line break ruling 2026-11-24): A1 ends with Shift+Enter (\line) -> merge, type at end, Undo -> typing lands AFTER \line
        {
            var fails = new List<string>();
            foreach (var typed in new[] { " Gamma", " \U0001F600" })
            {
                var (p, t, c) = Table(1, 2);
                c[0, 0].Rtf = Rtf(Typed("Alpha\u000B"));
                c[0, 1].Rtf = Rtf(Typed("Beta"));
                var s = new Surface(p); s.Rebuild();
                s.Merge(t, new List<TextElement> { c[0, 0], c[0, 1] });
                s.Type(c[0, 0], typed);
                s.Undo();
                string gotA = LoadedPlain(c[0, 0].Rtf);
                string gotB = LoadedPlain(c[0, 1].Rtf);
                string wantA = "Alpha\u000B" + typed;
                if (gotA != wantA || gotB != "Beta")
                    fails.Add($"typed={Esc(typed)} gotA={Esc(gotA)} wantA={Esc(wantA)} gotB={Esc(gotB)}");
            }
            Check("[E8.softbreak] m1: when A1 ends with Shift+Enter (\\line), typing at the end of a merged cell then Undo puts typing AFTER the soft break",
                fails.Count == 0, string.Join(" ; ", fails));
        }
    }
    // ---------------- E5 ----------------
    static string Signature(NotePage p, ShapeElement table)
    {
        return string.Join(",", p.Texts.Where(t => t.TableId == table.Id).OrderBy(t => t.TableRow).ThenBy(t => t.TableCol)
            .Select(t => $"({t.TableRow},{t.TableCol}:{t.CellColSpan}x{t.CellRowSpan})"));
    }
    static (bool Ok, string Why) Invariants(NotePage p, ShapeElement table)
    {
        var cells = p.Texts.Where(t => t.TableId == table.Id).ToList();
        if (cells.Select(c => c.Id).Distinct().Count() != cells.Count) return (false, "duplicate ids");
        if (cells.Distinct().Count() != cells.Count) return (false, "same object twice");
        var cover = new int[table.TRows, table.TCols];
        foreach (var c in cells)
            for (int r = c.TableRow; r < c.TableRow + Math.Max(1, c.CellRowSpan); r++)
                for (int k = c.TableCol; k < c.TableCol + Math.Max(1, c.CellColSpan); k++)
                    if (r < table.TRows && k < table.TCols) cover[r, k]++;
        for (int r = 0; r < table.TRows; r++)
            for (int k = 0; k < table.TCols; k++)
                if (cover[r, k] != 1) return (false, $"slot ({r},{k}) covered {cover[r, k]}x");
        return (true, "");
    }
    static NotePage SaveReload(NotePage page)
    {
        LibraryStore.EnableSaving();
        var lib = new Library();
        var nb = new Notebook { Name = "nb" };
        var sec = new Section { Name = "s" };
        sec.Pages.Add(page);
        nb.Sections.Add(sec);
        lib.Notebooks.Add(nb);
        LibraryStore.Save(lib);
        LibraryStore.Flush();
        return LibraryStore.Load().Notebooks.Single().Sections.Single().Pages.Single(x => x.Id == page.Id);
    }

    static void E5_SplitMergeSequences()
    {
        Console.WriteLine("=== E5. Merge / split / undo / redo sequences, invariants and save+reload each step ===");
        void Step(string name, NotePage page, ShapeElement table)
        {
            var (ok, why) = Invariants(page, table);
            var re = SaveReload(page);
            var reTable = re.Shapes.Single(s => s.Id == table.Id);
            var (ok2, why2) = Invariants(re, reTable);
            bool same = Signature(re, reTable) == Signature(page, table);
            Check($"[E5] {name}: one cell per slot, distinct ids, survives save+reload", ok && ok2 && same,
                $"{Signature(page, table)} {why} {why2}");
        }
        {
            var (page, table, c) = Table(2, 2);
            c[0, 0].Rtf = Rtf(Typed("TL"));
            var u = new UndoRedoManager();
            TableOps.MergeCells(page, table, page.Texts.ToList(), u, "Lora"); Step("2x2 merge all", page, table);
            TableOps.SplitCell(page, table, new[] { c[0, 0] }, u); Step("split", page, table);
            u.Undo(page); Step("undo split", page, table);
            u.Undo(page); Step("undo merge", page, table);
            u.Redo(page); Step("redo merge", page, table);
            u.Redo(page); Step("redo split", page, table);
            u.Undo(page); u.Undo(page); Step("undo x2 again", page, table);
        }
        {
            var (page, table, c) = Table(3, 3);
            var u = new UndoRedoManager();
            TableOps.MergeCells(page, table, new[] { c[0, 0], c[0, 1] }, u, "Lora"); Step("3x3 merge (0,0)+(0,1)", page, table);
            bool refusedNonRect = !TableOps.MergeCells(page, table, new[] { c[0, 0], c[1, 1] }, u, "Lora");
            Check("[E5] non-rectangular merge (1x2 + (1,1) missing (1,0)) is refused", refusedNonRect);
            TableOps.MergeCells(page, table, new[] { c[0, 0], c[1, 0], c[1, 1] }, u, "Lora"); Step("merge 1x2 with (1,0)+(1,1) -> 2x2", page, table);
            TableOps.SplitCell(page, table, new[] { c[0, 0] }, u); Step("split the 2x2", page, table);
            var created = page.Texts.Where(t => t.TableId == table.Id && t.TableRow == 1 && t.TableCol <= 1).ToList();
            TableOps.MergeCells(page, table, created, u, "Lora"); Step("merge two created cells", page, table);
            u.Undo(page); u.Undo(page); u.Undo(page); u.Undo(page); Step("undo x4", page, table);
            u.Redo(page); u.Redo(page); u.Redo(page); u.Redo(page); Step("redo x4", page, table);
        }
        {
            var (page, table, c) = Table(3, 3);
            var u = new UndoRedoManager();
            TableOps.MergeCells(page, table, new[] { c[1, 0], c[2, 0] }, u, "Lora"); Step("merge (1,0)+(2,0)", page, table);
            bool refusedTouch = !TableOps.MergeCells(page, table, new[] { c[0, 0], c[1, 1] }, u, "Lora");
            Check("[E5] non-rectangular merge ((0,0)+(1,1)) is refused", refusedTouch);
            TableOps.MergeCells(page, table, new[] { c[0, 0], c[0, 1], c[1, 0], c[1, 1], c[2, 1] }, u, "Lora"); Step("merge full 3x2 rectangle including 2-row cell", page, table);
            u.Undo(page); Step("undo", page, table);
            u.Undo(page); Step("undo", page, table);
        }
    }

    // ---------------- E6 ----------------
    static void E6_ControlsAndWiring()
    {
        Console.WriteLine("=== E6. Controls and Surface Wiring ===");
        string tr = "Öğrenci şık ıİ ğĞŞ çÇ {x} a\\b";
        Check("[E6a] PlainTextToRtf(correct Turkish text) is read back exactly by the engine",
            LoadedPlain(TableOps.PlainTextToRtf(tr, "Lora", 16f)) == tr,
            Esc(LoadedPlain(TableOps.PlainTextToRtf(tr, "Lora", 16f))));

        {
            var page = new NotePage { Name = "ctl" };
            var x = new TextElement { X = 10, Y = 10, Width = 200, Rtf = Rtf(Typed("Keep")) };
            page.Texts.Add(x);
            var s = new Surface(page);
            s.Rebuild();
            var y = new TextElement { X = 10, Y = 200, Width = 200, Rtf = Rtf(Typed("Added")) };
            s.UndoManager.Push(new AddTextAction(y), page);
            s.Rebuild();
            s.Type(x, " me");
            s.Undo();
            Check("[E6b.branch] Undo of an Add-text with typing live in another box: typing kept, added box gone",
                ModelPlain(x).Contains("Keep me") && !page.Texts.Contains(y), Esc(ModelPlain(x)));
        }

        // Focus selection retention: focusing a text box outside _selTexts clears _selTexts ONLY, keeping strokes and shapes selected
        {
            var (page, table, cells) = Table(2, 2);
            var stroke = new PenStroke();
            page.Strokes.Add(stroke);
            var s = new Surface(page);
            s.Rebuild();
            s.SelectTableRow(table, 0);
            Check("[E6d] SelectTableRow selects row-0 cells, clears ActiveTextBox, and raises ActiveTextChanged(null)",
                s.SelTexts.Count == 2 && s.ActiveTextBox == null && s.ActiveTextChangedNullCount == 1);
            s.SelStrokes.Add(stroke);
            s.SelShapes.Add(table);
            s.Reach(cells[0, 0]); // inside SelTexts -> SelTexts kept
            bool keptInside = s.SelTexts.Count == 2 && s.SelStrokes.Count == 1 && s.SelShapes.Count == 1;
            var resolvedFromSel = s.GetSelectedTableCells(table);
            s.Reach(cells[1, 1]); // outside SelTexts -> SelTexts cleared, strokes & shapes preserved!
            bool clearedOnlyTextsOutside = s.SelTexts.Count == 0 && s.SelStrokes.Count == 1 && s.SelShapes.Count == 1;
            var resolvedFromActive = s.GetSelectedTableCells(table);
            Check("[E6e] Focusing inside _selTexts keeps selection; focusing outside clears _selTexts only (preserving strokes/shapes) and resolves ActiveTextBox cell",
                keptInside && clearedOnlyTextsOutside &&
                resolvedFromSel.Count == 2 && resolvedFromActive.Count == 1 && resolvedFromActive[0] == cells[1, 1]);
        }

        // Verify InkSurface.cs delegates to TableOps and uses display-only FontWeight:
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "Quill", "Controls", "InkSurface.cs")))
                dir = dir.Parent;
            if (dir != null)
            {
                string ink = File.ReadAllText(Path.Combine(dir.FullName, "src", "Quill", "Controls", "InkSurface.cs"));
                var fails = TableOpsSourceCheck.SourceCheck.Failures(ink, out int methods, out int statements);
                Check("[E6f] InkSurface.cs wiring, exact and method-scoped (the same table as TableOpsProof [5a]): every table call stands once, whole and in order in its own method",
                    fails.Count == 0 && !ink.Contains("StampHeaderBold"),
                    fails.Count == 0 ? $"{methods} methods, {statements} statements" : string.Join(", ", fails));
            }
        }
    }

    // ---------------- E10 ----------------
    static void E10_RowHeightAndRefit()
    {
        Console.WriteLine("=== E10. Round 7: proportional resize with row spans & post-layout row re-fit ===");

        // 1. Proportional resize floor with multi-row merged cells measured by real WinUIEdit.dll
        {
            var (page, table, cells) = Table(2, 2);
            table.TRowH = new List<double> { 120.0, 120.0 };
            table.H = 240.0;
            TableOps.SyncTableCellsToGrid(page, table);
            var s = new Surface(page);
            s.Rebuild();
            s.Merge(table, new List<TextElement> { cells[0, 0], cells[1, 0] });
            // Put 7 explicit lines into the 2-row merged cell so its real engine height exceeds 1 row (~160+ DIP)
            cells[0, 0].Rtf = Rtf(Typed("Line 1\rLine 2\rLine 3\rLine 4\rLine 5\rLine 6\rLine 7"));
            s.Rebuild();

            double mergedNeed = s.CellRequiredHeight(cells[0, 0]);
            double minFloor = s.TableResizeMinHeight(table);
            // Attempt to shrink the table height all the way down to 50 via corner resize (same width)
            s.CornerResizeTable(table, table.W, 50.0);
            var rhAfter = TableOps.TableRowHeights(table);
            double spanSumAfter = rhAfter[0] + rhAfter[1];
            bool spanNotClipped =
                mergedNeed > 120.0 &&
                minFloor + 0.5 >= mergedNeed &&
                spanSumAfter + 0.5 >= mergedNeed;
            Check("[E10.span.resize] Proportional corner resize with a 2-row merged cell never shrinks the spanned rows below the cell's real engine text height",
                spanNotClipped,
                $"mergedNeed={mergedNeed:F1} minFloor={minFloor:F1} afterRows=({rhAfter[0]:F1},{rhAfter[1]:F1}) sum={spanSumAfter:F1}");
        }

        // 2. Corner drag that narrows columns and re-wraps text grows affected rows, preserves taller user-set rows, and undoes/redoes cleanly
        {
            var (page, table, cells) = Table(2, 2);
            table.TColW = new List<double> { 320.0, 320.0 };
            table.TRowH = new List<double> { 56.0, 130.0 }; // row 0 fits 1 line; row 1 has a saved tall height set by the user
            table.W = 640.0;
            table.H = 186.0;
            TableOps.SyncTableCellsToGrid(page, table);
            cells[0, 0].Rtf = Rtf(Typed("Alpha Beta Gamma"));
            cells[1, 0].Rtf = Rtf(Typed("Short"));
            var s = new Surface(page);
            s.Rebuild();
            double hBeforeWrap = s.CellRequiredHeight(cells[0, 0]);

            // Narrow width via corner drag from 640 -> 170 so column 0 shrinks to 85 (wrapW ~ 57) and wraps across several lines
            s.CornerResizeTable(table, 170.0, 186.0);
            double hAfterWrap = s.CellRequiredHeight(cells[0, 0]);
            var rhNarrow = TableOps.TableRowHeights(table);
            bool grewRow0 = hBeforeWrap <= 56.5 && hAfterWrap > hBeforeWrap + 15.0 && rhNarrow[0] + 0.5 >= hAfterWrap;
            bool keptUserTallRow1 = Math.Abs(rhNarrow[1] - 130.0) < 0.5;

            s.Undo();
            var rhUndone = TableOps.TableRowHeights(table);
            bool undoRestored = Math.Abs(table.W - 640.0) < 0.5 && Math.Abs(rhUndone[0] - 56.0) < 0.5 && Math.Abs(rhUndone[1] - 130.0) < 0.5;

            s.Redo();
            var rhRedone = TableOps.TableRowHeights(table);
            bool redoRestored = Math.Abs(table.W - 170.0) < 0.5 && rhRedone[0] + 0.5 >= hAfterWrap && Math.Abs(rhRedone[1] - 130.0) < 0.5;

            Check("[E10.refit.corner] Corner drag that re-wraps text grows row 0 to fit, keeps row 1's taller saved height, and undoes/redoes in 1 step",
                grewRow0 && keptUserTallRow1 && undoRestored && redoRestored,
                $"before={hBeforeWrap:F1} after={hAfterWrap:F1} narrow=({rhNarrow[0]:F1},{rhNarrow[1]:F1}) undo=({rhUndone[0]:F1},{rhUndone[1]:F1}) redo=({rhRedone[0]:F1},{rhRedone[1]:F1})");
        }

        // 3. Narrowing a column with its divider grows wrapped rows (without inflating compact empty rows or shrinking tall rows), plus Undo/Redo re-fit
        {
            var (page, table, cells) = Table(3, 2);
            table.TColW = new List<double> { 260.0, 140.0 };
            table.TRowH = new List<double> { 44.0, 120.0, 18.0 }; // row 1 tall user-set; row 2 compact saved empty row
            table.W = 400.0;
            table.H = 182.0;
            TableOps.SyncTableCellsToGrid(page, table);
            cells[0, 0].Rtf = Rtf(Typed("Narrowing this column divider wraps these words onto several lines"));
            cells[1, 0].Rtf = Rtf(Typed("One word"));
            // row 2 is completely empty ("") -> must keep its compact saved 18.0 height
            var s = new Surface(page);
            s.Rebuild();

            s.DragColumnDivider(table, 0, 80.0);
            double wrappedNeed = s.CellRequiredHeight(cells[0, 0]);
            var rhDiv = TableOps.TableRowHeights(table);
            bool divOk =
                rhDiv[0] + 0.5 >= wrappedNeed && rhDiv[0] > 60.0 &&
                Math.Abs(rhDiv[1] - 120.0) < 0.5 &&
                Math.Abs(rhDiv[2] - 18.0) < 0.5;

            // Now test Undo/Redo of a layout step when text was typed AFTER widening:
            // First undo back to 260, then drag narrower to 80, widen to 280, type long text at 280 (stays 1 line = 44), then Undo the widening!
            s.Undo();
            var (page2, table2, cells2) = Table(1, 2);
            table2.TColW = new List<double> { 80.0, 140.0 };
            table2.TRowH = new List<double> { 44.0 };
            table2.W = 220.0;
            table2.H = 44.0;
            TableOps.SyncTableCellsToGrid(page2, table2);
            var s2 = new Surface(page2);
            s2.Rebuild();
            // Widen column 0 to 320 first
            s2.DragColumnDivider(table2, 0, 320.0);
            // Type text that fits on 1 line at colW=320, so row 0 stays 44
            s2.Type(cells2[0, 0], "Typed while column zero was wide enough for one single line");
            s2.FlushTexts();
            double hAt320 = s2.CellRequiredHeight(cells2[0, 0]);
            // Undo the widening back to colW=80: restored rowH is 44, so post-Undo re-fit MUST grow row 0 to fit the wrapped text without clearing Redo!
            s2.Undo();
            double hAt80 = s2.CellRequiredHeight(cells2[0, 0]);
            var rhAfterUndo = TableOps.TableRowHeights(table2);
            bool undoRefitOk =
                s2.UndoManager.CanRedo &&
                hAt80 > hAt320 + 15.0 &&
                rhAfterUndo[0] + 0.5 >= hAt80;
            s2.Redo();
            var rhAfterRedo = TableOps.TableRowHeights(table2);
            bool redoRefitOk = Math.Abs(TableOps.TableColWidths(table2)[0] - 320.0) < 0.5 && rhAfterRedo[0] + 0.5 >= hAt320;

            Check("[E10.refit.divider_undoredo] Narrowing a column divider and Undoing/Redoing a layout step both grow wrapped rows while preserving saved heights and Redo stack",
                divOk && undoRefitOk && redoRefitOk,
                $"div=({rhDiv[0]:F1},{rhDiv[1]:F1},{rhDiv[2]:F1} need={wrappedNeed:F1}) undoRefit={rhAfterUndo[0]:F1}>={hAt80:F1} canRedo={s2.UndoManager.CanRedo}");
        }

        // 4. Delete and Cut on a cell selection clear contents in live WinUIEdit cells, keep cells typable at once, copy-first on Cut, and Undo/Redo cleanly
        {
            var (page, table, cells) = Table(2, 2);
            cells[0, 0].Rtf = Rtf(Typed("KeepMe"));
            cells[0, 1].Rtf = Rtf(Typed("AlsoMe"));
            cells[1, 0].Rtf = Rtf(Typed("RowTwo"));
            var s = new Surface(page);
            s.Rebuild();

            // Select row 0 and press Delete (FlushAndDisarm -> ClearTableCellsAction -> ClearSelection -> Rebuild)
            s.SelectTableRow(table, 0);
            s.FlushAndDisarm();
            s.UndoManager.Push(TableOps.BuildDeleteOrClearSelectionAction(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), s.SelTexts.ToList()), page);
            s.SelTexts.Clear();
            s.Rebuild();

            bool delKeptCells = page.Texts.Count == 4 && page.Texts.Contains(cells[0, 0]) && page.Texts.Contains(cells[0, 1]) &&
                                cells[0, 0].Rtf == "" && cells[0, 1].Rtf == "" && ModelPlain(cells[1, 0]) == "RowTwo" &&
                                s.Ui.ContainsKey(cells[0, 0].Id) && Story(s.Ui[cells[0, 0].Id]) == "\r" &&
                                s.Ui.ContainsKey(cells[0, 1].Id) && Story(s.Ui[cells[0, 1].Id]) == "\r";

            // Undo restores exact text; Redo clears again; Undo restores for Cut test
            s.Undo();
            bool delUndone = ModelPlain(cells[0, 0]) == "KeepMe" && ModelPlain(cells[0, 1]) == "AlsoMe" &&
                             Plain(s.Ui[cells[0, 0].Id]) == "KeepMe";
            s.Redo();
            bool delRedone = cells[0, 0].Rtf == "" && cells[0, 1].Rtf == "" && Story(s.Ui[cells[0, 0].Id]) == "\r";
            // Type immediately into the cleared cell (no page reopen!)
            s.Type(cells[0, 0], "TypedAtOnce");
            s.FlushTexts();
            bool typableAtOnce = ModelPlain(cells[0, 0]) == "TypedAtOnce";

            // Cut row 0: copy first (CanvasSubject.Copy), then CutTarget.Plan -> FlushAndDisarm -> Push -> Rebuild
            s.SelectTableRow(table, 0);
            s.FlushTexts();
            var subject = CanvasSubject.Of(s.SelStrokes, s.SelShapes, s.SelTexts, activeShape: null);
            var copied = subject.Copy();
            var cutTarget = CutTarget.Capture(subject);
            var plan = cutTarget.Plan(page);
            bool cutCopiedFirst = copied != null && copied.Texts is { Count: 2 } && LoadedPlain(copied.Texts[0].Rtf) == "TypedAtOnce";
            s.FlushAndDisarm();
            s.UndoManager.Push(plan!.Action, page);
            s.SelTexts.Clear();
            s.Rebuild();
            bool cutClearedTypable = page.Texts.Count == 4 && cells[0, 0].Rtf == "" && s.Ui.ContainsKey(cells[0, 0].Id) && Story(s.Ui[cells[0, 0].Id]) == "\r";
            s.Undo();
            bool cutUndone = ModelPlain(cells[0, 0]) == "TypedAtOnce";

            Check("[E10.clear.delete_cut] Delete and Cut on selected cells clear contents (never removing cells), stay typable in WinUIEdit immediately, copy before clearing on Cut, and Undo/Redo cleanly",
                delKeptCells && delUndone && delRedone && typableAtOnce && cutCopiedFirst && cutClearedTypable && cutUndone,
                $"del=({delKeptCells},{delUndone},{delRedone}) type={typableAtOnce} cut=({cutCopiedFirst},{cutClearedTypable},{cutUndone})");
        }

        // 5. Item 5a: text dropped onto an unfocused empty cell (without GotFocus, OR with GotFocus after drop) is saved
        {
            var (page, table, cells) = Table(2, 2);
            var s = new Surface(page);
            s.Rebuild();
            // Case 1: drop straight into unfocused empty cell (0,0) — reached=false, touched=false
            s.Ui[cells[0, 0].Id].GetRange(0, 0).Text = "DroppedNoFocus";
            // Case 2: drop into empty cell (0,1), then GotFocus fires AFTER drop (baseline == dropped RTF!)
            s.Ui[cells[0, 1].Id].GetRange(0, 0).Text = "DroppedLateFocus";
            s.Reach(cells[0, 1]);
            // Case 3: untouched empty cell (1,0) stays Rtf == ""
            // Case 4: focused-then-blurred empty cell (1,1) stays Rtf == ""
            s.Reach(cells[1, 1]);
            s.FlushTexts(releasing: false);
            bool saved1 = ModelPlain(cells[0, 0]) == "DroppedNoFocus";
            bool saved2 = ModelPlain(cells[0, 1]) == "DroppedLateFocus";
            bool untouchedEmpty = cells[1, 0].Rtf == "";
            bool uneditedEmpty = cells[1, 1].Rtf == "";
            var re = SaveReload(page);
            var rc00 = re.Texts.Single(x => x.Id == cells[0, 0].Id);
            var rc01 = re.Texts.Single(x => x.Id == cells[0, 1].Id);
            var rc10 = re.Texts.Single(x => x.Id == cells[1, 0].Id);
            bool persisted = ModelPlain(rc00) == "DroppedNoFocus" && ModelPlain(rc01) == "DroppedLateFocus" && rc10.Rtf == "";
            Check("[E10.empty_drop] Item 5a: text dropped onto an unfocused empty cell (with or without late GotFocus) is saved and survives reload, while untouched empty cells stay empty",
                saved1 && saved2 && untouchedEmpty && uneditedEmpty && persisted,
                $"noFocus={saved1} lateFocus={saved2} untouched={untouchedEmpty} unedited={uneditedEmpty} persisted={persisted}");
        }

        // 6. Item 5b: measure real WinUIEdit.dll 1-line height at 12pt (16 DIP = RichEditBox.FontSize 16) with 1.25x line spacing
        {
            double Measure1LineDip(string font, float sizePt, float mult)
            {
                var d = Engine.NewDoc(300, out uint dpi);
                var dcf = d.GetDefaultCharacterFormat();
                dcf.Name = font;
                dcf.Size = sizePt;
                d.SetDefaultCharacterFormat(dcf);
                var dpf = d.GetDefaultParagraphFormat();
                dpf.SetLineSpacing(LineSpacingRule.Multiple, mult);
                d.SetDefaultParagraphFormat(dpf);
                d.GetRange(0, 0).Text = "Agypq";
                double scale = dpi > 0 ? dpi / 96.0 : 1.0;
                return MeasureDocHeight(d) / scale;
            }
            double lora12Dip = Measure1LineDip("Lora", 12f, 1.25f);
            double segoe12Dip = Measure1LineDip("Segoe UI", 12f, 1.25f);
            double georgia12Dip = Measure1LineDip("Georgia", 12f, 1.25f);
            double loraMetricDip = 16.0 * 1.28 * 1.25; // Google Fonts Lora (ascent+descent=1280/1000) x 1.25 line spacing
            double avail = TableOps.CellBoxHeight(TableOps.NewRowHeight(16.0)) - TableOps.CellBoxPaddingTop - TableOps.CellBoxPaddingBottom;
            Check("[E10.lora16.fit] Item 5b: a new empty row at fontSize=16 (12pt) fits line 1 unclipped under WinUIEdit 1.25x spacing (Lora, Segoe UI, Georgia)",
                avail >= lora12Dip && avail >= segoe12Dip && avail >= georgia12Dip && avail >= loraMetricDip,
                $"NewRowHeight(16)={TableOps.NewRowHeight(16.0):F2} avail={avail:F2} LoraWinUIEdit={lora12Dip:F2} LoraTtf={loraMetricDip:F2} Segoe={segoe12Dip:F2} Georgia={georgia12Dip:F2}");
        }
    }

    // ---------------- E11 (Owner Rulings 2026-12-20: TODO 8.46 & 8.47) ----------------
    static void E11_TableDeleteRulings()
    {
        Console.WriteLine("=== E11. Owner Rulings 2026-12-20 (TODO 8.46 & 8.47): Delete/Cut/Paste/Undo/Redo Tables in Real WinUIEdit ===");

        static (NotePage Page, ShapeElement Table, TextElement[,] Cells, TextElement FreeBox, Surface Surf) BuildStyledTableSurface()
        {
            var (page, table, cells) = Table(2, 2);
            table.TRowH = new List<double> { 54.0, 82.0 };
            table.H = 136.0;
            table.HeaderRow = true;

            var d00 = Typed("BoldRed");
            var r00 = d00.GetRange(0, 7);
            r00.CharacterFormat.Bold = FormatEffect.On;
            r00.CharacterFormat.ForegroundColor = WColor.FromArgb(255, 200, 30, 30);
            cells[0, 0].Rtf = Rtf(d00);

            var d01 = Typed("ItalicNote");
            d01.GetRange(0, 10).CharacterFormat.Italic = FormatEffect.On;
            cells[0, 1].Rtf = Rtf(d01);

            cells[1, 0].Rtf = Rtf(Typed("Line1\rLine2"));
            cells[1, 1].Rtf = Rtf(Typed("BottomRight"));
            TableOps.SyncTableCellsToGrid(page, table);

            var freeBox = new TextElement { X = 10, Y = 10, Width = 140, Rtf = Rtf(Typed("KeepFree")) };
            page.Texts.Insert(0, freeBox);

            var s = new Surface(page);
            s.Rebuild();
            return (page, table, cells, freeBox, s);
        }

        // 1. Delete whole table -> ONE Undo restores frame, row heights, and every cell byte-identical; Undo & Redo TWICE
        {
            var (page, table, cells, freeBox, s) = BuildStyledTableSurface();
            // Type a live edit in WinUIEdit right before pressing Delete (must be flushed & preserved for Undo!)
            s.Type(cells[1, 1], " LiveEdit");
            s.ActiveShape = table;
            bool deleted = s.DeleteSelection();

            // Capture exact byte-identical RTF after flush (once undone)
            bool goneAfterDelete = deleted && page.Shapes.Count == 0 && page.Texts.Count == 1 &&
                                   ReferenceEquals(page.Texts[0], freeBox) && s.Ui.Count == 1 &&
                                   s.Ui.ContainsKey(freeBox.Id) && s.ActiveShape == null;

            // Undo #1
            s.Undo();
            string[] rtfSnap = { cells[0, 0].Rtf, cells[0, 1].Rtf, cells[1, 0].Rtf, cells[1, 1].Rtf };
            var f00 = Fmt(s.Ui[cells[0, 0].Id]);
            var f01 = Fmt(s.Ui[cells[0, 1].Id]);
            bool undo1Ok = page.Shapes.Contains(table) && table.TRowH!.SequenceEqual(new[] { 54.0, 82.0 }) &&
                           page.Texts.Count == 5 && s.Ui.Count == 5 &&
                           Plain(s.Ui[cells[0, 0].Id]) == "BoldRed" && f00.Bold == 7 && f00.Coloured == 7 &&
                           Plain(s.Ui[cells[0, 1].Id]) == "ItalicNote" && f01.Italic == 10 &&
                           Plain(s.Ui[cells[1, 0].Id]) == "Line1\nLine2" &&
                           Plain(s.Ui[cells[1, 1].Id]) == "BottomRight LiveEdit";

            // Redo #1 -> Undo #2 -> Redo #2 -> Undo #3
            s.Redo();
            bool redo1Ok = page.Shapes.Count == 0 && page.Texts.Count == 1 && s.Ui.Count == 1;
            s.Undo();
            bool undo2Ok = page.Shapes.Contains(table) && page.Texts.Count == 5 &&
                           new[] { cells[0, 0].Rtf, cells[0, 1].Rtf, cells[1, 0].Rtf, cells[1, 1].Rtf }.SequenceEqual(rtfSnap) &&
                           table.TRowH!.SequenceEqual(new[] { 54.0, 82.0 });
            s.Redo();
            bool redo2Ok = page.Shapes.Count == 0 && page.Texts.Count == 1 && s.Ui.Count == 1;
            s.Undo();
            bool undo3Ok = page.Shapes.Contains(table) && page.Texts.Count == 5 &&
                           new[] { cells[0, 0].Rtf, cells[0, 1].Rtf, cells[1, 0].Rtf, cells[1, 1].Rtf }.SequenceEqual(rtfSnap);

            var reloaded = SaveReload(page);
            bool saveReloadOk = reloaded.Shapes.Count == 1 && reloaded.Texts.Count == 5 &&
                                reloaded.Texts.Single(t => t.Id == cells[1, 1].Id).Rtf == rtfSnap[3];

            Check("[E11.delete_table.undo_redo2] Whole-table Delete flushes live WinUIEdit typing, removes frame + all cells in one step, restores every cell byte-identical with formatting & row heights across Undo/Redo twice and reload",
                goneAfterDelete && undo1Ok && redo1Ok && undo2Ok && redo2Ok && undo3Ok && saveReloadOk,
                $"del={goneAfterDelete} u1={undo1Ok} r1={redo1Ok} u2={undo2Ok} r2={redo2Ok} u3={undo3Ok} reload={saveReloadOk}");
        }

        // 2. Cut whole table & Paste in real WinUIEdit
        {
            var (page, table, cells, freeBox, s) = BuildStyledTableSurface();
            s.Type(cells[1, 1], " CutMe");
            s.FlushTexts();
            string expected11 = cells[1, 1].Rtf;

            // Copy BEFORE delete
            var subject = CanvasSubject.Of(s.SelStrokes, s.SelShapes, s.SelTexts, activeShape: table);
            var held = subject.Copy(page.Texts);
            var cutTarget = CutTarget.Capture(subject);
            var plan = cutTarget.Plan(page);
            bool copyOk = held != null && held.Shapes is { Count: 1 } && held.Texts is { Count: 4 } &&
                          held.Texts.All(c => c.TableId == held.Shapes[0].Id);

            // Delete after copy landed
            s.FlushTexts();
            s.UndoManager.Push(plan!.Action, page);
            if (plan.Action.TouchesText) s.Rebuild();
            bool cutGone = page.Shapes.Count == 0 && page.Texts.Count == 1 && s.Ui.Count == 1 && ReferenceEquals(page.Texts[0], freeBox);

            // Paste table + cells
            var (nsh, nt) = CanvasSubject.ClonePaste(held!.Shapes, held.Texts, 60, 40);
            s.UndoManager.Push(new AddMixedAction(new List<PenStroke>(), nsh, nt), page);
            foreach (var sh in nsh) if (sh.Kind == ShapeKind.Table) TableOps.SyncTableCellsToGrid(page, sh);
            s.Rebuild();

            var pastedTable = nsh[0];
            var p00 = nt.Single(t => t.TableRow == 0 && t.TableCol == 0);
            var p01 = nt.Single(t => t.TableRow == 0 && t.TableCol == 1);
            var p11 = nt.Single(t => t.TableRow == 1 && t.TableCol == 1);
            var pf00 = Fmt(s.Ui[p00.Id]);
            var pf01 = Fmt(s.Ui[p01.Id]);
            bool pastedOk = pastedTable.Id != table.Id && pastedTable.TRowH!.SequenceEqual(new[] { 54.0, 82.0 }) &&
                            pastedTable.HeaderRow && nt.All(t => t.TableId == pastedTable.Id) &&
                            Plain(s.Ui[p00.Id]) == "BoldRed" && pf00.Bold == 7 && pf00.Coloured == 7 &&
                            Plain(s.Ui[p01.Id]) == "ItalicNote" && pf01.Italic == 10 &&
                            Plain(s.Ui[p11.Id]) == "BottomRight CutMe" && p11.Rtf == expected11;

            // Pasted cell is immediately typable in WinUIEdit
            s.Type(p11, " +Pasted");
            s.FlushTexts();
            bool pastedTypable = Plain(s.Ui[p11.Id]) == "BottomRight CutMe +Pasted" && ModelPlain(p11) == "BottomRight CutMe +Pasted";

            // Undo paste then Undo cut: original table returns cleanly
            s.Undo();
            s.Undo();
            bool origBack = page.Shapes.Contains(table) && page.Texts.Contains(cells[1, 1]) &&
                            Plain(s.Ui[cells[1, 1].Id]) == "BottomRight CutMe";

            Check("[E11.cut_paste_table] Cut whole table copies frame + cells first, removes both in one step, Paste restores a fresh re-linked table with formatting/row heights and live typable WinUIEdit cells",
                copyOk && cutGone && pastedOk && pastedTypable && origBack,
                $"copy={copyOk} cutGone={cutGone} pasted={pastedOk} typable={pastedTypable} origBack={origBack}");
        }

        // 3. Ruling 2: Delete with a row selected (table active) clears row only; Delete with whole table selected removes table + cells
        {
            var (page, table, cells, freeBox, s) = BuildStyledTableSurface();
            string rtf00 = cells[0, 0].Rtf;
            string rtf01 = cells[0, 1].Rtf;
            s.ActiveShape = table;
            s.SelectTableRow(table, 0);   // both ActiveShape == table AND SelTexts == row 0!

            bool delRow = s.DeleteSelection();
            bool rowClearedTableKept = delRow && page.Shapes.Contains(table) && ReferenceEquals(s.ActiveShape, table) &&
                                       page.Texts.Count == 5 && s.Ui.Count == 5 &&
                                       cells[0, 0].Rtf == "" && cells[0, 1].Rtf == "" &&
                                       Story(s.Ui[cells[0, 0].Id]) == "\r" && Story(s.Ui[cells[0, 1].Id]) == "\r" &&
                                       Plain(s.Ui[cells[1, 0].Id]) == "Line1\nLine2";
            // Undo & Redo twice on row clear
            s.Undo();
            bool ru1 = cells[0, 0].Rtf == rtf00 && cells[0, 1].Rtf == rtf01 && Plain(s.Ui[cells[0, 0].Id]) == "BoldRed";
            s.Redo();
            bool rr1 = cells[0, 0].Rtf == "" && cells[0, 1].Rtf == "" && page.Shapes.Contains(table);
            // Cleared cell stays immediately typable
            s.Type(cells[0, 0], "Fresh");
            s.FlushTexts();
            bool rowTypable = ModelPlain(cells[0, 0]) == "Fresh";
            s.Undo(); // restore pre-clear row 0

            // Now with ONLY the table selected (no multi-selection): Delete removes whole table + all cells
            s.SelTexts.Clear();
            s.ActiveShape = table;
            bool delWhole = s.DeleteSelection();
            bool wholeGone = delWhole && page.Shapes.Count == 0 && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox) && s.Ui.Count == 1;
            s.Undo();
            bool wholeBack = page.Shapes.Contains(table) && page.Texts.Count == 5 && s.Ui.Count == 5;

            Check("[E11.delete_row_vs_whole_table] Ruling 2: Delete with row selected + table active clears only row contents (typable, Undo/Redo twice); Delete with only table selected removes table + cells",
                rowClearedTableKept && ru1 && rr1 && rowTypable && wholeGone && wholeBack,
                $"row=({rowClearedTableKept},{ru1},{rr1},{rowTypable}) whole=({wholeGone},{wholeBack})");
        }

        // 4. Padlocked table refuses Delete (whole & row), Cut, and Eraser
        {
            var (page, table, cells, _, s) = BuildStyledTableSurface();
            table.Locked = true;
            s.ActiveShape = table;
            bool refuseWhole = !s.DeleteSelection();
            s.SelectTableRow(table, 0);
            bool refuseRow = !s.DeleteSelection();
            var cutPlan = CutTarget.Capture(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), table).Plan(page);
            bool refuseEraser = LayerPick.SparedByEraser(table);
            bool untouched = page.Shapes.Contains(table) && page.Texts.Count == 5 && Plain(s.Ui[cells[0, 0].Id]) == "BoldRed";

            Check("[E11.padlock_refuses] Padlocked table refuses Delete (whole & row), Cut, and Eraser in real WinUIEdit",
                refuseWhole && refuseRow && cutPlan == null && refuseEraser && untouched,
                $"whole={refuseWhole} row={refuseRow} cutNull={cutPlan == null} eraser={refuseEraser} untouched={untouched}");
        }

        // 5. Layer delete removes table + all cells in one Undo step and restores byte-identical WinUIEdit cells (incl. post-Undo live edit across Redo + Undo)
        {
            var (page, table, cells, freeBox, s) = BuildStyledTableSurface();
            string rtf00 = cells[0, 0].Rtf;

            var layer2 = PageLayers.Add(page, "TableLayer");
            table.LayerKey = layer2.Key;
            foreach (var c in cells) c.LayerKey = layer2.Key;
            s.FlushTexts();
            s.UndoManager.Push(new RemoveLayerAction(layer2.Key, LayerRemoval.DeleteContent), page);
            s.Rebuild();
            bool layerGone = page.Shapes.Count == 0 && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox) && s.Ui.Count == 1;
            s.Undo();
            bool lu1 = page.Shapes.Contains(table) && page.Texts.Count == 5 && cells[0, 0].Rtf == rtf00 && Plain(s.Ui[cells[0, 0].Id]) == "BoldRed";
            // Type a live edit in WinUIEdit after Undo, then Redo and Undo again: post-Undo edit must survive!
            s.Type(cells[1, 1], " AfterUndo");
            s.Redo();
            bool lr1 = page.Shapes.Count == 0 && page.Texts.Count == 1 && s.Ui.Count == 1;
            s.Undo();
            bool lu2 = page.Shapes.Contains(table) && page.Texts.Count == 5 && cells[0, 0].Rtf == rtf00 &&
                       Plain(s.Ui[cells[1, 1].Id]) == "BottomRight AfterUndo";

            Check("[E11.layer_delete] Layer delete removes table + cells in one Undo step and restores byte-identical WinUIEdit cells across Undo/Redo twice (including post-Undo live typing)",
                layerGone && lu1 && lr1 && lu2,
                $"layer=({layerGone},{lu1},{lr1},{lu2})");
        }

        // 6. Owner ruling 2026-12-22: Eraser never erases tables (every mode & style; over border, inside cell, across whole table),
        // still erases ink it crosses, Undo restores only ink, and WinUIEdit cells remain intact & typable
        {
            static float DistToRectOutline(ShapeElement sh, Vector2 p)
            {
                var c1 = new Vector2((float)sh.X, (float)sh.Y);
                var c2 = new Vector2((float)(sh.X + sh.W), (float)sh.Y);
                var c3 = new Vector2((float)(sh.X + sh.W), (float)(sh.Y + sh.H));
                var c4 = new Vector2((float)sh.X, (float)(sh.Y + sh.H));
                return Math.Min(Math.Min(GeometryUtil.DistToSegment(p, c1, c2), GeometryUtil.DistToSegment(p, c2, c3)),
                                Math.Min(GeometryUtil.DistToSegment(p, c3, c4), GeometryUtil.DistToSegment(p, c4, c1)));
            }

            static PenStroke MakeVerticalStroke(float x, float yCenter)
            {
                var pts = new List<StrokePoint>();
                for (int k = 0; k < 6; k++) pts.Add(new StrokePoint(x, yCenter + (k - 2.5f) * 10f, 0.7f));
                return new PenStroke { Points = pts, Size = 2.5f };
            }

            static IPageAction? RunErase(Surface s, EraserMode mode, EraserStyle style, float radius, params (Vector2 From, Vector2 To)[] segs)
            {
                var page = s.Page;
                var plan = DrawPlan.For(page);
                var remStrokes = new List<(int, PenStroke)>();
                var remShapes = new List<(int, ShapeElement)>();
                var fragsSet = new HashSet<PenStroke>();
                foreach (var (from, to) in segs)
                {
                    for (int i = page.Shapes.Count - 1; i >= 0; i--)
                    {
                        var sh = page.Shapes[i];
                        if (LayerPick.SparedByEraser(sh)) continue;
                        if (sh.Kind == ShapeKind.Image) continue;
                        if (!LayerPick.Erasable(plan, sh.LayerKey)) continue;
                        float tolS = sh.Size + 8f;
                        if (DistToRectOutline(sh, from) <= tolS || DistToRectOutline(sh, to) <= tolS)
                        {
                            remShapes.Add((i, sh));
                            page.Shapes.RemoveAt(i);
                        }
                    }
                    if (mode == EraserMode.Object)
                    {
                        for (int i = page.Strokes.Count - 1; i >= 0; i--)
                        {
                            var st = page.Strokes[i];
                            if (!LayerPick.Erasable(plan, st.LayerKey)) continue;
                            float tol = st.Size + 6f;
                            if (st.Points.Any(p => GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to) <= tol))
                            {
                                remStrokes.Add((i, st));
                                page.Strokes.RemoveAt(i);
                            }
                        }
                    }
                    else
                    {
                        for (int i = page.Strokes.Count - 1; i >= 0; i--)
                        {
                            var st = page.Strokes[i];
                            if (!LayerPick.Erasable(plan, st.LayerKey)) continue;
                            if (!st.Points.Any(p => GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to) <= radius)) continue;
                            var frags = StrokeFragmenter.Split(st, style, from, to, radius);
                            if (frags == null) continue;
                            page.Strokes.RemoveAt(i);
                            if (!fragsSet.Remove(st)) remStrokes.Add((i, st));
                            int ins = i;
                            foreach (var f in frags) { page.Strokes.Insert(ins++, f); fragsSet.Add(f); }
                        }
                    }
                }
                var acts = new List<IPageAction>();
                if (remStrokes.Count > 0)
                {
                    if (mode == EraserMode.Object) acts.Add(new RemoveStrokesAction(remStrokes));
                    else acts.Add(new ReplaceStrokesAction(remStrokes, fragsSet.Where(f => page.Strokes.Contains(f)).ToList()));
                }
                if (remShapes.Count > 0) acts.Add(new RemoveShapesAction(remShapes));
                IPageAction? pushed = acts.Count == 1 ? acts[0] : acts.Count > 1 ? new CompositeAction(acts, "Erase") : null;
                if (pushed != null) s.UndoManager.Push(pushed, page, alreadyDone: true);
                return pushed;
            }

            var combos = new (string Label, EraserMode Mode, EraserStyle Style)[]
            {
                ("Object", EraserMode.Object, EraserStyle.HardMask),
                ("Point/Hard", EraserMode.Point, EraserStyle.HardMask),
                ("Point/Soft", EraserMode.Point, EraserStyle.SoftMask),
                ("Point/Slice", EraserMode.Point, EraserStyle.Slice),
                ("Point/Nudge", EraserMode.Point, EraserStyle.Nudge),
            };
            var fails = new List<string>();
            int cases = 0;

            foreach (var (label, mode, style) in combos)
            {
                var (page, table, cells, freeBox, s) = BuildStyledTableSurface();
                // Add live untyped-to-model edit in WinUIEdit to confirm eraser leaves live WinUIEdit untouched too
                s.Type(cells[1, 1], " Live");
                float tx = (float)table.X, ty = (float)table.Y, tw = (float)table.W, th = (float)table.H;
                var paths = new (string Name, (Vector2 From, Vector2 To)[] Segs, Vector2 InkAt)[]
                {
                    ("border", new[] { (new Vector2(tx + 10f, ty), new Vector2(tx + 80f, ty)) }, new Vector2(tx + 45f, ty)),
                    ("cell", new[] { (new Vector2(tx + 25f, ty + 25f), new Vector2(tx + 95f, ty + 25f)) }, new Vector2(tx + 60f, ty + 25f)),
                    ("whole", new[]
                    {
                        (new Vector2(tx - 20f, ty + th * 0.5f), new Vector2(tx, ty + th * 0.5f)),
                        (new Vector2(tx, ty + th * 0.5f), new Vector2(tx + tw, ty + th * 0.5f)),
                        (new Vector2(tx + tw, ty + th * 0.5f), new Vector2(tx + tw + 20f, ty + th * 0.5f)),
                    }, new Vector2(tx + tw * 0.5f, ty + th * 0.5f)),
                };

                foreach (var (pathName, segs, inkAt) in paths)
                {
                    var ink = MakeVerticalStroke(inkAt.X, inkAt.Y);
                    page.Strokes.Add(ink);
                    int strokesBefore = page.Strokes.Count;
                    var act = RunErase(s, mode, style, 12f, segs);
                    cases++;

                    bool tableOk = page.Shapes.Count == 1 && ReferenceEquals(page.Shapes[0], table) &&
                                   page.Texts.Count == 5 && s.Ui.Count == 5 &&
                                   Plain(s.Ui[cells[0, 0].Id]) == "BoldRed" &&
                                   Plain(s.Ui[cells[1, 1].Id]) == "BottomRight Live";
                    bool inkOk = !page.Strokes.Contains(ink) && act != null && !act.TouchesText;

                    s.Undo();
                    bool undoOk = page.Strokes.Count == strokesBefore && page.Strokes.Contains(ink) &&
                                  page.Shapes.Count == 1 && ReferenceEquals(page.Shapes[0], table) &&
                                  Plain(s.Ui[cells[1, 1].Id]) == "BottomRight Live";
                    if (!(tableOk && inkOk && undoOk))
                        fails.Add($"{label}/{pathName}: table={tableOk} ink={inkOk} undo={undoOk}");
                    page.Strokes.Remove(ink);
                }
            }

            Check($"[E11.eraser_spares_table] Ruling 2026-12-22: Eraser spares table & live WinUIEdit cells across all {cases} mode/style/path combinations, erases crossed ink, and Undo restores only ink",
                fails.Count == 0, fails.Count == 0 ? $"{cases} cases" : string.Join("; ", fails.Take(5)));
        }
    }
}

// The engine, hosted by a message-only window - copied from tools/TrimEngineProof.
static class Engine
{
    static IntPtr _inst;
    public static void Init(string dll)
    {
        IntPtr mod = LoadLibraryW(dll);
        if (mod == IntPtr.Zero) throw new InvalidOperationException($"LoadLibrary {dll}: {Marshal.GetLastWin32Error()}");
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = GetProcAddress(mod, "RichEditWndProc"),
            cbWndExtra = IntPtr.Size,
            hInstance = _inst = GetModuleHandleW(null),
            lpszClassName = "QuillTableOpsEngineProof",
        };
        if (wc.lpfnWndProc == IntPtr.Zero || RegisterClassExW(ref wc) == 0)
            throw new InvalidOperationException("RichEditWndProc not registered");
    }
    public static RichEditTextDocument NewDoc(int widthPx = 400) => NewDoc(widthPx, out _);
    public static RichEditTextDocument NewDoc(int widthPx, out uint dpi)
    {
        const uint ES_MULTILINE = 0x4, ES_WANTRETURN = 0x1000, EM_GETOLEINTERFACE = 0x0400 + 60;
        IntPtr hwnd = CreateWindowExW(0, "QuillTableOpsEngineProof", "", ES_MULTILINE | ES_WANTRETURN,
                                      0, 0, Math.Max(16, widthPx), 2000, new IntPtr(-3), IntPtr.Zero, _inst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed");
        dpi = GetDpiForWindow(hwnd);
        SendMessageW(hwnd, EM_GETOLEINTERFACE, IntPtr.Zero, out IntPtr ole);
        if (ole == IntPtr.Zero) throw new InvalidOperationException("EM_GETOLEINTERFACE returned nothing");
        Guid iid = typeof(RichEditTextDocument).Assembly.GetType("Microsoft.UI.Text.ITextDocument")!.GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(ole, ref iid, out IntPtr pDoc));
        return RichEditTextDocument.FromAbi(pDoc);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra; public int cbWndExtra;
        public IntPtr hInstance; public IntPtr hIcon; public IntPtr hCursor; public IntPtr hbrBackground;
        public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string p);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr m, string n);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? n);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h,
                                         IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, out IntPtr l);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr h);
}
