using System.Text.RegularExpressions;
using Quill.Models;

namespace Quill.Services;

// =============================================================================
// DATA-SAFETY WAVE A  (cloud data-safety audit, findings 8, 10, 11, 12, 17;
// docs/CONCEPTS-REF-2026-08-07.md section 62)
//
// This file holds the DECISIONS of the wave as plain static functions over
// strings, numbers and files, with no reference to WinUI, so tools/DataSafetyProof
// links the shipping code instead of restating it. The WIRING (the timer, the
// window message, the veil's buttons) is in MainWindow and is NOT reachable from
// a console: the screen run is the gate for it.
//
// Defaults 1-5 below are the orchestrator's (DATA-SAFETY-DEFAULTS-FOR-OWNER,
// 2026-10-14), labelled so where they are applied; THE OWNER ACCEPTED ALL FIVE ON
// 2026-10-19. Two defaults were added in the fix round and THE OWNER ACCEPTED BOTH
// ON 2026-10-19 TOO: a page whose audio path moved with the data folder is
// re-pointed at the same file name in this library's audio folder with its start
// tick kept (AudioTakeAdoption), and library writes coalesce to one in flight plus
// the latest snapshot (LibraryStore.EnqueueWrite).
// =============================================================================

/// <summary>Finding 10: a MAXIMUM DELAY on top of the autosave debounce.
///
/// <para><b>The defect.</b> <c>ScheduleSave</c> restarted the debounce timer on
/// every change, so steady handwriting with no pause as long as the debounce
/// (1.5 s by default) never saved at all. <i>Orchestrator default 1:</i> while
/// changes are pending, the library is saved at least every
/// <see cref="MaxDelay"/> (10 s), measured from the FIRST unsaved change.</para>
///
/// <para>The caller keeps when the first unsaved change arrived and asks here
/// how long to wait from NOW: the debounce, or what is left of the cap if that
/// is shorter. It never returns less than <see cref="MinDelay"/> so the timer is
/// never armed with zero (a tick inside the event handler that scheduled it).</para></summary>
public static class AutosavePolicy
{
    /// <summary>Orchestrator default 1: the longest a change may wait for a save.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan MinDelay = TimeSpan.FromMilliseconds(1);

    /// <summary>Speed round 2, step 1 (F5; owner ruling 2026-11-30): how long the
    /// canvas and dial must have been quiet before the autosave timer runs SaveNow,
    /// unless <see cref="MaxDelay"/> from the oldest unsaved change has arrived.</summary>
    public static readonly TimeSpan QuietWindow = TimeSpan.FromMilliseconds(600);

    private static readonly long OriginTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
    private static long _lastInputMsPlusOne;   // 0 = none recorded yet; otherwise (ms + 1)

    /// <param name="debounce">The user's autosave interval (0.5 to 10 s).</param>
    /// <param name="pendingFor">How long ago the oldest unsaved change was made.</param>
    public static TimeSpan NextDelay(TimeSpan debounce, TimeSpan pendingFor)
    {
        if (pendingFor < TimeSpan.Zero) pendingFor = TimeSpan.Zero;
        var untilCap = MaxDelay - pendingFor;
        var d = debounce < untilCap ? debounce : untilCap;
        return d < MinDelay ? MinDelay : d;
    }

    /// <summary>Monotonic milliseconds since <see cref="AutosavePolicy"/> loaded.
    /// Zero allocation, no lock, no WinUI dependency.</summary>
    public static long NowMs() =>
        TimestampToMs(System.Diagnostics.Stopwatch.GetTimestamp());

    public static long TimestampToMs(long timestamp)
    {
        long elapsed = (long)System.Diagnostics.Stopwatch.GetElapsedTime(OriginTimestamp, timestamp).TotalMilliseconds;
        return elapsed >= 0L ? elapsed : 0L;
    }

    /// <summary>Single activity sink fed by the canvas pointer/wheel/manipulation
    /// handlers and the dial. Stores one 64-bit integer: no allocation, no timer
    /// restart per event.</summary>
    public static void NoteInput() => NoteInputAt(NowMs());

    public static void NoteInputAt(long nowMs)
    {
        long clamped = nowMs >= 0L ? nowMs : 0L;
        System.Threading.Volatile.Write(ref _lastInputMsPlusOne, clamped + 1L);
    }

    public static long? LastInputMs
    {
        get
        {
            long raw = System.Threading.Volatile.Read(ref _lastInputMsPlusOne);
            return raw > 0L ? raw - 1L : null;
        }
    }

    public static void ClearInput() =>
        System.Threading.Volatile.Write(ref _lastInputMsPlusOne, 0L);

    /// <summary>Speed round 2, step 1 (F5; owner ruling 2026-11-30): decides at an
    /// autosave tick whether to save NOW (<see cref="TimeSpan.Zero"/>) or wait longer
    /// for a quiet moment.
    ///
    /// <list type="bullet">
    /// <item>Never later than <see cref="MaxDelay"/> (10 s) from <paramref name="firstUnsavedMs"/>:
    /// once <c>nowMs - firstUnsavedMs &gt;= MaxDelay</c>, returns <see cref="TimeSpan.Zero"/>
    /// even if input is active right now, and any positive wait is clamped to what
    /// remains of <see cref="MaxDelay"/>.</item>
    /// <item>Never earlier than <paramref name="debounceMs"/> from the latest unsaved
    /// change (<paramref name="lastChangeMs"/> ?? <paramref name="firstUnsavedMs"/>),
    /// unless <see cref="MaxDelay"/> from <paramref name="firstUnsavedMs"/> ends sooner.</item>
    /// <item>If pointer or wheel input was seen less than <see cref="QuietWindow"/>
    /// (600 ms) ago (<c>0 &lt;= nowMs - lastInputMs &lt; 600</c>, or a future-skewed
    /// <c>lastInputMs &gt; nowMs</c> treated as 0 ms ago), waits the remaining quiet
    /// window, clamped to what is left of <see cref="MaxDelay"/>.</item>
    /// </list></summary>
    public static TimeSpan QuietDelay(
        long nowMs,
        long? lastInputMs,
        long firstUnsavedMs,
        long debounceMs = 0L,
        long? lastChangeMs = null)
    {
        long maxMs = (long)MaxDelay.TotalMilliseconds;
        long quietMs = (long)QuietWindow.TotalMilliseconds;
        long pendingMs = nowMs > firstUnsavedMs ? nowMs - firstUnsavedMs : 0L;
        long untilCapMs = maxMs - pendingMs;
        if (untilCapMs <= 0L) return TimeSpan.Zero;

        long changeMs = lastChangeMs ?? firstUnsavedMs;
        long sinceChangeMs = nowMs > changeMs ? nowMs - changeMs : 0L;
        long cleanDebounceMs = debounceMs > 0L ? debounceMs : 0L;
        long untilDebounceMs = cleanDebounceMs - sinceChangeMs;

        long untilQuietMs = 0L;
        if (lastInputMs is long inputMs)
        {
            long sinceInputMs = nowMs > inputMs ? nowMs - inputMs : 0L;
            if (sinceInputMs < quietMs)
                untilQuietMs = quietMs - sinceInputMs;
        }

        long wantedMs = untilDebounceMs > untilQuietMs ? untilDebounceMs : untilQuietMs;
        if (wantedMs <= 0L) return TimeSpan.Zero;

        long waitMs = wantedMs < untilCapMs ? wantedMs : untilCapMs;
        return TimeSpan.FromMilliseconds(waitMs);
    }
}

