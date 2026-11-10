// Follow-up (owner ruling 2026-10-21, item 4): EXACT TEXT of the few MainWindow / SessionEndHook / AudioRecorder members
// that carry the wave's decisions. The source pins in Program.cs looked for substrings, so a one-line change outside the
// substrings (a thread guard before the marshalling call, one extra line after VeilFor) built and stayed green; these
// compare the WHOLE member, line for line, with the text below.
//
// WHEN YOU CHANGE ONE OF THESE MEMBERS ON PURPOSE the pin goes red and shows the first line that differs. Run
//     DataSafetyProof.exe --members
// to print the current text of every pinned member, review it, and paste it over the entry here. The pins catch
// deletion, gross edits and added lines; the SCREEN RUN is still the wiring gate.
//
// Fix round: AudioRecorder.HasAudioContent (the only test between a finished take and File.Delete), its other consumer
// NextTakePath, and StartRecordingAsync (which binds the real platform calls the harness fakes) are pinned too, as is the
// window's one-line HasAudioContent that every commit path hands TakeCommit.Apply.
//
// Round 3 (owner rulings 2026-10-25): AudioRecord_Click (the Start branch's "_recordingStartTicks = _audioRecorder.RecordingStartTicks;"
// was outside every pin, so a mutant that saved every take with tick 0 stayed green) and AudioRecorder.MarkStoppedAtShutdown are pinned too.
//
// Round 4 (owner rulings 2026-10-29): CommitRecordedTake (its finishFailed parameter), KeepTakeOffPage, the launch's two notices
// (ShowLoadNoticesAsync, ShowLoadNoticeAsync, ShowNoticeDialogAsync) and both Cleanup overloads (the stop worker acts on its own recording) are pinned too.
//
// Round 5 (owner rulings 2026-11-04, K61 and K62): the window no longer keeps _recordingPage / _recordingPath / _recordingStartTicks (the
// round-3 note above names the tick's old field); the take is a RecordingTake held by a TakeBook, taken at the click. TryShowNoticeDialogAsync,
// WaitBeforeNoticeRetryAsync and the page-switch stop (SyncAudioPlaybackStateForCurrentPage) are pinned too.
//
// Round 6 (review major K74, owner answers 2026-11-08): the three stops' UI tails ask TakeBook.StopTailMayRun before they run (AudioRecord_Click,
// SyncAudioPlaybackStateForCurrentPage, CommitRecordingForShutdown), the Start branch begins its take through TakeBook.BeginRecordingAsync and
// does nothing when the recorder is busy (AudioRecord_Click, AudioRecorder.StartRecordingAsync now answers true or false), and ShowLoadNoticesAsync
// takes the launch's snapshot of kept-off takes before its first await. Those members' pins are regenerated.
//
// Round 7 (review major K75, OWNER RULING 2026-11-10 "stop wins", review minor m2): AudioRecord_Click (a Stop pressed while the start is in flight
// is noted by the book and the take is stopped the moment it has started; the Stop branch is StopAndCommitAsync, pinned too), AudioRecorder
// (StartRecordingAsync goes through StartGuardedAsync, busy from the moment a start begins; the real start is StartCoreAsync) and
// TryShowNoticeDialogAsync (a dialog the window's closing ended is not dismissed). Those members' pins are regenerated.
namespace Quill.Tools;

internal static class MemberPins
{
    public sealed record Pin(string Label, string File, string Signature, string Expected);

