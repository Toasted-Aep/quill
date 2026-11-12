using System.Reflection;
using System.Text;
using SyncSim.Sim;

namespace SyncSim.Scenarios;

/// <summary>One row of the table of expected results. Xfail == null means PASS is expected.
/// Otherwise the row must fail, and fail on EXACTLY the listed check ids: a known defect
/// that starts failing for another reason, or that gets fixed, is a mismatch.</summary>
internal sealed record Row(string Id, string Title, Func<Result> Run, string[]? Xfail, string Ref);

/// <summary>
/// THE TABLE OF EXPECTED RESULTS. Every result the harness can print is decided here, in
/// one place. Today's code is the code under test, so most of the design's acceptance tests
/// are expected to fail, each for a reason the audit (docs/design/data-safety-audit.md, at
/// b2b656e) or the design (docs/design/sync-v2.md, at ab5c891) already names. When a stage
/// fixes one, its row flips from XFAIL to PASS here, in the same commit.
///
/// Check ids: conv = devices do not end byte-identical; lost = an acknowledged edit is
/// missing; resurrect = erased or deleted data is alive; detached = the open page left the
/// tree; trash = a deleted container is not in the trash; undo, move, d3paper, remotetext,
/// phantom, readable, resent, stable, compacted = the scenario-specific checks of Tests.cs.
/// </summary>
internal static class Table
{
    private static readonly string[] None = Array.Empty<string>();
    private static string[] X(params string[] ids) => ids;

    // the shared references
    private const string F6 = "audit finding 6, design s2 problems 1-2: an element tombstone has no Parent, so Apply drops it";
    private const string F19 = "audit finding 19, design s2 problem 6: shadow and counter advance before an unflushed, swallowed append";

