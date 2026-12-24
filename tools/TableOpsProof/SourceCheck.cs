using System.Text;
using System.Text.RegularExpressions;

namespace TableOpsSourceCheck;

/// <summary>Exact, method-scoped checks of how InkSurface.cs is wired to TableOps. Linked into both
/// table-ops harnesses so they cannot drift apart.</summary>
internal static class SourceCheck
{
    private static readonly (string Id, string Method, string[] Expect, (string Call, int Count)[] Calls)[] Wiring =
    {
            ("merge", "public void TableMergeSelectedCells(ShapeElement table)", new[] {
                "var selected = GetSelectedTableCells(table); if (!TableOps.MergeCells(_page, table, selected, UndoManager, PendingFontFamily, FlushAndDisarmTexts)) return;" },
                new[] { ("TableOps.MergeCells(", 1) }),
            ("split", "public void TableSplitSelectedCell(ShapeElement table)", new[] {
                "var selected = GetSelectedTableCells(table); if (!TableOps.SplitCell(_page, table, selected, UndoManager, FlushAndDisarmTexts)) return;" },
                new[] { ("TableOps.SplitCell(", 1) }),
            ("header", "public void TableToggleHeaderRow(ShapeElement table)", new[] {
                "if (!TableOps.ToggleHeaderRow(_page, table, UndoManager, FlushAndDisarmTexts)) return;" },
                new[] { ("TableOps.ToggleHeaderRow(", 1) }),
            ("fill", "public void TableSetSelectedCellsFill(ShapeElement table, string? fillHex)", new[] {
                "if (_page == null) return; var page = _page; if (!TableOps.SetSelectedCellsFill(() => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)), () => GetSelectedTableCells(table), fillHex, a => PushAction(a, page))) return;" },
                new[] { ("TableOps.SetSelectedCellsFill(", 1), ("FlushTextsGuarded(stopOnFail: true)", 1) }),
            ("border", "public void TableSetSelectedCellsBorder(ShapeElement table, string? borderHex, float? borderWidth)", new[] {
                "if (_page == null) return; var page = _page; if (!TableOps.SetSelectedCellsBorder(() => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)), () => GetSelectedTableCells(table), borderHex, borderWidth, a => PushAction(a, page))) return;" },
                new[] { ("TableOps.SetSelectedCellsBorder(", 1), ("FlushTextsGuarded(stopOnFail: true)", 1) }),
            ("undo", "public void Undo()", new[] {
                "var act = UndoManager.PeekUndo; bool touchesText = act?.TouchesText ?? true; if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return; _afterUndoFlush?.Invoke(); bool restoredPastedBox = RestorePastedBoxBeforeUndo(act); UndoManager.Undo(_page);" },
                new[] { ("TableOps.FlushBeforeUndoRedo(", 1), ("FlushTextsGuarded(stopOnFail: true)", 1), ("UndoManager.Undo(", 1) }),
            ("redo", "public void Redo()", new[] {
                "var act = UndoManager.PeekRedo; bool touchesText = act?.TouchesText ?? true; if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return; UndoManager.Redo(_page);" },
                new[] { ("TableOps.FlushBeforeUndoRedo(", 1), ("FlushTextsGuarded(stopOnFail: true)", 1), ("UndoManager.Redo(", 1) }),
            ("disarm", "private bool FlushAndDisarmTexts()", new[] {
                "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(releasing: true, stopOnFail: true))) return false; _textLayer.Children.Clear(); _textUi.Clear(); _textReached.Clear(); _textTouched.Clear(); _trimRefused.Clear(); _textStoredBeforeEdit.Clear(); ActiveTextBox = null; LastTextBox = null; return true;" },
                new[] { ("FlushTextsGuarded(", 1), ("_textUi.Clear(", 1) }),
            ("selcells", "public List<TextElement> GetSelectedTableCells(ShapeElement table)", new[] {
                "return TableOps.ResolveSelectedTableCells(table, _selTexts, activeText);" },
                new[] { ("TableOps.ResolveSelectedTableCells(", 1) }),
            ("textui", "private void BuildTextUi(TextElement t)", new[] {
                "bool isHeaderCell = TableOps.IsHeaderCell(_page, t); if (t.TextColor is { Length: > 0 }) StampTextColour(box, boxInk); box.FontWeight = isHeaderCell ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;",
                "TableOps.ClearStaleTextSelectionOnFocus(_selTexts, t);" },
                new[] { ("TableOps.IsHeaderCell(", 1), ("TableOps.ClearStaleTextSelectionOnFocus(", 1) }),
            ("draw", "private void DrawTextElement(CanvasDrawingSession ds, TextElement t)", new[] {
                "FontWeight = TableOps.IsHeaderCell(_page, t) ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal, WordWrapping = CanvasWordWrapping.Wrap",
                "var runLines = TableOps.ParseCellRuns(_page, t, size, font);" },
                new[] { ("TableOps.IsHeaderCell(", 1), ("TableOps.ParseCellRuns(", 1) }),
            ("thumb", "public static byte[]? RenderPageThumbnail(", new[] {
                "FontSize = 16f, FontWeight = TableOps.IsHeaderCell(page, t) ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal }, (float)Math.Max(24, t.Width), 4000);" },
                new[] { ("TableOps.IsHeaderCell(", 1) }),
            ("vector", "public async Task<PdfVectorPage?> BuildVectorPageAsync(double marginPx)", new[] {
                "var logical = TableOps.ParseCellRuns(_page, t, 16f, \"Lora\");" },
                new[] { ("TableOps.ParseCellRuns(", 1) }),
            ("rebuild", "private void RebuildTextLayer(bool notifyFlushOutcome, bool forceTeardown)", new[] {
                "if (_page == null) return; TableOps.HealDuplicateTextIds(_page);" },
                new[] { ("TableOps.HealDuplicateTextIds(", 1) }),
            ("load", "public void LoadPage(NotePage page)", new[] {
                "try { TableOps.HealDuplicateTextIds(page);" },
                new[] { ("TableOps.HealDuplicateTextIds(", 1) }),
            ("selrow", "public void SelectTableRow(ShapeElement table, int row)", new[] {
                "TableOps.SelectTableRowCells(_page, table, row, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });" },
                new[] { ("TableOps.SelectTableRowCells(", 1) }),
            ("selcol", "public void SelectTableColumn(ShapeElement table, int col)", new[] {
                "TableOps.SelectTableColumnCells(_page, table, col, _selTexts, () => { ActiveTextBox = null; ActiveTextChanged?.Invoke(null); });" },
                new[] { ("TableOps.SelectTableColumnCells(", 1) }),
            ("delrow", "public void TableDeleteRow(ShapeElement table, int row)", new[] {
                "if (_page == null || table.Kind != ShapeKind.Table || table.Locked || table.TRows <= 1) return; if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;" },
                new[] { ("FlushTextsGuarded(", 1) }),
            ("delcol", "public void TableDeleteColumn(ShapeElement table, int col)", new[] {
                "if (_page == null || table.Kind != ShapeKind.Table || table.Locked || table.TCols <= 1) return; if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;" },
                new[] { ("FlushTextsGuarded(", 1) }),
            ("delsel", "public bool DeleteSelection()", new[] {
                "if (_page == null || AnyLocked) return false;",
                "PushAction(TableOps.BuildDeleteOrClearSelectionAction(strokes, shapes, texts), _page);" },
                new[] { ("TableOps.BuildDeleteOrClearSelectionAction(", 1) }),
            ("move", "private void BeginSelectionMove(Vector2 pos)", new[] {
                "if (AnyLocked) return;" },
                Array.Empty<(string, int)>()),
            ("scale", "private bool TryBeginSelectionScale(Vector2 pos, float tol)", new[] {
                "if (!HasMultiSelection || _selBounds.IsEmpty || AnyLocked) return false;" },
                Array.Empty<(string, int)>()),
        };

