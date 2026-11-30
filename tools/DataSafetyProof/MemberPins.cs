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
        // round 8 (59.61): a release never raises a box's LostFocus, so a box THIS PAGE VISIT made
        // (the Text tool's, or a paste's) that is empty NOW is discarded here, as LostFocus would
        // have done it. NOT "empty when first reached": a Text-tool box is reached after its first
        // key, so that baseline is never empty (the first round 8 attempt's rule, 59.61). A box that
        // was on the page when it was loaded is kept, emptied by hand or not (open question 59.67).
        if (releasing) { try { Surface.DiscardEmptyBoxesOnRelease(); } catch { } }   // never lets the save fail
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
        // Audit 20.10 (R4 & R3): evaluate TextFlushFailed first with WriteError state so a failed
        // save shows ONLY the write error (never "Everything else was saved.") without counting the
        // page as told; when WriteError is clear, any RepairNotice or ConflictWarning waits behind
        // the hold in _statusQueue instead of being overwritten unseen.
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice);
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
        bool writeErrorActive = LibraryStore.WriteError != null;
        bool shouldNotify = _textFlushNotice.RecordOutcome(
            pageId, flushSucceeded, allowNotice && !_closingOrSessionEnd, writeErrorActive);
        if (flushSucceeded)
        {
            TextFlushNoticePolicy.DispatchNotice(
                DispatcherQueue.HasThreadAccess,
                () => _closingOrSessionEnd,
                () =>
                {
                    var next = _statusQueue.ReleaseHoldForPage(pageId, DateTime.UtcNow, _closingOrSessionEnd);
                    if (next != null) DisplayQueuedStatusEntry(next);
                },
                work => DispatcherQueue.TryEnqueue(() => work()));
            return;
        }
        if (!shouldNotify) return;
        TextFlushNoticePolicy.DispatchNotice(
            DispatcherQueue.HasThreadAccess,
            () => _closingOrSessionEnd,
            () =>
            {
                if (LibraryStore.WriteError != null)
                {
                    _textFlushNotice.UntellPage(pageId);
                    return;
                }
                var now = DateTime.UtcNow;
                var entry = new StatusEntry(
                    Loc.T(TextFlushNoticePolicy.MessageKey),
                    StatusSeverity.Serious,
                    Kind: StatusEntryKind.TextFlushFailed,
                    PageId: pageId);
                var res = _statusQueue.Submit(entry, now, _closingOrSessionEnd);
                if (res.Outcome == StatusSubmitOutcome.ShownNow && res.ToShow != null)
                {
                    if (DisplayStatusEntry(res.ToShow))
                        _textFlushNotice.RecordNoticeShown(pageId, now);
                    else
                    {
                        _statusQueue.DismissCurrent();
                        _textFlushNotice.UntellPage(pageId);
                    }
                }
                else if (res.Outcome == StatusSubmitOutcome.Dropped)
                {
                    _textFlushNotice.UntellPage(pageId);
                }
            },
            work => DispatcherQueue.TryEnqueue(() => work()));
    }
"""),
        new Pin("MainWindow.NotifyTextFlushStopped", "src/Quill/MainWindow.xaml.cs", "private void NotifyTextFlushStopped(Guid pageId)", """
    private void NotifyTextFlushStopped(Guid pageId)
    {
        if (!_textFlushNotice.RecordStopped(!_closingOrSessionEnd)) return;
        TextFlushNoticePolicy.DispatchNotice(
            DispatcherQueue.HasThreadAccess,
            () => _closingOrSessionEnd,
            () =>
            {
                var now = DateTime.UtcNow;
                var entry = new StatusEntry(
                    Loc.T(TextFlushNoticePolicy.StoppedMessageKey),
                    StatusSeverity.Serious,
                    Kind: StatusEntryKind.TextFlushStopped,
                    PageId: pageId);
                var res = _statusQueue.Submit(entry, now, _closingOrSessionEnd);
                if (res.Outcome == StatusSubmitOutcome.ShownNow && res.ToShow != null)
                {
                    if (DisplayStatusEntry(res.ToShow))
                        _textFlushNotice.RecordStoppedShown(pageId, now);
                    else
                        _statusQueue.DismissCurrent();
                }
            },
            work => DispatcherQueue.TryEnqueue(() => work()));
    }
"""),
        new Pin("MainWindow.ReportStorageProblems", "src/Quill/MainWindow.xaml.cs", "private void ReportStorageProblems()", """
    private void ReportStorageProblems()
    {
        // The save repaired invalid numbers in the model (or loaded a library that
        // carried them). Latch ONLY if the line was shown or queued (never dropped).
        var rn = LibraryStore.RepairNotice;
        if (rn != null && rn != _shownRepair && ShowProblem(rn.Replace("\n", " ")))
            _shownRepair = rn;
        var we = LibraryStore.WriteError;
        if (we != null)
        {
            // While this is set, NOTHING the user types is reaching library.json.
            // Announcing it once would let the status bar fade after a few seconds
            // and leave the app looking healthy for the rest of the session, so
            // the warning is repeated for as long as the condition lasts.
            if ((we != _shownWriteError ||
                 DateTime.UtcNow - _shownWriteErrorAt > TimeSpan.FromSeconds(60)) &&
                ShowWriteError(we.Replace("\n", " ")))
            {
                _shownWriteError = we;
                _shownWriteErrorAt = DateTime.UtcNow;
            }
            return;
        }
        _shownWriteError = null;
        var cw = LibraryStore.ConflictWarning;
        if (cw != null && cw != _shownConflict && ShowProblem(cw.Replace("\n", " ")))
            _shownConflict = cw;
    }