    public static IReadOnlyList<Row> Rows => new List<Row>
    {
        // ---- guards ----
        new("FROZEN-1", "the frozen Legacy copy is byte-for-byte what Legacy/FROZEN.txt records", FrozenGuard, null, ""),

        // ---- baselines: what works today and must keep working ----
        new("BL-01", "an element A draws reaches B", Tests.BL01_AddPropagates, null, ""),
        new("BL-02", "page, section and notebook deletes reach B", Tests.BL02_ContainerDeletesPropagate, null, ""),
        new("BL-03", "a rename and a new page, section and notebook reach B", Tests.BL03_NewAndRenamedContainers, null, ""),
        new("BL-04", "a settled world stays settled", Tests.BL04_SettledWorldIsStable, null, ""),
        new("BL-05", "disjoint edits on two devices converge", Tests.BL05_DisjointEditsConverge, null, ""),
        new("BL-06", "a clean restart resends nothing", Tests.BL06_CleanRestartResendsNothing, null, ""),
        new("BL-07", "a device that was offline catches up (three devices)", Tests.BL07_ThreeDevicesChain, null, ""),
        new("BL-08", "delete a page to the trash and restore it, one device", Tests.BL08_TrashAndRestoreOnOneDevice, null, ""),

        // ---- the design's acceptance tests, legacy variants ----
        new("AT-01", "ElementDeletePropagates: A erases S, B ends without S", Tests.AT01_ElementDeletePropagates, X("conv", "resurrect"), F6),
        new("AT-01b", "CompactedElementBeforePage: an element op is read before its page's op (compacted log)", Tests.AT01b_CompactedElementBeforePage, X("conv", "lost"),
            "design s2 D5: compaction keeps the latest op per key in counter order, so an element can precede its page; Apply drops it and the cursor passes it"),
        new("AT-01c", "DeleteBeforeCreate: a parentless tombstone arrives before its page (M01)", Tests.AT01c_ParentlessTombstoneBeforePage, X("conv", "resurrect"),
            "sync-v2.md s14.3, M01: parentless tombstone arrives before its page; Apply drops it, subsequent page creation resurrects the element"),
        new("AT-02a", "PartialEraseNoDoubleInk: B ends with F1 and F2 and without S", Tests.AT02a_PartialEraseNoDoubleInk, X("conv", "resurrect"), F6),
        new("AT-02b", "PartialErase, move variant: B moves S offline, S stays erased", Tests.AT02b_EraseVersusOfflineMove, X("resurrect"),
            F6 + "; and B's upsert of S re-creates it on A"),
        new("AT-02c", "PartialErase, undo variant: erase+undo on A, move on B, S alive at B's position everywhere", Tests.AT02c_EraseUndoVersusOfflineMove, X("conv", "lost"),
            "design s2 problem 5: ops apply by arrival order, the last one applied wins on each device"),
        new("AT-03", "FreshDeviceJoin: C joins after 200 draws and 100 erases and ends equal to A", Tests.AT03_FreshDeviceJoin, X("conv", "resurrect"),
            "audit finding 6 (new PC): a clean replay re-applies every upsert and drops every element delete"),
        new("AT-04", "ReinstallNoResurrection: deviceid.txt and synccursors.json deleted", Tests.AT04_ReinstallNoResurrection, X("resurrect"),
            "audit finding 6, its single-PC test; design s2 problem 2"),
        new("AT-05", "MoveThenContainerDelete: P moved to S2 on A, S1 deleted on B", Tests.AT05_MoveThenContainerDelete, X("lost", "trash"),
            "audit finding 19 bullet 2, design s2 problem 3: a move emits no op, a section delete tombstones its pages by id"),
        new("AT-06a", "UnsavedEditSurvivesMerge: an unsaved stroke move survives a merge on the page", Tests.AT06a_UnsavedEditSurvivesMerge, X("conv", "lost"),
            "audit finding 19 bullet 3, design s2 problem 4: the shadow is rebuilt from the live model after a merge"),
        new("AT-06b", "TypedTextSurvivesMerge (legacy variant): A's typed text reaches B", Tests.AT06b_TypedTextSurvivesMerge, null, ""),
        new("AT-06c", "RemoteTextNotOverwritten: B's concurrent text survives somewhere", Tests.AT06c_RemoteTextNotOverwritten, X("remotetext"),
            "design s2 D7 and problem 5: the box is flushed after the merge and overwrites the remote text; no keep-both"),
        new("AT-07a", "ConcurrentEdits: two moves of one stroke converge", Tests.AT07a_ConcurrentStrokeMoves, X("conv"), "audit finding 19 bullet 4, design s2 problem 5"),
        new("AT-07b", "ConcurrentEdits: two recolours of one shape converge", Tests.AT07b_ConcurrentShapeRecolours, X("conv"), "audit finding 19 bullet 4, design s2 problem 5"),
        new("AT-07c", "ConcurrentEdits: two text bodies converge", Tests.AT07c_ConcurrentTextBodies, X("conv"), "audit finding 19 bullet 4, design s2 problem 5"),
        new("AT-07d", "ConcurrentEdits: two renames of one page converge", Tests.AT07d_ConcurrentPageRenames, X("conv"), "audit finding 19 bullet 4, design s2 problem 5"),
        new("AT-08.1", "CrashEveryStep: crash before the save, nothing acknowledged appears", Tests.AT08_CP1_CrashBeforeSave, null, ""),
        new("AT-08.2", "CrashEveryStep: crash after the append, before library.json", Tests.AT08_CP2_CrashAfterAppendBeforeLibrary, X("conv"),
            "design s2 D2: a device never replays its own log, so an op that reached peers is gone from the device that wrote it"),
        new("AT-08.3a", "CrashEveryStep: power cut, the append is torn", Tests.AT08_CP3a_PowerLossTorn, X("conv", "lost"), F19),
        new("AT-08.3b", "CrashEveryStep: power cut, the append is zero-filled", Tests.AT08_CP3b_PowerLossZeroFilled, X("conv", "lost"), F19),
        new("AT-08.4", "CrashEveryStep: crash between the append and the cursor write (counter reused)", Tests.AT08_CP4_CrashBeforeCursorWrite, X("conv", "lost"),
            "design s2 problem 6 and D1: the append and the cursor write share one try, a lost counter is reused and peers skip the ops"),
        new("AT-08.5", "CrashEveryStep: crash after a clean save", Tests.AT08_CP5_CrashAfterCleanSave, null, ""),
        new("AT-09", "TornTail: a device dies mid-append, restarts, a new device joins", Tests.AT09_TornTail, X("conv", "lost"),
            "audit finding 19 bullet 5: the cursor jumps to fs.Length past a torn line; the next append fuses with the fragment"),
        new("AT-10a", "ConflictCopies (OneDrive naming): a copy of A's own log is not replayed at A", Tests.AT10a_ConflictCopyOneDrive, X("resurrect"),
            "audit finding 6 last bullet, design s2 problem 9: oplog.*.jsonl matches the copy, Split('.').Last() makes it a new actor read from 0"),
        new("AT-10b", "ConflictCopies (Dropbox naming)", Tests.AT10b_ConflictCopyDropbox, X("resurrect"), "as AT-10a"),
        new("AT-10c", "ConflictCopies (Syncthing naming)", Tests.AT10c_ConflictCopySyncthing, X("resurrect"), "as AT-10a"),
        new("AT-10d", "ConflictCopies (Google Drive naming)", Tests.AT10d_ConflictCopyGoogleDrive, X("resurrect"), "as AT-10a"),
        new("AT-11", "PeerTrashesOpenPage: A switches away, no edit goes to a detached page", Tests.AT11_PeerTrashesOpenPage, X("detached", "lost"),
            "audit finding 19 bullet 1, design s2 problem 8: Apply returns the page id after removing it, the window reloads the detached page"),
        new("AT-12", "UndoSurvivesMerge: a merge on the page does not eat A's undo history", Tests.AT12_UndoSurvivesMerge, X("undo"),
            "audit finding 19 last bullet: the merge reloads the page (InkSurface.LoadPage clears undo)"),
        new("AT-19", "LostCursorFile: the counter restarts and peers skip the device's new ops", Tests.AT19_LostCursorFile, X("conv", "lost"),
            "design s2 D1: the counter lives in synccursors.json, apart from the device id"),
        new("AT-20a", "ReadersNeverStall: a garbled middle line, complete lines are read", Tests.AT20a_GarbledMiddle, null, ""),
        new("AT-20b", "ReadersNeverStall: a log rolled back to a shorter version and grown again", Tests.AT20b_ShrunkenLog, X("conv", "lost"),
            "design s2 problem 6 (cursor): MergeForeign skips a file no longer than the stored offset and never re-reads it"),
        new("AT-20c", "ReadersNeverStall: a sharing violation is skipped and read next pass", Tests.AT20c_SharingViolation, null, ""),
        new("AT-24", "DiskFull (legacy: the log append fails): everything is journaled once it works again", Tests.AT24_AppendFails, X("conv", "lost"), F19),

        // ---- defects the design lists that no AT pins alone ----
        new("AT-X-trash", "a container deleted on any device is in the trash on every device", Tests.ATX_TrashAcrossDevices, X("trash"),
            "audit finding 16: the bin is cached per session and rewritten whole; a peer's delete never enters the local bin"),
        new("AT-X-d3", "a page's paper texture reaches B", Tests.ATX_PageFieldsSync, X("d3paper"), "design s2 D3: PageMetaJson is a hand-picked subset"),
        new("AT-X-move", "a page moved to another section moves on B", Tests.ATX_PageMoveSyncs, X("conv", "move"), "design s2 problem 3: PageMetaJson has no parent, a move changes no hash"),

        // ---- soak ----
        new("SOAK-DET", "the same seeds give the same final state twice", SoakDeterminism, null, ""),
        new("SOAK-SAFE", $"soak, actions today's build must get right: no seed violates the oracle", () => SoakRow(false), null, ""),
        new("SOAK-FULL", $"soak, every action the audit says is broken: the known defects show, nothing throws", () => SoakRow(true), X("soak"),
            "every violated check is one of the table's known defects above (F6, F19, D1-D7, problems 3-6, 8, 9)"),
    };