    public static List<string> InkSurfacePropertyPins(string inkSurface)
    {
        var fails = new List<string>();
        string norm = Regex.Replace(inkSurface, @"\s+", " ");
        const string anyLockedPin = "private bool AnyLocked => _selected.Any(s => s.Locked) || _selShapes.Any(s => s.Locked) || _selTexts.Any(t => LayerPick.IsTextLocked(_page, t)) || (_activeShape?.Locked ?? false);";
        if (CountOccurrences(norm, anyLockedPin) != 1)
            fails.Add("anyLocked:pin-missing");
        string? eraseBody = MethodBodyNormalised(inkSurface, "private void EraseAt(Vector2 from, Vector2 to)", out string? err);
        if (eraseBody == null)
            fails.Add("eraseAt:" + (err ?? "not-found"));
        else if (CountOccurrences(eraseBody, "if (LayerPick.SparedByEraser(sh)) continue; if (sh.Kind == ShapeKind.Image) continue;") != 1)
            fails.Add("eraseAt:spared-pin-missing");
        return fails;
    }

    public static List<string> MainWindowPadlockFailures(string mainWindow)
    {
        var fails = new List<string>();
        string? body = MethodBodyNormalised(mainWindow, "private void ShowCanvasContextMenu(Point pos)", out string? err);
        if (body == null) { fails.Add("menu:" + (err ?? "not-found")); return fails; }
        var expect = new[]
        {
            "string? lockedTip = table.Locked ? \"The selection is locked\" : null;",
            "AddItem(\"Delete this row\", () => Surface.TableDeleteRow(table, cr), !table.Locked && table.TRows > 1, lockedTip);",
            "AddItem(\"Delete this column\", () => Surface.TableDeleteColumn(table, cc), !table.Locked && table.TCols > 1, lockedTip);",
            "AddItem(\"Merge selected cells\", () => Surface.TableMergeSelectedCells(table), !table.Locked && TableOps.IsRectangularCellSelection(_curPage, table, selectedCells), lockedTip);",
            "del.Click += (_, _) => { if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem(\"The selection is locked\"); return; } };",
        };
        foreach (var e in expect)
        {
            int n = CountOccurrences(body, e);
            if (n != 1) fails.Add($"menu:{n}x:{e[..Math.Min(30, e.Length)]}");
        }

        void CheckMethod(string tag, string sig, params string[] pins)
        {
            string? m = MethodBodyNormalised(mainWindow, sig, out string? e2);
            if (m == null) { fails.Add($"{tag}:{e2 ?? "not-found"}"); return; }
            foreach (var p in pins)
                if (CountOccurrences(m, p) != 1) fails.Add($"{tag}:{CountOccurrences(m, p)}x:{p[..Math.Min(30, p.Length)]}");
        }

        CheckMethod("cutAccel", "private async void CutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
            "if (!Surface.CopySelection()) return;",
            "var cut = await ClipboardFlow.CutAsync(PushSelectionToClipboardAsync, () => cutToken == InkSurface.CanvasClipboardToken, () => Surface.DeleteCutTarget(cutTarget));",
            "else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);");
        CheckMethod("ctxCut", "private async void ContextCut()",
            "if (!Surface.CopySelection()) return;",
            "var cut = await ClipboardFlow.CutAsync(PushSelectionToClipboardAsync, () => cutToken == InkSurface.CanvasClipboardToken, () => Surface.DeleteCutTarget(cutTarget));",
            "else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);");
        CheckMethod("delAccel", "private void DeleteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
            "if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem(\"The selection is locked\"); args.Handled = true; return; }");
        CheckMethod("convert", "private async Task ConvertSelectionAsync(bool math)",
            "if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem(\"The selection is locked\"); return; }");
        string mwNorm = Regex.Replace(mainWindow, @"\s+", " ");
        const string chromeDelPin = "Delete = () => { if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem(\"The selection is locked\"); return; } },";
        if (CountOccurrences(mwNorm, chromeDelPin) != 1)
            fails.Add("chromeDel:pin-missing");

        return fails;
    }