/// <summary>What the window does with the two Windows session-end messages
/// (finding 10: nothing handled logoff or shutdown, and at a plain logoff no
/// WM_CLOSE is sent, so <c>Window.Closed</c> most likely never ran).
///
/// <para><b>WM_QUERYENDSESSION</b> asks whether the session MAY end. Quill never
/// vetoes it; it saves the library there, because that is the first and surest
/// warning, and the session can still be cancelled by another program, so the
/// recording is NOT stopped yet. <b>WM_ENDSESSION</b> with wParam non-zero says the
/// session IS ending (the process can be killed as soon as the handler returns):
/// finish a recording that is running, then save whatever is still unsaved.
/// With wParam zero the end was cancelled and nothing is done.</para>
///
/// <para><i>Orchestrator default 1</i>, which also asks for a ShutdownBlockReason
/// only while a library write is actually in flight (that is wired from
/// <see cref="LibraryStore.WriteInFlightChanged"/>, not decided here). The paint
/// store's own session-end hook belongs to another branch and is deliberately NOT
/// duplicated: this is the library save only.</para></summary>
public enum SessionEndAction { Ignore, SaveLibrary, EndSession }

public static class SessionEnd
{
    public const uint WM_QUERYENDSESSION = 0x0011;
    public const uint WM_ENDSESSION = 0x0016;

    public static SessionEndAction Decide(uint message, long wParam) => message switch
    {
        WM_QUERYENDSESSION => SessionEndAction.SaveLibrary,
        WM_ENDSESSION => wParam != 0 ? SessionEndAction.EndSession : SessionEndAction.Ignore,
        _ => SessionEndAction.Ignore,
    };
}

/// <summary>The bookkeeping behind the ShutdownBlockReason (finding 10, round 2).
///
/// <para><b>Two faults in round 1.</b> (1) <c>ShutdownBlockReasonDestroy</c> was
/// called from LibraryStore's writer thread when the last write landed. The Win32
/// documentation says both calls work only on the thread that created the window
/// (otherwise ERROR_ACCESS_DENIED); on build 26300 the call happened to succeed from
/// another thread, so the fault was latent, not absent. (2) The new state was
/// recorded whether or not the call succeeded, so a refused Destroy left the reason
/// registered while the hook believed it was cleared - Windows would then wait for
/// Quill at every shutdown, with no write in flight.</para>
///
/// <para><b>Now.</b> The state changes ONLY when the call reports success, a failed
/// call is retried by the next reconcile, and a call made off the window's own
/// thread is refused (the window marshals the notification to its UI thread, so
/// this is the seatbelt, not the route). The Win32 calls are passed in as
/// delegates, so tools/DataSafetyProof runs this exact class against fakes that
/// fail, and against the real API with a window handle that does not exist.</para></summary>
public sealed class ShutdownBlockState
{
    private readonly Func<bool> _create, _destroy, _onOwnThread;
    private readonly object _lock = new();
    private bool _blocked;

    /// <param name="create">Registers the block reason; true on success.</param>
    /// <param name="destroy">Removes it; true on success.</param>
    /// <param name="onOwnThread">True on the thread that owns the window.</param>
    public ShutdownBlockState(Func<bool> create, Func<bool> destroy, Func<bool> onOwnThread)
    {
        _create = create; _destroy = destroy; _onOwnThread = onOwnThread;
    }

    /// <summary>What the state says is registered right now (only ever changed by a call that succeeded).</summary>
    public bool Blocked { get { lock (_lock) return _blocked; } }

    /// <summary>Brings the registered reason in line with a FRESH reading of
    /// <paramref name="wanted"/>. Returns true when it now matches; false when the
    /// call failed or was refused (the state is then unchanged and the next call
    /// tries again).</summary>
    public bool Reconcile(Func<bool> wanted)
    {
        lock (_lock)
        {
            bool onThread;
            try { onThread = _onOwnThread(); } catch { onThread = false; }
            if (!onThread) return false;
            bool want = wanted();
            if (want == _blocked) return true;
            bool ok;
            try { ok = want ? _create() : _destroy(); }
            catch { ok = false; }
            if (ok) _blocked = want;
            return ok;
        }
    }
}

/// <summary>Round 3 (fix-round reviewer, minor 4): what the load-stop veil shows, as a function of WHY the load
/// stopped and of three facts about the stop. The decision used to be a run of one-line assignments inside
/// MainWindow.ShowLibraryError that only text pins could see, so inverting the unreadable-copy test
/// (<c>parked &amp;&amp; !ParkedCopyUnreadable</c>) stayed green. The window now asks
/// <see cref="LibraryStore.VeilFor"/> (which reads the store's own facts and calls <see cref="LoadStopVeil.Decide"/>)
/// and only maps the answer onto controls and words; tools/DataSafetyProof drives it over every real load-stop
/// state. No decision here writes anything: whatever is offered, Quill changes nothing on disk until the user picks.</summary>
public enum VeilTitle { CouldNotOpen, FolderNotFound, NewerCopy, CouldNotReadNow }

public enum VeilHint { Generic, Folder, ParkedUnreadable, Parked }

public readonly record struct VeilChoices(
    VeilTitle Title, VeilHint Hint, bool Retry, bool Choose, bool Adopt, bool Keep, bool Folder);

public static class LoadStopVeil
{
    /// <param name="folder">The stop is "the storage folder is missing or holds no library" (finding 12).</param>
    /// <param name="parked">The stop is "a newer parked copy was found" (finding 8).</param>
    /// <param name="readError">The stop is "the library or settings file exists but could not be READ" (finding 17).</param>
    /// <param name="parkedHasLibrary">A library.json sits beside the parked copy, so "keep library.json" means something.</param>
    /// <param name="parkedUnreadable">The parked copy is not a readable library (round 2, K4): adopting it would be refused.</param>
    /// <param name="folderStopExists">The folder the folder stop is about exists (so it can be opened).</param>
    public static VeilChoices Decide(bool folder, bool parked, bool readError,
                                     bool parkedHasLibrary, bool parkedUnreadable, bool folderStopExists)
    {
        bool unreadableCopy = parked && parkedUnreadable;
        return new VeilChoices(
            Title: folder ? VeilTitle.FolderNotFound
                 : parked ? VeilTitle.NewerCopy
                 : readError ? VeilTitle.CouldNotReadNow
                 : VeilTitle.CouldNotOpen,
            Hint: folder ? VeilHint.Folder
                : unreadableCopy ? VeilHint.ParkedUnreadable
                : parked ? VeilHint.Parked
                : VeilHint.Generic,
            // a parked copy WITH a library.json to keep is a choice between two files, and Try again would only ask
            // again; with no library.json (or an unreadable copy) Try again is the way back in after the user has put
            // a library.json there by hand
            Retry: !(parked && parkedHasLibrary),
            Choose: folder,
            Adopt: parked && !unreadableCopy,
            Keep: parked && parkedHasLibrary,
            // there is no folder to open when it is missing; when it exists but holds no library the user needs to look
            // inside it (snapshots in backups)
            Folder: !(folder && !folderStopExists));
    }
}

