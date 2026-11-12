using System.Text.Json;
using System.Text.RegularExpressions;
using Quill.Models;
using SyncSim.Sim;

namespace SyncSim.Scenarios;

/// <summary>
/// The acceptance tests of docs/design/sync-v2.md section 14.3 that today's build can be
/// run against, written as fixed-seed scenarios over the frozen legacy code (LegacyDevice).
/// Each returns the checks it made; the expectation of each row lives in Table.cs.
/// AT-nn names are the design's; BL-nn are baselines the build must keep passing (they
/// prove the oracle can say "fine"); AT-X-nn are defects the design's section 2 lists that
/// no AT-nn pins on its own.
/// </summary>
internal static class Tests
{
    private static string J(object o) => JsonSerializer.Serialize(o);
    private static Guid Id(Ctx c, string l) => c.W.Id(l);

    // =========================== baselines: what works today ===========================

    public static Result BL01_AddPropagates()
    {
        var c = new Ctx("BL01");
        var e = Id(c, "e1");
        var st = c.A.Draw(c.Page(c.A, c.P1), e, 100, 100);
        c.A.MoveStroke(c.Page(c.A, c.P1), st, 10, 0);
        c.A.Save();
        c.Finish();
        var bStroke = c.Bd.FindStroke(e);
        c.R.Check("lost", bStroke != null && bStroke.Points[0].X == 110, "B never got A's moved stroke");
        return c.R;
    }

    public static Result BL02_ContainerDeletesPropagate()
    {
        var c = new Ctx("BL02");
        c.A.DeletePage(c.Page(c.A, c.P2));
        c.A.DeleteSection(c.A.SecById(c.S2)!);
        c.A.DeleteNotebook(c.A.NbById(c.N2)!);
        c.Finish();
        var b = c.Bd;
        c.R.Check("lost", b.PageById(c.P2) == null && b.SecById(c.S2) == null && b.PageById(c.P3) == null && b.NbById(c.N2) == null,
            "a deleted page, section or notebook is still on B");
        return c.R;
    }

    public static Result BL03_NewAndRenamedContainers()
    {
        var c = new Ctx("BL03");
        var a = c.A;
        a.RenamePage(c.Page(a, c.P1), "P1 renamed");
        a.RenameSection(a.SecById(c.S1)!, "S1 renamed");
        var p5 = a.AddPage(a.SecById(c.S1)!, Id(c, "p5"), "P5");
        a.Draw(p5, Id(c, "e5"), 10, 10);
        var s4 = a.AddSection(a.NbById(c.N1)!, Id(c, "s4"), "S4");
        a.AddPage(s4, Id(c, "p6"), "P6");
        var n3 = a.AddNotebook(Id(c, "n3"), "Notebook 3");
        a.RenameNotebook(n3, "N3 renamed");
        var s5 = a.AddSection(n3, Id(c, "s5"), "S5");
        a.AddPage(s5, Id(c, "p7"), "P7");
        a.Save();
        c.Finish();
        var b = c.Bd;
        c.R.Check("lost", b.PageById(c.P1)!.Name == "P1 renamed" && b.SecById(c.S1)!.Name == "S1 renamed"
            && b.PageById(Id(c, "p5")) != null && b.FindStroke(Id(c, "e5")) != null
            && b.SecById(Id(c, "s4")) != null && b.PageById(Id(c, "p6")) != null
            && b.NbById(Id(c, "n3")) != null && b.NbById(Id(c, "n3"))!.Name == "N3 renamed" && b.PageById(Id(c, "p7")) != null,
            "a rename or a new notebook, section or page did not reach B");
        return c.R;
    }

    public static Result BL04_SettledWorldIsStable()
    {
        var c = new Ctx("BL04");
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e1"), 5, 5);
        c.A.Save();
        c.Finish();
        var before = c.W.Devices.Select(d => Oracle.Project(d.Lib)).ToList();
        var cloud = string.Join(",", c.W.Cloud.Names.Select(n => n + "@" + c.W.Cloud.Version(n)));
        bool again = c.W.Quiesce();
        var after = c.W.Devices.Select(d => Oracle.Project(d.Lib)).ToList();
        c.R.Check("stable", again && before.SequenceEqual(after) && cloud == string.Join(",", c.W.Cloud.Names.Select(n => n + "@" + c.W.Cloud.Version(n))),
            "merging and syncing a settled world changed something");
        return c.R;
    }

