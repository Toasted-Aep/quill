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
//
// Round 8 (OWNER RULING 2026-11-10: ONE per-take state machine; OWNER RULING 2026-11-11: an export does not touch a recording): the window's recording code
// is one handler (AudioRecord_Click), the machine's host (CreateTakeMachine), the one Render (RenderRecorder), the decided-take tail (AfterTakeDecided),
// the delete's stop (StopRecordingBeforeDeleteAsync), the shutdown's stop (CommitRecordingForShutdown) and the page-switch tail (SyncAudioPlaybackStateForCurrentPage),
// and the three export loops that hold the programmatic-visit scope; AudioRecorder is the device wrapper (StartRecordingAsync, StartCoreAsync, RaiseDeviceLost,
// StopForTakeAsync) and AudioPlayer.OpenAsync takes an epoch. CommitRecordedTake, StopAndCommitAsync, ResetRecorderUi, StartGuardedAsync and the window's
// HasAudioContent are gone with the flags they served; their pins go with them. The state machine itself (TakeMachine) is compiled into the harness and
// driven by behaviour (the transition table and the negative controls), so it is not pinned by text here.
//
// Round 9 (the round 8 review: M1, R1, m1-m6): the six delete commands take ONE road (DeleteThroughRecorderAsync, the only caller of LibraryStore.Delete*;
// the tree's DeleteItem_Click and the gallery's three delete commands are pinned with it; StopRecordingBeforeDeleteAsync is gone), the page-switch tail
// tells the machine which page is shown (SyncAudioPlaybackStateForCurrentPage), CreateTakeMachine hands the machine's in-use test to the name picker
// (AudioRecorder.NextTakePath, the in-use overload), and the real start looks at its file a second time (StartCoreAsync). Those pins are regenerated.

//
// Round 10 (the round 9 review: MINOR 1, 3, 8, 13 and the owner's rulings of 2026-11-19): the page-switch tail's player reopening (AfterTakeDecided), the one road
// (DeleteThroughRecorderAsync: its pages now come from ItemScope.Within), the tree's Delete and the gallery's Delete page and Delete section (each asks to unlock
// first), the unlock helper (EnsureItemUnlockedAsync) and the tree's Move to (MoveTo_Click) are pinned or re-pinned here.

namespace Quill.Tools;

internal static class MemberPins
{
    public sealed record Pin(string Label, string File, string Signature, string Expected);