/// <summary>Round 3 (fix-round reviewer, minor 2): WHERE a call that must run on the window's thread
/// runs. The block-reason notification arrives on LibraryStore's writer thread (the "write over"
/// signal) or on the UI thread (the "write started" signal), and both Win32 calls may be made only
/// on the window's thread, so: on the owning thread the call runs inline, anywhere else it is
/// POSTED to the owner's dispatcher and never run here. The decision used to be an
/// <c>if (DispatcherQueue.HasThreadAccess)</c> inside MainWindow, which nothing could drive: with
/// <c>|| true</c> the writer thread's "write over" call ran on the writer thread, was refused by
/// <see cref="ShutdownBlockState"/>, and left the reason registered for good. It is a function of
/// three things now, so tools/DataSafetyProof drives it with a fake dispatcher; MainWindow's one
/// call to it is pinned, and the screen run observes the real reason (ShutdownBlockReasonQuery).</summary>
public enum UiRoute { RanHere, Posted, PostRefused }

public static class UiThreadCall
{
    /// <param name="onOwnerThread">True on the thread that owns the window (DispatcherQueue.HasThreadAccess).</param>
    /// <param name="call">What must run on the owner thread.</param>
    /// <param name="post">Queues the call on the owner's dispatcher; false when the dispatcher refused it.</param>
    public static UiRoute Dispatch(bool onOwnerThread, Action call, Func<Action, bool> post)
    {
        if (onOwnerThread) { call(); return UiRoute.RanHere; }
        return post(call) ? UiRoute.Posted : UiRoute.PostRefused;
    }
}

/// <summary>Finding 8: a save that <c>File.Replace</c> could not land is PARKED
/// as <c>library.pending.json</c> (a flushed, complete copy). Nothing used to
/// read it back, and the next good save deleted it.
///
/// <para><i>Orchestrator default 4.</i> At load, a parked copy NEWER than
/// library.json (or beside no library.json at all) fails the load closed and
/// offers to adopt it. A parked copy that is not newer is left alone. A parked
/// file is deleted only by the session that parked it.</para>
///
/// <para>Newer means a strictly later last-write time: the parked copy is the
/// temp file that was renamed into place, so it carries the moment it was
/// written, which is after the write library.json last took. If the times cannot
/// be read the copy is treated as newer, because showing the question is safe
/// and silence is not.</para></summary>
public enum ParkedCopyKind { None, Older, Newer }

public readonly record struct ParkedCopyState(
    ParkedCopyKind Kind, DateTime PendingWrittenUtc, DateTime? LibraryWrittenUtc);

public static class ParkedCopy
{
    public static ParkedCopyState Inspect(string libraryPath, string pendingPath)
    {
        try
        {
            if (!File.Exists(pendingPath))
                return new ParkedCopyState(ParkedCopyKind.None, DateTime.MinValue, null);
        }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, DateTime.MinValue, null); }

        DateTime pending;
        try { pending = File.GetLastWriteTimeUtc(pendingPath); }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, DateTime.MinValue, null); }

        bool libExists;
        try { libExists = File.Exists(libraryPath); }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, pending, null); }
        if (!libExists) return new ParkedCopyState(ParkedCopyKind.Newer, pending, null);

        DateTime lib;
        try { lib = File.GetLastWriteTimeUtc(libraryPath); }
        catch { return new ParkedCopyState(ParkedCopyKind.Newer, pending, null); }
        return new ParkedCopyState(pending > lib ? ParkedCopyKind.Newer : ParkedCopyKind.Older, pending, lib);
    }
}

/// <summary>Finding 11: closing the window while recording lost the take.
/// The page was linked to a take only when Stop was pressed or the page was
/// switched, so a take that was running when the window closed (or Quill was
/// killed, or the session ended) sat in audio\ with nothing pointing at it, and
/// <c>AudioRecorder.NextTakePath</c> then skipped it for ever.
///
/// <para><i>Orchestrator default 2 (accepted by the owner, 2026-10-19).</i> The
/// close stops the recording and commits the take BEFORE the close save (that is
/// wired in MainWindow). This is the other half: at load, an audio take on disk
/// that NO PAGE POINTS AT is re-attached to its page by its FILE NAME (a take's name
/// starts with the page's id). No audio file is ever deleted or renamed.</para>
///
/// <para><b>Round-2 rules (the first version of this class got them wrong).</b>
/// <c>page.AudioFile</c> is an ABSOLUTE path, and playback opens exactly that path
/// (<c>File.Exists(_curPage.AudioFile)</c>, on this branch and on main): a
/// dangling path does not play, and nothing looks the file up by name. So
/// "the file the page names is not on disk" does NOT mean "the page has no
/// recording"; it is what a moved data folder (OneDrive folder move, a second PC
/// with another user name, a copied folder) looks like. The rules are:</para>
/// <list type="number">
/// <item>A page that names NO recording at all (null, empty or blank) and has an
/// unattached take with content gets the highest-numbered one, and its start tick
/// is 0 (there was none). This is the only way a take is ever attached.</item>
/// <item>A page that names a recording that exists is left alone. A NEWER
/// unattached take beside it is reported (<see cref="Result.Unattached"/>), never
/// attached: an older take that was replaced and an interrupted newer one look the
/// same on disk.</item>
/// <item>A page that names a recording whose path is gone, where THE SAME FILE NAME
/// is in this library's audio folder with content, is re-pointed at that file
/// (<see cref="Result.Repointed"/>) and its <c>AudioStartTicks</c> is KEPT, so the
/// ink still follows the audio. <i>Orchestrator default (round 2), accepted by the
/// owner on 2026-10-19.</i> It never picks another take.</item>
/// <item>Anything else - a name that is not in the audio folder, a zero-length
/// file of that name - is LEFT UNTOUCHED and reported
/// (<see cref="Result.LeftAlone"/>); the page keeps its path and its ticks.
/// <c>AudioStartTicks</c> of a page that names a recording is never changed
/// except by rule 3, which keeps it.</item>
/// </list>
/// <para>A zero-length file is the placeholder a recording creates before the
/// microphone opens; it is never adopted and never deleted.</para></summary>
public static class AudioTakeAdoption
{
    // {pageId}.m4a | {pageId}-take{n}.m4a | {pageId}-take{yyyyMMdd-HHmmss-fff}.m4a
    // exactly the three names AudioRecorder.NextTakePath hands out.
    private static readonly Regex TakeName = new(
        @"^(?<id>[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})(?:-take(?:(?<ts>\d{8}-\d{6}-\d{3})|(?<n>\d{1,4})))?\.m4a$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Position of a take among one page's takes: the plain name is
    /// first, then take2, take3 ..., then the timestamped fallback names.</summary>
    public readonly record struct TakeOrder(int Number, string Stamp) : IComparable<TakeOrder>
    {
        public int CompareTo(TakeOrder o) =>
            Number != o.Number ? Number.CompareTo(o.Number) : string.CompareOrdinal(Stamp, o.Stamp);
    }

    public sealed record AdoptedTake(Guid PageId, string PageName, string FilePath);

    /// <summary>A page whose recording could not be found and was left exactly as it was.</summary>
    public sealed record LeftAlone(Guid PageId, string PageName, string AudioFile, string Reason);

    public sealed class Result
    {
        /// <summary>Takes nothing pointed at, attached to a page that named no recording.</summary>
        public List<AdoptedTake> Adopted { get; } = new();
        /// <summary>Pages whose absolute path was gone and which now name the SAME file
        /// in this library's audio folder; their start ticks were kept.</summary>
        public List<AdoptedTake> Repointed { get; } = new();
        /// <summary>Takes NEWER than the recording their page already has: kept
        /// on disk, not attached, reported so the owner can decide.</summary>
        public List<AdoptedTake> Unattached { get; } = new();
        /// <summary>Pages naming a recording that is not on disk and not in this
        /// library's audio folder either: untouched.</summary>
        public List<LeftAlone> LeftAlone { get; } = new();
        /// <summary>True when the load changed the model (the window must save).</summary>
        public bool ChangedModel => Adopted.Count > 0 || Repointed.Count > 0;
    }

    public static bool TryParseTake(string fileName, out Guid pageId, out TakeOrder order)
    {
        pageId = Guid.Empty; order = default;
        var m = TakeName.Match(fileName ?? "");
        if (!m.Success || !Guid.TryParse(m.Groups["id"].Value, out pageId)) return false;
        if (m.Groups["ts"].Success) order = new TakeOrder(1000, m.Groups["ts"].Value);
        else if (m.Groups["n"].Success) order = new TakeOrder(int.Parse(m.Groups["n"].Value), "");
        else order = new TakeOrder(1, "");
        return true;
    }

    private static bool HasContent(string path)
    {
        try { return new FileInfo(path).Length > 0; }
        catch { return false; }   // cannot tell: do not adopt, do not touch
    }

    private static bool Exists(string? path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && File.Exists(path); }
        catch { return true; }    // cannot tell: assume it is there, never replace it
    }