    public static List<string> ObjectsWindowTableFailures(string objectsWindow, string chromeBars, string mainWindow)
    {
        var fails = new List<string>();

        string owNorm = Regex.Replace(objectsWindow, @"\s+", " ");
        int axesIdx = owNorm.IndexOf("new(\"axes\", \"Axes & Charts\",", StringComparison.Ordinal);
        int tablesIdx = owNorm.IndexOf("new(\"tables\", \"Tables\",", StringComparison.Ordinal);
        if (axesIdx < 0 || tablesIdx < 0 || tablesIdx <= axesIdx)
            fails.Add("objects:tables-pack-order");
        if (CountOccurrences(owNorm, "new Obj(\"Table\", null, false, SpecialTile.Table)") != 1)
            fails.Add("objects:table-item-missing");
        if (owNorm.Contains("FontIcon", StringComparison.Ordinal))
            fails.Add("objects:fonticon-disallowed");

        string? tileBody = MethodBodyNormalised(objectsWindow, "private FrameworkElement ObjectTile(Obj o, Color band)", out string? tileErr);
        if (tileBody == null)
        {
            fails.Add("objectTile:" + (tileErr ?? "not-found"));
        }
        else
        {
            const string tapPin = "if (o.Kind is { } kind) { if (_h.InsertShape(kind, o.Regular)) _h.Status($\"{o.Name} placed — drag it to move, drag a corner to resize.\"); } else if (o.Special == SpecialTile.Table) { Hide(); _h.InsertTable(); }";
            int n = CountOccurrences(tileBody, tapPin);
            if (n != 1) fails.Add($"objectTile:tap-pin:{n}x");
            else if (HasEnclosingConditional(tileBody, tileBody.IndexOf(tapPin, StringComparison.Ordinal)))
                fails.Add("objectTile:tap-enclosed-in-conditional");
        }

        string? previewBody = MethodBodyNormalised(objectsWindow, "private static FrameworkElement? Preview(Obj o, PenPreset? pen)", out string? prevErr);
        if (previewBody == null)
        {
            fails.Add("preview:" + (prevErr ?? "not-found"));
        }
        else
        {
            const string prevPin = "if (o.Special == SpecialTile.Table) { shape = new Path { Data = Icons.Geo(\"M3.5 8 H36.5 V32 H3.5 Z M14.5 8 V32 M25.5 8 V32 M3.5 16 H36.5 M3.5 24 H36.5\"), Width = s, Height = s, Stretch = Stretch.None, }; }";
            if (CountOccurrences(previewBody, prevPin) != 1)
                fails.Add("preview:table-grid-pin-missing");
        }

        string cbNorm = Regex.Replace(chromeBars, @"\s+", " ");
        int objAttachIdx = cbNorm.IndexOf("ObjectsWindow.Attach(_host, new ObjectsWindow.Host", StringComparison.Ordinal);
        if (objAttachIdx < 0)
            fails.Add("chromeBars:attach-not-found");
        else if (CountOccurrences(cbNorm, "InsertTable = _h.InsertTable,") != 1)
            fails.Add("chromeBars:insertTable-pin-missing");

        string? attachBody = MethodBodyNormalised(mainWindow, "private void AttachChrome()", out string? attachErr);
        if (attachBody == null)
            fails.Add("attachChrome:" + (attachErr ?? "not-found"));
        else if (CountOccurrences(attachBody, "InsertTable = () => _ = InsertTableAsync(),") != 1)
            fails.Add("attachChrome:insertTable-pin-missing");

        string? clickBody = MethodBodyNormalised(mainWindow, "private async void InsertTable_Click(object sender, RoutedEventArgs e)", out string? clickErr);
        if (clickBody == null)
            fails.Add("insertTableClick:" + (clickErr ?? "not-found"));
        else if (!clickBody.Contains("await InsertTableAsync();", StringComparison.Ordinal) || clickBody.Contains("Surface.InsertTable(", StringComparison.Ordinal))
            fails.Add("insertTableClick:must-delegate-to-InsertTableAsync");

        string? asyncBody = MethodBodyNormalised(mainWindow, "private async Task InsertTableAsync()", out string? asyncErr);
        if (asyncBody == null)
        {
            fails.Add("insertTableAsync:" + (asyncErr ?? "not-found"));
        }
        else
        {
            if (CountOccurrences(asyncBody, "if (!Surface.CanCreateOnActiveLayer()) return;") != 1)
                fails.Add("insertTableAsync:layer-gate-missing");
            if (CountOccurrences(asyncBody, "if (!Surface.InsertTable(r, c, Math.Max(120, fs * 11), TableOps.NewRowHeight(fs))) return;") != 1)
                fails.Add("insertTableAsync:insert-call-missing");
            if (CountOccurrences(asyncBody, "SelectTool(\"Text\");") != 1)
                fails.Add("insertTableAsync:select-text-missing");
        }

        string mwNoComments = Regex.Replace(mainWindow, @"//[^\r\n]*", "");
        if (CountOccurrences(mwNoComments, "Surface.InsertTable(") != 1)
            fails.Add("mainWindow:duplicate-InsertTable-call");

        return fails;
    }

