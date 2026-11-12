using Quill.Models;
using SyncSim.Sim;

namespace SyncSim.Scenarios;

/// <summary>
/// Randomized soak: the same oracle over many seeds. Each seed builds a world (the
/// profile, the device count and the whole schedule come from the seed), runs a random
/// schedule of user actions, saves, merges and deliveries, settles the world and asks the
/// oracle. Two action sets:
///
///   SAFE  what today's build is supposed to get right: new elements, edits of elements the
///         device itself made, new pages and renames of its own pages, with every merge
///         preceded by a save and whole-file deliveries, on two devices. Expected: no
///         seed violates the oracle. This is the soak's "the simulator and oracle do not
///         cry wolf" half, and the surface a planted fault must turn red.
///   FULL  everything the audit and the design say is broken today: erases and partial
///         erases, edits of other devices' elements, page deletes and moves, text typed
///         and not flushed, merges with unsaved edits, crashes with torn tails, growing-
///         prefix deliveries, three devices. Expected: some seeds violate the oracle (the
///         known defects), none throws.
/// </summary>
internal static class Soak
{
    internal sealed class Summary
    {
        public int Seeds, Violating, Exceptions, Transient, Retries, MaxRetriesPerSeed;
        public bool SeedFailedTwice;
        public string FirstRetryFailure = "";
        public readonly SortedDictionary<string, int> ByCheck = new(StringComparer.Ordinal);
        public readonly SortedDictionary<string, int> ActionCounts = new(StringComparer.Ordinal);
        public readonly List<string> Digests = new();
        public string FirstViolation = "", FirstException = "", FirstTransient = "";
    }

