using System.Security.Cryptography;
using System.Text;

namespace SyncSim.Sim;

internal enum CloudProfile { OneDrive, Dropbox, Syncthing, GoogleDrive }

/// <summary>One user action, recorded with its device. It becomes ACKNOWLEDGED when the
/// device next completes a save (SyncSim.Legacy.LibraryStore.Save + Flush), which is the
/// instant a legacy build tells the user their work is on disk: the section 14.2
/// oracle's "no lost acknowledged edit" is about these and only these.</summary>
internal sealed class Act
{
    public int Seq;
    public string Dev = "";
    public string Kind = "";      // add | edit | del
    public string Key = "";       // st:<id>, sh:<id>, tx:<id>, cm:<id>, pg:<id>
    public string? Json;          // the element as it should look after the action (add, edit)
    public bool Saved;
    public bool Acked;
    public int AckSeq;
    public override string ToString() => $"#{Seq} {Dev} {Kind} {Key}{(Acked ? $" (acked #{AckSeq})" : "")}";
}

/// <summary>Virtual time and an ordered event queue. The simulated cloud's delays and the
/// soak's random delivery orders run on it; the legacy code itself reads the real clock
/// (DateTime.UtcNow) and nothing in the scenarios depends on that.</summary>
internal sealed class Scheduler
{
    private readonly PriorityQueue<Action, (long At, long Seq)> _q = new();
    private long _seq;
    public int Count => _q.Count;
    public void At(World w, long delayMs, Action a) => _q.Enqueue(a, (w.Now + Math.Max(0, delayMs), _seq++));
    public bool RunNext(World w)
    {
        if (!_q.TryDequeue(out var a, out var pri)) return false;
        if (pri.At > w.Now) w.Now = pri.At;
        a();
        return true;
    }
    public int RunAll(World w) { int n = 0; while (RunNext(w)) n++; return n; }
}

/// <summary>
/// One simulated world: a shared folder (the cloud), the devices that mirror it, the
/// virtual clock and the scheduler, and the log of user actions the oracle reads.
/// Everything is deterministic from the seed: ids come from the seed, CreatedTicks from
/// the virtual clock, the random choices from one Random(seed).
/// </summary>
internal sealed class World
{
    public readonly int Seed;
    public readonly CloudProfile Profile;
    public readonly Random Rng;
    public readonly string Dir;
    public readonly SimCloud Cloud;
    public readonly Scheduler Sched = new();
    public readonly List<LegacyDevice> Devices = new();
    public readonly List<Act> Acts = new();
    public long Now;
    private int _ackSeq;
    private int _actSeq;

    public World(string name, int seed, CloudProfile profile = CloudProfile.OneDrive)
    {
        Seed = seed;
        Profile = profile;
        Rng = new Random(seed);
        Dir = Guard.P(Path.Combine(Guard.Root, name));
        Directory.CreateDirectory(Dir);
        Cloud = new SimCloud(this);
    }

    public LegacyDevice AddDevice(string name)
    {
        var d = new LegacyDevice(this, name, Path.Combine(Dir, "dev-" + name));
        Devices.Add(d);
        return d;
    }

    /// <summary>A stable id for a label: the same label in the same world is the same Guid
    /// on every run and on every device.</summary>
    public Guid Id(string label)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes($"syncsim:{Seed}:{label}"));
        return new Guid(h.AsSpan(0, 16));
    }

    public Guid NewId()
    {
        var b = new byte[16];
        Rng.NextBytes(b);
        return new Guid(b);
    }

    /// <summary>CreatedTicks that are deterministic and strictly increasing.</summary>
    public long NextTicks()
    {
        Now += 1000;
        return 638_000_000_000_000_000L + Now * 10_000L;
    }

    public Act Record(LegacyDevice d, string kind, string key, string? json)
    {
        var a = new Act { Seq = ++_actSeq, Dev = d.Name, Kind = kind, Key = key, Json = json };
        Acts.Add(a);
        return a;
    }

    internal void Acknowledge(LegacyDevice d)
    {
        foreach (var a in Acts)
            if (!a.Acked && a.Dev == d.Name) { a.Acked = true; a.AckSeq = ++_ackSeq; }
    }

    /// <summary>
    /// Section 14.2's quiescence: every device that is online saves what is pending, every
    /// file is delivered, every running device merges, and that repeats until one whole
    /// round changes nothing. Returns false if it never settled (itself a result).
    /// </summary>
    public bool Quiesce(int maxRounds = 8)
    {
        for (int round = 0; round < maxRounds; round++)
        {
            bool any = false;
            foreach (var d in Devices) if (d.Running) d.DebounceFire();
            foreach (var d in Devices) any |= Cloud.Upload(d);
            foreach (var d in Devices) any |= Cloud.Download(d);
            foreach (var d in Devices)
            {
                if (!d.Running) continue;
                if (d.Merge().Count > 0) any = true;
                d.DebounceFire();
            }
            if (!any) return true;
        }
        return false;
    }
}
