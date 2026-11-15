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
            if (_curPage != null && changed.Contains(_curPage.Id))
            {
                // Audit 20.10: text flush exception must not abort reloading and saving the merged state.
                // If the flush threw half-way, the save writes what the model holds.
                try { Surface.FlushTexts(); }
                catch (Exception ex)
                {
                    LibraryStore.LogProblemOnce("text flush", $"text flush failed during merge: {ex.GetType().Name}: {ex.Message}");
                }
                Surface.LoadPage(_curPage);   // re-render the merged content
            }
            ScheduleSave();                    // persist the merged state
            ShowStatus("Synced changes from another device.");
        }
        catch { }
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