    public static List<string> ObjectsWindowEquationFailures(string objectsWindow, string chromeBars, string mainWindow)
    {
        var fails = new List<string>();

        string owNorm = Regex.Replace(objectsWindow, @"\s+", " ");
        int tablesIdx = owNorm.IndexOf("new(\"tables\", \"Tables\",", StringComparison.Ordinal);
        int equationsIdx = owNorm.IndexOf("new(\"equations\", \"Equations\",", StringComparison.Ordinal);
        if (tablesIdx < 0 || equationsIdx < 0 || equationsIdx <= tablesIdx)
            fails.Add("objects:equations-pack-order");
        else
        {
            int itemsIdx = owNorm.IndexOf("new Obj(\"Equation\", null, false, SpecialTile.Equation)", equationsIdx, StringComparison.Ordinal);
            if (itemsIdx < 0 || !owNorm[equationsIdx..itemsIdx].Contains("maths", StringComparison.OrdinalIgnoreCase))
                fails.Add("objects:equations-desc-maths-missing");
        }
        if (CountOccurrences(owNorm, "new Obj(\"Equation\", null, false, SpecialTile.Equation)") != 1)
            fails.Add("objects:equation-item-missing");
        if (owNorm.Contains("FontIcon", StringComparison.Ordinal))
            fails.Add("objects:fonticon-disallowed");
        if (CountOccurrences(owNorm, "public required Action InsertEquation { get; init; }") != 1)
            fails.Add("objects:host-insertEquation-missing");

        string? tileBody = MethodBodyNormalised(objectsWindow, "private FrameworkElement ObjectTile(Obj o, Color band)", out string? tileErr);
        if (tileBody == null)
        {
            fails.Add("objectTile:" + (tileErr ?? "not-found"));
        }
        else
        {
            const string tapPin = "else if (o.Special == SpecialTile.Equation) { Hide(); _h.InsertEquation(); }";
            int n = CountOccurrences(tileBody, tapPin);
            if (n != 1) fails.Add($"objectTile:equation-tap-pin:{n}x");
            else if (HasEnclosingConditional(tileBody, tileBody.IndexOf(tapPin, StringComparison.Ordinal)))
                fails.Add("objectTile:equation-tap-enclosed-in-conditional");
        }

        string? previewBody = MethodBodyNormalised(objectsWindow, "private static FrameworkElement? Preview(Obj o, PenPreset? pen)", out string? prevErr);
        if (previewBody == null)
        {
            fails.Add("preview:" + (prevErr ?? "not-found"));
        }
        else
        {
            const string prevPin = "else if (o.Special == SpecialTile.Equation) { shape = new Path { Data = Icons.Geo(\"M4 22 L8 22 L13 32 L20 9 L36 9 M23 17 L33 27 M33 17 L23 27\"), Width = s, Height = s, Stretch = Stretch.None, }; }";
            if (CountOccurrences(previewBody, prevPin) != 1)
                fails.Add("preview:equation-path-pin-missing");
            if (CountOccurrences(previewBody, "PreviewInk(pen)") != 1 || CountOccurrences(previewBody, "shape.Stroke = ink;") != 1)
                fails.Add("preview:equation-pen-stroke-missing");
        }

        string cbNorm = Regex.Replace(chromeBars, @"\s+", " ");
        if (CountOccurrences(cbNorm, "public required Action InsertEquation { get; init; }") != 1)
            fails.Add("chromeBars:host-insertEquation-missing");
        int objAttachIdx = cbNorm.IndexOf("ObjectsWindow.Attach(_host, new ObjectsWindow.Host", StringComparison.Ordinal);
        if (objAttachIdx < 0)
            fails.Add("chromeBars:attach-not-found");
        else if (CountOccurrences(cbNorm, "InsertEquation = _h.InsertEquation,") != 1)
            fails.Add("chromeBars:insertEquation-pin-missing");

        string? attachBody = MethodBodyNormalised(mainWindow, "private void AttachChrome()", out string? attachErr);
        if (attachBody == null)
            fails.Add("attachChrome:" + (attachErr ?? "not-found"));
        else if (CountOccurrences(attachBody, "InsertEquation = () => _ = InsertEquationAsync(),") != 1)
            fails.Add("attachChrome:insertEquation-pin-missing");

        string? clickBody = MethodBodyNormalised(mainWindow, "private async void InsertEquation_Click(object sender, RoutedEventArgs e)", out string? clickErr);
        if (clickBody == null)
            fails.Add("insertEquationClick:" + (clickErr ?? "not-found"));
        else if (!clickBody.Contains("await InsertEquationAsync();", StringComparison.Ordinal) || clickBody.Contains("InsertOrEditEquationAsync(", StringComparison.Ordinal))
            fails.Add("insertEquationClick:must-delegate-to-InsertEquationAsync");

        string? asyncBody = MethodBodyNormalised(mainWindow, "private async Task InsertEquationAsync()", out string? asyncErr);
        if (asyncBody == null)
            fails.Add("insertEquationAsync:" + (asyncErr ?? "not-found"));
        else if (CountOccurrences(asyncBody, "await InsertOrEditEquationAsync(null);") != 1)
            fails.Add("insertEquationAsync:insert-call-missing");

        string mwNoComments = Regex.Replace(mainWindow, @"//[^\r\n]*", "");
        if (CountOccurrences(mwNoComments, "InsertOrEditEquationAsync(null)") != 1)
            fails.Add("mainWindow:duplicate-InsertOrEditEquation-null-call");

        return fails;
    }