"""),
        new Pin("MainWindow.ShowStatus", "src/Quill/MainWindow.xaml.cs", "private void ShowStatus(string message) =>", """
    private void ShowStatus(string message) => SubmitStatusEntry(new StatusEntry(message, StatusSeverity.Ordinary, Kind: StatusEntryKind.Ordinary));
"""),
        new Pin("MainWindow.SubmitStatusEntry", "src/Quill/MainWindow.xaml.cs", "private bool SubmitStatusEntry(StatusEntry entry)", """
    private bool SubmitStatusEntry(StatusEntry entry)
    {
        var now = DateTime.UtcNow;
        var res = _statusQueue.Submit(entry, now, _closingOrSessionEnd);
        foreach (var invalidatedPage in res.InvalidatedPageIds)
            _textFlushNotice.UntellPage(invalidatedPage);
        if (entry.Kind == StatusEntryKind.WriteError)
            _textFlushNotice.OnWriteErrorDetected(now);
        if (res.Outcome == StatusSubmitOutcome.Dropped) return false;
        if (res.Outcome == StatusSubmitOutcome.Queued) return true;
        if (res.ToShow == null) return false;
        if (!DisplayStatusEntry(res.ToShow))
        {
            _statusQueue.DismissCurrent();
            return false;
        }
        return true;
    }
"""),
        new Pin("MainWindow constructor: the Closed handler (commit the recording, then save)", "src/Quill/MainWindow.xaml.cs", "Closed += (_, _) =>\n        {\n            _closingOrSessionEnd = true;", """
        Closed += (_, _) =>
        {
            _closingOrSessionEnd = true;
            _statusQueue.Clear();
            _statusTimer.Stop();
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
                    // this returns. Drop any queued status lines, finish a running
                    // recording, then save what is still unsaved.
                    _sessionEnding = true;
                    _statusQueue.Clear();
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
            NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
            try { ReportStorageProblems(); } catch { }
            ShowStatus(Loc.T("Status.StorageUpdated"));
        };
"""),
        new Pin("MainWindow.ImportFromLegacy", "src/Quill/MainWindow.xaml.cs", "private void ImportFromLegacy()", """
    private void ImportFromLegacy()
    {
        var legacyPath = System.IO.Path.Combine(LibraryStore.LegacyDir, "library.json");
        var src = LibraryStore.LoadFrom(legacyPath) ?? LibraryStore.LoadFrom(legacyPath + ".bak");
        if (src == null) { ShowProblem("No notebooks found in the previous location."); return; }
        int n = LibraryStore.Merge(_library, src);
        BuildTree();
        SaveNow();
        ShowStatus(n > 0 ? $"Recovered {n} notebook(s)." : "Those notebooks are already here.");
    }
"""),
        new Pin("MainWindow.ImportFromFile", "src/Quill/MainWindow.xaml.cs", "private void ImportFromFile(string path)", """
    private void ImportFromFile(string path)
    {
        var src = LibraryStore.LoadFrom(path);
        if (src == null) { ShowProblem("That file didn't contain any notebooks."); return; }
        int n = LibraryStore.Merge(_library, src);
        BuildTree();
        SaveNow();
        ShowStatus(n > 0 ? $"Imported {n} notebook(s)." : "Those notebooks are already here.");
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
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, TryFlushSurfaceTexts("text contrast", stopOnFail: true))) return;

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
        NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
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
            ShowProblem("Couldn't copy the page.");
        }
    }
