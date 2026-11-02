namespace Quill.Tools;

internal static class MemberPins
{
    public sealed record Pin(string Label, string File, string Signature, string Expected);

    public static readonly Pin[] All =
    {
        new Pin("MainWindow.SaveNow", "src/Quill/MainWindow.xaml.cs", "private void SaveNow(bool releasing = false)", """
    private void SaveNow(bool releasing = false)
    {
        if (!_libraryReady) return;
        // Audit 20.10: if a text flush throws (e.g. disposed COM RichEdit pointer),
        // log it once to crash.log but STILL save the library so an exit or close
        // never discards the user's unsaved notes. If the flush threw half-way,
        // the save writes what the model holds.
        TextFlushSafety.FlushAndSave(
            () => Surface.FlushTexts(releasing),
            () => LibraryStore.Save(_library),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed, the save itself goes on: {ex.GetType().Name}: {ex.Message}"));
        _pendingSinceTs = null;   // everything up to here is in the write that was just queued
        // A save that had to repair the model, or could not serialise it, says so
        // here, on the UI thread, in the same breath - not up to 20 s later when
        // the sync timer polls, which a close would never reach. SaveNow also runs
        // while the window closes, when a status line may already be gone.
        try { ReportStorageProblems(); } catch { }
    }
"""),
        new Pin("MainWindow constructor: the Closed handler (commit the recording, then save)", "src/Quill/MainWindow.xaml.cs", "Closed += (_, _) =>\n        {\n            CaptureWindowPlacement();", """
        Closed += (_, _) =>
        {
            CaptureWindowPlacement();
            CommitRecordingForShutdown(4000);
            SaveNow(releasing: true);
            Surface.FlushPaint();
            LibraryStore.Flush();
            try { LibraryStore.WriteInFlightChanged -= OnLibraryWriteInFlight; _sessionEnd?.Dispose(); } catch { }
        };
"""),
        new Pin("MainWindow.OnSessionEndMessage (WM_QUERYENDSESSION / WM_ENDSESSION)", "src/Quill/MainWindow.xaml.cs", "private void OnSessionEndMessage(uint message, long wParam)", """
    private void OnSessionEndMessage(uint message, long wParam)
    {
        try
        {
            switch (SessionEnd.Decide(message, wParam))
            {
                case SessionEndAction.SaveLibrary:
                    // WM_QUERYENDSESSION: the session may still be cancelled, so the
                    // recording is left running; the notes are written now.
                    SaveNow();
                    LibraryStore.Flush();
                    break;
                case SessionEndAction.EndSession:
                    // WM_ENDSESSION, wParam set: the process can be killed as soon as
                    // this returns. Finish a running recording, then save what is
                    // still unsaved (the commit itself is one such change).
                    CommitRecordingForShutdown(2000);
                    if (_pendingSinceTs != null) SaveNow();
                    LibraryStore.Flush();
                    break;
            }
        }
        catch (Exception ex)
        {
            LibraryStore.LogNote($"session end ({message:X}): the save failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
"""),
        new Pin("MainWindow.ShowSettingsDialogAsync (change storage folder)", "src/Quill/MainWindow.xaml.cs", "changeBtn.Click += async (_, _) =>\n        {\n            var f = await PickFolderAsync();", """
        changeBtn.Click += async (_, _) =>
        {
            var f = await PickFolderAsync();
            if (f == null) return;
            // Audit 20.10: if a text flush throws, log it and still save into the new folder.
            // If the flush threw half-way, the save writes what the model holds.
            TextFlushSafety.FlushAndSave(
                () => Surface.FlushTexts(),
                () => LibraryStore.SetDataFolder(f, _library),
                ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed before changing storage folder: {ex.GetType().Name}: {ex.Message}"));
            folderText.Text = LibraryStore.Dir;
            ShowStatus(Loc.T("Status.StorageUpdated"));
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
    };
}
