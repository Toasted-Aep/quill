// CONCEPTS-REF 78: the small fixes, on the shipping sources. Everything runs on made-up
// notes in a folder this makes under %TEMP% and removes; QUILL_DATA_FOLDER points there
// before LibraryStore is touched, and the run stops if the store resolves anywhere else.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Quill.Models;
using Quill.Services;
using QuillProof;

namespace SmallFixesProof;

internal static class Program
{
    static int _pass, _fail;
    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "   -- " + detail : "")}");
    }
    static void Part(string name, Action body)
    {
        Console.WriteLine("=== " + name);
        try { body(); }
        catch (Exception ex) { Check("'" + name + "' ran to its end", false, ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()); }
    }

    // ---- the store, restarted at will -----------------------------------------------
    static string _root = "";
    const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;
    static void Set(string field, object? v) => (typeof(LibraryStore).GetField(field, NS) ?? throw new Exception("no field " + field)).SetValue(null, v);

    /// <summary>A new process, as far as LibraryStore can tell, on this folder.</summary>
    static void Restart(string dir)
    {
        LibraryStore.Flush();
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", dir);
        LibraryStore.ResetPendingLoad();
        Set("_savingEnabled", false);
        Set("_declinedParked", null);
        Set("_parkedThisSession", false);
        Set("_writeError", null);
        Set("_serializeError", null);
        Set("_lastOwnWriteUtc", DateTime.MinValue);
        Set("_lastConflictCopyUtc", DateTime.MinValue);
        if (typeof(LibraryStore).GetField("_lastConflict", NS) != null) Set("_lastConflict", null);   // since 78.8
        typeof(LibraryStore).GetProperty("ConflictWarning")!.GetSetMethod(true)!.Invoke(null, new object?[] { null });
        if (!LibraryStore.FilePath.StartsWith(_root, StringComparison.OrdinalIgnoreCase) || !LibraryStore.IsIsolated)
        {
            Console.Error.WriteLine("ABORT: LibraryStore resolves to " + LibraryStore.FilePath);
            Environment.Exit(2);
        }
    }
    static Library Open(string dir)
    {
        Restart(dir);
        var lib = LibraryStore.Load();
        if (!LibraryStore.LoadFailed) { LibraryStore.ApplySettings(lib); LibraryStore.EnableSaving(); }
        return lib;
    }
    static void SaveAndWait(Library lib) { LibraryStore.Save(lib); LibraryStore.Flush(); }
    static string Case(string name) { var d = Path.Combine(_root, name); Directory.CreateDirectory(d); return d; }
    static Library Made(string marker)
    {
        var lib = new Library();
        var nb = new Notebook { Name = marker };
        var sec = new Section { Name = "Section" };
        for (int p = 0; p < 3; p++)
        {
            var page = new NotePage { Name = "Page " + p };
            page.Texts.Add(new TextElement { X = 10, Y = 10, Width = 200, Rtf = @"{\rtf1\ansi made up \u305?\par}" });
            var s = new PenStroke { Color = "#141413", Size = 2 };
            for (int i = 0; i < 20; i++) s.Points.Add(new StrokePoint(i, i * 2 + p, 0.5f));
            page.Strokes.Add(s);
            sec.Pages.Add(page);
        }
        nb.Sections.Add(sec);
        lib.Notebooks.Add(nb);
        return lib;
    }
    static string Marker(Library lib) => lib.Notebooks.Count == 0 ? "(none)" : lib.Notebooks[0].Name;
    static string Sha(string p) => File.Exists(p) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))[..16] : "(no file)";
    static string[] Conflicts(string dir) => Directory.GetFiles(dir, "library.conflict-*.json");
    static string LibPath(string dir) => Path.Combine(dir, "library.json");
    static void ReadBack(string path, out string marker) => marker = Marker(JsonSerializer.Deserialize<Library>(File.ReadAllText(path))!);

    // ---- 1. nothing new, nothing written ----------------------------------------------
    static void Unchanged()
    {
        var d = Case("unchanged");
        Restart(d); LibraryStore.EnableSaving();
        SaveAndWait(Made("ONE"));
        string h0 = Sha(LibPath(d));
        var lib = Open(d);
        SaveAndWait(lib);                    // the first save after opening may write what opening settles
        string h1 = Sha(LibPath(d));
        Check("[1] a library nobody changed saves the same bytes", h0 == h1, h0 + " " + h1);

        lib = Open(d);
        var t0 = File.GetLastWriteTimeUtc(LibPath(d));
        Thread.Sleep(40);
        SaveAndWait(lib);
        Check("[1] opened, nothing changed, closed: library.json is not written again", File.GetLastWriteTimeUtc(LibPath(d)) == t0);

        // the other machine's file arrives while this window sits open and unchanged
        var other = Made("THEIRS");
        File.WriteAllText(LibPath(d), JsonSerializer.Serialize(other));
        File.SetLastWriteTimeUtc(LibPath(d), DateTime.UtcNow.AddMinutes(1));
        string theirs = Sha(LibPath(d));
        SaveAndWait(lib);
        Check("[1] ...and a version another machine put there meanwhile stays", Sha(LibPath(d)) == theirs);

        // an edit still lands, and the other version is kept aside
        lib.Notebooks[0].Name = "ONE EDITED";
        SaveAndWait(lib);
        ReadBack(LibPath(d), out var now);
        var kept = Conflicts(d);
        Check("[1] an edit after that is written, and their version is kept beside it",
              now == "ONE EDITED" && kept.Length == 1 && Sha(kept[0]) == theirs, now + ", " + kept.Length + " kept");

        // back to the earlier content: that is a change too
        lib.Notebooks[0].Name = "TWO"; SaveAndWait(lib);
        lib.Notebooks[0].Name = "ONE EDITED"; SaveAndWait(lib);
        ReadBack(LibPath(d), out now);
        Check("[1] an edit taken back is written as well", now == "ONE EDITED", now);

        lib = Open(d);
        lib.Notebooks[0].Name = "TWO"; SaveAndWait(lib);
        lib.Notebooks[0].Name = "ONE EDITED"; SaveAndWait(lib);
        ReadBack(LibPath(d), out now);
        Check("[1] ...also when it is back to exactly what was opened", now == "ONE EDITED", now);

        File.Delete(LibPath(d));
        SaveAndWait(lib);
        Check("[1] a library.json that has gone is written again, unchanged or not", File.Exists(LibPath(d)));

        // a save that could not land is never "already there"
        lib.Notebooks[0].Name = "THREE";
        using (new FileStream(LibPath(d), FileMode.Open, FileAccess.Read, FileShare.None)) SaveAndWait(lib);
        bool parked = File.Exists(LibraryStore.PendingPath) && LibraryStore.WriteError != null;
        SaveAndWait(lib);
        ReadBack(LibPath(d), out now);
        Check("[1] a save that was blocked is tried again by the next one", parked && now == "THREE" && LibraryStore.WriteError == null, $"parked {parked}, {now}");
        lib.Notebooks[0].Name = "FOUR";
        using (new FileStream(LibPath(d), FileMode.Open, FileAccess.Read, FileShare.None)) SaveAndWait(lib);
        lib.Notebooks[0].Name = "THREE"; SaveAndWait(lib);
        Check("[1] ...and so is one that takes the blocked edit back, so the warning goes", LibraryStore.WriteError == null, LibraryStore.WriteError ?? "");
    }

    // ---- 2. somebody else's version, whatever its date -----------------------------------
    static void Foreign()
    {
        var d = Case("foreign");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        var lib = Open(d); SaveAndWait(lib);
        File.WriteAllText(LibPath(d), JsonSerializer.Serialize(Made("THEIRS, OLDER DATE")));
        File.SetLastWriteTimeUtc(LibPath(d), DateTime.UtcNow.AddHours(-3));   // a sync client keeps the other machine's date
        string theirs = Sha(LibPath(d));
        lib.Notebooks[0].Name = "MINE EDITED"; SaveAndWait(lib);
        var kept = Conflicts(d);
        Check("[2] their version with an OLDER date is kept before mine is written", kept.Length == 1 && Sha(kept[0]) == theirs && LibraryStore.ConflictWarning != null, kept.Length + " kept");

        d = Case("foreign-same-size");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        lib = Open(d); SaveAndWait(lib);
        var b = File.ReadAllBytes(LibPath(d)); int at = b.AsSpan().IndexOf("MINE"u8);
        "ELSE"u8.CopyTo(b.AsSpan(at)); File.WriteAllBytes(LibPath(d), b);
        File.SetLastWriteTimeUtc(LibPath(d), DateTime.UtcNow.AddHours(-3));
        theirs = Sha(LibPath(d));
        lib.Notebooks[0].Name = "MINE EDITED"; SaveAndWait(lib);
        kept = Conflicts(d);
        Check("[2] ...and so is one of the same size", at > 0 && kept.Length == 1 && Sha(kept[0]) == theirs, kept.Length + " kept");

        d = Case("foreign-late");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        lib = Open(d); SaveAndWait(lib);
        // Their file lands while mine is being written: library.json.tmp is the sign that the
        // write has started, and library.json is held so that the swap has to wait for it.
        lib.Notebooks[0].Name = "MINE EDITED";
        var hold = new FileStream(LibPath(d), FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        LibraryStore.Save(lib);
        for (int i = 0; i < 400 && !File.Exists(LibPath(d) + ".tmp"); i++) Thread.Sleep(5);
        bool started = File.Exists(LibPath(d) + ".tmp");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Made("THEIRS, JUST IN TIME"));
        hold.SetLength(0); hold.Write(bytes); hold.Flush(true); hold.Dispose();
        theirs = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        LibraryStore.Flush();
        kept = Conflicts(d);
        ReadBack(LibPath(d), out var now);
        Check("[2] their version that lands while mine is being written is kept too",
              started && now == "MINE EDITED" && kept.Length == 1 && Sha(kept[0]) == theirs, $"started {started}, now {now}, {kept.Length} kept");

        // My window saved an edit, somebody else's version without it takes its place, and my
        // window closes with nothing newer. The edit is in no other file they can see.
        d = Case("foreign-after-mine");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        lib = Open(d); lib.Notebooks[0].Name = "MINE EDITED"; SaveAndWait(lib);
        File.WriteAllText(LibPath(d), JsonSerializer.Serialize(Made("THEIRS, WITHOUT MY EDIT")));
        theirs = Sha(LibPath(d));
        SaveAndWait(lib);
        kept = Conflicts(d); ReadBack(LibPath(d), out now);
        Check("[2] theirs over an edit this window saved: closing with nothing newer still brings the edit back, and keeps theirs",
              now == "MINE EDITED" && kept.Length == 1 && Sha(kept[0]) == theirs && LibraryStore.ConflictWarning != null, $"now {now}, {kept.Length} kept");

        // ...and theirs changes again at once. Only one copy is made in five minutes, so mine
        // goes beside it; the first save after that puts mine back and keeps theirs.
        File.WriteAllText(LibPath(d), JsonSerializer.Serialize(Made("THEIRS, A MINUTE LATER")));
        string second = Sha(LibPath(d));
        SaveAndWait(lib);
        string beside = "(none)"; if (File.Exists(LibraryStore.PendingPath)) ReadBack(LibraryStore.PendingPath, out beside);
        Check("[2] ...their next version straight after is not written over either: mine is parked beside it, with a warning",
              Sha(LibPath(d)) == second && beside == "MINE EDITED" && LibraryStore.WriteError != null && Conflicts(d).Length == 1, "beside it: " + beside);
        Set("_lastConflictCopyUtc", DateTime.UtcNow.AddMinutes(-6));
        Thread.Sleep(1100);   // the copies are named by the second
        SaveAndWait(lib);
        kept = Conflicts(d); ReadBack(LibPath(d), out now);
        Check("[2] ...and five minutes on, mine is in and both of theirs are kept",
              now == "MINE EDITED" && kept.Select(Sha).ToHashSet().SetEquals(new[] { theirs, second }) && LibraryStore.WriteError == null && !File.Exists(LibraryStore.PendingPath), $"now {now}, {kept.Length} kept");

        foreach (bool wrote in new[] { false, true })
        {
            d = Case("foreign-cut-" + wrote);
            Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
            lib = Open(d);
            if (wrote) { lib.Notebooks[0].Name = "MINE EDITED"; SaveAndWait(lib); }
            var full = File.ReadAllBytes(LibPath(d));
            File.WriteAllBytes(LibPath(d), full[..(full.Length / 2)]);
            string cut = Sha(LibPath(d));
            SaveAndWait(lib);
            kept = Conflicts(d);
            Check($"[2] a library.json that something cut short is made whole at close ({(wrote ? "after a save" : "only read")})",
                  File.ReadAllBytes(LibPath(d)).AsSpan().SequenceEqual(full) && kept.Length == 1 && Sha(kept[0]) == cut, kept.Length + " kept");
        }

        // blocked at the swap: four tries, one copy of theirs, mine is parked
        d = Case("foreign-blocked");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        lib = Open(d);
        File.WriteAllText(LibPath(d), JsonSerializer.Serialize(Made("THEIRS, HELD OPEN")));
        theirs = Sha(LibPath(d));
        lib.Notebooks[0].Name = "MINE EDITED";
        using (new FileStream(LibPath(d), FileMode.Open, FileAccess.Read, FileShare.Read)) SaveAndWait(lib);
        kept = Conflicts(d);
        Check("[2] theirs, held open: one copy of it for all the tries, and mine is parked", kept.Length == 1 && Sha(kept[0]) == theirs && Sha(LibPath(d)) == theirs && LibraryStore.WriteError != null && File.Exists(LibraryStore.PendingPath), kept.Length + " kept");

        // held open only for a moment: the next try goes through on the copy already made
        d = Case("foreign-moment");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        lib = Open(d);
        File.WriteAllText(LibPath(d), JsonSerializer.Serialize(Made("THEIRS, HELD A MOMENT")));
        theirs = Sha(LibPath(d));
        lib.Notebooks[0].Name = "MINE EDITED";
        using (new FileStream(LibPath(d), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            LibraryStore.Save(lib);
            for (int i = 0; i < 400 && Conflicts(d).Length == 0; i++) Thread.Sleep(5);
            Thread.Sleep(60);
        }
        LibraryStore.Flush();
        kept = Conflicts(d); ReadBack(LibPath(d), out now);
        Check("[2] theirs, held open for a moment: mine goes in on the next try, with one copy of theirs", now == "MINE EDITED" && kept.Length == 1 && Sha(kept[0]) == theirs && LibraryStore.WriteError == null, $"now {now}, {kept.Length} kept");

        // theirs cannot be kept aside (every name it could take is a folder): it is not written over
        d = Case("foreign-no-copy");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        lib = Open(d);
        File.WriteAllText(LibPath(d), JsonSerializer.Serialize(Made("THEIRS, NO ROOM FOR A COPY")));
        theirs = Sha(LibPath(d));
        for (int s = -1; s < 30; s++) Directory.CreateDirectory(Path.Combine(d, $"library.conflict-{DateTime.Now.AddSeconds(s):yyyyMMdd-HHmmss}.json"));
        lib.Notebooks[0].Name = "MINE EDITED"; SaveAndWait(lib);
        string parkedAs = "(none)"; if (File.Exists(LibraryStore.PendingPath)) ReadBack(LibraryStore.PendingPath, out parkedAs);
        Check("[2] theirs, when no copy of it can be made, stays where it is and mine goes beside it", Sha(LibPath(d)) == theirs && parkedAs == "MINE EDITED" && LibraryStore.WriteError != null, parkedAs);

        d = Case("foreign-touch");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("MINE"));
        lib = Open(d); SaveAndWait(lib);
        File.SetLastWriteTimeUtc(LibPath(d), DateTime.UtcNow.AddMinutes(5));
        lib.Notebooks[0].Name = "MINE EDITED"; SaveAndWait(lib);
        Check("[2] a new date on the same bytes is nobody's version: no copy, no warning", Conflicts(d).Length == 0 && LibraryStore.ConflictWarning == null);
    }

    // ---- 3. a save stopped just before its last step -------------------------------------
    static void Interrupted()
    {
        void Put(string dir, string name, string marker, DateTime utc)
        { File.WriteAllText(Path.Combine(dir, name), JsonSerializer.Serialize(Made(marker))); File.SetLastWriteTimeUtc(Path.Combine(dir, name), utc); }
        var now = DateTime.UtcNow;

        var d = Case("interrupted");
        Put(d, "library.json", "BEFORE", now.AddMinutes(-10));
        Put(d, "library.json.tmp", "LAST WORK", now.AddMinutes(-9));
        string h = Sha(LibPath(d)), ht = Sha(LibPath(d) + ".tmp");
        Open(d);
        Check("[3] a finished save that was never swapped in stops the load and is offered",
              LibraryStore.LoadIssue == LibraryStore.LoadIssueKind.ParkedCopyNewer && LibraryStore.ParkedCopyHasLibrary && !LibraryStore.ParkedCopyUnreadable, LibraryStore.LoadIssue.ToString());
        Check("[3] ...both files are there, byte for byte", Sha(LibPath(d)) == h && Sha(LibraryStore.PendingPath) == ht);
        bool adopted = File.Exists(LibraryStore.PendingPath) && LibraryStore.AdoptParkedCopy(out _);
        LibraryStore.ResetPendingLoad();
        Check("[3] ...and taking it opens the last work", adopted && Marker(LibraryStore.Load()) == "LAST WORK");

        d = Case("interrupted-seen");
        Put(d, "library.json", "BEFORE", now.AddMinutes(-10));
        Put(d, "library.json.tmp", "LAST WORK", now.AddMinutes(-9));
        ht = Sha(LibPath(d) + ".tmp");
        Open(d); LibraryStore.KeepLibraryOverParkedCopy(); LibraryStore.ResetPendingLoad();
        var lib = LibraryStore.Load(); LibraryStore.EnableSaving();
        lib.Notebooks[0].Name = "WENT ON"; SaveAndWait(lib);
        Check("[3] keeping library.json instead leaves the other copy untouched through later saves", Marker(lib) == "WENT ON" && Sha(LibraryStore.PendingPath) == ht);

        d = Case("interrupted-cut");
        Put(d, "library.json", "BEFORE", now.AddMinutes(-10));
        var whole = File.ReadAllBytes(LibPath(d));
        File.WriteAllBytes(LibPath(d) + ".tmp", whole[..(whole.Length / 2)]);
        lib = Open(d);
        Check("[3] one that was cut short does not stop the load", !LibraryStore.LoadFailed && Marker(lib) == "BEFORE" && !File.Exists(LibraryStore.PendingPath));
        lib.Notebooks[0].Name = "NEXT"; SaveAndWait(lib);
        Check("[3] ...and the next save uses its name up, so it does not stay", !File.Exists(LibPath(d) + ".tmp"));

        d = Case("interrupted-older");
        Put(d, "library.json", "RESTORED BY HAND", now.AddMinutes(-5));
        Put(d, "library.json.tmp", "EARLIER WORK", now.AddMinutes(-9));
        ht = Sha(LibPath(d) + ".tmp");
        lib = Open(d); lib.Notebooks[0].Name = "NEXT"; SaveAndWait(lib);
        Check("[3] an older one asks nothing but is not written over either", !LibraryStore.LoadFailed && Sha(LibraryStore.PendingPath) == ht, Sha(LibraryStore.PendingPath) + " " + ht);

        d = Case("interrupted-same");
        Put(d, "library.json", "SAME", now.AddMinutes(-10));
        File.Copy(LibPath(d), LibPath(d) + ".tmp"); File.SetLastWriteTimeUtc(LibPath(d) + ".tmp", now);
        Open(d);
        Check("[3] one that holds what library.json holds is not worth a question", !LibraryStore.LoadFailed);

        d = Case("interrupted-busy");
        Put(d, "library.json", "BEFORE", now.AddMinutes(-10));
        Put(d, "library.json.tmp", "BEING WRITTEN", now);
        Put(d, "library.pending.json", "PARKED EARLIER", now.AddMinutes(-20));
        ht = Sha(Path.Combine(d, "library.pending.json"));
        using (new FileStream(LibPath(d) + ".tmp", FileMode.Open, FileAccess.Write, FileShare.Read)) lib = Open(d);
        Check("[3] one that somebody is writing at this moment is left alone, and so is an earlier parked copy",
              !LibraryStore.LoadFailed && Marker(lib) == "BEFORE" && File.Exists(LibPath(d) + ".tmp") && Sha(LibraryStore.PendingPath) == ht);

        d = Case("interrupted-two");
        Put(d, "library.json", "BEFORE", now.AddMinutes(-10));
        Put(d, "library.pending.json", "PARKED EARLIER", now.AddMinutes(-20));
        Put(d, "library.json.tmp", "LAST WORK", now.AddMinutes(-9));
        string hp = Sha(Path.Combine(d, "library.pending.json")); ht = Sha(LibPath(d) + ".tmp");
        Open(d);
        var aside = Directory.GetFiles(d, "library.pending-*.json");
        Check("[3] a copy parked earlier is set aside, not written over", Sha(LibraryStore.PendingPath) == ht && aside.Length == 1 && Sha(aside[0]) == hp);
    }

    // ---- 4. settings.json -----------------------------------------------------------------
    static void Settings()
    {
        string P(string dir) => Path.Combine(dir, "settings.json");
        JsonElement Get(string dir, string key) => JsonDocument.Parse(File.ReadAllText(P(dir))).RootElement.GetProperty("Settings").GetProperty(key).Clone();
        void Theirs(string dir, Action<System.Text.Json.Nodes.JsonObject> edit)
        {
            var o = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(P(dir)))!.AsObject();
            edit(o); File.WriteAllText(P(dir), o.ToJsonString());
        }
        var d = Case("settings");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("S"));
        var lib = Open(d);
        LibraryStore.PersistSettings(lib);
        string before = File.ReadAllText(P(d));
        lib.EraserSize = 33; LibraryStore.PersistSettings(lib);
        lib.EraserSize = 0; LibraryStore.PersistSettings(lib);
        Check("[4] nobody else writes: a setting changed and changed back leaves the same bytes", File.ReadAllText(P(d)) == before);

        Theirs(d, o => { o["Settings"]!["DefaultFont"] = "Their Font"; o["Settings"]!["EraserSize"] = 77; o["DataFolder"] = @"Z:\their\folder"; });
        lib.EraserSize = 12; LibraryStore.PersistSettings(lib);
        Check("[4] their font, which I did not change, stays in the file", Get(d, "DefaultFont").GetString() == "Their Font", Get(d, "DefaultFont").ToString());
        Check("[4] my eraser size, which I did change, is mine", Get(d, "EraserSize").GetDouble() == 12, Get(d, "EraserSize").ToString());
        Check("[4] where my notes are is never taken from them", JsonDocument.Parse(File.ReadAllText(P(d))).RootElement.GetProperty("DataFolder").ValueKind == JsonValueKind.Null);
        lib.EraserSize = 13; LibraryStore.PersistSettings(lib);
        lib.EraserSize = 14; LibraryStore.PersistSettings(lib);
        Check("[4] ...and their font is still there after two more saves of mine", Get(d, "DefaultFont").GetString() == "Their Font");
        lib.DefaultFont = "My Font"; LibraryStore.PersistSettings(lib);
        Check("[4] once I change the font myself it is mine", Get(d, "DefaultFont").GetString() == "My Font");
        var again = Open(d);
        Check("[4] the next start reads all of it", again.DefaultFont == "My Font" && again.EraserSize == 14);

        d = Case("settings-broken");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("S"));
        lib = Open(d); LibraryStore.PersistSettings(lib);
        File.WriteAllText(P(d), "{ not json");
        lib.EraserSize = 5; LibraryStore.PersistSettings(lib);
        Check("[4] a file somebody left unreadable is written whole", Get(d, "EraserSize").GetDouble() == 5);

        // a key an old build left in the file when it was opened is not "theirs"
        d = Case("settings-old-key");
        Restart(d); LibraryStore.EnableSaving(); SaveAndWait(Made("S"));
        lib = Open(d); LibraryStore.PersistSettings(lib); LibraryStore.Flush();
        Theirs(d, o => { ((System.Text.Json.Nodes.JsonObject)o["Settings"]!).Remove("StartMaximised"); o["Settings"]!["StartFullscreen"] = false; o["Ui"]!["StartFullscreen"] = false; });
        lib = Open(d); lib.StartMaximised = true; LibraryStore.PersistSettings(lib);
        Check("[4] a renamed setting's old name goes, as it did", !File.ReadAllText(P(d)).Contains("StartFullscreen") && Open(d).StartMaximised);
    }

    // ---- 5. the autosave tick ---------------------------------------------------------------
    static void Tick()
    {
#if !BASE
        TimeSpan? again = null; int saves = 0; var logged = new List<string>();
        void Run(Func<TimeSpan> wait, Action save) { again = null; saves = 0; logged.Clear(); AutosavePolicy.RunTick(wait, t => again = t, () => { saves++; save(); }, ex => logged.Add(ex.Message)); }
        Run(() => TimeSpan.FromMilliseconds(300), () => { });
        Check("[5] still typing: waits, does not save", again == TimeSpan.FromMilliseconds(300) && saves == 0);
        Run(() => TimeSpan.Zero, () => { });
        Check("[5] quiet: saves once, no new timer", again == null && saves == 1 && logged.Count == 0);
        Run(() => throw new Exception("clock"), () => { });
        Check("[5] the wait cannot be worked out: saves now, and says so", again == null && saves == 1 && logged.Single() == "clock");
        Run(() => TimeSpan.Zero, () => throw new Exception("save"));
        Check("[5] the save throws: it is tried again within the 10 s limit", again == AutosavePolicy.MaxDelay && saves == 1 && logged.Single() == "save");
        again = null;
        AutosavePolicy.RunTick(() => TimeSpan.Zero, t => again = t, () => throw new Exception(), _ => throw new Exception("log"));
        Check("[5] ...even when the log cannot be written", again == AutosavePolicy.MaxDelay);
#endif
        string? body = SourcePins.Member(SourcePins.CodeOf("src", "Quill", "MainWindow.xaml.cs"), SourcePins.Squash("private void OnSaveTimerTick()"));
        Check("[5] the timer's own tick goes through it, after stopping the timer", body != null && Regex.IsMatch(body, @"\{_saveTimer\.Stop\(\);AutosavePolicy\.RunTick\(") && body.Contains("()=>SaveNow(),"));
    }

    // ---- 6. links ------------------------------------------------------------------------------
    static string Rtf(RichEditTextDocument d) { d.GetText(TextGetOptions.FormatRtf, out string r); return r; }
    static string Plain(RichEditTextDocument d) { d.GetText(TextGetOptions.None, out string r); return r; }
    static RichEditTextDocument DocOf(string text) { var d = Engine.NewDoc(); d.GetRange(0, 0).Text = text; return d; }
    static RichEditTextDocument Reopened(string rtf) { var d = Engine.NewDoc(); d.SetText(TextSetOptions.FormatRtf, rtf); return d; }
    static List<string?> StoredLinks(RichEditTextDocument d) =>
        RtfRunParser.Parse(Rtf(d), 16f, "").SelectMany(l => l).Where(r => r.Link != null).Select(r => r.Link).Distinct().ToList();

    static void Links()
    {
        const string A = "https://example.com/notes", B = "https://example.org/b?c=1";
#if BASE
        // the code as it was, to show the fault on the engine
        static bool Linkify(RichEditTextDocument doc, bool _)
        {
            bool linked = false; doc.GetText(TextGetOptions.None, out string plain);
            foreach (Match m in Regex.Matches(plain, @"(?i)\b(?:https?://|www\.)[^\s""]+"))
            { var r = doc.GetRange(m.Index, m.Index + m.Length); if (!string.IsNullOrEmpty(r.Link)) continue; r.Link = "\"" + m.Value + "\""; linked = true; }
            return linked;
        }
        static string? TargetAt(ITextRange r) { r.Expand(TextRangeUnit.Link); return string.IsNullOrEmpty(r.Link) ? null : r.Link.Trim('"'); }
#else
        static bool Linkify(RichEditTextDocument doc, bool changed) => TextLinks.Linkify(doc, changed);
        static string? TargetAt(ITextRange r) => TextLinks.TargetAt(r);
#endif
        var d = DocOf("see " + A + " here");
        Check("[6] a bare address becomes a link", Linkify(d, true) && StoredLinks(d).SequenceEqual(new[] { A }));
        string stored = Rtf(d);

        var r = Reopened(stored); string before = Rtf(r);
        Check("[6] opened again, clicked into and out of: nothing changes", !Linkify(r, false) && Rtf(r) == before);
        Check("[6] ...and Ctrl+click still knows where it goes", TargetAt(r.GetRange(8, 8)) == A, TargetAt(r.GetRange(8, 8)) ?? "(nothing)");
        Check("[6] ...while a word beside it goes nowhere", TargetAt(r.GetRange(1, 1)) == null);

        r = Reopened(stored);
        r.GetRange(0, 0).Text = "Please ";
        Check("[6] opened again and typed in: the link is made again, so what is stored has its address", Linkify(r, true) && StoredLinks(r).SequenceEqual(new[] { A }));

        r = Reopened(stored); string p = Plain(r);
        int end = p.IndexOf(" here", StringComparison.Ordinal);
        r.GetRange(end, end).Text = " and www.example.net";
        Check("[6] a second address typed later is linked, and the first keeps its own", Linkify(r, true) && StoredLinks(r).Count == 2, string.Join(" ", StoredLinks(r)));

        d = DocOf("one " + A + " two " + B + " three www.example.net end");
        Check("[6] three addresses in one box all become links the first time", Linkify(d, true) && StoredLinks(d).Count == 3, string.Join(" ", StoredLinks(d)));
        r = Reopened(Rtf(d)); before = Rtf(r);
        Check("[6] ...and stay as they are when nobody types", !Linkify(r, false) && Rtf(r) == before);

        r = Reopened(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\f0 old note " + A + @"\par}");
        Check("[6] an old note whose address was never linked is linked on the first visit", Linkify(r, false) && StoredLinks(r).SequenceEqual(new[] { A }));

        string ink = SourcePins.CodeOf("src", "Quill", "Controls", "InkSurface.cs");
        Check("[6] the box asks TextLinks, on leaving and on Ctrl+click",
              ink.Contains("if(LinkifyBox(t.Id,box))RaiseTextContentChanged();") && ink.Contains("returnTextLinks.Linkify(box.Document,changed);") && ink.Contains("varlink=TextLinks.TargetAt("));
    }

    // ---- 7. what leaves the page for the AI ---------------------------------------------------
    static void Hidden()
    {
        var page = new NotePage { Name = "p" };
        page.Layers = new List<Layer> { new() { Key = 0 }, new() { Key = 1, Hidden = true }, new() { Key = 2, Opacity = 0 }, new() { Key = 3 } };
        for (int k = 0; k < 5; k++)     // key 4 names no layer: it shows on the base layer
        {
            page.Texts.Add(new TextElement { LayerKey = k, Rtf = "t" + k });
            page.Strokes.Add(new PenStroke { LayerKey = k });
        }
#if !BASE
        Check("[7] the words of a hidden or a 0% layer are left out", string.Join(",", PageLayers.VisibleTexts(page).Select(t => t.Rtf)) == "t0,t3,t4", string.Join(",", PageLayers.VisibleTexts(page).Select(t => t.Rtf)));
        Check("[7] so is its ink", string.Join(",", PageLayers.VisibleStrokes(page).Select(s => s.LayerKey)) == "0,3,4");
        Check("[7] the page is known to have hidden ink", PageLayers.HasHiddenInk(page));
        page.Layers[1].Hidden = false; page.Layers[2].Opacity = 1;
        Check("[7] ...and not once every layer shows", !PageLayers.HasHiddenInk(page) && PageLayers.VisibleTexts(page).Count() == 5);
        Check("[7] a page with no layer list shows everything", PageLayers.VisibleTexts(new NotePage { Texts = { new TextElement() } }).Count() == 1);
#endif
        string main = SourcePins.CodeOf("src", "Quill", "MainWindow.xaml.cs");
        int asks = Regex.Matches(main, @"varctx=awaitPageContextTextAsync\(\);if\(ctx==null\)return;").Count;
        string? ctx = SourcePins.Member(main, SourcePins.Squash("private async Task<string?> PageContextTextAsync()"));
        Check("[7] all four page questions build what they send from it", asks == 4 && ctx != null && ctx.Contains("PageLayers.VisibleTexts(page)") && ctx.Contains("awaitVisibleHandwritingAsync(page)") && !ctx.Contains(".Texts"), asks + " callers");
        Check("[7] nothing else in the window reads the stored handwriting to send or export it",
              Regex.Matches(main, @"\.OcrText").Count == 8, Regex.Matches(main, @"\.OcrText").Count + " places");
    }

    // ---- 8. a padlocked table, and an object over a table's line --------------------------------
    static void Tables()
    {
        (NotePage Page, ShapeElement Table, TextElement Cell) Merged()
        {
            var page = new NotePage();
            var table = new ShapeElement { Kind = ShapeKind.Table, X = 0, Y = 0, W = 280, H = 44, TRows = 1, TCols = 2, TColW = new List<double> { 140, 140 }, TRowH = new List<double> { 44 } };
            page.Shapes.Add(table);
            var cell = new TextElement { TableId = table.Id, CellColSpan = 2, CellRowSpan = 1, Width = 280, Rtf = "" };
            page.Texts.Add(cell);
            return (page, table, cell);
        }
        var (pg, tb, c) = Merged(); var undo = new UndoRedoManager(); int flushed = 0;
        tb.Locked = true;
        bool did = TableOps.SplitCell(pg, tb, new[] { c }, undo, () => { flushed++; return true; });
        Check("[8] a padlocked table refuses to split a cell, and nothing is touched", !did && pg.Texts.Count == 1 && c.CellColSpan == 2 && !undo.CanUndo && flushed == 0);
        tb.Locked = false;
        Check("[8] unlocked, it splits", TableOps.SplitCell(pg, tb, new[] { c }, undo, () => true) && pg.Texts.Count == 2);
        string main = SourcePins.CodeOf("src", "Quill", "MainWindow.xaml.cs"), ink = SourcePins.CodeOf("src", "Quill", "Controls", "InkSurface.cs");
        Check("[8] the menu greys it out and says why", Regex.IsMatch(main, @"AddItem\(""Split ?cell"",\(\)=>Surface\.TableSplitSelectedCell\(table\),!table\.Locked&&[^;]*,lockedTip\);"));
        string? press = SourcePins.Member(ink, SourcePins.Squash("private bool TryBeginShapeOrSelectionDrag(Vector2 pos, float tol)"));
        Check("[8] a press on an object over a selected table's line goes to the object, a double tap too",
              press != null && press.Contains("Kind:ShapeKind.Table}tab&&!IsUnderAnotherShape(tab,pos,tol)&&") &&
              ink.Contains("!IsUnderAnotherShape(shape,pos,10f/ViewZoom)&&") &&
              ink.Contains("HitShape(pos,tol)is{}over&&TableOps.IsShapeAbove(_page,CurrentDrawPlan(_page),over,table);"));
    }

    // ---- 9. the box a tap opens is always one the save looks at ------------------------------------
    static void Reached()
    {
        // The rule the save goes by, on the engine: a box with stored words, edited through the
        // format bar while its focus never arrived.
        var d = Reopened(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\f0 keep\par}");
        string stored = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}\f0 keep\par}";
        string baseline = Rtf(d);
        d.GetRange(0, 4).CharacterFormat.Bold = FormatEffect.On;
        string? refused = null, first = null;
        TextTrim.FlushBox(d, stored, false, false, null, false, ref refused, ref first, out _, out string? lost);
        TextTrim.FlushBox(d, stored, true, false, baseline, false, ref refused, ref first, out _, out string? kept);
        Check("[9] an edit in a box nobody reached is passed over; reached, it is stored", lost == null && kept != null && kept.Contains(@"\b"));
        string? focus = SourcePins.Member(SourcePins.CodeOf("src", "Quill", "Controls", "InkSurface.cs"), SourcePins.Squash("private bool FocusTextAt(Vector2 pos)"));
        Check("[9] a tapped box is reached before it becomes the one being edited, whether or not the focus took",
              focus != null && focus.Contains("NoteTextReached(id,ui.Box);ActiveTextBox=ui.Box;"));
    }

    // ---- 10. PDF pages --------------------------------------------------------------------------------
    static void Pdf()
    {
#if !BASE
        static byte[] MakePdf(params string[] pages)
        {
            var sb = new StringBuilder("%PDF-1.4\n"); var at = new List<int>();
            void Obj(string s) { at.Add(sb.Length); sb.Append($"{at.Count} 0 obj\n{s}\nendobj\n"); }
            Obj("<< /Type /Catalog /Pages 2 0 R >>");
            Obj($"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', pages.Select((_, i) => $"{3 + 2 * i} 0 R"))}] >>");
            for (int i = 0; i < pages.Length; i++)
            {
                Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << >> /Contents {4 + 2 * i} 0 R >>");
                Obj($"<< /Length {pages[i].Length} >>\nstream\n{pages[i]}\nendstream");
            }
            int x = sb.Length;
            sb.Append($"xref\n0 {at.Count + 1}\n0000000000 65535 f \n");
            foreach (int o in at) sb.Append($"{o:0000000000} 00000 n \n");
            sb.Append($"trailer << /Size {at.Count + 1} /Root 1 0 R >>\nstartxref\n{x}\n%%EOF");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }
        var dir = Case("pdf"); var path = Path.Combine(dir, "made-up.pdf");
        File.WriteAllBytes(path, MakePdf("0 0 0 rg 300 400 2 2 re f", "", "1 0 0 rg 50 50 400 600 re f", "0.2 0.4 0.6 rg 0 0 595 842 re f"));
        Task.Run(async () =>
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            var blank = new List<bool>();
            for (uint i = 0; i < doc.PageCount; i++)
            {
                using var page = doc.GetPage(i);
                var png = Path.Combine(dir, i + ".png");
                await PdfPageRender.RenderAsync(page, png, 1190);
                blank.Add(await PdfPageRender.IsBlankAsync(png));
            }
            Check("[10] an empty page reads as blank; one 2 pt dot is enough not to be", string.Join(",", blank) == "False,True,False,True", string.Join(",", blank));
            var failed = Path.Combine(dir, "failed.png");
            File.Copy(Path.Combine(dir, "1.png"), failed);          // what a render that failed quietly leaves
            await PdfPageRender.RenderAgainAsync(file, 2, failed, 1190);
            Check("[10] a page that came out blank is drawn again from a fresh document", !await PdfPageRender.IsBlankAsync(failed) && Sha(failed) == Sha(Path.Combine(dir, "2.png")));
            File.WriteAllBytes(failed, Array.Empty<byte>());
            Check("[10] a picture with nothing in it at all counts as blank", await PdfPageRender.IsBlankAsync(failed));
            GC.KeepAlive(doc);
        }).GetAwaiter().GetResult();