    public static Result Adopt(Library lib, string audioDir)
    {
        var result = new Result();
        bool haveDir;
        try { haveDir = Directory.Exists(audioDir); } catch { haveDir = false; }

        // the best (highest-numbered) take with content, per page id
        var best = new Dictionary<Guid, (TakeOrder Order, string Path)>();
        if (haveDir)
        {
            string[] files;
            try { files = Directory.GetFiles(audioDir, "*.m4a"); }
            catch { files = Array.Empty<string>(); }
            foreach (var f in files)
            {
                if (!TryParseTake(System.IO.Path.GetFileName(f), out var id, out var order)) continue;
                if (!HasContent(f)) continue;
                if (!best.TryGetValue(id, out var cur) || order.CompareTo(cur.Order) > 0) best[id] = (order, f);
            }
        }

        var attachedIds = new HashSet<Guid>();   // an id shared by two pages is attached to the first only
        foreach (var nb in lib.Notebooks)
            foreach (var sec in nb?.Sections ?? new List<Section>())
                foreach (var page in sec?.Pages ?? new List<NotePage>())
                {
                    if (page == null) continue;
                    var named = page.AudioFile;
                    if (string.IsNullOrWhiteSpace(named))
                    {
                        // rule 1: names no recording at all
                        if (haveDir && best.TryGetValue(page.Id, out var take) && attachedIds.Add(page.Id))
                        {
                            page.AudioFile = take.Path;
                            page.AudioStartTicks = 0;
                            result.Adopted.Add(new AdoptedTake(page.Id, page.Name, take.Path));
                        }
                        continue;
                    }

                    if (!Exists(named))
                    {
                        // rule 3 or 4: the absolute path is gone
                        string? sameName = null;
                        string why = "the file is not in this library's audio folder";
                        try
                        {
                            var fileName = System.IO.Path.GetFileName(named);
                            if (haveDir && !string.IsNullOrEmpty(fileName))
                            {
                                var candidate = System.IO.Path.Combine(audioDir, fileName);
                                if (File.Exists(candidate))
                                {
                                    if (HasContent(candidate)) sameName = candidate;
                                    else why = "a file of that name is in this library's audio folder but it is empty";
                                }
                            }
                            else if (!haveDir) why = "this library has no audio folder";
                        }
                        catch { }
                        if (sameName == null)
                        {
                            result.LeftAlone.Add(new LeftAlone(page.Id, page.Name, named, why));
                            continue;
                        }
                        page.AudioFile = sameName;     // AudioStartTicks is deliberately NOT touched
                        result.Repointed.Add(new AdoptedTake(page.Id, page.Name, sameName));
                        named = sameName;
                    }

                    // rule 2 (and after rule 3): report a NEWER unattached take, never attach it
                    if (best.TryGetValue(page.Id, out var newer) &&
                        TryParseTake(System.IO.Path.GetFileName(named), out var curId, out var curOrder) &&
                        curId == page.Id && newer.Order.CompareTo(curOrder) > 0)
                        result.Unattached.Add(new AdoptedTake(page.Id, page.Name, newer.Path));
                }
        return result;
    }

    /// <summary>What the status line says about what the load really did, or null
    /// when it did nothing the user needs told. "Recovered" is only ever said of a
    /// take that was attached to a page that had none; a page whose path merely
    /// moved with the folder is "re-linked", because nothing was lost there.</summary>
    public static string? StatusLine(Result r)
    {
        var parts = new List<string>();
        if (r.Adopted.Count == 1)
            parts.Add($"Recovered a recording for \"{r.Adopted[0].PageName}\" that was not saved when Quill last stopped.");
        else if (r.Adopted.Count > 1)
            parts.Add($"Recovered {r.Adopted.Count} recordings that were not saved when Quill last stopped.");
        if (r.Repointed.Count == 1)
            parts.Add($"Re-linked the recording for \"{r.Repointed[0].PageName}\" to this notebooks folder (its saved location no longer existed).");
        else if (r.Repointed.Count > 1)
            parts.Add($"Re-linked {r.Repointed.Count} recordings to this notebooks folder (their saved locations no longer existed).");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    /// <summary>Round 3 (fix-round reviewer, minor 4): the decision to SHOW the status line, apart from its words.
    /// Calls <paramref name="show"/> exactly once with <see cref="StatusLine"/> when there is something to say, and
    /// never otherwise. Returns whether it did. (Muting the line with <c>said.Length &lt; 0</c> inside MainWindow stayed
    /// green because only the words were ever checked.)</summary>
    public static bool Announce(Result? r, Action<string> show)
    {
        if (r == null) return false;
        var said = StatusLine(r);
        if (said != null) { show(said); return true; }
        return false;
    }
}

/// <summary>Audit item 20.10 round 3: classifies an operation that flushes live text
/// before proceeding, so the abort-vs-continue decision lives in one pure, harness-driven place.</summary>
public enum TextFlushOp
{
    /// <summary>Persisting the library or reloading a merged/switched page: keep going on flush failure
    /// (everything else is saved or reloaded; the failing box keeps its last good model text).</summary>
    SaveOrForcedReload,
    /// <summary>In-page operation that rebuilds/tears down the text layer, snapshots model text for undo,
    /// or deletes/clones/moves boxes: stop before teardown or snapshot when flush fails, leaving the live
    /// box and its typed text untouched on screen.</summary>
    InPageRebuildOrSnapshot,
    /// <summary>Export or AI action that switches pages or reads flushed text: stop before switching
    /// pages or running the action when the current page's flush fails.</summary>
    ExportOrAiSwitch,
}

/// <summary>Audit item 20.10 (2026-11-02 hotfix): text flush safety before saving.
///
/// <para><b>The defect.</b> <c>MainWindow.SaveNow</c> ran <c>Surface.FlushTexts(releasing)</c>
/// directly in front of <c>LibraryStore.Save(_library)</c> with no guard. An exception
/// from the RichEdit text flush (such as a disposed COM pointer or invalid text range)
/// aborted <c>SaveNow</c> before the save could run, skipping the library save, paint flush,
/// and file flush. At window close or OS session end, all unsaved work of the session was lost.</para>
///
/// <para><b>The decision.</b> Run the flush; if it throws, log it once through the log
/// action and STILL run the save. If a flush throws half-way, the save writes what the
/// model holds. A save that itself throws keeps today's behaviour (propagates to the caller).</para></summary>
public static class TextFlushSafety
{
    public const string FlushFailedNoticeKey = "Status.TextFlushFailed";
    public const string FlushStoppedNoticeKey = "Status.TextFlushStopped";