    // ----------------------------------------------------------------------------------

    public static int SafeSeeds = 150, FullSeeds = 150;
    public static string SoakNote = "";

    public static readonly string[] RequiredFullActions =
    [
        "comment", "delpage", "draw", "edit", "erase", "merge",
        "move", "movepage", "page", "perase", "rename", "restart",
        "save", "shape", "sync", "tear", "text", "unflushed"
    ];

    private static Result SoakRow(bool full)
    {
        int count = full ? FullSeeds : SafeSeeds;
        if (count == 0)
        {
            var skipRes = new Result();
            skipRes.Note($"{(full ? "FULL" : "SAFE")} soak: skipped (--soak 0)");
            if (full) skipRes.Check("soak", false, "skipped (--soak 0)");
            return skipRes;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var s = Soak.Run(full, full ? 5000 : 1000, count);
        var r = new Result();
        r.Check("exception", s.Exceptions == 0, s.FirstException);
        bool retryOk = !s.SeedFailedTwice && s.MaxRetriesPerSeed <= 1 && !(s.Retries >= 3 && s.Retries > count * 0.02);
        r.Check("retry", retryOk,
            s.SeedFailedTwice ? $"at least one seed failed twice on transient file errors: {s.FirstRetryFailure}" :
            s.MaxRetriesPerSeed > 1 ? "a seed retried more than once" :
            s.Retries >= 3 && s.Retries > count * 0.02 ? $"{s.Retries} seeds retried (aggregate cap: >2% and >=3 of {count} seeds)" : "");
        r.Check("soak", s.Violating == 0, s.FirstViolation);
        if (full)
        {
            var missing = RequiredFullActions.Where(k => !s.ActionCounts.TryGetValue(k, out var c) || c == 0).ToList();
            r.Check("actions", missing.Count == 0, missing.Count == 0 ? "" : $"actions never executed: {string.Join(", ", missing)}");
            r.Note($"actions: {string.Join(", ", s.ActionCounts.Select(kv => $"{kv.Key}={kv.Value}"))}");
        }
        if (s.Transient > 0) r.Note($"{s.Transient} seed(s) hit a transient file error and were retried once ({s.FirstTransient})");
        r.Note($"{(full ? "FULL" : "SAFE")} soak: {s.Seeds} seeds, {s.Violating} violating, {s.Exceptions} exceptions, {s.Retries} retries, {sw.Elapsed.TotalSeconds:0.0}s; by check: " +
               (s.ByCheck.Count == 0 ? "none" : string.Join(", ", s.ByCheck.Select(kv => $"{kv.Key}={kv.Value}"))));
        return r;
    }

    private static Result SoakDeterminism()
    {
        var r = new Result();
        if (SafeSeeds == 0 && FullSeeds == 0)
        {
            r.Note("soak determinism: skipped (--soak 0)");
            return r;
        }
        var a = Soak.Run(true, 7000, 6); var b = Soak.Run(true, 7000, 6);
        var c1 = Soak.Run(false, 7100, 6); var c2 = Soak.Run(false, 7100, 6);
        r.Check("determinism", a.Digests.SequenceEqual(b.Digests) && c1.Digests.SequenceEqual(c2.Digests) && a.Exceptions == 0 && c1.Exceptions == 0,
            "two runs of the same seeds ended in different states");
        return r;
    }

    private static Result FrozenGuard()
    {
        var r = new Result();
        var dir = typeof(Table).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "LegacyDir")?.Value ?? "";
        var rec = Path.Combine(dir, "FROZEN.txt");
        r.Check("frozen", File.Exists(rec), "Legacy/FROZEN.txt is missing (" + rec + ")");
        if (!File.Exists(rec)) return r;
        foreach (var line in File.ReadAllLines(rec))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[0].Length != 64) continue;
            var f = Path.Combine(dir, parts[1]);
            string h = "missing";
            if (File.Exists(f))
            {
                var text = File.ReadAllText(f, Encoding.UTF8).Replace("\r\n", "\n").Replace("\n", "\r\n");
                h = Guard.Sha(Encoding.UTF8.GetBytes(text));
            }
            r.Check("frozen", string.Equals(h, parts[0], StringComparison.OrdinalIgnoreCase), $"{parts[1]} no longer matches its recorded hash");
        }
        return r;
    }
}
