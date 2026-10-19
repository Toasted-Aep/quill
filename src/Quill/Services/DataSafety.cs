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
// Every default below is an ORCHESTRATOR DEFAULT (DATA-SAFETY-DEFAULTS-FOR-OWNER,
// 2026-10-14), not the owner's words, and is labelled so where it is applied.
// The owner may overrule any of them.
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

    /// <param name="debounce">The user's autosave interval (0.5 to 10 s).</param>
    /// <param name="pendingFor">How long ago the oldest unsaved change was made.</param>
    public static TimeSpan NextDelay(TimeSpan debounce, TimeSpan pendingFor)
    {
        if (pendingFor < TimeSpan.Zero) pendingFor = TimeSpan.Zero;
        var untilCap = MaxDelay - pendingFor;
        var d = debounce < untilCap ? debounce : untilCap;
        return d < MinDelay ? MinDelay : d;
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
/// <para><i>Orchestrator default 2.</i> The close stops the recording and commits
/// the take BEFORE the close save (that is wired in MainWindow). This is the
/// other half: at load, an audio take on disk that no page points at is
/// re-attached to its page by its FILE NAME (a take's name starts with the page's
/// id). No audio file is ever deleted or renamed.</para>
///
/// <para><b>What is re-attached, and what is only reported.</b> A take is adopted
/// only where it replaces NOTHING: the page has no recording, or the recording it
/// names is not on disk. A page that already has a working recording is never
/// switched to another file, because an older take that was replaced and an
/// interrupted newer one look the same on disk and which of them the user wants
/// is not something to guess; a NEWER unattached take is reported (the caller
/// logs it) and left exactly where it is. A zero-length file is the placeholder a
/// recording creates before the microphone opens; it is skipped, not adopted and
/// not deleted. Among several takes for one page the highest-numbered wins.</para>
///
/// <para>The start tick that syncs ink to audio is not stored anywhere but the
/// page, so an adopted take comes back with <c>AudioStartTicks = 0</c> (no ink
/// sync; the audio plays). Deriving it from the file's creation time was
/// considered and parked as a question for the owner.</para></summary>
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

    public sealed class Result
    {
        public List<AdoptedTake> Adopted { get; } = new();
        /// <summary>Takes NEWER than the recording their page already has: kept
        /// on disk, not attached, reported so the owner can decide.</summary>
        public List<AdoptedTake> Unattached { get; } = new();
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
        string[] files;
        try
        {
            if (!Directory.Exists(audioDir)) return result;
            files = Directory.GetFiles(audioDir, "*.m4a");
        }
        catch { return result; }

        // the best (highest-numbered) take with content, per page id
        var best = new Dictionary<Guid, (TakeOrder Order, string Path)>();
        foreach (var f in files)
        {
            if (!TryParseTake(System.IO.Path.GetFileName(f), out var id, out var order)) continue;
            if (!HasContent(f)) continue;
            if (!best.TryGetValue(id, out var cur) || order.CompareTo(cur.Order) > 0) best[id] = (order, f);
        }
        if (best.Count == 0) return result;

        var pages = new Dictionary<Guid, NotePage>();
        foreach (var nb in lib.Notebooks)
            foreach (var sec in nb?.Sections ?? new List<Section>())
                foreach (var pg in sec?.Pages ?? new List<NotePage>())
                    if (pg != null) pages.TryAdd(pg.Id, pg);

        foreach (var (id, take) in best.OrderBy(kv => kv.Value.Path, StringComparer.OrdinalIgnoreCase)
                     .Select(kv => (kv.Key, kv.Value)))
        {
            if (!pages.TryGetValue(id, out var page)) continue;   // not in the library (trashed, another device)
            var current = page.AudioFile;
            if (Exists(current))
            {
                if (TryParseTake(System.IO.Path.GetFileName(current!), out var curId, out var curOrder) &&
                    curId == id && take.Order.CompareTo(curOrder) > 0)
                    result.Unattached.Add(new AdoptedTake(id, page.Name, take.Path));
                continue;
            }
            page.AudioFile = take.Path;
            page.AudioStartTicks = 0;
            result.Adopted.Add(new AdoptedTake(id, page.Name, take.Path));
        }
        return result;
    }
}