#endif
        string? body = SourcePins.Member(SourcePins.CodeOf("src", "Quill", "MainWindow.xaml.cs"), SourcePins.Squash("private async void ImportPdf_Click(object sender, RoutedEventArgs e)"));
        Check("[10] the import checks each page and holds the document past the last one",
              body != null && body.Contains("if(awaitPdfPageRender.IsBlankAsync(path))awaitPdfPageRender.RenderAgainAsync(file,(uint)i,path,px);") && body.Contains("GC.KeepAlive(doc);"));
        Check("[10] its progress window closes when it fails too", body != null && body.Contains("finally{try{progressDlg?.Hide();}catch{}}"));
    }

    /// <summary>--resave FOLDER: opens the COPY of a library in FOLDER (under %TEMP%, or it
    /// refuses), changes a name and changes it back, saving each time, and prints the hash of
    /// library.json before and after. Built here and against the previous version, it shows
    /// that each can open what the other saved and writes the same bytes for it.</summary>
    static int Resave(string dir)
    {
        _root = Path.GetFullPath(dir);
        if (!_root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("ABORT: not under %TEMP%"); return 2; }
        string before = Sha(LibPath(_root));
        var lib = Open(_root);
        if (LibraryStore.LoadFailed) { Console.WriteLine("did not load: " + LibraryStore.LoadError); return 1; }
        string name = lib.Notebooks[0].Name;
        lib.Notebooks[0].Name = name + "x"; SaveAndWait(lib);
        string between = Sha(LibPath(_root));
        lib.Notebooks[0].Name = name; SaveAndWait(lib);
        Console.WriteLine($"{before} -> {between} -> {Sha(LibPath(_root))}  {(LibraryStore.WriteError ?? "ok")}, {lib.Notebooks.Sum(n => n.Sections.Sum(s => s.Pages.Count))} pages");
        return 0;
    }

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length == 2 && args[0] == "--resave") return Resave(args[1]);
        _root = Path.Combine(Path.GetTempPath(), "quill-small-fixes-proof", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("QUILL_DATA_FOLDER", _root);
        if (!LibraryStore.FilePath.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("ABORT: not isolated"); return 2; }
        Engine.Init(Path.Combine(AppContext.BaseDirectory, "WinUIEdit.dll"));
        try
        {
            Part("1. nothing new, nothing written", Unchanged);
            Part("2. somebody else's version", Foreign);
            Part("3. a save stopped just before its last step", Interrupted);
            Part("4. settings.json", Settings);
            Part("5. the autosave tick", Tick);
            Part("6. links", Links);
            Part("7. hidden layers and the AI", Hidden);
            Part("8. tables", Tables);
            Part("9. a tapped box", Reached);
            Part("10. PDF pages", Pdf);
        }
        finally { LibraryStore.Flush(); try { Directory.Delete(_root, true); } catch { } }
        Console.WriteLine($"\n{_pass} passed, {_fail} failed. (The undo of a text colour is proved in tools/TableOpsEngineProof, E12.)");
        return _fail == 0 ? 0 : 1;
    }
}