    public static readonly Pin[] All =
    {
        new Pin("MainWindow.ScheduleSave (the autosave cap + F6 content-change flag)", "src/Quill/MainWindow.xaml.cs", "private void ScheduleSave(bool navigationOnly)", """
    private void ScheduleSave(bool navigationOnly)
    {
        // Before the library is adopted — and forever, if the load failed — the
        // model in memory is a placeholder; never let it queue a write.
        if (!_libraryReady) return;
        if (!navigationOnly) _hasContentChange = true;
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
        _lastChangeTs = now;
        _saveTimer.Stop();
        _saveTimer.Interval = AutosavePolicy.NextDelay(
            TimeSpan.FromSeconds(Math.Clamp(_library.AutosaveSeconds, 0.5, 10)),
            System.Diagnostics.Stopwatch.GetElapsedTime(_pendingSinceTs.Value, now));
        _saveTimer.Start();
    }
"""),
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
        bool saved = false;
        TextFlushSafety.FlushAndSave(
            () => Surface.FlushTexts(releasing),
            () => saved = LibraryStore.Save(_library),
            ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed, the save itself goes on: {ex.GetType().Name}: {ex.Message}"),
            ok => flushOk = ok);
        if (AutosavePolicy.ShouldClearUnsaved(saved))
        {
            _pendingSinceTs = null;   // everything up to here is in the write that was just queued
            _hasContentChange = false;
            Surface.ClearUnsavedFlushChange();
        }
        else
        {
            _pendingSinceTs = AutosavePolicy.PendingAfterFailedSave(_pendingSinceTs, System.Diagnostics.Stopwatch.GetTimestamp());
        }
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
        new Pin("MainWindow.OnSessionEndMessage (WM_QUERYENDSESSION / WM_ENDSESSION; round 8: the closing flag is set before the session end's commit)", "src/Quill/MainWindow.xaml.cs", "private void OnSessionEndMessage(uint message, long wParam)", """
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
                    // recording, then save what is still unsaved (the commit itself is one such change).
                    // Follow-up (screen step 9): SessionEnd.Finish runs the save and the
                    // flush whether or not the recording step threw.
                    _sessionEnding = true;
                    _statusQueue.Clear();
                    _windowClosing = true;   // round 8 (Argon F12): a notice dialog the session end tears down is not dismissed
                    SessionEnd.Finish(
                        () => CommitRecordingForShutdown(StopReason.SessionEnd, 2000),
                        () => SessionEnd.NeedsSave(_pendingSinceTs != null, _hasContentChange, Surface.HasUnsavedFlushChange, LibraryStore.WriteError != null),
                        () => SaveNow(allowNotice: false),
                        LibraryStore.Flush);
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
        new Pin("MainWindow constructor: the Closed handler (commit the recording, then save)", "src/Quill/MainWindow.xaml.cs", "Closed += (_, _) =>\n        {\n            SingleInstanceClosingBegins();", """
        Closed += (_, _) =>
        {
            SingleInstanceClosingBegins();   // audit finding 9: a second launch now waits for the flush
            _windowClosing = true;
            _closingOrSessionEnd = true;
            _statusQueue.Clear();
            _statusTimer.Stop();
            CaptureWindowPlacement();
            CommitRecordingForShutdown(StopReason.WindowClose, 4000);
            SaveNow(releasing: true, allowNotice: false);
            Surface.FlushPaint();
            LibraryStore.Flush();
            try { LibraryStore.WriteInFlightChanged -= OnLibraryWriteInFlight; _sessionEnd?.Dispose(); } catch { }
            SingleInstanceClosingEnds();     // only now may another Quill claim this library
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
        // round 11 (59.72, the owner's ruling of 2026-10-20): the ONE-TIME sweep of the empty text boxes the old
        // bug left behind runs here, once per library, BEFORE the op-log shadow is primed: the removals are this
        // PC's own housekeeping (each PC sweeps its copy when it first opens it), not edits announced to the
        // owner's other PCs as deletes. Nothing else ever removes an empty box.
        bool swept = RunEmptyBoxSweep();
        SyncLog.Initialize(_library);   // op-log shadow: only post-launch edits log (#collab)
        LibraryStore.EnableSaving();    // the single point where writing becomes legal
        if (swept) LibraryStore.Save(_library);   // the record that the sweep is done must reach the disk
        FinishStartup();

        if (SingleInstance.TakeStartupWarning() is { } siWarning)
            LibraryStore.LogNote(siWarning);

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
                AudioTakeAdoption.Announce(rec, said => ShowProblem(said));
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
        new Pin("MainWindow.AudioRecord_Click (round 8: ONE handler for the button, the dial and the dropdown; the toggle's own state is ignored; the machine decides what a press means)", "src/Quill/MainWindow.xaml.cs", "private async void AudioRecord_Click(object sender, RoutedEventArgs e)", """
    private async void AudioRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_rec.Phase == TakePhase.Idle)
        {
            _recordFrom = _audioPlayer.IsOpen ? _audioPlayer.Duration : TimeSpan.Zero;
            _audioPlayer.Pause();
            Surface.AudioPlayheadPosition = null;   // paused in the middle, the playhead would hide the ink written from now on
            AudioPlayIcon.Glyph = "\uE768"; // Play icon
            ResetAudioSlider();
        }
        try { await _rec.Press(_curPage); }
        catch (Exception ex) { ShowProblem($"Failed to start recording: {ex.Message}"); _rec.Refresh(); }
    }
"""),
        new Pin("MainWindow.CreateTakeMachine (round 8: what the window gives the machine - the audio folder is created in PathFor, the one Render, the host callbacks)", "src/Quill/MainWindow.xaml.cs", "private TakeMachine CreateTakeMachine()", """
    private TakeMachine CreateTakeMachine()
    {
        return new TakeMachine(_audioRecorder, new TakeHost
        {
            PathFor = (page, inUse) =>
            {
                var dir = AudioDir;
                Directory.CreateDirectory(dir);
                // round 9: never a file an earlier take may still write to
                return PageAudio.Of(page).Count > 0
                    ? Quill.Services.AudioRecorder.NextPartPath(dir, page.Id, DateTime.Now, inUse)
                    : Quill.Services.AudioRecorder.NextTakePath(dir, page.Id, inUse);
            },
            Word = Loc.T,
            Render = view => UiThreadCall.Dispatch(DispatcherQueue.HasThreadAccess, () => RenderRecorder(view), call => DispatcherQueue.TryEnqueue(() => call())),
            KeepOff = KeepTakeOffPage,
            Changed = ScheduleSave,
            Note = LibraryStore.LogNote,
            Post = call => DispatcherQueue.TryEnqueue(() => call()),
            Decided = AfterTakeDecided,
        });
    }
"""),
        new Pin("MainWindow.RenderRecorder (round 8: the ONE place the recorder's UI is written)", "src/Quill/MainWindow.xaml.cs", "private void RenderRecorder(TakeView view)", """
    private void RenderRecorder(TakeView view)
    {
        try
        {
            AudioRecordBtn.IsChecked = view.ButtonOn;
            RecordDot.Fill = new SolidColorBrush(view.DotRecording ? Colors.DarkRed : Colors.Red);
            Surface.RecordingStartTicks = view.SurfaceTicks(_playbackTicks);
            Surface.AudioTimeline = view.LiveTicks == null ? _audioTimeline : null;
            bool idle = view.Phase == TakePhase.Idle;
            if (!idle || _renderedPhase != TakePhase.Idle) AudioTimeText.Text = TakeWords.Clock(idle ? TimeSpan.Zero : _recordFrom + view.Elapsed);
            if (idle != (_renderedPhase == TakePhase.Idle))   // the earlier part is not played, or moved through, while the page records
                AudioPlayBtn.IsEnabled = AudioSlider.IsEnabled = AudioSpeedBtn.IsEnabled = AudioSaveBtn.IsEnabled = idle && _audioPlayer.IsOpen;
            if (view.StatusSerial != _renderedStatus)
            {
                _renderedStatus = view.StatusSerial;
                if (view.Status != null) ShowStatus(view.Status);
            }
            if (view.ButtonOn != _renderedOn) { _renderedOn = view.ButtonOn; ToolUiChanged?.Invoke(); }
            _renderedPhase = view.Phase;
        }
        catch { }
    }
"""),
        new Pin("MainWindow.AfterTakeDecided (round 8: a take decided by the button or the lost microphone reopens the page's player)", "src/Quill/MainWindow.xaml.cs", "private void AfterTakeDecided(RecordingTake take)", """
    private void AfterTakeDecided(RecordingTake take)
    {
        if (_windowClosing) return;
        // Round 10 (round 9 review MINOR 1): also a page-switch stop when the user came back to the take's own page before it finished
        if (TakeMachine.ReopensPlayerAfter(take.Reason, take.Page, _curPage))
            SyncAudioPlaybackStateForCurrentPage();
    }
"""),
        new Pin("MainWindow.DeleteThroughRecorderAsync (round 9, review M1: THE ONE ROAD of every delete - the only caller of LibraryStore.Delete*, one callback to the machine: the move, then the command's tail)", "src/Quill/MainWindow.xaml.cs", "private async Task DeleteThroughRecorderAsync(object item, Action whenTrashed)", """
    private async Task DeleteThroughRecorderAsync(object item, Action whenTrashed)
    {
        // Round 10 (round 9 review MINOR 3): which pages the delete moves is ItemScope.Within, a plain function the harness drives
        var within = ItemScope.Within(item);
        if (within == null) return;
        Func<bool> move;
        string name;
        switch (item)
        {
            case Notebook nb:
                name = nb.Name;
                move = () => !_library.Notebooks.Contains(nb) || LibraryStore.DeleteNotebook(_library, nb);   // round 10 (MINOR 8): already in the trash is not a failure
                break;
            case Section sec:
                name = sec.Name;
                move = () =>
                {
                    var owner = _library.Notebooks.FirstOrDefault(n => n.Sections.Contains(sec));
                    return owner == null || LibraryStore.DeleteSection(_library, owner, sec);
                };
                break;
            case NotePage pg:
                name = pg.Name;
                move = () =>
                {
                    var (owner, parent) = FindContext(pg);
                    return owner == null || parent == null || LibraryStore.DeletePage(_library, owner, parent, pg);
                };
                break;
            default:
                return;
        }
        var run = await _rec.RunDeleteAsync(within, 8000, () =>
        {
            if (!move()) { ReportDeleteFailed(name); return false; }
            whenTrashed();
            return true;
        });
        if (run == DeleteRun.StopUndecided)
        {
            _textFlushNotice.ClearDepartureTokens();
            ShowStatus("The recording on this page is still being stopped, so nothing was moved to the trash. Try again in a moment.");
        }
    }
"""),
        new Pin("MainWindow.DeleteItem_Click (round 9: the tree's Delete on a page, a section or a notebook confirms, then takes the one road)", "src/Quill/MainWindow.xaml.cs", "private async void DeleteItem_Click(object sender, RoutedEventArgs e)", """
    private async void DeleteItem_Click(object sender, RoutedEventArgs e)
    {
        var content = _selNode?.Content;
        if (content == null) { ShowStatus("Select an item in the tree first."); return; }
        if (!await EnsureItemUnlockedAsync(content)) return;   // round 10 (OWNER RULING 2026-11-19): a locked notebook asks to unlock first

        switch (content)
        {
            case Notebook nb:
                if (!await ConfirmAsync($"Move notebook “{nb.Name}” and everything inside it to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(nb)) return;
                break;
            case Section sec:
            {
                if (!await ConfirmAsync($"Move section “{sec.Name}” and all its pages to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(sec)) return;
                break;
            }
            case NotePage pg:
            {
                if (!await ConfirmAsync($"Move page “{pg.Name}” to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(pg)) return;
                break;
            }
        }

        // Round 9 (round 8 review M1): the ONE road of every delete - stop and decide a recording on what is being moved, then move it
        await DeleteThroughRecorderAsync(content, () =>
        {
            _selNode = null;
            BuildTree();
            if (_curPage == null || FindContext(_curPage).Item1 == null)
                OpenFirstPage();
            else
                _textFlushNotice.ClearDepartureTokens();
            ScheduleSave();
        });
    }
"""),
        new Pin("MainWindow.EnsureItemUnlockedAsync (round 10, OWNER RULING 2026-11-19: the app's own unlock prompt, for the notebook that holds a delete's item or a move's source NOW)", "src/Quill/MainWindow.xaml.cs", "private async Task<bool> EnsureItemUnlockedAsync(object item)", """
    private async Task<bool> EnsureItemUnlockedAsync(object item)
    {
        var nb = ItemScope.OwnerNow(_library, item);
        return nb == null || await EnsureUnlockedAsync(nb);
    }
"""),
        new Pin("MainWindow.MoveTo_Click (round 10, OWNER RULING 2026-11-19: out of a locked notebook asks to unlock before the destinations are offered)", "src/Quill/MainWindow.xaml.cs", "private async void MoveTo_Click(object sender, RoutedEventArgs e)", """
    private async void MoveTo_Click(object sender, RoutedEventArgs e)
    {
        var content = _selNode?.Content;
        if (content is Section sec)
        {
            var owner = _library.Notebooks.FirstOrDefault(n => n.Sections.Contains(sec));
            var targets = _library.Notebooks.Where(n => !ReferenceEquals(n, owner)).ToList();
            if (targets.Count == 0) { ShowStatus("There's no other notebook to move this section into."); return; }
            if (owner != null && !await EnsureUnlockedAsync(owner)) return;   // round 10 (OWNER RULING 2026-11-19): out of a locked notebook asks to unlock first
            int pick = await PickFromAsync("Move section to notebook", targets.Select(n => n.Name).ToList());
            if (pick < 0) return;
            owner?.Sections.Remove(sec);
            targets[pick].Sections.Add(sec);
            BuildTree();
            RefreshCrumb();
            ScheduleSave();
            ShowStatus($"Moved section “{sec.Name}” to “{targets[pick].Name}”.");
        }
        else if (content is NotePage pg)
        {
            var (curNb, curSec) = FindContext(pg);
            var dests = _library.Notebooks
                .SelectMany(n => n.Sections.Select(s => (Nb: n, Sec: s)))
                .Where(t => !ReferenceEquals(t.Sec, curSec))
                .ToList();
            if (dests.Count == 0) { ShowStatus("There's no other section to move this page into."); return; }
            if (curNb != null && !await EnsureUnlockedAsync(curNb)) return;   // round 10 (OWNER RULING 2026-11-19): out of a locked notebook asks to unlock first
            int pick = await PickFromAsync("Move page to section",
                dests.Select(t => $"{t.Nb.Name} ▸ {t.Sec.Name}").ToList());
            if (pick < 0) return;
            curSec?.Pages.Remove(pg);
            dests[pick].Sec.Pages.Add(pg);
            BuildTree();
            RefreshCrumb();
            ScheduleSave();
            ShowStatus($"Moved page “{pg.Name}” to “{dests[pick].Sec.Name}”.");
        }
        else
        {
            ShowStatus("Select a section or a page to move it elsewhere.");
        }
    }
"""),
        new Pin("MainWindow gallery: Delete notebook (round 9: unlocks, confirms, then takes the one road)", "src/Quill/MainWindow.xaml.cs", "delItem.Click += async (_, _) =>", """
        delItem.Click += async (_, _) =>
        {
            if (!await EnsureUnlockedAsync(nb)) return;
            if (!await ConfirmAsync($"Move notebook “{nb.Name}” and everything inside it to the trash?")) return;
            if (!await ConfirmLeaveForDeleteAsync(nb)) return;
            await DeleteThroughRecorderAsync(nb, () =>
            {
                _selNode = null;
                BuildTree();
                if (_curPage == null || FindContext(_curPage).Item1 == null) OpenFirstPage();
                else _textFlushNotice.ClearDepartureTokens();
                ScheduleSave();
                BuildGallery();
            });
        };
"""),
        new Pin("MainWindow gallery: Delete section (round 9: confirms, then takes the one road)", "src/Quill/MainWindow.xaml.cs", "delSec.Click += async (_, _) =>", """
            delSec.Click += async (_, _) =>
            {
                if (!await EnsureItemUnlockedAsync(s0)) return;   // round 10 (OWNER RULING 2026-11-19)
                if (!await ConfirmAsync($"Move section “{s0.Name}” and all its pages to the trash?")) return;
                if (!await ConfirmLeaveForDeleteAsync(s0)) return;
                await DeleteThroughRecorderAsync(s0, () =>
                {
                    ScheduleSave(); BuildTree();
                    if (_curPage != null && FindContext(_curPage).Item1 == null) OpenFirstPage();
                    else _textFlushNotice.ClearDepartureTokens();
                    BuildGallery();
                });
            };
"""),
        new Pin("MainWindow gallery: Delete page (round 9: confirms, then takes the one road)", "src/Quill/MainWindow.xaml.cs", "del.Click += async (_, _) =>", """
        del.Click += async (_, _) =>
        {
            if (!await EnsureItemUnlockedAsync(pg)) return;   // round 10 (OWNER RULING 2026-11-19)
            if (!await ConfirmAsync($"Move page “{pg.Name}” to the trash?")) return;
            if (!await ConfirmLeaveForDeleteAsync(pg)) return;
            await DeleteThroughRecorderAsync(pg, () =>
            {
                ScheduleSave(); BuildTree();
                if (ReferenceEquals(pg, _curPage)) OpenFirstPage();
                else _textFlushNotice.ClearDepartureTokens();
                BuildGallery();
            });
        };
"""),
        new Pin("MainWindow.CommitRecordingForShutdown (round 8: the machine's shutdown stop)", "src/Quill/MainWindow.xaml.cs", "private void CommitRecordingForShutdown(StopReason reason, int timeoutMs)", """
    private void CommitRecordingForShutdown(StopReason reason, int timeoutMs)
    {
        try { _rec.StopForShutdown(reason, timeoutMs); }
        catch (Exception ex)
        {
            try { LibraryStore.LogNote($"audio: stopping the recording at shutdown failed: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }
"""),
        new Pin("MainWindow.KeepTakeOffPage (round 4: the durable record of a take kept off a page)", "src/Quill/MainWindow.xaml.cs", "private void KeepTakeOffPage(NotePage? page, string? path)", """
    private void KeepTakeOffPage(NotePage? page, string? path)
    {
        if (page == null || path == null) return;
        if (KeptOffNotice.Keep(_library, page.Id, path)) ScheduleSave();
    }
"""),
        new Pin("MainWindow.ShowLoadNoticesAsync (round 4: the backup notice, then the one-time notice for a take kept off a page; round 8: saved at dismissal, the trash handed in)", "src/Quill/MainWindow.xaml.cs", "private async Task ShowLoadNoticesAsync(string? backupNotice)", """
    private async Task ShowLoadNoticesAsync(string? backupNotice)
    {
        try
        {
            // round 6 (OWNER ANSWER 2026-11-08): the takes of THIS launch, taken before the first await, so nothing recorded later joins it
            var atLaunch = KeptOffNotice.TakesAtLaunch(_library);
            if (backupNotice != null) await ShowLoadNoticeAsync(backupNotice);
            await Task.Delay(900);   // let the startup veil finish fading
            await KeptOffNotice.AnnounceAsync(_library, System.IO.Path.Combine(LibraryStore.Dir, "audio"),
                text => TryShowNoticeDialogAsync(KeptOffNotice.Title, text), () => { ScheduleSave(); SaveNow(); }, WaitBeforeNoticeRetryAsync, atLaunch,
                () => LibraryStore.Trash.Items.ToList());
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
        if (!await TryShowNoticeDialogAsync(title, notice)) { try { ShowProblem(notice.Split('\n')[0]); } catch { } }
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
        new Pin("MainWindow.SyncAudioPlaybackStateForCurrentPage (round 8: a USER switch asks the machine's one stop, an export's visit asks nothing; every await is followed by the epoch check)", "src/Quill/MainWindow.xaml.cs", "private async void SyncAudioPlaybackStateForCurrentPage()", """
    private async void SyncAudioPlaybackStateForCurrentPage()
    {
        int epoch = ++_audioSyncEpoch;
        // OWNER RULING 2026-11-11: a USER page switch asks the machine's one stop; an export's programmatic visit (the loops hold a
        // BeginProgrammaticVisits scope) asks nothing, and while a take is live the player and the recorder's UI are left exactly as they are.
        // Round 9 (review R1): a "switch" to the page the take is ON (gallery Continue, the page's own chip, a tree click on the current page,
        // the command list's Open of the same page) is not leaving the page: the machine is told which page is shown and asks nothing.
        var stop = _rec.PageVisit(_curPage);
        if (stop != null)
        {
            await stop;
            if (epoch != _audioSyncEpoch) return;
        }
        if (_rec.VisitLeavesTake(_curPage)) return;
        _audioPlayer.Pause();
        _audioPlayer.Close();

        Surface.AudioPlayheadPosition = null;
        _playbackTicks = null;
        _audioTimeline = null;
        _missingAudioParts = 0;
        _rec.Refresh();

        var parts = _curPage == null ? new List<AudioPart>() : PageAudio.Of(_curPage);
        var files = parts.Select(p => PageAudio.Find(p, AudioDir)).ToList();
        if (files.Any(f => f != null))
        {
            try
            {
                var lengths = await _audioPlayer.OpenAsync(files.OfType<string>().ToList());
                if (epoch != _audioSyncEpoch) return;
                AudioPlayBtn.IsEnabled = true;
                AudioSlider.IsEnabled = true;
                AudioSpeedBtn.IsEnabled = true;
                AudioSaveBtn.IsEnabled = true;
                if (_rec.Phase == TakePhase.Idle) AudioTimeText.Text = "0:00";
                // 0 = the start tick is unknown (a take re-attached at load, finding
                // 11): no ink sync, which is NOT the same as ink synced to tick zero
                // (every stroke would read as "in the future" and be hidden on playback).
                (_audioTimeline, _missingAudioParts) = Quill.Services.AudioTimeline.Of(parts, files, lengths);
                _playbackTicks = _audioTimeline?.FirstStartTicks;
                _rec.Refresh();
            }
            catch (OperationCanceledException) { return; }
            catch
            {
                if (epoch != _audioSyncEpoch) return;
                AudioPlayBtn.IsEnabled = false;
                AudioSlider.IsEnabled = false;
                AudioSpeedBtn.IsEnabled = false;
                AudioSaveBtn.IsEnabled = false;
                if (_rec.Phase == TakePhase.Idle) AudioTimeText.Text = "0:00";
            }
        }
        else
        {
            AudioPlayBtn.IsEnabled = false;
            AudioSlider.IsEnabled = false;
            AudioSpeedBtn.IsEnabled = false;
            AudioSaveBtn.IsEnabled = false;
            if (_rec.Phase == TakePhase.Idle) AudioTimeText.Text = "0:00";
        }
        AudioPlayIcon.Glyph = "\uE768"; // Play icon
        ResetAudioSlider();
        AudioSpeedBtn.Content = "1.0x";
    }
"""),
        new Pin("MainWindow.ExportSectionPngs_Click (round 8, OWNER RULING 2026-11-11: holds the programmatic-visit scope until after its visit back)", "src/Quill/MainWindow.xaml.cs", "private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)", """
    private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)
    {
        if (_curSec == null || _curNb == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export section PNGs", stopOnFail: true))) return;
        var keep = (_curNb, _curSec, _curPage);
        int n = 0;
        bool aborted = false;
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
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
        new Pin("MainWindow.ExportMarkdownAsync (round 8, OWNER RULING 2026-11-11: holds the programmatic-visit scope until after its visit back)", "src/Quill/MainWindow.xaml.cs", "private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)", """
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
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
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
                        PageLayers.TextsInPaintOrder(pg).Where(t => PageLayers.IsVisible(pg, t.LayerKey))   // 74.6
                            .Select(t => RtfRunParser.ToMarkdown(t.Rtf)).Where(t => !string.IsNullOrWhiteSpace(t)));
                    if (!string.IsNullOrWhiteSpace(texts)) md.AppendLine().AppendLine(texts.Trim());
                    var hand = await VisibleHandwritingAsync(pg);   // 78.5
                    if (hand.Length > 0) md.AppendLine().AppendLine("> " + hand);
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
        new Pin("MainWindow.CollectVectorPagesAsync (round 8, OWNER RULING 2026-11-11: holds the programmatic-visit scope until after its visit back; PDF, SVG and HTML)", "src/Quill/MainWindow.xaml.cs", "private async Task<List<PdfVectorPage>?> CollectVectorPagesAsync(List<NotePage> pages)", """
    private async Task<List<PdfVectorPage>?> CollectVectorPagesAsync(List<NotePage> pages)
    {
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("export vector", stopOnFail: true))) return null;
        var (keepNb, keepSec, keepPage) = (_curNb!, _curSec!, _curPage!);
        var vpages = new List<PdfVectorPage>();
        bool aborted = false;
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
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
        new Pin("AudioRecorder.NextTakePath, in-use overload (round 9, review m4: a name another take may still write to is passed over)", "src/Quill/Services/AudioRecorder.cs", "public static string NextTakePath(string dir, Guid pageId, Func<string, bool> inUse)", """
    public static string NextTakePath(string dir, Guid pageId, Func<string, bool> inUse)
    {
        var first = Path.Combine(dir, $"{pageId}.m4a");
        if (!HasAudioContent(first) && !inUse(first)) return first;
        for (int i = 2; i < 1000; i++)
        {
            var p = Path.Combine(dir, $"{pageId}-take{i}.m4a");
            if (!HasAudioContent(p) && !inUse(p)) return p;
        }
        return Path.Combine(dir, $"{pageId}-take{DateTime.Now:yyyyMMdd-HHmmss-fff}.m4a");
    }
"""),
        new Pin("AudioRecorder.StartRecordingAsync (round 8: the machine is the only caller and the only guard)", "src/Quill/Services/AudioRecorder.cs", "public Task StartRecordingAsync(string filePath) => StartCoreAsync(filePath);", """
    public Task StartRecordingAsync(string filePath) => StartCoreAsync(filePath);
"""),
        new Pin("AudioRecorder.StartCoreAsync (binds the real platform calls the stop runs; the harness fakes them; round 8: the file lookup is inside the try that releases the capture, F9)", "src/Quill/Services/AudioRecorder.cs", "private async Task StartCoreAsync(string filePath)", """
    private async Task StartCoreAsync(string filePath)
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
                throw new TakeFileOccupiedException();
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
            await _mediaCapture.InitializeAsync(settings).AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _mediaCapture.Dispose();
            _mediaCapture = null;
            throw new InvalidOperationException("Failed to initialize audio capture device. Ensure microphone access is enabled.", ex);
        }
        var capture = _mediaCapture;
        _releaseCapture = capture.Dispose;
        var generation = _generation;
        capture.Failed += (_, e) => RaiseDeviceLost(generation, e.Message);
        capture.RecordLimitationExceeded += _ => RaiseDeviceLost(generation, "the recording limit was exceeded");

        // Windows has no MP3 *encoder* for MediaCapture — recording to MP3
        // throws at runtime on most machines. AAC in an .m4a container is the
        // supported, efficient choice (#55).
        var profile = MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium);

        // Round 9 (round 8 review m4, probe P4): opening the microphone can take seconds. The start looks at the file ONCE MORE before the
        // platform is handed it: a file that has got content meanwhile is somebody's audio, so the start is refused and nothing is written.
        if (HasAudioContent(filePath))
        {
            try { Cleanup(); } catch { }
            throw new TakeFileOccupiedException();
        }

        // Round 8 (audit F9): the file lookup is inside the try, so a lookup that throws (the file removed or locked since the placeholder was
        // made, the folder gone) releases the capture that was initialised above instead of leaving the microphone held.
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath).AsTask().ConfigureAwait(false);
            var recording = await _mediaCapture.PrepareLowLagRecordToStorageFileAsync(profile, file).AsTask().ConfigureAwait(false);
            _mediaRecording = recording;
            _stopStep = async () => await recording.StopAsync();
            _finishStep = async () => await recording.FinishAsync();
            await recording.StartAsync().AsTask().ConfigureAwait(false);

            _isRecording = true;
            _startTime = DateTime.UtcNow;
            RecordingStartTicks = DateTime.UtcNow.Ticks;

            _timer = new System.Threading.Timer(OnTimerTick, null, 1000, 1000);
            System.Threading.Volatile.Write(ref _liveGeneration, generation);
        }
        catch (Exception)
        {
            try { Cleanup(); } catch { }
            throw;
        }
    }
"""),
        new Pin("AudioRecorder.RaiseDeviceLost (round 8, OWNER RULING 2026-11-10 item 2: only the live recording's capture raises it)", "src/Quill/Services/AudioRecorder.cs", "private void RaiseDeviceLost(object? generation, string detail)", """
    private void RaiseDeviceLost(object? generation, string detail)
    {
        if (!ReferenceEquals(System.Threading.Volatile.Read(ref _liveGeneration), generation)) return;
        try { DeviceLost?.Invoke(detail); } catch { }
    }
"""),
        new Pin("AudioRecorder.StopRecordingAsync", "src/Quill/Services/AudioRecorder.cs", "public async Task<TimeSpan> StopRecordingAsync() => (await StopForTakeAsync()).Duration;", """
    public async Task<TimeSpan> StopRecordingAsync() => (await StopForTakeAsync()).Duration;
"""),
        new Pin("AudioRecorder.StopForTakeAsync (round 8: the platform stop of the take, with its OWN report)", "src/Quill/Services/AudioRecorder.cs", "internal async Task<(TimeSpan Duration, RecorderStopReport Report)> StopForTakeAsync()", """
    internal async Task<(TimeSpan Duration, RecorderStopReport Report)> StopForTakeAsync()
    {
        if (!_isRecording) return (TimeSpan.Zero, new RecorderStopReport(false, "there was no live recording to stop"));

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
        return (duration, report);
    }
"""),
        new Pin("AudioRecorder.MarkStoppedAtShutdown (a stop was attempted: the recorder counts as stopped)", "src/Quill/Services/AudioRecorder.cs", "public void MarkStoppedAtShutdown()", """
    public void MarkStoppedAtShutdown()
    {
        _isRecording = false;   // the recorder counts as stopped
        System.Threading.Volatile.Write(ref _liveGeneration, null);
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
            System.Threading.Volatile.Write(ref _liveGeneration, null);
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
        new Pin("AudioPlayer.OpenAsync (round 8, F8: an older open that finds a newer one throws instead of touching the player)", "src/Quill/Services/AudioPlayer.cs", "public async Task OpenAsync(string filePath)", """
    public async Task OpenAsync(string filePath)
    {
        Close();
        int epoch = ++_openEpoch;

        var player = new MediaPlayer { IsMuted = Muted };
        _mediaPlayer = player;
        player.MediaEnded += OnMediaEnded;

        var file = await StorageFile.GetFileFromPathAsync(filePath);
        if (epoch != _openEpoch || !ReferenceEquals(_mediaPlayer, player)) throw new OperationCanceledException();
        player.Source = MediaSource.CreateFromStorageFile(file);

        _timer = new System.Threading.Timer(OnTimerTick, null, 100, 100);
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
        new Pin("MainWindow.ShowSettingsDialogAsync (change storage folder)", "src/Quill/MainWindow.xaml.cs", "changeBtn.Click += async (_, _) =>\n        {\n            var f = await PickFolderAsync();", """
        changeBtn.Click += async (_, _) =>
        {
            var f = await PickFolderAsync();
            if (f == null) return;
            // Audit finding 9: a library another Quill window has open is refused, and
            // nothing is written, copied or created.
            if (!SingleInstance.MaySwitchTo(f))
            {
                ShowStatus(Loc.T(Quill.Services.SingleInstancePolicy.FolderOpenElsewhereKey));
                return;
            }
            // Audit 20.10: if a text flush throws, log it and still save into the new folder.
            // Healthy boxes still flush; notify once per page after the save when not closing.
            var pageId = _curPage?.Id ?? Guid.Empty;
            bool flushOk = true;
            TextFlushSafety.FlushAndSave(
                () => Surface.FlushTexts(),
                () => LibraryStore.SetDataFolder(f, _library),
                ex => LibraryStore.LogProblemOnce("text flush", $"text flush failed before changing storage folder: {ex.GetType().Name}: {ex.Message}"),
                ok => flushOk = ok);
            SingleInstance.Rekey(LibraryStore.Dir);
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
        new Pin("MainWindow.RunForeignMerge", "src/Quill/MainWindow.xaml.cs", "private void RunForeignMerge()", """
    private void RunForeignMerge()
    {
        try
        {
            if ((_hasContentChange || Surface.HasUnsavedFlushChange) && SyncLog.HasPendingForeign())
            {
                if (_leaveOrCloseDialogOpen) return;
                SaveNow();
                if (_hasContentChange || Surface.HasUnsavedFlushChange) return;
            }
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
        new Pin("MainWindow.PageContextTextAsync", "src/Quill/MainWindow.xaml.cs", "private async Task<string?> PageContextTextAsync()", """
    private async Task<string?> PageContextTextAsync()
    {
        if (_curPage is not { } page) return "";
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.ExportOrAiSwitch, TryFlushSurfaceTexts("AI page context", stopOnFail: true))) return null;
        var texts = string.Join("\n\n",
            PageLayers.VisibleTexts(page).Select(t => RtfToText(t.Rtf)).Where(s => !string.IsNullOrWhiteSpace(s)));
        string hand = await VisibleHandwritingAsync(page);
        return (texts + (hand.Length == 0 ? "" : "\n\n[Handwriting]: " + hand)).Trim();
    }
"""),
        new Pin("MainWindow.VisibleHandwritingAsync", "src/Quill/MainWindow.xaml.cs", "private static async Task<string> VisibleHandwritingAsync(NotePage page)", """
    private static async Task<string> VisibleHandwritingAsync(NotePage page)
    {
        if (string.IsNullOrWhiteSpace(page.OcrText)) return "";
        if (!PageLayers.HasHiddenInk(page)) return page.OcrText.Trim();
        return (await RecognizeStrokesAsync(PageLayers.VisibleStrokes(page).ToList()))?.Trim() ?? "";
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
        // owner ruling 2026-12-20 (TODO 8.46): DELETE FOLLOWS THE SELECTION - the same subject the copy and the
        // cut use (CanvasSubject.Of). The active shape is the subject only when nothing is multi-selected, so a
        // table clicked and then "Select this row" clears the row's cells and never removes the table.
        if (!HasMultiSelection && _activeShape != null)
        {
            int idx = _page.Shapes.IndexOf(_activeShape);
            if (idx < 0) return false;
            // a whole table takes its cells with it (8.47): the live boxes are flushed first and torn down
            // after, and a failed flush stops here (nothing is removed)
            bool wholeTable = _activeShape.Kind == ShapeKind.Table;
            if (wholeTable && !FlushAndDisarmTexts()) return false;
            var removeActive = new RemoveShapesAction(new List<(int, ShapeElement)> { (idx, _activeShape) });
            PushAction(removeActive, _page);
            _activeShape = null;
            if (wholeTable) RebuildTextLayer();
            _canvas.Invalidate();
            ContentChanged?.Invoke();
            return true;
        }
        if (!HasMultiSelection) return false;
        var strokes = _selected.ToList();
        var shapes = _selShapes.ToList();
        var texts = _selTexts.ToList();
        if (TableOps.HasSurvivingTableCells(shapes, texts))
        {
            if (!FlushAndDisarmTexts()) return false;
        }
        else if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        PushAction(TableOps.BuildDeleteOrClearSelectionAction(strokes, shapes, texts), _page);
        if (_activeShape != null && !_page.Shapes.Contains(_activeShape)) _activeShape = null;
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
        var held = _lastCopied.Copy(_page?.Texts);   // a whole table is copied with its cells (TODO 8.47)
        if (held == null) return false;
        LayerPaste.StackAsDrawn(_page, held.Strokes, s => s.LayerKey);   // 74.5
        LayerPaste.StackAsDrawn(_page, held.Shapes, s => s.LayerKey);
        LayerPaste.StackAsDrawn(_page, held.Texts, t => t.LayerKey);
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
        TableOps.HealDuplicateTextIds(_page);
        foreach (var t in PageLayers.TextsInPaintOrder(_page))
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
                                                model.TableId != null, ref refusedLive, ref storedBeforeEdit, out string? live, out string? toStore);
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
                if (toStore != null)
                {
                    if (!string.Equals(model.Rtf, toStore, StringComparison.Ordinal))
                        HasUnsavedFlushChange = true;
                    model.Rtf = toStore;
                    page.InvalidateSaveCache();   // 71.4: this page may not be the one the store has registered
                }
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
        new FragmentPin("MainWindow.SwitchToPageInternal (F6: refuses while a prompt is open; sweeps empty boxes & flushes text first; saves releasing:true only when PageLeaveSavePolicy.NeedsSave; drops Leave-anyway token; loads page; merges recents+LastPageId into one post-load ScheduleSave)", "src/Quill/MainWindow.xaml.cs", "private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)", """
        if (_leaveOrCloseDialogOpen) return false;
        bool pageChanged = !ReferenceEquals(_curPage, page);
        if (_curPage != null)
        {
            bool unsavedBefore = _hasContentChange;
            int discarded = 0;
            try { discarded = Surface.DiscardEmptyBoxesOnRelease(); } catch { }
            bool flushOk = TryFlushSurfaceTexts("page switch", releasing: true, notify: false);
            bool flushChanged = Surface.HasUnsavedFlushChange;
            if (PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk, LibraryStore.WriteError != null))
                SaveNow(releasing: true);
            else
                NotifyTextFlushOutcome(_curPage.Id, flushOk, allowNotice: true);
        }
        _textFlushNotice.ClearDepartureTokens();
        _curNb = nb;
        _curSec = sec;
        _curPage = page;
        LibraryStore.SetActivePage(page);

        EndContrastSession();
        Surface.LoadPage(page);
        bool navChanged = false;
        if (_uiReady) { LibraryStore.RecordRecent(_library, nb, sec, page); navChanged = true; }
        if (_library.LastPageId != page.Id)
        {
            _library.LastPageId = page.Id;
            navChanged = true;
        }
        if (navChanged) ScheduleSave(navigationOnly: true);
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
        new FragmentPin("MainWindow.OnViewChanged (F1: updates zoom text and toast only when zoom changes; schedules no save and writes no settings)", "src/Quill/MainWindow.xaml.cs", "private void OnViewChanged()", """
    private void OnViewChanged()
    {
        int pctNum = (int)Math.Round(Surface.ViewZoom * 100);
        if (pctNum != _lastZoomPctNum)
        {
            _lastZoomPctNum = pctNum;
            var pct = $"{pctNum}%";
            ZoomText.Text = pct;
            ZoomBtnText.Text = pct;
            FadeIn(ZoomBorder, 120, pop: false);
            _zoomTimer.Stop();
            _zoomTimer.Start();
        }
    }
""", true),
        new FragmentPin("MainWindow.OnSaveTimerTick (F5: autosave tick consults AutosavePolicy.QuietDelay and re-arms or calls SaveNow; 78.3: through RunTick)", "src/Quill/MainWindow.xaml.cs", "private void OnSaveTimerTick()", """
    private void OnSaveTimerTick()
    {
        _saveTimer.Stop();
        // 78.3: whatever throws here, the timer is never left stopped with work unsaved.
        AutosavePolicy.RunTick(
            () =>
            {
                if (_pendingSinceTs is not long sinceTs) return TimeSpan.Zero;
                long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
                long nowMs = AutosavePolicy.TimestampToMs(nowTs);
                long firstUnsavedMs = AutosavePolicy.TimestampToMs(sinceTs);
                long lastChangeMs = _lastChangeTs is long changeTs && changeTs >= sinceTs
                    ? AutosavePolicy.TimestampToMs(changeTs)
                    : firstUnsavedMs;
                long debounceMs = (long)Math.Round(Math.Clamp(_library.AutosaveSeconds, 0.5, 10) * 1000.0);
                return AutosavePolicy.QuietDelay(
                    nowMs, AutosavePolicy.LastInputMs, firstUnsavedMs, debounceMs, lastChangeMs);
            },
            wait =>
            {
                _saveTimer.Interval = wait;
                _saveTimer.Start();
            },
            () => SaveNow(),
            ex => LibraryStore.LogProblemOnce("autosave tick", $"an autosave did not run to its end, it is tried again: {ex.GetType().Name}: {ex.Message}"));
    }
""", true),
    };
}