    /// <param name="flush">The text flush action (e.g. Surface.FlushTexts).</param>
    /// <param name="save">The save action (e.g. LibraryStore.Save).</param>
    /// <param name="logProblem">Logs an exception thrown by flush (e.g. to crash.log).</param>
    public static void FlushAndSave(Action flush, Action save, Action<Exception> logProblem) =>
        FlushAndSave(flush, save, logProblem, null);

    /// <summary>Runs <paramref name="flush"/>, logs any exception through <paramref name="logProblem"/>
    /// without letting a logger throw skip <paramref name="save"/> or escape, runs <paramref name="save"/>,
    /// and reports whether the flush succeeded via <paramref name="onFlushOutcome"/>.</summary>
    public static void FlushAndSave(Action flush, Action save, Action<Exception> logProblem, Action<bool>? onFlushOutcome)
    {
        bool flushOk = true;
        try { flush(); }
        catch (Exception ex)
        {
            flushOk = false;
            try { logProblem(ex); } catch { }
        }
        save();
        try { onFlushOutcome?.Invoke(flushOk); } catch { }
    }

    /// <summary>Runs <paramref name="flush"/>, logs any exception through <paramref name="logProblem"/>
    /// without letting a logger throw escape, reports the outcome through
    /// <paramref name="onFlushOutcome"/> without letting an outcome throw escape,
    /// and returns whether the flush succeeded.</summary>
    public static bool TryFlush(Action flush, Action<Exception> logProblem, Action<bool>? onFlushOutcome = null)
    {
        bool flushOk = true;
        try { flush(); }
        catch (Exception ex)
        {
            flushOk = false;
            try { logProblem.Invoke(ex); } catch { }
        }
        try { onFlushOutcome?.Invoke(flushOk); } catch { }
        return flushOk;
    }

    /// <summary>Audit item 20.10 round 3: whether an operation of kind <paramref name="op"/> may
    /// proceed after a text flush returned <paramref name="flushOk"/>. Saves and forced page
    /// reloads keep going so everything else is saved or reloaded; in-page rebuild/snapshot
    /// operations and page-switching exports/AI actions stop on failure so unflushable live
    /// text stays intact on screen.</summary>
    public static bool ShouldProceed(TextFlushOp op, bool flushOk) => op switch
    {
        TextFlushOp.SaveOrForcedReload => true,
        TextFlushOp.InPageRebuildOrSnapshot => flushOk,
        TextFlushOp.ExportOrAiSwitch => flushOk,
        _ => flushOk,
    };

    /// <summary>Runs <paramref name="flush"/> via <see cref="TryFlush"/>, then runs
    /// <paramref name="operation"/> only when <see cref="ShouldProceed"/> permits it.
    /// Returns whether <paramref name="operation"/> ran.</summary>
    public static bool FlushThen(
        TextFlushOp op,
        Action flush,
        Action operation,
        Action<Exception> logProblem,
        Action<bool>? onFlushOutcome = null)
    {
        bool flushOk = TryFlush(flush, logProblem, onFlushOutcome);
        if (!ShouldProceed(op, flushOk)) return false;
        operation();
        return true;
    }

    /// <summary>Flushes every box in <paramref name="items"/> even if one or more throw.
    /// Collects any per-box failures and throws one <see cref="AggregateException"/>
    /// naming how many boxes failed after the loop completes.</summary>
    public static void FlushAll<T>(IEnumerable<T> items, Action<T> flushOne)
    {
        List<Exception>? failures = null;
        foreach (var item in items)
        {
            try
            {
                flushOne(item);
            }
            catch (Exception ex)
            {
                failures ??= new List<Exception>();
                failures.Add(ex);
            }
        }
        if (failures != null)
            throw new AggregateException(
                $"{failures.Count} text box{(failures.Count == 1 ? "" : "es")} failed to flush.",
                failures);
    }
}

/// <summary>Audit item 20.10: decides whether to announce a text flush failure
/// via the status line. Announces at most once per page until a later flush
/// of that page succeeds, never during close or shutdown, and never from a
/// background thread (routes through <see cref="UiThreadCall.Dispatch"/>).</summary>
public sealed class TextFlushNoticePolicy
{
    public const string MessageKey = TextFlushSafety.FlushFailedNoticeKey;
    public const string StoppedMessageKey = TextFlushSafety.FlushStoppedNoticeKey;

    /// <summary>Duration during which a just-shown text-flush notice or stopped line
    /// is held on screen before waiting lines drain (matches the 3 s status timeout).</summary>
    public static readonly TimeSpan NoticeHoldWindow = TimeSpan.FromSeconds(3);

    private readonly HashSet<Guid> _notifiedPages = new();
    private readonly HashSet<Guid> _departureTokens = new();
    private readonly object _gate = new();
    private DateTime? _noticeShownUntilUtc;
    private Guid _lastNotifiedPageId;
    private bool _activeNoticeIsSaveFailed;

    /// <summary>Records a page's flush outcome and returns true when one status notice
    /// should be shown. A succeeding flush clears the page's notified state so a future
    /// failure on that page notifies again. Closing/shutdown suppresses the UI notice
    /// without blocking the succeeding reset.</summary>
    public bool RecordOutcome(Guid pageId, bool flushSucceeded, bool allowUiNotice) =>
        RecordOutcome(pageId, flushSucceeded, allowUiNotice, writeErrorActive: false);

    /// <summary>Audit 20.10 round 4a (R4): when <paramref name="writeErrorActive"/> is true
    /// (the save itself failed), <see cref="MessageKey"/> ("Everything else was saved.") is
    /// NOT shown and the page is NOT counted as told, so it appears at the first later save
    /// that succeeds if the box still fails.</summary>
    public bool RecordOutcome(Guid pageId, bool flushSucceeded, bool allowUiNotice, bool writeErrorActive)
    {
        lock (_gate)
        {
            // Round 4c: a departure token (see MarkPageTold) is spent by the FIRST outcome that is
            // recorded for its page - the releasing save on departure - whatever that outcome is.
            bool departureSave = pageId != Guid.Empty && _departureTokens.Remove(pageId);
            if (flushSucceeded)
            {
                _notifiedPages.Remove(pageId);
                if (pageId != Guid.Empty && pageId == _lastNotifiedPageId)
                {
                    _noticeShownUntilUtc = null;
                    _lastNotifiedPageId = Guid.Empty;
                    _activeNoticeIsSaveFailed = false;
                }
                return false;
            }
            if (writeErrorActive) return false;
            if (!allowUiNotice || pageId == Guid.Empty) return false;
            if (departureSave) return false;   // the user was just asked about this box; the page is NOT marked told
            return _notifiedPages.Add(pageId);
        }
    }

    /// <summary>Audit 20.10 round 4a (R2): an action that stops on a failed flush shows
    /// <see cref="StoppedMessageKey"/> EVERY time it stops (except at close or session end)
    /// and does NOT consume the page's once-per-page <see cref="MessageKey"/> slot.</summary>
    public bool RecordStopped(bool allowUiNotice) => allowUiNotice;

