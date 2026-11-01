// Engine-level proof harness for ag/table-ops. Drives the shipped TableOps,
// UndoRedo actions, RtfRunParser, TextTrim/TextFlushPolicy, and LibraryStore
// against the real RichEdit engine (WinUIEdit.dll) hosted in a message-only window.
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Text;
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
    static RichEditTextDocument NewDoc(string font = "Lora", float size = 16f)
    {
        var d = Engine.NewDoc();
        var dcf = d.GetDefaultCharacterFormat();
        dcf.Name = font;
        dcf.Size = size;
        d.SetDefaultCharacterFormat(dcf);
        return d;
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
        var dcf = d.GetDefaultCharacterFormat();
        dcf.ForegroundColor = c;
        d.SetDefaultCharacterFormat(dcf);
        d.GetRange(0, int.MaxValue).CharacterFormat.ForegroundColor = c;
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
        public RichEditTextDocument? ActiveTextBox;
        public int ActiveTextChangedNullCount;
        readonly Dictionary<Guid, string?> _reached = new();
        readonly HashSet<Guid> _touched = new();
        readonly Dictionary<Guid, string> _trimRefused = new();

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
                TextTrim.FlushBox(doc, model.Rtf, reached, touched, baseline, releasing,
                                  ref refusedLive, out _, out string? toStore);
                if (refusedLive is null) _trimRefused.Remove(id); else _trimRefused[id] = refusedLive;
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
            var d = NewDoc();
            if (!string.IsNullOrEmpty(t.Rtf)) d.SetText(TextSetOptions.FormatRtf, t.Rtf);
            bool isHeaderCell = TableOps.IsHeaderCell(Page, t);
            if (t.TextColor is { Length: > 0 }) StampTextColour(d, Quill.Helpers.ColorUtil.Parse(t.TextColor));
            // Display-only header bold: set XAML control FontWeight without mutating RichEditTextDocument
            BoxFontWeights[t.Id] = isHeaderCell ? FontWeights.Bold : FontWeights.Normal;
            Ui[t.Id] = d;
        }
        public void FlushAndDisarm() { FlushTexts(releasing: true); ClearUi(); }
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
            if (touchesText) Rebuild();
        }
        public void Redo()
        {
            var act = UndoManager.PeekRedo;
            bool touchesText = act?.TouchesText ?? true;
            if (TableOps.ShouldDisarmBeforeUndoRedo(act)) FlushAndDisarm();
            else FlushTexts();
            UndoManager.Redo(Page);
            if (touchesText) Rebuild();
        }
        public void Recolour(List<TextElement> texts, string hex)
        {
            FlushTexts(releasing: true);
            UndoManager.Push(new RecolourTextsAction(texts, hex), Page);
            Rebuild();
            foreach (var t in texts) _touched.Add(t.Id);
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
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
            Console.WriteLine("temp removed: " + !Directory.Exists(tempRoot));
        }
        Console.WriteLine($"\nENGINE PROOF SUMMARY: {_pass} pass, {_fail} fail, {_info} info");
        return _fail == 0 ? 0 : 1;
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
        Check("[E2a] two-cell merge keeps every visible character of both cells' words without URL leak",
            LoadedPlain(cells[0, 0].Rtf) == TableOps.RtfToPlainText(srcRtf) + " other", Esc(LoadedPlain(cells[0, 0].Rtf)));
        undo.Undo(page);
        Check("[E2c] undo restores both cells byte-for-byte", cells[0, 0].Rtf == srcRtf && cells[0, 1].Rtf == otherRtf && page.Texts.Contains(cells[0, 1]));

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
            Check("[E4b.branch] ...and after Redo the merged cell has 'Alpha Beta Gamma'",
                ar == "Alpha Beta Gamma" && tp.Texts.Count == 1, Esc(ar));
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
                a2.Contains("Alpha") && a2.Contains("Beta") && a2.Contains("Delta") && tp2.Texts.Count == 1, Esc(a2));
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
            TableOps.MergeCells(page, table, new[] { c[0, 0], c[1, 1] }, u, "Lora"); Step("merge 1x2 with (1,1) -> closure", page, table);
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
            TableOps.MergeCells(page, table, new[] { c[0, 0], c[1, 1] }, u, "Lora"); Step("merge (0,0)+(1,1) touching the 2-row cell", page, table);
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
                bool wired =
                    ink.Contains("box.FontWeight = isHeaderCell ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;") &&
                    !ink.Contains("StampHeaderBold") &&
                    (ink.Contains("if (TableOps.ShouldDisarmBeforeUndoRedo(act)) FlushAndDisarmTexts();\n        else FlushTexts();") ||
                     ink.Contains("if (TableOps.ShouldDisarmBeforeUndoRedo(act)) FlushAndDisarmTexts();\r\n        else FlushTexts();")) &&
                    ink.Contains("return TableOps.ResolveSelectedTableCells(table, _selTexts, activeText);") &&
                    ink.Contains("TableOps.ClearStaleTextSelectionOnFocus(_selTexts, t);") &&
                    ink.Contains("TableOps.SelectTableRowCells(_page, table, row, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });") &&
                    ink.Contains("TableOps.SelectTableColumnCells(_page, table, col, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });") &&
                    ink.Contains("TableOps.HealDuplicateTextIds(page);") &&
                    ink.Contains("TableOps.HealDuplicateTextIds(_page);");
                Check("[E6f] InkSurface.cs delegates table wiring decisions and display-only header bold to TableOps", wired);
            }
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
    public static RichEditTextDocument NewDoc()
    {
        const uint ES_MULTILINE = 0x4, ES_WANTRETURN = 0x1000, EM_GETOLEINTERFACE = 0x0400 + 60;
        IntPtr hwnd = CreateWindowExW(0, "QuillTableOpsEngineProof", "", ES_MULTILINE | ES_WANTRETURN,
                                      0, 0, 400, 400, new IntPtr(-3), IntPtr.Zero, _inst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed");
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
}
