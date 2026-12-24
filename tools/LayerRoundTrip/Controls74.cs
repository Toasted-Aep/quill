using System.Text.Json;
using Quill.Models;
using Quill.Services;

namespace Quill.Tools;

/// <summary>Section 33, CONCEPTS-REF 74: THE LAYERS PANEL'S CONTROLS. The shipping LayerEdits,
/// LayerDrag, LayerRename, LayerPaste, PageWrites and undo actions run here; the panel, the canvas
/// and the vector export are WinUI/Win2D and are pinned to their source text instead.</summary>
internal static class Controls74
{
    private static string Json(NotePage p) => JsonSerializer.Serialize(p);

    private static Dictionary<string, string> Census(NotePage p)
    {
        var d = new Dictionary<string, string>();
        foreach (var s in p.Strokes) d["st" + s.Id] = JsonSerializer.Serialize(s);
        foreach (var s in p.Shapes) d["sh" + s.Id] = JsonSerializer.Serialize(s);
        foreach (var t in p.Texts) d["tx" + t.Id] = JsonSerializer.Serialize(t);
        return d;
    }

    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private static string Painted(NotePage p) => string.Join(" ", DrawPlan.For(p).Sequence(p)
        .Where(x => x.Element != null).Select(x => x.Element switch
        {
            PenStroke s => s.Color, ShapeElement s => s.Color, TextElement t => t.Rtf, _ => "?"
        }));

    private static NotePage OnePage()
    {
        var p = new NotePage { Name = "p" };
        p.Strokes.Add(new PenStroke { Color = "ink0", Points = { new StrokePoint(1, 1, 0.5f), new StrokePoint(9, 9, 0.5f) } });
        p.Shapes.Add(new ShapeElement { Kind = ShapeKind.Rect, Color = "box0", W = 10, H = 10 });
        p.Texts.Add(new TextElement { Rtf = "txt0" });
        return p;
    }

    /// <summary>Three layers, one of each kind of element on every one, added by the real actions.
    /// The elements of the UPPER layers come FIRST in the page's lists, so list order is wrong.</summary>
    private static (NotePage Page, UndoRedoManager Undo) Three()
    {
        var p = OnePage();
        var u = new UndoRedoManager();
        for (int n = 1; n <= 2; n++)
        {
            u.Push(LayerEdits.Add(p), p);
            int k = PageLayers.Active(p).Key;
            p.Strokes.Insert(0, new PenStroke { Color = "ink" + n, LayerKey = k, Points = { new StrokePoint(1, 1, 0.5f) } });
            p.Shapes.Insert(0, new ShapeElement { Kind = ShapeKind.Rect, Color = "box" + n, LayerKey = k });
            p.Texts.Insert(0, new TextElement { Rtf = "txt" + n, LayerKey = k });
        }
        return (p, u);
    }