    public static List<string> Round6WiringFailures(string inkSurface, string mainWindow, string selectionChrome)
    {
        var fails = new List<string>();
        void Pin(string src, string tag, string sig, params string[] needles)
        {
            string? body = MethodBodyNormalised(src, sig, out string? err);
            if (body == null) { fails.Add($"{tag}:{err ?? "not-found"}"); return; }
            foreach (var needle in needles)
                if (CountOccurrences(body, needle) != 1)
                    fails.Add($"{tag}:{CountOccurrences(body, needle)}x:{needle[..Math.Min(40, needle.Length)]}");
        }

        // Finding 1: no fixed row height floors
        Pin(inkSurface, "r6-reflow", "public void ReflowTableCellsInPlace(ShapeElement table)",
            "ui.Box.MaxHeight = TableOps.CellBoxHeight(heightSum);",
            "ui.Box.MinHeight = TableOps.CellBoxHeight(heightSum);");
        Pin(inkSurface, "r6-insertRow", "public void TableInsertRow(ShapeElement table, int at)",
            "double newH = TableOps.NewRowHeight(PendingFontSize);");
        Pin(inkSurface, "r6-dbltap", "private void OnCanvasDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)",
            "double minRowH = TableRowMinHeight(shape, targetRow);",
            "double newRowH = TableOps.ClampRowHeight(minRowH, minRowH);");
        Pin(inkSurface, "r6-move", "private void OnPointerMoved(object sender, PointerRoutedEventArgs e)",
            "tdrag.TRowH[_tableDivRow - 1] = TableOps.ClampRowHeight(pos.Y - tdrag.Y - before, _tableDivRowMinH);");

        // Finding 2: multi-cell selection + right-click table menu
        Pin(mainWindow, "r6-ctxmenu", "private void ShowCanvasContextMenu(Point pos)",
            "if (Surface.TableForContextMenu(world) is { } table)");
        Pin(inkSurface, "r6-syncHit", "private void SyncTextLayerHitTest()",
            "_textLayer.IsHitTestVisible = Tool == ToolType.Text && !HasMultiCellSelection;");
        Pin(inkSurface, "r6-press", "private void OnPointerPressed(object sender, PointerRoutedEventArgs e)",
            "if (TryBeginTableCellSelection(pos, tol, e.KeyModifiers)) break;");
        string pressBody = MethodBodyNormalised(inkSurface, "private void OnPointerPressed(object sender, PointerRoutedEventArgs e)", out _) ?? "";
        if (CountOccurrences(pressBody, "bool overCells = IsPointOverSelectedTableCells(pos);") != 2)
            fails.Add("r6-press:overCells-count");

        // Finding 3: whole-table padlock + SelectionSubject.IsLocked + SelectionChrome icon
        Pin(inkSurface, "r6-publish", "private void PublishSelection()",
            "IsLocked = AnyLocked,");
        Pin(inkSurface, "r6-toggleLock", "public void ToggleSelectionLock()",
            "(s, h, t) = TableOps.ResolveLockTargets(_page, s, h, t);");
        Pin(selectionChrome, "r6-selbar", "private void BuildSelectionBar()",
            "bool locked = _surface.SelectionLocked;",
            "_barItems.Children.Add(Mark(locked ? Icons.LockClosed : Icons.LockOpen, locked ? \"Unlock\" : \"Lock\", true, _h.ToggleLock, ink));");

        // Finding 4: cell LoadCellDocument + FlushBox isTableCell
        Pin(inkSurface, "r6-flush", "public void FlushTexts(bool releasing)",
            "model.TableId != null, ref refusedLive, ref storedBeforeEdit, out string? live, out string? toStore);");
        string buildBody = MethodBodyNormalised(inkSurface, "private void BuildTextUi(TextElement t)", out _) ?? "";
        if (CountOccurrences(buildBody, "TextTrim.LoadCellDocument(box.Document,") != 1 ||
            CountOccurrences(buildBody, "TextStamp.PutBack(box.Document, builtFrom, t.TableId != null,") != 1)   // 78.10: the second load, on Loaded
            fails.Add("r6-build:loadCellDocument-count");

        return fails;
    }