    public static readonly Pin[] All =
    {
        new Pin("MainWindow.ScheduleSave (the autosave cap)", "src/Quill/MainWindow.xaml.cs", "private void ScheduleSave()", """
    private void ScheduleSave()
    {
        // Before the library is adopted — and forever, if the load failed — the
        // model in memory is a placeholder; never let it queue a write.
        if (!_libraryReady) return;
        // Settings are tiny and must not depend on the debounced multi-MB library
        // write landing: mirror them now, so closing, crashing or another instance
        // clobbering library.json cannot lose them. No-ops unless one changed.
        LibraryStore.PersistSettings(_library);
        // Finding 10 (orchestrator default 1): the debounce restarts on every change,
        // so steady handwriting with no pause as long as the debounce never saved.
        // The wait is now the debounce OR what is left of a 10 s cap measured from
        // the first unsaved change, whichever is shorter.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        _pendingSinceTs ??= now;
        _saveTimer.Stop();
        _saveTimer.Interval = AutosavePolicy.NextDelay(
            TimeSpan.FromSeconds(Math.Clamp(_library.AutosaveSeconds, 0.5, 10)),
            System.Diagnostics.Stopwatch.GetElapsedTime(_pendingSinceTs.Value, now));
        _saveTimer.Start();
    }
"""),
        new Pin("MainWindow.SaveNow", "src/Quill/MainWindow.xaml.cs", "private void SaveNow(bool releasing = false)", """
    private void SaveNow(bool releasing = false)
    {
        if (!_libraryReady) return;
        Surface.FlushTexts(releasing);
        LibraryStore.Save(_library);
        _pendingSinceTs = null;   // everything up to here is in the write that was just queued
        // A save that had to repair the model, or could not serialise it, says so
        // here, on the UI thread, in the same breath - not up to 20 s later when
        // the sync timer polls, which a close would never reach. SaveNow also runs
        // while the window closes, when a status line may already be gone.
        try { ReportStorageProblems(); } catch { }
    }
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
                    // Follow-up (screen step 9): SessionEnd.Finish runs the save and the
                    // flush whether or not the recording step threw.
                    SessionEnd.Finish(
                        () => CommitRecordingForShutdown(2000),
                        () => _pendingSinceTs != null,
                        () => SaveNow(),
                        LibraryStore.Flush);
                    break;
            }
        }
        catch (Exception ex)
        {
            LibraryStore.LogNote($"session end ({message:X}): the save failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
"""),
        new Pin("MainWindow.OnLibraryWriteInFlight (the block reason's thread marshalling)", "src/Quill/MainWindow.xaml.cs", "private void OnLibraryWriteInFlight(bool _)", """
    private void OnLibraryWriteInFlight(bool _)
    {
        if (_sessionEnd == null) return;
        // Round 3: the inline-or-post decision is UiThreadCall.Dispatch (driven by the harness with a fake dispatcher)
        UiThreadCall.Dispatch(DispatcherQueue.HasThreadAccess,
            () => _sessionEnd?.SetBlocked(() => LibraryStore.WriteInFlight),
            work => DispatcherQueue.TryEnqueue(() => work()));
    }
"""),
        new Pin("MainWindow constructor: the Closed handler (commit the recording, then save)", "src/Quill/MainWindow.xaml.cs", "Closed += (_, _) =>\n        {\n            _windowClosing = true;", """
        Closed += (_, _) =>
        {
            _windowClosing = true;
            CaptureWindowPlacement();
            CommitRecordingForShutdown(4000);
            SaveNow(releasing: true);
            Surface.FlushPaint();
            LibraryStore.Flush();
            try { LibraryStore.WriteInFlightChanged -= OnLibraryWriteInFlight; _sessionEnd?.Dispose(); } catch { }
        };
"""),
        new Pin("MainWindow constructor: the RootGrid.Loaded handler (installs the session-end hook)", "src/Quill/MainWindow.xaml.cs", "RootGrid.Loaded += (_, _) =>\n        {\n            if (_sessionEnd != null) return;", """
        RootGrid.Loaded += (_, _) =>
        {
            if (_sessionEnd != null) return;
            try
            {
                _sessionEnd = new SessionEndHook(WinRT.Interop.WindowNative.GetWindowHandle(this), OnSessionEndMessage);
                LibraryStore.WriteInFlightChanged += OnLibraryWriteInFlight;
                OnLibraryWriteInFlight(LibraryStore.WriteInFlight);
            }
            catch { }
        };
"""),
        new Pin("MainWindow.BeginLibraryLoadAsync (the load, the Re-linked / Recovered status, the backup notice)", "src/Quill/MainWindow.xaml.cs", "private async Task BeginLibraryLoadAsync()", """
    private async Task BeginLibraryLoadAsync()
    {
        Library loaded;
        try { loaded = await LibraryStore.LoadAsync(); }
        catch (Exception ex) { ShowLibraryError(ex.Message, LibraryStore.LoadIssueKind.Other); return; }

        // A library that exists but will not parse must NOT become an empty one:
        // the save gate stays shut and the veil turns into an error state, so no
        // autosave, page switch or close handler can write over the real file.
        if (LibraryStore.LoadFailed)
        {
            ShowLibraryError(LibraryStore.LoadError ?? "The library file could not be read.", LibraryStore.LoadIssue);
            return;
        }

        LibraryStore.AdoptInPlace(_library, loaded);
        // library.json carries the settings block of whichever instance wrote it
        // last, which may be a stale snapshot that reverts a setting changed
        // elsewhere. settings.json is rewritten the moment a setting changes, so
        // it is the fresher of the two and wins for settings (#settings-persistence).
        LibraryStore.ApplySettings(_library);
        SyncLog.Initialize(_library);   // op-log shadow: only post-launch edits log (#collab)
        LibraryStore.EnableSaving();    // the single point where writing becomes legal
        FinishStartup();

        // Data-safety wave A: say so when a recording was re-attached (finding 11)
        // or a backup was opened (finding 17). The status line is the quick word;
        // the dialog is the one that cannot be missed.
        try
        {
            var rec = LibraryStore.RecoveredTakes;
            if (rec != null)
            {
                foreach (var u in rec.Unattached)
                    LibraryStore.LogNote($"audio: {System.IO.Path.GetFileName(u.FilePath)} is newer than the recording page \"{u.PageName}\" already has; left unattached, not deleted");
                foreach (var r in rec.Repointed)
                    LibraryStore.LogNote($"audio: page \"{r.PageName}\" named a recording whose path no longer exists; re-pointed at the same file name in this library's audio folder ({r.FilePath}), start tick kept");
                foreach (var l in rec.LeftAlone)
                    LibraryStore.LogNote($"audio: page \"{l.PageName}\" names {l.AudioFile}, which is not on disk ({l.Reason}); left exactly as it is");
                // what REALLY happened: "Recovered" for a take attached to a page that
                // had none, "Re-linked" for a path that moved with the folder
                // round 3: whether to show it is AudioTakeAdoption.Announce (driven by the harness), not an inline test
                AudioTakeAdoption.Announce(rec, said => ShowStatus(said));
            }
            _ = ShowLoadNoticesAsync(LibraryStore.LoadNotice);
        }
        catch { }
    }
"""),
        new Pin("MainWindow.ShowLibraryError (the veil: title, hint, five buttons)", "src/Quill/MainWindow.xaml.cs", "private void ShowLibraryError(string message, LibraryStore.LoadIssueKind kind = LibraryStore.LoadIssueKind.Other)", """
    private void ShowLibraryError(string message, LibraryStore.LoadIssueKind kind = LibraryStore.LoadIssueKind.Other)
    {
        _loadErrorBase = message;
        LoadingBusy.Visibility = Visibility.Collapsed;
        LoadingErrorText.Text = message;
        // What the choices are depends on why the load stopped. Whatever is shown,
        // Quill writes nothing to the library until the user picks one.
        // Round 3: WHICH title, hint and buttons is LibraryStore.VeilFor (LoadStopVeil.Decide), driven by the harness over
        // every load-stop state; this only maps the answer onto the controls and the words
        var veil = LibraryStore.VeilFor(kind);
        // Follow-up (item 4): the words are LoadStopVeil.TitleText / HintText (read by the harness), not switches in here
        LoadingErrorTitle.Text = LoadStopVeil.TitleText(veil.Title);
        LoadingErrorHint.Text = LoadStopVeil.HintText(veil.Hint);
        LoadRetryBtn.Visibility = veil.Retry ? Visibility.Visible : Visibility.Collapsed;
        LoadChooseBtn.Visibility = veil.Choose ? Visibility.Visible : Visibility.Collapsed;
        LoadAdoptBtn.Visibility = veil.Adopt ? Visibility.Visible : Visibility.Collapsed;
        LoadKeepBtn.Visibility = veil.Keep ? Visibility.Visible : Visibility.Collapsed;
        LoadFolderBtn.Visibility = veil.Folder ? Visibility.Visible : Visibility.Collapsed;
        LoadingError.Visibility = Visibility.Visible;
        LoadingVeil.Visibility = Visibility.Visible;
        LoadingVeil.Opacity = 1;
    }
"""),
        new Pin("MainWindow.RetryLoadAsync", "src/Quill/MainWindow.xaml.cs", "private async Task RetryLoadAsync()", """
    private async Task RetryLoadAsync()
    {
        LoadingError.Visibility = Visibility.Collapsed;
        LoadingBusy.Visibility = Visibility.Visible;
        LibraryStore.ResetPendingLoad();   // really re-read the disk
        await BeginLibraryLoadAsync();
    }
"""),
        new Pin("MainWindow.LoadAdopt_Click (Use the newer copy)", "src/Quill/MainWindow.xaml.cs", "private async void LoadAdopt_Click(object sender, RoutedEventArgs e)", """
    private async void LoadAdopt_Click(object sender, RoutedEventArgs e)
    {
        if (!LibraryStore.AdoptParkedCopy(out var why))
        {
            LoadingErrorText.Text = _loadErrorBase + "\n\n" + why;
            return;
        }
        await RetryLoadAsync();
    }
"""),
        new Pin("MainWindow.LoadKeep_Click (Keep library.json)", "src/Quill/MainWindow.xaml.cs", "private async void LoadKeep_Click(object sender, RoutedEventArgs e)", """
    private async void LoadKeep_Click(object sender, RoutedEventArgs e)
    {
        LibraryStore.KeepLibraryOverParkedCopy();
        await RetryLoadAsync();
    }
"""),
        new Pin("MainWindow.AudioRecord_Click (the Start branch keeps the recorder's start tick and begins a take only when the recorder started; the Stop branch commits with atSessionEnd: false, behind the tail guard)", "src/Quill/MainWindow.xaml.cs", "private async void AudioRecord_Click(object sender, RoutedEventArgs e)", """
    private async void AudioRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_curPage == null) return;

        if (AudioRecordBtn.IsChecked == true)
        {
            // Start recording. A new take ALWAYS goes to a new file — the page's
            // existing recording is never opened for writing (#audio-safety).
            var dir = System.IO.Path.Combine(LibraryStore.Dir, "audio");
            Directory.CreateDirectory(dir);
            // round 5 (K62): the page is taken NOW, with the file name; starting takes a moment, and a page switch inside it
            // must not link this take to the page that has become current by then
            var recPage = _curPage;
            var filePath = Quill.Services.AudioRecorder.NextTakePath(dir, recPage.Id);

            try
            {
                // Stop active player
                _audioPlayer.Pause();

                // Remember what is being recorded, but do NOT repoint the page at
                // it yet: until the take is finalised the page must keep pointing
                // at the recording the user already has. Round 5 (K62): the take is
                // its own object (page, file, start tick), so a stop that returns
                // late decides the take it was asked to stop, never a newer one.
                // Round 6 (K74): the take begins only if the recorder really started.
                var started = await _takes.BeginRecordingAsync(recPage, filePath,
                    () => _audioRecorder.StartRecordingAsync(filePath), () => _audioRecorder.RecordingStartTicks);
                if (started == null)
                {
                    // the recorder is still busy (a stop that has not finished, or round 7 a start that has not finished): nothing was
                    // started and the book was not touched
                    AudioRecordBtn.IsChecked = false;
                    ShowStatus(TakeBook.RecorderBusyStatus);
                    return;
                }
                // Round 7 (K75, OWNER RULING 2026-11-10: stop wins): the Stop press that came while this start was in flight had no take
                // to stop; it was noted, and the take it meant is stopped now that it has started. The button is already off (that press
                // unchecked it), the dot stays red, and the second or so it caught is settled like any short recording.
                if (_takes.ConsumeStopWish())
                {
                    await StopAndCommitAsync(started);
                    return;
                }
                // live ink/audio sync only — this field is not persisted
                Surface.RecordingStartTicks = started.StartTicks;

                // Glow red dot animation
                RecordDot.Fill = new SolidColorBrush(Colors.DarkRed);
                ShowStatus(started.Page.AudioFile != null && started.Path != started.Page.AudioFile
                    ? "Recording a new take… the existing recording is kept."
                    : "Recording started…");
            }
            catch (Exception ex)
            {
                AudioRecordBtn.IsChecked = false;
                ShowStatus($"Failed to start recording: {ex.Message}");
            }
        }
        else
        {
            // Stop recording. Round 7 (K75, OWNER RULING 2026-11-10: stop wins): a Stop pressed while a start is still in flight has no
            // take to stop yet; it is noted and the take is stopped the moment it has started (the Start branch). Otherwise the take
            // this click stops is taken NOW (round 5, K62), before anything is awaited.
            if (_takes.WishStopWhileStarting()) return;
            _takes.ConsumeStopWish();
            await StopAndCommitAsync(_takes.Current);
        }
    }
"""),
        new Pin("MainWindow.StopAndCommitAsync (round 7, K75: the Stop of the Record button, for the click and for a Stop pressed while the start was in flight)", "src/Quill/MainWindow.xaml.cs", "private async Task StopAndCommitAsync(RecordingTake? take)", """
    private async Task StopAndCommitAsync(RecordingTake? take)
    {
        try
        {
            var duration = await _audioRecorder.StopRecordingAsync();
            // round 6 (K74): one guard for the dot and the page-switch call, asked before the commit settles the take: a newer take
            // that is recording or starting now is not this click's to stop, and its dot and ink sync are not this click's to change
            bool tail = _takes.StopTailMayRun(take, _audioRecorder.IsRecording);
            if (tail) RecordDot.Fill = new SolidColorBrush(Colors.Red);
            CommitRecordedTake(take, duration, atSessionEnd: false, finishFailed: _takes.FinishFailedFor(take, _audioRecorder.TakeFinalised));
            if (tail) SyncAudioPlaybackStateForCurrentPage();
        }
        catch (Exception ex)
        {
            ShowStatus($"Error saving recording: {ex.Message}");
        }
    }
"""),
        new Pin("MainWindow.CommitRecordingForShutdown", "src/Quill/MainWindow.xaml.cs", "private void CommitRecordingForShutdown(int timeoutMs)", """
    private void CommitRecordingForShutdown(int timeoutMs)
    {
        bool resetUi = false;
        RecordingTake? shutdownTake = null;
        try
        {
            // round 5 (K62): the take this shutdown decides is taken NOW
            var take = _takes.Current;
            shutdownTake = take;
            var verdict = RecordingShutdown.Run(
                recorderRunning: _audioRecorder.IsRecording,
                takePending: take != null,
                takeName: System.IO.Path.GetFileName(take?.Path),
                elapsedBeforeStop: _audioRecorder.ElapsedTime,
                startStop: () => Task.Run(() => _audioRecorder.StopRecordingAsync()),
                takeFinalised: () => _audioRecorder.TakeFinalised,
                takeHasContent: () => take != null && HasAudioContent(take.Path),
                stillRecording: () => _audioRecorder.IsRecording,
                stopProblem: () => _audioRecorder.LastStopProblem,
                pageRecording: () => take?.Page.AudioFile is { } earlier && !string.IsNullOrWhiteSpace(earlier) && earlier != take.Path && HasAudioContent(earlier)
                    ? System.IO.Path.GetFileName(earlier) : null,
                markRecorderStopped: () => _audioRecorder.MarkStoppedAtShutdown(),
                forgetTake: () => _takes.Settle(take),
                timeoutMs: timeoutMs,
                note: LibraryStore.LogNote,
                keptOff: () => KeepTakeOffPage(take?.Page, take?.Path));
            resetUi = verdict.ResetRecorderUi;
            if (verdict.Action == ShutdownTakeAction.Commit) CommitRecordedTake(take, verdict.Duration, atSessionEnd: true, finishFailed: false);
        }
        catch (Exception ex)
        {
            try { LibraryStore.LogNote($"audio: stopping the recording at shutdown failed: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
        // round 6 (K74): the same guard as every stop's tail: a newer take that is recording or starting keeps its button, dot and tick
        if (resetUi && _takes.StopTailMayRun(shutdownTake, _audioRecorder.IsRecording)) ResetRecorderUi();
    }
"""),
        new Pin("MainWindow.ResetRecorderUi", "src/Quill/MainWindow.xaml.cs", "private void ResetRecorderUi()", """
    private void ResetRecorderUi()
    {
        try
        {
            AudioRecordBtn.IsChecked = false;
            RecordDot.Fill = new SolidColorBrush(Colors.Red);
            AudioTimeText.Text = "0:00";
            Surface.RecordingStartTicks = null;
        }
        catch { }
    }
"""),
        new Pin("MainWindow.CommitRecordedTake (round 4: finishFailed keeps a failed take off a page that has a good recording; round 5: it settles the take it is handed, once)", "src/Quill/MainWindow.xaml.cs", "private void CommitRecordedTake(RecordingTake? take, TimeSpan duration, bool atSessionEnd, bool finishFailed)", """
    private void CommitRecordedTake(RecordingTake? take, TimeSpan duration, bool atSessionEnd, bool finishFailed)
    {
        // round 5 (K62): only the first path to reach a take decides it, and the book forgets it only while it is still the current
        // one: a stop that returns late can neither decide a newer take nor null it
        var settled = _takes.Settle(take);
        if (settled == null) return;
        var page = settled.Page;
        var path = settled.Path;
        long ticks = settled.StartTicks;
        var done = TakeCommit.Apply(page, path, ticks, HasAudioContent,
            empty => { if (System.IO.File.Exists(empty)) System.IO.File.Delete(empty); }, atSessionEnd, finishFailed);
        if (done.Kind == TakeCommitKind.KeptOff)
        {
            KeepTakeOffPage(page, path);
            try { LibraryStore.LogNote(TakeCommit.KeptOffLine(System.IO.Path.GetFileName(path) ?? "", System.IO.Path.GetFileName(done.Previous) ?? "", _audioRecorder.LastStopProblem)); } catch { }
            ShowStatus("The recording could not be finished, so this page keeps the recording it already had. The new take is still in the audio folder; Quill tells you about it once, the next time it starts.");
            return;
        }
        if (done.Kind == TakeCommitKind.Discarded)
        {
            ShowStatus(done.HadRecording
                ? "Nothing was captured — the existing recording is unchanged."
                : "Nothing was captured.");
            return;
        }
        if (done.Kind != TakeCommitKind.Committed) return;
        ScheduleSave();
        ShowStatus(done.Replaced
            ? $"New take saved ({duration.TotalSeconds:F0}s). The previous recording is kept at {System.IO.Path.GetFileName(done.Previous)}."
            : $"Recording saved ({duration.TotalSeconds:F0}s).");
    }
"""),
        new Pin("MainWindow.KeepTakeOffPage (round 4: the durable record of a take kept off a page)", "src/Quill/MainWindow.xaml.cs", "private void KeepTakeOffPage(NotePage? page, string? path)", """
    private void KeepTakeOffPage(NotePage? page, string? path)
    {
        if (page == null || path == null) return;
        if (KeptOffNotice.Keep(_library, page.Id, path)) ScheduleSave();
    }
"""),
        new Pin("MainWindow.ShowLoadNoticesAsync (round 4: the backup notice, then the one-time notice for a take kept off a page)", "src/Quill/MainWindow.xaml.cs", "private async Task ShowLoadNoticesAsync(string? backupNotice)", """
    private async Task ShowLoadNoticesAsync(string? backupNotice)
    {
        try
        {
            // round 6 (OWNER ANSWER 2026-11-08): the takes of THIS launch, taken before the first await, so nothing recorded later joins it
            var atLaunch = KeptOffNotice.TakesAtLaunch(_library);
            if (backupNotice != null) await ShowLoadNoticeAsync(backupNotice);
            await Task.Delay(900);   // let the startup veil finish fading
            await KeptOffNotice.AnnounceAsync(_library, System.IO.Path.Combine(LibraryStore.Dir, "audio"),
                text => TryShowNoticeDialogAsync(KeptOffNotice.Title, text), ScheduleSave, WaitBeforeNoticeRetryAsync, atLaunch);
        }
        catch { }
    }
"""),
        new Pin("MainWindow.ShowLoadNoticeAsync", "src/Quill/MainWindow.xaml.cs", "private async Task ShowLoadNoticeAsync(string notice) => await ShowNoticeDialogAsync(\"Quill opened a backup copy\", notice);", """
    private async Task ShowLoadNoticeAsync(string notice) => await ShowNoticeDialogAsync("Quill opened a backup copy", notice);
"""),
        new Pin("MainWindow.ShowNoticeDialogAsync (the backup notice keeps the status-line fallback)", "src/Quill/MainWindow.xaml.cs", "private async Task ShowNoticeDialogAsync(string title, string notice)", """
    private async Task ShowNoticeDialogAsync(string title, string notice)
    {
        await Task.Delay(900);   // let the startup veil finish fading
        if (!await TryShowNoticeDialogAsync(title, notice)) { try { ShowStatus(notice.Split('\n')[0]); } catch { } }
    }
"""),
        new Pin("MainWindow.TryShowNoticeDialogAsync (round 5, K61: true only once the dialog has appeared)", "src/Quill/MainWindow.xaml.cs", "private async Task<bool> TryShowNoticeDialogAsync(string title, string notice)", """
    private async Task<bool> TryShowNoticeDialogAsync(string title, string notice)
    {
        try
        {
            var dlg = new ContentDialog
            {
                Title = title,
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
                },
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = RootGrid.XamlRoot,
            };
            await dlg.ShowAsync();
            return !_windowClosing;
        }
        catch { return false; }
    }
"""),
        new Pin("MainWindow.WaitBeforeNoticeRetryAsync (round 5, K61: a second, then true while the window lives)", "src/Quill/MainWindow.xaml.cs", "private async Task<bool> WaitBeforeNoticeRetryAsync()", """
    private async Task<bool> WaitBeforeNoticeRetryAsync()
    {
        if (_windowClosing) return false;
        await Task.Delay(1000);
        return !_windowClosing;
    }
"""),
        new Pin("MainWindow.SyncAudioPlaybackStateForCurrentPage (round 5, K62: the page-switch stop settles the take it captured)", "src/Quill/MainWindow.xaml.cs", "private async void SyncAudioPlaybackStateForCurrentPage()", """
    private async void SyncAudioPlaybackStateForCurrentPage()
    {
        if (_audioRecorder.IsRecording)
        {
            // round 5 (K62): this stop decides the take that was being captured NOW, not whatever is current when it returns
            var take = _takes.Current;
            var switchDuration = await _audioRecorder.StopRecordingAsync();
            // round 6 (K74): asked BEFORE the commit settles the take. A stop that returns late, when a newer take is recording or
            // starting, runs none of the rest (the button, the red dot, the live ink tick and the player belong to that newer take)
            bool tail = _takes.StopTailMayRun(take, _audioRecorder.IsRecording);
            // commit against the page the take was RECORDED on: this runs after
            // SwitchToPage has already moved _curPage to the new page
            CommitRecordedTake(take, switchDuration, atSessionEnd: false, finishFailed: _takes.FinishFailedFor(take, _audioRecorder.TakeFinalised));
            if (!tail) return;
            AudioRecordBtn.IsChecked = false;
            RecordDot.Fill = new SolidColorBrush(Colors.Red);
        }
        _audioPlayer.Pause();
        _audioPlayer.Close();

        Surface.AudioPlayheadPosition = null;
        Surface.RecordingStartTicks = null;

        if (_curPage != null && !string.IsNullOrEmpty(_curPage.AudioFile) && System.IO.File.Exists(_curPage.AudioFile))
        {
            try
            {
                await _audioPlayer.OpenAsync(_curPage.AudioFile);
                AudioPlayBtn.IsEnabled = true;
                AudioSlider.IsEnabled = true;
                AudioSpeedBtn.IsEnabled = true;
                AudioSaveBtn.IsEnabled = true;
                AudioTimeText.Text = "0:00";
                // 0 = the start tick is unknown (a take re-attached at load, finding
                // 11): no ink sync, which is NOT the same as ink synced to tick zero
                // (every stroke would read as "in the future" and be hidden on playback).
                Surface.RecordingStartTicks = _curPage.AudioStartTicks != 0 ? _curPage.AudioStartTicks : null;
            }
            catch
            {
                AudioPlayBtn.IsEnabled = false;
                AudioSlider.IsEnabled = false;
                AudioSpeedBtn.IsEnabled = false;
                AudioSaveBtn.IsEnabled = false;
                AudioTimeText.Text = "0:00";
            }
        }
        else
        {
            AudioPlayBtn.IsEnabled = false;
            AudioSlider.IsEnabled = false;
            AudioSpeedBtn.IsEnabled = false;
            AudioSaveBtn.IsEnabled = false;
            AudioTimeText.Text = "0:00";
        }
        AudioPlayIcon.Glyph = "\uE768"; // Play icon
        AudioSlider.Value = 0;
        AudioSpeedBtn.Content = "1.0x";
    }
"""),
        new Pin("MainWindow.HasAudioContent (the one predicate behind every commit path)", "src/Quill/MainWindow.xaml.cs", "private static bool HasAudioContent(string path) => Quill.Services.AudioRecorder.HasAudioContent(path);", """
    private static bool HasAudioContent(string path) => Quill.Services.AudioRecorder.HasAudioContent(path);
"""),
        new Pin("SessionEndHook constructor", "src/Quill/Helpers/SessionEndHook.cs", "public SessionEndHook(IntPtr hwnd, Action<uint, long> onMessage)", """
    public SessionEndHook(IntPtr hwnd, Action<uint, long> onMessage)
    {
        _hwnd = hwnd;
        _onMessage = onMessage;
        _proc = Proc;
        // built on the window's own (UI) thread; the only thread the calls are allowed on
        _uiThread = Environment.CurrentManagedThreadId;
        _state = new Quill.Services.ShutdownBlockState(
            create: () => ShutdownBlockReasonCreate(_hwnd, "Quill is saving your notes."),
            destroy: () => ShutdownBlockReasonDestroy(_hwnd),
            onOwnThread: () => Environment.CurrentManagedThreadId == _uiThread);
        try { _installed = SetWindowSubclass(hwnd, _proc, SubclassId, UIntPtr.Zero); }
        catch { _installed = false; }
    }
"""),
        new Pin("SessionEndHook.Proc", "src/Quill/Helpers/SessionEndHook.cs", "private IntPtr Proc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)", """
    private IntPtr Proc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        if (msg == Quill.Services.SessionEnd.WM_QUERYENDSESSION || msg == Quill.Services.SessionEnd.WM_ENDSESSION)
        {
            try { _onMessage(msg, wParam.ToInt64()); }
            catch { /* a failed save must not stop the session ending, or the chain */ }
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }
"""),
        new Pin("SessionEndHook.SetBlocked", "src/Quill/Helpers/SessionEndHook.cs", "public bool SetBlocked(Func<bool> wanted) => _state.Reconcile(wanted);", """
    public bool SetBlocked(Func<bool> wanted) => _state.Reconcile(wanted);
"""),
        new Pin("SessionEndHook.Dispose", "src/Quill/Helpers/SessionEndHook.cs", "public void Dispose()", """
    public void Dispose()
    {
        SetBlocked(() => false);
        if (!_installed) return;
        _installed = false;
        try { RemoveWindowSubclass(_hwnd, _proc, SubclassId); } catch { }
    }
"""),
        new Pin("AudioRecorder.HasAudioContent (the only test between a finished take and File.Delete)", "src/Quill/Services/AudioRecorder.cs", "public static bool HasAudioContent(string path)", """
    public static bool HasAudioContent(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 0; }
        catch { return true; }
    }
"""),
        new Pin("AudioRecorder.NextTakePath (its other consumer: a take with content is never written over)", "src/Quill/Services/AudioRecorder.cs", "public static string NextTakePath(string dir, Guid pageId)", """
    public static string NextTakePath(string dir, Guid pageId)
    {
        var first = Path.Combine(dir, $"{pageId}.m4a");
        if (!HasAudioContent(first)) return first;
        for (int i = 2; i < 1000; i++)
        {
            var p = Path.Combine(dir, $"{pageId}-take{i}.m4a");
            if (!HasAudioContent(p)) return p;
        }
        return Path.Combine(dir, $"{pageId}-take{DateTime.Now:yyyyMMdd-HHmmss-fff}.m4a");
    }
"""),
        new Pin("AudioRecorder.StartRecordingAsync (round 7, K75: the real start goes through the busy guard)", "src/Quill/Services/AudioRecorder.cs", "public Task<bool> StartRecordingAsync(string filePath) => StartGuardedAsync(() => StartCoreAsync(filePath));", """
    public Task<bool> StartRecordingAsync(string filePath) => StartGuardedAsync(() => StartCoreAsync(filePath));
"""),
        new Pin("AudioRecorder.StartGuardedAsync (round 7, K75: busy from the moment a start BEGINS; the flag is cleared when it ends)", "src/Quill/Services/AudioRecorder.cs", "internal async Task<bool> StartGuardedAsync(Func<Task<bool>> start)", """
    internal async Task<bool> StartGuardedAsync(Func<Task<bool>> start)
    {
        if (_isRecording || _starting) return false;
        _starting = true;
        try { return await start(); }
        finally { _starting = false; }
    }
"""),
        new Pin("AudioRecorder.StartCoreAsync (binds the real platform calls the stop runs; the harness fakes them)", "src/Quill/Services/AudioRecorder.cs", "private async Task<bool> StartCoreAsync(string filePath)", """
    private async Task<bool> StartCoreAsync(string filePath)
    {
        _generation = new object();
        TakeFinalised = false;
        LastStopProblem = null;

        // Ensure directory exists
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // MediaCapture needs the target file to already exist, but creating it
        // must never destroy a take that is already there: the old code wrote an
        // empty file unconditionally, so tapping record a second time truncated
        // the previous recording to zero bytes BEFORE the microphone was even
        // opened — unrecoverable even if the user stopped immediately.
        // Only ever create a missing (or already-empty) file; anything with
        // content in it is refused, and the caller records to a new path.
        if (File.Exists(filePath))
        {
            long existing;
            try { existing = new FileInfo(filePath).Length; }
            catch { existing = -1; }   // cannot tell: assume occupied
            if (existing != 0)
                throw new InvalidOperationException(
                    "A recording already exists at this path. Record to a new file instead.");
        }
        else
        {
            File.WriteAllBytes(filePath, Array.Empty<byte>());
        }

        _mediaCapture = new MediaCapture();
        var settings = new MediaCaptureInitializationSettings
        {
            StreamingCaptureMode = StreamingCaptureMode.Audio,
            MediaCategory = MediaCategory.Speech
        };

        try
        {
            await _mediaCapture.InitializeAsync(settings);
        }
        catch (Exception ex)
        {
            _mediaCapture.Dispose();
            _mediaCapture = null;
            throw new InvalidOperationException("Failed to initialize audio capture device. Ensure microphone access is enabled.", ex);
        }
        var capture = _mediaCapture;
        _releaseCapture = capture.Dispose;

        // Windows has no MP3 *encoder* for MediaCapture — recording to MP3
        // throws at runtime on most machines. AAC in an .m4a container is the
        // supported, efficient choice (#55).
        var profile = MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium);
        var file = await StorageFile.GetFileFromPathAsync(filePath);

        try
        {
            var recording = await _mediaCapture.PrepareLowLagRecordToStorageFileAsync(profile, file);
            _mediaRecording = recording;
            _stopStep = async () => await recording.StopAsync();
            _finishStep = async () => await recording.FinishAsync();
            await recording.StartAsync();
            
            _isRecording = true;
            _startTime = DateTime.UtcNow;
            RecordingStartTicks = DateTime.UtcNow.Ticks;

            _timer = new System.Threading.Timer(OnTimerTick, null, 1000, 1000);
        }
        catch (Exception)
        {
            try { Cleanup(); } catch { }
            throw;
        }
        return true;
    }
"""),
        new Pin("AudioRecorder.StopRecordingAsync", "src/Quill/Services/AudioRecorder.cs", "public async Task<TimeSpan> StopRecordingAsync()", """
    public async Task<TimeSpan> StopRecordingAsync()
    {
        if (!_isRecording) return TimeSpan.Zero;

        var duration = ElapsedTime;

        // Follow-up (screen step 9): every step is guarded on its own and nothing thrown by the release can leave this
        // method, so the caller always gets its duration back (it NEVER throws; a failure is only in TakeFinalised /
        // LastStopProblem). Follow-up fix round: the outcome of stop-and-finish is published BEFORE the release starts, so a
        // release that hangs cannot hide that the file was finished. Round 4 (K59): this stop belongs to THIS recording's
        // objects, taken now; a worker that outlives MarkStoppedAtShutdown touches nothing of a recording that started after it.
        var gen = _generation;
        var timer = _timer;
        var release = _releaseCapture;
        var report = await RecorderStop.Run(_stopStep, _finishStep, () => Cleanup(gen, timer, release),
            done => { if (ReferenceEquals(_generation, gen)) { TakeFinalised = done.Finalised; LastStopProblem = done.Problem; } });
        if (ReferenceEquals(_generation, gen))
        {
            TakeFinalised = report.Finalised;
            LastStopProblem = report.Problem;
        }
        return duration;
    }
"""),
        new Pin("AudioRecorder.MarkStoppedAtShutdown (a stop was attempted: the recorder counts as stopped)", "src/Quill/Services/AudioRecorder.cs", "public void MarkStoppedAtShutdown()", """
    public void MarkStoppedAtShutdown()
    {
        _isRecording = false;   // the recorder counts as stopped
        var timer = _timer;
        _timer = null;
        try { timer?.Dispose(); } catch { }
    }
"""),
        new Pin("AudioRecorder.Cleanup (round 4, K59: acts on the recording it was started for)", "src/Quill/Services/AudioRecorder.cs", "private void Cleanup(object? generation, System.Threading.Timer? timer, Action? release)", """
    private void Cleanup(object? generation, System.Threading.Timer? timer, Action? release)
    {
        if (ReferenceEquals(_generation, generation))
        {
            _isRecording = false;
            _timer = null;
            _mediaRecording = null;
            _mediaCapture = null;
            _stopStep = null;
            _finishStep = null;
            _releaseCapture = null;
        }
        try { timer?.Dispose(); }
        finally { release?.Invoke(); }
    }
"""),
        new Pin("AudioRecorder.Cleanup() (the current recording: a failed start, Dispose)", "src/Quill/Services/AudioRecorder.cs", "private void Cleanup() => Cleanup(_generation, _timer, _releaseCapture);", """
    private void Cleanup() => Cleanup(_generation, _timer, _releaseCapture);
"""),
        new Pin("AudioRecorder.Dispose", "src/Quill/Services/AudioRecorder.cs", "public void Dispose()", """
    public void Dispose()
    {
        try { Cleanup(); } catch { }
    }
"""),
    };
}
