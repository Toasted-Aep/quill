using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Quill.Models;
using Quill.Services;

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

        void FlushAndDisarm()
        {
            if (TextFlushPolicy.ShouldWriteBack(c00.Rtf, reached00, false, baseline00, liveRtf00))
                c00.Rtf = liveRtf00;
            if (TextFlushPolicy.ShouldWriteBack(c01.Rtf, reached01, false, baseline01, liveRtf01))
                c01.Rtf = liveRtf01;
            reached00 = false;
            reached01 = false;
            baseline00 = null;
            baseline01 = null;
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
        undo2.Redo(page2);
        string mAAfterRedo = TableOps.RtfToPlainText(mA.Rtf);
        Check("[2g] Undo after typing in merged cell keeps typed words in first cell ('Alpha Gamma') and restores B1 ('Beta'); Redo preserves 'Gamma'",
            mAAfterUndo == "Alpha Gamma" && mBAfterUndo == "Beta" && mAAfterRedo == "Alpha Beta Gamma",
            $"undoA='{mAAfterUndo}', undoB='{mBAfterUndo}', redoA='{mAAfterRedo}'");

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
            afterRedoWithDelta.Contains("Alpha") && afterRedoWithDelta.Contains("Beta") && afterRedoWithDelta.Contains("Delta") &&
            afterSecondUndo.Contains("Alpha") && afterSecondUndo.Contains("Delta") && TableOps.RtfToPlainText(mB.Rtf) == "Beta",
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
        bool split = TableOps.SplitCell(page, table, new[] { topLeft }, undo, () => splitFlushCount++);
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
        bool toggledOn = TableOps.ToggleHeaderRow(page, table, undo, () => flushedBeforeToggle = true);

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

        bool mergeWired = inkSurface.Contains("TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts)");
        bool splitWired = inkSurface.Contains("TableOps.SplitCell(_page, table, selected, UndoManager, FlushAndDisarmTexts)");
        bool headerWired = inkSurface.Contains("TableOps.ToggleHeaderRow(_page, table, UndoManager, FlushAndDisarmTexts)");
        bool headerDisplayOnlyFontWeight = inkSurface.Contains("box.FontWeight = isHeaderCell ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;") &&
                                           !inkSurface.Contains("StampHeaderBold");
        bool headerExportWired = inkSurface.Contains("TableOps.ParseCellRuns(_page, t, 16f, \"Lora\")");
        bool undoGatedOnTableOps = inkSurface.Contains("if (TableOps.ShouldDisarmBeforeUndoRedo(act)) FlushAndDisarmTexts();\n        else FlushTexts();") ||
                                   inkSurface.Contains("if (TableOps.ShouldDisarmBeforeUndoRedo(act)) FlushAndDisarmTexts();\r\n        else FlushTexts();");
        bool selCellsDelegated = inkSurface.Contains("return TableOps.ResolveSelectedTableCells(table, _selTexts, activeText);");
        bool focusClearDelegated = inkSurface.Contains("TableOps.ClearStaleTextSelectionOnFocus(_selTexts, t);");
        bool rowColSelectDelegated = inkSurface.Contains("TableOps.SelectTableRowCells(_page, table, row, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });") &&
                                     inkSurface.Contains("TableOps.SelectTableColumnCells(_page, table, col, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });");
        bool healIdsWired = inkSurface.Contains("TableOps.HealDuplicateTextIds(page);") &&
                            inkSurface.Contains("TableOps.HealDuplicateTextIds(_page);");

        Check("[5a] InkSurface delegates table merge/split/header, display-only FontWeight, Undo/Redo disarm gate, cell selection, focus selection clear, and ID healing to TableOps",
            mergeWired && splitWired && headerWired && headerDisplayOnlyFontWeight && headerExportWired &&
            undoGatedOnTableOps && selCellsDelegated && focusClearDelegated && rowColSelectDelegated && healIdsWired,
            $"merge={mergeWired}, split={splitWired}, header={headerWired}, fontWeight={headerDisplayOnlyFontWeight}, undoGate={undoGatedOnTableOps}, selCells={selCellsDelegated}, focusClear={focusClearDelegated}, rowCol={rowColSelectDelegated}, heal={healIdsWired}");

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

        Check("[5b] TableOps wiring helpers enforce disarm-only-on-table-actions, table-scoped selection resolution, focus _selTexts clearing, row/col selection, and duplicate ID healing",
            disarmHeader && !disarmColor &&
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
        bool noopMerge1 = TableOps.MergeCells(page, table, new[] { c00 }, undo, "Lora", () => noopFlushCount++);
        bool noopSplit1 = TableOps.SplitCell(page, table, new[] { c00 }, undo, () => noopFlushCount++);
        bool noopSplit2 = TableOps.SplitCell(page, table, new[] { c00, c01 }, undo, () => noopFlushCount++);
        Check("[6e] No-op MergeCells (<2 cells) and no-op SplitCell (1x1 or >1 cells) do not disarm live text boxes",
            !noopMerge1 && !noopSplit1 && !noopSplit2 && noopFlushCount == 0,
            $"noopFlushCount={noopFlushCount}");

        // [6f] Rectangular closure in MergeCells: merging a 1x2 cell (0,0)+(1,0) with (0,1) also absorbs (1,1):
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
        bool rectMerged = TableOps.MergeCells(pageRect, tableRect, new[] { r00, r01 }, undoRect, "Lora");
        bool rectClean = rectMerged && pageRect.Texts.Count == 1 && pageRect.Texts[0] == r00 &&
                         r00.CellColSpan == 2 && r00.CellRowSpan == 2 &&
                         TableOps.RtfToPlainText(r00.Rtf) == "A C B D";
        undoRect.Undo(pageRect);
        bool rectUndoClean = pageRect.Texts.Count == 3 && pageRect.Texts.Contains(r01) && pageRect.Texts.Contains(r11) &&
                             r00.CellColSpan == 1 && r00.CellRowSpan == 2 &&
                             TableOps.RtfToPlainText(r00.Rtf) == "A C";
        Check("[6f] MergeCells closes bounding rectangle over covered cells (no orphan overlapping cell) and Undo restores them",
            rectClean && rectUndoClean,
            $"rectClean={rectClean}, rectUndoClean={rectUndoClean}, countAfterMerge={pageRect.Texts.Count}");

        // [6g] Downward expansion in bounding rectangle closure (r1 > maxRow):
        // In a 3x3 table, wideRow2 (row=2, col=0, colSpan=3) is placed first in page.Texts,
        // and tallRow1 (row=1, col=1, rowSpan=2) is placed after it. Merging initial {(0,0), (0,1), (1,0)}
        // starts with minRow=0, maxRow=1, minCol=0, maxCol=1. Pass 1 skips wideRow2 (r0=2 > maxRow=1),
        // then hits tallRow1 which expands maxRow from 1 to 2 via (r1 > maxRow) ONLY. Pass 2 then
        // visits wideRow2 and expands maxCol from 1 to 2 (3x3 full merge). Kills K5.
        var (pageDown, tableDown, _) = BuildTablePage(3, 3);
        var undoDown = new UndoRedoManager();
        var d00 = pageDown.Texts.Single(t => t.TableRow == 0 && t.TableCol == 0);
        var d01 = pageDown.Texts.Single(t => t.TableRow == 0 && t.TableCol == 1);
        var d10 = pageDown.Texts.Single(t => t.TableRow == 1 && t.TableCol == 0);
        var d11 = pageDown.Texts.Single(t => t.TableRow == 1 && t.TableCol == 1);
        var d21 = pageDown.Texts.Single(t => t.TableRow == 2 && t.TableCol == 1);
        var d20 = pageDown.Texts.Single(t => t.TableRow == 2 && t.TableCol == 0);
        var d22 = pageDown.Texts.Single(t => t.TableRow == 2 && t.TableCol == 2);
        // Make d20 span columns 0..2 on row 2, and place it first in page.Texts:
        d20.CellColSpan = 3;
        pageDown.Texts.Remove(d21);
        pageDown.Texts.Remove(d22);
        pageDown.Texts.Remove(d20);
        pageDown.Texts.Insert(0, d20);
        // Make d11 span rows 1..2 on col 1:
        d11.CellRowSpan = 2;
        bool downMerged = TableOps.MergeCells(pageDown, tableDown, new[] { d00, d01, d10 }, undoDown, "Lora");
        Check("[6g] MergeCells downward bounding-rectangle expansion (r1 > maxRow) triggers second pass to absorb row-2 wide cell",
            downMerged && pageDown.Texts.Count == 1 && pageDown.Texts[0] == d00 &&
            d00.CellColSpan == 3 && d00.CellRowSpan == 3,
            $"count={pageDown.Texts.Count}, span={d00.CellColSpan}x{d00.CellRowSpan}");
    }
}