    public static void Run(Action<string, bool, string> check, Action<string, string, string, string[]> pin,
                           Func<string, string> code, Func<string, string> squash, string srcRoot)
    {
        void Check(string what, bool ok, string detail = "") => check("74 " + what, ok, detail);
        static string Keys(NotePage p) => string.Join(",", PageLayers.All(p).Select(l => l.Key));

        // ---- add ---------------------------------------------------------
        {
            var p = OnePage();
            string before = Json(p);
            var u = new UndoRedoManager();
            u.Push(LayerEdits.Add(p), p);
            Check("add - a page with no layers gets a second one on top, and it is the one drawn on",
                  Keys(p) == "0,1" && PageLayers.Active(p).Key == 1 && LayerGate.RefusesNewContent(p) == null, Keys(p));
            u.Undo(p);
            Check("add - undo gives the page back byte for byte: no layer list is left on it", Json(p) == before);
            u.Redo(p);
            Check("add - redo makes the same layer again", Keys(p) == "0,1" && PageLayers.Active(p).Key == 1);
            u.Push(LayerEdits.Add(p), p);
            PageLayers.SetActive(p, 1);
            u.Push(LayerEdits.Add(p), p);
            Check("add - with a middle layer chosen, the new one goes directly above THAT one", Keys(p) == "0,1,3,2", Keys(p));
        }

        // ---- names that stay put -------------------------------------------
        {
            var (p, u) = Three();
            string Names() => string.Join(",", p.Layers!.Select(l => PageLayers.DisplayName(p, l)));
            Check("names - unnamed layers are numbered in the order they were made", Names() == "Layer 1,Layer 2,Layer 3", Names());
            u.Push(LayerEdits.Move(p, 2, 0)!, p);
            Check("names - and keep their number when moved, so the move can be seen", Names() == "Layer 3,Layer 1,Layer 2", Names());
            Check("names - no derived name is ever written to the page", p.Layers!.All(l => l.Name == ""));
        }

        // ---- the edits that would change nothing ----------------------------
        {
            var one = OnePage();
            Check("nothing - the only layer can be neither deleted nor moved, and asking stores nothing",
                  LayerEdits.Delete(one, 0) == null && LayerEdits.Move(one, 0, 0) == null && LayerEdits.Move(one, 0, 5) == null
                  && LayerEdits.Rename(one, 0, "  ") == null && one.Layers == null);
            var (p, _) = Three();
            Check("nothing - the first layer is never deletable, wherever it stands",
                  LayerEdits.Delete(p, 0) == null && !LayerEdits.CanDelete(p, 0) && LayerEdits.CanDelete(p, 1));
            Check("nothing - a drop where the row started, one clamped back to it, and an unknown layer",
                  LayerEdits.Move(p, 1, 1) == null && LayerEdits.Move(p, 2, 99) == null && LayerEdits.Move(p, 0, -4) == null
                  && LayerEdits.Move(p, 77, 0) == null && LayerEdits.Delete(p, 77) == null && LayerEdits.Rename(p, 77, "x") == null);
            p.Layers![1].Name = "Ink";
            Check("nothing - the same name again, spaces around it or not",
                  LayerEdits.Rename(p, 1, " Ink ") == null && LayerEdits.Rename(p, 1, "Inks") != null);
        }

        // ---- reorder --------------------------------------------------------
        {
            var (p, u) = Three();
            var census = Census(p);
            string was = Painted(p);
            Check("reorder - setup: ink and shapes paint layer by layer, then the text boxes in layer order",
                  was == "box0 ink0 box1 ink1 box2 ink2 txt0 txt1 txt2", was);
            var move = LayerEdits.Move(p, 2, 0)!;
            u.Push(move, p);
            string now = Painted(p);
            Check("reorder - the top layer dropped at the bottom paints under everything, its text box too",
                  now == "box2 ink2 box0 ink0 box1 ink1 txt2 txt0 txt1", now);
            Check("reorder - not one stroke, shape or text box changed", Same(census, Census(p)));
            Check("reorder - the same answer for the text layer the canvas builds",
                  string.Join(" ", PageLayers.TextsInPaintOrder(p).Select(t => t.Rtf)) == "txt2 txt0 txt1");
            Check("reorder - the canvas is told to rebuild its text boxes on undo and redo", move.TouchesText);
            u.Undo(p);
            Check("reorder - undo puts the picture back", Painted(p) == was && Same(census, Census(p)));
            u.Redo(p);
            Check("reorder - redo does it again", Painted(p) == now);
        }
        {
            var p = OnePage();
            p.Texts.Add(new TextElement { Rtf = "b" });
            Check("text order - a page with one layer hands back its own list, not a copy",
                  ReferenceEquals(PageLayers.TextsInPaintOrder(p), p.Texts));
            var (q, _) = Three();
            q.Texts.Insert(0, new TextElement { Rtf = "lost", LayerKey = 40 });
            q.Texts.Insert(1, new TextElement { Rtf = "same0" });
            string got = string.Join(" ", PageLayers.TextsInPaintOrder(q).Select(t => t.Rtf));
            Check("text order - list order within a layer, an unknown key with the first layer",
                  got == "lost same0 txt0 txt1 txt2", got);
        }

        // ---- delete ---------------------------------------------------------
        {
            var (p, u) = Three();
            var table = new ShapeElement { Kind = ShapeKind.Table, LayerKey = 1, Color = "table" };
            p.Shapes.Add(table);
            p.Texts.Add(new TextElement { Rtf = "cell", TableId = table.Id, LayerKey = 1 });
            PageLayers.SetActive(p, 1);
            string before = Json(p);
            u.Push(LayerEdits.Delete(p, 1)!, p);
            Check("delete - the layer and everything on it goes, table cells included, and nothing else",
                  Keys(p) == "0,2" && Painted(p) == "box0 ink0 box2 ink2 txt0 txt2", Painted(p));
            Check("delete - drawing goes on a layer that exists", PageLayers.Active(p).Key is 0 or 2);
            u.Undo(p);
            Check("delete - undo gives the whole page back byte for byte", Json(p) == before);
            u.Redo(p);
            u.Undo(p);
            Check("delete - and again after a redo", Json(p) == before);
        }

        // ---- a name being typed ---------------------------------------------
        {
            var lib = LibraryStore.Load();
            var pages = lib.Notebooks[0].Sections[0].Pages;
            var left = OnePage(); left.Name = "left";
            var open = OnePage(); open.Name = "open";
            pages.Add(left); pages.Add(open);
            void Save() { LibraryStore.Save(lib); LibraryStore.Flush(); }   // Flush: the file is written on a thread of its own
            LibraryStore.SetActivePage(left);
            Save();
            LibraryStore.SetActivePage(open);
            Save();
            Save();
            Check("rename - setup: the save under test does reuse the bytes of pages that are not open",
                  LibraryStore.LastSaveUsedIncremental && LibraryStore.LastSaveCachedPages > 0,
                  LibraryStore.LastSaveCachedPages + " reused");
            NotePage Saved(string name)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(LibraryStore.FilePath));
                foreach (var nb in doc.RootElement.GetProperty("Notebooks").EnumerateArray())
                    foreach (var sec in nb.GetProperty("Sections").EnumerateArray())
                        foreach (var pg in sec.GetProperty("Pages").EnumerateArray())
                            if (pg.GetProperty("Name").GetString() == name) return pg.Deserialize<NotePage>()!;
                throw new InvalidOperationException(name);
            }