static class Engine
{
    static IntPtr _inst;
    public static void Init(string dll)
    {
        IntPtr mod = LoadLibraryW(dll);
        if (mod == IntPtr.Zero) throw new InvalidOperationException($"LoadLibrary {dll}: {Marshal.GetLastWin32Error()}");
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = GetProcAddress(mod, "RichEditWndProc"),
            cbWndExtra = IntPtr.Size,
            hInstance = _inst = GetModuleHandleW(null),
            lpszClassName = "QuillSmallFixesProof",
        };
        if (wc.lpfnWndProc == IntPtr.Zero || RegisterClassExW(ref wc) == 0)
            throw new InvalidOperationException("RichEditWndProc not registered");
    }
    public static RichEditTextDocument NewDoc(int widthPx = 400) => NewDoc(widthPx, out _);
    public static RichEditTextDocument NewDoc(int widthPx, out uint dpi)
    {
        const uint ES_MULTILINE = 0x4, ES_WANTRETURN = 0x1000, EM_GETOLEINTERFACE = 0x0400 + 60;
        IntPtr hwnd = CreateWindowExW(0, "QuillSmallFixesProof", "", ES_MULTILINE | ES_WANTRETURN,
                                      0, 0, Math.Max(16, widthPx), 2000, new IntPtr(-3), IntPtr.Zero, _inst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed");
        dpi = GetDpiForWindow(hwnd);
        SendMessageW(hwnd, EM_GETOLEINTERFACE, IntPtr.Zero, out IntPtr ole);
        if (ole == IntPtr.Zero) throw new InvalidOperationException("EM_GETOLEINTERFACE returned nothing");
        Guid iid = typeof(RichEditTextDocument).Assembly.GetType("Microsoft.UI.Text.ITextDocument")!.GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(ole, ref iid, out IntPtr pDoc));
        return RichEditTextDocument.FromAbi(pDoc);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra; public int cbWndExtra;
        public IntPtr hInstance; public IntPtr hIcon; public IntPtr hCursor; public IntPtr hbrBackground;
        public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string p);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr m, string n);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? n);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h,
                                         IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, out IntPtr l);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr h);
}