"""),
        new Pin("MainWindow.ExportSectionPngs_Click", "src/Quill/MainWindow.xaml.cs", "private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)", """
    private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)
    {
        if (_curSec == null || _curNb == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export section PNGs", stopOnFail: true))) return;
        var keep = (_curNb, _curSec, _curPage);
        int n = 0;
        bool aborted = false;
        _suppressPageFade = true;
        try
        {
            var pages = _curSec.Pages.ToList();
            foreach (var pg in pages)
            {
                var (nb, sec) = FindContext(pg);
                if (nb == null || sec == null) continue;
                if (!SwitchToPageInternal(nb, sec, pg))
                {
                    NotifyTextFlushStopped(_curPage?.Id ?? Guid.Empty);
                    aborted = true;
                    break;
                }
                ShowStatus($"Exporting image {n + 1} of {pages.Count}…");
                var cap = await CapturePageAsync();
                if (cap == null) continue;
                await SavePngAsync(System.IO.Path.Combine(folder, $"{++n:00} - {Sanitize(pg.Name)}.png"),
                    cap.Value.Pixels, cap.Value.Width, cap.Value.Height);
            }
        }
        finally
        {
            if (!ReferenceEquals(_curPage, keep.Item3))
                SwitchToPageInternal(keep.Item1, keep.Item2, keep.Item3);
            _suppressPageFade = false;
        }
        if (!aborted) ShowStatus($"Exported {n} PNG{(n == 1 ? "" : "s")}.");
    }
"""),
        new Pin("MainWindow.ExportMarkdownAsync", "src/Quill/MainWindow.xaml.cs", "private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)", """
    private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)
    {
        if (_curNb == null || _curSec == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export markdown", stopOnFail: true))) return;
        var keep = (_curNb, _curSec, _curPage);
        var nbDir = System.IO.Path.Combine(folder, Sanitize(title));
        var imgDir = System.IO.Path.Combine(nbDir, "images");
        Directory.CreateDirectory(imgDir);
        var md = new System.Text.StringBuilder();
        md.AppendLine($"# {title}");
        int n = 0;
        bool aborted = false;
        _suppressPageFade = true;
        try
        {
            foreach (var sec in sections)
            {
                md.AppendLine().AppendLine($"## {sec.Name}");
                foreach (var pg in sec.Pages)
                {
                    if (!SwitchToPageInternal(_curNb, sec, pg))
                    {
                        NotifyTextFlushStopped(_curPage?.Id ?? Guid.Empty);
                        aborted = true;
                        break;
                    }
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
                if (aborted) break;
            }
            if (!aborted)
                File.WriteAllText(System.IO.Path.Combine(nbDir, $"{Sanitize(title)}.md"), md.ToString());
        }
        finally
        {
            if (!ReferenceEquals(_curPage, keep.Item3))
                SwitchToPageInternal(keep.Item1, keep.Item2, keep.Item3);
            _suppressPageFade = false;
        }
        if (!aborted) ShowStatus($"Exported {n} page{(n == 1 ? "" : "s")} as Markdown with images.");
    }
"""),
        new Pin("MainWindow.CollectVectorPagesAsync", "src/Quill/MainWindow.xaml.cs", "private async Task<List<PdfVectorPage>?> CollectVectorPagesAsync(List<NotePage> pages)", """
    private async Task<List<PdfVectorPage>?> CollectVectorPagesAsync(List<NotePage> pages)
    {
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export vector", stopOnFail: true))) return null;
        var (keepNb, keepSec, keepPage) = (_curNb!, _curSec!, _curPage!);
        var vpages = new List<PdfVectorPage>();
        bool aborted = false;
        _suppressPageFade = true;
        try
        {
            foreach (var pg in pages)
            {
                var (nb, sec) = FindContext(pg);
                if (nb == null || sec == null) continue;
                if (!SwitchToPageInternal(nb, sec, pg))
                {
                    NotifyTextFlushStopped(_curPage?.Id ?? Guid.Empty);
                    aborted = true;
                    break;
                }
                ShowStatus($"Exporting page {vpages.Count + 1} of {pages.Count}…");
                var vp = await Surface.BuildVectorPageAsync(28);
                if (vp == null)
                {
                    aborted = true;
                    break;
                }
                vpages.Add(vp);
            }
        }
        finally
        {
            if (!ReferenceEquals(_curPage, keepPage))
                SwitchToPageInternal(keepNb, keepSec, keepPage);
            _suppressPageFade = false;
        }
        return aborted ? null : vpages;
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
            if (_curPage != null && changed.Contains(_curPage.Id) && !_leaveOrCloseDialogOpen)
            {
                mergedPageId = _curPage.Id;
                // Audit 20.10: text flush exception must not abort reloading and saving the merged state.
                // The unflushable box's live text cannot be read, so its model.Rtf keeps its last good
                // flush while healthy boxes still flush; LoadPage then reloads the page from the model.
                flushOk = TryFlushSurfaceTexts("foreign merge", releasing: true, notify: false);
                Surface.LoadPage(_curPage);   // re-render the merged content
            }
            ScheduleSave();                    // persist the merged state
            if (mergedPageId != Guid.Empty) NotifyTextFlushOutcome(mergedPageId, flushOk, allowNotice: true);
            ShowStatus("Synced changes from another device.");
        }
        catch { }
    }
"""),
        new Pin("MainWindow.TryFlushSurfaceTexts", "src/Quill/MainWindow.xaml.cs", "private bool TryFlushSurfaceTexts(string context, bool releasing = false, bool notify = true, bool stopOnFail = false)", """
    private bool TryFlushSurfaceTexts(string context, bool releasing = false, bool notify = true, bool stopOnFail = false)
    {
        var pageId = _curPage?.Id ?? Guid.Empty;
        return TextFlushSafety.TryFlush(
            () => Surface.FlushTexts(releasing),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed ({context}): {ex.GetType().Name}: {ex.Message}"),
            notify ? ok =>
            {
                if (!ok && stopOnFail) NotifyTextFlushStopped(pageId);
                else NotifyTextFlushOutcome(pageId, ok, allowNotice: true);
            } : null);
    }
"""),
        new Pin("MainWindow.PageContextText", "src/Quill/MainWindow.xaml.cs", "private string? PageContextText()", """
    private string? PageContextText()
    {
        if (_curPage == null) return "";
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("AI page context", stopOnFail: true))) return null;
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

        NotifyTextFlushOutcome(pageId, flushOk, allowNotice: true);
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
            ShowProblem("Could not save the PNG. Check the location and try again.");
        }
    }
