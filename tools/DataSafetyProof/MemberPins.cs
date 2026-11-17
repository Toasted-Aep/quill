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
        TextFlushSafety.FlushAndSave(
            () => Surface.FlushTexts(releasing),
            () => LibraryStore.Save(_library),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed, the save itself goes on: {ex.GetType().Name}: {ex.Message}"),
            ok => NotifyTextFlushOutcome(pageId, ok, allowNotice));
        _pendingSinceTs = null;   // everything up to here is in the write that was just queued
        // A save that had to repair the model, or could not serialise it, says so
        // here, on the UI thread, in the same breath - not up to 20 s later when
        // the sync timer polls, which a close would never reach. SaveNow also runs
        // while the window closes, when a status line may already be gone.
        try { ReportStorageProblems(); } catch { }
    }
"""),
        new Pin("MainWindow.NotifyTextFlushOutcome", "src/Quill/MainWindow.xaml.cs", "private void NotifyTextFlushOutcome(Guid pageId, bool flushSucceeded, bool allowNotice)", """
    private void NotifyTextFlushOutcome(Guid pageId, bool flushSucceeded, bool allowNotice)
    {
        if (!_textFlushNotice.RecordOutcome(pageId, flushSucceeded, allowNotice && !_closingOrSessionEnd)) return;
        TextFlushNoticePolicy.DispatchNotice(
            DispatcherQueue.HasThreadAccess,
            () => _closingOrSessionEnd,
            () => ShowStatus(Loc.T(TextFlushNoticePolicy.MessageKey)),
            work => DispatcherQueue.TryEnqueue(() => work()));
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
        new Pin("MainWindow.ApplyTextContrast", "src/Quill/MainWindow.xaml.cs", "private void ApplyTextContrast()", """
    private void ApplyTextContrast()
    {
        if (_curPage == null || _curPage.Texts.Count == 0) return;
        // The live RichEditBox is the truth for whichever box is open, so pull
        // it into the model BEFORE snapshotting or comparing. The old order
        // flipped the model and then flushed the editor over the top, which
        // silently discarded the flip for the box being edited.
        var pageId = _curPage.Id;
        bool flushOk = TryFlushSurfaceTexts("text contrast", notify: false);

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
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
    }
"""),
        new Pin("MainWindow.PageContextText", "src/Quill/MainWindow.xaml.cs", "private string PageContextText()", """
    private string PageContextText()
    {
        if (_curPage == null) return "";
        TryFlushSurfaceTexts("AI page context");
        var texts = string.Join("\n\n",
            _curPage.Texts.Select(t => RtfToText(t.Rtf)).Where(s => !string.IsNullOrWhiteSpace(s)));
        var ocr = string.IsNullOrWhiteSpace(_curPage.OcrText) ? "" : "\n\n[Handwriting]: " + _curPage.OcrText.Trim();
        return (texts + ocr).Trim();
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
    public void RebuildTextLayer() => RebuildTextLayer(notifyFlushOutcome: true);
"""),
        new Pin("InkSurface.RebuildTextLayer (core)", "src/Quill/Controls/InkSurface.cs", "private void RebuildTextLayer(bool notifyFlushOutcome)", """
    private void RebuildTextLayer(bool notifyFlushOutcome)
    {
        // persist any live edits before tearing boxes down (prevents resets).
        // §56: RELEASING - every box below is destroyed on the next line, so an
        // edited box may have its trailing empty paragraphs dropped here.
        // Audit 20.10: a throwing box must never abort teardown/rebuild (which
        // would leave the broken box in _textUi over an updated model).
        FlushTextsGuarded(releasing: true, notify: notifyFlushOutcome);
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
