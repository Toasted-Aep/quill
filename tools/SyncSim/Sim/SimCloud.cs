using System.Text;

namespace SyncSim.Sim;

/// <summary>
/// A sync-client model between the devices' copies of the data folder (section 14.1's
/// SimCloud), with four conflict-naming profiles.
///
/// Each device's folder is a mirror of one shared cloud folder. A device UPLOADS the
/// files it changed and DOWNLOADS the files the cloud changed; both are explicit calls
/// (or scheduler events), so a scenario or a soak decides the order and the delays.
///
/// What is modelled: whole-file versions per file name; a file changed on two devices
/// before either synced produces a conflict copy under the profile's naming; deletes
/// propagate; Dropbox and Syncthing may deliver a log as a growing prefix (a torn tail
/// the reader sees); a conflict copy can be injected on demand.
///
/// What is NOT modelled (section 14.1 lists it; stage 0 does not need it): Files-On-
/// Demand placeholders, whole-folder rollback to a date (a scenario writes the rolled-
/// back file itself), stale re-uploads, duplicate deliveries.
///
/// Device-local files never travel: deviceid.txt, synccursors.json and settings.json
/// (and their .bak/.tmp), crash.log, and the backups folder (only top-level files are
/// synced). In the real app the first two live in %LOCALAPPDATA%; the isolation
/// redirect puts them inside the data folder, so the cloud has to be told they are not
/// shared. Temp files are skipped too.
///
/// Delivered files get a fixed old modification time (2020 + virtual time). The frozen
/// LibraryStore's whole-file conflict guard compares library.json's mtime with the last
/// write it made itself, and reads the real clock for its 5-minute throttle; a delivered
/// mtime in the past keeps that guard from firing on wall-clock luck, so a run is the
/// same on every machine. (The guard's conflict copies are about library.json, which no
/// row asserts on; audit finding 7 and 19 are about them and are listed as not covered.)
/// </summary>
internal sealed class SimCloud
{
    private sealed class CloudFile { public byte[] Data = Array.Empty<byte>(); public int Ver; }
    // Hash is the content hash this device last synced, or "partial:<ver>" for a prefix
    // delivered by a growing-file client, or "stale" for a local file that lost a conflict.
    private sealed class Base { public int Ver; public string Hash = ""; }

    private readonly World _w;
    private readonly Dictionary<string, CloudFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, Base>> _base = new();
    private int _conflicts;

    public SimCloud(World w) { _w = w; }

    public IEnumerable<string> Names => _files.Keys.OrderBy(k => k, StringComparer.Ordinal);
    public bool Has(string name) => _files.ContainsKey(name);
    public byte[]? Data(string name) => _files.TryGetValue(name, out var f) ? f.Data : null;
    public int Version(string name) => _files.TryGetValue(name, out var f) ? f.Ver : 0;