"""),
        new Pin("InkSurface.FlushTextsGuarded", "src/Quill/Controls/InkSurface.cs", "private bool FlushTextsGuarded(bool releasing = false, bool notify = true, bool stopOnFail = false)", """
    private bool FlushTextsGuarded(bool releasing = false, bool notify = true, bool stopOnFail = false)
    {
        var pageId = _page?.Id ?? Guid.Empty;
        return TextFlushSafety.TryFlush(
            () => FlushTexts(releasing),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed: {ex.GetType().Name}: {ex.Message}"),
            notify ? ok =>
            {
                if (!ok && stopOnFail) TextFlushStopped?.Invoke(pageId);
                else TextFlushOutcome?.Invoke(pageId, ok);
            } : null);
    }
"""),
        new Pin("InkSurface.DeleteSelection", "src/Quill/Controls/InkSurface.cs", "public bool DeleteSelection()", """
    public bool DeleteSelection()
    {
        // 16.2's padlock. A lock that stops a drag but not a delete is not a
        // lock; the waste bin greys instead, so the refusal is visible before it
        // is attempted rather than after.
        if (_page == null || AnyLocked) return false;
        if (_activeShape != null)
        {
            int idx = _page.Shapes.IndexOf(_activeShape);
            PushAction(new RemoveShapesAction(new List<(int, ShapeElement)> { (idx, _activeShape) }), _page);
            _activeShape = null;
            _canvas.Invalidate();
            ContentChanged?.Invoke();
            return true;
        }
        if (!HasMultiSelection) return false;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        var strokes = _selected.ToList();
        var shapes = _selShapes.ToList();
        var texts = _selTexts.ToList();
        PushAction(new RemoveMixedAction(strokes, shapes, texts), _page);
        ClearSelection();
        RebuildTextLayer();
        ContentChanged?.Invoke();
        return true;
    }
"""),
        new Pin("InkSurface.CopySelection", "src/Quill/Controls/InkSurface.cs", "public bool CopySelection()", """
    public bool CopySelection()
    {
        CommitActiveSelection();
        _lastCopied = CanvasSubject.None;   // a copy that does not happen leaves no subject for a cut
        // save-flush: a copy that cannot flush its live text boxes copies nothing (the clones would carry a
        // broken box's stale stored text) and says so (false); nothing selected is false as well
        if (!HasMultiSelection && _activeShape == null) return false;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        _lastCopied = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape);
        var held = _lastCopied.Copy();
        if (held == null) return false;
        _clipStrokes = held.Strokes;
        _clipShapes = held.Shapes;
        _clipTexts = held.Texts;
        CanvasClipboardToken = Services.CanvasCopyMark.NewToken();
        return true;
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
        if (!TextFlushSafety.ShouldProceed(op, FlushTextsGuarded(releasing: true, notify: notifyFlushOutcome, stopOnFail: !forceTeardown))) return;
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
        _textStoredBeforeEdit.Clear();   // 59.41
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
        _lastFailedFlushBoxId = null;
        TextFlushSafety.FlushAll(_textUi, entry =>
        {
            var (id, ui) = entry;
            var model = page.Texts.FirstOrDefault(t => t.Id == id);
            if (model == null) return;
            try
            {
                bool reached = _textReached.ContainsKey(id);
                bool touched = _textTouched.Contains(id);
                _textReached.TryGetValue(id, out string? baseline);
                _trimRefused.TryGetValue(id, out string? refusedLive);
                _textStoredBeforeEdit.TryGetValue(id, out string? storedBeforeEdit);
                // §50 and §56, in order: NeedsTheDocument, ShouldWriteBack on the
                // UNTRIMMED document (so the trim can never be the difference that
                // makes a box look edited), 56.9's refused-trim latch, MayTrim, the
                // trim. 56.9: the whole per-box step lives in Services/TextTrim.cs
                // so that tools/TrimEngineProof can compile it and replay this
                // flush order against the RichEdit engine this box is built on.
                var outcome = TextTrim.FlushBox(ui.Box.Document, model.Rtf, reached, touched, baseline, releasing,
                                                ref refusedLive, ref storedBeforeEdit, out string? live, out string? toStore);
                if (refusedLive is null) _trimRefused.Remove(id);
                else _trimRefused[id] = refusedLive;
                if (storedBeforeEdit is null) _textStoredBeforeEdit.Remove(id);
                else _textStoredBeforeEdit[id] = storedBeforeEdit;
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
                    else if (outcome == TextTrim.FlushOutcome.Restored)
                        GeometryProbe.Write("[8.7]", $"flush id={id} RESTORED: the box is back at its reach baseline and the model gets what it shows (the pre-edit text if that is its words, else the box's own serialisation)");
                }
                if (toStore != null) model.Rtf = toStore;
            }
            catch
            {
                _lastFailedFlushBoxId ??= id;
                throw;
            }
        });
    }
"""),
        new Pin("InkSurface.FocusUnflushableTextBox", "src/Quill/Controls/InkSurface.cs", "public bool FocusUnflushableTextBox()", """
    public bool FocusUnflushableTextBox()
    {
        try
        {
            RichEditBox? target = null;
            if (_lastFailedFlushBoxId is Guid id && _textUi.TryGetValue(id, out var ui))
                target = ui.Box;
            target ??= ActiveTextBox ?? LastTextBox;
            if (target == null) return false;
            bool ok = target.Focus(FocusState.Programmatic);
            if (ok)
            {
                ActiveTextBox = target;
                ActiveTextChanged?.Invoke(target);
            }
            return ok;
        }
        catch
        {
            return false;
        }
    }
