namespace Quill.Tools;

internal static class MemberPins
{
    public sealed record Pin(string Label, string File, string Signature, string Expected);

    public static readonly Pin[] All =
    {
        new Pin("MainWindow.SaveNow", "src/Quill/MainWindow.xaml.cs", "private void SaveNow(bool releasing = false, bool allowNotice = true)", """
    private void SaveNow(bool releasing = false, bool allowNotice = true)
    {
        if (!_libraryReady) return;
        // Audit 20.10: if a text flush throws (e.g. disposed COM RichEdit pointer),
        // log it once to crash.log but STILL save the library so an exit or close
        // never discards the user's unsaved notes. If one box throws, the rest of the
        // page still flushes; when saving outside close/shutdown, tell the user once per page.
        var pageId = _curPage?.Id ?? Guid.Empty;
        bool flushOk = true;
        TextFlushSafety.FlushAndSave(
            () => Surface.FlushTexts(releasing),
            () => LibraryStore.Save(_library),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed, the save itself goes on: {ex.GetType().Name}: {ex.Message}"),
            ok => flushOk = ok);
        _pendingSinceTs = null;   // everything up to here is in the write that was just queued
        // A save that had to repair the model, or could not serialise it, says so
        // here, on the UI thread, in the same breath - not up to 20 s later when
        // the sync timer polls, which a close would never reach. SaveNow also runs
        // while the window closes, when a status line may already be gone.
        try { ReportStorageProblems(); } catch { }
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice);
    }
"""),
        new Pin("MainWindow.NotifyTextFlushOutcome", "src/Quill/MainWindow.xaml.cs", "private void NotifyTextFlushOutcome(Guid pageId, bool flushSucceeded, bool allowNotice)", """
    private void NotifyTextFlushOutcome(Guid pageId, bool flushSucceeded, bool allowNotice)
    {
        if (!_textFlushNotice.RecordOutcome(pageId, flushSucceeded, allowNotice && !_closingOrSessionEnd)) return;
        TextFlushNoticePolicy.DispatchNotice(
            DispatcherQueue.HasThreadAccess,
            () => _closingOrSessionEnd,
            () =>
            {
                _textFlushNotice.RecordNoticeShown(pageId, DateTime.UtcNow);
                ShowStatusCore(Loc.T(TextFlushNoticePolicy.MessageKey), null, null);
            },
            work => DispatcherQueue.TryEnqueue(() => work()));
    }
"""),
        new Pin("MainWindow.ShowStatus", "src/Quill/MainWindow.xaml.cs", "private void ShowStatus(string message, string? actionLabel, Action? action)", """
    private void ShowStatus(string message, string? actionLabel, Action? action)
    {
        // Audit 20.10: never let an ordinary status line in the same moment overwrite a
        // just-shown Status.TextFlushFailed warning before the user can see it.
        if (!_textFlushNotice.MayShowOrdinaryStatus(DateTime.UtcNow)) return;
        ShowStatusCore(message, actionLabel, action);
    }
"""),
        new Pin("MainWindow constructor: the Closed handler (commit the recording, then save)", "src/Quill/MainWindow.xaml.cs", "Closed += (_, _) =>\n        {\n            _closingOrSessionEnd = true;", """
        Closed += (_, _) =>
        {
            _closingOrSessionEnd = true;
            CaptureWindowPlacement();
            CommitRecordingForShutdown(4000);
            SaveNow(releasing: true, allowNotice: false);
            Surface.FlushPaint();
            LibraryStore.Flush();
            try { LibraryStore.WriteInFlightChanged -= OnLibraryWriteInFlight; _sessionEnd?.Dispose(); } catch { }
        };
"""),
        new Pin("MainWindow.OnSessionEndMessage (WM_QUERYENDSESSION / WM_ENDSESSION)", "src/Quill/MainWindow.xaml.cs", "private void OnSessionEndMessage(uint message, long wParam)", """
    private void OnSessionEndMessage(uint message, long wParam)
    {
        bool prevClosing = _closingOrSessionEnd;
        _closingOrSessionEnd = true;
        try
        {
            switch (SessionEnd.Decide(message, wParam))
            {
                case SessionEndAction.SaveLibrary:
                    // WM_QUERYENDSESSION: the session may still be cancelled, so the
                    // recording is left running; the notes are written now.
                    SaveNow(allowNotice: false);
                    LibraryStore.Flush();
                    break;
                case SessionEndAction.EndSession:
                    // WM_ENDSESSION, wParam set: the process can be killed as soon as
                    // this returns. Finish a running recording, then save what is
                    // still unsaved (the commit itself is one such change).
                    CommitRecordingForShutdown(2000);
                    if (_pendingSinceTs != null) SaveNow(allowNotice: false);
                    LibraryStore.Flush();
                    break;
            }
        }
        catch (Exception ex)
        {
            LibraryStore.LogNote($"session end ({message:X}): the save failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _closingOrSessionEnd = prevClosing;
        }
    }
"""),
        new Pin("MainWindow.ShowSettingsDialogAsync (change storage folder)", "src/Quill/MainWindow.xaml.cs", "changeBtn.Click += async (_, _) =>\n        {\n            var f = await PickFolderAsync();", """
        changeBtn.Click += async (_, _) =>
        {
            var f = await PickFolderAsync();
            if (f == null) return;
            // Audit 20.10: if a text flush throws, log it and still save into the new folder.
            // Healthy boxes still flush; notify once per page after the save when not closing.
            var pageId = _curPage?.Id ?? Guid.Empty;
            bool flushOk = true;
            TextFlushSafety.FlushAndSave(
                () => Surface.FlushTexts(),
                () => LibraryStore.SetDataFolder(f, _library),
                ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed before changing storage folder: {ex.GetType().Name}: {ex.Message}"),
                ok => flushOk = ok);
            folderText.Text = LibraryStore.Dir;
            ShowStatus(Loc.T("Status.StorageUpdated"));
            NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
        };
"""),
        new Pin("MainWindow.ImportFromLegacy", "src/Quill/MainWindow.xaml.cs", "private void ImportFromLegacy()", """
    private void ImportFromLegacy()
    {
        var legacyPath = System.IO.Path.Combine(LibraryStore.LegacyDir, "library.json");
        var src = LibraryStore.LoadFrom(legacyPath) ?? LibraryStore.LoadFrom(legacyPath + ".bak");
        if (src == null) { ShowStatus("No notebooks found in the previous location."); return; }
        int n = LibraryStore.Merge(_library, src);
        BuildTree();
        ShowStatus(n > 0 ? $"Recovered {n} notebook(s)." : "Those notebooks are already here.");
        SaveNow();
    }
"""),
        new Pin("MainWindow.ImportFromFile", "src/Quill/MainWindow.xaml.cs", "private void ImportFromFile(string path)", """
    private void ImportFromFile(string path)
    {
        var src = LibraryStore.LoadFrom(path);
        if (src == null) { ShowStatus("That file didn't contain any notebooks."); return; }
        int n = LibraryStore.Merge(_library, src);
        BuildTree();
        ShowStatus(n > 0 ? $"Imported {n} notebook(s)." : "Those notebooks are already here.");
        SaveNow();
    }
"""),
        new Pin("MainWindow.ApplyTextContrast", "src/Quill/MainWindow.xaml.cs", "private void ApplyTextContrast()", """
    private void ApplyTextContrast()
    {
        if (_curPage == null || _curPage.Texts.Count == 0) return;
        // The live RichEditBox is the truth for whichever box is open, so pull
        // it into the model BEFORE snapshotting or comparing. The old order
        // flipped the model and then flushed the editor over the top, which
        // silently discarded the flip for the box being edited.
        // Audit 20.10: if the flush fails, stop BEFORE snapshotting _contrastBaseline,
        // rewriting t.Rtf, or calling RebuildTextLayer(), so live typed text stays on screen.
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, TryFlushSurfaceTexts("text contrast"))) return;

        _contrastBaseline ??= _curPage.Texts.ToDictionary(t => t.Id, t => t.Rtf ?? "");

        bool nowDark = PageTheme.Luminance(PaperGround(_curPage)) < 0.5;
        bool moved = false;
        foreach (var t in _curPage.Texts)
        {
            if (!_contrastBaseline.TryGetValue(t.Id, out var original)) continue;   // added mid-session
            var next = FlipTextContrast(original, nowDark);
            if (next == t.Rtf) continue;
            t.Rtf = next;
            moved = true;
        }
        if (moved) Surface.RebuildTextLayer();
    }
"""),
        new Pin("MainWindow.CopyPageImage_Click", "src/Quill/MainWindow.xaml.cs", "private async void CopyPageImage_Click(object sender, RoutedEventArgs e)", """
    private async void CopyPageImage_Click(object sender, RoutedEventArgs e)
    {
        var pageId = _curPage?.Id ?? Guid.Empty;
        bool flushOk = TryFlushSurfaceTexts("copy page image", notify: false);
        var cap = await CapturePageAsync();
        if (cap == null)
        {
            NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
            return;
        }
        try
        {
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)cap.Value.Width, (uint)cap.Value.Height, 96, 96, cap.Value.Pixels);
            await enc.FlushAsync();
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            ShowStatus("Page copied to the clipboard as an image.");
        }
        catch
        {
            ShowStatus("Couldn't copy the page.");
        }
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
    }
"""),
        new Pin("MainWindow.ExportSectionPngs_Click", "src/Quill/MainWindow.xaml.cs", "private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)", """
    private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)
    {
        if (_curSec == null || _curNb == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export section PNGs"))) return;
        var keep = (_curNb, _curSec, _curPage);
        int n = 0;
        _suppressPageFade = true;
        try
        {
            var pages = _curSec.Pages.ToList();
            foreach (var pg in pages)
            {
                var (nb, sec) = FindContext(pg);
                if (nb == null || sec == null) continue;
                SwitchToPage(nb, sec, pg);
                ShowStatus($"Exporting image {n + 1} of {pages.Count}…");
                var cap = await CapturePageAsync();
                if (cap == null) continue;
                await SavePngAsync(System.IO.Path.Combine(folder, $"{++n:00} - {Sanitize(pg.Name)}.png"),
                    cap.Value.Pixels, cap.Value.Width, cap.Value.Height);
            }
        }
        finally
        {
            SwitchToPage(keep.Item1, keep.Item2, keep.Item3);
            _suppressPageFade = false;
        }
        ShowStatus($"Exported {n} PNG{(n == 1 ? "" : "s")}.");
    }
"""),
        new Pin("MainWindow.ExportMarkdownAsync", "src/Quill/MainWindow.xaml.cs", "private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)", """
    private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)
    {
        if (_curNb == null || _curSec == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export markdown"))) return;
        var keep = (_curNb, _curSec, _curPage);
        var nbDir = System.IO.Path.Combine(folder, Sanitize(title));
        var imgDir = System.IO.Path.Combine(nbDir, "images");
        Directory.CreateDirectory(imgDir);
        var md = new System.Text.StringBuilder();
        md.AppendLine($"# {title}");
        int n = 0;
        _suppressPageFade = true;
        try
        {
            foreach (var sec in sections)
            {
                md.AppendLine().AppendLine($"## {sec.Name}");
                foreach (var pg in sec.Pages)
                {
                    SwitchToPage(_curNb, sec, pg);
                    ShowStatus($"Exporting page {++n}…");
                    var cap = await CapturePageAsync();
                    string img = $"images/{n:00}-{Sanitize(pg.Name)}.png";
                    if (cap != null)
                        await SavePngAsync(System.IO.Path.Combine(imgDir, $"{n:00}-{Sanitize(pg.Name)}.png"),
                            cap.Value.Pixels, cap.Value.Width, cap.Value.Height);
                    md.AppendLine().AppendLine($"### {pg.Name}");
                    md.AppendLine($"![{pg.Name}]({img})");
                    var texts = string.Join("\n\n",
                        pg.Texts.Select(t => RtfToText(t.Rtf)).Where(t => !string.IsNullOrWhiteSpace(t)));
                    if (!string.IsNullOrWhiteSpace(texts)) md.AppendLine().AppendLine(texts.Trim());
                    if (!string.IsNullOrWhiteSpace(pg.OcrText)) md.AppendLine().AppendLine("> " + pg.OcrText.Trim());
                }
            }
            File.WriteAllText(System.IO.Path.Combine(nbDir, $"{Sanitize(title)}.md"), md.ToString());
        }
        finally
        {
            SwitchToPage(keep.Item1, keep.Item2, keep.Item3);
            _suppressPageFade = false;
        }
        ShowStatus($"Exported {n} page{(n == 1 ? "" : "s")} as Markdown with images.");
    }
"""),
        new Pin("MainWindow.CollectVectorPagesAsync", "src/Quill/MainWindow.xaml.cs", "private async Task<List<PdfVectorPage>?> CollectVectorPagesAsync(List<NotePage> pages)", """
    private async Task<List<PdfVectorPage>?> CollectVectorPagesAsync(List<NotePage> pages)
    {
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export vector"))) return null;
        var (keepNb, keepSec, keepPage) = (_curNb!, _curSec!, _curPage!);
        var vpages = new List<PdfVectorPage>();
        _suppressPageFade = true;
        try
        {
            foreach (var pg in pages)
            {
                var (nb, sec) = FindContext(pg);
                if (nb == null || sec == null) continue;
                SwitchToPage(nb, sec, pg);
                ShowStatus($"Exporting page {vpages.Count + 1} of {pages.Count}…");
                var vp = await Surface.BuildVectorPageAsync(28);
                if (vp != null) vpages.Add(vp);
            }
        }
        finally
        {
            SwitchToPage(keepNb, keepSec, keepPage);
            _suppressPageFade = false;
        }
        return vpages;
    }
"""),
        new Pin("MainWindow.RunForeignMerge", "src/Quill/MainWindow.xaml.cs", "private void RunForeignMerge()", """
    private void RunForeignMerge()
    {
        try
        {
            var changed = SyncLog.MergeForeign(_library);
            if (changed.Count == 0) return;
            BuildTree();
            if (GalleryPanel.Visibility == Visibility.Visible) BuildGallery();
            Guid mergedPageId = Guid.Empty;
            bool flushOk = true;
            if (_curPage != null && changed.Contains(_curPage.Id))
            {
                mergedPageId = _curPage.Id;
                // Audit 20.10: text flush exception must not abort reloading and saving the merged state.
                // The unflushable box's live text cannot be read, so its model.Rtf keeps its last good
                // flush while healthy boxes still flush; LoadPage then reloads the page from the model.
                flushOk = TryFlushSurfaceTexts("foreign merge", releasing: true, notify: false);
                Surface.LoadPage(_curPage);   // re-render the merged content
            }
            ScheduleSave();                    // persist the merged state
            ShowStatus("Synced changes from another device.");
            if (mergedPageId != Guid.Empty) NotifyTextFlushOutcome(mergedPageId, flushOk, allowNotice: true);
        }
        catch { }
    }
"""),
        new Pin("MainWindow.TryFlushSurfaceTexts", "src/Quill/MainWindow.xaml.cs", "private bool TryFlushSurfaceTexts(string context, bool releasing = false, bool notify = true)", """
    private bool TryFlushSurfaceTexts(string context, bool releasing = false, bool notify = true)
    {
        var pageId = _curPage?.Id ?? Guid.Empty;
        return TextFlushSafety.TryFlush(
            () => Surface.FlushTexts(releasing),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed ({context}): {ex.GetType().Name}: {ex.Message}"),
            notify ? ok => NotifyTextFlushOutcome(pageId, ok, allowNotice: true) : null);
    }
"""),
        new Pin("MainWindow.PageContextText", "src/Quill/MainWindow.xaml.cs", "private string? PageContextText()", """
    private string? PageContextText()
    {
        if (_curPage == null) return "";
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("AI page context"))) return null;
        var texts = string.Join("\n\n",
            _curPage.Texts.Select(t => RtfToText(t.Rtf)).Where(s => !string.IsNullOrWhiteSpace(s)));
        var ocr = string.IsNullOrWhiteSpace(_curPage.OcrText) ? "" : "\n\n[Handwriting]: " + _curPage.OcrText.Trim();
        return (texts + ocr).Trim();
    }
"""),
        new Pin("MainWindow.ExportPng_Click", "src/Quill/MainWindow.xaml.cs", "private async void ExportPng_Click(object sender, RoutedEventArgs e)", """
    private async void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        var pageId = _curPage?.Id ?? Guid.Empty;
        bool flushOk = TryFlushSurfaceTexts("export PNG", notify: false);
        var capture = await CapturePageAsync();
        if (capture == null) { NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true); return; }
        var file = await PickSaveFileAsync(".png", "PNG image");
        if (file == null) { NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true); return; }

        try
        {
            using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)capture.Value.Width, (uint)capture.Value.Height,
                96, 96, capture.Value.Pixels);
            await encoder.FlushAsync();
            ShowStatus($"Exported {file.Name}");
        }
        catch
        {
            ShowStatus("Could not save the PNG. Check the location and try again.");
        }
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
    }
"""),
        new Pin("InkSurface.FlushTextsGuarded", "src/Quill/Controls/InkSurface.cs", "private bool FlushTextsGuarded(bool releasing = false, bool notify = true)", """
    private bool FlushTextsGuarded(bool releasing = false, bool notify = true)
    {
        var pageId = _page?.Id ?? Guid.Empty;
        return TextFlushSafety.TryFlush(
            () => FlushTexts(releasing),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed: {ex.GetType().Name}: {ex.Message}"),
            notify ? ok => TextFlushOutcome?.Invoke(pageId, ok) : null);
    }
"""),
        new Pin("InkSurface.RebuildTextLayer", "src/Quill/Controls/InkSurface.cs", "public void RebuildTextLayer()", """
    public void RebuildTextLayer() => RebuildTextLayer(notifyFlushOutcome: true, forceTeardown: false);
"""),
        new Pin("InkSurface.RebuildTextLayer (core)", "src/Quill/Controls/InkSurface.cs", "private void RebuildTextLayer(bool notifyFlushOutcome, bool forceTeardown)", """
    private void RebuildTextLayer(bool notifyFlushOutcome, bool forceTeardown)
    {
        // persist any live edits before tearing boxes down (prevents resets).
        // §56: RELEASING - every box below is destroyed on the next line, so an
        // edited box may have its trailing empty paragraphs dropped here.
        // Audit 20.10: on an in-page rebuild, stop BEFORE clearing _textLayer/_textUi
        // when a box cannot flush so its live typed text stays on screen; only LoadPage
        // (forceTeardown: true) tears down unconditionally for a new or merged page.
        var op = forceTeardown ? TextFlushOp.SaveOrForcedReload : TextFlushOp.InPageRebuildOrSnapshot;
        if (!TextFlushSafety.ShouldProceed(op, FlushTextsGuarded(releasing: true, notify: notifyFlushOutcome))) return;
        _textLayer.Children.Clear();
        _textUi.Clear();
        // §50: the reach baselines and the touch latches belong to the boxes
        // that are being destroyed. FlushTexts above has already had its last
        // look at them, so clearing here cannot lose an edit - and carrying a
        // stale baseline into a freshly built box would compare the new
        // document against an old one.
        _textReached.Clear();
        _textTouched.Clear();
        _trimRefused.Clear();   // 56.9: the release is over
        ActiveTextBox = null;
        LastTextBox = null;
        if (_page == null) return;
        foreach (var t in _page.Texts)
        {
            // §49: a text box is a XAML overlay, not a Win2D mark, so the layer
            // answer lands here instead of in a draw call. A hidden layer's box
            // is NOT BUILT AT ALL rather than built and collapsed - a
            // RichEditBox that exists is focusable, hit-testable and Tab-
            // reachable, so a collapsed one would still be a way to type into
            // a layer the user cannot see.
            // §58.10 ruling A: the one fact, PageLayers.IsVisible (hidden OR 0%).
            if (!PageLayers.IsVisible(_page, t.LayerKey)) continue;
            float lm = LayerMultiplier(t.LayerKey);
            BuildTextUi(t);
            // The multiplier rides on the CONTAINER's render opacity, which is a
            // property of this frame's visual and not of the element. 18.8's
            // "never written back" is kept because there is nothing here that
            // could write: t is only read.
            if (lm < 1f && _textUi.TryGetValue(t.Id, out var ui)) ui.Container.Opacity = lm;
        }
    }
"""),
        new Pin("InkSurface.FlushTexts", "src/Quill/Controls/InkSurface.cs", "public void FlushTexts(bool releasing)", """
    public void FlushTexts(bool releasing)
    {
        if (_page == null) return;
        var page = _page;
        TextFlushSafety.FlushAll(_textUi, entry =>
        {
            var (id, ui) = entry;
            var model = page.Texts.FirstOrDefault(t => t.Id == id);
            if (model == null) return;
            bool reached = _textReached.ContainsKey(id);
            bool touched = _textTouched.Contains(id);
            _textReached.TryGetValue(id, out string? baseline);
            _trimRefused.TryGetValue(id, out string? refusedLive);
            // §50 and §56, in order: NeedsTheDocument, ShouldWriteBack on the
            // UNTRIMMED document (so the trim can never be the difference that
            // makes a box look edited), 56.9's refused-trim latch, MayTrim, the
            // trim. 56.9: the whole per-box step lives in Services/TextTrim.cs
            // so that tools/TrimEngineProof can compile it and replay this
            // flush order against the RichEdit engine this box is built on.
            var outcome = TextTrim.FlushBox(ui.Box.Document, model.Rtf, reached, touched, baseline, releasing,
                                            ref refusedLive, out string? live, out string? toStore);
            if (refusedLive is null) _trimRefused.Remove(id);
            else _trimRefused[id] = refusedLive;
            // §46.2: this is where a flattened document is written OVER the
            // model, so the probe records what is about to be saved.
            if (GeometryProbe.On && live != null)
            {
                GeometryProbe.Write("[3.3]", $"flush id={id} -> {ProbeCtbl(live)}");
                if (outcome == TextTrim.FlushOutcome.NotWritten)
                    GeometryProbe.Write("[8.7]", $"flush id={id} SKIPPED reached={reached} touched={touched}");
                else if (outcome == TextTrim.FlushOutcome.RefusalKept)
                    GeometryProbe.Write("[8.7]", $"flush id={id} KEPT the untrimmed edit over a refused trim's restore");
                else if (outcome == TextTrim.FlushOutcome.Trimmed && toStore != null)
                    GeometryProbe.Write("[8.7]", $"flush id={id} TRIMMED {live.Length} -> {toStore.Length}");
            }
            if (toStore != null) model.Rtf = toStore;
        });
    }
"""),
    };
}