    public static bool IsLocalOnly(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.EndsWith(".tmp")) return true;
        foreach (var local in new[] { "deviceid.txt", "synccursors.json", "settings.json", "crash.log" })
            if (n == local || n == local + ".bak") return true;
        return false;
    }

    private Dictionary<string, Base> BaseOf(LegacyDevice d)
    {
        if (!_base.TryGetValue(d.Name, out var b)) _base[d.Name] = b = new(StringComparer.OrdinalIgnoreCase);
        return b;
    }

    private List<string> LocalFiles(LegacyDevice d)
    {
        var dir = Guard.P(d.Dir);
        if (!Directory.Exists(dir)) return new List<string>();
        return Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!)
            .Where(n => !IsLocalOnly(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    // ---- the profiles' conflict names --------------------------------------------

    public string ConflictName(string original, string deviceLabel)
    {
        var stem = Path.GetFileNameWithoutExtension(original);
        var ext = Path.GetExtension(original);
        int n = ++_conflicts;
        var day = new DateTime(2026, 10, 21).AddMilliseconds(_w.Now);
        return _w.Profile switch
        {
            CloudProfile.OneDrive => $"{stem}-{deviceLabel}{(n > 1 ? "-" + n : "")}{ext}",
            CloudProfile.Dropbox => $"{stem} ({deviceLabel}'s conflicted copy {day:yyyy-MM-dd}{(n > 1 ? " (" + n + ")" : "")}){ext}",
            CloudProfile.Syncthing => $"{stem}.sync-conflict-{day:yyyyMMdd-HHmmss}-{(0xABCDE00 + n):X7}{ext}",
            _ => $"{stem} ({n}){ext}",
        };
    }

    private string FreshConflictName(string original, string deviceLabel)
    {
        var name = ConflictName(original, deviceLabel);
        while (_files.ContainsKey(name)) name = ConflictName(original, deviceLabel);
        return name;
    }

    /// <summary>A conflict copy of <paramref name="original"/> appears in the cloud folder
    /// with <paramref name="data"/> as its content, named the way this profile names it.
    /// Returns the name.</summary>
    public string AddConflictCopy(string original, byte[] data, string deviceLabel)
    {
        var name = FreshConflictName(original, deviceLabel);
        _files[name] = new CloudFile { Data = data, Ver = 1 };
        return name;
    }

    /// <summary>Puts a file into the cloud as if it had always been there (the starting
    /// state of a scenario); devices get it on their next Download.</summary>
    public void Seed(string name, byte[] data) => _files[name] = new CloudFile { Data = data, Ver = 1 };

    // ---- sync ----------------------------------------------------------------------

    /// <summary>Pushes this device's changed and deleted files into the cloud. Returns
    /// whether the cloud changed.</summary>
    public bool Upload(LegacyDevice d)
    {
        if (!d.Online) return false;
        bool changed = false;
        var bs = BaseOf(d);
        var names = LocalFiles(d);
        foreach (var name in names)
        {
            var path = Path.Combine(Guard.P(d.Dir), name);
            byte[] data;
            try { data = Guard.Read(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }   // held open: next pass
            var hash = Guard.Sha(data);
            bs.TryGetValue(name, out var b);
            if (b != null && b.Hash == hash) continue;
            // a prefix that a growing-file client delivered, and a file that lost a
            // conflict, are not local edits: they must never be uploaded over the winner
            if (b != null && (b.Hash.StartsWith("partial:") || b.Hash == "stale")) continue;
            if (!_files.TryGetValue(name, out var cf))
            {
                _files[name] = new CloudFile { Data = data, Ver = 1 };
                bs[name] = new Base { Ver = 1, Hash = hash };
                changed = true;
            }
            else if (b != null && cf.Ver == b.Ver)
            {
                cf.Data = data; cf.Ver++;
                bs[name] = new Base { Ver = cf.Ver, Hash = hash };
                changed = true;
            }
            else if (Guard.Sha(cf.Data) == hash)
            {
                bs[name] = new Base { Ver = cf.Ver, Hash = hash };   // same bytes: nothing to resolve
            }
            else
            {
                // changed here AND in the cloud since this device last synced: the cloud
                // keeps the version it has, this device's version becomes a conflict copy
                _files[FreshConflictName(name, "PC-" + d.Name)] = new CloudFile { Data = data, Ver = 1 };
                bs[name] = new Base { Ver = cf.Ver, Hash = "stale" };   // Download replaces it
                changed = true;
            }
        }
        foreach (var name in bs.Keys.ToList())
        {
            if (names.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            if (!_files.TryGetValue(name, out var cf)) { bs.Remove(name); continue; }
            if (cf.Ver == bs[name].Ver) { _files.Remove(name); bs.Remove(name); changed = true; }
            else bs.Remove(name);   // the cloud changed it meanwhile: the delete loses
        }
        return changed;
    }

    /// <summary>Pulls the cloud's files into this device's folder. With a Dropbox or
    /// Syncthing profile and a Random, a changed log may arrive as a growing prefix.
    /// Returns whether the device's folder changed.</summary>
    public bool Download(LegacyDevice d, Random? partialRng = null)
    {
        if (!d.Online) return false;
        bool changed = false;
        var bs = BaseOf(d);
        var dir = Guard.P(d.Dir);
        Directory.CreateDirectory(dir);
        foreach (var name in _files.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
        {
            var cf = _files[name];
            var path = Path.Combine(dir, name);
            bs.TryGetValue(name, out var b);
            bool exists = File.Exists(path);
            var cloudHash = Guard.Sha(cf.Data);

            if (!exists)
            {
                // deleted here and not yet uploaded: the delete is pending, do not undo it
                if (b != null && b.Ver == cf.Ver) continue;
            }
            else
            {
                byte[] local;
                try { local = Guard.Read(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                var localHash = Guard.Sha(local);
                if (localHash == cloudHash) { bs[name] = new Base { Ver = cf.Ver, Hash = cloudHash }; continue; }
                if (b == null)
                {
                    // created on both sides with different bytes: the local one is kept as a conflict copy
                    _files[FreshConflictName(name, "PC-" + d.Name)] = new CloudFile { Data = local, Ver = 1 };
                }
                else if (b.Hash == "stale" || b.Hash.StartsWith("partial:"))
                {
                    // not a user edit: just replace it
                }
                else
                {
                    bool localChanged = localHash != b.Hash;
                    bool cloudChanged = b.Ver != cf.Ver;
                    if (!cloudChanged) continue;   // a local edit waits for its upload
                    if (localChanged)
                        _files[FreshConflictName(name, "PC-" + d.Name)] = new CloudFile { Data = local, Ver = 1 };
                }
            }

            byte[] data = cf.Data;
            bool partial = false;
            if (partialRng != null && data.Length > 8 && (_w.Profile is CloudProfile.Dropbox or CloudProfile.Syncthing)
                && name.StartsWith("oplog.") && name.EndsWith(".jsonl") && partialRng.Next(3) == 0)
            {
                data = data.AsSpan(0, partialRng.Next(1, data.Length)).ToArray();
                partial = true;
            }
            try
            {
                var tmp = path + ".dl.tmp";
                Guard.Write(tmp, data);
                File.Move(tmp, path, true);
                File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(_w.Now));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            bs[name] = new Base { Ver = cf.Ver, Hash = partial ? "partial:" + cf.Ver : cloudHash };
            changed = true;
        }
        foreach (var name in bs.Keys.ToList())
        {
            if (_files.ContainsKey(name)) continue;
            var path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                try
                {
                    var bh = bs[name].Hash;
                    if (bh == Guard.Sha(Guard.Read(path)) || bh == "stale" || bh.StartsWith("partial:"))
                    { File.Delete(path); changed = true; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
            bs.Remove(name);
        }
        return changed;
    }
}