"""),
        new Pin("MainWindow.TryShowTextFlushPromptAsync", "src/Quill/MainWindow.xaml.cs", "private async Task<bool?> TryShowTextFlushPromptAsync(string titleKey, string bodyKey, string stayKey, string proceedKey)", """
    private async Task<bool?> TryShowTextFlushPromptAsync(string titleKey, string bodyKey, string stayKey, string proceedKey)
    {
        try
        {
            var xamlRoot = RootGrid?.XamlRoot;
            if (xamlRoot == null) return null;
            var dlg = new ContentDialog
            {
                Title = Loc.T(titleKey),
                Content = new TextBlock
                {
                    Text = Loc.T(bodyKey),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 440,
                },
                PrimaryButtonText = Loc.T(proceedKey),
                CloseButtonText = Loc.T(stayKey),
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = xamlRoot,
            };
            var res = await dlg.ShowAsync();
            if (_closingOrSessionEnd || _sessionEnding) return null;
            return res == ContentDialogResult.Primary;
        }
        catch
        {
            // Another ContentDialog is already open, or XamlRoot cannot host a dialog -> STAY.
            return null;
        }
    }
"""),
        new Pin("MainWindow.OnAppWindowClosing", "src/Quill/MainWindow.xaml.cs", "private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)", """
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowCloseWithoutPrompt) return;
        bool isSessionEnd = _closingOrSessionEnd || _sessionEnding;
        bool hasCurrentPage = _libraryReady && _curPage != null;
        if (PageLeaveClosePolicy.DecideCloseWindow(hasCurrentPage, flushOk: false, isSessionEnd) == CloseWindowDecision.Proceed)
            return;
        if (_leaveOrCloseDialogOpen)
        {
            args.Cancel = true;
            return;
        }
        bool flushOk = TryFlushSurfaceTexts("close window", releasing: false, notify: false);
        if (PageLeaveClosePolicy.DecideCloseWindow(hasCurrentPage, flushOk, isSessionEnd) == CloseWindowDecision.Proceed)
        {
            _allowCloseWithoutPrompt = true;
            return;
        }
        args.Cancel = true;
        _ = AskCloseAfterCancelAsync();
    }
"""),
        new Pin("MainWindow.RequestWindowCloseAsync", "src/Quill/MainWindow.xaml.cs", "private Task<bool> RequestWindowCloseAsync()", """
    private Task<bool> RequestWindowCloseAsync()
    {
        if (_allowCloseWithoutPrompt)
        {
            Close();
            return Task.FromResult(true);
        }
        return PageLeaveClosePolicy.GateCloseWindowAsync(
            hasCurrentPage: _libraryReady && _curPage != null,
            isSessionEnd: _closingOrSessionEnd || _sessionEnding,
            tryCheckFlush: () => TryFlushSurfaceTexts("close window", releasing: false, notify: false),
            isPromptOpen: () => _leaveOrCloseDialogOpen,
            setPromptOpen: open => _leaveOrCloseDialogOpen = open,
            askUser: () => TryShowTextFlushPromptAsync(
                PageLeaveClosePolicy.CloseTitleKey,
                PageLeaveClosePolicy.CloseBodyKey,
                PageLeaveClosePolicy.CloseStayKey,
                PageLeaveClosePolicy.CloseGoKey),
            performClose: CompleteWindowClose,
            onStay: () => Surface.FocusUnflushableTextBox());
    }
"""),
        new Pin("MainWindow.GateLeaveCurrentPageAsync", "src/Quill/MainWindow.xaml.cs", "private Task<LeavePageResult> GateLeaveCurrentPageAsync(Guid targetPageId)", """
    private Task<LeavePageResult> GateLeaveCurrentPageAsync(Guid targetPageId)
    {
        return PageLeaveClosePolicy.GateLeavePageAsync(
            currentPageId: _curPage?.Id ?? Guid.Empty,
            targetPageId: targetPageId,
            route: LeavePageRoute.User,
            tryCheckFlush: () => TryFlushSurfaceTexts("leave page", releasing: false, notify: false),
            isPromptOpen: () => _leaveOrCloseDialogOpen,
            setPromptOpen: open => _leaveOrCloseDialogOpen = open,
            askUser: () => TryShowTextFlushPromptAsync(
                PageLeaveClosePolicy.LeaveTitleKey,
                PageLeaveClosePolicy.LeaveBodyKey,
                PageLeaveClosePolicy.LeaveStayKey,
                PageLeaveClosePolicy.LeaveGoKey),
            markPageTold: id => _textFlushNotice.MarkPageTold(id),
            onStay: () =>
            {
                if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();
                Surface.FocusUnflushableTextBox();
            });
    }
