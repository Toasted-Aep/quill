using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Quill.Helpers;
using Quill.Models;
using Quill.Services;
using TableOpsSourceCheck;

namespace TableOpsProof;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            _passed++;
            Console.WriteLine($"  PASS  {name}" + (detail is null ? "" : $"  ({detail})"));
        }
        else
        {
            _failed++;
            Console.WriteLine($"  FAIL  {name}" + (detail is null ? "" : $"  ({detail})"));
        }
    }

    private static (NotePage Page, ShapeElement Table, List<TextElement> Cells) BuildTablePage(int rows, int cols)
    {
        var page = new NotePage { Name = "Table Ops Proof Page" };
        var table = new ShapeElement
        {
            Kind = ShapeKind.Table,
            X = 100,
            Y = 100,
            W = cols * 140,
            H = rows * 44,
            TRows = rows,
            TCols = cols,
            TColW = Enumerable.Repeat(140.0, cols).ToList(),
            TRowH = Enumerable.Repeat(44.0, rows).ToList()
        };
        page.Shapes.Add(table);
        var cells = new List<TextElement>();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var (cx, cy, cw, _) = TableOps.CellGeometry(table, r, c, 1, 1);
                var cell = new TextElement
                {
                    TableId = table.Id,
                    TableRow = r,
                    TableCol = c,
                    CellColSpan = 1,
                    CellRowSpan = 1,
                    X = cx,
                    Y = cy,
                    Width = cw,
                    Rtf = ""
                };
                page.Texts.Add(cell);
                cells.Add(cell);
            }
        }
        return (page, table, cells);
    }

    private static NotePage SaveAndReloadPage(NotePage page)
    {
        LibraryStore.EnableSaving();
        var lib = new Library();
        var nb = new Notebook { Name = "ProofNotebook" };
        var sec = new Section { Name = "ProofSection" };
        sec.Pages.Add(page);
        nb.Sections.Add(sec);
        lib.Notebooks.Add(nb);
        LibraryStore.Save(lib);
        LibraryStore.Flush();
        var loaded = LibraryStore.Load();
        return loaded.Notebooks.Single().Sections.Single().Pages.Single(p => p.Id == page.Id);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "Quill", "Controls", "InkSurface.cs")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root from " + AppContext.BaseDirectory);
    }

    public static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        string tempRoot = Path.Combine(Path.GetTempPath(), "QuillTableOpsProof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", tempRoot);
        File.WriteAllText(Path.Combine(tempRoot, "settings.json"),
                          "{\"DataFolder\":null,\"ImportedLegacy\":true}");

        string resolvedFile = LibraryStore.FilePath;
        if (!resolvedFile.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"ABORT: LibraryStore resolved to {resolvedFile}, outside {tempRoot}");
            return 2;
        }

        try
        {
            Console.WriteLine("=== 0. Isolation Check ===");
            Check("[0a] LibraryStore is isolated inside temp folder",
                resolvedFile.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && LibraryStore.IsIsolated,
                resolvedFile);

            Console.WriteLine("=== 1. RTF -> Plain Text & Escaping Round-Trip ===");
            TestRtfConversionAndEscaping();

            Console.WriteLine("=== 2. Merge Cells: Live Flush, RTF Merge, Undo/Redo, Save/Reload ===");
            TestMergeCellsAndUndoRedo();

            Console.WriteLine("=== 3. Split Merged Cell: 2x2 -> 4 Cells, Undo/Redo No Duplicates, Save/Reload ===");
            TestSplitCellAndUndoRedo();

            Console.WriteLine("=== 4. Header Row Toggle: Braces, Backslash-b, Undo/Redo, Export Bold ===");
            TestHeaderRowToggleAndExport();

            Console.WriteLine("=== 5. InkSurface Call-Site Wiring Check ===");
            TestInkSurfaceWiring();

            Console.WriteLine("=== 6. Boundary & Edge Cases ===");
            TestBoundaryAndEdgeCases();
            Console.WriteLine("=== 7. Fix Round 3: Redo Ruling, Merge Style, \\deff, Closure, Flush Order ===");
            TestFixRound3();
            Console.WriteLine("=== 8. Fix Round 4: Multi-Paragraph & 3/4-Cell Rich Merge, Trailing Paras, Prefix Undo, Pictures, Padlock, Minors ===");
            TestFixRound4();
            Console.WriteLine("=== 9. Fix Round 5: Picture Safety Net, Agreeing Trims, Padlock Cells, Eraser Ruling, Soft Line Break ===");
            TestFixRound5();
            Console.WriteLine("=== 12. Owner Rulings 2026-12-20 (TODO 8.46 & 8.47): Table Delete Takes Its Cells, Delete Follows Selection ===");
            TestTableDeleteRulings();
            Console.WriteLine("=== 13. Clickable Export Links: RtfRunParser, Table Cells, PDF/SVG/HTML, Markdown, Safety ===");
            TestExportLinks();

        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        Console.WriteLine();
        Console.WriteLine($"SUMMARY: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestRtfConversionAndEscaping()
    {
        string richRtf1 =
            "{\\rtf1\\fbidis\\ansi\\ansicpg1252\\deff0\\nouicompat\\deflang1033" +
            "{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}{\\f1\\fnil Calibri;}}" +
            "{\\colortbl ;\\red20\\green20\\blue19;\\red250\\green249\\blue245;}" +
            "{\\*\\generator Riched20 10.0.22621}\\viewkind4\\uc1 \r\n" +
            "\\pard\\sa200\\sl276\\slmult1\\cf1\\f0\\fs28 Alpha \\{x\\} \\\\path\\par\r\n}\0";

        string richRtf2 =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}{\\colortbl;\\red0\\green0\\blue0;}" +
            "\\f0\\fs24 caf\\'e9 \\u287?\\u305?\\u351? \\u-24819?\\par}\0";

        string plain1 = TableOps.RtfToPlainText(richRtf1, out float fs1, out string ff1);
        Check("[1a] RtfToPlainText skips fonttbl/colortbl/generator and decodes \\{ \\} \\\\ without NUL",
            plain1 == "Alpha {x} \\path" && !plain1.Contains('\0') && Math.Abs(fs1 - 14f) < 0.01f && ff1 == "Lora",
            $"plain1='{plain1}', fs={fs1}, font='{ff1}'");

        string plain2 = TableOps.RtfToPlainText(richRtf2);
        string expected2 = "café ğış " + (char)(65536 - 24819);
        Check("[1b] RtfToPlainText decodes \\'xx hex escapes, \\uN? and negative \\u-N? Unicode escapes",
            plain2 == expected2,
            $"plain2='{plain2}'");

        string roundTripInput = "Brace {A} & backslash a\\b c & non-ASCII café ğış €\nSecond line";
        string encodedRtf = TableOps.PlainTextToRtf(roundTripInput, "Lora");
        string decodedPlain = TableOps.RtfToPlainText(encodedRtf);
        var parsedRuns = RtfRunParser.Parse(encodedRtf, 16f, "Lora");
        string parsedPlain = string.Join("\n", parsedRuns.Select(line => string.Concat(line.Select(r => r.Text))));
        Check("[1c] PlainTextToRtf escapes \\\\, \\{, \\}, \\par, and \\uN? and round-trips via RtfToPlainText",
            decodedPlain == roundTripInput,
            $"decoded='{decodedPlain.Replace("\n", "\\n")}'");
        Check("[1d] PlainTextToRtf round-trips identically through RtfRunParser.Parse",
            parsedPlain == roundTripInput,
            $"parsed='{parsedPlain.Replace("\n", "\\n")}'");

        string multiWordFontRtf =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Segoe UI;}}\\f0\\fs36 MultiWord\\par}";
        string plainMw = TableOps.RtfToPlainText(multiWordFontRtf, out float fsMw, out string ffMw);
        var mwCellA = new TextElement { Rtf = multiWordFontRtf };
        var mwCellB = new TextElement { Rtf = TableOps.PlainTextToRtf("Second", "Lora", 12f) };
        string mergedMwRtf = TableOps.BuildMergedRtf(new[] { mwCellA, mwCellB }, mwCellA, "Lora");
        string mergedMwPlain = TableOps.RtfToPlainText(mergedMwRtf, out float fsMergedMw, out string ffMergedMw);
        Check("[1e] RtfToPlainText and BuildMergedRtf preserve multi-word font family ('Segoe UI') and font size (18pt)",
            plainMw == "MultiWord" && Math.Abs(fsMw - 18f) < 0.01f && ffMw == "Segoe UI" &&
            mergedMwPlain == "MultiWord Second" && Math.Abs(fsMergedMw - 18f) < 0.01f && ffMergedMw == "Segoe UI",
            $"ff='{ffMergedMw}', fs={fsMergedMw}, plain='{mergedMwPlain}'");

        // [1f] Turkish \fcharset238 (CP1250) and \fcharset162 (CP1254) hex escapes:
        string tr238Rtf =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}{\\f1\\fnil\\fcharset238 Lora;}}" +
            "\\f0 \\'d6\\u287?renci \\f1\\'ba\\u305?k \\'aa\\f0\\par}";
        string tr162Rtf =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0\\fnil\\fcharset162 Segoe UI;}}" +
            "\\f0 \\'d6\\'f0renci \\'fe\\'fdk \\'de\\'dd\\'e7\\'c7\\par}";
        string tr238Plain = TableOps.RtfToPlainText(tr238Rtf);
        string tr162Plain = TableOps.RtfToPlainText(tr162Rtf);
        string tr238Runs = string.Concat(RtfRunParser.Parse(tr238Rtf, 16f, "Lora").SelectMany(l => l).Select(r => r.Text));
        string tr162Runs = string.Concat(RtfRunParser.Parse(tr162Rtf, 16f, "Segoe UI").SelectMany(l => l).Select(r => r.Text));
        Check("[1f] RtfToPlainText and RtfRunParser decode Turkish \\fcharset238 (CP1250) and \\fcharset162 (CP1254) \\'xx escapes",
            tr238Plain == "Öğrenci şık Ş" && tr238Runs == "Öğrenci şık Ş" &&
            tr162Plain == "Öğrenci şık ŞİçÇ" && tr162Runs == "Öğrenci şık ŞİçÇ",
            $"tr238='{tr238Plain}', tr162='{tr162Plain}'");

        // [1g] Greek (\fcharset161 CP1253) and Cyrillic (\fcharset204 CP1251):
        string elCyrRtf =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0\\fswiss\\fcharset161 Calibri;}{\\f1\\fswiss\\fcharset204 Calibri;}}" +
            "\\f0 \\'c5\\'eb\\'eb\\'e7\\'ed\\'e9\\'ea\\'dc \\f1 \\'d0\\'f3\\'f1\\'f1\\'ea\\'e8\\'e9\\par}";
        string elCyrPlain = TableOps.RtfToPlainText(elCyrRtf);
        string elCyrRuns = string.Concat(RtfRunParser.Parse(elCyrRtf, 16f, "Calibri").SelectMany(l => l).Select(r => r.Text));
        Check("[1g] RtfToPlainText and RtfRunParser decode Greek (\\fcharset161) and Cyrillic (\\fcharset204) \\'xx escapes",
            elCyrPlain == "Ελληνικά Русский" && elCyrRuns == "Ελληνικά Русский",
            $"elCyr='{elCyrPlain}'");

        // [1h] DBCS Chinese (\fcharset134 CP936) and Japanese (\fcharset128 CP932), plus active body run font selection:
        string cjkRtf =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0\\fswiss\\fcharset161 Calibri;}{\\f1\\fnil\\fcharset134 SimSun;}{\\f2\\fnil\\fcharset128 MS Gothic;}{\\f3\\fnil\\fcharset0 Lora;}}" +
            "\\f1 \\'d6\\'d0\\'ce\\'c4 \\f2 \\'93\\'fa\\'96\\'7b\\'8c\\'ea \\f3 Latin\\par}";
        string cjkPlain = TableOps.RtfToPlainText(cjkRtf, out _, out string cjkBodyFont);
        string cjkRuns = string.Concat(RtfRunParser.Parse(cjkRtf, 16f, "Lora").SelectMany(l => l).Select(r => r.Text));
        Check("[1h] RtfToPlainText and RtfRunParser decode DBCS Chinese (CP936) & Japanese (CP932) and pick active body font over first fonttbl entry",
            cjkPlain == "中文 日本語 Latin" && cjkRuns == "中文 日本語 Latin" && cjkBodyFont == "Lora",
            $"cjk='{cjkPlain}', font='{cjkBodyFont}'");

        // [1i] Leading, internal, and trailing spaces preserved in RtfToPlainText:
        string spacedInput = "  lead a   b trail  ";
        string spacedRtf = TableOps.PlainTextToRtf(spacedInput, "Lora");
        string spacedPlain = TableOps.RtfToPlainText(spacedRtf);
        Check("[1i] RtfToPlainText preserves leading, internal, and trailing spaces without trimming",
            spacedPlain == spacedInput,
            $"spacedPlain='{spacedPlain}'");

        // [1j] \uN\'xx 4-char hex fallback skip in both RtfToPlainText and RtfRunParser:
        string uHexFallbackRtf = "{\\rtf1\\ansi{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}\\f0\\fs24 \\u351\\'baTail\\par}";
        string uHexPlain = TableOps.RtfToPlainText(uHexFallbackRtf);
        string uHexRuns = string.Concat(RtfRunParser.Parse(uHexFallbackRtf, 12f, "Lora").SelectMany(l => l).Select(r => r.Text));
        Check("[1j] RtfToPlainText and RtfRunParser skip all 4 chars of \\'xx fallback after \\uN",
            uHexPlain == "şTail" && uHexRuns == "şTail",
            $"plain='{uHexPlain}', runs='{uHexRuns}'");
    }

    private static void TestMergeCellsAndUndoRedo()
    {
        var (page, table, _) = BuildTablePage(2, 2);
        var c00 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var c01 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var c10 = page.Texts.Single(t => t.TableRow == 1 && t.TableCol == 0);
        var c11 = page.Texts.Single(t => t.TableRow == 1 && t.TableCol == 1);

        // Simulate a live edit in c00 and c01 that has NOT been flushed to c00.Rtf / c01.Rtf yet.
        c00.Rtf = ""; // stale model before flush
        c01.Rtf = ""; // stale model before flush
        string liveRtf00 =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}{\\colortbl;\\red20\\green20\\blue19;}" +
            "{\\*\\generator Riched20}\\cf1\\f0\\fs24 Cell \\{0,0\\} \\\\root\\par}\0";
        string liveRtf01 =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Calibri;}}{\\colortbl;\\red0\\green0\\blue0;}" +
            "\\cf1\\f0\\fs24 Cell \\{0,1\\} caf\\'e9 \\u351?\\par}\0";

        bool reached00 = true, reached01 = true;
        string? baseline00 = "", baseline01 = "";

        bool FlushAndDisarm()
        {
            if (TextFlushPolicy.ShouldWriteBack(c00.Rtf, reached00, false, baseline00, liveRtf00))
                c00.Rtf = liveRtf00;
            if (TextFlushPolicy.ShouldWriteBack(c01.Rtf, reached01, false, baseline01, liveRtf01))
                c01.Rtf = liveRtf01;
            reached00 = false;
            reached01 = false;
            baseline00 = null;
            baseline01 = null;
            return true;
        }

        var undo = new UndoRedoManager();
        double origWidth00 = c00.Width;
        bool merged = TableOps.MergeCells(page, table, new[] { c00, c01 }, undo, "Lora", FlushAndDisarm);

        // Simulate RebuildTextLayer's own FlushTexts(releasing: true) immediately after MergeCells:
        if (TextFlushPolicy.ShouldWriteBack(c00.Rtf, reached00, false, baseline00, liveRtf00))
            c00.Rtf = liveRtf00;

        string mergedPlain = TableOps.RtfToPlainText(c00.Rtf);
        string expectedMergedPlain = "Cell {0,0} \\root Cell {0,1} café ş";
        var mergedRuns = RtfRunParser.Parse(c00.Rtf, 16f, "Lora");
        string mergedRunPlain = string.Join("\n", mergedRuns.Select(l => string.Concat(l.Select(r => r.Text))));

        Check("[2a] MergeCells flushes live edits before merging and produces clean joined plain text",
            merged && mergedPlain == expectedMergedPlain && mergedRunPlain == expectedMergedPlain,
            $"mergedPlain='{mergedPlain}'");
        Check("[2b] MergeCells sets top-left span to 2x1, widens top-left cell, and removes hidden cell",
            c00.CellColSpan == 2 && c00.CellRowSpan == 1 && c00.Width > origWidth00 &&
            page.Texts.Count == 3 && !page.Texts.Contains(c01),
            $"colSpan={c00.CellColSpan}, count={page.Texts.Count}");

        // Undo the merge:
        undo.Undo(page);
        string restoredPlain00 = TableOps.RtfToPlainText(c00.Rtf);
        string restoredPlain01 = TableOps.RtfToPlainText(c01.Rtf);
        Check("[2c] Undo of merge restores top-left cell's pre-merge RTF, span, width, and hidden cell",
            c00.CellColSpan == 1 && c00.CellRowSpan == 1 && Math.Abs(c00.Width - origWidth00) < 0.01 &&
            page.Texts.Count == 4 && page.Texts.Contains(c01) &&
            restoredPlain00 == "Cell {0,0} \\root" && restoredPlain01 == "Cell {0,1} café ş",
            $"restored00='{restoredPlain00}', restored01='{restoredPlain01}', count={page.Texts.Count}");

        // Redo the merge:
        undo.Redo(page);
        Check("[2d] Redo of merge re-applies merged RTF, span 2x1, and removes hidden cell",
            c00.CellColSpan == 2 && c00.CellRowSpan == 1 &&
            page.Texts.Count == 3 && !page.Texts.Contains(c01) &&
            TableOps.RtfToPlainText(c00.Rtf) == expectedMergedPlain,
            $"redoPlain='{TableOps.RtfToPlainText(c00.Rtf)}', count={page.Texts.Count}");

        // Donor-only merge (top-left empty, donor non-empty) + Undo restores empty top-left:
        c10.Rtf = "";
        c11.Rtf = TableOps.PlainTextToRtf("DonorOnly", "Lora");
        TableOps.MergeCells(page, table, new[] { c10, c11 }, undo, "Lora");
        bool donorTaken = TableOps.RtfToPlainText(c10.Rtf) == "DonorOnly";
        // Simulate InkSurface.Undo(): FlushAndDisarmTexts tears down _textUi before UndoManager.Undo(page)
        // so RebuildTextLayer's FlushTexts(releasing: true) cannot see a stale box for c10 when c10.Rtf is restored to "".
        var simulatedTextUi = new Dictionary<Guid, string> { [c10.Id] = c10.Rtf };
        simulatedTextUi.Clear(); // FlushAndDisarmTexts clears _textUi
        undo.Undo(page);
        if (simulatedTextUi.TryGetValue(c10.Id, out string? staleLive) &&
            TextFlushPolicy.ShouldWriteBack(c10.Rtf, false, false, null, staleLive))
        {
            c10.Rtf = staleLive;
        }
        bool donorUndone = string.IsNullOrEmpty(TableOps.RtfToPlainText(c10.Rtf)) &&
                           TableOps.RtfToPlainText(c11.Rtf) == "DonorOnly" &&
                           page.Texts.Contains(c11);
        Check("[2e] Donor-only merge adopts donor RTF and Undo restores empty top-left cell",
            donorTaken && donorUndone,
            $"donorTaken={donorTaken}, donorUndone={donorUndone}");

        // Save and reload via LibraryStore in isolated %TEMP%:
        var reloaded = SaveAndReloadPage(page);
        var reloaded00 = reloaded.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        Check("[2f] Merged table page survives LibraryStore save/reload with intact RTF and cell count",
            reloaded.Texts.Count == 3 && reloaded00.CellColSpan == 2 &&
            TableOps.RtfToPlainText(reloaded00.Rtf) == expectedMergedPlain,
            $"reloadedCount={reloaded.Texts.Count}, plain='{TableOps.RtfToPlainText(reloaded00.Rtf)}'");

        // [2g] Owner Ruling: Merge -> type appended text in merged cell -> Undo keeps typed words in first cell; Redo keeps them too:
        var (page2, table2, _) = BuildTablePage(1, 2);
        var undo2 = new UndoRedoManager();
        var mA = page2.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var mB = page2.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        mA.Rtf = TableOps.PlainTextToRtf("Alpha", "Lora");
        mB.Rtf = TableOps.PlainTextToRtf("Beta", "Lora");
        TableOps.MergeCells(page2, table2, new[] { mA, mB }, undo2, "Lora");
        mA.Rtf = TableOps.PlainTextToRtf("Alpha Beta Gamma", "Lora");
        undo2.Undo(page2);
        string mAAfterUndo = TableOps.RtfToPlainText(mA.Rtf);
        string mBAfterUndo = TableOps.RtfToPlainText(mB.Rtf);
        string mARtfBeforeRedo = mA.Rtf, mBRtfBeforeRedo = mB.Rtf;
        undo2.Redo(page2);
        string mAAfterRedo = TableOps.RtfToPlainText(mA.Rtf);
        // Owner ruling 2026-11-23: Redo = Merge again from what the cells hold NOW, so 'Gamma' (typed into A1)
        // comes before B1's 'Beta'; the Undo after the Redo restores exactly the pre-Redo state.
        undo2.Undo(page2);
        Check("[2g] Undo after typing in merged cell keeps typed words in first cell ('Alpha Gamma') and restores B1 ('Beta'); Redo merges again from the cells now ('Alpha Gamma Beta'); the Undo after it restores the pre-Redo RTF byte for byte",
            mAAfterUndo == "Alpha Gamma" && mBAfterUndo == "Beta" && mAAfterRedo == "Alpha Gamma Beta" &&
            mA.Rtf == mARtfBeforeRedo && mB.Rtf == mBRtfBeforeRedo && page2.Texts.Contains(mB),
            $"undoA='{mAAfterUndo}', undoB='{mBAfterUndo}', redoA='{mAAfterRedo}'");
        undo2.Redo(page2);

        // [2h] Merge -> middle insertion in merged cell -> Undo keeps whole current text in first cell (duplicate acceptable, loss not):
        undo2.Undo(page2);
        mA.Rtf = TableOps.PlainTextToRtf("Alpha", "Lora");
        mB.Rtf = TableOps.PlainTextToRtf("Beta", "Lora");
        var undoMid = new UndoRedoManager();
        TableOps.MergeCells(page2, table2, new[] { mA, mB }, undoMid, "Lora");
        mA.Rtf = TableOps.PlainTextToRtf("Alpha MID Beta", "Lora");
        undoMid.Undo(page2);
        Check("[2h] Undo after non-separable middle edit keeps whole current text in first cell and restores donor cell",
            TableOps.RtfToPlainText(mA.Rtf) == "Alpha MID Beta" && TableOps.RtfToPlainText(mB.Rtf) == "Beta",
            $"undoA='{TableOps.RtfToPlainText(mA.Rtf)}', undoB='{TableOps.RtfToPlainText(mB.Rtf)}'");

        // [2i] Merge -> replace text in merged cell -> Undo keeps current text in first cell:
        mA.Rtf = TableOps.PlainTextToRtf("Alpha", "Lora");
        mB.Rtf = TableOps.PlainTextToRtf("Beta", "Lora");
        var undoRep = new UndoRedoManager();
        TableOps.MergeCells(page2, table2, new[] { mA, mB }, undoRep, "Lora");
        mA.Rtf = TableOps.PlainTextToRtf("ReplacedText", "Lora");
        undoRep.Undo(page2);
        Check("[2i] Undo after replacing text in merged cell keeps replacement in first cell and restores donor cell",
            TableOps.RtfToPlainText(mA.Rtf) == "ReplacedText" && TableOps.RtfToPlainText(mB.Rtf) == "Beta",
            $"undoA='{TableOps.RtfToPlainText(mA.Rtf)}', undoB='{TableOps.RtfToPlainText(mB.Rtf)}'");

        // [2j] Merge -> Undo -> type ' Delta' in A1 -> Redo keeps 'Delta' in merged cell -> Undo mirror keeps 'Alpha Delta' in A1:
        mA.Rtf = TableOps.PlainTextToRtf("Alpha", "Lora");
        mB.Rtf = TableOps.PlainTextToRtf("Beta", "Lora");
        var undoRedoType = new UndoRedoManager();
        TableOps.MergeCells(page2, table2, new[] { mA, mB }, undoRedoType, "Lora");
        undoRedoType.Undo(page2);
        mA.Rtf = TableOps.PlainTextToRtf("Alpha Delta", "Lora");
        undoRedoType.Redo(page2);
        string afterRedoWithDelta = TableOps.RtfToPlainText(mA.Rtf);
        undoRedoType.Undo(page2);
        string afterSecondUndo = TableOps.RtfToPlainText(mA.Rtf);
        Check("[2j] Redo after typing in A1 preserves typed 'Delta' in merged cell and subsequent Undo preserves 'Alpha Delta'",
            afterRedoWithDelta == "Alpha Delta Beta" &&
            afterSecondUndo == "Alpha Delta" && TableOps.RtfToPlainText(mB.Rtf) == "Beta",
            $"redo='{afterRedoWithDelta}', undo2='{afterSecondUndo}'");

        // [2k] Single non-empty cell merge preserves rich RTF byte-for-byte (kills K7):
        string richSingleCellRtf =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}{\\colortbl;\\red224\\green49\\blue49;}" +
            "\\f0\\fs32 \\b Bold\\b0  \\i\\cf1 RedItalic\\cf0\\i0\\par}";
        mA.Rtf = richSingleCellRtf;
        mB.Rtf = "";
        var undoSingleRich = new UndoRedoManager();
        TableOps.MergeCells(page2, table2, new[] { mA, mB }, undoSingleRich, "Lora");
        Check("[2k] Merging one rich non-empty cell with an empty cell preserves rich RTF byte-for-byte",
            mA.Rtf == richSingleCellRtf,
            $"sameBytes={mA.Rtf == richSingleCellRtf}");
    }

    private static void TestSplitCellAndUndoRedo()
    {
        var (page, table, _) = BuildTablePage(2, 2);
        var undo = new UndoRedoManager();

        var topLeft = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        topLeft.Rtf = TableOps.PlainTextToRtf("TopLeft Text", "Lora");

        // Merge all 4 cells into a single 2x2 cell:
        var allFour = page.Texts.ToList();
        bool merged = TableOps.MergeCells(page, table, allFour, undo, "Lora");
        Check("[3a] 2x2 merge collapses 4 cells into 1 cell with span 2x2",
            merged && page.Texts.Count == 1 && topLeft.CellColSpan == 2 && topLeft.CellRowSpan == 2,
            $"count={page.Texts.Count}, span={topLeft.CellColSpan}x{topLeft.CellRowSpan}");

        // Split the 2x2 cell back into 4 cells (verifying flushLiveTexts is called once):
        int splitFlushCount = 0;
        bool split = TableOps.SplitCell(page, table, new[] { topLeft }, undo, () => { splitFlushCount++; return true; });
        var distinctIdsAfterSplit = page.Texts.Select(t => t.Id).Distinct().Count();
        var coordsAfterSplit = page.Texts
            .OrderBy(t => t.TableRow).ThenBy(t => t.TableCol)
            .Select(t => $"({t.TableRow},{t.TableCol}:{t.CellColSpan}x{t.CellRowSpan})")
            .ToArray();
        Check("[3b] SplitCell on 2x2 merged cell flushes live text once and produces 4 cells with distinct Ids and 1x1 spans",
            split && splitFlushCount == 1 && page.Texts.Count == 4 && distinctIdsAfterSplit == 4 &&
            string.Join(",", coordsAfterSplit) == "(0,0:1x1),(0,1:1x1),(1,0:1x1),(1,1:1x1)",
            $"flushCount={splitFlushCount}, count={page.Texts.Count}, distinctIds={distinctIdsAfterSplit}, coords={string.Join(",", coordsAfterSplit)}");

        // Undo the split: must return to 1 cell with 2x2 span (NOT 7 cells / duplicates!):
        undo.Undo(page);
        Check("[3c] Undo of SplitCell removes created cells and returns page to 1 cell with 2x2 span",
            page.Texts.Count == 1 && page.Texts[0] == topLeft &&
            topLeft.CellColSpan == 2 && topLeft.CellRowSpan == 2,
            $"count={page.Texts.Count}, span={topLeft.CellColSpan}x{topLeft.CellRowSpan}");

        // Save/reload after Undo of split to verify no duplicate Ids on disk:
        var reloadedUndo = SaveAndReloadPage(page);
        Check("[3d] LibraryStore save/reload after Undo of split has 1 cell with 2x2 span and no duplicates",
            reloadedUndo.Texts.Count == 1 &&
            reloadedUndo.Texts[0].CellColSpan == 2 && reloadedUndo.Texts[0].CellRowSpan == 2,
            $"reloadedUndoCount={reloadedUndo.Texts.Count}");

        // Redo the split and save/reload:
        undo.Redo(page);
        var reloadedRedo = SaveAndReloadPage(page);
        int distinctReloadedIds = reloadedRedo.Texts.Select(t => t.Id).Distinct().Count();
        Check("[3e] Redo of SplitCell and LibraryStore save/reload yields 4 distinct cells",
            page.Texts.Count == 4 && reloadedRedo.Texts.Count == 4 && distinctReloadedIds == 4,
            $"count={reloadedRedo.Texts.Count}, distinctIds={distinctReloadedIds}");
    }

    private static void TestHeaderRowToggleAndExport()
    {
        var (page, table, _) = BuildTablePage(2, 2);
        var undo = new UndoRedoManager();

        var c00 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var c01 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var c10 = page.Texts.Single(t => t.TableRow == 1 && t.TableCol == 0);

        string rtfBrace = TableOps.PlainTextToRtf("Header {A}", "Lora");
        string rtfBackslashB = TableOps.PlainTextToRtf("a\\b c", "Lora");
        string rtfBody = TableOps.PlainTextToRtf("Body {B}", "Lora");

        c00.Rtf = rtfBrace;
        c01.Rtf = rtfBackslashB;
        c10.Rtf = rtfBody;

        bool flushedBeforeToggle = false;
        bool toggledOn = TableOps.ToggleHeaderRow(page, table, undo, () => { flushedBeforeToggle = true; return true; });

        Check("[4a] ToggleHeaderRow flushes live text and enables table.HeaderRow without mutating cell RTF",
            toggledOn && flushedBeforeToggle && table.HeaderRow &&
            c00.Rtf == rtfBrace && c01.Rtf == rtfBackslashB &&
            TableOps.RtfToPlainText(c00.Rtf) == "Header {A}" &&
            TableOps.RtfToPlainText(c01.Rtf) == "a\\b c",
            $"HeaderRow={table.HeaderRow}, c00='{TableOps.RtfToPlainText(c00.Rtf)}', c01='{TableOps.RtfToPlainText(c01.Rtf)}'");

        var runs00On = TableOps.ParseCellRuns(page, c00);
        var runs01On = TableOps.ParseCellRuns(page, c01);
        var runs10On = TableOps.ParseCellRuns(page, c10);
        bool allBold00On = runs00On.SelectMany(l => l).All(r => r.Bold) &&
                           string.Concat(runs00On.SelectMany(l => l).Select(r => r.Text)) == "Header {A}";
        bool allBold01On = runs01On.SelectMany(l => l).All(r => r.Bold) &&
                           string.Concat(runs01On.SelectMany(l => l).Select(r => r.Text)) == "a\\b c";
        bool notBold10On = runs10On.SelectMany(l => l).All(r => !r.Bold) &&
                           string.Concat(runs10On.SelectMany(l => l).Select(r => r.Text)) == "Body {B}";
        Check("[4b] ParseCellRuns marks row-0 runs bold when HeaderRow is on and leaves row-1 normal",
            allBold00On && allBold01On && notBold10On,
            $"bold00={allBold00On}, bold01={allBold01On}, body10Normal={notBold10On}");

        // Export vector page to SVG and PDF to verify export path reflects header-row bold:
        const string fallbackFace = "QuillNoSuchFace";
        var vecTextsOn = new List<PdfVectorText>();
        foreach (var cell in new[] { c00, c01, c10 })
        {
            var lines = TableOps.ParseCellRuns(page, cell, 16f, fallbackFace);
            foreach (var line in lines)
            {
                if (line.Count == 0) continue;
                var adjusted = line.Select(r => r with { Font = fallbackFace }).ToList();
                vecTextsOn.Add(new PdfVectorText(
                    (float)cell.X, (float)cell.Y, 16f, "#141413",
                    string.Concat(adjusted.Select(r => r.Text)), fallbackFace, adjusted));
            }
        }
        var vecPageOn = new PdfVectorPage(600, 400, 0, 0, "#FAF9F5",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(), vecTextsOn);
        string svgOn = HtmlSvgExporter.PageToSvg(vecPageOn);
        byte[] pdfBytes = PdfExporter.CreateVector(new[] { vecPageOn });
        string pdfRaw = Encoding.Latin1.GetString(pdfBytes);
        string pdfStream = "";
        var pdfMatch = Regex.Match(pdfRaw, "obj\n<< /Length (\\d+) /Filter /FlateDecode >>\nstream\n");
        if (pdfMatch.Success)
        {
            using var src = new MemoryStream(pdfBytes, pdfMatch.Index + pdfMatch.Length, int.Parse(pdfMatch.Groups[1].Value));
            using var z = new ZLibStream(src, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            z.CopyTo(outMs);
            pdfStream = Encoding.Latin1.GetString(outMs.ToArray());
        }
        bool pdfHasBoldAndText = pdfStream.Contains("2 Tr") &&
                                 pdfStream.Contains("(Header {A}) Tj") &&
                                 pdfStream.Contains("(a\\\\b c) Tj");
        Check("[4c] SVG and PDF exporters emit bold styling for row-0 header cells and preserve 'Header {A}' and 'a\\b c'",
            svgOn.Contains("font-weight=\"bold\"") && svgOn.Contains("Header {A}") && svgOn.Contains("a\\b c") &&
            pdfHasBoldAndText,
            $"svgHasBold={svgOn.Contains("font-weight=\"bold\"")}, pdfHasBoldAndText={pdfHasBoldAndText}");

        // Toggle header row OFF:
        bool toggledOff = TableOps.ToggleHeaderRow(page, table, undo);
        var runs00Off = TableOps.ParseCellRuns(page, c00);
        var runs01Off = TableOps.ParseCellRuns(page, c01);
        bool normal00Off = runs00Off.SelectMany(l => l).All(r => !r.Bold) &&
                           string.Concat(runs00Off.SelectMany(l => l).Select(r => r.Text)) == "Header {A}";
        bool normal01Off = runs01Off.SelectMany(l => l).All(r => !r.Bold) &&
                           string.Concat(runs01Off.SelectMany(l => l).Select(r => r.Text)) == "a\\b c";
        Check("[4d] Second ToggleHeaderRow disables HeaderRow, unbolds row-0 runs, and keeps 'Header {A}' and 'a\\b c' intact",
            toggledOff && !table.HeaderRow && normal00Off && normal01Off &&
            c00.Rtf == rtfBrace && c01.Rtf == rtfBackslashB,
            $"HeaderRow={table.HeaderRow}, normal00={normal00Off}, normal01={normal01Off}");

        // Undo / Redo of HeaderRowAction:
        bool touchesText = undo.PeekUndo?.TouchesText ?? false;
        undo.Undo(page); // back to HeaderRow = true
        bool undoStateOk = table.HeaderRow && TableOps.ParseCellRuns(page, c00).SelectMany(l => l).All(r => r.Bold);
        undo.Redo(page); // back to HeaderRow = false
        bool redoStateOk = !table.HeaderRow && TableOps.ParseCellRuns(page, c00).SelectMany(l => l).All(r => !r.Bold);
        undo.Undo(page); // true
        undo.Undo(page); // false (initial)
        bool initialRestored = !table.HeaderRow && TableOps.RtfToPlainText(c00.Rtf) == "Header {A}" &&
                               TableOps.RtfToPlainText(c01.Rtf) == "a\\b c";
        Check("[4e] HeaderRowAction has TouchesText=true and flips cleanly through Undo and Redo",
            touchesText && undoStateOk && redoStateOk && initialRestored,
            $"touchesText={touchesText}, undoOk={undoStateOk}, redoOk={redoStateOk}, initialRestored={initialRestored}");

        // [4f] Display-only header bold: partial bold ('Name' bold + ' (kg)' plain) in a header cell
        // renders all-bold while HeaderRow is ON, never writes whole-cell \b into cell.Rtf on edit/recolour,
        // and turning HeaderRow OFF shows the exact stored formatting ('Name' bold, ' (kg)' plain).
        string partialBoldRtf =
            "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}{\\colortbl;\\red20\\green20\\blue19;}" +
            "\\pard\\cf1\\f0\\fs32 \\b Name\\b0  (kg)x\\par}";
        c00.Rtf = partialBoldRtf;
        TableOps.ToggleHeaderRow(page, table, undo); // ON
        var runsWhileOn = TableOps.ParseCellRuns(page, c00).SelectMany(l => l).ToList();
        bool allBoldWhileOn = runsWhileOn.Count >= 2 && runsWhileOn.All(r => r.Bold);
        TableOps.ToggleHeaderRow(page, table, undo); // OFF
        var runsWhileOff = TableOps.ParseCellRuns(page, c00).SelectMany(l => l).ToList();
        bool exactRunsRestoredWhenOff = runsWhileOff.Count == 2 &&
                                        runsWhileOff[0].Bold && runsWhileOff[0].Text == "Name" &&
                                        !runsWhileOff[1].Bold && runsWhileOff[1].Text == " (kg)x" &&
                                        c00.Rtf == partialBoldRtf;
        Check("[4f] Display-only header bold renders all runs bold while ON and preserves partial bold ('Name' bold, ' (kg)x' plain) when OFF",
            allBoldWhileOn && exactRunsRestoredWhenOff,
            $"allBoldWhileOn={allBoldWhileOn}, exactRunsRestoredWhenOff={exactRunsRestoredWhenOff}");
    }

    private static void TestInkSurfaceWiring()
    {
        string root = FindRepoRoot();
        string inkSurface = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "InkSurface.cs"));

        // [5a] Exact, method-scoped source checks (they replace the loose file-wide Contains of the first rounds).
        // Each entry names ONE method of InkSurface.cs and the statements that must stand in it, written in
        // whitespace-normalised form with comments removed. A statement must appear exactly once IN THAT METHOD,
        // and a sequence must be contiguous, so a one-token change, a removed line or a swapped order fails.
        var wiringFails = SourceCheck.Failures(inkSurface, out int wiringMethods, out int wiringStatements);
        bool noStamp = !inkSurface.Contains("StampHeaderBold");
        Check("[5a] InkSurface wiring, exact and method-scoped: merge/split/header/fill/border/undo/redo/disarm/selection/header-weight (3 sites)/export runs/heal calls each stand once, whole, in order, in their own method",
            wiringFails.Count == 0 && noStamp, wiringFails.Count == 0 ? $"{wiringMethods} methods, {wiringStatements} statements" : string.Join(", ", wiringFails));

        // [5b] Behavioural tests of the pure TableOps wiring helpers called by InkSurface:
        var (page, table, _) = BuildTablePage(2, 2);
        var otherTable = new ShapeElement { Kind = ShapeKind.Table, TRows = 1, TCols = 1 };
        page.Shapes.Add(otherTable);
        var c00 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var c01 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var otherCell = new TextElement { TableId = otherTable.Id, TableRow = 0, TableCol = 0 };
        var freeText = new TextElement { TableId = null, Rtf = "Hello" };
        page.Texts.Add(otherCell);
        page.Texts.Add(freeText);

        var undo = new UndoRedoManager();
        TableOps.ToggleHeaderRow(page, table, undo);
        bool disarmHeader = TableOps.ShouldDisarmBeforeUndoRedo(undo.PeekUndo);
        var colorAct = new RecolourTextsAction(new List<TextElement> { freeText }, "#E03131");
        bool disarmColor = TableOps.ShouldDisarmBeforeUndoRedo(colorAct);

        var selFromSelTexts = TableOps.ResolveSelectedTableCells(table, new[] { c00, otherCell, freeText }, c01);
        var selFromActiveBox = TableOps.ResolveSelectedTableCells(table, Array.Empty<TextElement>(), c01);
        var selFromOtherActive = TableOps.ResolveSelectedTableCells(table, Array.Empty<TextElement>(), otherCell);

        var selTexts = new List<TextElement> { c00, c01 };
        bool clearedWhenInside = TableOps.ClearStaleTextSelectionOnFocus(selTexts, c00);
        bool keptCountWhenInside = selTexts.Count == 2;
        bool clearedWhenOutside = TableOps.ClearStaleTextSelectionOnFocus(selTexts, freeText);
        bool emptyWhenOutside = selTexts.Count == 0;

        int rowColClearCallbacks = 0;
        TableOps.SelectTableRowCells(page, table, 0, selTexts, () => rowColClearCallbacks++);
        bool rowSelected = selTexts.Count == 2 && selTexts.Contains(c00) && selTexts.Contains(c01) && rowColClearCallbacks == 1;
        TableOps.SelectTableColumnCells(page, table, 1, selTexts, () => rowColClearCallbacks++);
        bool colSelected = selTexts.Count == 2 && selTexts.All(t => t.TableId == table.Id && t.TableCol == 1) && rowColClearCallbacks == 2;

        var dupCell = new TextElement { Id = c00.Id, TableId = table.Id, TableRow = 2, TableCol = 0 };
        page.Texts.Add(dupCell);
        int healed = TableOps.HealDuplicateTextIds(page);
        bool distinctAfterHeal = healed == 1 && dupCell.Id != c00.Id && page.Texts.Select(t => t.Id).Distinct().Count() == page.Texts.Count;

        Check("[5b] TableOps wiring helpers enforce disarm on table actions and (78.2) text recolours, table-scoped selection resolution, focus _selTexts clearing, row/col selection, and duplicate ID healing",
            disarmHeader && disarmColor && !TableOps.ShouldDisarmBeforeUndoRedo(new AddTextAction(freeText)) &&
            selFromSelTexts.Count == 1 && selFromSelTexts[0] == c00 &&
            selFromActiveBox.Count == 1 && selFromActiveBox[0] == c01 &&
            selFromOtherActive.Count == 0 &&
            !clearedWhenInside && keptCountWhenInside && clearedWhenOutside && emptyWhenOutside &&
            rowSelected && colSelected && distinctAfterHeal,
            $"disarmHeader={disarmHeader}, disarmColor={disarmColor}, selCounts=({selFromSelTexts.Count},{selFromActiveBox.Count},{selFromOtherActive.Count}), focusClear=({clearedWhenInside},{clearedWhenOutside}), heal={healed}");
    }

    private static void TestBoundaryAndEdgeCases()
    {
        // [6a] Empty, non-RTF, and bare-\par+\0 RTF inputs:
        string emptyOut = TableOps.RtfToPlainText("");
        string plainPassThrough = TableOps.RtfToPlainText("Already plain {text} \\ok\r\n");
        string bareParNul = TableOps.RtfToPlainText(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\f0\fs28 \par" + "\0}");
        Check("[6a] RtfToPlainText handles empty string, non-RTF pass-through, and bare \\par+\\0 empty cell",
            emptyOut == "" && plainPassThrough == "Already plain {text} \\ok" && bareParNul == "",
            $"empty='{emptyOut}', pass='{plainPassThrough}', bare='{bareParNul}'");

        // [6b] MergeCells boundary guards (<2 cells, reverse selection order):
        var (page, table, _) = BuildTablePage(2, 2);
        var undo = new UndoRedoManager();
        var c00 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var c01 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var c11 = page.Texts.Single(t => t.TableRow == 1 && t.TableCol == 1);
        c00.Rtf = TableOps.PlainTextToRtf("First", "Lora");
        c01.Rtf = TableOps.PlainTextToRtf("Second", "Lora");

        bool singleMerge = TableOps.MergeCells(page, table, new[] { c00 }, undo, "Lora");
        bool reverseOrderMerge = TableOps.MergeCells(page, table, new[] { c01, c00 }, undo, "Lora");
        Check("[6b] MergeCells rejects <2 cells and orders reversed selection by (TableRow, TableCol)",
            !singleMerge && reverseOrderMerge &&
            c00.CellColSpan == 2 && TableOps.RtfToPlainText(c00.Rtf) == "First Second",
            $"singleMerge={singleMerge}, merged='{TableOps.RtfToPlainText(c00.Rtf)}'");

        // [6c] SplitCell boundary guards (1x1 cell, multiple selected cells, non-origin (0,1)+(1,1) merge/split):
        undo.Undo(page);
        bool splitUnmerged = TableOps.SplitCell(page, table, new[] { c00 }, undo);
        bool splitMulti = TableOps.SplitCell(page, table, new[] { c00, c01 }, undo);
        bool mergedRightCol = TableOps.MergeCells(page, table, new[] { c01, c11 }, undo, "Lora");
        bool splitRightCol = TableOps.SplitCell(page, table, new[] { c01 }, undo);
        var restored11 = page.Texts.SingleOrDefault(t => t.TableRow == 1 && t.TableCol == 1);
        var (expectedX11, expectedY11, expectedW11, _) = TableOps.CellGeometry(table, 1, 1, 1, 1);
        Check("[6c] SplitCell rejects 1x1 or multi-cell selection and restores non-origin (1,1) cell geometry accurately",
            !splitUnmerged && !splitMulti && mergedRightCol && splitRightCol &&
            restored11 != null && Math.Abs(restored11.X - expectedX11) < 0.01 &&
            Math.Abs(restored11.Y - expectedY11) < 0.01 && Math.Abs(restored11.Width - expectedW11) < 0.01,
            $"splitUnmerged={splitUnmerged}, splitMulti={splitMulti}, restored11={(restored11 != null ? $"({restored11.X},{restored11.Y})" : "null")}");

        // [6d] Pre-existing bold RTF in row 0 survives HeaderRow ON -> OFF cycle (Owner Question scenario):
        string preBoldRtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\f0\fs32 \b AlreadyBold\b0  Normal\par}";
        c00.Rtf = preBoldRtf;
        TableOps.ToggleHeaderRow(page, table, undo); // ON
        var runsWhenHeaderOn = TableOps.ParseCellRuns(page, c00).SelectMany(l => l).ToList();
        bool allBoldWhenOn = runsWhenHeaderOn.All(r => r.Bold);
        TableOps.ToggleHeaderRow(page, table, undo); // OFF
        var runsWhenHeaderOff = TableOps.ParseCellRuns(page, c00).SelectMany(l => l).ToList();
        bool preBoldPreservedWhenOff = runsWhenHeaderOff.Count == 2 &&
                                       runsWhenHeaderOff[0].Bold && runsWhenHeaderOff[0].Text == "AlreadyBold" &&
                                       !runsWhenHeaderOff[1].Bold && runsWhenHeaderOff[1].Text == " Normal";
        Check("[6d] Pre-existing \\b in row-0 cell RTF is preserved after toggling HeaderRow ON then OFF",
            allBoldWhenOn && preBoldPreservedWhenOff && c00.Rtf == preBoldRtf,
            $"allBoldWhenOn={allBoldWhenOn}, preBoldPreservedWhenOff={preBoldPreservedWhenOff}");

        // [6e] No-op MergeCells / SplitCell does NOT invoke flushLiveTexts (preserving live reach latch):
        int noopFlushCount = 0;
        bool noopMerge1 = TableOps.MergeCells(page, table, new[] { c00 }, undo, "Lora", () => { noopFlushCount++; return true; });
        bool noopSplit1 = TableOps.SplitCell(page, table, new[] { c00 }, undo, () => { noopFlushCount++; return true; });
        bool noopSplit2 = TableOps.SplitCell(page, table, new[] { c00, c01 }, undo, () => { noopFlushCount++; return true; });
        Check("[6e] No-op MergeCells (<2 cells) and no-op SplitCell (1x1 or >1 cells) do not disarm live text boxes",
            !noopMerge1 && !noopSplit1 && !noopSplit2 && noopFlushCount == 0,
            $"noopFlushCount={noopFlushCount}");

        // [6f] Rectangular-only MergeCells (Round 7): merging a 1x2 cell (0,0)+(1,0) with (0,1) alone
        // is non-rectangular (missing (1,1)) and MUST be refused with zero flush; adding (1,1) completes
        // the 2x2 rectangle and merges cleanly, with Undo restoring all three pre-merge cells:
        var (pageRect, tableRect, _) = BuildTablePage(2, 2);
        var undoRect = new UndoRedoManager();
        var r00 = pageRect.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var r01 = pageRect.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var r10 = pageRect.Texts.Single(t => t.TableRow == 1 && t.TableCol == 0);
        var r11 = pageRect.Texts.Single(t => t.TableRow == 1 && t.TableCol == 1);
        r00.Rtf = TableOps.PlainTextToRtf("A", "Lora");
        r01.Rtf = TableOps.PlainTextToRtf("B", "Lora");
        r10.Rtf = TableOps.PlainTextToRtf("C", "Lora");
        r11.Rtf = TableOps.PlainTextToRtf("D", "Lora");
        TableOps.MergeCells(pageRect, tableRect, new[] { r00, r10 }, undoRect, "Lora"); // r00 is now 1x2 (colSpan=1, rowSpan=2)
        int nonRectFlushes = 0;
        bool nonRectRefused = !TableOps.MergeCells(pageRect, tableRect, new[] { r00, r01 }, undoRect, "Lora", () => { nonRectFlushes++; return true; })
                              && nonRectFlushes == 0 && pageRect.Texts.Count == 3;
        bool rectMerged = TableOps.MergeCells(pageRect, tableRect, new[] { r00, r01, r11 }, undoRect, "Lora");
        bool rectClean = rectMerged && pageRect.Texts.Count == 1 && pageRect.Texts[0] == r00 &&
                         r00.CellColSpan == 2 && r00.CellRowSpan == 2 &&
                         TableOps.RtfToPlainText(r00.Rtf) == "A C B D";
        undoRect.Undo(pageRect);
        bool rectUndoClean = pageRect.Texts.Count == 3 && pageRect.Texts.Contains(r01) && pageRect.Texts.Contains(r11) &&
                             r00.CellColSpan == 1 && r00.CellRowSpan == 2 &&
                             TableOps.RtfToPlainText(r00.Rtf) == "A C";
        Check("[6f] MergeCells refuses non-rectangular selection (1x2 + single adjacent cell, zero flush) and merges when full 2x2 rectangle is selected",
            nonRectRefused && rectClean && rectUndoClean,
            $"nonRectRefused={nonRectRefused}, rectClean={rectClean}, rectUndoClean={rectUndoClean}, countAfterMerge={pageRect.Texts.Count}");

        // [6g] L-shape, diagonal, and gapped selections are refused by IsRectangularCellSelection and MergeCells;
        // full 3x3 selection containing merged spans succeeds cleanly:
        var (pageDown, tableDown, _) = BuildTablePage(3, 3);
        var undoDown = new UndoRedoManager();
        var d00 = pageDown.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var d01 = pageDown.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var d02 = pageDown.Texts.Single(t => t.TableRow == 0 && t.TableCol == 2);
        var d10 = pageDown.Texts.Single(t => t.TableRow == 1 && t.TableCol == 0);
        var d11 = pageDown.Texts.Single(t => t.TableRow == 1 && t.TableCol == 1);
        var d12 = pageDown.Texts.Single(t => t.TableRow == 1 && t.TableCol == 2);
        var d21 = pageDown.Texts.Single(t => t.TableRow == 2 && t.TableCol == 1);
        var d20 = pageDown.Texts.Single(t => t.TableRow == 2 && t.TableCol == 0);
        var d22 = pageDown.Texts.Single(t => t.TableRow == 2 && t.TableCol == 2);
        d20.CellColSpan = 3;
        pageDown.Texts.Remove(d21);
        pageDown.Texts.Remove(d22);
        d11.CellRowSpan = 2; // intentionally overlaps row 2 col 1 -> non-rectangular/overlapping refused too
        bool lShapeRefused = !TableOps.MergeCells(pageDown, tableDown, new[] { d00, d01, d10 }, undoDown, "Lora");
        bool diagRefused = !TableOps.MergeCells(pageDown, tableDown, new[] { d00, d12 }, undoDown, "Lora");
        bool gapRefused = !TableOps.MergeCells(pageDown, tableDown, new[] { d00, d02 }, undoDown, "Lora");
        bool overlapRefused = !TableOps.IsRectangularCellSelection(pageDown, tableDown, new[] { d00, d01, d02, d10, d11, d12, d20 });
        d11.CellRowSpan = 1; // now clean non-overlapping 3x3 covering
        bool fullRectOk = TableOps.IsRectangularCellSelection(pageDown, tableDown, new[] { d00, d01, d02, d10, d11, d12, d20 }) &&
                          TableOps.MergeCells(pageDown, tableDown, new[] { d00, d01, d02, d10, d11, d12, d20 }, undoDown, "Lora") &&
                          pageDown.Texts.Count == 1 && d00.CellColSpan == 3 && d00.CellRowSpan == 3;
        Check("[6g] MergeCells refuses L-shape, diagonal, gap, and overlapping selections, and merges a complete 3x3 spanning rectangle",
            lShapeRefused && diagRefused && gapRefused && overlapRefused && fullRectOk,
            $"l={lShapeRefused} diag={diagRefused} gap={gapRefused} ov={overlapRefused} full={fullRectOk}");
    }
    // =====================================================================
    // 7. Fix round 3 (2026-11-23): Redo ruling, merge style, \deff and friends,
    //    exact checks that replace the loose ones.
    // =====================================================================
    private const string RichA =
        @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}{\colortbl ;\red20\green20\blue19;\red200\green30\blue30;}{\*\generator Riched20 10.0.22621}\viewkind4\uc1 \pard\tx720\cf1\f0\fs24 \b Bold\b0  plain \cf2 red\cf1\i  it\i0\par}";
    private const string RichB =
        @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}{\f1\fnil\fcharset0 Lora;}}{\colortbl ;\red0\green128\blue0;\red200\green30\blue30;}\viewkind4\uc1 \pard\sa200\cf1\f1\fs28 green \f0 seg {\field{\*\fldinst{HYPERLINK ""https://example.com/x""}}{\fldrslt{\ul\cf2 link}}}\f0  end\par}";

    private static string Plain(TextElement t) => TableOps.RtfToPlainText(t.Rtf);

    private static string Esc(string? s) => s == null ? "(null)" : "\"" + s.Replace("\r", "\\r").Replace("\n", "\\n") + "\"";

    private static void TestFixRound3()
    {
        // ---------------- 7a-7c: merge style (owner ruling 2026-11-23) ----------------
        var cA = new TextElement { Rtf = RichA };
        var cB = new TextElement { Rtf = RichB };
        string merged = TableOps.BuildMergedRtf(new[] { cA, cB }, cA, "Lora");
        var rA = RtfRunParser.Parse(RichA, 16f, "Lora").SelectMany(l => l).ToList();
        var rB = RtfRunParser.Parse(RichB, 16f, "Lora").SelectMany(l => l).ToList();
        var rM = RtfRunParser.Parse(merged, 16f, "Lora").SelectMany(l => l).ToList();
        // the single separating space is its own run, in the state A's last run left behind (italic switched off by \i0)
        var expectRuns = rA.Append(rA[^1] with { Text = " ", Italic = false }).Concat(rB).ToList();
        string runDiff = rM.SequenceEqual(expectRuns) ? "same"
            : "got " + string.Join("|", rM.Select(r => $"{r.Text}~{r.Font}~{r.Size}~{(r.Bold ? "B" : "-")}{(r.Italic ? "I" : "-")}~{r.Colour}"));
        Check("[7a] merging two rich cells keeps every run of both: text, size, font, bold, italic and colour of each run equal the source's (font and colour tables renumbered)",
            rM.Count == rA.Count + rB.Count + 1 && runDiff == "same", runDiff);
        Check("[7a] ...the joined text is exactly 'Bold plain red it green seg link end' and the link field is carried once with its underline",
            TableOps.RtfToPlainText(merged) == "Bold plain red it green seg link end" &&
            Regex.Matches(merged, Regex.Escape(@"HYPERLINK ""https://example.com/x""")).Count == 1 &&
            Regex.Matches(merged, Regex.Escape(@"\ul")).Count == 1 && merged.Contains(@"{\fldrslt{\ul\cf"),
            Esc(TableOps.RtfToPlainText(merged)));
        Check("[7a] ...the colour table is the first cell's plus the one new colour, the font table gains Segoe UI once",
            merged.Contains(@"{\colortbl ;\red20\green20\blue19;\red200\green30\blue30;\red0\green128\blue0;}") &&
            merged.Contains(@"{\f1\fnil\fcharset0 Segoe UI;}") && Regex.Matches(merged, Regex.Escape("Segoe UI")).Count == 1);

        // a cell that is not an RTF document (plain text in the model) falls back to the flat join: nothing is lost
        var flatA = new TextElement { Rtf = "Hello" };
        var flatB = new TextElement { Rtf = RichB };
        string flatMerged = TableOps.BuildMergedRtf(new[] { flatA, flatB }, flatA, "Lora");
        Check("[7b] a cell whose RTF is not a document falls back to the flat plain join and keeps every word",
            TableOps.RtfToPlainText(flatMerged) == "Hello green seg link end", Esc(TableOps.RtfToPlainText(flatMerged)));

        // an unbalanced group refuses the rich join (never a broken document)
        var badB = new TextElement { Rtf = RichB.Replace(@"\fs28 green", @"\fs28 {green") };
        string badMerged = TableOps.BuildMergedRtf(new[] { cA, badB }, cA, "Lora");
        Check("[7b] a cell with an unbalanced group refuses the rich join and falls back to the flat join",
            !badMerged.Contains(@"{\fldrslt") && TableOps.RtfToPlainText(badMerged).StartsWith("Bold plain red it "), Esc(TableOps.RtfToPlainText(badMerged)));

        // whole flow through MergeCells: Undo byte for byte, Redo merges again identically
        var (pg, tb, _) = BuildTablePage(1, 3);
        var a0 = pg.Texts.Single(t => t.TableCol == 0);
        var a1 = pg.Texts.Single(t => t.TableCol == 1);
        var a2 = pg.Texts.Single(t => t.TableCol == 2);
        a0.Rtf = RichA; a1.Rtf = RichB; a2.Rtf = "";
        var u7 = new UndoRedoManager();
        TableOps.MergeCells(pg, tb, new[] { a0, a1, a2 }, u7, "Lora");
        string firstMerge = a0.Rtf;
        u7.Undo(pg);
        bool undoExact = a0.Rtf == RichA && a1.Rtf == RichB && a2.Rtf == "" && pg.Texts.Count == 3;
        u7.Redo(pg);
        Check("[7c] MergeCells of two rich cells and an empty one: the merged cell is the rich join; Undo restores all three byte for byte; Redo (merge again) yields the identical join",
            firstMerge == merged && undoExact && a0.Rtf == firstMerge && pg.Texts.Count == 1, $"undoExact={undoExact}, redoSame={a0.Rtf == firstMerge}");

        // ---------------- 7d-7i: Redo = merge again from what the cells hold now ----------------
        string Rtf(string plain) => TableOps.PlainTextToRtf(plain, "Lora");
        (NotePage Page, TextElement A, TextElement B, UndoRedoManager U) Pair(string a, string b)
        {
            var (p, t, _) = BuildTablePage(1, 2);
            var ca = p.Texts.Single(x => x.TableCol == 0);
            var cb = p.Texts.Single(x => x.TableCol == 1);
            ca.Rtf = a.Length == 0 ? "" : Rtf(a);
            cb.Rtf = b.Length == 0 ? "" : Rtf(b);
            var u = new UndoRedoManager();
            TableOps.MergeCells(p, t, new[] { ca, cb }, u, "Lora");
            return (p, ca, cb, u);
        }

        // P1: middle edit after Undo, then five Undo/Redo cycles
        {
            var (p, A, B, U) = Pair("Alpha Beta", "Beta");
            U.Undo(p);
            A.Rtf = Rtf("Alpha MID Beta");
            string pre = A.Rtf, preB = B.Rtf;
            var seen = new List<string>(); bool exact = true;
            for (int i = 0; i < 5; i++)
            {
                U.Redo(p);
                seen.Add(Plain(A));
                U.Undo(p);
                exact &= A.Rtf == pre && B.Rtf == preB && p.Texts.Contains(B) && A.CellColSpan == 1;
            }
            Check("[7d] P1: A='Alpha MID Beta' typed after Undo, Redo merges AGAIN in order ('Alpha MID Beta Beta', nothing reordered), the same on all 5 cycles, and every Undo restores the pre-Redo RTF byte for byte",
                seen.All(s => s == "Alpha MID Beta Beta") && exact, string.Join(" / ", seen.Select(Esc)));
        }
        // P2: replacement after Undo, no donor text grows over 5 cycles
        {
            var (p, A, B, U) = Pair("Alpha", "Beta");
            U.Undo(p);
            A.Rtf = Rtf("Replaced");
            var seen = new List<string>(); var afterUndo = new List<string>();
            for (int i = 0; i < 5; i++)
            {
                U.Redo(p);
                seen.Add(Plain(A));
                U.Undo(p);
                afterUndo.Add(Plain(A) + "/" + Plain(B));
            }
            Check("[7d] P2: A='Replaced' after Undo: 5 cycles all give 'Replaced Beta' on Redo and 'Replaced'/'Beta' on Undo (no 'Beta' piles up, no word lost)",
                seen.All(s => s == "Replaced Beta") && afterUndo.All(s => s == "Replaced/Beta"),
                string.Join(" / ", seen.Select(Esc)) + " ## " + string.Join(" / ", afterUndo));
        }
        // P3: empty first cell, text typed into it after Undo: first cell's text comes FIRST
        {
            var (p, A, B, U) = Pair("", "Beta");
            U.Undo(p);
            bool backEmpty = Plain(A) == "" && Plain(B) == "Beta";
            A.Rtf = Rtf("First");
            string pre = A.Rtf;
            U.Redo(p);
            string r1 = Plain(A);
            U.Undo(p);
            bool preExact = A.Rtf == pre;
            U.Redo(p);
            string r2 = Plain(A);
            Check("[7d] P3: empty A1 + 'Beta' merged, Undone, 'First' typed in A1: Redo gives 'First Beta' (A1 first), again after another cycle, and Undo gives A1 back byte for byte",
                backEmpty && r1 == "First Beta" && r2 == "First Beta" && preExact, $"{Esc(r1)} {Esc(r2)}");
        }
        // P4: text prepended to the merged cell, Undo keeps it in A1, Redo puts it in order
        {
            var (p, A, B, U) = Pair("", "Beta");
            A.Rtf = Rtf("First Beta");            // user typed 'First ' in front of the merged 'Beta'
            U.Undo(p);
            string aU = Plain(A), bU = Plain(B);
            U.Redo(p);
            string r1 = Plain(A);
            Check("[7d] P4: 'First ' typed in front of the merged 'Beta': Undo gives A1='First' B1='Beta'; Redo gives 'First Beta'",
                aU == "First" && bU == "Beta" && r1 == "First Beta", $"{Esc(aU)} {Esc(bU)} {Esc(r1)}");
        }
        // the 2026-10-26 rule applies again after a Redo: typing into the merged cell after the Redo is kept by the next Undo
        {
            var (p, A, B, U) = Pair("Alpha", "Beta");
            U.Undo(p);
            A.Rtf = Rtf("Alpha X");
            U.Redo(p);
            string merged1 = Plain(A);
            A.Rtf = Rtf(Plain(A) + " Z");          // typed into the merged cell after the Redo
            U.Undo(p);
            Check("[7e] after a Redo, typing into the merged cell and Undo keeps the typing in the first cell and gives B1 back (2026-10-26 rule again)",
                merged1 == "Alpha X Beta" && Plain(A) == "Alpha X Z" && Plain(B) == "Beta" && p.Texts.Contains(B),
                $"{Esc(merged1)} {Esc(Plain(A))} {Esc(Plain(B))}");
        }
        // an edited donor cell: Redo merges what it holds now
        {
            var (p, A, B, U) = Pair("Alpha", "Beta");
            U.Undo(p);
            B.Rtf = Rtf("Beta2");
            U.Redo(p);
            string r = Plain(A);
            U.Undo(p);
            Check("[7e] a donor cell edited after Undo: Redo merges the donor's current text; Undo gives it back as it was just before the Redo",
                r == "Alpha Beta2" && Plain(B) == "Beta2" && Plain(A) == "Alpha", $"{Esc(r)} {Esc(Plain(B))}");
        }

        // ---------------- 7f-7h: rectangular-only merge (Round 7 replaces bounding-box closure) ----------------
        {
            // upward span inside a 4x2 rectangle: disconnected (2,0)+(2,2) is refused; selecting all cells in rows 1..2 cols 0..3 merges to 4x2
            var (p, t, cells) = BuildTablePage(3, 4);
            TextElement C(int r, int c) => p.Texts.Single(x => x.TableRow == r && x.TableCol == c);
            var y = C(1, 1); y.CellRowSpan = 2; p.Texts.Remove(C(2, 1));
            var w = C(1, 2); w.CellColSpan = 2; p.Texts.Remove(C(1, 3));
            var u = new UndoRedoManager();
            bool refused = !TableOps.MergeCells(p, t, new[] { C(2, 0), C(2, 2) }, u, "Lora") && p.Texts.Count == 10;
            var fullRect = p.Texts.Where(x => x.TableRow >= 1).ToList();
            bool ok = TableOps.MergeCells(p, t, fullRect, u, "Lora");
            var top = p.Texts.Single(x => x.TableRow == 1 && x.TableCol == 0);
            Check("[7f] non-rectangular (2,0)+(2,2) is refused; selecting the complete 4x2 rectangle with spanned cells merges cleanly (row 0 untouched)",
                refused && ok && top.CellColSpan == 4 && top.CellRowSpan == 2 && p.Texts.Count == 5,
                $"refused={refused} span={top.CellColSpan}x{top.CellRowSpan} count={p.Texts.Count}");
        }
        {
            // leftward span inside a 2x4 rectangle: disconnected (0,2)+(2,2) is refused; selecting all cells in cols 1..2 merges to 2x4
            var (p, t, cells) = BuildTablePage(4, 3);
            TextElement C(int r, int c) => p.Texts.Single(x => x.TableRow == r && x.TableCol == c);
            var y = C(1, 1); y.CellColSpan = 2; p.Texts.Remove(C(1, 2));
            var w = C(2, 1); w.CellRowSpan = 2; p.Texts.Remove(C(3, 1));
            var u = new UndoRedoManager();
            bool refused = !TableOps.MergeCells(p, t, new[] { C(0, 2), C(2, 2) }, u, "Lora") && p.Texts.Count == 10;
            var fullRect = p.Texts.Where(x => x.TableCol >= 1).ToList();
            bool ok = TableOps.MergeCells(p, t, fullRect, u, "Lora");
            var top = p.Texts.Single(x => x.TableRow == 0 && x.TableCol == 1);
            Check("[7g] non-rectangular (0,2)+(2,2) is refused; selecting the complete 2x4 rectangle with spanned cells merges cleanly (column 0 untouched)",
                refused && ok && top.CellColSpan == 2 && top.CellRowSpan == 4 && p.Texts.Count == 5,
                $"refused={refused} span={top.CellColSpan}x{top.CellRowSpan} count={p.Texts.Count}");
        }
        {
            // rightward span inside a 3x3 rectangle: disconnected (0,0)+(2,0) is refused; selecting all cells in the 3x3 merges to 3x3
            var (p, t, cells) = BuildTablePage(3, 3);
            TextElement C(int r, int c) => p.Texts.Single(x => x.TableRow == r && x.TableCol == c);
            var y = C(1, 0); y.CellColSpan = 2; p.Texts.Remove(C(1, 1));
            var w = C(2, 1); w.CellColSpan = 2; p.Texts.Remove(C(2, 2));
            var u = new UndoRedoManager();
            bool refused = !TableOps.MergeCells(p, t, new[] { C(0, 0), C(2, 0) }, u, "Lora") && p.Texts.Count == 7;
            bool ok = TableOps.MergeCells(p, t, p.Texts.ToList(), u, "Lora");
            var top = p.Texts.Single(x => x.TableRow == 0 && x.TableCol == 0);
            Check("[7h] non-rectangular (0,0)+(2,0) is refused; selecting the complete 3x3 rectangle with spanned cells merges cleanly",
                refused && ok && top.CellColSpan == 3 && top.CellRowSpan == 3 && p.Texts.Count == 1,
                $"refused={refused} span={top.CellColSpan}x{top.CellRowSpan} count={p.Texts.Count}");
        }

        // ---------------- 7i: header cell is row 0 only (R11) ----------------
        {
            var (p, t, _) = BuildTablePage(3, 2);
            t.HeaderRow = true;
            var r0 = p.Texts.Single(x => x.TableRow == 0 && x.TableCol == 0);
            var r1 = p.Texts.Single(x => x.TableRow == 1 && x.TableCol == 0);
            var r2 = p.Texts.Single(x => x.TableRow == 2 && x.TableCol == 0);
            bool on = TableOps.IsHeaderCell(t, r0) && !TableOps.IsHeaderCell(t, r1) && !TableOps.IsHeaderCell(t, r2) &&
                      TableOps.IsHeaderCell(p, r0) && !TableOps.IsHeaderCell(p, r1) && !TableOps.IsHeaderCell(p, r2);
            t.HeaderRow = false;
            bool off = !TableOps.IsHeaderCell(t, r0) && !TableOps.IsHeaderCell(p, r0);
            Check("[7i] IsHeaderCell: only row 0, only while HeaderRow is on, both overloads", on && off, $"on={on} off={off}");
        }

        // ---------------- 7j: signed \u emission (R3) ----------------
        Check("[7j] EscapeRtf writes code points above 32767 as the signed 16-bit \\u-N the RTF spec asks for (R3)",
            TableOps.EscapeRtf("\u9B1C\u0100\ud83d\ude00") == @"\u-25828?\u256?\u-10179?\u-8704?", TableOps.EscapeRtf("\u9B1C\u0100\ud83d\ude00"));
        {
            string round = TableOps.PlainTextToRtf("\u9B1C \u0100 \ud83d\ude00", "Lora");
            Check("[7j] ...and the signed form reads back through both walkers",
                TableOps.RtfToPlainText(round) == "\u9B1C \u0100 \ud83d\ude00" &&
                string.Concat(RtfRunParser.Parse(round, 16f, "Lora").SelectMany(l => l).Select(r => r.Text)) == "\u9B1C \u0100 \ud83d\ude00");
        }

        // ---------------- 7k: Do is idempotent for the cells it adds / removes (K2) ----------------
        {
            var (p, t, _) = BuildTablePage(2, 2);
            var u = new UndoRedoManager();
            var top = p.Texts.Single(x => x.TableRow == 0 && x.TableCol == 0);
            TableOps.MergeCells(p, t, p.Texts.ToList(), u, "Lora");
            TableOps.SplitCell(p, t, new[] { top }, u);
            var splitAct = u.PeekUndo!;
            splitAct.Do(p);                       // a second Do while the created cells are already on the page
            splitAct.Do(p);
            bool noDupes = p.Texts.Count == 4 && p.Texts.Select(x => x.Id).Distinct().Count() == 4;
            u.Undo(p);                            // undo the split
            var mergeAct = u.PeekUndo!;
            u.Undo(p);                            // undo the merge: the three hidden cells come back
            mergeAct.Undo(p);                     // a second Undo while they are already on the page
            bool noMergeDupes = p.Texts.Count == 4 && p.Texts.Select(x => x.Id).Distinct().Count() == 4;
            Check("[7k] CellSplitAction.Do and CellMergeAction.Undo never add a cell that is already on the page (K2)", noDupes && noMergeDupes,
                $"splitCount={noDupes}, mergeUndoCount={noMergeDupes}");
        }

        // ---------------- 7l: flush order of the cell fill / border / undo paths (K12, R26, R21) ----------------
        {
            var (p, t, _) = BuildTablePage(1, 2);
            var c0 = p.Texts.Single(x => x.TableCol == 0);
            var c1 = p.Texts.Single(x => x.TableCol == 1);
            var u = new UndoRedoManager();
            var log = new List<string>();
            bool pushed = TableOps.SetSelectedCellsFill(() => { log.Add("flush"); return true; }, () => { log.Add("resolve"); return new[] { c0, c1 }; }, "#336699", a => { log.Add("push"); u.Push(a, p); });
            bool filled = c0.FillColor == "#336699" && c1.FillColor == "#336699";
            u.Undo(p);
            bool undone = c0.FillColor == null && c1.FillColor == null;
            Check("[7l] SetSelectedCellsFill flushes the live boxes first, then resolves the selection, then pushes one action; Undo clears the fill",
                pushed && string.Join(",", log) == "flush,resolve,push" && filled && undone, string.Join(",", log));
            log.Clear();
            bool none = TableOps.SetSelectedCellsFill(() => { log.Add("flush"); return true; }, () => { log.Add("resolve"); return Array.Empty<TextElement>(); }, "#336699", a => log.Add("push"));
            Check("[7l] ...with nothing selected it still flushes, and pushes nothing", !none && string.Join(",", log) == "flush,resolve");
            log.Clear();
            bool bPushed = TableOps.SetSelectedCellsBorder(() => { log.Add("flush"); return true; }, () => { log.Add("resolve"); return new[] { c0 }; }, "#112233", 2.5f, a => { log.Add("push"); u.Push(a, p); });
            bool bSet = c0.BorderColor == "#112233" && c0.BorderWidth == 2.5f && c1.BorderColor == null && c0.FillColor == null;
            u.Undo(p);
            Check("[7l] SetSelectedCellsBorder: same order (flush, resolve, push), sets colour and width on the selected cell only, Undo clears them",
                bPushed && string.Join(",", log) == "flush,resolve,push" && bSet && c0.BorderColor == null && c0.BorderWidth == null, string.Join(",", log));
            log.Clear();
            bool bNone = TableOps.SetSelectedCellsBorder(() => { log.Add("flush"); return true; }, () => { log.Add("resolve"); return Array.Empty<TextElement>(); }, "#112233", 2.5f, a => log.Add("push"));
            Check("[7l] ...border with nothing selected: flush, resolve, no push", !bNone && string.Join(",", log) == "flush,resolve");

            var merge = new CellMergeAction(c0, 1, 1, 2, 1, new List<TextElement> { c1 });
            var recolour = new RecolourTextsAction(new List<TextElement> { c0 }, "#C81E1E");
            var logU = new List<string>();
            TableOps.FlushBeforeUndoRedo(merge, () => { logU.Add("disarm"); return true; }, () => { logU.Add("flush"); return true; });
            TableOps.FlushBeforeUndoRedo(new CellSplitAction(c0, 2, 1, new List<TextElement>()), () => { logU.Add("disarm"); return true; }, () => { logU.Add("flush"); return true; });
            TableOps.FlushBeforeUndoRedo(new HeaderRowAction(t, false, true), () => { logU.Add("disarm"); return true; }, () => { logU.Add("flush"); return true; });
            TableOps.FlushBeforeUndoRedo(recolour, () => { logU.Add("disarm"); return true; }, () => { logU.Add("flush"); return true; });
            TableOps.FlushBeforeUndoRedo(null, () => { logU.Add("disarm"); return true; }, () => { logU.Add("flush"); return true; });
            Check("[7l] FlushBeforeUndoRedo: merge, split, header and recolour actions disarm (78.2: a recolour keeps later words itself); no action takes the ordinary flush",
                string.Join(",", logU) == "disarm,disarm,disarm,disarm,flush", string.Join(",", logU));
        }

        // ---------------- 7m-7n: \deffN, \~ \_ \- (P6) and trailing blank lines (P9) ----------------
        {
            string p6 = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset238 Lora;}}\'ba\~\_\-x\par}";
            string viaTo = TableOps.RtfToPlainText(p6);
            var runs = RtfRunParser.Parse(p6, 16f, "Fallback").SelectMany(l => l).ToList();
            string viaRuns = string.Concat(runs.Select(r => r.Text));
            Check("[7m] P6: RtfRunParser reads \\deff0 (code page 1250 for \\'ba) and maps \\~ \\_ \\- exactly like RtfToPlainText: both give 'ş -x', in the \\deff font",
                viaTo == "\u015F -x" && viaRuns == "\u015F -x" && runs.All(r => r.Font == "Lora"), $"{Esc(viaTo)} {Esc(viaRuns)} font={runs.FirstOrDefault()?.Font}");
            string deff1 = @"{\rtf1\ansi\deff1{\fonttbl{\f0\fnil\fcharset0 A;}{\f1\fnil\fcharset162 B;}}\'fe\par}";
            var runs1 = RtfRunParser.Parse(deff1, 16f, "Fallback").SelectMany(l => l).ToList();
            Check("[7m] ...\\deff1 selects font 1 (Turkish code page 1254: \\'fe is 'ş') and its name",
                string.Concat(runs1.Select(r => r.Text)) == "\u015F" && runs1[0].Font == "B" && TableOps.RtfToPlainText(deff1) == "\u015F",
                Esc(string.Concat(runs1.Select(r => r.Text))));
            string body = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset238 A;}{\f3\fnil\fcharset0 B;}}\\deff3 \'ba\par}";
            Check("[7m] ...and a body text that spells '\\deff3' (escaped) does not change the default font, in either reader",
                TableOps.RtfToPlainText(body) == @"\deff3 " + "\u015F" &&
                string.Concat(RtfRunParser.Parse(body, 16f, "F").SelectMany(l => l).Select(r => r.Text)) == @"\deff3 " + "\u015F");
            Check("[7m] ...a \\'xx before any \\f with no \\deff decodes through font 0's code page (F10) while keeping the caller's font",
                string.Concat(RtfRunParser.Parse(@"{\rtf1\ansi{\fonttbl{\f0\fnil\fcharset238 A;}}\'ba\par}", 16f, "Caller").SelectMany(l => l).Select(r => r.Text)) == "\u015F" &&
                RtfRunParser.Parse(@"{\rtf1\ansi{\fonttbl{\f0\fnil\fcharset238 A;}}\'ba\par}", 16f, "Caller")[0][0].Font == "Caller");
        }
        {
            string trail = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\f0\fs24 Line1\par\par}";
            string viaTo = TableOps.RtfToPlainText(trail);
            string viaRuns = string.Join("\n", RtfRunParser.Parse(trail, 16f, "Lora").Select(l => string.Concat(l.Select(r => r.Text))));
            Check("[7n] P9 (decision, not a defect): trailing blank paragraphs are dropped by BOTH readers, so a stored note's accumulated empty paragraphs (section 50) never show up as blank lines",
                viaTo == "Line1" && viaRuns == "Line1", $"{Esc(viaTo)} {Esc(viaRuns)}");
        }
        {
            // P8: the font reported is the one in force when the first character is emitted (a switch before any text counts)
            string p8 = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset0 Calibri;}}\fs24 \f1\f0\f1 Hello\par}";
            string plain8 = TableOps.RtfToPlainText(p8, out float fs8, out string ff8);
            Check("[7o] P8: font switches before the first character report the font the text is in (Calibri), size 12, text 'Hello'",
                plain8 == "Hello" && ff8 == "Calibri" && Math.Abs(fs8 - 12f) < 0.01f, $"{Esc(plain8)} {ff8} {fs8}");
        }

        // ---------------- 7p: the merged cell reaches exports and copies with every run (owner ruling 2026-11-23) ----------------
        {
            var (p, t, _) = BuildTablePage(1, 2);
            var m0 = p.Texts.Single(x => x.TableCol == 0);
            var m1 = p.Texts.Single(x => x.TableCol == 1);
            m0.Rtf = RichA; m1.Rtf = RichB;
            var u = new UndoRedoManager();
            TableOps.MergeCells(p, t, new[] { m0, m1 }, u, "Lora");
            const string face = "QuillNoSuchFace";
            var texts = new List<PdfVectorText>();
            foreach (var line in TableOps.ParseCellRuns(p, m0, 16f, face))
            {
                if (line.Count == 0) continue;
                var adj = line.Select(r => r with { Font = face }).ToList();
                texts.Add(new PdfVectorText((float)m0.X, (float)m0.Y, 16f, "#141413", string.Concat(adj.Select(r => r.Text)), face, adj));
            }
            var vp = new PdfVectorPage(600, 400, 0, 0, "#FAF9F5", new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(), texts);
            string svg = HtmlSvgExporter.PageToSvg(vp);
            byte[] pdf = PdfExporter.CreateVector(new[] { vp });
            string raw = Encoding.Latin1.GetString(pdf);
            string stream = "";
            var mm = Regex.Match(raw, "obj\n<< /Length (\\d+) /Filter /FlateDecode >>\nstream\n");
            if (mm.Success)
            {
                using var src = new MemoryStream(pdf, mm.Index + mm.Length, int.Parse(mm.Groups[1].Value));
                using var z = new ZLibStream(src, CompressionMode.Decompress);
                using var o = new MemoryStream();
                z.CopyTo(o);
                stream = Encoding.Latin1.GetString(o.ToArray());
            }
            Check("[7p] SVG/HTML export of the merged cell shows the bold run, the italic run, the red run (#C81E1E) and the green run (#008000)",
                svg.Contains("font-weight=\"bold\"") && svg.Contains("font-style=\"italic\"") && svg.Contains("fill=\"#C81E1E\"") && svg.Contains("fill=\"#008000\"") &&
                svg.Contains(">Bold<") && svg.Contains(">link<"), $"bold={svg.Contains("font-weight=\"bold\"")} italic={svg.Contains("font-style=\"italic\"")} red={svg.Contains("fill=\"#C81E1E\"")} green={svg.Contains("fill=\"#008000\"")}");
            Check("[7p] PDF export of the merged cell: the bold run is drawn bold (2 Tr), only once, and the red and green runs set their own colour",
                Regex.Matches(stream, "2 Tr").Count == 1 && stream.Contains("0.784314 0.117647 0.117647 rg") && stream.Contains("0 0.501961 0 rg"),
                $"2Tr={Regex.Matches(stream, "2 Tr").Count} rg={string.Join(";", Regex.Matches(stream, @"[\d. ]+ rg").Select(x => x.Value.Trim()))}");
            // PNG / copy-as-image / thumbnail text goes through MapColourSpans (colour per run): the merged cell's coloured runs are placed
            var spanPlain = TableOps.RtfToPlainText(m0.Rtf);
            var spans = RtfRunParser.MapColourSpans(spanPlain, TableOps.ParseCellRuns(p, m0, 16f, "Lora"));
            string spanText = spans == null ? "(null)" : string.Join("|", spans.Select(s => $"{spanPlain.Substring(s.Start, s.Length)}={s.Colour}"));
            Check("[7p] PNG / copy-as-image text: the raster's per-run colour spans cover the merged cell's red and green runs ('red' and 'green ' and 'seg ' and 'link')",
                spans != null && spanText.Contains("red=#C81E1E") && spanText.Contains("green =#008000") && spanText.Contains("seg =#008000") && spanText.Contains("link=#C81E1E"), spanText);
            var copy = m0.CloneAsFreeBox();
            var cr = RtfRunParser.Parse(copy.Rtf, 16f, "Lora").SelectMany(l => l).ToList();
            var orig = RtfRunParser.Parse(m0.Rtf, 16f, "Lora").SelectMany(l => l).ToList();
            Check("[7p] copy-paste of the merged cell (CloneAsFreeBox) carries the same RTF: byte for byte, so every run, and the link field",
                copy.Rtf == m0.Rtf && cr.SequenceEqual(orig) && copy.Rtf.Contains("HYPERLINK"), $"sameRtf={copy.Rtf == m0.Rtf}");
        }

        // ---------------- 7q: leading / trailing blanks and paragraph ends of a cell are trimmed like the plain join ----------------
        {
            const string richC = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\viewkind4\uc1 \pard\f0\fs24 \par   lead \b bold\b0   trail  \par\par}";
            var cC = new TextElement { Rtf = richC };
            var cD = new TextElement { Rtf = TableOps.PlainTextToRtf("x", "Lora") };
            string mergedCD = TableOps.BuildMergedRtf(new[] { cC, cD }, cC, "Lora");
            Check("[7q] a rich cell with a leading paragraph end and blanks and trailing blanks and paragraph ends merges as 'lead bold  trail x' and keeps its bold run (the rich join, not the flat fallback)",
                TableOps.RtfToPlainText(mergedCD) == "lead bold  trail x" && mergedCD.Contains(@"\b bold\b0"), Esc(TableOps.RtfToPlainText(mergedCD)));
        }

        // ---------------- 7r: AppendPlainToRtf (the typing Undo puts back on the first cell's own document) ----------------
        {
            string baseRtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\fs24 \b Bold\b0\par}";
            string r1 = TableOps.AppendPlainToRtf(baseRtf, "5x")!;
            Check("[7r] AppendPlainToRtf types at the end of the last paragraph; after a bare control word it adds the delimiter so the first typed characters are not swallowed",
                r1 == @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\fs24 \b Bold\b0 5x\par}" && TableOps.RtfToPlainText(r1) == "Bold5x", r1);
            string esc = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\fs24 x\\b\par}";
            string r2 = TableOps.AppendPlainToRtf(esc, " y")!;
            Check("[7r] ...an escaped backslash before the cut is text, not a control word: no delimiter is added",
                r2 == @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\fs24 x\\b y\par}" && TableOps.RtfToPlainText(r2) == @"x\b y", r2);
            string noPar = @"{\rtf1\ansi{\fonttbl{\f0 Lora;}}\fs24 Hi}";
            string tail = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\fs24 Hi\\par\r\n}\r\n\0";
            Check("[7r] ...a document with no final \\par gets the text before its closing brace; a trailing CRLF and NUL are kept after it; a non-RTF or empty input answers null",
                TableOps.AppendPlainToRtf(noPar, "!") == @"{\rtf1\ansi{\fonttbl{\f0 Lora;}}\fs24 Hi!}" &&
                TableOps.AppendPlainToRtf(tail, "Z") == "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\fs24 Hi" + "Z" + "\\par\r\n}\r\n\0" &&
                TableOps.AppendPlainToRtf("plain", "Z") == null && TableOps.AppendPlainToRtf("", "Z") == null && TableOps.AppendPlainToRtf(null, "Z") == null);
        }

        // ---------------- 7s: the first Do applies the merge the caller computed; a Redo records every affected cell first ----------------
        {
            var (p, t, _) = BuildTablePage(1, 2);
            var a = p.Texts.Single(x => x.TableCol == 0);
            var b = p.Texts.Single(x => x.TableCol == 1);
            a.Rtf = TableOps.PlainTextToRtf("A1", "Lora");
            b.Rtf = TableOps.PlainTextToRtf("B1", "Lora");
            string forced = TableOps.PlainTextToRtf("FORCED", "Lora");
            double w0 = a.Width;
            var act = new CellMergeAction(a, 1, 1, 2, 1, new List<TextElement> { b }, a.Rtf, forced, w0, 999);
            act.Do(p);
            bool first = a.Rtf == forced && a.Width == 999 && !p.Texts.Contains(b) && a.CellColSpan == 2;
            act.Undo(p);
            a.Width = 77;                           // the column was resized while the cells were apart
            act.Do(p);                              // Redo: merge again from the cells now
            bool redo = Plain(a) == "A1 B1" && a.Width == 999;
            act.Undo(p);
            Check("[7s] the first Do applies exactly the RTF and width the caller computed (even if the cells hold other text); a Redo merges what the cells hold now and records the first cell's width, which the next Undo restores",
                first && redo && a.Width == 77 && Plain(a) == "A1" && p.Texts.Contains(b), $"first={first} redo={redo} width={a.Width} a={Esc(Plain(a))}");
        }
    }

    private static void TestFixRound4()
    {
        // ---------------- 8a: F1(a) TokeniseRtf CR/LF control-word delimiter (multi-paragraph rich merge) ----------------
        {
            string multiA =
                "{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}\r\n" +
                "{\\colortbl ;\\red20\\green20\\blue19;\\red200\\green30\\blue30;}\r\n" +
                "\\viewkind4\\uc1 \\pard\\sl300\\slmult1\\cf1\\b\\f0\\fs32 Line\\b0  one\\par\r\n" +
                "\\i Line\\i0  \\cf2 two\\cf1\\par\r\n}\r\n";
            string multiB =
                "{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}\r\n" +
                "{\\colortbl ;\\red20\\green20\\blue19;\\red0\\green128\\blue0;}\r\n" +
                "\\viewkind4\\uc1 \\pard\\sl300\\slmult1\\cf1\\f0\\fs32 \\b M1\\b0\\par\r\n" +
                "\\par\r\n" +
                "\\cf2  M2\\cf1\\par\r\n}\r\n";
            var c1 = new TextElement { Rtf = multiA, TableRow = 0, TableCol = 0 };
            var c2 = new TextElement { Rtf = multiB, TableRow = 0, TableCol = 1 };
            string? rich = TableOps.TryBuildRichMerge(new[] { c1, c2 });
            string merged = TableOps.BuildMergedRtf(new[] { c1, c2 }, c1, "Lora");
            string plain = TableOps.RtfToPlainText(merged);
            var runs = RtfRunParser.Parse(merged, 16f, "Lora").SelectMany(l => l).ToList();
            bool hasBold1 = runs.Any(r => r.Text == "Line" && r.Bold);
            bool hasItalic2 = runs.Any(r => r.Text == "Line" && r.Italic);
            bool hasRed2 = runs.Any(r => r.Text == "two" && r.Colour == "#C81E1E");
            bool hasBoldM1 = runs.Any(r => r.Text == "M1" && r.Bold);
            bool hasGreenM2 = runs.Any(r => r.Text == "M2" && r.Colour == "#008000");
            Check("[8a] F1(a): multi-paragraph rich cells with \\par\\r\\n keep every paragraph and every paragraph's bold/italic/colour (rich join, never flat fallback)",
                rich != null && merged == rich && plain == "Line one\nLine two M1\n\n M2" &&
                hasBold1 && hasItalic2 && hasRed2 && hasBoldM1 && hasGreenM2,
                $"rich={rich != null} same={merged == rich} plain={Esc(plain)} b1={hasBold1} i2={hasItalic2} r2={hasRed2} bm1={hasBoldM1} gm2={hasGreenM2}");
        }

        // ---------------- 8b: F1(b) per-cell separator for 3+ cells when cell 1 ends in a bare control word ----------------
        {
            string boldEnd = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}{\colortbl ;\red20\green20\blue19;}\pard\sl300\slmult1\cf1\b\f0\fs32 Bold\b0\par}";
            string redCell = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}{\colortbl ;\red200\green30\blue30;}\pard\cf1\f0\fs32 Red\par}";
            string goCell = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}{\colortbl ;\red20\green20\blue19;}\pard\cf1\f0\fs32 go\par}";
            string fourCell = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}{\colortbl ;\red0\green128\blue0;}\pard\cf1\i\f0\fs32 four\i0\par}";
            var cs = new[]
            {
                new TextElement { Rtf = boldEnd, TableRow = 0, TableCol = 0 },
                new TextElement { Rtf = redCell, TableRow = 0, TableCol = 1 },
                new TextElement { Rtf = goCell, TableRow = 0, TableCol = 2 },
                new TextElement { Rtf = fourCell, TableRow = 0, TableCol = 3 },
            };
            string? rich = TableOps.TryBuildRichMerge(cs);
            string merged = TableOps.BuildMergedRtf(cs, cs[0], "Lora");
            string plain = TableOps.RtfToPlainText(merged);
            var runs = RtfRunParser.Parse(merged, 16f, "Lora").SelectMany(l => l).ToList();
            bool hasBold = runs.Any(r => r.Text == "Bold" && r.Bold);
            bool hasRed = runs.Any(r => r.Text == "Red" && r.Colour == "#C81E1E");
            bool hasGreenItalic = runs.Any(r => r.Text == "four" && r.Italic && r.Colour == "#008000");
            Check("[8b] F1(b): 4-cell merge starting with bare \\b0 uses single spaces after each '}' group, keeps rich join and every cell's formatting",
                rich != null && merged == rich && plain == "Bold Red go four" && hasBold && hasRed && hasGreenItalic,
                $"rich={rich != null} same={merged == rich} plain={Esc(plain)} b={hasBold} r={hasRed} gi={hasGreenItalic}");
        }

        // ---------------- 8c: F2 AppendPlainToRtf inserts before trailing empty paragraphs (R17, R12) ----------------
        {
            string reloaded = "{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}\r\n{\\colortbl ;\\red20\\green20\\blue19;}\r\n\\viewkind4\\uc1 \\pard\\sl300\\slmult1\\cf1\\f0\\fs32 Alpha!\\par\r\n\r\n\\pard\\sl300\\slmult1\\par\r\n}\r\n\0";
            string? r17 = TableOps.AppendPlainToRtf(reloaded, " Gamma");
            string threeEmpty = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\pard\\f0\\fs32 \\b Alpha\\b0\\par\r\n\\par\r\n\\par\r\n\\par\r\n}";
            string? r12 = TableOps.AppendPlainToRtf(threeEmpty, " Gamma");
            var r12Runs = RtfRunParser.Parse(r12 ?? "", 16f, "Lora");
            Check("[8c] F2: AppendPlainToRtf inserts where plain reading ends (before trailing empty paragraphs), keeping one line and preserving formatting",
                r17 != null && TableOps.RtfToPlainText(r17) == "Alpha! Gamma" &&
                r12 != null && TableOps.RtfToPlainText(r12) == "Alpha Gamma" &&
                r12Runs.Count == 1 && r12Runs[0].Any(r => r.Text == "Alpha" && r.Bold),
                $"r17={Esc(TableOps.RtfToPlainText(r17))} r12={Esc(TableOps.RtfToPlainText(r12))} lines={r12Runs.Count}");
        }

        // ---------------- 8d: F4 PrependPlainToRtf + prefix typing Undo preserves first cell formatting (R11) ----------------
        {
            var (p, t, _) = BuildTablePage(1, 2);
            var a = p.Texts.Single(x => x.TableCol == 0);
            var b = p.Texts.Single(x => x.TableCol == 1);
            a.Rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}{\colortbl ;\red20\green20\blue19;\red200\green30\blue30;}\pard\sl300\slmult1\cf1\b\f0\fs32 Bold\b0  \cf2 plain\cf1\par}";
            b.Rtf = TableOps.PlainTextToRtf("Beta", "Lora");
            var u = new UndoRedoManager();
            TableOps.MergeCells(p, t, new[] { a, b }, u, "Lora");
            a.Rtf = TableOps.PrependPlainToRtf(a.Rtf, "Pre ")!;
            u.Undo(p);
            var runs = RtfRunParser.Parse(a.Rtf, 16f, "Lora").SelectMany(l => l).ToList();
            bool preNotBold = runs.Any(r => r.Text.StartsWith("Pre") && !r.Bold && Math.Abs(r.Size - 16f) < 0.01f);
            bool boldKept = runs.Any(r => r.Text == "Bold" && r.Bold);
            bool redKept = runs.Any(r => r.Text == "plain" && r.Colour == "#C81E1E");
            bool paraFirst = a.Rtf.IndexOf(@"\pard\sl300\slmult1", StringComparison.Ordinal) < a.Rtf.IndexOf("Pre ", StringComparison.Ordinal);
            Check("[8d] F4: typing 'Pre ' at the start of a merged cell then Undo keeps A1's bold, red, size and paragraph order intact (R11)",
                Plain(a) == "Pre Bold plain" && Plain(b) == "Beta" && preNotBold && boldKept && redKept && paraFirst &&
                TableOps.PrependPlainToRtf("plain", "Pre ") == null && TableOps.PrependPlainToRtf(null, "Pre ") == null,
                $"a={Esc(Plain(a))} pre={preNotBold} bold={boldKept} red={redKept} paraFirst={paraFirst}");
        }

        // ---------------- 8e: F3 & picture ruling: skip {\pict} and \binN in readers, keep pictures across merge/Undo/Redo/save/copy/export ----------------
        {
            const string hexPng = "89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c489";
            string picCellRtf =
                "{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}\r\n" +
                "{\\colortbl ;\\red20\\green20\\blue19;}\r\n" +
                "\\viewkind4\\uc1 \\pard\\sl300\\slmult1\\cf1\\f0\\fs32 pic {\\pict\\pngblip\\picw10\\pich10 " + hexPng + "}x\\par\r\n}";
            string picOnlyRtf =
                "{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}\r\n" +
                "\\viewkind4\\uc1 \\pard\\f0\\fs32 {\\pict\\pngblip\\picw10\\pich10 " + hexPng + "}\\par\r\n}";
            string binRtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 a\bin4 {x}yb{\*\blob\bin3 z}w}c\par}";
            string twoParaRtf =
                "{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}}\r\n" +
                "{\\colortbl ;\\red20\\green20\\blue19;}\r\n" +
                "\\viewkind4\\uc1 \\pard\\sl300\\slmult1\\cf1\\f0\\fs32 \\b L1\\b0\\par\r\nL2\\par\r\n}";

            // Readers skip {\pict} and \binN cleanly
            string rpPic = TableOps.RtfToPlainText(picCellRtf);
            string rrPic = string.Concat(RtfRunParser.Parse(picCellRtf, 16f, "Lora").SelectMany(l => l).Select(r => r.Text));
            string rpBin = TableOps.RtfToPlainText(binRtf);
            string rrBin = string.Concat(RtfRunParser.Parse(binRtf, 16f, "Lora").SelectMany(l => l).Select(r => r.Text));
            Check("[8e] F3: RtfToPlainText and RtfRunParser skip {\\pict ...} and \\binN data (no hex or binary payload leaked)",
                rpPic == "pic x" && rrPic == "pic x" && !rpPic.Contains("89504e47") && !rrPic.Contains("89504e47") &&
                rpBin == "abc" && rrBin == "abc",
                $"pic={Esc(rpPic)}/{Esc(rrPic)} bin={Esc(rpBin)}/{Esc(rrBin)}");

            // Image cell merged with one-line cell and with two-paragraph cell, Undo, Redo, save/reload, CloneAsFreeBox, SVG/PDF export
            var (p, t, _) = BuildTablePage(1, 2);
            var c0 = p.Texts.Single(x => x.TableCol == 0);
            var c1 = p.Texts.Single(x => x.TableCol == 1);
            c0.Rtf = picCellRtf;
            c1.Rtf = twoParaRtf;
            var u = new UndoRedoManager();
            TableOps.MergeCells(p, t, new[] { c0, c1 }, u, "Lora");
            string mergedRtf = c0.Rtf;
            bool hasPict = mergedRtf.Contains(@"{\pict") && mergedRtf.Contains(hexPng);
            string mergedPlain = TableOps.RtfToPlainText(mergedRtf);
            var reloaded = SaveAndReloadPage(p);
            var rc0 = reloaded.Texts.Single(x => x.Id == c0.Id);
            var clone = c0.CloneAsFreeBox();

            const string face = "QuillNoSuchFace";
            var runs = TableOps.ParseCellRuns(p, c0, 16f, face);
            var texts = runs.Where(l => l.Count > 0)
                .Select(l => { var adj = l.Select(r => r with { Font = face }).ToList(); return new PdfVectorText((float)c0.X, (float)c0.Y, 16f, "#141413", string.Concat(adj.Select(r => r.Text)), face, adj); })
                .ToList();
            var vp = new PdfVectorPage(600, 400, 0, 0, "#FAF9F5", new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(), texts);
            string svg = HtmlSvgExporter.PageToSvg(vp);
            byte[] pdf = PdfExporter.CreateVector(new[] { vp });
            string rawPdf = Encoding.Latin1.GetString(pdf);
            string pdfStream = "";
            var mm = Regex.Match(rawPdf, "obj\n<< /Length (\\d+) /Filter /FlateDecode >>\nstream\n");
            if (mm.Success)
            {
                using var src = new MemoryStream(pdf, mm.Index + mm.Length, int.Parse(mm.Groups[1].Value));
                using var z = new ZLibStream(src, CompressionMode.Decompress);
                using var o = new MemoryStream();
                z.CopyTo(o);
                pdfStream = Encoding.Latin1.GetString(o.ToArray());
            }
            u.Undo(p);
            bool undoExact = c0.Rtf == picCellRtf && c1.Rtf == twoParaRtf;
            u.Redo(p);
            bool redoExact = c0.Rtf == mergedRtf;
            Check("[8e] F3: image cell + two-paragraph cell merge keeps {\\pict} across merge, Undo, Redo, save/reload, CloneAsFreeBox, and emits zero hex in SVG/PDF exports",
                hasPict && mergedPlain == "pic x L1\nL2" && rc0.Rtf == mergedRtf && clone.Rtf == mergedRtf &&
                !svg.Contains("89504e47") && !pdfStream.Contains("89504e47") && svg.Contains(">pic x ") && svg.Contains(">L1<") &&
                undoExact && redoExact,
                $"pict={hasPict} plain={Esc(mergedPlain)} save={rc0.Rtf == mergedRtf} clone={clone.Rtf == mergedRtf} svgHex={svg.Contains("89504e47")} pdfHex={pdfStream.Contains("89504e47")} u={undoExact} r={redoExact}");

            // Picture-only cell merged with text cell, plus append/prepend Undo keeps picture intact
            var (p2, t2, _) = BuildTablePage(1, 2);
            var po0 = p2.Texts.Single(x => x.TableCol == 0);
            var po1 = p2.Texts.Single(x => x.TableCol == 1);
            po0.Rtf = picOnlyRtf;
            po1.Rtf = TableOps.PlainTextToRtf("Beta", "Lora");
            var u2 = new UndoRedoManager();
            TableOps.MergeCells(p2, t2, new[] { po0, po1 }, u2, "Lora");
            bool poMergedHasPict = po0.Rtf.Contains(@"{\pict") && TableOps.RtfToPlainText(po0.Rtf).Trim() == "Beta";
            po0.Rtf = TableOps.AppendPlainToRtf(po0.Rtf, " Tail")!;
            u2.Undo(p2);
            bool poUndoAppendHasPict = po0.Rtf.Contains(@"{\pict") && TableOps.RtfToPlainText(po0.Rtf).Trim() == "Tail" && TableOps.RtfToPlainText(po1.Rtf) == "Beta";
            Check("[8e] F3: picture-only cell merged with text cell keeps {\\pict} on merge and through typing+Undo",
                poMergedHasPict && poUndoAppendHasPict,
                $"merged={poMergedHasPict} undoAppend={poUndoAppendHasPict} po0={Esc(TableOps.RtfToPlainText(po0.Rtf))}");
        }

        // ---------------- 8f: F6 SourceCheck self-test against W1-W6 ----------------
        {
            string inkSrc = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Quill", "Controls", "InkSurface.cs"));
            string eol = inkSrc.Contains("\r\n") ? "\r\n" : "\n";
            string C(string s) => s.Replace("\n", eol);
            var wCases = new (string Id, string Mut)[]
            {
                ("W1", inkSrc.Replace(
                    C("        if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return;\n        _afterUndoFlush?.Invoke();   // 59.42: only RemovePastedBoxIfUndone sets it\n        bool restoredPastedBox = RestorePastedBoxBeforeUndo(act);\n        UndoManager.Undo(_page);"),
                    C("        UndoManager.Undo(_page);\n        if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return;\n        _afterUndoFlush?.Invoke();\n        bool restoredPastedBox = RestorePastedBoxBeforeUndo(act);"))),
                ("W2", inkSrc.Replace(
                    C("        if (!TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts))\n            return;\n"),
                    C("        if (!TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts))\n            return;\n        TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts);\n"))),
                ("W3", inkSrc.Replace(
                    C("        var selected = GetSelectedTableCells(table);\n        if (!TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts))\n            return;\n"),
                    C("        if (DateTime.Now.Year < 2000) {\n        var selected = GetSelectedTableCells(table);\n        if (!TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts))\n            return;\n        }\n"))),
                ("W4", inkSrc.Replace(
                    C("        if (_page == null) return;\n        TableOps.HealDuplicateTextIds(_page);"),
                    C("        if (_page == null) return;\n        // TableOps.HealDuplicateTextIds(_page);"))),
                ("W5", inkSrc.Replace(
                    C("    private bool FlushAndDisarmTexts()\n    {\n        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(releasing: true, stopOnFail: true))) return false;"),
                    C("    private bool FlushAndDisarmTexts()\n    {\n#if NEVER\n        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(releasing: true, stopOnFail: true))) return false;")).Replace(
                    C("        LastTextBox = null;\n        return true;\n    }\n\n    // =======================================================================\n    // Undo / redo"),
                    C("        LastTextBox = null;\n#endif\n        return true;\n    }\n\n    // =======================================================================\n    // Undo / redo"))),
                ("W6", inkSrc.Replace(
                    C("    public void TableMergeSelectedCells(ShapeElement table)\n    {"),
                    C("    public void TableMergeSelectedCells(ShapeElement table) { }\n    public void TableMergeSelectedCellsOld(ShapeElement table)\n    {"))),
            };
            var missed = new List<string>();
            foreach (var (wid, mutSrc) in wCases)
            {
                if (mutSrc == inkSrc) { missed.Add(wid + ":no-match"); continue; }
                var f = TableOpsSourceCheck.SourceCheck.Failures(mutSrc, out _, out _);
                if (f.Count == 0) missed.Add(wid + ":survived");
            }
            Check("[8f] F6: SourceCheck catches all six wiring mutations W1-W6 (reorder, duplicate call, enclosing if, comment-out, #if NEVER, renamed stub)",
                missed.Count == 0, string.Join(", ", missed));
        }

        // ---------------- 8g: Padlock ruling (2026-11-23): refuse Merge, Delete row, Delete column on locked table ----------------
        {
            var (p, t, _) = BuildTablePage(2, 2);
            var a = p.Texts.Single(x => x.TableRow == 0 && x.TableCol == 0);
            var b = p.Texts.Single(x => x.TableRow == 0 && x.TableCol == 1);
            a.Rtf = TableOps.PlainTextToRtf("A1", "Lora");
            b.Rtf = TableOps.PlainTextToRtf("B1", "Lora");
            t.Locked = true;
            var u = new UndoRedoManager();
            int flushes = 0;
            bool blocked = TableOps.MergeCells(p, t, new[] { a, b }, u, "Lora", () => { flushes++; return true; });
            bool intact = p.Texts.Count == 4 && a.CellColSpan == 1 && !u.CanUndo && flushes == 0 && Plain(a) == "A1" && Plain(b) == "B1";
            t.Locked = false;
            bool unlockedOk = TableOps.MergeCells(p, t, new[] { a, b }, u, "Lora", () => { flushes++; return true; });
            Check("[8g] Padlock: MergeCells refuses on a locked table (no flush, no undo push, cells intact) and succeeds once unlocked",
                !blocked && intact && unlockedOk && flushes == 1 && p.Texts.Count == 3 && Plain(a) == "A1 B1",
                $"blocked={blocked} intact={intact} unlockedOk={unlockedOk} flushes={flushes}");

            string mwSrc = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Quill", "MainWindow.xaml.cs"));
            var mwFails = TableOpsSourceCheck.SourceCheck.MainWindowPadlockFailures(mwSrc);
            Check("[8g] Padlock: MainWindow context menu disables Delete row/column and Merge selected cells on a locked table with the existing locked-shape message",
                mwFails.Count == 0, string.Join("; ", mwFails));
        }

        // ---------------- 8h: Minors (N5, N6, F8 glued font names, F9 \ucN, F10 RtfRunParser font-0 code page) ----------------
        {
            // N5: cell 1 keeps its paragraph words (\pard\qc\sl300\slmult1); cell 2's paragraph words (\qr\sl480) are stripped
            string p1 = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\pard\qc\sl300\slmult1\f0\fs32 First\par}";
            string p2 = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\pard\qr\sl480\slmult1\f0\fs32 Second\par}";
            string? richN5 = TableOps.TryBuildRichMerge(new[] { new TextElement { Rtf = p1 }, new TextElement { Rtf = p2 } });
            Check("[8h] N5: rich merge keeps cell 1's paragraph formatting (\\pard\\qc\\sl300\\slmult1) and drops cell 2's (\\qr\\sl480)",
                richN5 != null && richN5.Contains(@"\pard\qc\sl300\slmult1") && !richN5.Contains(@"\qr") && !richN5.Contains(@"\sl480"),
                richN5 ?? "(null)");

            // N6: later cell relies on its own \deff1 (no \f in body) -> mapped != baseDeff emits \f1 inside its group
            string cA = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\pard\f0\fs32 Alpha\par}";
            string cB = @"{\rtf1\ansi\deff1{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset204 Arial;}}\pard\fs32 \'cf\'f0\par}";
            var eA = new TextElement { Rtf = cA, TableRow = 0, TableCol = 0 };
            var eB = new TextElement { Rtf = cB, TableRow = 0, TableCol = 1 };
            string? richN6 = TableOps.TryBuildRichMerge(new[] { eA, eB });
            string mergedN6 = TableOps.BuildMergedRtf(new[] { eA, eB }, eA, "Lora");
            Check("[8h] N6: rich merge switches to later cell's mapped \\deff font when mapped != baseDeff (C13: Cyrillic 'Пр' kept on rich path)",
                richN6 != null && mergedN6 == richN6 && TableOps.RtfToPlainText(mergedN6) == "Alpha \u041F\u0440" &&
                string.Concat(RtfRunParser.Parse(mergedN6, 16f, "Lora").SelectMany(l => l).Select(r => r.Text)) == "Alpha \u041F\u0440",
                $"same={mergedN6 == richN6} plain={Esc(TableOps.RtfToPlainText(mergedN6))}");

            // F8 (C26, C15): glued font name (\fcharset204Arial;) and panose/falt font entry parsed in both readers and rich merge
            string glued = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset204Arial;}}\pard\f1\fs32 \'cf\'f0\'e8\'e2\'e5\'f2\par}";
            string segoeFirst = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset0 Segoe UI;}}\pard\f0\fs32 Alpha \f1 seg\f0\par}";
            var g0 = new TextElement { Rtf = segoeFirst, TableRow = 0, TableCol = 0 };
            var g1 = new TextElement { Rtf = glued, TableRow = 0, TableCol = 1 };
            string mergedC26 = TableOps.BuildMergedRtf(new[] { g0, g1 }, g0, "Lora");
            var fMapGlued = TableOps.ParseFontTableWithCharset(glued);
            var fMapRrp = RtfRunParser.ParseFontTableWithCharset(glued);
            string panose = @"{\rtf1\ansi\deff0{\fonttbl{\f0\froman\fcharset204\fprq2{\*\panose 02020603050405020304}{\*\falt Times}Times New Roman;}}\pard\f0\fs32 \'cf\'f0\'e8\par}";
            var fMapPanose = TableOps.ParseFontTableWithCharset(panose);
            bool hasPanose = fMapPanose.TryGetValue(0, out var fe0p);
            Check("[8h] F8: font-table entries with glued names (\\fcharset204Arial;) and panose/falt groups parse cleanly in both readers and rich merge (C26, C15)",
                fMapGlued.TryGetValue(1, out var fe1) && fe1.Family == "Arial" && fe1.Charset == 204 &&
                fMapRrp.TryGetValue(1, out var fe1r) && fe1r.Family == "Arial" && fe1r.Charset == 204 &&
                hasPanose && fe0p.Family == "Times New Roman" && fe0p.Charset == 204 &&
                TableOps.RtfToPlainText(glued) == "\u041F\u0440\u0438\u0432\u0435\u0442" &&
                TableOps.RtfToPlainText(mergedC26) == "Alpha seg \u041F\u0440\u0438\u0432\u0435\u0442" &&
                mergedC26.Contains("{\\f2\\fnil\\fcharset204 Arial;}"),
                $"glued={Esc(TableOps.RtfToPlainText(glued))} merged={Esc(TableOps.RtfToPlainText(mergedC26))} panose={fe0p}");

            // F9 (C2, C3): \uc0 and \uc2 honoured in both RtfToPlainText and RtfRunParser
            char bs = (char)92;
            string uc0 = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\uc0\pard\f0\fs32 A" + bs + "u1046 B\\par}";
            string uc2 = @"{\rtf1\ansi\deff0\uc2{\fonttbl{\f0 Lora;}}\pard\f0\fs32 a" + bs + @"u12354\'82\'a0b\par}";
            string ucGroup = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 {\uc0 " + bs + "u1046 B}" + bs + @"u1046?C\par}";
            Check("[8h] F9: \\uc0, \\uc2 and group-scoped \\ucN honoured identically by RtfToPlainText and RtfRunParser (C2, C3)",
                TableOps.RtfToPlainText(uc0) == "A\u0416B" &&
                string.Concat(RtfRunParser.Parse(uc0, 16f, "Lora").SelectMany(l => l).Select(r => r.Text)) == "A\u0416B" &&
                TableOps.RtfToPlainText(uc2) == "a\u3042b" &&
                string.Concat(RtfRunParser.Parse(uc2, 16f, "Lora").SelectMany(l => l).Select(r => r.Text)) == "a\u3042b" &&
                TableOps.RtfToPlainText(ucGroup) == "\u0416B\u0416C" &&
                string.Concat(RtfRunParser.Parse(ucGroup, 16f, "Lora").SelectMany(l => l).Select(r => r.Text)) == "\u0416B\u0416C",
                $"uc0={Esc(TableOps.RtfToPlainText(uc0))} uc2={Esc(TableOps.RtfToPlainText(uc2))} grp={Esc(TableOps.RtfToPlainText(ucGroup))}");

            // F10 (C27): RtfRunParser uses font 0's code page when there is no \deff
            string noDeff = @"{\rtf1\ansi{\fonttbl{\f0\fnil\fcharset204 Arial;}}\pard\fs32 \'cf\'f0\par}";
            var runsNoDeff = RtfRunParser.Parse(noDeff, 16f, "Caller").SelectMany(l => l).ToList();
            Check("[8h] F10: with no \\deff, RtfRunParser decodes \\'xx using font 0's code page (C27: Cyrillic 'Пр', matching RtfToPlainText)",
                TableOps.RtfToPlainText(noDeff) == "\u041F\u0440" &&
                string.Concat(runsNoDeff.Select(r => r.Text)) == "\u041F\u0440" &&
                runsNoDeff[0].Font == "Caller",
                $"to={Esc(TableOps.RtfToPlainText(noDeff))} rrp={Esc(string.Concat(runsNoDeff.Select(r => r.Text)))}");

            // N7 (C14): safety check refuses rich merge when cell 1's unclosed top-level charset switch would corrupt cell 2's bytes
            string c14a = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset204 Lora;}}\pard\f0\fs32 a\f1\'cf}";
            string c14b = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\pard\fs32 caf\'e9\par}";
            var e14a = new TextElement { Rtf = c14a, TableRow = 0, TableCol = 0 };
            var e14b = new TextElement { Rtf = c14b, TableRow = 0, TableCol = 1 };
            string mergedC14 = TableOps.BuildMergedRtf(new[] { e14a, e14b }, e14a, "Lora");
            Check("[8h] N7: plain-reading safety check refuses a rich merge whose reading disagrees (C14) and falls back cleanly to 'aП café'",
                TableOps.RtfToPlainText(mergedC14) == "a\u041F caf\u00E9",
                Esc(TableOps.RtfToPlainText(mergedC14)));
        }
    }

    private static List<string> ExtractPictGroups(string? rtf)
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
                if (ge >= 0)
                {
                    list.Add(rtf[i..(ge + 1)]);
                    i = ge;
                }
            }
        }
        return list;
    }

    private static void TestFixRound5()
    {
        // ---------------- 9a: B1 Pictures safety net (fallback & all rich-join refusals) + edge blanks next to Pict ----------------
        {
            const string pictRaw = "{\\pict\\pngblip\\picw10\\pich10 \r\n89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c489\r\n}";
            string picCaption = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\viewkind4\\uc1 \\pard\\f0\\fs32 " + pictRaw + " \\b caption\\b0\\par}";
            string figPic = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\viewkind4\\uc1 \\pard\\f0\\fs32 \\b Figure 1\\b0  " + pictRaw + "\\par}";
            string picOnly = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\viewkind4\\uc1 \\pard\\f0\\fs32 " + pictRaw + "\\par}";
            string betaBold = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\viewkind4\uc1 \pard\f0\fs32 \b Beta\b0\par}";

            // Rich path succeeds for [pic] caption, Figure 1 [pic], picture-only + bold, keeping byte-identical pict + bold
            var eCap = new TextElement { Rtf = picCaption, TableRow = 0, TableCol = 0 };
            var eFig = new TextElement { Rtf = figPic, TableRow = 0, TableCol = 0 };
            var eOnly = new TextElement { Rtf = picOnly, TableRow = 0, TableCol = 0 };
            var eBeta = new TextElement { Rtf = betaBold, TableRow = 0, TableCol = 1 };

            string mCap = TableOps.BuildMergedRtf(new[] { eCap, eBeta }, eCap, "Lora");
            string? rCap = TableOps.TryBuildRichMerge(new[] { eCap, eBeta });
            string mFig = TableOps.BuildMergedRtf(new[] { eFig, eBeta }, eFig, "Lora");
            string? rFig = TableOps.TryBuildRichMerge(new[] { eFig, eBeta });
            string mOnly = TableOps.BuildMergedRtf(new[] { eOnly, eBeta }, eOnly, "Lora");
            string? rOnly = TableOps.TryBuildRichMerge(new[] { eOnly, eBeta });

            var pCap = ExtractPictGroups(mCap);
            var pFig = ExtractPictGroups(mFig);
            var pOnly = ExtractPictGroups(mOnly);
            Check("[9a] B1: '[pic] caption', 'Figure 1 [pic]', and picture-only + bold all take the rich path, keep bold, and keep {\\pict} byte-identical (incl. CRLF)",
                mCap == rCap && pCap.Count == 1 && pCap[0] == pictRaw && mCap.Contains(@"\b caption\b0") && mCap.Contains(@"\b Beta\b0") &&
                mFig == rFig && pFig.Count == 1 && pFig[0] == pictRaw && mFig.Contains(@"\b Figure 1\b0") &&
                mOnly == rOnly && pOnly.Count == 1 && pOnly[0] == pictRaw && mOnly.Contains(@"\b Beta\b0"),
                $"cap={mCap == rCap}/{pCap.Count} fig={mFig == rFig}/{pFig.Count} only={mOnly == rOnly}/{pOnly.Count}");

            // Picture cell (with bold) + legacy plain-text cell in BOTH orders -> rich path, bold & byte-identical pict kept (kills V10 & V13)
            var legA = new TextElement { Rtf = "LegacyAlpha", TableRow = 0, TableCol = 0 };
            var legB = new TextElement { Rtf = "LegacyBeta", TableRow = 0, TableCol = 1 };
            var eCap2 = new TextElement { Rtf = picCaption, TableRow = 0, TableCol = 1 };
            string mPicLeg = TableOps.BuildMergedRtf(new[] { eCap, legB }, eCap, "Lora");
            string mLegPic = TableOps.BuildMergedRtf(new[] { legA, eCap2 }, legA, "Lora");
            var pPL = ExtractPictGroups(mPicLeg);
            var pLP = ExtractPictGroups(mLegPic);
            Check("[9a] B1/V10: picture cell + legacy plain-text cell (either order) stays on the rich path, preserves bold, and keeps {\\pict} byte-identical",
                pPL.Count == 1 && pPL[0] == pictRaw && mPicLeg.Contains(@"\b caption\b0") && TableOps.RtfToPlainText(mPicLeg).Trim() == "caption LegacyBeta" &&
                pLP.Count == 1 && pLP[0] == pictRaw && mLegPic.Contains(@"\b caption\b0") && TableOps.RtfToPlainText(mLegPic).Trim() == "LegacyAlpha  caption",
                $"pl={pPL.Count}/{mPicLeg.Contains(@"\b caption\b0")} lp={pLP.Count}/{mLegPic.Contains(@"\b caption\b0")}");

            // Merge safety net (2026-11-24): EVERY refusal of TryBuildRichMerge still keeps {\pict} byte-identical in cell order!
            // (1) \ucN mismatch (line 968)
            string uc2Cell = @"{\rtf1\ansi\deff0\uc2{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}";
            var eUc2 = new TextElement { Rtf = uc2Cell, TableRow = 0, TableCol = 1 };
            string? rUc2 = TableOps.TryBuildRichMerge(new[] { eCap, eUc2 });
            string mUc2 = TableOps.BuildMergedRtf(new[] { eCap, eUc2 }, eCap, "Lora");
            var pUc2 = ExtractPictGroups(mUc2);
            // (2) Unbalanced braces (line 976-978)
            string unbalCell = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 {unclosed Beta\par}";
            var eUnbal = new TextElement { Rtf = unbalCell, TableRow = 0, TableCol = 1 };
            string? rUnbal = TableOps.TryBuildRichMerge(new[] { eCap, eUnbal });
            string mUnbal = TableOps.BuildMergedRtf(new[] { eCap, eUnbal }, eCap, "Lora");
            var pUnbal = ExtractPictGroups(mUnbal);
            // (3) Header doesn't split (line 943: missing outer closing brace on picture cell itself AND on partner cell)
            string badHdrPic = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\pard\\f0\\fs32 " + pictRaw + " A";
            var eBadHdr = new TextElement { Rtf = badHdrPic, TableRow = 0, TableCol = 0 };
            string? rBadHdr = TableOps.TryBuildRichMerge(new[] { eBadHdr, eBeta });
            string mBadHdr = TableOps.BuildMergedRtf(new[] { eBadHdr, eBeta }, eBadHdr, "Lora");
            var pBadHdr = ExtractPictGroups(mBadHdr);
            // (4) Plain-reading safety refusal (C14 charset leak + picture)
            string c14Pic = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0\\fnil\\fcharset0 Lora;}{\\f1\\fnil\\fcharset204 Lora;}}\\pard\\f0\\fs32 " + pictRaw + " a\\f1\\'cf}";
            string c14Partner = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\pard\fs32 caf\'e9\par}";
            var eC14a = new TextElement { Rtf = c14Pic, TableRow = 0, TableCol = 0 };
            var eC14b = new TextElement { Rtf = c14Partner, TableRow = 0, TableCol = 1 };
            string mC14Pic = TableOps.BuildMergedRtf(new[] { eC14a, eC14b }, eC14a, "Lora");
            var pC14 = ExtractPictGroups(mC14Pic);
            bool orderOk = mUc2.IndexOf(pictRaw, StringComparison.Ordinal) < mUc2.IndexOf("caption", StringComparison.Ordinal) &&
                           mUc2.IndexOf("caption", StringComparison.Ordinal) < mUc2.IndexOf("Beta", StringComparison.Ordinal);
            Check("[9a] B1 safety net: \\ucN mismatch, unbalanced braces, unsplit header, and plain-check refusal all keep {\\pict} byte-identical in cell order",
                rUc2 == null && pUc2.Count == 1 && pUc2[0] == pictRaw && orderOk &&
                rUnbal == null && pUnbal.Count == 1 && pUnbal[0] == pictRaw && TableOps.RtfToPlainText(mUnbal).Trim() == "caption unclosed Beta" &&
                rBadHdr == null && pBadHdr.Count == 1 && pBadHdr[0] == pictRaw && TableOps.RtfToPlainText(mBadHdr).Trim() == "A Beta" &&
                pC14.Count == 1 && pC14[0] == pictRaw && TableOps.RtfToPlainText(mC14Pic).Trim() == "a\u041F caf\u00E9",
                $"uc2={pUc2.Count} unbal={pUnbal.Count} badHdr={pBadHdr.Count} c14={pC14.Count}");
        }

        // ---------------- 9b: B2 Agreeing trims — every char.IsWhiteSpace form in TrimRtfTokens ----------------
        {
            char bs = (char)92;
            var cases = new (string Name, string A, string B, string WantPlain)[]
            {
                ("trailing \\~", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 \b Bold\b0\~\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "Bold Beta"),
                ("leading \\~", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 \~\b Bold\b0\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "Bold Beta"),
                ("trailing \\'a0 (NBSP)", @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\pard\f0\fs32 \b caf\'e9\b0\'a0\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "caf\u00E9 Beta"),
                ("leading \\'a0 (NBSP)", @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}}\pard\f0\fs32 \'a0\b caf\'e9\b0\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "caf\u00E9 Beta"),
                ("trailing U+3000 cp936 \\'a1\\'a1", @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset134 SimSun;}}\pard\f0\fs32 \b Bold\b0\f1\'a1\'a1\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "Bold Beta"),
                ("leading U+3000 cp936 \\'a1\\'a1", @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset134 SimSun;}}\pard\f1\fs32 \'a1\'a1\f0\b Bold\b0\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "Bold Beta"),
                ("adjacent DBCS + U+3000 cp936", @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset134 SimSun;}}\pard\f0\fs32 \b \'d6\'d0\'a1\'a1\b0\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "\u4E2D Beta"),
                ("trailing U+3000 cp932 \\'81\\'40", @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset128 MS Gothic;}}\pard\f0\fs32 \b Bold\b0\f1\'81\'40\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "Bold Beta"),
                ("trailing \\u12288? & \\u8195?", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 \b Bold\b0" + bs + "u12288?" + bs + @"u8195?\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "Bold Beta"),
                ("leading \\u160? & \\u8192?", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 " + bs + "u160?" + bs + @"u8192?\b Bold\b0\par}", @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Beta\par}", "Bold Beta"),
            };
            var bad = new List<string>();
            foreach (var (name, a, b, want) in cases)
            {
                var c0 = new TextElement { Rtf = a, TableRow = 0, TableCol = 0 };
                var c1 = new TextElement { Rtf = b, TableRow = 0, TableCol = 1 };
                string? rich = TableOps.TryBuildRichMerge(new[] { c0, c1 });
                string merged = TableOps.BuildMergedRtf(new[] { c0, c1 }, c0, "Lora");
                string plain = TableOps.RtfToPlainText(merged);
                bool hasBold = merged.Contains(@"\b ");
                if (rich == null || merged != rich || plain != want || !hasBold)
                    bad.Add($"{name}(rich={rich != null},same={merged == rich},plain={Esc(plain)},bold={hasBold})");
            }
            Check("[9b] B2: TrimRtfTokens matches RtfToPlainText.Trim() on \\~, \\'a0, cp936/cp932 U+3000, \\u160/\\u12288/\\u2000-200A at both edges (rich path, bold kept)",
                bad.Count == 0, string.Join("; ", bad));
        }

        // ---------------- 9c: B3 & M1 — Cells follow the padlock (PAD5 pure-layer + SourceCheck pins) ----------------
        {
            var (p, t, cells) = BuildTablePage(2, 2);
            var cell = cells[0];
            cell.Rtf = TableOps.PlainTextToRtf("Cell0", "Lora");
            var freeUnlocked = new TextElement { X = 10, Y = 10, Width = 80, Rtf = TableOps.PlainTextToRtf("Free", "Lora"), Locked = false };
            var freeLocked = new TextElement { X = 10, Y = 60, Width = 80, Rtf = TableOps.PlainTextToRtf("FreeL", "Lora"), Locked = true };
            p.Texts.Add(freeUnlocked);
            p.Texts.Add(freeLocked);

            // Padlock the table (cells keep cell.Locked == false, as LockMixedAction does)
            t.Locked = true;
            var sOut = new List<PenStroke>();
            var shOut = new List<ShapeElement>();
            var tOutIgnore = new List<TextElement>();
            LayerPick.Lasso(p, ignoreLocked: true, LayerScope.AllLayers, null, _ => false, null, _ => false, x => ReferenceEquals(x, cell), sOut, shOut, tOutIgnore);

            var tOutCatch = new List<TextElement>();
            LayerPick.Lasso(p, ignoreLocked: false, LayerScope.AllLayers, null, _ => false, null, _ => false, x => ReferenceEquals(x, cell), sOut, shOut, tOutCatch);

            bool cellCountsLocked = LayerPick.IsTextLocked(p, cell) && !LayerPick.Catchable(p, cell, ignoreLocked: true, LayerScope.AllLayers) &&
                                    LayerPick.Catchable(p, cell, ignoreLocked: false, LayerScope.AllLayers);
            bool freeChecks = !LayerPick.IsTextLocked(p, freeUnlocked) && LayerPick.IsTextLocked(p, freeLocked);

            // Unlock table -> cell is catchable again
            t.Locked = false;
            var tOutUnlocked = new List<TextElement>();
            LayerPick.Lasso(p, ignoreLocked: true, LayerScope.AllLayers, null, _ => false, null, _ => false, x => ReferenceEquals(x, cell), sOut, shOut, tOutUnlocked);

            Check("[9c] B3 (PAD5): cells of a padlocked table are skipped by LayerPick.Lasso/Catchable when ignoreLocked=true, caught-as-locked when ignoreLocked=false, and normal when unlocked",
                !cell.Locked && tOutIgnore.Count == 0 && tOutCatch.Count == 1 && ReferenceEquals(tOutCatch[0], cell) &&
                cellCountsLocked && freeChecks && tOutUnlocked.Count == 1 && !LayerPick.IsTextLocked(p, cell),
                $"ign={tOutIgnore.Count} catch={tOutCatch.Count} locked={cellCountsLocked} unl={tOutUnlocked.Count}");

            string inkSrc = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Quill", "Controls", "InkSurface.cs"));
            var propFails = TableOpsSourceCheck.SourceCheck.InkSurfacePropertyPins(inkSrc);
            string mwSrc = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "Quill", "MainWindow.xaml.cs"));
            var mwFails = TableOpsSourceCheck.SourceCheck.MainWindowPadlockFailures(mwSrc);
            Check("[9c] B3/M1: InkSurface AnyLocked/DeleteSelection/drag/scale and all 6 MainWindow DeleteSelection/Cut callers honour padlocked cells and show 'The selection is locked'",
                propFails.Count == 0 && mwFails.Count == 0, string.Join("; ", propFails.Concat(mwFails)));
        }

        // ---------------- 9d: Eraser rulings (2026-11-24 and 2026-12-22) — eraser never erases tables (locked or unlocked) or images; other shapes remain erasable ----------------
        {
            var lockedTable = new ShapeElement { Kind = ShapeKind.Table, Locked = true };
            var unlockedTable = new ShapeElement { Kind = ShapeKind.Table, Locked = false };
            var imgUnlocked = new ShapeElement { Kind = ShapeKind.Image, Locked = false };
            var imgLocked = new ShapeElement { Kind = ShapeKind.Image, Locked = true };
            var lockedRect = new ShapeElement { Kind = ShapeKind.Rect, Locked = true };
            var unlockedRect = new ShapeElement { Kind = ShapeKind.Rect, Locked = false };
            Check("[9d] Eraser ruling (2026-12-22): LayerPick.SparedByEraser spares all tables (locked and unlocked) and images, while other shapes remain erasable",
                LayerPick.SparedByEraser(lockedTable) &&
                LayerPick.SparedByEraser(unlockedTable) &&
                LayerPick.SparedByEraser(imgUnlocked) &&
                LayerPick.SparedByEraser(imgLocked) &&
                !LayerPick.SparedByEraser(lockedRect) &&
                !LayerPick.SparedByEraser(unlockedRect),
                $"lt={LayerPick.SparedByEraser(lockedTable)} ut={LayerPick.SparedByEraser(unlockedTable)} lr={LayerPick.SparedByEraser(lockedRect)} ur={LayerPick.SparedByEraser(unlockedRect)}");
        }

        // ---------------- 9e: Soft line break ruling (2026-11-24) — typing after trailing \line lands AFTER \line ----------------
        {
            string softBreak = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\pard\f0\fs32 Alpha\line\par}";
            string softBreakExtra = "{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\pard\\f0\\fs32 Alpha\\line\\par\r\n\\par\r\n}";
            string? r1 = TableOps.AppendPlainToRtf(softBreak, " Gamma");
            string? r2 = TableOps.AppendPlainToRtf(softBreakExtra, " Gamma");
            bool order1 = r1 != null && r1.IndexOf(@"\line", StringComparison.Ordinal) < r1.IndexOf("Gamma", StringComparison.Ordinal);
            bool order2 = r2 != null && r2.IndexOf(@"\line", StringComparison.Ordinal) < r2.IndexOf("Gamma", StringComparison.Ordinal);
            Check("[9e] Soft line break (m1): AppendPlainToRtf inserts typing AFTER a trailing \\line (and before trailing empty paragraphs)",
                r1 != null && TableOps.RtfToPlainText(r1) == "Alpha\n Gamma" && order1 &&
                r2 != null && TableOps.RtfToPlainText(r2) == "Alpha\n Gamma" && order2,
                $"r1={Esc(TableOps.RtfToPlainText(r1))} ord1={order1} r2={Esc(TableOps.RtfToPlainText(r2))} ord2={order2}");
        }

        // ---------------- 9f: Objects window Table tile wiring pin ----------------
        {
            string root = FindRepoRoot();
            string objectsSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "ObjectsWindow.cs"));
            string chromeSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "ChromeBars.cs"));
            string mwSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "MainWindow.xaml.cs"));
            var owFails = TableOpsSourceCheck.SourceCheck.ObjectsWindowTableFailures(objectsSrc, chromeSrc, mwSrc);
            Check("[9f] ObjectsWindow Tables pack: Table tile closes ObjectsWindow, previews 3x3 pen-stroked grid, and reaches MainWindow.InsertTableAsync through ChromeBars without duplicating InsertTable",
                owFails.Count == 0, string.Join("; ", owFails));

            var negCases = new (string Id, string O, string C, string M)[]
            {
                ("O1:no-hide", objectsSrc.Replace("Hide();", ""), chromeSrc, mwSrc),
                ("O2:no-insert-call", objectsSrc.Replace("_h.InsertTable();", ""), chromeSrc, mwSrc),
                ("O3:no-chromebars-wire", objectsSrc, chromeSrc.Replace("InsertTable = _h.InsertTable,", ""), mwSrc),
                ("O4:no-mainwindow-wire", objectsSrc, chromeSrc, mwSrc.Replace("InsertTable = () => _ = InsertTableAsync(),", "")),
                ("O5:copy-pasted-insert", objectsSrc, chromeSrc, mwSrc.Replace("await InsertTableAsync();", "Surface.InsertTable(3, 3, 120, 44);")),
            };
            var missed = new List<string>();
            foreach (var (nid, oMut, cMut, mMut) in negCases)
            {
                if (oMut == objectsSrc && cMut == chromeSrc && mMut == mwSrc) { missed.Add(nid + ":no-match"); continue; }
                if (TableOpsSourceCheck.SourceCheck.ObjectsWindowTableFailures(oMut, cMut, mMut).Count == 0)
                    missed.Add(nid + ":survived");
            }
            Check("[9f] ObjectsWindow Table SourceCheck catches all five wiring mutations O1-O5",
                missed.Count == 0, string.Join(", ", missed));
        }

        // ---------------- 9g: Objects window Equation tile wiring pin ----------------
        {
            string root = FindRepoRoot();
            string objectsSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "ObjectsWindow.cs"));
            string chromeSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "ChromeBars.cs"));
            string mwSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "MainWindow.xaml.cs"));
            var eqFails = TableOpsSourceCheck.SourceCheck.ObjectsWindowEquationFailures(objectsSrc, chromeSrc, mwSrc);
            Check("[9g] ObjectsWindow Equations pack: Equation tile closes ObjectsWindow, previews pen-stroked Path, and reaches MainWindow.InsertEquationAsync through ChromeBars without duplicating InsertOrEditEquationAsync(null)",
                eqFails.Count == 0, string.Join("; ", eqFails));
        }

        // ---------------- 10: Round 6 owner screen findings (2026-11-29) ----------------
        Console.WriteLine("\n=== 10. Round 6 Owner Screen Findings ===");
        // 10a: No fixed row minimum height; row never below its text; existing tables keep saved sizes
        {
            bool noFloorNewRow =
                Math.Abs(TableOps.NewRowHeight(8, 0) - (8 * TableOps.CellLineHeightFactor)) < 0.001 &&
                TableOps.NewRowHeight(8) < 44.0 &&
                TableOps.NewRowHeight(12) < 44.0 &&
                Math.Abs(TableOps.NewRowHeight(16) - (16 * TableOps.CellLineHeightFactor + TableOps.DefaultCellVerticalPadding)) < 0.001 &&
                TableOps.CellBoxHeight(TableOps.NewRowHeight(16)) - TableOps.CellBoxPaddingTop - TableOps.CellBoxPaddingBottom >= 16.0 * 1.28 * 1.25 &&
                Math.Abs(TableOps.CellBoxHeight(14) - 10.0) < 0.001 &&
                Math.Abs(TableOps.CellBoxHeight(4) - 0.0) < 0.001;

            // Existing saved table sizes preserved verbatim (including small rows <= 4 and old 44 DIP rows)
            var savedLegacy = new ShapeElement
            {
                Kind = ShapeKind.Table, W = 280, H = 99, TRows = 2, TCols = 2,
                TRowH = new List<double> { 44, 55 }
            };
            var savedCompact = new ShapeElement
            {
                Kind = ShapeKind.Table, W = 280, H = 18, TRows = 2, TCols = 2,
                TRowH = new List<double> { 3.5, 14.5 }
            };
            var rhLegacy = TableOps.TableRowHeights(savedLegacy);
            var rhCompact = TableOps.TableRowHeights(savedCompact);
            bool savedKept =
                Math.Abs(rhLegacy[0] - 44) < 0.001 && Math.Abs(rhLegacy[1] - 55) < 0.001 &&
                Math.Abs(rhCompact[0] - 3.5) < 0.001 && Math.Abs(rhCompact[1] - 14.5) < 0.001;

            // Dragging a grid line shrinks down to text height (below old 24 DIP floor for tiny text),
            // and never shrinks below tall text or a multi-row merged cell's remaining requirement
            var rowHs = new[] { 60.0, 50.0, 50.0 };
            var cellReqs = new (int Row, int RowSpan, double Req)[]
            {
                (0, 1, 14.0),   // tiny text < old 24 DIP floor
                (1, 1, 92.0),   // tall multi-line text
                (0, 2, 100.0),  // 2-row merged cell covering rows 0 and 1
                (2, 1, 12.0),
            };
            double minR0 = TableOps.MinRowHeightForCells(rowHs, 0, cellReqs); // max(14, 100 - 50 = 50) = 50
            double minR1 = TableOps.MinRowHeightForCells(rowHs, 1, cellReqs); // max(92, 100 - 60 = 40) = 92
            double minR2 = TableOps.MinRowHeightForCells(rowHs, 2, cellReqs); // 12 (< 24!)
            bool clampOk =
                Math.Abs(minR0 - 50.0) < 0.001 &&
                Math.Abs(minR1 - 92.0) < 0.001 &&
                Math.Abs(minR2 - 12.0) < 0.001 &&
                Math.Abs(TableOps.ClampRowHeight(5.0, minR2) - 12.0) < 0.001 &&
                Math.Abs(TableOps.ClampRowHeight(16.0, minR2) - 16.0) < 0.001 &&
                Math.Abs(TableOps.ClampRowHeight(30.0, minR1) - 92.0) < 0.001 &&
                Math.Abs(TableOps.ClampRowHeight(5000.0, 4500.0) - 4500.0) < 0.001;

            double minTableH = TableOps.MinTableHeightForProportionalResize(new[] { 100.0, 50.0 }, new[] { 40.0, 35.0 });
            // row 1 needs 35/50 = 0.7x -> total min = 150 * 0.7 = 105
            bool propOk = Math.Abs(minTableH - 105.0) < 0.001;

            Check("[10a] Row minimum height removed: new rows scale linearly with text+padding, saved sizes kept, divider/resize never clip below text",
                noFloorNewRow && savedKept && clampOk && propOk,
                $"newRow={noFloorNewRow} saved={savedKept} clamp={clampOk} prop={propOk} minR=({minR0},{minR1},{minR2}) minTabH={minTableH}");
        }

        // 10b: Multi-cell selection + right-click cell menu with Merge enabled (selection preserved)
        {
            var (page, table, cells) = BuildTablePage(3, 3);
            var sel = new List<TextElement>();
            int activeCleared = 0;

            // Select-tool drag across (0,0)..(0,1)
            TableOps.SelectTableCellRange(page, table, 0, 0, 0, 1, sel, () => activeCleared++);
            bool dragSelected2 = sel.Count == 2 && sel.Contains(cells[0]) && sel.Contains(cells[1]) && activeCleared == 1;

            // Point inside either selected cell hits IsPointInSelectedCells; unselected cell & blank space do not
            var r00 = TableOps.CellRectLocal(table, 0, 0, 1, 1);
            var r01 = TableOps.CellRectLocal(table, 0, 1, 1, 1);
            var r22 = TableOps.CellRectLocal(table, 2, 2, 1, 1);
            bool hitSelected =
                TableOps.IsPointInSelectedCells(page, sel, r00.X + 5, r00.Y + 5) &&
                TableOps.IsPointInSelectedCells(page, sel, r01.X + r01.Width - 2, r01.Y + r01.Height - 2) &&
                !TableOps.IsPointInSelectedCells(page, sel, r22.X + 10, r22.Y + 10) &&
                !TableOps.IsPointInSelectedCells(page, sel, 10, 10);

            // Context menu table resolves to `table` even when activeShape is null!
            var ctxTable = TableOps.ResolveContextMenuTable(page, activeShape: null, sel, Array.Empty<ShapeElement>(), activeText: null);
            var resolvedCells = TableOps.ResolveSelectedTableCells(ctxTable, sel, activeText: null);
            bool menuUnlockedMergeEnabled = ReferenceEquals(ctxTable, table) && resolvedCells.Count == 2 && !ctxTable!.Locked;

            // Blank space with empty selection resolves to null
            var blankTable = TableOps.ResolveContextMenuTable(page, activeShape: null, Array.Empty<TextElement>(), Array.Empty<ShapeElement>(), activeText: null);

            // Ctrl-click toggle adds a 3rd cell, then removes it
            TableOps.ToggleTableCellSelection(table, cells[2], sel, () => activeCleared++);
            bool ctrlAdded = sel.Count == 3 && sel.Contains(cells[2]);
            TableOps.ToggleTableCellSelection(table, cells[2], sel, () => activeCleared++);
            bool ctrlRemoved = sel.Count == 2 && !sel.Contains(cells[2]);

            // Locked table still opens table menu, with Merge disabled (!table.Locked == false)
            table.Locked = true;
            var ctxLocked = TableOps.ResolveContextMenuTable(page, activeShape: null, sel, Array.Empty<ShapeElement>(), activeText: null);
            bool menuLockedMergeDisabled = ReferenceEquals(ctxLocked, table) && ctxLocked!.Locked;

            // Rotated table cell hit-test agrees with TableCellAt and IsPointInSelectedCells
            table.Locked = false;
            table.Rotation = 90;
            double tcx = table.X + table.W / 2, tcy = table.Y + table.H / 2;
            // Rotate centre of cell (0,0) by +90 deg about table centre
            double c0x = r00.X + r00.Width / 2, c0y = r00.Y + r00.Height / 2;
            double wx = tcx - (c0y - tcy), wy = tcy + (c0x - tcx);
            bool rotOk = TableOps.TableCellAt(table, wx, wy) == (0, 0) &&
                         TableOps.IsPointInSelectedCells(page, sel, wx, wy);

            Check("[10b] Multi-cell selection (drag/Ctrl-toggle/row) + right-click preserves selection and opens table menu with Merge enabled",
                dragSelected2 && hitSelected && menuUnlockedMergeEnabled && blankTable == null &&
                ctrlAdded && ctrlRemoved && menuLockedMergeDisabled && rotOk,
                $"drag={dragSelected2} hit={hitSelected} menu={menuUnlockedMergeEnabled} blank={blankTable == null} ctrl={ctrlAdded && ctrlRemoved} lock={menuLockedMergeDisabled} rot={rotOk}");
        }

        // 10c: Padlock whole-table-only state, icon notification via SelectionState.Changed, and save round-trip
        {
            var (page, table, cells) = BuildTablePage(2, 2);
            var freeBox = new TextElement { X = 10, Y = 10, Width = 100, Rtf = "" };
            page.Texts.Add(freeBox);

            // ResolveLockTargets redirects selected cells to the owning table (never individual cells)
            var (rs, rh, rt) = TableOps.ResolveLockTargets(page, Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), new[] { cells[0], cells[1], freeBox });
            bool targetsOk = rs.Count == 0 && rh.Count == 1 && ReferenceEquals(rh[0], table) &&
                             rt.Count == 1 && ReferenceEquals(rt[0], freeBox);

            // Lock via LockMixedAction, verify table.Locked flips while cells keep cell.Locked == false
            var undo = new UndoRedoManager();
            var (_, hOnly, tOnly) = TableOps.ResolveLockTargets(page, Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), new[] { cells[0], cells[1] });
            undo.Push(new LockMixedAction(new List<PenStroke>(), hOnly, tOnly, true), page);
            bool lockedStateOk = table.Locked && !cells[0].Locked && !cells[1].Locked &&
                                 LayerPick.IsTextLocked(page, cells[0]) && LayerPick.IsTextLocked(page, cells[3]);

            // Save & reload preserves table.Locked == true
            var reloadedLocked = SaveAndReloadPage(page);
            var rTableLocked = reloadedLocked.Shapes.Single(s => s.Id == table.Id);
            var rCellLocked = reloadedLocked.Texts.First(t => t.TableId == table.Id);
            bool savedLockedOk = rTableLocked.Locked && !rCellLocked.Locked && LayerPick.IsTextLocked(reloadedLocked, rCellLocked);

            // Unlock via ResolveLockTargets + LockMixedAction, even if a legacy cell had stale cell.Locked = true
            cells[0].Locked = true;
            undo.Push(new LockMixedAction(new List<PenStroke>(), hOnly, tOnly, false), page);
            bool unlockedStateOk = !table.Locked && !LayerPick.IsTextLocked(page, cells[0]);
            var reloadedUnlocked = SaveAndReloadPage(page);
            bool savedUnlockedOk = !reloadedUnlocked.Shapes.Single(s => s.Id == table.Id).Locked;

            // SelectionState.Changed fires whenever IsLocked flips (so SelectionChrome rebuilds the padlock icon!)
            SelectionState.Clear();
            int changedEvents = 0;
            Action onChanged = () => changedEvents++;
            SelectionState.Changed += onChanged;
            try
            {
                SelectionState.Set(new SelectionSubject { Kind = SubjectKind.Mixed, Count = 1, IsLocked = false });
                int afterSelect = changedEvents;
                SelectionState.Set(new SelectionSubject { Kind = SubjectKind.Mixed, Count = 1, IsLocked = false });
                int afterSame = changedEvents;
                SelectionState.Set(new SelectionSubject { Kind = SubjectKind.Mixed, Count = 1, IsLocked = true });
                int afterLock = changedEvents;
                SelectionState.Set(new SelectionSubject { Kind = SubjectKind.Mixed, Count = 1, IsLocked = false });
                int afterUnlock = changedEvents;
                bool notifyOk = afterSelect == 1 && afterSame == 1 && afterLock == 2 && afterUnlock == 3 && !SelectionState.Current.IsLocked;
                Check("[10c] Padlock is whole-table-only, SelectionState.Changed fires on IsLocked toggle, and lock state persists across save/reload",
                    targetsOk && lockedStateOk && savedLockedOk && unlockedStateOk && savedUnlockedOk && notifyOk,
                    $"targets={targetsOk} locked={lockedStateOk} savedL={savedLockedOk} unlocked={unlockedStateOk} savedU={savedUnlockedOk} notify={notifyOk} ({afterSelect},{afterSame},{afterLock},{afterUnlock})");
            }
            finally
            {
                SelectionState.Changed -= onChanged;
                SelectionState.Clear();
            }
        }

        // 10d: RtfEndsWithTrailingPar pure check
        {
            bool parChecks =
                TextFlushPolicy.RtfEndsWithTrailingPar("{\\rtf1\\ansi\\deff0{\\fonttbl{\\f0 Lora;}}\\pard\\f0\\fs32 abc\\par\r\n}\r\n\0") &&
                TextFlushPolicy.RtfEndsWithTrailingPar(TableOps.PlainTextToRtf("abc")) &&
                TextFlushPolicy.RtfEndsWithTrailingPar("{\\rtf1\\ansi\\par }") &&
                !TextFlushPolicy.RtfEndsWithTrailingPar("") &&
                !TextFlushPolicy.RtfEndsWithTrailingPar("plain text\\par}") &&
                !TextFlushPolicy.RtfEndsWithTrailingPar("{\\rtf1\\ansi\\fs24 abc}") &&
                !TextFlushPolicy.RtfEndsWithTrailingPar("{\\rtf1\\ansi\\fs24 \\\\par}") &&
                !TextFlushPolicy.RtfEndsWithTrailingPar("{\\rtf1\\ansi\\pard}");
            Check("[10d] TextFlushPolicy.RtfEndsWithTrailingPar distinguishes real trailing \\par from no-\\par, escaped \\\\par, and \\pard",
                parChecks);
        }

        // 10e: Round 6 source wiring pin
        {
            string root = FindRepoRoot();
            string inkSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "InkSurface.cs"));
            string mwSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "MainWindow.xaml.cs"));
            string chromeSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "SelectionChrome.cs"));
            var r6Fails = TableOpsSourceCheck.SourceCheck.Round6WiringFailures(inkSrc, mwSrc, chromeSrc);
            Check("[10e] Round 6 SourceCheck pins (row height floors removed, multi-cell selection + context menu, padlock IsLocked + ResolveLockTargets, cell LoadCellDocument + FlushBox)",
                r6Fails.Count == 0, string.Join("; ", r6Fails));
        }

        Console.WriteLine();
        Console.WriteLine("=== 11. Round 7: Span Resize Floor & Post-Layout Row Re-fit ===");

        // 11a: MinTableHeightForProportionalResize span-ratio floor + GrowRowsToFitCells grow-only re-fit
        {
            // Exact failing case from review: rows [100, 100], 2-row merged cell needing 150.
            // MinRowHeightForCells gives 50 and 50 (each holding the other row at 100), so per-row
            // ratios alone gave 200 * (50/100) = 100 (50 short). With cell span ratios: 150/200 = 0.75 -> 150.
            var r2 = new[] { 100.0, 100.0 };
            var spanCells = new (int Row, int RowSpan, double RequiredHeight)[] { (0, 2, 150.0) };
            var mins2 = new[]
            {
                TableOps.MinRowHeightForCells(r2, 0, spanCells),
                TableOps.MinRowHeightForCells(r2, 1, spanCells),
            };
            double exactFloor = TableOps.MinTableHeightForProportionalResize(r2, mins2, spanCells);

            // 3-row table [100, 100, 100] with 2-row merged cell over 0..1 needing 150 and row 2 needing 42:
            // scale ratio = max(50/100, 50/100, 42/100, 150/200 = 0.75) = 0.75 -> total floor = 300 * 0.75 = 225
            // (scaled rows [75, 75, 75] -> rows 0+1 = 150 >= 150, row 2 = 75 >= 42).
            var r3 = new[] { 100.0, 100.0, 100.0 };
            var spanCells3 = new (int Row, int RowSpan, double RequiredHeight)[] { (0, 2, 150.0), (2, 1, 42.0) };
            var mins3 = new[]
            {
                TableOps.MinRowHeightForCells(r3, 0, spanCells3),
                TableOps.MinRowHeightForCells(r3, 1, spanCells3),
                TableOps.MinRowHeightForCells(r3, 2, spanCells3),
            };
            double threeRowFloor = TableOps.MinTableHeightForProportionalResize(r3, mins3, spanCells3);

            bool spanFloorOk =
                Math.Abs(mins2[0] - 50.0) < 0.001 &&
                Math.Abs(mins2[1] - 50.0) < 0.001 &&
                Math.Abs(exactFloor - 150.0) < 0.001 &&
                Math.Abs(threeRowFloor - 225.0) < 0.001;

            // GrowRowsToFitCells: grows single-row and multi-row cells, never shrinks a user-set tall row
            bool grew1 = TableOps.GrowRowsToFitCells(
                new[] { 42.0, 120.0, 42.0 },
                new (int Row, int RowSpan, double RequiredHeight)[]
                {
                    (0, 1, 84.0),   // wrapped single-row cell grows 42 -> 84
                    (1, 1, 42.0),   // user-set 120 row with 1-line text stays 120 (never shrinks!)
                    (0, 3, 260.0),  // 3-row span needs 260; 84 + 120 + 42 = 246 -> last row grows by 14 to 56
                },
                out var grown);
            bool growNoChange = !TableOps.GrowRowsToFitCells(
                new[] { 84.0, 120.0 },
                new (int Row, int RowSpan, double RequiredHeight)[] { (0, 1, 42.0), (1, 1, 42.0) },
                out var untouched);
            bool growOk =
                grew1 &&
                Math.Abs(grown[0] - 84.0) < 0.001 &&
                Math.Abs(grown[1] - 120.0) < 0.001 &&
                Math.Abs(grown[2] - 56.0) < 0.001 &&
                growNoChange &&
                Math.Abs(untouched[0] - 84.0) < 0.001 &&
                Math.Abs(untouched[1] - 120.0) < 0.001;

            // CellHasContentForRowRefit: empty 1-line cell -> false; typed text, 2+ blank lines, or picture -> true
            bool contentGateOk =
                !TableOps.CellHasContentForRowRefit("", "\r") &&
                !TableOps.CellHasContentForRowRefit("{\\rtf1\\ansi\\pard\\fs32\\par}") &&
                TableOps.CellHasContentForRowRefit("{\\rtf1\\ansi\\pard\\fs32\\par\\par}") &&
                TableOps.CellHasContentForRowRefit("", "\r\r") &&
                TableOps.CellHasContentForRowRefit(TableOps.PlainTextToRtf("Hi")) &&
                TableOps.CellHasContentForRowRefit("{\\rtf1\\ansi{\\pict\\pngblip 89504e47}\\par}");

            // CollectLayoutAffectedTables + SyncTableCellsToGrid
            var (page, table, cells) = BuildTablePage(2, 2);
            table.TColW = new List<double> { 90, 210 };
            table.W = 300;
            TableOps.SyncTableCellsToGrid(page, table);
            var comp = new CompositeAction(new IPageAction[]
            {
                new MoveResizeShapeAction(table, (100, 100, 280, 88), (100, 100, 300, 88)),
                new TableLayoutAction(table, new List<double> { 140, 140 }, new List<double> { 44, 44 }, 280, 88,
                                      new List<double> { 90, 210 }, new List<double> { 44, 44 }, 300, 88),
            }, "Resize table");
            var affected = TableOps.CollectLayoutAffectedTables(page, comp);
            bool syncAndCollectOk =
                affected.Count == 1 && ReferenceEquals(affected[0], table) &&
                Math.Abs(cells[0].Width - 74.0) < 0.001 &&
                Math.Abs(cells[1].Width - 194.0) < 0.001 &&
                Math.Abs(cells[1].X - (table.X + 90 + 6)) < 0.001;

            Check("[11a] MinTableHeightForProportionalResize honours multi-row span ratios (100+100 / 150 -> 150) and GrowRowsToFitCells grows wrapped rows without shrinking user heights",
                spanFloorOk && growOk && contentGateOk && syncAndCollectOk,
                $"spanFloor={spanFloorOk} (exact={exactFloor},3row={threeRowFloor}) grow={growOk} gate={contentGateOk} sync={syncAndCollectOk}");
        }

        // 11b: Delete/Cut on cell selection clears CONTENTS (Undo-able, cells stay on page); whole table keeps removal behaviour
        {
            var (page, table, cells) = BuildTablePage(2, 2);
            var freeText = new TextElement { X = 10, Y = 10, Width = 120, Rtf = TableOps.PlainTextToRtf("Free") };
            var stroke = new PenStroke { Points = new List<StrokePoint> { new(0, 0, 0.5f), new(10, 10, 0.5f) } };
            page.Texts.Add(freeText);
            page.Strokes.Add(stroke);
            cells[0].Rtf = TableOps.PlainTextToRtf("A1");
            cells[1].Rtf = TableOps.PlainTextToRtf("B1");
            cells[2].Rtf = TableOps.PlainTextToRtf("A2");
            cells[3].Rtf = TableOps.PlainTextToRtf("B2");

            var undo = new UndoRedoManager();
            // Pure cell selection: CutTarget.Plan returns ClearTableCellsAction
            var cellCut = CutTarget.Capture(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), new[] { cells[0], cells[1] }, table);
            var plan = cellCut.Plan(page);
            bool isClearAct = plan != null && plan.Action is ClearTableCellsAction && TableOps.ShouldDisarmBeforeUndoRedo(plan.Action);
            undo.Push(plan!.Action, page);
            bool clearedOk = page.Texts.Contains(cells[0]) && page.Texts.Contains(cells[1]) &&
                             cells[0].Rtf == "" && cells[1].Rtf == "" &&
                             TableOps.RtfToPlainText(cells[2].Rtf) == "A2" && TableOps.RtfToPlainText(cells[3].Rtf) == "B2";
            undo.Undo(page);
            bool undoneOk = TableOps.RtfToPlainText(cells[0].Rtf) == "A1" && TableOps.RtfToPlainText(cells[1].Rtf) == "B1";
            undo.Redo(page);
            bool redoneOk = cells[0].Rtf == "" && cells[1].Rtf == "" && page.Texts.Contains(cells[0]);
            undo.Undo(page);

            // Mixed selection (stroke + free text + surviving table cell): stroke & free text removed, cell cleared
            var mixedAct = TableOps.BuildDeleteOrClearSelectionAction(new[] { stroke }, Array.Empty<ShapeElement>(), new[] { freeText, cells[0] });
            bool mixedDisarms = TableOps.ShouldDisarmBeforeUndoRedo(mixedAct);
            undo.Push(mixedAct, page);
            bool mixedDoOk = !page.Strokes.Contains(stroke) && !page.Texts.Contains(freeText) &&
                             page.Texts.Contains(cells[0]) && cells[0].Rtf == "";
            undo.Undo(page);
            bool mixedUndoOk = page.Strokes.Contains(stroke) && page.Texts.Contains(freeText) &&
                               TableOps.RtfToPlainText(cells[0].Rtf) == "A1";

            // Whole selected table (active shape OR lassoed table+cells): removes whole table as before
            var wholeActivePlan = CutTarget.Capture(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), table).Plan(page);
            bool wholeActiveOk = wholeActivePlan != null && wholeActivePlan.Action is RemoveShapesAction && wholeActivePlan.Active == table;
            var wholeLassoAct = TableOps.BuildDeleteOrClearSelectionAction(Array.Empty<PenStroke>(), new[] { table }, cells.ToList());
            bool wholeLassoOk = wholeLassoAct is RemoveMixedAction && !TableOps.HasSurvivingTableCells(new[] { table }, cells.ToList());

            Check("[11b] Delete/Cut on cell selection clears cell RTF contents undoably while keeping cells on page; whole-table Delete/Cut keeps removal behaviour",
                isClearAct && clearedOk && undoneOk && redoneOk && mixedDisarms && mixedDoOk && mixedUndoOk && wholeActiveOk && wholeLassoOk,
                $"clear={isClearAct}/{clearedOk}/{undoneOk}/{redoneOk} mixed={mixedDisarms}/{mixedDoOk}/{mixedUndoOk} whole={wholeActiveOk}/{wholeLassoOk}");
        }

        // 11c: Focus safety + Objects lying over a table
        {
            // Real focus check: even when ActiveTextBox is null (e.g. after 'Select this row'), real box focus keeps typing safe
            bool focusOk =
                TableOps.IsUserTypingInTextBox(activeTextBoxFocused: false, anyLiveTextBoxFocused: true, otherTextInputFocused: false) &&
                TableOps.IsUserTypingInTextBox(activeTextBoxFocused: false, anyLiveTextBoxFocused: false, otherTextInputFocused: true) &&
                TableOps.IsUserTypingInTextBox(activeTextBoxFocused: true, anyLiveTextBoxFocused: false, otherTextInputFocused: false) &&
                !TableOps.IsUserTypingInTextBox(activeTextBoxFocused: false, anyLiveTextBoxFocused: false, otherTextInputFocused: false);

            // Object painted above a table: same layer later index AND higher drawn layer; not below, not hidden, not self
            var page = new NotePage();
            var baseLayer = new Layer { Key = PageLayers.BaseKey, Name = "Base" };
            var topLayer = new Layer { Key = 2, Name = "Top" };
            var hiddenLayer = new Layer { Key = 3, Name = "Hidden", Hidden = true };
            page.Layers = new List<Layer> { baseLayer, topLayer, hiddenLayer };
            var belowImg = new ShapeElement { Kind = ShapeKind.Image, LayerKey = baseLayer.Key, X = 120, Y = 110, W = 80, H = 60 };
            var table = new ShapeElement { Kind = ShapeKind.Table, LayerKey = baseLayer.Key, X = 100, Y = 100, W = 300, H = 120, TRows = 2, TCols = 2 };
            var sameLayerOverImg = new ShapeElement { Kind = ShapeKind.Image, LayerKey = baseLayer.Key, X = 120, Y = 110, W = 80, H = 60 };
            var higherLayerShape = new ShapeElement { Kind = ShapeKind.Rect, LayerKey = topLayer.Key, X = 120, Y = 110, W = 80, H = 60 };
            var hiddenLayerImg = new ShapeElement { Kind = ShapeKind.Image, LayerKey = hiddenLayer.Key, X = 120, Y = 110, W = 80, H = 60 };
            page.Shapes.AddRange(new[] { belowImg, table, sameLayerOverImg, higherLayerShape, hiddenLayerImg });
            var plan = DrawPlan.For(page);

            bool aboveOk =
                TableOps.IsShapeAbove(page, plan, sameLayerOverImg, table) &&
                TableOps.IsShapeAbove(page, plan, higherLayerShape, table) &&
                !TableOps.IsShapeAbove(page, plan, belowImg, table) &&
                !TableOps.IsShapeAbove(page, plan, hiddenLayerImg, table) &&
                !TableOps.IsShapeAbove(page, plan, table, table);

            Check("[11c] Real keyboard focus protects focused cells when ActiveTextBox is null, and IsShapeAbove detects images/objects above a table on same or higher layers",
                focusOk && aboveOk, $"focus={focusOk} above={aboveOk}");
        }

        // 11d: Round 7 source wiring pins
        {
            string root = FindRepoRoot();
            string inkSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "InkSurface.cs"));
            string mwSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "MainWindow.xaml.cs"));
            var r7Fails = TableOpsSourceCheck.SourceCheck.Round7WiringFailures(inkSrc, mwSrc);
            Check("[11d] Round 7 SourceCheck pins (span resize floor, GrowRowsToFitCells, cell clear+disarm on Delete/Cut, rectangular merge gate, real focus guard, objects above table)",
                r7Fails.Count == 0, string.Join("; ", r7Fails));
        }
    }

    private static void TestTableDeleteRulings()
    {
        static string PageSnap(NotePage p) => System.Text.Json.JsonSerializer.Serialize(p);

        static (NotePage Page, ShapeElement Table, List<TextElement> Cells, TextElement FreeBox, PenStroke Stroke) BuildRichTablePage()
        {
            var (page, table, cells) = BuildTablePage(2, 3);
            table.TRowH = new List<double> { 52.0, 78.0 };
            table.H = 130.0;
            table.TColW = new List<double> { 110.0, 150.0, 130.0 };
            table.W = 390.0;
            table.HeaderRow = true;
            table.FillColor = "#F7F4EC";
            table.BorderColor = "#2E2A26";
            table.BorderWidth = 1.5f;
            cells[0].Rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}{\colortbl ;\red200\green30\blue30;}\b\cf1\fs28 Title\b0\par}";
            cells[0].FillColor = "#EFE8D8";
            cells[1].Rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\i\fs24 Col B\i0\par Line 2\par}";
            cells[1].BorderColor = "#445566";
            cells[2].Rtf = @"{\rtf1\ansi{\pict\pngblip 89504e470d0a1a0a}\par}";
            cells[3].Rtf = TableOps.PlainTextToRtf("Row 2 A");
            cells[4].Rtf = TableOps.PlainTextToRtf("Row 2 B");
            cells[4].CellColSpan = 2;
            page.Texts.Remove(cells[5]);
            cells.RemoveAt(5);
            TableOps.SyncTableCellsToGrid(page, table);

            var freeBox = new TextElement { X = 12, Y = 18, Width = 140, Rtf = TableOps.PlainTextToRtf("Keep free box") };
            var stroke = new PenStroke { Points = new List<StrokePoint> { new(5, 5, 0.5f), new(30, 20, 0.5f) } };
            page.Texts.Insert(0, freeBox);
            page.Strokes.Add(stroke);
            return (page, table, cells, freeBox, stroke);
        }

        // 12a: Every whole-table delete path removes frame + all cells in ONE Undo step; Undo & Redo twice restores byte-identical
        {
            // Path 1: Active shape Delete (RemoveShapesAction)
            var (page, table, cells, freeBox, stroke) = BuildRichTablePage();
            string snap0 = PageSnap(page);
            var origRtfs = cells.Select(c => c.Rtf).ToArray();
            var undo = new UndoRedoManager();

            int idx = page.Shapes.IndexOf(table);
            var rmAct = new RemoveShapesAction(new List<(int, ShapeElement)> { (idx, table) });
            bool touchesText = rmAct.TouchesText;
            undo.Push(rmAct, page);
            bool deletedAll = !page.Shapes.Contains(table) && page.Shapes.Count == 0 &&
                              page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox) &&
                              page.Strokes.Count == 1 && ReferenceEquals(page.Strokes[0], stroke) &&
                              undo.CanUndo && ReferenceEquals(undo.PeekUndo, rmAct);

            // Undo & Redo TWICE
            undo.Undo(page);
            bool u1 = PageSnap(page) == snap0 && page.Shapes.Contains(table) &&
                      cells.All(c => page.Texts.Contains(c)) &&
                      cells.Select(c => c.Rtf).SequenceEqual(origRtfs) &&
                      table.TRowH!.SequenceEqual(new[] { 52.0, 78.0 });
            undo.Redo(page);
            bool r1 = page.Shapes.Count == 0 && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox);
            undo.Undo(page);
            bool u2 = PageSnap(page) == snap0;
            undo.Redo(page);
            bool r2 = page.Shapes.Count == 0 && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox);
            undo.Undo(page);
            bool u3 = PageSnap(page) == snap0;

            // Path 2: Lassoed whole table WITHOUT selecting its cells (RemoveMixedAction via BuildDeleteOrClearSelectionAction)
            var mixedAct = TableOps.BuildDeleteOrClearSelectionAction(Array.Empty<PenStroke>(), new[] { table }, Array.Empty<TextElement>());
            bool mixedTouches = mixedAct.TouchesText;
            undo.Push(mixedAct, page);
            bool mixedDel = page.Shapes.Count == 0 && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox);
            undo.Undo(page);
            bool mixedU1 = PageSnap(page) == snap0;
            undo.Redo(page);
            bool mixedR1 = page.Shapes.Count == 0 && page.Texts.Count == 1;
            undo.Undo(page);
            bool mixedU2 = PageSnap(page) == snap0;

            // Path 3: Deleting the table's layer (RemoveLayerAction), even with a cell carrying another layer key
            var layer2 = PageLayers.Add(page, "Tables");
            table.LayerKey = layer2.Key;
            for (int i = 0; i < cells.Count; i++)
                cells[i].LayerKey = i == cells.Count - 1 ? PageLayers.BaseKey : layer2.Key; // last cell drifted layer key
            string snapLayer = PageSnap(page);
            var rmLayer = new RemoveLayerAction(layer2.Key, LayerRemoval.DeleteContent);
            undo.Push(rmLayer, page);
            bool layerDel = page.Shapes.Count == 0 && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox) &&
                            page.Layers!.All(l => l.Key != layer2.Key);
            undo.Undo(page);
            bool layerU1 = PageSnap(page) == snapLayer;
            undo.Redo(page);
            bool layerR1 = page.Shapes.Count == 0 && page.Texts.Count == 1;
            undo.Undo(page);
            bool layerU2 = PageSnap(page) == snapLayer;

            Check("[12a] Ruling 1 (8.47): active Delete, lassoed table Delete, and Layer Delete each remove table + all cells in ONE Undo step and restore byte-identical across Undo/Redo twice",
                touchesText && deletedAll && u1 && r1 && u2 && r2 && u3 &&
                mixedTouches && mixedDel && mixedU1 && mixedR1 && mixedU2 &&
                layerDel && layerU1 && layerR1 && layerU2,
                $"active=({touchesText},{deletedAll},{u1},{r1},{u2},{r2},{u3}) mixed=({mixedTouches},{mixedDel},{mixedU1},{mixedR1},{mixedU2}) layer=({layerDel},{layerU1},{layerR1},{layerU2})");
        }

        // 12b: Cut whole table & Paste (and double-Paste), bringing back frame + all cells with text, formatting and row heights
        {
            var (page, table, cells, freeBox, _) = BuildRichTablePage();
            string snap0 = PageSnap(page);
            var origRtfs = cells.Select(c => c.Rtf).ToArray();
            var undo = new UndoRedoManager();

            // Copy BEFORE delete (Cut rule)
            var subject = CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), table);
            var held = subject.Copy(page.Texts);
            bool copyHasTableAndCells = held != null && held.Strokes == null &&
                                        held.Shapes is { Count: 1 } && held.Shapes[0].Id != table.Id &&
                                        held.Texts is { Count: 5 } &&
                                        held.Texts.All(c => c.TableId == held.Shapes[0].Id) &&
                                        held.Texts.Select(c => c.Rtf).SequenceEqual(origRtfs);
            // Cut deletes only after copy landed
            var cutTarget = CutTarget.Capture(subject);
            var plan = cutTarget.Plan(page);
            bool planMatches = plan != null && ReferenceEquals(plan.Active, table) &&
                               plan.Action is RemoveShapesAction && plan.Action.TouchesText &&
                               plan.Texts.Count == cells.Count;
            undo.Push(plan!.Action, page);
            bool cutRemoved = page.Shapes.Count == 0 && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox);

            // Paste #1 at (+50, +60)
            var (p1Shapes, p1Texts) = CanvasSubject.ClonePaste(held!.Shapes, held.Texts, 50, 60);
            undo.Push(new AddMixedAction(new List<PenStroke>(), p1Shapes, p1Texts), page);
            foreach (var sh in p1Shapes) if (sh.Kind == ShapeKind.Table) TableOps.SyncTableCellsToGrid(page, sh);

            bool paste1Ok = p1Shapes.Count == 1 && p1Texts.Count == 5 &&
                            p1Shapes[0].Id != table.Id && p1Shapes[0].Id != held.Shapes![0].Id &&
                            Math.Abs(p1Shapes[0].X - (table.X + 50)) < 0.001 &&
                            Math.Abs(p1Shapes[0].Y - (table.Y + 60)) < 0.001 &&
                            p1Shapes[0].TRowH!.SequenceEqual(new[] { 52.0, 78.0 }) &&
                            p1Shapes[0].HeaderRow &&
                            p1Texts.All(c => c.TableId == p1Shapes[0].Id) &&
                            p1Texts.Select(c => c.Rtf).SequenceEqual(origRtfs) &&
                            p1Texts[0].FillColor == "#EFE8D8" && p1Texts[1].BorderColor == "#445566" && p1Texts[4].CellColSpan == 2;

            // Paste #2 from the SAME clipboard: gets another distinct TableId, never mutating Paste #1 or clipboard
            var (p2Shapes, p2Texts) = CanvasSubject.ClonePaste(held.Shapes, held.Texts, 120, 140);
            undo.Push(new AddMixedAction(new List<PenStroke>(), p2Shapes, p2Texts), page);
            foreach (var sh in p2Shapes) if (sh.Kind == ShapeKind.Table) TableOps.SyncTableCellsToGrid(page, sh);
            bool paste2Ok = p2Shapes.Count == 1 && p2Shapes[0].Id != p1Shapes[0].Id && p2Shapes[0].Id != held.Shapes![0].Id &&
                            p2Texts.Count == 5 && p2Texts.All(c => c.TableId == p2Shapes[0].Id) &&
                            p1Texts.All(c => c.TableId == p1Shapes[0].Id) &&
                            held.Texts!.All(c => c.TableId == held.Shapes[0].Id);

            // Undo paste #2 -> Undo paste #1 -> Undo cut: original table + all 5 cells byte-identical
            undo.Undo(page);
            undo.Undo(page);
            undo.Undo(page);
            bool undoAllOk = PageSnap(page) == snap0;

            Check("[12b] Ruling 1 (8.47): Cut copies frame + all cells first, deletes in one step, Paste & double-Paste restore distinct re-linked tables with exact RTF, formatting, spans and row heights",
                copyHasTableAndCells && planMatches && cutRemoved && paste1Ok && paste2Ok && undoAllOk,
                $"copy={copyHasTableAndCells} plan={planMatches} cut={cutRemoved} p1={paste1Ok} p2={paste2Ok} undoAll={undoAllOk}");
        }

        // 12c: Ruling 2 (8.46) — Delete follows selection: row selected while table active clears row only; whole table selected removes table + cells
        {
            var (page, table, cells, freeBox, _) = BuildRichTablePage();
            string snap0 = PageSnap(page);
            var undo = new UndoRedoManager();

            // Simulate table active + "Select this row" (row 0)
            var selTexts = new List<TextElement>();
            TableOps.SelectTableRowCells(page, table, 0, selTexts, () => { });
            var subjectRow = CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), selTexts, table);
            bool rowBeatsTable = subjectRow.Active == null && subjectRow.Texts.Count == 3 &&
                                 TableOps.HasSurvivingTableCells(subjectRow.Shapes, subjectRow.Texts);
            var rowDelAct = TableOps.BuildDeleteOrClearSelectionAction(subjectRow.Strokes, subjectRow.Shapes, subjectRow.Texts);
            undo.Push(rowDelAct, page);
            bool rowClearedNotRemoved = page.Shapes.Contains(table) &&
                                        selTexts.All(c => page.Texts.Contains(c) && c.Rtf == "") &&
                                        TableOps.RtfToPlainText(cells[3].Rtf) == "Row 2 A" &&
                                        TableOps.RtfToPlainText(cells[4].Rtf) == "Row 2 B";

            // Undo/Redo twice on row clear
            undo.Undo(page);
            bool ru1 = PageSnap(page) == snap0;
            undo.Redo(page);
            bool rr1 = page.Shapes.Contains(table) && selTexts.All(c => page.Texts.Contains(c) && c.Rtf == "");
            undo.Undo(page);
            bool ru2 = PageSnap(page) == snap0;

            // Now clear cell selection so ONLY the table itself is selected: Delete removes table + all cells
            selTexts.Clear();
            var subjectTable = CanvasSubject.Of(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), selTexts, table);
            bool tableIsSubject = ReferenceEquals(subjectTable.Active, table);
            var tablePlan = CutTarget.Capture(subjectTable).Plan(page);
            undo.Push(tablePlan!.Action, page);
            bool wholeRemoved = !page.Shapes.Contains(table) && page.Texts.Count == 1 && ReferenceEquals(page.Texts[0], freeBox);
            undo.Undo(page);
            bool wholeRestored = PageSnap(page) == snap0;

            Check("[12c] Ruling 2 (8.46): Delete with a row selected (table active) clears only the row's contents and keeps table + typable cells; Delete with only the table selected removes table + cells",
                rowBeatsTable && rowDelAct is ClearTableCellsAction && rowClearedNotRemoved && ru1 && rr1 && ru2 &&
                tableIsSubject && wholeRemoved && wholeRestored,
                $"row=({rowBeatsTable},{rowClearedNotRemoved},{ru1},{rr1},{ru2}) whole=({tableIsSubject},{wholeRemoved},{wholeRestored})");
        }

        // 12d: Padlocked table refuses Delete, Cut, row Delete, and Eraser
        {
            var (page, table, cells, _, _) = BuildRichTablePage();
            table.Locked = true;
            string snapLocked = PageSnap(page);

            var activePlan = CutTarget.Capture(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), Array.Empty<TextElement>(), table).Plan(page);
            var lassoPlan = CutTarget.Capture(Array.Empty<PenStroke>(), new[] { table }, Array.Empty<TextElement>(), null).Plan(page);
            var rowCells = new List<TextElement>();
            TableOps.SelectTableRowCells(page, table, 0, rowCells, () => { });
            var rowPlan = CutTarget.Capture(Array.Empty<PenStroke>(), Array.Empty<ShapeElement>(), rowCells, table).Plan(page);
            bool anyCellLocked = rowCells.All(c => LayerPick.IsTextLocked(page, c));
            bool eraserSpares = LayerPick.SparedByEraser(table);

            Check("[12d] Padlocked table refuses whole-table Delete/Cut, lassoed Delete/Cut, row Delete/Cut, and Eraser, leaving page untouched",
                activePlan == null && lassoPlan == null && rowPlan == null && anyCellLocked && eraserSpares && PageSnap(page) == snapLocked,
                $"activeNull={activePlan == null} lassoNull={lassoPlan == null} rowNull={rowPlan == null} cellLocked={anyCellLocked} eraserSpares={eraserSpares}");
        }

        // 12e: SourceCheck wiring pins for Rulings 2026-12-20 & 2026-12-22
        {
            string root = FindRepoRoot();
            string inkSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "InkSurface.cs"));
            string undoSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Services", "UndoRedo.cs"));
            string layerSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Models", "LayerModels.cs"));
            string cutSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Models", "CutTarget.cs"));
            string subjSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Models", "CanvasSubject.cs"));
            var r8Fails = TableOpsSourceCheck.SourceCheck.Round8TableDeleteWiringFailures(inkSrc, undoSrc, layerSrc, cutSrc, subjSrc);
            Check("[12e] Owner rulings 2026-12-20 & 2026-12-22 SourceCheck pins (DeleteSelection order + whole-table flush/rebuild, CopySelection/PasteCanvasAt table cells, Eraser skips all tables with no _eraseRemovedCells/flush, UndoRedo/LayerModels/CutTarget cell sweep)",
                r8Fails.Count == 0, string.Join("; ", r8Fails));
        }

        // 12f: Owner ruling 2026-12-22 — Eraser never erases tables (every mode & style, over border / inside cell / across whole table),
        // still erases ink it crosses, Undo restores only the ink, and non-table shapes keep main's behaviour
        {
            static float DistToRectOutline(ShapeElement s, Vector2 p)
            {
                var c1 = new Vector2((float)s.X, (float)s.Y);
                var c2 = new Vector2((float)(s.X + s.W), (float)s.Y);
                var c3 = new Vector2((float)(s.X + s.W), (float)(s.Y + s.H));
                var c4 = new Vector2((float)s.X, (float)(s.Y + s.H));
                return Math.Min(Math.Min(GeometryUtil.DistToSegment(p, c1, c2), GeometryUtil.DistToSegment(p, c2, c3)),
                                Math.Min(GeometryUtil.DistToSegment(p, c3, c4), GeometryUtil.DistToSegment(p, c4, c1)));
            }

            static PenStroke MakeVerticalStroke(float x, float yCenter)
            {
                var pts = new List<StrokePoint>();
                for (int k = 0; k < 6; k++) pts.Add(new StrokePoint(x, yCenter + (k - 2.5f) * 10f, 0.7f));
                return new PenStroke { Points = pts, Size = 2.5f };
            }

            static IPageAction? RunEraseGesture(NotePage page, UndoRedoManager undo, EraserMode mode, EraserStyle style, float radius, params (Vector2 From, Vector2 To)[] segs)
            {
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
                            var s = page.Strokes[i];
                            if (!LayerPick.Erasable(plan, s.LayerKey)) continue;
                            float tol = s.Size + 6f;
                            if (s.Points.Any(p => GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to) <= tol))
                            {
                                remStrokes.Add((i, s));
                                page.Strokes.RemoveAt(i);
                            }
                        }
                    }
                    else
                    {
                        for (int i = page.Strokes.Count - 1; i >= 0; i--)
                        {
                            var s = page.Strokes[i];
                            if (!LayerPick.Erasable(plan, s.LayerKey)) continue;
                            if (!s.Points.Any(p => GeometryUtil.DistToSegment(new Vector2(p.X, p.Y), from, to) <= radius)) continue;
                            var frags = StrokeFragmenter.Split(s, style, from, to, radius);
                            if (frags == null) continue;
                            page.Strokes.RemoveAt(i);
                            if (!fragsSet.Remove(s)) remStrokes.Add((i, s));
                            int ins = i;
                            foreach (var f in frags)
                            {
                                page.Strokes.Insert(ins++, f);
                                fragsSet.Add(f);
                            }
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
                if (pushed != null) undo.Push(pushed, page, alreadyDone: true);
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

            var failures = new List<string>();
            int checkedCases = 0;

            foreach (bool locked in new[] { false, true })
            foreach (var (label, mode, style) in combos)
            {
                // Three paths: (1) over outer border, (2) inside a cell, (3) across the whole table
                var (page0, table0, _, _, _) = BuildRichTablePage();
                float tx = (float)table0.X, ty = (float)table0.Y, tw = (float)table0.W, th = (float)table0.H;
                var paths = new (string PathName, (Vector2 From, Vector2 To)[] Segs, Vector2 InkAt)[]
                {
                    ("border", new[] { (new Vector2(tx + 10f, ty), new Vector2(tx + 80f, ty)) }, new Vector2(tx + 45f, ty)),
                    ("cell", new[] { (new Vector2(tx + 25f, ty + 26f), new Vector2(tx + 95f, ty + 26f)) }, new Vector2(tx + 60f, ty + 26f)),
                    ("whole", new[]
                    {
                        (new Vector2(tx - 20f, ty + th * 0.5f), new Vector2(tx, ty + th * 0.5f)),
                        (new Vector2(tx, ty + th * 0.5f), new Vector2(tx + tw, ty + th * 0.5f)),
                        (new Vector2(tx + tw, ty + th * 0.5f), new Vector2(tx + tw + 20f, ty + th * 0.5f)),
                    }, new Vector2(tx + tw * 0.5f, ty + th * 0.5f)),
                };

                foreach (var (pathName, segs, inkAt) in paths)
                {
                    var (page, table, cells, freeBox, _) = BuildRichTablePage();
                    table.Locked = locked;
                    var ink = MakeVerticalStroke(inkAt.X, inkAt.Y);
                    page.Strokes.Add(ink);
                    string snapBefore = PageSnap(page);
                    var cellRtfsBefore = cells.Select(c => c.Rtf).ToArray();
                    var undo = new UndoRedoManager();

                    var act = RunEraseGesture(page, undo, mode, style, 12f, segs);
                    checkedCases++;

                    bool tableIntact = page.Shapes.Count == 1 && ReferenceEquals(page.Shapes[0], table) &&
                                       page.Texts.Count == cells.Count + 1 &&
                                       cells.All(c => page.Texts.Contains(c)) &&
                                       cells.Select(c => c.Rtf).SequenceEqual(cellRtfsBefore) &&
                                       ReferenceEquals(page.Texts[0], freeBox);
                    bool inkAffected = !page.Strokes.Contains(ink);
                    bool actInkOnly = act != null && !act.TouchesText &&
                                      (mode == EraserMode.Object ? act is RemoveStrokesAction : act is ReplaceStrokesAction);

                    undo.Undo(page);
                    bool undoRestoredOnlyInk = PageSnap(page) == snapBefore && page.Strokes.Contains(ink) &&
                                               page.Shapes.Count == 1 && ReferenceEquals(page.Shapes[0], table);
                    undo.Redo(page);
                    bool redoInkOnly = !page.Strokes.Contains(ink) && page.Shapes.Count == 1 && ReferenceEquals(page.Shapes[0], table);
                    undo.Undo(page);
                    bool undo2Ok = PageSnap(page) == snapBefore;

                    if (!(tableIntact && inkAffected && actInkOnly && undoRestoredOnlyInk && redoInkOnly && undo2Ok))
                        failures.Add($"{(locked ? "locked" : "unlocked")}/{label}/{pathName}: intact={tableIntact} ink={inkAffected} act={actInkOnly} u1={undoRestoredOnlyInk} r1={redoInkOnly} u2={undo2Ok}");
                }
            }

            // Other shapes (non-table Rect) still erase as on main
            var (pageOther, tableOther, _, _, _) = BuildRichTablePage();
            var rect = new ShapeElement { Kind = ShapeKind.Rect, X = 600, Y = 100, W = 100, H = 80, Size = 2 };
            pageOther.Shapes.Add(rect);
            string snapOther = PageSnap(pageOther);
            var undoOther = new UndoRedoManager();
            var rectAct = RunEraseGesture(pageOther, undoOther, EraserMode.Point, EraserStyle.HardMask, 12f,
                (new Vector2(610, 100), new Vector2(650, 100)));
            bool otherErased = rectAct is RemoveShapesAction && !pageOther.Shapes.Contains(rect) && pageOther.Shapes.Contains(tableOther);
            undoOther.Undo(pageOther);
            bool otherRestored = PageSnap(pageOther) == snapOther;
            if (!otherErased || !otherRestored) failures.Add($"other-rect: erased={otherErased} restored={otherRestored}");

            Check($"[12f] Ruling 2026-12-22: Eraser spares tables across all {checkedCases} cases (Object + Point Hard/Soft/Slice/Nudge; border, cell, whole; unlocked & locked), still erases ink, Undo restores only ink, and non-table shapes keep main's behaviour",
                failures.Count == 0, failures.Count == 0 ? $"{checkedCases} cases + non-table rect" : string.Join("; ", failures.Take(5)));
        }

        // 12g: Review 141 z-order fix — RemoveMixedAction and RemoveLayerAction preserve exact page.Texts/page.Shapes z-order
        // when lassoing a table + subset of its cells + free box, or two tables interleaved with free text boxes
        {
            var page = new NotePage();
            var rect0 = new ShapeElement { Kind = ShapeKind.Rect, X = 10, Y = 10, W = 40, H = 30 };
            var t1 = new ShapeElement { Kind = ShapeKind.Table, X = 100, Y = 100, W = 200, H = 90, TRows = 2, TCols = 2,
                TRowH = new List<double> { 45, 45 }, TColW = new List<double> { 100, 100 } };
            var rect1 = new ShapeElement { Kind = ShapeKind.Rect, X = 320, Y = 100, W = 40, H = 30 };
            var t2 = new ShapeElement { Kind = ShapeKind.Table, X = 400, Y = 100, W = 200, H = 90, TRows = 2, TCols = 2,
                TRowH = new List<double> { 45, 45 }, TColW = new List<double> { 100, 100 } };
            page.Shapes.AddRange(new[] { rect0, t1, rect1, t2 });

            var t1Cells = new List<TextElement>();
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < 2; c++)
                {
                    var cell = new TextElement { TableId = t1.Id, TableRow = r, TableCol = c, Rtf = TableOps.PlainTextToRtf($"T1_{r}{c}") };
                    t1Cells.Add(cell);
                    page.Texts.Add(cell);
                }
            // Free box lying geometrically inside T1's bounds and between T1 and T2 in Texts z-order
            var freeMid = new TextElement { X = 120, Y = 115, Width = 80, Rtf = TableOps.PlainTextToRtf("FreeMidInsideT1") };
            page.Texts.Add(freeMid);

            var t2Cells = new List<TextElement>();
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < 2; c++)
                {
                    var cell = new TextElement { TableId = t2.Id, TableRow = r, TableCol = c, Rtf = TableOps.PlainTextToRtf($"T2_{r}{c}") };
                    t2Cells.Add(cell);
                    page.Texts.Add(cell);
                }
            var freeTop = new TextElement { X = 50, Y = 300, Width = 120, Rtf = TableOps.PlainTextToRtf("FreeTop") };
            page.Texts.Add(freeTop);
            string snap0 = PageSnap(page);
            var undo = new UndoRedoManager();

            // Case 1: Lasso selects T1 + subset of T1's cells (t1Cells[0], t1Cells[1]) + freeTop (NOT T2, NOT freeMid)
            var act1 = new RemoveMixedAction(new List<PenStroke>(), new List<ShapeElement> { t1 },
                new List<TextElement> { t1Cells[0], t1Cells[1], freeTop });
            undo.Push(act1, page);
            bool c1Del = !page.Shapes.Contains(t1) && page.Shapes.Contains(t2) &&
                         t1Cells.All(c => !page.Texts.Contains(c)) && !page.Texts.Contains(freeTop) &&
                         page.Texts.Contains(freeMid) && t2Cells.All(c => page.Texts.Contains(c));
            undo.Undo(page);
            bool c1U1 = PageSnap(page) == snap0;
            undo.Redo(page);
            bool c1R1 = !page.Shapes.Contains(t1) && page.Texts.Count == 5;
            undo.Undo(page);
            bool c1U2 = PageSnap(page) == snap0;

            // Case 2: Lasso selects BOTH tables T1 and T2 + subset t1Cells[0] (freeMid and freeTop stay)
            var act2 = new RemoveMixedAction(new List<PenStroke>(), new List<ShapeElement> { t1, t2 },
                new List<TextElement> { t1Cells[0] });
            undo.Push(act2, page);
            bool c2Del = page.Shapes.SequenceEqual(new[] { rect0, rect1 }) &&
                         page.Texts.SequenceEqual(new[] { freeMid, freeTop });
            undo.Undo(page);
            bool c2U1 = PageSnap(page) == snap0;
            undo.Redo(page);
            bool c2R1 = page.Texts.SequenceEqual(new[] { freeMid, freeTop });
            undo.Undo(page);
            bool c2U2 = PageSnap(page) == snap0;

            // Case 3: Layer delete with TWO tables on layer2 (interleaved with base-layer freeMid & freeTop)
            var layer2 = PageLayers.Add(page, "TwoTables");
            t1.LayerKey = layer2.Key;
            t2.LayerKey = layer2.Key;
            foreach (var c in t1Cells) c.LayerKey = layer2.Key;
            foreach (var c in t2Cells) c.LayerKey = layer2.Key;
            t2Cells[3].LayerKey = PageLayers.BaseKey; // drifted cell key
            string snapLayer = PageSnap(page);
            undo.Push(new RemoveLayerAction(layer2.Key, LayerRemoval.DeleteContent), page);
            bool c3Del = page.Shapes.SequenceEqual(new[] { rect0, rect1 }) &&
                         page.Texts.SequenceEqual(new[] { freeMid, freeTop });
            undo.Undo(page);
            bool c3U1 = PageSnap(page) == snapLayer;

            Check("[12g] Review 141 z-order fix: lasso (one table + subset of cells + free box, and two tables) and two-table layer delete spare other tables/free boxes and restore exact page.Shapes & page.Texts z-order on Undo/Redo",
                c1Del && c1U1 && c1R1 && c1U2 && c2Del && c2U1 && c2R1 && c2U2 && c3Del && c3U1,
                $"c1=({c1Del},{c1U1},{c1R1},{c1U2}) c2=({c2Del},{c2U1},{c2R1},{c2U2}) c3=({c3Del},{c3U1})");
        }
    }

    private static void TestExportLinks()
    {
        // 13a. RtfRunParser parses all RichEdit / Quill HYPERLINK forms, keeping colour, bold/italic, and Unicode escapes
        string richLinkRtf =
            @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}" +
            @"{\colortbl ;\red20\green20\blue19;\red11\green87\blue208;}" +
            @"\pard\cf1\f0\fs32 See {\field{\*\fldinst{HYPERLINK ""https://example.com/x""}}{\fldrslt{\ul\cf2 link}}} and " +
            @"{\field{\*\fldinst HYPERLINK ""http://example.org/y""}{\fldrslt plain}} or " +
            @"{\field\fldedit{\*\fldinst{HYPERLINK ""mailto:notes@example.com"" \t ""_blank""}}{\fldrslt{mail \b me\b0}}}\par}";
        var parsedA = RtfRunParser.Parse(richLinkRtf, 16f, "Segoe UI");
        var runsA = parsedA.SelectMany(l => l).ToList();
        var linkRunsA = runsA.Where(r => r.Link != null).ToList();
        bool formsOk = parsedA.Count == 1 &&
            linkRunsA.Count == 4 &&
            linkRunsA[0].Text == "link" && linkRunsA[0].Link == "https://example.com/x" && linkRunsA[0].Colour == "#0B57D0" &&
            linkRunsA[1].Text == "plain" && linkRunsA[1].Link == "http://example.org/y" &&
            linkRunsA[2].Text == "mail " && linkRunsA[2].Link == "mailto:notes@example.com" && !linkRunsA[2].Bold &&
            linkRunsA[3].Text == "me" && linkRunsA[3].Link == "mailto:notes@example.com" && linkRunsA[3].Bold &&
            runsA.Where(r => r.Link == null).All(r => r.Text is "See " or " and " or " or ");

        // Unquoted URL, RTF Unicode/hex/backslash escapes inside \fldinst, multi-line \fldrslt, and non-HYPERLINK DATE field
        string escapedInstRtf =
            @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\f0\fs28 " +
            @"{\field{\*\fldinst{HYPERLINK https://example.com/unquoted}}{\fldrslt{unq}}} " +
            @"{\field{\*\fldinst{HYPERLINK ""https://tr.wikipedia.org/wiki/\u304?stanbul_(il)/caf\'e9\\a""}}{\fldrslt{wiki}}} " +
            @"{\field{\*\fldinst{DATE}}{\fldrslt{2026-12-23}}}\par}";
        var runsEsc = RtfRunParser.Parse(escapedInstRtf, 14f, "Segoe UI").SelectMany(l => l).ToList();
        var linkedEsc = runsEsc.Where(r => r.Link != null).ToList();
        bool escInstOk = linkedEsc.Count == 2 &&
            linkedEsc[0].Link == "https://example.com/unquoted" && linkedEsc[0].Text == "unq" &&
            linkedEsc[1].Link == "https://tr.wikipedia.org/wiki/İstanbul_(il)/café\\a" && linkedEsc[1].Text == "wiki" &&
            runsEsc.Any(r => r.Text.Contains("2026-12-23") && r.Link == null);

        Check("[13a] RtfRunParser extracts HYPERLINK URLs across RichEdit forms (braced, unbraced, \\fldedit/switches, unquoted, \\uN/\\'xx/\\\\ escapes) while ignoring non-HYPERLINK fields",
            formsOk && escInstOk,
            $"formsOk={formsOk}, escInstOk={escInstOk}, decoded={linkedEsc.LastOrDefault()?.Link}");

        // 13b. Unsafe schemes are dropped by RtfRunParser while preserving visible text
        string unsafeRtf =
            @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\f0\fs28 " +
            @"{\field{\*\fldinst{HYPERLINK ""javascript:alert(1)""}}{\fldrslt{badjs}}} " +
            @"{\field{\*\fldinst{HYPERLINK ""file:///C:/Windows/win.ini""}}{\fldrslt{badfile}}} " +
            @"{\field{\*\fldinst{HYPERLINK ""data:text/html,hi""}}{\fldrslt{baddata}}}\par}";
        var unsafeRuns = RtfRunParser.Parse(unsafeRtf, 14f, "Segoe UI").SelectMany(l => l).ToList();
        string unsafeRunText = string.Concat(unsafeRuns.Select(r => r.Text));
        Check("[13b] RtfRunParser drops javascript:, file:, and data: links to plain text",
            unsafeRuns.All(r => r.Link == null) && unsafeRunText == "badjs badfile baddata",
            $"links={unsafeRuns.Count(r => r.Link != null)}, text='{unsafeRunText}'");

        // 13c. RtfPlainText and TableOps.RtfToPlainText behave identically to before (no URL leakage)
        string plainRich = RtfPlainText.Extract(richLinkRtf);
        string oneLineRich = RtfPlainText.OneLine(richLinkRtf);
        string tablePlainRich = TableOps.RtfToPlainText(richLinkRtf);
        bool holdsNothingFalse = !RtfPlainText.HoldsNothing(richLinkRtf);
        Check("[13c] RtfPlainText (Extract, OneLine, HoldsNothing) and TableOps.RtfToPlainText keep plain text without leaking HYPERLINK URLs",
            plainRich == "See link and plain or mail me" &&
            oneLineRich == "See link and plain or mail me" &&
            tablePlainRich == "See link and plain or mail me" &&
            holdsNothingFalse,
            $"plain='{plainRich}'");

        // 13d. Table cells (header bold cell, body cell with two links + javascript:, wrapped 2-line cell, merged cell, and rotated cell)
        var (page, table, _) = BuildTablePage(2, 2);
        table.HeaderRow = true;
        var c00 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var c01 = page.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var c10 = page.Texts.Single(t => t.TableRow == 1 && t.TableCol == 0);
        var c11 = page.Texts.Single(t => t.TableRow == 1 && t.TableCol == 1);

        c00.Rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\f0\fs28 " +
                  @"{\field{\*\fldinst{HYPERLINK ""https://en.wikipedia.org/wiki/Caf\'e9_(disambiguation)""}}{\fldrslt{Header Cafe}}}\par}";
        c01.Rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\f0\fs28 " +
                  @"{\field{\*\fldinst{HYPERLINK ""https://example.com/merged-donor""}}{\fldrslt{Merged}}}\par}";
        c10.Rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\f0\fs28 " +
                  @"{\field{\*\fldinst{HYPERLINK ""https://cell.one/a""}}{\fldrslt{One}}} " +
                  @"{\field{\*\fldinst{HYPERLINK ""javascript:alert(1)""}}{\fldrslt{Blocked}}} " +
                  @"{\field{\*\fldinst{HYPERLINK ""mailto:cell@example.com""}}{\fldrslt{Two}}}\par}";
        c11.Rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\f0\fs28 " +
                  @"{\field{\*\fldinst{HYPERLINK ""https://cell.wrap/two-lines""}}{\fldrslt{Line A\par Line B}}}\par}";

        // Verify TableOps.ParseCellRuns preserves Link AND applies header bolding
        var headerLines = TableOps.ParseCellRuns(page, c00, 14f, "Segoe UI");
        bool headerBoldKeepsLink = headerLines.Count == 1 && headerLines[0].Count == 1 &&
            headerLines[0][0].Bold &&
            headerLines[0][0].Link == "https://en.wikipedia.org/wiki/Café_(disambiguation)";

        // Build PdfVectorPage from table cells (unrotated cells + one rotated cell)
        var vTexts = new List<PdfVectorText>();
        foreach (var cell in new[] { c00, c10, c11 })
        {
            var cellLines = TableOps.ParseCellRuns(page, cell, 14f, "Segoe UI");
            double by = cell.Y + 16;
            for (int li = 0; li < cellLines.Count; li++)
            {
                var line = cellLines[li];
                float sz = line.Count > 0 ? line.Max(r => r.Size) : 14f;
                by += li == 0 ? sz : sz * 1.35;
                if (line.Count == 0) continue;
                vTexts.Add(new PdfVectorText((float)(cell.X + 4), (float)by, sz, "#141413",
                    string.Concat(line.Select(r => r.Text)), line[0].Font, line,
                    cell.Rotation, cell.X + cell.Width / 2.0, cell.Y + 22.0));
            }
        }
        // Also add a rotated cell (25 degrees)
        var rotCellLines = TableOps.ParseCellRuns(page, c01, 14f, "Segoe UI");
        vTexts.Add(new PdfVectorText((float)(c01.X + 4), (float)(c01.Y + 30), 14f, "#141413",
            "Merged", "Segoe UI", rotCellLines[0], 25.0, c01.X + c01.Width / 2.0, c01.Y + 22.0));

        var tableVecPage = new PdfVectorPage(
            600, 320, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(), vTexts);
        byte[] tablePdf = PdfExporter.CreateVector(new[] { tableVecPage });
        string tablePdfStr = Encoding.Latin1.GetString(tablePdf);
        string tableSvg = HtmlSvgExporter.PageToSvg(tableVecPage);
        string tableHtml = HtmlSvgExporter.BuildHtml("Table Links", new[] { tableVecPage });

        // Expect 6 link annots: c00 (1) + c10 (2, javascript dropped) + c11 (2 lines) + rotated c01 (1 with /QuadPoints)
        int pdfLinkCount = Regex.Matches(tablePdfStr, @"/Subtype /Link\b").Count;
        int pdfQuadCount = Regex.Matches(tablePdfStr, @"/QuadPoints \[").Count;
        int svgAnchorCount = Regex.Matches(tableSvg, @"<a href=""[^""]+"" xlink:href=""[^""]+""").Count;
        bool pdfUrisOk =
            tablePdfStr.Contains(@"/URI (https://en.wikipedia.org/wiki/Caf%C3%A9_\(disambiguation\))", StringComparison.Ordinal) &&
            tablePdfStr.Contains(@"/URI (https://cell.one/a)", StringComparison.Ordinal) &&
            tablePdfStr.Contains(@"/URI (mailto:cell@example.com)", StringComparison.Ordinal) &&
            tablePdfStr.Contains(@"/URI (https://cell.wrap/two-lines)", StringComparison.Ordinal) &&
            tablePdfStr.Contains(@"/URI (https://example.com/merged-donor)", StringComparison.Ordinal) &&
            !tablePdfStr.Contains("javascript:", StringComparison.OrdinalIgnoreCase);
        bool svgHtmlTableOk =
            svgAnchorCount == 6 &&
            tableSvg.Contains("https://en.wikipedia.org/wiki/Café_(disambiguation)", StringComparison.Ordinal) &&
            tableHtml.Contains("mailto:cell@example.com", StringComparison.Ordinal) &&
            !tableSvg.Contains("javascript:", StringComparison.OrdinalIgnoreCase) &&
            !tableHtml.Contains("javascript:", StringComparison.OrdinalIgnoreCase);

        // Merge c00 + c01 and verify both links survive rich merge into ParseCellRuns
        var mergeUndo = new UndoRedoManager();
        bool mergedOk = TableOps.MergeCells(page, table, new[] { c00, c01 }, mergeUndo, "Segoe UI");
        var mergedCellRuns = TableOps.ParseCellRuns(page, c00, 14f, "Segoe UI").SelectMany(l => l).Where(r => r.Link != null).ToList();
        bool mergedLinksSurvive = mergedOk &&
            mergedCellRuns.Any(r => r.Link == "https://en.wikipedia.org/wiki/Café_(disambiguation)") &&
            mergedCellRuns.Any(r => r.Link == "https://example.com/merged-donor");

        Check("[13d] Table cells (header bold, multi-link + blocked javascript:, 2-line wrap, rotated cell, and merged cell) export exact links to PDF, SVG, and HTML",
            headerBoldKeepsLink && pdfLinkCount == 6 && pdfQuadCount == 1 && pdfUrisOk && svgHtmlTableOk && mergedLinksSurvive,
            $"hdr={headerBoldKeepsLink}, pdfLinks={pdfLinkCount}, quads={pdfQuadCount}, svgAnchors={svgAnchorCount}, merged={mergedLinksSurvive}");

        // 13e. Markdown export (RtfRunParser.ToMarkdown): [text](url), escaping, unsafe scheme stripped, non-link unchanged
        string plainBoxRtf = TableOps.PlainTextToRtf("Just plain notes\nSecond line", "Segoe UI");
        string mdPlain = RtfRunParser.ToMarkdown(plainBoxRtf);
        string mdRich = RtfRunParser.ToMarkdown(richLinkRtf);
        string mdUnsafe = RtfRunParser.ToMarkdown(unsafeRtf);
        string mdParens = RtfRunParser.ToMarkdown(
            @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}}\f0\fs28 " +
            @"See {\field{\*\fldinst{HYPERLINK ""https://tr.wikipedia.org/wiki/\u304?stanbul_(il)""}}{\fldrslt{[Istanbul]}}} now\par}");
        Check("[13e] RtfRunParser.ToMarkdown emits [text](url) with escaped parens/brackets, strips unsafe schemes, and matches RtfPlainText when no link exists",
            mdPlain == RtfPlainText.Extract(plainBoxRtf) &&
            mdRich == "See [link](https://example.com/x) and [plain](http://example.org/y) or [mail me](mailto:notes@example.com)" &&
            mdUnsafe == "badjs badfile baddata" &&
            !mdUnsafe.Contains("javascript:", StringComparison.OrdinalIgnoreCase) &&
            mdParens == "See [\\[Istanbul\\]](https://tr.wikipedia.org/wiki/İstanbul_%28il%29) now",
            $"mdRich='{mdRich}', mdParens='{mdParens}'");
    }


}