            string bare = Json(left);
            var typing = new LayerRename(left, 0);
            typing.Type("Not");
            typing.Type("Notes ");
            Save();
            Check("rename - a save in the middle of a name keeps what is typed, on a page that is not the open one",
                  Saved("left").Layers is [{ Name: "Notes" }] && Saved("open").Layers == null,
                  JsonSerializer.Serialize(Saved("left").Layers));
            typing.Finish(null);
            Save();
            Check("rename - the page was turned while the box was open: the name stays on ITS page",
                  left.Layers is [{ Name: "Notes" }] && open.Layers == null && Saved("left").Layers is [{ Name: "Notes" }]);

            left.Layers = null; left.InvalidateSaveCache();
            typing = new LayerRename(left, 0);
            typing.Type("oops");
            typing.Cancel();
            Save();
            Check("rename - Escape gives the page back byte for byte, in memory and in the file",
                  Json(left) == bare && Saved("left").Layers == null);

            // the panel's direct writes, on the page that is not open
            left.Layers = null; left.InvalidateSaveCache(); Save();
            PageWrites.SetLayerHidden(left, 0, true); Save();
            bool hidden = Saved("left").Layers is [{ Hidden: true }];
            PageWrites.SetLayerOpacity(left, 0, 0.4f); Save();
            bool faded = Saved("left").Layers is [{ Opacity: 0.4f }];
            var two = PageLayers.Add(left, ""); left.InvalidateSaveCache(); Save();
            PageWrites.SetActiveLayer(left, two.Key); Save();
            Check("panel - hiding, fading and choosing a layer reach the file for a page that is not the open one",
                  hidden && faded && Saved("left").ActiveLayer == two.Key, $"hidden {hidden}, faded {faded}, active {Saved("left").ActiveLayer}");
            string untouched = Json(left);
            PageWrites.SetLayerHidden(left, 55, true); PageWrites.SetLayerOpacity(left, 55, 0); PageWrites.SetLayerName(left, 55, "x");
            Check("panel - a layer that is gone takes no write, and no other layer takes it instead", Json(left) == untouched);
        }
        {
            var p = OnePage();
            string bare = Json(p);
            var u = new UndoRedoManager();
            var r = new LayerRename(p, 0);
            foreach (var s in new[] { "S", "Sk", "Sketch" }) r.Type(s);
            r.Finish(a => u.Push(a, p));
            Check("rename - Enter on the open page: one undo step for the whole name",
                  p.Layers is [{ Name: "Sketch" }] && u.History.Count == 1, u.History.Count + " step(s)");
            u.Undo(p);
            Check("rename - undo takes it back in one go, byte for byte", Json(p) == bare);

            r = new LayerRename(p, 0);
            r.Type("x"); r.Type("");
            r.Finish(a => u.Push(a, p));
            Check("rename - typed and cleared again: no undo step, and what could be redone still can",
                  u.CanRedo && !u.CanUndo && Json(p) == bare);
            u.Redo(p);
            Check("rename - setup: redo brings the name back", p.Layers is [{ Name: "Sketch" }]);
            r = new LayerRename(p, 0);
            r.Type("");
            r.Finish(a => u.Push(a, p));
            Check("rename - an emptied box goes back to the numbered name", PageLayers.DisplayName(p, PageLayers.All(p)[0]) == "Layer 1" && u.History.Count == 2);

            r = new LayerRename(p, 0);
            r.Type("Kept");
            r.Finish(_ => { });   // the surface dropped the action
            Check("rename - an action the surface refuses cannot lose the name", p.Layers is [{ Name: "Kept" }]);
        }

        // ---- the drag -------------------------------------------------------
        {
            double[] h = { 52, 180, 52, 52, 90 };
            const double gap = 4;
            var tops = new double[h.Length];
            for (int i = 1; i < h.Length; i++) tops[i] = tops[i - 1] + h[i - 1] + gap;
            bool still = Enumerable.Range(0, 5).All(f => LayerDrag.TargetRow(tops, h, f, 0) == f && LayerDrag.TargetRow(tops, h, f, 3) == f
                                                         && LayerDrag.TargetRow(tops, h, f, -3) == f);
            Check("drag - a small wobble moves nothing, whatever the row's height", still);
            string bad = "";
            for (int from = 0; from < 5; from++)
                for (int to = 0; to < 5; to++)
                {
                    // the order after the drop, laid out afresh
                    var order = Enumerable.Range(0, 5).ToList();
                    order.RemoveAt(from); order.Insert(to, from);
                    var want = new double[5];
                    double y = 0;
                    foreach (int i in order) { want[i] = y; y += h[i] + gap; }
                    if (LayerDrag.TargetRow(tops, h, from, want[from] - tops[from]) != to) bad += $" target {from}->{to}";
                    for (int i = 0; i < 5; i++)
                        if (i != from && Math.Abs(tops[i] + LayerDrag.Shift(i, from, to, h[from] + gap) - want[i]) > 1e-9) bad += $" shift {i} in {from}->{to}";
                }
            Check("drag - held over any place, the row lands there and the others already stand where the drop puts them", bad == "", bad);
            Check("drag - past either end it stops at the end",
                  LayerDrag.TargetRow(tops, h, 2, 5000) == 4 && LayerDrag.TargetRow(tops, h, 2, -5000) == 0);
            bool monotone = true;
            for (int from = 0; from < 5; from++)
                for (int dy = -500; dy < 500; dy++)
                    if (LayerDrag.TargetRow(tops, h, from, dy + 1) < LayerDrag.TargetRow(tops, h, from, dy)) monotone = false;
            Check("drag - moving down never moves the target up", monotone);

            // rows read top first, the list bottom first: drop, then read the rows again
            bad = "";
            for (int from = 0; from < 3; from++)
                for (int to = 0; to < 3; to++)
                {
                    var (p, u) = Three();
                    var rows = p.Layers!.Select(l => l.Key).Reverse().ToList();
                    int key = rows[from];
                    if (LayerEdits.Move(p, key, LayerDrag.IndexOfRow(3, to)) is { } a) u.Push(a, p);
                    else if (from != to) bad += $" {from}->{to} did nothing";
                    rows.RemoveAt(from); rows.Insert(to, key);
                    if (!p.Layers!.Select(l => l.Key).Reverse().SequenceEqual(rows)) bad += $" {from}->{to}";
                    if (u.History.Count - 2 != (from != to ? 1 : 0)) bad += $" undo {from}->{to}";
                }
            Check("drag - the row dropped on a place is the row standing there afterwards, and only a real move can be undone", bad == "", bad);
        }

        // ---- paste ----------------------------------------------------------
        {
            var (a, ua) = Three();
            ua.Push(LayerEdits.Move(a, 2, 0)!, a);
            var table = new ShapeElement { Kind = ShapeKind.Table, Color = "table", LayerKey = 1 };
            a.Shapes.Insert(0, table);
            a.Texts.Insert(0, new TextElement { Rtf = "cell", TableId = table.Id, LayerKey = 0 });
            string onA = Painted(a);
            var held = CanvasSubject.Of(a.Strokes, a.Shapes, a.Texts, null).Copy(a.Texts)!;
            LayerPaste.StackAsDrawn(a, held.Strokes, s => s.LayerKey);
            LayerPaste.StackAsDrawn(a, held.Shapes, s => s.LayerKey);
            LayerPaste.StackAsDrawn(a, held.Texts, t => t.LayerKey);

            var b = new NotePage();
            var ub = new UndoRedoManager();
            ub.Push(LayerEdits.Add(b), b);
            ub.Push(LayerEdits.Add(b), b);
            PageLayers.SetActive(b, 1);
            int target = PageLayers.Active(b).Key;
            var ns = held.Strokes!.Select(CanvasSubject.CloneStroke).ToList();
            var (nsh, nt) = CanvasSubject.ClonePaste(held.Shapes, held.Texts, 0, 0);
            LayerPaste.LandOn(target, ns, nsh, nt);
            ub.Push(new AddMixedAction(ns, nsh, nt), b);
            Check("paste - everything lands on the layer being drawn on, a table's cells with it",
                  b.Strokes.Count == 3 && b.Shapes.Count == 4 && b.Texts.Count == 4
                  && b.Strokes.All(s => s.LayerKey == target) && b.Shapes.All(s => s.LayerKey == target) && b.Texts.All(t => t.LayerKey == target));
            static string Kind(string painted, string k) => string.Join(" ", painted.Split(' ').Where(w => w.StartsWith(k)));
            string onB = Painted(b);
            Check("paste - squeezed onto one layer, each kind still stacks as it was drawn",
                  Kind(onA, "ink") == "ink2 ink0 ink1" && new[] { "ink", "box", "txt" }.All(k => Kind(onB, k) == Kind(onA, k)), onA + "  |  " + onB);
            Check("paste - the page copied from is as it was", Painted(a) == onA);
            var one = OnePage();
            var list = new List<PenStroke> { new() { LayerKey = 5 }, new() { LayerKey = 0 }, new() { LayerKey = 3 } };
            var was = list.ToList();
            LayerPaste.StackAsDrawn(one, list, s => s.LayerKey);
            Check("paste - copied from a one-layer page, the order is left alone", list.SequenceEqual(was));
        }

        // ---- source text ----------------------------------------------------
        string ink = code(Path.Combine(srcRoot, "Controls", "InkSurface.cs"));
        string bars = code(Path.Combine(srcRoot, "Controls", "ChromeBars.cs"));
        string main = code(Path.Combine(srcRoot, "MainWindow.xaml.cs"));
        void Pin(string what, string src, string member, params string[] needles) => pin("74 " + what, src, member, needles);
        Pin("ApplyLayerAction drops an edit meant for a page that is not the open one", ink,
            "public void ApplyLayerAction(NotePage owner, IPageAction action)",
            "if (_page == null || !ReferenceEquals(owner, _page)) return;", "PushAction(action, _page);",
            "FlushTextsGuarded(stopOnFail: true)", "PushAction(action, _page);", "ClearSelection();", "LayersChanged();");
        Pin("SetActiveLayer does too", ink, "public void SetActiveLayer(NotePage owner, int layerKey)",
            "if (_page == null || !ReferenceEquals(owner, _page)) return;", "PageWrites.SetActiveLayer(owner, layerKey);");
        Pin("LoadPage tells the panel once the new page is the open one", ink, "public void LoadPage(NotePage page)",
            "_page = page;", "PageLoaded?.Invoke();", "UndoManager.Clear();");
        Pin("the text layer is built in layer order", ink, "private void RebuildTextLayer(bool notifyFlushOutcome, bool forceTeardown)",
            "foreach (var t in PageLayers.TextsInPaintOrder(_page))", "BuildTextUi(t);");
        Pin("a copy keeps the drawn order", ink, "public bool CopySelection()",
            "LayerPaste.StackAsDrawn(_page, held.Strokes, s => s.LayerKey);", "LayerPaste.StackAsDrawn(_page, held.Shapes, s => s.LayerKey);",
            "LayerPaste.StackAsDrawn(_page, held.Texts, t => t.LayerKey);", "_clipStrokes = held.Strokes;");
        Pin("a paste lands on the active layer before it is pushed", ink, "public bool PasteCanvasAt(Vector2 world)",
            "int target = ActiveLayerKey;", "LayerPaste.LandOn(target, ns, nsh, nt);", "PushAction(new AddMixedAction(ns, nsh, nt), _page);");
        Pin("the PDF and SVG export leaves out what is not drawn and follows the plan", ink,
            "public async Task<PdfVectorPage?> BuildVectorPageAsync(double marginPx)",
            "bool layered = plan.LayerCount > 1 || LayerMultiplier(PageLayers.BaseKey) != 1f;",
            "if (!plan.IsDrawn(t.LayerKey)) continue;",
            "|| !plan.IsDrawn(sh.LayerKey)) continue;",
            "if (layered) placed[sh] = image; else images.Add(image);",
            "foreach (var t in PageLayers.TextsInPaintOrder(_page))", "if (!plan.IsDrawn(t.LayerKey)) continue;",
            "LayerMultiplier(t.LayerKey)));",
            "foreach (var step in plan.Steps)", "float lm = step.Multiplier;",
            "if (plan.BucketOf(sh.LayerKey) != step.Bucket) continue;", "else FlattenShape(sh, paths, lm);",
            "plan.BucketOf(s.LayerKey) != step.Bucket) continue;", "(hl ? 0.35f : 1f) * lm));");
        Pin("whole-page framing ignores what is not drawn", ink, "public Rect? ContentBoundsWorld()",
            "var plan = CurrentDrawPlan(_page);", "!plan.IsDrawn(s.LayerKey)) continue;", "if (!plan.IsDrawn(sh.LayerKey)) continue;");
        check("74 pin the Markdown export writes no hidden text, in layer order",
              main.Contains(squash("PageLayers.TextsInPaintOrder(pg).Where(t => PageLayers.IsVisible(pg, t.LayerKey)) .Select(t => RtfRunParser.ToMarkdown(t.Rtf))")), "");
        check("74 pin a new page ends a name being typed WITHOUT the undo stack, which belongs to the new page",
              bars.Contains(squash("surface.PageLoaded += () => { EndLayerEdits(pageGone: true); ScheduleContentRefresh(); };")), "");
        Pin("ending a name finishes it through the surface, or without it when the page is gone", bars,
            "private void EndLayerRename(bool keep, bool pageGone = false)",
            "_layerRename = null;", "if (!keep) r.Cancel();",
            "else r.Finish(pageGone ? null : action => _h.Surface().ApplyLayerAction(r.Page, action));", "_h.PageOps().Save();");
        Pin("the panel is not rebuilt under a hand, a drag or a name", bars, "private void RefreshLayersPane()",
            "if (_paneWindow != null) { _layersStale = true; return; }",
            "if (_layerRename != null || _layerDrag != null || _layersPressed) { _layersStale = true; return; }", "_layersPane.RefreshIfOpen();");
        Pin("a small window of a column rebuilds what it held back when it closes", bars,
            "private void OpenPaneWindow(FrameworkElement from, string title, Func<FrameworkElement> body)",
            "EndLayerEdits();", "window.Closed +=", "_paneWindow = null;", "RebuildOpenPanel();");
        Pin("closing the pane ends the edit", bars,
            "private CanvasPane MakePane(string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width)",
            "pane.StateChanged = () => { EndLayerEdits();");
        Pin("every control in a row acts on the page the row was drawn for", bars,
            "private FrameworkElement BuildLayerRow(NotePage page, LayerContent content, bool active, StackPanel? dragIn)",
            "_h.Surface().SetActiveLayer(page, key);", "PageWrites.SetLayerHidden(page, key, !on);",
            "PageWrites.SetLayerOpacity(page, key,", "StartLayerRename(page, key)", "RunLayerEdit(page, LayerEdits.Delete(page, key)");
        // Dragged with a real mouse on 25 Dec 2026: this threw "Calling TranslationTransition API is
        // not allowed", after which the row hung where it was let go and no layer could be pressed.
        Pin("letting go never touches Translation on the row that moved by RenderTransform", bars,
            "public void Cancel()", "_row.RenderTransform = null;", "foreach (var r in _rows.Children)",
            "if (!ReferenceEquals(r, _row)) { r.TranslationTransition = null; r.Translation = default; }", "_ended();");
        Pin("a drop does nothing when the layers changed under the hand", bars,
            "private void LayerHandle(NotePage page, int key, Border row, StackPanel rows, FrameworkElement handle, Action tap)",
            "!d.Changed(LayerKeys(page));", "if (!d.Travelled) { tap(); return; }", "if (same) RunLayerEdit(page, LayerEdits.Move(page, key, LayerDrag.IndexOfRow(rows.Children.Count, target)));");
    }
}