"""),
        new Pin("MainWindow.SearchResult_Click", "src/Quill/MainWindow.xaml.cs", "private async void SearchResult_Click(object sender, ItemClickEventArgs e)", """
    private async void SearchResult_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SearchHit hit) return;
        if (PageLeaveClosePolicy.DecideLeavePage(_curPage?.Id ?? Guid.Empty, hit.Page.Id, flushOk: false, LeavePageRoute.User) == LeavePageDecision.Nothing)
        {
            // the page is already open: just put the gallery and the flyout away, no reload
            SearchBtn.Flyout?.Hide();
            if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();
            return;
        }
        if (!await EnsureUnlockedAsync(hit.Nb)) return;
        if (await SwitchToPageUserAsync(hit.Nb, hit.Sec, hit.Page, beforeSwitch: BuildTree) != LeavePageResult.Proceed)
        {
            SearchBtn.Flyout?.Hide();   // Stay: the gallery close already happened in onStay
            return;
        }

        // the search flyout is anchored to the gallery's button when the gallery is up: put both away
        // BEFORE the jump so the page is on screen when it centres
        SearchBtn.Flyout?.Hide();
        if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();

        // jump to the exact spot the text was found (#46)
        try
        {
            if (hit.TextHit != null)
            {
                Surface.CenterOnWorld(hit.TextHit.X + hit.TextHit.Width / 2, hit.TextHit.Y + 30);
            }
            else if (hit.OcrHit)
            {
                var rect = await FindInkWordRectAsync(hit.Page, hit.Query);
                if (rect is Rect r)
                    Surface.CenterOnWorld(r.X + r.Width / 2, r.Y + r.Height / 2);
            }
        }
        catch { /* navigation is best-effort */ }
    }
"""),
        new Pin("MainWindow.ConfirmLeaveForDeleteAsync", "src/Quill/MainWindow.xaml.cs", "private async Task<bool> ConfirmLeaveForDeleteAsync(object? target)", """
    private async Task<bool> ConfirmLeaveForDeleteAsync(object? target)
    {
        if (!ContainsCurrentPage(target)) return true;
        return await GateLeaveCurrentPageAsync(Guid.Empty) == LeavePageResult.Proceed;
    }
"""),
        new Pin("MainWindow.SwitchToPageUserAsync", "src/Quill/MainWindow.xaml.cs", "private async Task<LeavePageResult> SwitchToPageUserAsync(Notebook nb, Section sec, NotePage page, Action? beforeSwitch = null)", """
    private async Task<LeavePageResult> SwitchToPageUserAsync(Notebook nb, Section sec, NotePage page, Action? beforeSwitch = null)
    {
        var gate = await GateLeaveCurrentPageAsync(page.Id);
        if (gate != LeavePageResult.Proceed) return gate;
        beforeSwitch?.Invoke();
        return SwitchToPageInternal(nb, sec, page) ? LeavePageResult.Proceed : LeavePageResult.Stay;
    }
"""),
        new Pin("MainWindow.NotebookTree_ItemInvoked", "src/Quill/MainWindow.xaml.cs", "private async void NotebookTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)", """
    private async void NotebookTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        object? item = args.InvokedItem;
        if (item is TreeViewNode node) item = node.Content;
        if (item == null) return;
        var prevSel = _selNode;
        _selNode = FindNode(item);

        if (item is NotePage page)
        {
            var (nb, sec) = FindContext(page);
            if (nb != null && sec != null)
            {
                if (PageLeaveClosePolicy.DecideLeavePage(_curPage?.Id ?? Guid.Empty, page.Id, flushOk: false, LeavePageRoute.User) == LeavePageDecision.Nothing)
                    return;
                if (!await EnsureUnlockedAsync(nb))
                {
                    RestoreTreeSelection(prevSel);
                    return;
                }
                if (await SwitchToPageUserAsync(nb, sec, page) == LeavePageResult.Stay)
                    RestoreTreeSelection(prevSel);
            }
        }
    }
"""),
    };

    /// <summary>Round 4c: compared with comments and blank lines removed and every line trimmed. A Whole pin
    /// must equal its whole member; otherwise the lines must appear exactly once, consecutively, INSIDE Member.</summary>
    public sealed record FragmentPin(string Label, string File, string Member, string Fragment, bool Whole);

    public static readonly FragmentPin[] Fragments =
    {
        new FragmentPin("MainWindow.OpenNotebookAsync (gallery 'Open first page': Stay stays, same page does nothing)", "src/Quill/MainWindow.xaml.cs", "private async Task<LeavePageResult> OpenNotebookAsync(Notebook nb)", """
    private async Task<LeavePageResult> OpenNotebookAsync(Notebook nb)
    {
        var existingTarget = nb.Sections.Count > 0 && nb.Sections[0].Pages.Count > 0
            ? nb.Sections[0].Pages[0]
            : null;
        var gate = await GateLeaveCurrentPageAsync(existingTarget?.Id ?? Guid.Empty);
        if (gate != LeavePageResult.Proceed) return gate;
        if (nb.Sections.Count == 0) nb.Sections.Add(new Section { Name = "Section 1" });
        var sec = nb.Sections[0];
        if (sec.Pages.Count == 0) sec.Pages.Add(NewPage("Page 1"));
        BuildTree();
        if (!SwitchToPageInternal(nb, sec, sec.Pages[0])) return LeavePageResult.Stay;
        ScheduleSave();
        return LeavePageResult.Proceed;
    }