    public static List<string> Round7WiringFailures(string inkSurface, string mainWindow)
    {
        var fails = new List<string>();
        void Pin(string src, string tag, string sig, params string[] needles)
        {
            string? body = MethodBodyNormalised(src, sig, out string? err);
            if (body == null) { fails.Add($"{tag}:{err ?? "not-found"}"); return; }
            foreach (var needle in needles)
                if (CountOccurrences(body, needle) != 1)
                    fails.Add($"{tag}:{CountOccurrences(body, needle)}x:{needle[..Math.Min(45, needle.Length)]}");
        }

        // Item 3: span-ratio resize floor + post-layout row re-fit
        Pin(inkSurface, "r7-resizeMinH", "private double TableResizeMinHeight(ShapeElement table)",
            "return TableOps.MinTableHeightForProportionalResize(rh, mins, cellReqs);");
        Pin(inkSurface, "r7-refit", "private bool RefitTableRowsGrowOnly(ShapeElement table)",
            "if (!TableOps.GrowRowsToFitCells(rh, cellReqs, out var grown)) return false;");
        Pin(inkSurface, "r7-undo", "public void Undo()",
            "TableOps.SyncAllTablesToGrid(_page); RebuildTextLayer(); RefitTablesForLayoutAction(act);");
        Pin(inkSurface, "r7-redo", "public void Redo()",
            "TableOps.SyncAllTablesToGrid(_page); RebuildTextLayer(); RefitTablesForLayoutAction(act);");

        // Item 4a: cell Delete/Cut clears contents with disarm before mutation
        Pin(inkSurface, "r7-delSel", "public bool DeleteSelection()",
            "if (TableOps.HasSurvivingTableCells(shapes, texts)) { if (!FlushAndDisarmTexts()) return false; }",
            "PushAction(TableOps.BuildDeleteOrClearSelectionAction(strokes, shapes, texts), _page);");
        Pin(inkSurface, "r7-delCut", "public bool DeleteCutTarget(CutTarget target)",
            "if (TableOps.ShouldDisarmBeforeUndoRedo(plan.Action) && !FlushAndDisarmTexts()) { LastCutStoppedByFlush = true; return false; }");

        // Item 4b: rectangular-only merge menu gate
        Pin(mainWindow, "r7-mergeGate", "private void ShowCanvasContextMenu(Point pos)",
            "!table.Locked && TableOps.IsRectangularCellSelection(_curPage, table, selectedCells)");

        // Item 4c: real keyboard focus check
        string mwNorm = Regex.Replace(mainWindow, @"\s+", " ");
        if (CountOccurrences(mwNorm, "private bool AnyTextInputFocused => TableOps.IsUserTypingInTextBox(TextBoxFocused, Surface.HasFocusedTextBox, OtherTextInputFocused);") != 1)
            fails.Add("r7-focus:AnyTextInputFocused-missing");
        string inkNorm = Regex.Replace(inkSurface, @"\s+", " ");
        if (CountOccurrences(inkNorm, "public bool HasFocusedTextBox") != 1)
            fails.Add("r7-focus:HasFocusedTextBox-missing");
        Pin(mainWindow, "r7-delAccel", "private void DeleteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
            "if (AnyTextInputFocused)");
        Pin(mainWindow, "r7-cutAccel", "private async void CutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
            "if (AnyTextInputFocused)");
        Pin(mainWindow, "r7-copyAccel", "private async void CopyAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
            "if (AnyTextInputFocused)");

        // Item 4d: objects lying over a table grab first
        Pin(inkSurface, "r7-cellSelOver", "private bool TryBeginTableCellSelection(Vector2 pos, float tol, Windows.System.VirtualKeyModifiers modifiers)",
            "if (HitShape(pos, tol) is { } overShape && TableOps.IsShapeAbove(_page, plan, overShape, targetTable)) return false;");
        Pin(inkSurface, "r7-dragOver", "private bool TryBeginShapeOrSelectionDrag(Vector2 pos, float tol)",
            "if (HitShape(pos, tol) is { } overActive && TableOps.IsShapeAbove(_page, plan, overActive, _activeShape))");

        return fails;
    }

