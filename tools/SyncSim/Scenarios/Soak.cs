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
                try
                {
                    one = OneSeed(full, seed, attempt: 1);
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
                    try
                    {
                        one = OneSeed(full, seed, attempt: 2);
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

    public static (Result, string) OneSeed(bool full, int seed, int attempt = 1)
    {
        var rng = new Random(seed * 7919 + (full ? 1 : 0));
        var profile = (CloudProfile)(seed % 4);
        int devices = full && seed % 3 == 0 ? 3 : 2;
        string dirName = $"soak{(full ? "F" : "S")}{seed}" + (attempt > 1 ? $"-r{attempt}" : "");
        Ctx? c = null;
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

                int a = rng.Next(100);
                if (full && a < 30)
                {
                    FullAction(c, d, rng, own, ownPages, ref n, New);
                    continue;
                }
                if (a < 20)
                {
                    var p = AnyPage(d); if (p == null) continue;
                    var id = New(); d.Draw(p, id, rng.Next(500), rng.Next(500), 3 + rng.Next(5)); own[d.Name].Add(("st", id));
                }
                else if (a < 28)
                {
                    var p = AnyPage(d); if (p == null) continue;
                    var id = New(); d.AddShape(p, id, rng.Next(300), rng.Next(300)); own[d.Name].Add(("sh", id));
                }
                else if (a < 33)
                {
                    var p = AnyPage(d); if (p == null) continue;
                    var id = New(); d.AddText(p, id, "t" + n++); own[d.Name].Add(("tx", id));
                }
                else if (a < 37)
                {
                    var p = AnyPage(d); if (p == null) continue;
                    var id = New(); d.AddComment(p, id, "c" + n++); own[d.Name].Add(("cm", id));
                }
                else if (a < 47)
                {
                    // an edit of an element this device made
                    var mine = own[d.Name].Where(o => Exists(d, o)).ToList();
                    if (mine.Count == 0) continue;
                    EditOne(d, Pick(rng, mine), n++);
                }
                else if (a < 52)
                {
                    var sec = Pick(rng, d.Lib.Notebooks.SelectMany(x => x.Sections).ToList());
                    var id = New(); d.AddPage(sec, id, "pg" + n++); ownPages[d.Name].Add(id);
                }
                else if (a < 57)
                {
                    var mine = ownPages[d.Name].Select(d.PageById).Where(p => p != null).ToList();
                    if (mine.Count == 0) continue;
                    d.RenamePage(Pick(rng, mine)!, "r" + n++);
                }
                else if (a < 70) d.Save();
                else if (a < 82)
                {
                    var from = Pick(rng, c.W.Devices); var to = Pick(rng, c.W.Devices);
                    c.W.Cloud.Upload(from);
                    c.W.Cloud.Download(to, full ? dl : null);
                }
                else if (a < 95)
                {
                    if (!full) d.Save();                 // SAFE: never merge over an unsaved edit
                    d.Merge();
                    if (rng.Next(2) == 0) d.DebounceFire();
                }
                else if (!full)
                {
                    c.W.Quiesce();                       // SAFE: a clean restart, at a settled moment
                    d.Restart();
                }
                else FullAction(c, d, rng, own, ownPages, ref n, New);
            }
            c.Finish(acked: true, integrity: true, compareJson: !full);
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
        Dictionary<string, List<Guid>> ownPages, ref int n, Func<Guid> New)
    {
        int k = rng.Next(100);
        var pages = d.Pages.ToList();
        var allStrokes = pages.SelectMany(p => p.Strokes.Select(s => (p, s))).ToList();
        if (k < 25 && allStrokes.Count > 0)
        {
            var (p, s) = Pick(rng, allStrokes); d.EraseStroke(p, s);
        }
        else if (k < 45 && allStrokes.Count > 0)
        {
            var (p, s) = Pick(rng, allStrokes); d.PartialErase(p, s, New(), New());
        }
        else if (k < 60 && allStrokes.Count > 0)
        {
            var (p, s) = Pick(rng, allStrokes); d.MoveStroke(p, s, 5, 5);          // possibly another device's stroke
        }
        else if (k < 68 && pages.Count > 2)
        {
            d.DeletePage(Pick(rng, pages));
        }
        else if (k < 74 && pages.Count > 0)
        {
            var secs = d.Lib.Notebooks.SelectMany(x => x.Sections).ToList();
            d.MovePage(Pick(rng, pages), Pick(rng, secs)); d.Save();
        }
        else if (k < 82)
        {
            var texts = pages.SelectMany(p => p.Texts).ToList();
            if (texts.Count > 0) d.TypeText(Pick(rng, texts).Id, "typed" + n++);   // unflushed
        }
        else if (k < 90) { d.Merge(); }                                            // with whatever is unsaved
        else if (k < 96)
        {
            var p = Guard.P(d.OplogPath);
            if (Guard.Exists(p) && new FileInfo(p).Length > 200)
            {
                d.Save();
                long l1 = new FileInfo(p).Length;
                Tests.Tear(p, Math.Max(0, l1 - 150), l1, zero: rng.Next(2) == 0);
            }
            d.Restart();
        }
        else d.Restart();
    }
}