""", true),
        new FragmentPin("MainWindow.GalleryNewPageAsync (gallery '+ New page': asks before it creates anything)", "src/Quill/MainWindow.xaml.cs", "private async Task GalleryNewPageAsync(Notebook nb, Section sec, FrameworkElement? origin = null)", """
    private async Task GalleryNewPageAsync(Notebook nb, Section sec, FrameworkElement? origin = null)
    {
        var name = await PromptAsync("New page", $"Page {sec.Pages.Count + 1}");
        if (name == null) return;
        if (await GateLeaveCurrentPageAsync(Guid.Empty) != LeavePageResult.Proceed) return;
        var pg = NewPage(name);
        sec.Pages.Add(pg);
        BuildTree();
        ScheduleSave();
        var from = BoundsInCanvas(origin);
        SwitchToPageInternal(nb, sec, pg);
        CloseGallery();
        MorphCardToPage(from, ColorUtil.Parse(nb.Color));
    }
""", true),
        new FragmentPin("MainWindow.ExportFromGalleryAsync (gallery Save PDF: Stay aborts, same page goes on to stop with the Stopped line)", "src/Quill/MainWindow.xaml.cs", "private async Task ExportFromGalleryAsync(Notebook nb, Section? sec, NotePage? page)", """
    private async Task ExportFromGalleryAsync(Notebook nb, Section? sec, NotePage? page)
    {
        var targetSec = sec ?? nb.Sections.FirstOrDefault();
        var targetPage = page ?? targetSec?.Pages.FirstOrDefault();
        if (targetSec == null || targetPage == null) { ShowStatus("Nothing to export — this notebook has no pages."); return; }
        if (await SwitchToPageUserAsync(nb, targetSec, targetPage) == LeavePageResult.Stay) return;
        if (page != null) ExportVectorPdf_Click(GallerySaveBtn, new RoutedEventArgs());
        else if (sec != null) ExportSectionVectorPdf_Click(GallerySaveBtn, new RoutedEventArgs());
        else ExportNotebookVectorPdf_Click(GallerySaveBtn, new RoutedEventArgs());
    }
""", true),
        new FragmentPin("MainWindow.MakePageChip chip.Click (Stay closes gallery via GateLeaveCurrentPageAsync and skips MorphCardToPage; same page just closes it)", "src/Quill/MainWindow.xaml.cs", "private FrameworkElement MakePageChip(Notebook nb, Section sec, NotePage pg, Brush bg, Brush ink)", """
        chip.Click += async (_, _) =>
        {
            var from = BoundsInCanvas(chip);
            var res = await SwitchToPageUserAsync(nb, sec, pg, beforeSwitch: BuildTree);
            if (res == LeavePageResult.Stay) return;
            CloseGallery();
            if (res == LeavePageResult.Proceed)
                MorphCardToPage(from, ColorUtil.Parse(nb.Color));
        };
""", false),
        new FragmentPin("MainWindow.BuildRecentsRow chip.Click (Stay closes gallery via GateLeaveCurrentPageAsync; same page just closes it)", "src/Quill/MainWindow.xaml.cs", "private void BuildRecentsRow()", """
            chip.Click += async (_, _) =>
            {
                var res = await SwitchToPageUserAsync(target.nb, target.sec!, target.pg);
                if (res == LeavePageResult.Stay) return;
                CloseGallery();
            };
""", false),
        new FragmentPin("MainWindow.ContainsCurrentPage (a delete asks only when the target holds the open page)", "src/Quill/MainWindow.xaml.cs", "private bool ContainsCurrentPage(object? target)", """
    private bool ContainsCurrentPage(object? target)
    {
        if (_curPage == null || target == null) return false;
        return target switch
        {
            NotePage pg => ReferenceEquals(pg, _curPage),
            Section sec => sec.Pages.Contains(_curPage),
            Notebook nb => nb.Sections.Any(s => s.Pages.Contains(_curPage)),
            _ => false,
        };
    }
""", true),
        new FragmentPin("MainWindow.AskCloseAfterCancelAsync (Alt+F4 / taskbar close: the flush already failed, so it asks; session end never)", "src/Quill/MainWindow.xaml.cs", "private Task<bool> AskCloseAfterCancelAsync()", """
    private Task<bool> AskCloseAfterCancelAsync()
    {
        return PageLeaveClosePolicy.GateCloseWindowAsync(
            hasCurrentPage: _libraryReady && _curPage != null,
            isSessionEnd: _closingOrSessionEnd || _sessionEnding,
            tryCheckFlush: () => false,
            isPromptOpen: () => _leaveOrCloseDialogOpen,
            setPromptOpen: open => _leaveOrCloseDialogOpen = open,
            askUser: () => TryShowTextFlushPromptAsync(
                PageLeaveClosePolicy.CloseTitleKey,
                PageLeaveClosePolicy.CloseBodyKey,
                PageLeaveClosePolicy.CloseStayKey,
                PageLeaveClosePolicy.CloseGoKey),
            performClose: CompleteWindowClose,
            onStay: () => Surface.FocusUnflushableTextBox());
    }
""", true),
        new FragmentPin("MainWindow.CompleteWindowClose (latches the no-prompt flag before Close, so Close does not ask again)", "src/Quill/MainWindow.xaml.cs", "private void CompleteWindowClose()", """
    private void CompleteWindowClose()
    {
        _allowCloseWithoutPrompt = true;
        Close();
    }
""", true),
        new FragmentPin("MainWindow.SwitchToPageInternal (refuses while a prompt is open; the departure save runs; the Leave-anyway token is dropped after it)", "src/Quill/MainWindow.xaml.cs", "private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)", """
        if (_leaveOrCloseDialogOpen) return false;
        if (_uiReady) { LibraryStore.RecordRecent(_library, nb, sec, page); ScheduleSave(); }
        bool pageChanged = !ReferenceEquals(_curPage, page);
        if (_curPage != null) SaveNow(releasing: true);
        _textFlushNotice.ClearDepartureTokens();
        _curNb = nb;