    public static List<string> Round8TableDeleteWiringFailures(
        string inkSurface, string undoRedo, string layerModels, string cutTarget, string canvasSubject)
    {
        var fails = new List<string>();
        void Pin(string src, string tag, string sig, params string[] needles)
        {
            string? body = MethodBodyNormalised(src, sig, out string? err);
            if (body == null) { fails.Add($"{tag}:{err ?? "not-found"}"); return; }
            foreach (var needle in needles)
                if (CountOccurrences(body, needle) != 1)
                    fails.Add($"{tag}:{CountOccurrences(body, needle)}x:{needle[..Math.Min(48, needle.Length)]}");
        }

        // Ruling 2 (TODO 8.46): DeleteSelection follows multi-selection before active shape; whole active table flushes/disarms and rebuilds text layer
        Pin(inkSurface, "r8-delSel", "public bool DeleteSelection()",
            "if (_page == null || AnyLocked) return false;",
            "if (!HasMultiSelection && _activeShape != null)",
            "bool wholeTable = _activeShape.Kind == ShapeKind.Table;",
            "if (wholeTable && !FlushAndDisarmTexts()) return false;",
            "if (wholeTable) RebuildTextLayer();",
            "if (_activeShape != null && !_page.Shapes.Contains(_activeShape)) _activeShape = null;");

        // Ruling 1 (TODO 8.47): CopySelection copies whole table WITH its cells; PasteCanvasAt re-links cells and syncs grid
        Pin(inkSurface, "r8-copySel", "public bool CopySelection()",
            "var held = _lastCopied.Copy(_page?.Texts);");
        Pin(inkSurface, "r8-pasteAt", "public bool PasteCanvasAt(Vector2 world)",
            "var (nsh, nt) = CanvasSubject.ClonePaste(_clipShapes, _clipTexts, dx, dy);",
            "foreach (var sh in nsh) if (sh.Kind == ShapeKind.Table) TableOps.SyncTableCellsToGrid(_page, sh);");

        // Ruling 2026-12-22 (TODO 8.47): Eraser never erases tables (every mode/style). EraseAt skips via LayerPick.SparedByEraser,
        // has no table-cell sweep or guarded flush, and CommitGesture has no _eraseRemovedCells.
        Pin(inkSurface, "r8-eraseAt", "private void EraseAt(Vector2 from, Vector2 to)",
            "if (LayerPick.SparedByEraser(sh)) continue;");
        string? eraseBody = MethodBodyNormalised(inkSurface, "private void EraseAt(Vector2 from, Vector2 to)", out _);
        if (eraseBody != null && (eraseBody.Contains("TableCellSweep", StringComparison.Ordinal) ||
                                  eraseBody.Contains("_eraseRemovedCells", StringComparison.Ordinal) ||
                                  eraseBody.Contains("FlushTextsGuarded", StringComparison.Ordinal)))
            fails.Add("r8-eraseAt:leftover-table-erase-code");
        Pin(inkSurface, "r8-eraseUp", "private void CommitGesture(GestureEnd end)",
            "eraseActs.Add(new RemoveShapesAction(_eraseRemovedShapes));");
        if (inkSurface.Contains("_eraseRemovedCells", StringComparison.Ordinal))
            fails.Add("r8-ink:leftover-_eraseRemovedCells");

        // Ruling 1 (TODO 8.47): UndoRedo actions & LayerModels sweep table cells in the same Undo step
        string undoNorm = Regex.Replace(undoRedo, @"\s+", " ");
        foreach (var (tag, needle) in new[]
        {
            ("r8-rmShapes-touch", "public bool TouchesText => TableCellSweep.HasTable(_items.Select(i => i.Shape));"),
            ("r8-rmShapes-do", "_cells = TableCellSweep.CellsOf(page, _items.Select(i => i.Shape));"),
            ("r8-rmShapes-undo", "TableCellSweep.Restore(page, _cells);"),
            ("r8-rmMixed-touch", "public bool TouchesText => _texts.Count > 0 || TableCellSweep.HasTable(_shapes);"),
            ("r8-rmMixed-do", "var extraCells = TableCellSweep.CellsOf(page, _shapes, _texts);"),
            ("r8-rmMixed-undo", "TableCellSweep.Restore(page, _removedTexts);"),
            ("r8-rmLayer-cells", "if (page.Texts[i].LayerKey == _key || (page.Texts[i].TableId is Guid cg && goneTables.Contains(cg))) _texts.Add((i, page.Texts[i]));"),
        })
        {
            if (CountOccurrences(undoNorm, needle) != 1)
                fails.Add($"{tag}:{CountOccurrences(undoNorm, needle)}x");
        }

        string layerNorm = Regex.Replace(layerModels, @"\s+", " ");
        if (CountOccurrences(layerNorm, "page.Texts.RemoveAll(t => t.LayerKey == key || (t.TableId is Guid cg && goneTables.Contains(cg)));") != 1)
            fails.Add("r8-layerRemove:table-cell-sweep-missing");
        if (CountOccurrences(layerNorm, "public static bool SparedByEraser(ShapeElement shape) => shape.Kind == ShapeKind.Image || shape.Kind == ShapeKind.Table;") != 1)
            fails.Add("r8-sparedByEraser:tables-not-spared");

        Pin(cutTarget, "r8-cutPlan", "public CutPlan? Plan(NotePage page)",
            "TableCellSweep.CellsOf(page, new[] { Active })",
            "var extraCells = TableCellSweep.CellsOf(page, shapes, texts);");

        Pin(canvasSubject, "r8-clonePaste", "public static (List<ShapeElement> Shapes, List<TextElement> Texts) ClonePaste(",
            "if (t.TableId is Guid g && map.TryGetValue(g, out var nid)) { c = t.Clone(); c.TableId = nid; }");

        return fails;
    }