    /// <summary>Records that <see cref="MessageKey"/> was just shown on the status bar for
    /// <paramref name="pageId"/>, opening <see cref="NoticeHoldWindow"/>.</summary>
    public void RecordNoticeShown(Guid pageId, DateTime nowUtc)
    {
        lock (_gate)
        {
            _lastNotifiedPageId = pageId;
            _noticeShownUntilUtc = nowUtc + NoticeHoldWindow;
            _activeNoticeIsSaveFailed = true;
        }
    }

    /// <summary>Records that <see cref="StoppedMessageKey"/> was just shown on the status bar
    /// for <paramref name="pageId"/>, opening <see cref="NoticeHoldWindow"/> without marking
    /// the screen as holding the save-succeeded claim.</summary>
    public void RecordStoppedShown(Guid pageId, DateTime nowUtc)
    {
        lock (_gate)
        {
            _lastNotifiedPageId = pageId;
            _noticeShownUntilUtc = nowUtc + NoticeHoldWindow;
            _activeNoticeIsSaveFailed = false;
        }
    }

    /// <summary>Audit 20.10 round 4a (R4): when Quill learns that <c>LibraryStore.WriteError</c>
    /// is set while <see cref="MessageKey"/> ("Everything else was saved.") is on screen, the
    /// claim is no longer true — clear the hold immediately and untell that page so it can be
    /// told on the next working save. Returns true when an active save notice was invalidated.</summary>
    public bool OnWriteErrorDetected(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (!_activeNoticeIsSaveFailed || _noticeShownUntilUtc == null || nowUtc >= _noticeShownUntilUtc.Value)
                return false;
            if (_lastNotifiedPageId != Guid.Empty) _notifiedPages.Remove(_lastNotifiedPageId);
            _noticeShownUntilUtc = null;
            _lastNotifiedPageId = Guid.Empty;
            _activeNoticeIsSaveFailed = false;
            return true;
        }
    }

    /// <summary>Reverses a page's told state when a <see cref="MessageKey"/> notice could not
    /// be shown or was evicted by a write error before reaching the screen.</summary>
    public void UntellPage(Guid id)
    {
        if (id == Guid.Empty) return;
        lock (_gate)
        {
            _notifiedPages.Remove(id);
            if (_lastNotifiedPageId == id && _activeNoticeIsSaveFailed)
            {
                _noticeShownUntilUtc = null;
                _lastNotifiedPageId = Guid.Empty;
                _activeNoticeIsSaveFailed = false;
            }
        }
    }

    /// <summary>Audit 20.10 round 4b (L1), reworked in round 4c: when the user chooses "Leave
    /// anyway" after the leave-page prompt warned them, the releasing save on departure must not
    /// show a redundant <see cref="MessageKey"/> status line on arrival. This arms a ONE-SHOT
    /// token for <paramref name="pageId"/>: the next <see cref="RecordOutcome(Guid,bool,bool,bool)"/>
    /// for that page (the departure save) spends it and shows nothing. The page is NEVER added to
    /// the told set, so while <c>LibraryStore.WriteError</c> is set nothing is left marked (R4: "Only
    /// save-failed"), and nothing stays behind afterwards: a later failure of any box on that page,
    /// after the user comes back, is announced again under the at-most-once-per-page rule.</summary>
    public void MarkPageTold(Guid pageId)
    {
        if (pageId == Guid.Empty) return;
        lock (_gate)
        {
            _departureTokens.Add(pageId);
        }
    }

    /// <summary>Round 4c: forgets every unspent departure token. The window calls it once the
    /// departure save has run (or the page was deleted without one), so a token can never wait
    /// around for a later, unrelated save of the same page.</summary>
    public void ClearDepartureTokens()
    {
        lock (_gate)
        {
            _departureTokens.Clear();
        }
    }

    /// <summary>True while an unspent departure token waits for <paramref name="pageId"/>.</summary>
    public bool HasDepartureToken(Guid pageId)
    {
        lock (_gate)
        {
            return _departureTokens.Contains(pageId);
        }
    }

    /// <summary>Returns false while a just-shown text-flush warning is within its hold window,
    /// preventing ordinary status lines from immediately overwriting it.</summary>
    public bool MayShowOrdinaryStatus(DateTime nowUtc)
    {
        lock (_gate)
        {
            return _noticeShownUntilUtc == null || nowUtc >= _noticeShownUntilUtc.Value;
        }
    }

    /// <summary>Routes the UI status notice through <see cref="UiThreadCall.Dispatch"/>
    /// so it never touches XAML off the UI thread and skips if the window is closing
    /// or shutting down by the time it executes.</summary>
    public static UiRoute DispatchNotice(
        bool onOwnerThread,
        Func<bool> isClosingOrEnding,
        Action showStatus,
        Func<Action, bool> post)
    {
        return UiThreadCall.Dispatch(
            onOwnerThread,
            () => { if (!isClosingOrEnding()) showStatus(); },
            post);
    }
}

/// <summary>Audit 20.10 round 4a (R3): explicit severity of every status line.</summary>
public enum StatusSeverity
{
    Ordinary,
    Serious,
}

/// <summary>Audit 20.10 round 4a (R2/R3/R4): distinguishes special data-safety status lines
/// that interact with the hold window and <c>LibraryStore.WriteError</c>.</summary>
public enum StatusEntryKind
{
    Ordinary,
    Serious,
    TextFlushFailed,
    TextFlushStopped,
    WriteError,
}

/// <summary>Outcome of submitting a line to <see cref="StatusLineQueue"/>. Callers may latch
/// one-shot state (such as <c>_shownRepair</c>, <c>_shownConflict</c>, <c>_shownWriteError</c>)
/// ONLY when the outcome is <see cref="ShownNow"/> or <see cref="Queued"/> (never <see cref="Dropped"/>).</summary>
public enum StatusSubmitOutcome
{
    Dropped,
    ShownNow,
    Queued,
}

/// <summary>One status bar message, its severity, optional action button (6 s), and kind.</summary>
public sealed record StatusEntry(
    string Message,
    StatusSeverity Severity,
    string? ActionLabel = null,
    Action? Action = null,
    StatusEntryKind Kind = StatusEntryKind.Ordinary,
    Guid PageId = default)
{
    public bool HasAction => Action != null && !string.IsNullOrEmpty(ActionLabel);

    public TimeSpan Duration => HasAction
        ? TimeSpan.FromSeconds(6)
        : Kind is StatusEntryKind.TextFlushFailed or StatusEntryKind.TextFlushStopped
            ? TextFlushNoticePolicy.NoticeHoldWindow
            : TimeSpan.FromSeconds(3);
}

/// <summary>Result of <see cref="StatusLineQueue.Submit"/>.</summary>
public readonly record struct StatusSubmitResult(
    StatusSubmitOutcome Outcome,
    StatusEntry? ToShow,
    Guid InvalidatedFlushNoticePageId,
    IReadOnlyList<Guid>? InvalidatedFlushNoticePageIds = null)
{
    /// <summary>Round 4c: EVERY page whose <c>TextFlushFailed</c> line a WriteError evicted
    /// (the one on screen and each queued one), in arrival order. <see cref="InvalidatedFlushNoticePageId"/>
    /// is the first of them, kept for callers that only know one.</summary>
    public IReadOnlyList<Guid> InvalidatedPageIds =>
        InvalidatedFlushNoticePageIds ?? (InvalidatedFlushNoticePageId == Guid.Empty
            ? Array.Empty<Guid>()
            : new[] { InvalidatedFlushNoticePageId });
}