""", false),
        new FragmentPin("MainWindow.SearchResult_Click (a hit on the open page only puts the flyout and gallery away; another page asks first; Stay hides the flyout)", "src/Quill/MainWindow.xaml.cs", "private async void SearchResult_Click(object sender, ItemClickEventArgs e)", """
        if (e.ClickedItem is not SearchHit hit) return;
        if (PageLeaveClosePolicy.DecideLeavePage(_curPage?.Id ?? Guid.Empty, hit.Page.Id, flushOk: false, LeavePageRoute.User) == LeavePageDecision.Nothing)
        {
            SearchBtn.Flyout?.Hide();
            if (GalleryPanel.Visibility == Visibility.Visible) CloseGallery();
            return;
        }
        if (!await EnsureUnlockedAsync(hit.Nb)) return;
        if (await SwitchToPageUserAsync(hit.Nb, hit.Sec, hit.Page, beforeSwitch: BuildTree) != LeavePageResult.Proceed)
        {
            SearchBtn.Flyout?.Hide();
            return;
        }
""", false),
        new FragmentPin("MainWindow.GalleryContinue_Click (Continue on the open page only closes the gallery; another page asks first)", "src/Quill/MainWindow.xaml.cs", "private async void GalleryContinue_Click(object sender, RoutedEventArgs e)", """
    private async void GalleryContinue_Click(object sender, RoutedEventArgs e)
    {
        var (nb, sec, pg) = FindPageById(_library.LastPageId);
        if (pg == null) { CloseGallery(); return; }
        if (PageLeaveClosePolicy.DecideLeavePage(_curPage?.Id ?? Guid.Empty, pg.Id, flushOk: false, LeavePageRoute.User) == LeavePageDecision.Nothing)
        {
            CloseGallery();
            return;
        }
        if (!await EnsureUnlockedAsync(nb!)) return;
        var from = BoundsInCanvas(GalleryContinueBtn);
        var res = await SwitchToPageUserAsync(nb!, sec!, pg, beforeSwitch: BuildTree);
        if (res == LeavePageResult.Stay) return;
        CloseGallery();
        if (res == LeavePageResult.Proceed)
            MorphCardToPage(from, ColorUtil.Parse(nb!.Color));
    }
""", true),
        new FragmentPin("MainWindow.CloseGallery (refreshes the crumb and the notebook accent of the open page, no reload)", "src/Quill/MainWindow.xaml.cs", "private void CloseGallery()", """
        BtnSettings.Visibility = Visibility.Collapsed;
        CrumbText.Visibility = Visibility.Visible;
        RefreshOpenPageChrome();
""", false),
        new FragmentPin("MainWindow.RefreshOpenPageChrome (crumb text and notebook accent, without reloading the page)", "src/Quill/MainWindow.xaml.cs", "private void RefreshOpenPageChrome()", """
    private void RefreshOpenPageChrome()
    {
        if (_curPage == null) return;
        RefreshCrumb();
        if (_library.AccentFollow == "Notebook" && _curNb != null)
            try { ApplyAccentLive(ColorUtil.Parse(_curNb.Color)); } catch { }
    }
""", true),
        new FragmentPin("InkSurface.RemovePastedBoxIfUndone (clears _pasteBorn only once Undo passes the guarded flush; returns early without taking keyboard if Undo aborted)", "src/Quill/Controls/InkSurface.cs", "private void RemovePastedBoxIfUndone(PasteBorn pb)", """
        if (!PasteRoute.PastedBoxUndone(empty, canRedo, creationOnTop)) return;
        bool undid = false;
        try
        {
            _afterUndoFlush = () =>
            {
                undid = true;
                _pasteBorn = null;
                pb.Text.Rtf = pb.PastedRtf;
            };
            Undo();
        }
        finally { _afterUndoFlush = null; }
        if (!undid) return;
""", false),
        new FragmentPin("MainWindow.ReportDeleteFailed (clears any armed Leave-anyway token when a delete aborts)", "src/Quill/MainWindow.xaml.cs", "private void ReportDeleteFailed(string name)", """
    private void ReportDeleteFailed(string name)
    {
        _textFlushNotice.ClearDepartureTokens();
        ShowProblem($"“{name}” was NOT deleted: the trash could not be written " +
                    $"({LibraryStore.TrashError ?? "unknown error"}). Nothing was removed.");
    }
""", true),
        new FragmentPin("MainWindow.ImportPdf_Click (clears any armed Leave-anyway token when 0 pages import or import throws)", "src/Quill/MainWindow.xaml.cs", "private async void ImportPdf_Click(object sender, RoutedEventArgs e)", """
            if (sec.Pages.Count > 0) SwitchToPageInternal(_curNb, sec, sec.Pages[0]);
            else _textFlushNotice.ClearDepartureTokens();
            ShowStatus($"Imported {sec.Pages.Count} PDF pages into “{sec.Name}” — ink over them freely.");
        }
        catch
        {
            _textFlushNotice.ClearDepartureTokens();
            ShowProblem("Couldn't import that PDF.");
        }
""", false),
    };
}