    public static List<string> Failures(string inkSurface, out int methods, out int statements)
    {
        methods = Wiring.Length;
        statements = Wiring.Sum(w => w.Expect.Length);
        var fails = new List<string>();
        foreach (var (id, method, expect, calls) in Wiring)
        {
            string? body = MethodBodyNormalised(inkSurface, method, out string? bodyErr);
            if (body == null) { fails.Add(id + ":" + (bodyErr ?? "method-not-found-or-ambiguous")); continue; }
            foreach (var e in expect)
            {
                int n = CountOccurrences(body, e);
                if (n != 1) { fails.Add($"{id}:{n}x"); continue; }
                int pos = body.IndexOf(e, StringComparison.Ordinal);
                if (HasEnclosingConditional(body, pos))
                    fails.Add($"{id}:enclosed-in-conditional");
            }
            foreach (var (call, wantCount) in calls)
            {
                int actual = CountOccurrences(body, call);
                if (actual != wantCount)
                    fails.Add($"{id}:call-{call}:{actual}x(want-{wantCount}x)");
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

    /// <summary>True when <paramref name="matchIndex"/> inside a normalised method body sits inside
    /// an enclosing <c>if</c>, <c>else</c>, <c>while</c>, or <c>for</c> block or unbraced conditional.</summary>
    internal static bool HasEnclosingConditional(string body, int matchIndex)
    {
        var blockIsCond = new Stack<bool>();
        bool pendingCond = false;
        int i = 0;
        while (i < matchIndex)
        {
            char c = body[i];
            if (c == '"')
            {
                bool verbatim = (i > 0 && body[i - 1] == '@') || (i > 1 && body[i - 1] == '$' && body[i - 2] == '@');
                for (i++; i < matchIndex; i++)
                {
                    if (!verbatim && body[i] == '\\' && i + 1 < matchIndex) { i++; continue; }
                    if (body[i] == '"')
                    {
                        if (verbatim && i + 1 < matchIndex && body[i + 1] == '"') { i++; continue; }
                        break;
                    }
                }
                i++;
                continue;
            }
            if (c == '\'')
            {
                i++;
                if (i < matchIndex && body[i] == '\\') i += 2; else i++;
                while (i < matchIndex && body[i] != '\'') i++;
                i++;
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < matchIndex && (char.IsLetterOrDigit(body[i]) || body[i] == '_')) i++;
                string word = body[start..i];
                if (word is "if" or "while" or "for")
                {
                    // Skip the condition parentheses (...)
                    int j = i;
                    while (j < matchIndex && body[j] == ' ') j++;
                    if (j < matchIndex && body[j] == '(')
                    {
                        int pd = 0;
                        while (j < matchIndex)
                        {
                            char pc = body[j];
                            if (pc == '"')
                            {
                                bool verbatim = (j > 0 && body[j - 1] == '@') || (j > 1 && body[j - 1] == '$' && body[j - 2] == '@');
                                for (j++; j < matchIndex; j++)
                                {
                                    if (!verbatim && body[j] == '\\' && j + 1 < matchIndex) { j++; continue; }
                                    if (body[j] == '"')
                                    {
                                        if (verbatim && j + 1 < matchIndex && body[j + 1] == '"') { j++; continue; }
                                        break;
                                    }
                                }
                                j++;
                                continue;
                            }
                            if (pc == '\'')
                            {
                                j++;
                                if (j < matchIndex && body[j] == '\\') j += 2; else j++;
                                while (j < matchIndex && body[j] != '\'') j++;
                                j++;
                                continue;
                            }
                            if (pc == '(') pd++;
                            else if (pc == ')' && --pd == 0) { j++; break; }
                            j++;
                        }
                        i = j;
                        pendingCond = true;
                        continue;
                    }
                }
                else if (word == "else")
                {
                    pendingCond = true;
                }
                continue;
            }
            if (c == '{')
            {
                blockIsCond.Push(pendingCond);
                pendingCond = false;
                i++;
                continue;
            }
            if (c == '}')
            {
                if (blockIsCond.Count > 0) blockIsCond.Pop();
                pendingCond = false;
                i++;
                continue;
            }
            if (c == ';')
            {
                pendingCond = false;
                i++;
                continue;
            }
            i++;
        }
        return pendingCond || blockIsCond.Any(x => x);
    }

    internal static string? MethodBodyNormalised(string src, string signature)
        => MethodBodyNormalised(src, signature, out _);

    /// <summary>Body of the one method that starts with <paramref name="signature"/>, braces included,
    /// comments removed, whitespace collapsed to single spaces. Null when the signature is missing,
    /// not unique, enclosed in a preprocessor <c>#if</c>, contains any preprocessor directive line,
    /// or the body cannot be scanned.</summary>
    internal static string? MethodBodyNormalised(string src, string signature, out string? error)
    {
        error = null;
        int at = src.IndexOf(signature, StringComparison.Ordinal);
        if (at < 0 || src.IndexOf(signature, at + 1, StringComparison.Ordinal) >= 0)
        {
            error = "method-not-found-or-ambiguous";
            return null;
        }
        // Reject if an unclosed #if encloses the method itself
        int ppDepth = 0;
        bool lineStart = true;
        for (int p = 0; p < at; p++)
        {
            char c = src[p];
            if (c == '/' && p + 1 < at && src[p + 1] == '/') { while (p < at && src[p] != '\n') p++; lineStart = true; continue; }
            if (c == '/' && p + 1 < at && src[p + 1] == '*') { int e = src.IndexOf("*/", p + 2, StringComparison.Ordinal); if (e < 0 || e >= at) break; p = e + 1; lineStart = false; continue; }
            if (c == '"')
            {
                bool verbatim = (p > 0 && src[p - 1] == '@') || (p > 1 && src[p - 1] == '$' && src[p - 2] == '@');
                for (p++; p < at; p++)
                {
                    if (!verbatim && src[p] == '\\' && p + 1 < at) { p++; continue; }
                    if (src[p] == '"') { if (verbatim && p + 1 < at && src[p + 1] == '"') { p++; continue; } break; }
                }
                lineStart = false; continue;
            }
            if (c == '\'') { p++; if (p < at && src[p] == '\\') p += 2; else p++; while (p < at && src[p] != '\'') p++; lineStart = false; continue; }
            if (lineStart && c == '#')
            {
                int ds = p + 1;
                while (ds < at && src[ds] is ' ' or '\t') ds++;
                int de = ds;
                while (de < at && char.IsLetter(src[de])) de++;
                string dir = src[ds..de];
                if (dir == "if") ppDepth++;
                else if (dir == "endif" && ppDepth > 0) ppDepth--;
                while (p < at && src[p] != '\n') p++;
                lineStart = true;
                continue;
            }
            if (c == '\n') lineStart = true;
            else if (c is not (' ' or '\t' or '\r')) lineStart = false;
        }
        if (ppDepth > 0) { error = "enclosed-in-preprocessor"; return null; }

        int open = src.IndexOf('{', at + signature.Length);
        if (open < 0) { error = "no-body"; return null; }
        var sb = new StringBuilder();
        int depth = 0;
        bool atLineStart = false;
        for (int i = open; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                while (i < src.Length && src[i] != '\n') i++;
                sb.Append(' ');
                atLineStart = true;
                continue;
            }
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
            {
                int e = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (e < 0) { error = "unclosed-comment"; return null; }
                i = e + 1;
                sb.Append(' ');
                atLineStart = false;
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
                atLineStart = false;
                continue;
            }
            if (c == '\'')
            {
                int j = i + 1;
                if (j < src.Length && src[j] == '\\') j += 2;
                else j++;
                while (j < src.Length && src[j] != '\'') j++;
                if (j >= src.Length) { error = "unclosed-char"; return null; }
                sb.Append(src, i, j - i + 1);
                i = j;
                atLineStart = false;
                continue;
            }
            if (atLineStart && c == '#')
            {
                error = "preprocessor-directive";
                return null;
            }
            if (c == '\n') atLineStart = true;
            else if (c is not (' ' or '\t' or '\r')) atLineStart = false;
            sb.Append(c);
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) break;
        }
        if (depth != 0) { error = "unbalanced-braces"; return null; }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }
}