    public static Summary Run(bool full, int from, int count)
    {
        var s = new Summary();
        for (int seed = from; seed < from + count; seed++)
        {
            s.Seeds++;
            int attemptsForSeed = 0;
            try
            {
                (Result r, string digest) one;
                attemptsForSeed = 1;
                var counts = new Dictionary<string, int>();
                try
                {
                    one = OneSeed(full, seed, attempt: 1, counts);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A file lock from outside the harness (a scanner, an indexer, another
                    // build on this PC) is not a result about the sync code. Retry the seed
                    // once in a fresh directory with an attempt suffix (-r2), and print it.
                    s.Transient++;
                    s.Retries++;
                    s.MaxRetriesPerSeed = Math.Max(s.MaxRetriesPerSeed, 1);
                    Console.WriteLine($"    [retry] soak{(full ? "F" : "S")}{seed} hit {ex.GetType().Name}: {ex.Message} -> retrying in fresh directory attempt 2...");
                    if (s.FirstTransient.Length == 0) s.FirstTransient = $"seed {seed} (attempt 1): {ex.GetType().Name}: {ex.Message}";
                    attemptsForSeed = 2;
                    counts.Clear();
                    try
                    {
                        one = OneSeed(full, seed, attempt: 2, counts);
                    }
                    catch (Exception ex2)
                    {
                        s.SeedFailedTwice = true;
                        s.FirstRetryFailure = $"seed {seed} failed twice: attempt 1 ({ex.GetType().Name}), attempt 2 ({ex2.GetType().Name}: {ex2.Message})";
                        Console.WriteLine($"    [retry-fail] soak{(full ? "F" : "S")}{seed} failed twice: {ex2.GetType().Name}: {ex2.Message}");
                        throw;
                    }
                }
                var (r, digest) = one;
                s.Digests.Add(digest);
                foreach (var (k, v) in counts)
                    s.ActionCounts[k] = s.ActionCounts.GetValueOrDefault(k) + v;
                if (r.Failing.Count > 0)
                {
                    s.Violating++;
                    foreach (var id in r.Failing) s.ByCheck[id] = s.ByCheck.GetValueOrDefault(id) + 1;
                    if (s.FirstViolation.Length == 0) s.FirstViolation = $"seed {seed}: {string.Join("; ", r.FailDetails.Take(2))}";
                }
            }
            catch (Exception ex)
            {
                s.Exceptions++;
                if (attemptsForSeed > 1) s.SeedFailedTwice = true;
                if (s.FirstException.Length == 0) s.FirstException = $"seed {seed}: {ex.GetType().Name}: {ex.Message} @ {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";
            }
        }
        return s;
    }

    private static T Pick<T>(Random r, IList<T> xs) => xs[r.Next(xs.Count)];

    public static (Result, string) OneSeed(bool full, int seed, int attempt = 1, Dictionary<string, int>? seedCounts = null)
    {
        var rng = new Random(seed * 7919 + (full ? 1 : 0));
        var profile = (CloudProfile)(seed % 4);
        int devices = full && seed % 3 == 0 ? 3 : 2;
        string dirName = $"soak{(full ? "F" : "S")}{seed}" + (attempt > 1 ? $"-r{attempt}" : "");
        Ctx? c = null;
        void Count(string kind)
        {
            if (seedCounts != null)
                seedCounts[kind] = seedCounts.GetValueOrDefault(kind) + 1;
        }
        try
        {
            c = new Ctx(dirName, seed, profile, devices);
            var own = c.W.Devices.ToDictionary(d => d.Name, _ => new List<(string Kind, Guid Id)>());
            var ownPages = c.W.Devices.ToDictionary(d => d.Name, _ => new List<Guid>());
            int n = 0;
            Guid New() => c.W.NewId();
            var dl = new Random(seed + 17);

            NotePage? AnyPage(LegacyDevice d) => d.Pages.Count() == 0 ? null : Pick(rng, d.Pages.ToList());
            int steps = 10 + rng.Next(14);
            for (int i = 0; i < steps; i++)
            {
                var d = Pick(rng, c.W.Devices);
                if (!d.Running) { d.Boot(); }

                if (!full)
                {
                    int a = rng.Next(100);
                    if (a < 20)
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.Draw(p, id, rng.Next(500), rng.Next(500), 3 + rng.Next(5)); own[d.Name].Add(("st", id));
                        Count("draw");
                    }
                    else if (a < 28)
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.AddShape(p, id, rng.Next(300), rng.Next(300)); own[d.Name].Add(("sh", id));
                        Count("shape");
                    }
                    else if (a < 33)
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.AddText(p, id, "t" + n++); own[d.Name].Add(("tx", id));
                        Count("text");
                    }
                    else if (a < 37)
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.AddComment(p, id, "c" + n++); own[d.Name].Add(("cm", id));
                        Count("comment");
                    }
                    else if (a < 47)
                    {
                        // an edit of an element this device made
                        var mine = own[d.Name].Where(o => Exists(d, o)).ToList();
                        if (mine.Count == 0) continue;
                        EditOne(d, Pick(rng, mine), n++);
                        Count("edit");
                    }
                    else if (a < 52)
                    {
                        var sec = Pick(rng, d.Lib.Notebooks.SelectMany(x => x.Sections).ToList());
                        var id = New(); d.AddPage(sec, id, "pg" + n++); ownPages[d.Name].Add(id);
                        Count("page");
                    }
                    else if (a < 57)
                    {
                        var mine = ownPages[d.Name].Select(d.PageById).Where(p => p != null).ToList();
                        if (mine.Count == 0) continue;
                        d.RenamePage(Pick(rng, mine)!, "r" + n++);
                        Count("rename");
                    }
                    else if (a < 70)
                    {
                        d.Save();
                        Count("save");
                    }
                    else if (a < 82)
                    {
                        var from = Pick(rng, c.W.Devices); var to = Pick(rng, c.W.Devices);
                        c.W.Cloud.Upload(from);
                        c.W.Cloud.Download(to, null);
                        Count("sync");
                    }
                    else if (a < 95)
                    {
                        d.Save();                 // SAFE: never merge over an unsaved edit
                        d.Merge();
                        if (rng.Next(2) == 0) d.DebounceFire();
                        Count("merge");
                    }
                    else
                    {
                        c.W.Quiesce();            // SAFE: a clean restart, at a settled moment
                        d.Restart();
                        Count("restart");
                    }
                }
                else
                {
                    // FULL soak: separate probability table where regular draws and shapes continue
                    int a = rng.Next(100);
                    if (a < 32)
                    {
                        FullAction(c, d, rng, own, ownPages, ref n, New, Count);
                    }
                    else if (a < 46) // 14%
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.Draw(p, id, rng.Next(500), rng.Next(500), 3 + rng.Next(5)); own[d.Name].Add(("st", id));
                        Count("draw");
                    }
                    else if (a < 53) // 7%
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.AddShape(p, id, rng.Next(300), rng.Next(300)); own[d.Name].Add(("sh", id));
                        Count("shape");
                    }
                    else if (a < 57) // 4%
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.AddText(p, id, "t" + n++); own[d.Name].Add(("tx", id));
                        Count("text");
                    }
                    else if (a < 61) // 4%
                    {
                        var p = AnyPage(d); if (p == null) continue;
                        var id = New(); d.AddComment(p, id, "c" + n++); own[d.Name].Add(("cm", id));
                        Count("comment");
                    }
                    else if (a < 68) // 7%
                    {
                        var mine = own[d.Name].Where(o => Exists(d, o)).ToList();
                        if (mine.Count > 0)
                        {
                            EditOne(d, Pick(rng, mine), n++);
                            Count("edit");
                        }
                    }
                    else if (a < 72) // 4%
                    {
                        var sec = Pick(rng, d.Lib.Notebooks.SelectMany(x => x.Sections).ToList());
                        var id = New(); d.AddPage(sec, id, "pg" + n++); ownPages[d.Name].Add(id);
                        Count("page");
                    }
                    else if (a < 76) // 4%
                    {
                        var mine = ownPages[d.Name].Select(d.PageById).Where(p => p != null).ToList();
                        var target = mine.Count > 0 ? Pick(rng, mine) : (d.Pages.Count() > 0 ? Pick(rng, d.Pages.ToList()) : null);
                        if (target != null)
                        {
                            d.RenamePage(target, "r" + n++);
                            Count("rename");
                        }
                    }
                    else if (a < 84) // 8%
                    {
                        d.Save();
                        Count("save");
                    }
                    else if (a < 92) // 8%
                    {
                        var from = Pick(rng, c.W.Devices); var to = Pick(rng, c.W.Devices);
                        c.W.Cloud.Upload(from);
                        c.W.Cloud.Download(to, dl);
                        Count("sync");
                    }
                    else if (a < 97) // 5%
                    {
                        d.Merge();
                        if (rng.Next(2) == 0) d.DebounceFire();
                        Count("merge");
                    }
                    else // 3%
                    {
                        d.Restart();
                        Count("restart");
                    }
                }
            }
            c.Finish(acked: true, integrity: true, compareJson: true);
            if (full) c.R.Notes.Add("");
            return (c.R, string.Concat(c.W.Devices.Select(x => x.Running ? Oracle.Digest(x.Lib) : "dead")));
        }
        finally
        {
            if (c != null) Guard.RemoveTree(c.W.Dir);
            else Guard.RemoveTree(Path.Combine(Guard.Root, dirName));
        }
    }

    private static bool Exists(LegacyDevice d, (string Kind, Guid Id) o) => o.Kind switch
    {
        "st" => d.FindStroke(o.Id) != null, "sh" => d.FindShape(o.Id) != null,
        "tx" => d.FindText(o.Id) != null, _ => d.FindComment(o.Id) != null,
    };

    private static void EditOne(LegacyDevice d, (string Kind, Guid Id) o, int n)
    {
        switch (o.Kind)
        {
            case "st": { var s = d.FindStroke(o.Id)!; d.MoveStroke(d.Pages.First(p => p.Strokes.Contains(s)), s, 3, 0); break; }
            case "sh": d.RecolourShape(d.FindShape(o.Id)!, "#" + (0x100000 + n * 977 % 0xEFFFFF).ToString("X6")); break;
            case "tx": d.TypeText(o.Id, "edit" + n); d.Save(); break;     // typed, flushed and saved: one device owns the box
            default: { var c = d.FindComment(o.Id)!; c.Text = "cedit" + n; d.SavePending = true; d.W.Record(d, "edit", "cm:" + o.Id, System.Text.Json.JsonSerializer.Serialize(c)); break; }
        }
    }

    private static void FullAction(Ctx c, LegacyDevice d, Random rng, Dictionary<string, List<(string Kind, Guid Id)>> own,
        Dictionary<string, List<Guid>> ownPages, ref int n, Func<Guid> New, Action<string> count)
    {
        int k = rng.Next(100);
        var pages = d.Pages.ToList();
        var allStrokes = pages.SelectMany(p => p.Strokes.Select(s => (p, s))).ToList();
        if (k < 15)
        {
            if (allStrokes.Count == 0 && pages.Count > 0)
            {
                var p0 = Pick(rng, pages); var id0 = New();
                var st0 = d.Draw(p0, id0, rng.Next(500), rng.Next(500));
                allStrokes.Add((p0, st0));
            }
            if (allStrokes.Count > 0)
            {
                var (p, s) = Pick(rng, allStrokes); d.EraseStroke(p, s);
                count("erase");
            }
        }
        else if (k < 30)
        {
            if (allStrokes.Count == 0 && pages.Count > 0)
            {
                var p0 = Pick(rng, pages); var id0 = New();
                var st0 = d.Draw(p0, id0, rng.Next(500), rng.Next(500));
                allStrokes.Add((p0, st0));
            }
            if (allStrokes.Count > 0)
            {
                var (p, s) = Pick(rng, allStrokes); d.PartialErase(p, s, New(), New());
                count("perase");
            }
        }
        else if (k < 45)
        {
            if (allStrokes.Count == 0 && pages.Count > 0)
            {
                var p0 = Pick(rng, pages); var id0 = New();
                var st0 = d.Draw(p0, id0, rng.Next(500), rng.Next(500));
                allStrokes.Add((p0, st0));
            }
            if (allStrokes.Count > 0)
            {
                var (p, s) = Pick(rng, allStrokes); d.MoveStroke(p, s, 5, 5);          // possibly another device's stroke
                count("move");
            }
        }
        else if (k < 55)
        {
            if (pages.Count <= 1)
            {
                var sec = Pick(rng, d.Lib.Notebooks.SelectMany(x => x.Sections).ToList());
                d.AddPage(sec, New(), "delpg" + n++);
                pages = d.Pages.ToList();
            }
            if (pages.Count > 1)
            {
                d.DeletePage(Pick(rng, pages));
                count("delpage");
            }
        }
        else if (k < 65)
        {
            var secs = d.Lib.Notebooks.SelectMany(x => x.Sections).ToList();
            if (pages.Count > 0 && secs.Count > 0)
            {
                d.MovePage(Pick(rng, pages), Pick(rng, secs)); d.Save();
                count("movepage");
            }
        }
        else if (k < 75)
        {
            var texts = pages.SelectMany(p => p.Texts).ToList();
            if (texts.Count == 0 && pages.Count > 0)
            {
                var p0 = Pick(rng, pages); var id0 = New();
                var t0 = d.AddText(p0, id0, "t" + n++);
                texts.Add(t0);
            }
            if (texts.Count > 0)
            {
                d.TypeText(Pick(rng, texts).Id, "typed" + n++);   // unflushed
                count("unflushed");
            }
        }
        else if (k < 85)
        {
            d.Merge();                                            // with whatever is unsaved
            count("merge");
        }
        else if (k < 95)
        {
            d.Save();
            var p = Guard.P(d.OplogPath);
            if (!Guard.Exists(p) || new FileInfo(p).Length == 0)
            {
                if (pages.Count > 0) { d.Draw(Pick(rng, pages), New(), 10, 10); d.Save(); }
            }
            if (Guard.Exists(p) && new FileInfo(p).Length > 0)
            {
                long l1 = new FileInfo(p).Length;
                long l0 = Math.Max(0, l1 - 100);
                Tests.Tear(p, l0, l1, zero: rng.Next(2) == 0);
                count("tear");
            }
            d.Restart();
        }
        else
        {
            d.Restart();
            count("restart");
        }
    }
}
