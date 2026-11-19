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
        new Pin("MainWindow.OnSessionEndMessage (WM_QUERYENDSESSION / WM_ENDSESSION; round 8: the closing flag is set before the session end's commit)", "src/Quill/MainWindow.xaml.cs", "private void OnSessionEndMessage(uint message, long wParam)", """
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
                    _windowClosing = true;   // round 8 (Argon F12): a notice dialog the session end tears down is not dismissed
                    SessionEnd.Finish(
                        () => CommitRecordingForShutdown(StopReason.SessionEnd, 2000),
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
            CommitRecordingForShutdown(StopReason.WindowClose, 4000);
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
        new Pin("MainWindow.AudioRecord_Click (round 8: ONE handler for the button, the dial and the dropdown; the toggle's own state is ignored; the machine decides what a press means)", "src/Quill/MainWindow.xaml.cs", "private async void AudioRecord_Click(object sender, RoutedEventArgs e)", """
    private async void AudioRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_rec.Phase == TakePhase.Idle) _audioPlayer.Pause();
        try { await _rec.Press(_curPage); }
        catch (Exception ex) { ShowStatus($"Failed to start recording: {ex.Message}"); _rec.Refresh(); }
    }
"""),
        new Pin("MainWindow.CreateTakeMachine (round 8: what the window gives the machine - the audio folder is created in PathFor, the one Render, the host callbacks)", "src/Quill/MainWindow.xaml.cs", "private TakeMachine CreateTakeMachine()", """
    private TakeMachine CreateTakeMachine()
    {
        return new TakeMachine(_audioRecorder, new TakeHost
        {
            PathFor = (page, inUse) =>
            {
                var dir = System.IO.Path.Combine(LibraryStore.Dir, "audio");
                Directory.CreateDirectory(dir);
                return Quill.Services.AudioRecorder.NextTakePath(dir, page.Id, inUse);   // round 9: never a file an earlier take may still write to
            },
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
            if (view.Phase != TakePhase.Idle || _renderedPhase != TakePhase.Idle) AudioTimeText.Text = view.Elapsed.ToString(@"m\:ss");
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
            ShowStatus("The recording on this page is still being stopped, so nothing was moved to the trash. Try again in a moment.");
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
                break;
            case Section sec:
            {
                if (!await ConfirmAsync($"Move section “{sec.Name}” and all its pages to the trash?")) return;
                break;
            }
            case NotePage pg:
            {
                if (!await ConfirmAsync($"Move page “{pg.Name}” to the trash?")) return;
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
            await DeleteThroughRecorderAsync(nb, () =>
            {
                _selNode = null;
                BuildTree();
                if (_curPage == null || FindContext(_curPage).Item1 == null) OpenFirstPage();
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
                await DeleteThroughRecorderAsync(s0, () =>
                {
                    ScheduleSave(); BuildTree();
                    if (_curPage != null && FindContext(_curPage).Item1 == null) OpenFirstPage();
                    BuildGallery();
                });
            };
"""),
        new Pin("MainWindow gallery: Delete page (round 9: confirms, then takes the one road)", "src/Quill/MainWindow.xaml.cs", "del.Click += async (_, _) =>", """
        del.Click += async (_, _) =>
        {
            if (!await EnsureItemUnlockedAsync(pg)) return;   // round 10 (OWNER RULING 2026-11-19)
            if (!await ConfirmAsync($"Move page “{pg.Name}” to the trash?")) return;
            await DeleteThroughRecorderAsync(pg, () =>
            {
                ScheduleSave(); BuildTree();
                if (ReferenceEquals(pg, _curPage)) OpenFirstPage();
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
        _rec.Refresh();

        if (_curPage != null && !string.IsNullOrEmpty(_curPage.AudioFile) && System.IO.File.Exists(_curPage.AudioFile))
        {
            try
            {
                await _audioPlayer.OpenAsync(_curPage.AudioFile);
                if (epoch != _audioSyncEpoch) return;
                AudioPlayBtn.IsEnabled = true;
                AudioSlider.IsEnabled = true;
                AudioSpeedBtn.IsEnabled = true;
                AudioSaveBtn.IsEnabled = true;
                if (_rec.Phase == TakePhase.Idle) AudioTimeText.Text = "0:00";
                // 0 = the start tick is unknown (a take re-attached at load, finding
                // 11): no ink sync, which is NOT the same as ink synced to tick zero
                // (every stroke would read as "in the future" and be hidden on playback).
                _playbackTicks = _curPage.AudioStartTicks != 0 ? _curPage.AudioStartTicks : null;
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
        AudioSlider.Value = 0;
        AudioSpeedBtn.Content = "1.0x";
    }
"""),
        new Pin("MainWindow.ExportSectionPngs_Click (round 8, OWNER RULING 2026-11-11: holds the programmatic-visit scope until after its visit back)", "src/Quill/MainWindow.xaml.cs", "private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)", """
    private async void ExportSectionPngs_Click(object sender, RoutedEventArgs e)
    {
        if (_curSec == null || _curNb == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        Surface.FlushTexts();
        var keep = (_curNb, _curSec, _curPage);
        int n = 0;
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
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
        new Pin("MainWindow.ExportMarkdownAsync (round 8, OWNER RULING 2026-11-11: holds the programmatic-visit scope until after its visit back)", "src/Quill/MainWindow.xaml.cs", "private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)", """
    private async Task ExportMarkdownAsync(string title, IReadOnlyList<Section> sections)
    {
        if (_curNb == null || _curSec == null || _curPage == null) return;
        var folder = await PickFolderAsync();
        if (folder == null) return;
        Surface.FlushTexts();
        var keep = (_curNb, _curSec, _curPage);
        var nbDir = System.IO.Path.Combine(folder, Sanitize(title));
        var imgDir = System.IO.Path.Combine(nbDir, "images");
        Directory.CreateDirectory(imgDir);
        var md = new System.Text.StringBuilder();
        md.AppendLine($"# {title}");
        int n = 0;
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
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
        new Pin("MainWindow.CollectVectorPagesAsync (round 8, OWNER RULING 2026-11-11: holds the programmatic-visit scope until after its visit back; PDF, SVG and HTML)", "src/Quill/MainWindow.xaml.cs", "private async Task<List<PdfVectorPage>> CollectVectorPagesAsync(List<NotePage> pages)", """
    private async Task<List<PdfVectorPage>> CollectVectorPagesAsync(List<NotePage> pages)
    {
        Surface.FlushTexts();
        var (keepNb, keepSec, keepPage) = (_curNb!, _curSec!, _curPage!);
        var vpages = new List<PdfVectorPage>();
        using var visits = _rec.BeginProgrammaticVisits();   // OWNER RULING 2026-11-11: an export does not touch a recording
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

        var player = new MediaPlayer();
        _mediaPlayer = player;
        player.MediaEnded += OnMediaEnded;

        var file = await StorageFile.GetFileFromPathAsync(filePath);
        if (epoch != _openEpoch || !ReferenceEquals(_mediaPlayer, player)) throw new OperationCanceledException();
        player.Source = MediaSource.CreateFromStorageFile(file);

        _timer = new System.Threading.Timer(OnTimerTick, null, 100, 100);
    }
"""),
    };
}