    public static Result BL05_DisjointEditsConverge()
    {
        var c = new Ctx("BL05");
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "ea"), 100, 100);
        c.A.MoveStroke(c.Page(c.A, c.P1), c.A.FindStroke(c.St1)!, 15, 0);
        c.Bd.AddShape(c.Page(c.Bd, c.P2), Id(c, "hb"), 7, 7);
        c.Bd.RecolourShape(c.Bd.FindShape(c.Sh1)!, "#ff0000");
        c.A.Save(); c.Bd.Save();
        c.Finish();
        var bSt1 = c.Bd.FindStroke(c.St1);
        var aSh1 = c.A.FindShape(c.Sh1);
        c.R.Check("lost", c.Bd.FindStroke(Id(c, "ea")) != null && c.A.FindShape(Id(c, "hb")) != null
            && bSt1 != null && bSt1.Points[0].X == 25 && aSh1 != null && aSh1.Color == "#ff0000",
            "an edit made on the other device is missing or wrong");
        return c.R;
    }

    public static Result BL06_CleanRestartResendsNothing()
    {
        var c = new Ctx("BL06");
        c.A.SetStatic("ConflictWarning", "devA");
        bool bSeen = c.Bd.GetStatic("ConflictWarning") != null;
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e1"), 5, 5);
        c.A.Save();
        c.W.Quiesce();
        long lines = c.Lines(c.A.OplogPath);
        c.A.Restart();
        bool aSeen = c.A.GetStatic("ConflictWarning") != null;
        c.R.Check("statics", !bSeen && !aSeen, "static properties on LibraryStore leaked across devices or survived crash");
        c.Finish();
        c.R.Check("resent", c.Lines(c.A.OplogPath) == lines, $"the oplog went from {lines} to {c.Lines(c.A.OplogPath)} lines across a clean restart");
        c.R.Check("lost", c.Bd.FindStroke(Id(c, "e1")) != null);
        return c.R;
    }

    public static Result BL07_ThreeDevicesChain()
    {
        var c = new Ctx("BL07", devices: 3);
        c.C!.Online = false;
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e1"), 5, 5); c.A.Save();
        c.Bd.AddShape(c.Page(c.Bd, c.P2), Id(c, "h1"), 5, 5); c.Bd.Save();
        c.W.Quiesce();
        c.C.Online = true;
        c.Finish();
        c.R.Check("lost", c.C.FindStroke(Id(c, "e1")) != null && c.C.FindShape(Id(c, "h1")) != null, "C missed edits made while it was offline");
        return c.R;
    }

    public static Result BL08_TrashAndRestoreOnOneDevice()
    {
        var c = new Ctx("BL08", devices: 1);
        var p = c.Page(c.A, c.P2);
        bool del = c.A.DeletePage(p);
        c.R.Check("trash", del && !c.A.InTree(c.P2) && c.A.Trash().Any(t => t.Id == c.P2), "a deleted page is not in the trash");
        bool back = c.A.RestoreFromTrash(c.P2);
        c.R.Check("trash", back && c.A.InTree(c.P2) && c.A.FindStroke(c.St3) != null && !c.A.Trash().Any(t => t.Id == c.P2), "restore did not bring the page back whole");
        c.Finish(acked: false);
        return c.R;
    }

    // ================================ the design's tests ================================

    // AT-01: A draws S and syncs, then erases S; B ends without S.
    public static Result AT01_ElementDeletePropagates()
    {
        var c = new Ctx("AT01");
        var s = Id(c, "e1");
        var pg = c.Page(c.A, c.P1);
        var st = c.A.Draw(pg, s, 100, 100); c.A.Save();
        c.W.Quiesce();
        c.A.EraseStroke(pg, st); c.A.Save();
        c.Finish();
        return c.R;
    }

    // AT-01b, legacy variant: an element op sits in the log before the op of its page
    // (compaction keeps the latest op per key in counter order, and a page renamed after
    // its stroke was drawn then sorts after it): a fresh reader drops the element.
    public static Result AT01b_CompactedElementBeforePage()
    {
        var c = new Ctx("AT01b");
        var b = c.Bd;
        b.Online = false;
        var pg = c.A.AddPage(c.A.SecById(c.S1)!, Id(c, "pnew"), "New");
        c.A.Draw(pg, Id(c, "tnew"), 10, 10);
        c.A.Save();
        c.A.RenamePage(pg, "Renamed");
        c.A.Draw(c.Page(c.A, c.P3), Id(c, "filler"), 0, 0, points: 60000);   // pushes the log past the 2 MB compaction threshold
        c.A.Save();
        c.R.Check("compacted", Guard.ReadText(c.A.OplogPath).StartsWith("{\"K\":\"_h\""), "the scenario's log was never compacted, so it tests nothing");
        b.Online = true;
        c.Finish();
        return c.R;
    }
    public static Result AT01b_ElementBeforeItsPage() => AT01b_CompactedElementBeforePage();

    // AT-01c (M01): DeleteBeforeCreate: a parentless tombstone arrives before its page.
    // In legacy sync, an element delete carries Parent = Guid.Empty. When B receives the tombstone before
    // the page is known, Apply drops it; when the page and element arrive later, the element is resurrected.
    public static Result AT01c_ParentlessTombstoneBeforePage()
    {
        var c = new Ctx("AT01c");
        var b = c.Bd;
        b.Online = false;
        var pg = c.A.AddPage(c.A.SecById(c.S1)!, Id(c, "pnew"), "PNew");
        var st = c.A.Draw(pg, Id(c, "s1"), 20, 20);
        c.A.Save();
        c.A.EraseStroke(pg, st);
        c.A.Save();
        var aLog = Guard.P(c.A.OplogPath);
        var lines = Guard.ReadLines(aLog);
        var delOp = Regex.Replace(lines[2], @"""N"":\d+", "\"N\":1");
        var pgOp = Regex.Replace(lines[0], @"""N"":\d+", "\"N\":2");
        var stOp = Regex.Replace(lines[1], @"""N"":\d+", "\"N\":3");
        var reordered = new[] { delOp, pgOp, stOp };
        Guard.WriteLines(aLog, reordered);
        b.Online = true;
        c.Finish();
        return c.R;
    }

    // AT-02: A partially erases S into F1 and F2; B ends with F1 and F2 and without S.
    public static Result AT02a_PartialEraseNoDoubleInk()
    {
        var c = new Ctx("AT02a");
        var pg = c.Page(c.A, c.P1);
        var st = c.A.Draw(pg, Id(c, "s"), 100, 100, points: 6); c.A.Save();
        c.W.Quiesce();
        c.A.PartialErase(pg, st, Id(c, "f1"), Id(c, "f2")); c.A.Save();
        c.Finish();
        c.R.Check("lost", c.Bd.FindStroke(Id(c, "f1")) != null && c.Bd.FindStroke(Id(c, "f2")) != null, "B lacks a fragment");
        return c.R;
    }

    // AT-02, move variant: B concurrently moves S while offline; S stays erased.
    public static Result AT02b_EraseVersusOfflineMove()
    {
        var c = new Ctx("AT02b");
        var pg = c.Page(c.A, c.P1);
        var st = c.A.Draw(pg, Id(c, "s"), 100, 100, points: 6); c.A.Save();
        c.W.Quiesce();
        c.Bd.Online = false;
        c.A.PartialErase(pg, st, Id(c, "f1"), Id(c, "f2")); c.A.Save();
        c.Bd.MoveStroke(c.Page(c.Bd, c.P1), c.Bd.FindStroke(Id(c, "s"))!, 10, 0); c.Bd.Save();
        c.Bd.Online = true;
        c.Finish(acked: false);
        c.R.Check("resurrect", c.A.FindStroke(Id(c, "s")) == null && c.Bd.FindStroke(Id(c, "s")) == null, "the erased stroke is alive on a device");
        return c.R;
    }

    // AT-02, undo variant: A erases S and undoes the erase while B, offline, moves S;
    // every device ends with S alive at B's position.
    public static Result AT02c_EraseUndoVersusOfflineMove()
    {
        var c = new Ctx("AT02c");
        var pg = c.Page(c.A, c.P1);
        var st = c.A.Draw(pg, Id(c, "s"), 100, 100, points: 6); c.A.Save();
        c.W.Quiesce();
        c.Bd.Online = false;
        c.A.EraseStroke(pg, st); c.A.Save();
        c.A.UndoStep(pg); c.A.Save();
        c.Bd.MoveStroke(c.Page(c.Bd, c.P1), c.Bd.FindStroke(Id(c, "s"))!, 10, 0); c.Bd.Save();
        c.Bd.Online = true;
        c.Finish(acked: false);
        var bpos = c.Bd.FindStroke(Id(c, "s"))?.Points[0].X;
        var apos = c.A.FindStroke(Id(c, "s"))?.Points[0].X;
        c.R.Check("lost", apos == 110 && bpos == 110, $"S should be alive at B's position (x=110) on both; A has {apos?.ToString() ?? "none"}, B has {bpos?.ToString() ?? "none"}");
        return c.R;
    }

    // AT-03: A draws and erases 200 strokes over a day; a new device C joins with empty
    // local state and ends equal to A. C's first save changes nothing on A.
    public static Result AT03_FreshDeviceJoin()
    {
        var c = new Ctx("AT03", devices: 1);
        var pg = c.Page(c.A, c.P1);
        var all = new List<PenStroke>();
        for (int i = 0; i < 200; i++)
        {
            all.Add(c.A.Draw(pg, Id(c, "m" + i), 20 + i, 20 + i, points: 4));
            if (i % 20 == 19) c.A.Save();
        }
        for (int i = 0; i < 200; i += 2) { c.A.EraseStroke(pg, all[i]); if (i % 20 == 18) c.A.Save(); }
        c.A.Save();
        c.W.Quiesce();
        var aBefore = Oracle.Project(c.A.Lib);
        var d = c.Join("C");
        d.Merge(); d.DebounceFire();
        d.Save();
        c.Finish();
        c.R.Check("aunchanged", Oracle.Project(c.A.Lib) == aBefore, "C's first save changed A");
        return c.R;
    }

    // AT-04, legacy variant: the audit's single-PC test. Delete deviceid.txt, its .bak and
    // synccursors.json, relaunch, wait for the merge.
    public static Result AT04_ReinstallNoResurrection()
    {
        var c = new Ctx("AT04", devices: 1);
        var pg = c.Page(c.A, c.P1);
        var s1 = c.A.Draw(pg, Id(c, "s1"), 100, 100, points: 6);
        c.A.Draw(pg, Id(c, "s2"), 200, 200);
        c.A.Save();
        c.A.PartialErase(pg, s1, Id(c, "f1"), Id(c, "f2")); c.A.Save();
        c.A.Crash();
        foreach (var n in new[] { "deviceid.txt", "deviceid.txt.bak", "synccursors.json", "synccursors.json.bak" })
            Guard.Delete(Path.Combine(c.A.Dir, n));
        c.A.Boot();
        c.A.Merge(); c.A.DebounceFire();
        c.Finish();
        return c.R;
    }

    // AT-05: A moves P from S1 to S2, B (not yet seeing the move) deletes S1. Both end
    // with P live in S2, and S1 with its remaining pages in the trash.
    public static Result AT05_MoveThenContainerDelete()
    {
        var c = new Ctx("AT05");
        var a = c.A; var b = c.Bd;
        a.MovePage(c.Page(a, c.P1), a.SecById(c.S2)!); a.Save();
        b.DeleteSection(b.SecById(c.S1)!);
        c.Finish(acked: false);
        foreach (var d in new[] { a, b })
        {
            c.R.Check("lost", d.SectionOfPage(c.P1)?.Id == c.S2, $"{d.Name}: page P is not live in S2");
            c.R.Check("trash", d.Trash().Any(t => t.Id == c.S1), $"{d.Name}: S1 is not in the trash");
        }
        return c.R;
    }

    // AT-06a: an unsaved model edit (a stroke moved, the debounce has not fired) survives
    // a merge that lands on the same page.
    public static Result AT06a_UnsavedEditSurvivesMerge()
    {
        var c = new Ctx("AT06a");
        var a = c.A; var b = c.Bd;
        a.CurPage = c.Page(a, c.P1);
        a.MoveStroke(a.CurPage, a.FindStroke(c.St1)!, 25, 0);          // unsaved
        b.AddShape(c.Page(b, c.P1), Id(c, "hb"), 9, 9); b.Save();
        c.Deliver(b, a);
        a.Merge();                                                      // lands mid-edit
        a.DebounceFire();                                               // the debounce fires now
        c.Finish(acked: false);
        c.R.Check("lost", b.FindStroke(c.St1)!.Points[0].X == 35, $"B never got A's move of the stroke (B has x={b.FindStroke(c.St1)!.Points[0].X})");
        return c.R;
    }

    // AT-06b, legacy variant (checks only A's text): A types in a box, unsaved; B edits
    // something else on the page; A's merge lands; A saves. A's text reaches B.
    public static Result AT06b_TypedTextSurvivesMerge()
    {
        var c = new Ctx("AT06b");
        var a = c.A; var b = c.Bd;
        a.CurPage = c.Page(a, c.P1);
        a.TypeText(c.Tx1, "A text");
        b.AddShape(c.Page(b, c.P1), Id(c, "hb"), 9, 9); b.Save();
        c.Deliver(b, a);
        a.Merge(); a.DebounceFire();
        c.Finish(acked: false);
        c.R.Check("lost", b.FindText(c.Tx1)!.Rtf == "A text", $"B's text box reads '{b.FindText(c.Tx1)!.Rtf}'");
        return c.R;
    }

    // AT-06c: the same, but B ALSO typed into the box. The design wants both texts to
    // survive; today the flush after the merge writes A's box over B's text (D7).
    public static Result AT06c_RemoteTextNotOverwritten()
    {
        var c = new Ctx("AT06c");
        var a = c.A; var b = c.Bd;
        a.CurPage = c.Page(a, c.P1);
        b.TypeText(c.Tx1, "B text"); b.Save();
        a.TypeText(c.Tx1, "A text");
        c.Deliver(b, a);
        a.Merge(); a.DebounceFire();
        c.Finish(acked: false);
        bool anywhere = c.W.Devices.Any(d => d.Pages.SelectMany(p => p.Texts).Any(t => t.Rtf == "B text"));
        c.R.Check("remotetext", anywhere, "B's text is gone from every device");
        return c.R;
    }

    // AT-07: both devices edit the same element while offline; all devices agree.
    private static Result Concurrent(string id, Action<Ctx> editA, Action<Ctx> editB)
    {
        var c = new Ctx(id);
        c.A.Online = false; c.Bd.Online = false;
        editA(c); c.A.Save();
        editB(c); c.Bd.Save();
        c.A.Online = true; c.Bd.Online = true;
        c.Finish(acked: false);
        return c.R;
    }

    public static Result AT07a_ConcurrentStrokeMoves() => Concurrent("AT07a",
        c => c.A.MoveStroke(c.Page(c.A, c.P1), c.A.FindStroke(c.St1)!, 10, 0),
        c => c.Bd.MoveStroke(c.Page(c.Bd, c.P1), c.Bd.FindStroke(c.St1)!, 20, 0));

    public static Result AT07b_ConcurrentShapeRecolours() => Concurrent("AT07b",
        c => c.A.RecolourShape(c.A.FindShape(c.Sh1)!, "#FF0000"),
        c => c.Bd.RecolourShape(c.Bd.FindShape(c.Sh1)!, "#0000FF"));

    public static Result AT07c_ConcurrentTextBodies() => Concurrent("AT07c",
        c => c.A.TypeText(c.Tx1, "A text"),
        c => c.Bd.TypeText(c.Tx1, "B text"));

    public static Result AT07d_ConcurrentPageRenames() => Concurrent("AT07d",
        c => c.A.RenamePage(c.Page(c.A, c.P1), "PA"),
        c => c.Bd.RenamePage(c.Page(c.Bd, c.P1), "PB"));

    // AT-08, legacy crash points. The build has no journal; its write path is: append ops
    // to oplog.<id>.jsonl (not flushed), write synccursors.json, then write library.json.
    public static Result AT08_CP1_CrashBeforeSave()
    {
        var c = new Ctx("AT08cp1");
        var e = Id(c, "e1");
        c.A.Draw(c.Page(c.A, c.P1), e, 5, 5);               // never saved
        c.A.Crash(); c.A.Boot();
        c.Finish();
        c.R.Check("phantom", c.W.Devices.All(d => d.FindStroke(e) == null), "an unacknowledged edit appeared");
        return c.R;
    }

    // CP2: the ops were appended and the process died before library.json was replaced.
    public static Result AT08_CP2_CrashAfterAppendBeforeLibrary()
    {
        var c = new Ctx("AT08cp2");
        var e = Id(c, "e1");
        var lib0 = Guard.Read(c.A.LibraryPath);
        var bak = c.A.LibraryPath + ".bak";
        var bak0 = Guard.Exists(bak) ? Guard.Read(bak) : null;
        c.A.Draw(c.Page(c.A, c.P1), e, 5, 5);
        c.A.Save();
        Guard.Write(c.A.LibraryPath, lib0);
        if (bak0 != null) Guard.Write(bak, bak0); else Guard.Delete(bak);
        c.A.Crash(); c.A.Boot();
        c.Finish(acked: false);
        return c.R;
    }

    // CP3: library.json is durable, the unflushed append is torn or zero-filled by a power cut.
    private static Result PowerLoss(string id, bool zero)
    {
        var c = new Ctx(id);
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e0"), 5, 5); c.A.Save();
        c.W.Quiesce();
        long l0 = new FileInfo(c.A.OplogPath).Length;
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e1"), 50, 50); c.A.Save();
        long l1 = new FileInfo(c.A.OplogPath).Length;
        Tear(c.A.OplogPath, l0, l1, zero);
        c.A.Crash(); c.A.Boot();
        c.Finish();
        return c.R;
    }

    /// <summary>A power cut over the append that took the file from l0 to l1 bytes:
    /// only half of it reached the disk (torn), or the length did and the data did not (zeros).</summary>
    public static void Tear(string path, long l0, long l1, bool zero)
    {
        var p = Guard.P(path);
        if (zero)
        {
            var b = Guard.Read(p);
            for (long i = l0; i < l1; i++) b[i] = 0;
            Guard.Write(p, b);
        }
        else
        {
            using var fs = new FileStream(p, FileMode.Open, FileAccess.Write, FileShare.None);
            fs.SetLength(l0 + (l1 - l0) / 2);
        }
    }

    public static Result AT08_CP3a_PowerLossTorn() => PowerLoss("AT08cp3a", zero: false);
    public static Result AT08_CP3b_PowerLossZeroFilled() => PowerLoss("AT08cp3b", zero: true);

    // CP4: the append landed and the process died before synccursors.json: the counter is reused.
    public static Result AT08_CP4_CrashBeforeCursorWrite()
    {
        var c = new Ctx("AT08cp4");
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "a1"), 5, 5); c.A.Save();
        c.W.Quiesce();
        var cur0 = Guard.Read(c.A.CursorsPath);
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "a2"), 50, 50); c.A.Save();
        c.Deliver(c.A, c.Bd); c.Bd.Merge(); c.Bd.DebounceFire();
        Guard.Write(c.A.CursorsPath, cur0);
        Guard.Delete(c.A.CursorsPath + ".bak");
        c.A.Crash(); c.A.Boot();
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "a3"), 90, 90); c.A.Save();
        c.Finish();
        return c.R;
    }

    // CP5: a clean save, then the process dies.
    public static Result AT08_CP5_CrashAfterCleanSave()
    {
        var c = new Ctx("AT08cp5");
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e1"), 5, 5); c.A.Save();
        c.A.Crash(); c.A.Boot();
        c.Finish();
        return c.R;
    }

    // AT-09: a device dies mid-append. Peers read the torn file, the device restarts and
    // keeps working, and a new device joins. Nothing acknowledged is lost, nothing
    // unacknowledged appears.
    public static Result AT09_TornTail()
    {
        var c = new Ctx("AT09");
        var pg = c.Page(c.A, c.P1);
        c.A.Draw(pg, Id(c, "e0"), 5, 5); c.A.Save();
        c.W.Quiesce();
        long l0 = new FileInfo(Guard.P(c.A.OplogPath)).Length;
        c.A.Draw(pg, Id(c, "e1"), 50, 50); c.A.Save();
        long l1 = new FileInfo(Guard.P(c.A.OplogPath)).Length;
        Tear(c.A.OplogPath, l0, l1, zero: false);
        c.Deliver(c.A, c.Bd); c.Bd.Merge();                   // a peer reads the torn file
        c.A.Crash(); c.A.Boot();
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e2"), 90, 90); c.A.Save();
        c.Join("C");
        c.Finish();
        var drawn = new HashSet<Guid> { Id(c, "e0"), Id(c, "e1"), Id(c, "e2") };
        var known = new HashSet<Guid> { c.St1, c.St2, c.St3, c.St4, c.St5 };
        bool phantom = c.W.Devices.Any(d => d.Pages.SelectMany(p => p.Strokes).Any(s => !drawn.Contains(s.Id) && !known.Contains(s.Id)));
        c.R.Check("phantom", !phantom, "a stroke nobody drew appeared");
        return c.R;
    }

    // AT-10: a sync client's conflict copy of A's own log lands at A under each profile's
    // naming. A had erased S; S must stay erased on A.
    private static Result ConflictCopy(string id, CloudProfile profile)
    {
        var c = new Ctx(id, profile: profile);
        var pg = c.Page(c.A, c.P1);
        var e = Id(c, "e1");
        var st = c.A.Draw(pg, e, 100, 100); c.A.Save();
        c.A.EraseStroke(pg, st); c.A.Save();
        c.W.Quiesce();
        var name = c.W.Cloud.AddConflictCopy($"oplog.{c.A.DeviceId}.jsonl", Guard.Read(c.A.OplogPath), "PC-X");
        c.R.Note("conflict copy: " + name);
        c.Finish(acked: false);
        c.R.Check("resurrect", c.A.FindStroke(e) == null, "A's own erased stroke came back on A through the copy of its log");
        return c.R;
    }

    public static Result AT10a_ConflictCopyOneDrive() => ConflictCopy("AT10a", CloudProfile.OneDrive);
    public static Result AT10b_ConflictCopyDropbox() => ConflictCopy("AT10b", CloudProfile.Dropbox);
    public static Result AT10c_ConflictCopySyncthing() => ConflictCopy("AT10c", CloudProfile.Syncthing);
    public static Result AT10d_ConflictCopyGoogleDrive() => ConflictCopy("AT10d", CloudProfile.GoogleDrive);

    // AT-11, legacy variant: a peer deletes the page open here; A must switch away at once
    // and no edit may go to a detached page.
    public static Result AT11_PeerTrashesOpenPage()
    {
        var c = new Ctx("AT11");
        var a = c.A; var b = c.Bd;
        a.CurPage = c.Page(a, c.P2);
        b.DeletePage(c.Page(b, c.P2));
        c.Deliver(b, a);
        a.Merge();
        var e = Id(c, "e1");
        a.Draw(a.CurPage, e, 10, 10);                         // the user keeps drawing on the open page
        a.Save();
        c.Finish(acked: false);
        bool kept = a.FindStroke(e) != null || b.Trash().Any(t => t.Id == c.P2) && c.W.Devices.Any(d => d.TrashEntryFor(c.P2)?.Page?.Strokes.Any(s => s.Id == e) == true);
        c.R.Check("lost", kept, "the stroke drawn after the peer's delete is saved nowhere");
        return c.R;
    }

    // AT-12, legacy variant: A draws three strokes, a merge from B touches the page, A
    // undoes three times. Exactly A's three strokes go.
    public static Result AT12_UndoSurvivesMerge()
    {
        var c = new Ctx("AT12");
        var a = c.A; var b = c.Bd;
        var pg = c.Page(a, c.P1);
        a.CurPage = pg;
        var ids = new[] { Id(c, "u1"), Id(c, "u2"), Id(c, "u3") };
        for (int i = 0; i < 3; i++) a.Draw(pg, ids[i], 10 + 30 * i, 10);
        a.Save();
        b.AddShape(c.Page(b, c.P1), Id(c, "hb"), 9, 9); b.Save();
        c.Deliver(b, a);
        a.Merge();
        for (int i = 0; i < 3; i++) a.UndoStep(pg);
        c.Finish(acked: false);
        c.R.Check("undo", ids.All(i => a.FindStroke(i) == null) && a.FindShape(Id(c, "hb")) != null,
            $"after three undos A still has {ids.Count(i => a.FindStroke(i) != null)} of its three strokes");
        return c.R;
    }

    // AT-19, legacy variant: the device keeps its id and loses synccursors.json, so its
    // per-device counter starts again from zero and peers skip what it writes (D1).
    public static Result AT19_LostCursorFile()
    {
        var c = new Ctx("AT19");
        var pg = c.Page(c.A, c.P1);
        c.A.Draw(pg, Id(c, "a1"), 5, 5); c.A.Save();
        c.A.Draw(pg, Id(c, "a2"), 50, 50); c.A.Save();
        c.W.Quiesce();
        c.A.Crash();
        Guard.Delete(c.A.CursorsPath); Guard.Delete(c.A.CursorsPath + ".bak");
        c.A.Boot();
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "a3"), 90, 90); c.A.Save();
        c.Finish();
        return c.R;
    }

    // AT-20a: a garbled middle region: every complete line is still read.
    public static Result AT20a_GarbledMiddle()
    {
        var c = new Ctx("AT20a");
        var pg = c.Page(c.A, c.P1);
        for (int i = 1; i <= 3; i++) { c.A.Draw(pg, Id(c, "e" + i), 10 * i, 10); c.A.Save(); }
        var lines = Guard.ReadLines(c.A.OplogPath);
        lines[1] = new string('x', lines[1].Length);
        Guard.WriteText(c.A.OplogPath, string.Join("\r\n", lines) + "\r\n");
        c.Deliver(c.A, c.Bd);
        c.Bd.Merge();
        c.R.Check("readable", c.Bd.FindStroke(Id(c, "e1")) != null && c.Bd.FindStroke(Id(c, "e3")) != null, "a complete line next to a garbled one was not read");
        c.R.Check("phantom", c.Bd.FindStroke(Id(c, "e2")) == null, "the garbled line produced an element");
        return c.R;
    }

    // AT-20b: a sealed log is rolled back to a shorter version and then grows again; the
    // reader must still read every complete line and never wait.
    public static Result AT20b_ShrunkenLog()
    {
        var c = new Ctx("AT20b");
        var pg = c.Page(c.A, c.P1);
        for (int i = 1; i <= 6; i++) { c.A.Draw(pg, Id(c, "e" + i), 10 * i, 10); c.A.Save(); }
        c.W.Quiesce();
        var lines = Guard.ReadLines(c.A.OplogPath);
        Guard.WriteText(c.A.OplogPath, string.Join("\r\n", lines.Take(3)) + "\r\n");   // the client delivers an older version
        for (int i = 7; i <= 8; i++) { c.A.Draw(pg, Id(c, "e" + i), 10 * i, 10); c.A.Save(); }
        c.Finish();
        return c.R;
    }

    // AT-20c: a sharing violation while the peer reads: skipped, and read on the next pass.
    public static Result AT20c_SharingViolation()
    {
        var c = new Ctx("AT20c");
        c.A.Draw(c.Page(c.A, c.P1), Id(c, "e1"), 10, 10); c.A.Save();
        c.Deliver(c.A, c.Bd);
        var copy = Path.Combine(c.Bd.Dir, Path.GetFileName(c.A.OplogPath));
        using (var held = new FileStream(Guard.P(copy), FileMode.Open, FileAccess.Read, FileShare.None))
            c.Bd.Merge();
        c.R.Check("readable", c.Bd.FindStroke(Id(c, "e1")) == null, "the scenario's file was not held");
        c.Bd.Merge();
        c.R.Check("readable", c.Bd.FindStroke(Id(c, "e1")) != null, "the retry after the violation did not read the log");
        return c.R;
    }

    // AT-24, legacy variant: the log append fails for a while (the file is held); nothing may
    // commit, and once it works again everything is there exactly once.
    public static Result AT24_AppendFails()
    {
        var c = new Ctx("AT24");
        var pg = c.Page(c.A, c.P1);
        c.A.Draw(pg, Id(c, "e0"), 5, 5); c.A.Save();
        var path = c.A.OplogPath;
        using (c.A.Hold(path))
            for (int i = 1; i <= 3; i++) { c.A.Draw(pg, Id(c, "e" + i), 10 * i, 10); c.A.Save(); }
        c.A.Draw(pg, Id(c, "e4"), 60, 60); c.A.Save();
        c.Finish();
        return c.R;
    }

    // ============== defects the design lists that no single AT pins on its own ==============

    // trash: every container deleted on any device is in the trash on every device
    // (audit finding 16: the bin is cached per session and rewritten whole).
    public static Result ATX_TrashAcrossDevices()
    {
        var c = new Ctx("ATXtrash");
        var a = c.A; var b = c.Bd;
        b.DeletePage(c.Page(b, c.P1));
        c.Deliver(b, a);
        a.Merge();
        a.DeletePage(c.Page(a, c.P2));
        c.Finish(acked: false);
        foreach (var d in new[] { a, b })
            foreach (var p in new[] { c.P1, c.P2 })
                c.R.Check("trash", d.Trash().Any(t => t.Id == p) || d.InTree(p), $"{d.Name}'s trash lacks page {(p == c.P1 ? "P1" : "P2")}");
        return c.R;
    }

    // D3: PageMetaJson is a hand-picked subset; Paper never travels.
    public static Result ATX_PageFieldsSync()
    {
        var c = new Ctx("ATXd3");
        c.Page(c.A, c.P1).Paper = "grain"; c.A.SavePending = true;
        c.A.Save();
        c.Finish(acked: false);
        c.R.Check("d3paper", c.Bd.PageById(c.P1)!.Paper == "grain", "B's page has no paper texture");
        return c.R;
    }

    // problem 3: a page move emits no op.
    public static Result ATX_PageMoveSyncs()
    {
        var c = new Ctx("ATXmove");
        c.A.MovePage(c.Page(c.A, c.P1), c.A.SecById(c.S2)!); c.A.Save();
        c.Finish(acked: false);
        c.R.Check("move", c.Bd.SectionOfPage(c.P1)?.Id == c.S2, "B's page did not move");
        return c.R;
    }
}