/// <summary>Audit 20.10 round 4a (R3 &amp; R4): pure, headless status-bar queue driven by
/// <c>MainWindow</c>.
///
/// <para>While a flush notice (<c>Status.TextFlushFailed</c> or <c>Status.TextFlushStopped</c>)
/// or any serious line is on screen — or while lines are still waiting — NO status line is
/// thrown away: serious lines wait in FIFO arrival order (without duplicating an identical
/// waiting serious line), and ordinary lines keep only the latest one to show after the
/// serious lines drain. Every action line keeps its 6 s duration and working callback.
/// A <see cref="StatusEntryKind.WriteError"/> arriving while <see cref="StatusEntryKind.TextFlushFailed"/>
/// is on screen replaces it at once (and evicts any queued <c>TextFlushFailed</c>), reporting
/// the page id so <see cref="TextFlushNoticePolicy"/> untells that page. The queue is dropped
/// at window close and OS session end; nothing else may drop a serious line.</para></summary>
public sealed class StatusLineQueue
{
    private readonly object _gate = new();
    private readonly List<StatusEntry> _seriousQueue = new();
    private StatusEntry? _current;
    private DateTime? _currentUntilUtc;
    private StatusEntry? _latestOrdinary;

    public StatusEntry? Current { get { lock (_gate) return _current; } }
    public bool HasCurrent { get { lock (_gate) return _current != null; } }
    public int PendingSeriousCount { get { lock (_gate) return _seriousQueue.Count; } }
    public bool HasPendingOrdinary { get { lock (_gate) return _latestOrdinary != null; } }
    public bool HasWaiting { get { lock (_gate) return _seriousQueue.Count > 0 || _latestOrdinary != null; } }

    private static bool SameSerious(StatusEntry a, StatusEntry b) =>
        a.PageId == b.PageId &&
        string.Equals(a.Message, b.Message, StringComparison.Ordinal) &&
        string.Equals(a.ActionLabel, b.ActionLabel, StringComparison.Ordinal);

    private static bool IsProtected(StatusEntry entry) =>
        entry.Severity == StatusSeverity.Serious ||
        entry.Kind is StatusEntryKind.TextFlushFailed or StatusEntryKind.TextFlushStopped or StatusEntryKind.WriteError;

    public StatusSubmitResult Submit(StatusEntry entry, DateTime nowUtc, bool closingOrSessionEnd)
    {
        lock (_gate)
        {
            if (closingOrSessionEnd)
                return new StatusSubmitResult(StatusSubmitOutcome.Dropped, null, Guid.Empty);

            if (_current != null && _currentUntilUtc != null && nowUtc >= _currentUntilUtc.Value)
            {
                _current = null;
                _currentUntilUtc = null;
            }

            // Round 4c: every evicted TextFlushFailed page, not just one, in arrival order.
            var invalidated = new List<Guid>();
            void Invalidate(Guid id, bool atFront)
            {
                if (id == Guid.Empty || invalidated.Contains(id)) return;
                if (atFront) invalidated.Insert(0, id); else invalidated.Add(id);
            }
            if (entry.Kind == StatusEntryKind.WriteError)
            {
                // R4: never show "Everything else was saved." while WriteError is set.
                for (int i = _seriousQueue.Count - 1; i >= 0; i--)
                {
                    if (_seriousQueue[i].Kind == StatusEntryKind.TextFlushFailed)
                    {
                        Invalidate(_seriousQueue[i].PageId, atFront: true);
                        _seriousQueue.RemoveAt(i);
                    }
                }
                if (_current?.Kind == StatusEntryKind.TextFlushFailed)
                {
                    Invalidate(_current.PageId, atFront: true);
                    for (int i = _seriousQueue.Count - 1; i >= 0; i--)
                    {
                        if (SameSerious(_seriousQueue[i], entry)) _seriousQueue.RemoveAt(i);
                    }
                    _current = entry;
                    _currentUntilUtc = nowUtc + entry.Duration;
                    return Result(StatusSubmitOutcome.ShownNow, entry, invalidated);
                }
            }

            bool nothingWaiting = _seriousQueue.Count == 0 && _latestOrdinary == null;
            bool canShowNow = nothingWaiting && (
                _current == null ||
                !IsProtected(_current) ||
                (_current.Kind == StatusEntryKind.TextFlushStopped && entry.Kind == StatusEntryKind.TextFlushStopped));

            if (canShowNow)
            {
                _current = entry;
                _currentUntilUtc = nowUtc + entry.Duration;
                return Result(StatusSubmitOutcome.ShownNow, entry, invalidated);
            }

            if (entry.Severity == StatusSeverity.Ordinary)
            {
                _latestOrdinary = entry;
                return Result(StatusSubmitOutcome.Queued, null, invalidated);
            }

            for (int i = 0; i < _seriousQueue.Count; i++)
            {
                if (SameSerious(_seriousQueue[i], entry))
                {
                    _seriousQueue[i] = entry;
                    return Result(StatusSubmitOutcome.Queued, null, invalidated);
                }
            }
            _seriousQueue.Add(entry);
            return Result(StatusSubmitOutcome.Queued, null, invalidated);
        }
    }

    private static StatusSubmitResult Result(StatusSubmitOutcome outcome, StatusEntry? toShow, List<Guid> invalidated) =>
        new StatusSubmitResult(outcome, toShow, invalidated.Count > 0 ? invalidated[0] : Guid.Empty, invalidated.ToArray());

    public StatusEntry? OnTimerElapsed(DateTime nowUtc, bool closingOrSessionEnd)
    {
        lock (_gate)
        {
            if (closingOrSessionEnd)
            {
                ClearLocked();
                return null;
            }
            if (_seriousQueue.Count > 0)
            {
                var next = _seriousQueue[0];
                _seriousQueue.RemoveAt(0);
                _current = next;
                _currentUntilUtc = nowUtc + next.Duration;
                return next;
            }
            if (_latestOrdinary != null)
            {
                var next = _latestOrdinary;
                _latestOrdinary = null;
                _current = next;
                _currentUntilUtc = nowUtc + next.Duration;
                return next;
            }
            _current = null;
            _currentUntilUtc = null;
            return null;
        }
    }

    /// <summary>When a later flush on <paramref name="pageId"/> succeeds, release an active
    /// hold for that same page early and return the next waiting line (if any).</summary>
    public StatusEntry? ReleaseHoldForPage(Guid pageId, DateTime nowUtc, bool closingOrSessionEnd)
    {
        lock (_gate)
        {
            if (closingOrSessionEnd || pageId == Guid.Empty) return null;
            if (_current != null &&
                (_current.Kind == StatusEntryKind.TextFlushFailed || _current.Kind == StatusEntryKind.TextFlushStopped) &&
                _current.PageId == pageId)
            {
                if (_seriousQueue.Count > 0 || _latestOrdinary != null)
                    return OnTimerElapsed(nowUtc, closingOrSessionEnd);
                _current = null;
                _currentUntilUtc = null;
            }
            return null;
        }
    }

    public void DismissCurrent()
    {
        lock (_gate)
        {
            _current = null;
            _currentUntilUtc = null;
        }
    }

    public void Clear()
    {
        lock (_gate) ClearLocked();
    }

    private void ClearLocked()
    {
        _current = null;
        _currentUntilUtc = null;
        _seriousQueue.Clear();
        _latestOrdinary = null;
    }
}

/// <summary>Audit 20.10 round 4b (L1/L2): distinguishes user-initiated page navigation/teardown
/// from Quill's own internal page loads (startup, foreign merge, export walk, recovery).</summary>
public enum LeavePageRoute
{
    User,
    Internal,
}

/// <summary>Audit 20.10 round 4b (L1/L2): pure decision for leaving or switching the current page.</summary>
public enum LeavePageDecision
{
    /// <summary>L2: user clicked the page already open — do nothing (no save-and-reload, no prompt).</summary>
    Nothing,
    /// <summary>Proceed to leave or switch without prompting.</summary>
    Proceed,
    /// <summary>L1: ask the user ("Stay on page" / "Leave anyway") before anything changes.</summary>
    Ask,
}

/// <summary>Audit 20.10 round 4b (L3): pure decision for closing the window.</summary>
public enum CloseWindowDecision
{
    /// <summary>Proceed to close without prompting.</summary>
    Proceed,
    /// <summary>L3: ask the user ("Stay in Quill" / "Close anyway") before any save, recording stop or teardown.</summary>
    Ask,
}

/// <summary>Audit 20.10 round 4b: outcome of running <see cref="PageLeaveClosePolicy.GateLeavePageAsync"/>.</summary>
public enum LeavePageResult
{
    /// <summary>L2: user clicked the page already open — nothing changed, no save/reload, no prompt.</summary>
    Nothing,
    /// <summary>Allowed to proceed (flush OK, internal route, or user clicked "Leave anyway").</summary>
    Proceed,
    /// <summary>User chose "Stay on page", pressed Esc, another prompt was open, or the dialog could not open.</summary>
    Stay,
}

/// <summary>Audit 20.10 round 4b (L1/L2/L3): pure decision and gate coordinators for leaving a page
/// and closing the window while a text box on the current page cannot be flushed. The window only
/// carries out these decisions.</summary>
public static class PageLeaveClosePolicy
{
    public const string LeaveTitleKey = "Dialog.TextFlushLeave.Title";
    public const string LeaveBodyKey  = "Dialog.TextFlushLeave.Body";
    public const string LeaveStayKey  = "Dialog.TextFlushLeave.Stay";
    public const string LeaveGoKey    = "Dialog.TextFlushLeave.Leave";

    public const string CloseTitleKey = "Dialog.TextFlushClose.Title";
    public const string CloseBodyKey  = "Dialog.TextFlushClose.Body";
    public const string CloseStayKey  = "Dialog.TextFlushClose.Stay";
    public const string CloseGoKey    = "Dialog.TextFlushClose.Close";

    /// <summary>L1 &amp; L2 pure decision for leaving/switching away from <paramref name="currentPageId"/>
    /// toward <paramref name="targetPageId"/> (<see cref="Guid.Empty"/> when tearing down without a specific
    /// target page, e.g. deleting the current page or creating a new one).</summary>
    public static LeavePageDecision DecideLeavePage(
        Guid currentPageId,
        Guid targetPageId,
        bool flushOk,
        LeavePageRoute route)
    {
        if (currentPageId == Guid.Empty) return LeavePageDecision.Proceed;
        if (route == LeavePageRoute.Internal) return LeavePageDecision.Proceed;
        if (currentPageId == targetPageId) return LeavePageDecision.Nothing;
        return flushOk ? LeavePageDecision.Proceed : LeavePageDecision.Ask;
    }

    /// <summary>L3 pure decision for closing the window. Windows shutdown/sign-out
    /// (<paramref name="isSessionEnd"/>) NEVER asks and always proceeds.</summary>
    public static CloseWindowDecision DecideCloseWindow(
        bool hasCurrentPage,
        bool flushOk,
        bool isSessionEnd)
    {
        if (isSessionEnd) return CloseWindowDecision.Proceed;
        if (!hasCurrentPage) return CloseWindowDecision.Proceed;
        return flushOk ? CloseWindowDecision.Proceed : CloseWindowDecision.Ask;
    }

    /// <summary>Safe prompt-result interpreter: ONLY an explicit confirmation (<c>true</c>)
    /// leaves or closes; Stay (<c>false</c>), Esc, cancel, or inability to show (<c>null</c>)
    /// ALWAYS stays.</summary>
    public static bool InterpretPromptAnswer(bool? confirmedLeaveOrClose) =>
        confirmedLeaveOrClose == true;

    /// <summary>Coordinates a leave-page request: enforces L2 same-page no-op before flushing,
    /// enforces single-dialog re-entrancy, catches any dialog failure as Stay, marks the page
    /// told ONLY on explicit Leave anyway, and invokes <paramref name="onStay"/> on Stay.</summary>
    public static async Task<LeavePageResult> GateLeavePageAsync(
        Guid currentPageId,
        Guid targetPageId,
        LeavePageRoute route,
        Func<bool> tryCheckFlush,
        Func<bool> isPromptOpen,
        Action<bool> setPromptOpen,
        Func<Task<bool?>> askUser,
        Action<Guid> markPageTold,
        Action onStay)
    {
        if (isPromptOpen()) return LeavePageResult.Stay;

        var pre = DecideLeavePage(currentPageId, targetPageId, flushOk: false, route);
        if (pre == LeavePageDecision.Nothing) return LeavePageResult.Nothing;
        if (pre == LeavePageDecision.Proceed) return LeavePageResult.Proceed;

        bool flushOk = tryCheckFlush();
        var decision = DecideLeavePage(currentPageId, targetPageId, flushOk, route);
        if (decision == LeavePageDecision.Nothing) return LeavePageResult.Nothing;
        if (decision == LeavePageDecision.Proceed) return LeavePageResult.Proceed;

        setPromptOpen(true);
        bool leave = false;
        try
        {
            leave = InterpretPromptAnswer(await askUser());
        }
        catch
        {
            leave = false;
        }
        finally
        {
            setPromptOpen(false);
        }

        if (leave)
        {
            markPageTold(currentPageId);
            return LeavePageResult.Proceed;
        }
        try { onStay(); } catch { }
        return LeavePageResult.Stay;
    }

    /// <summary>Coordinates a window-close request: session end proceeds immediately without
    /// asking; otherwise checks flush and asks FIRST before <paramref name="performClose"/>
    /// (which runs save, recording stop, and teardown). Stay, Esc, already-open prompt, or
    /// inability to show the dialog cancels the close and invokes <paramref name="onStay"/>.</summary>
    public static async Task<bool> GateCloseWindowAsync(
        bool hasCurrentPage,
        bool isSessionEnd,
        Func<bool> tryCheckFlush,
        Func<bool> isPromptOpen,
        Action<bool> setPromptOpen,
        Func<Task<bool?>> askUser,
        Action performClose,
        Action onStay)
    {
        if (DecideCloseWindow(hasCurrentPage, flushOk: false, isSessionEnd) == CloseWindowDecision.Proceed)
        {
            performClose();
            return true;
        }
        if (isPromptOpen()) return false;

        bool flushOk = tryCheckFlush();
        if (DecideCloseWindow(hasCurrentPage, flushOk, isSessionEnd) == CloseWindowDecision.Proceed)
        {
            performClose();
            return true;
        }

        setPromptOpen(true);
        bool close = false;
        try
        {
            close = InterpretPromptAnswer(await askUser());
        }
        catch
        {
            close = false;
        }
        finally
        {
            setPromptOpen(false);
        }

        if (close)
        {
            performClose();
            return true;
        }
        try { onStay(); } catch { }
        return false;
    }
}
