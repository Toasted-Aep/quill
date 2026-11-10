using System.Security.Cryptography;
using System.Text;

namespace SyncSim.Sim;

/// <summary>
/// The harness's one rule about files: it touches ONLY a fresh folder it made under
/// %TEMP%, and it refuses (throws) on any path outside it.
///
/// Everything the harness or the frozen legacy code writes lives under
/// <see cref="Root"/>. The legacy code is pointed there through QUILL_DATA_FOLDER
/// (LibraryStore.IsIsolated), which moves the data folder, the anchor (settings.json)
/// and SyncLog's device-local state (deviceid.txt, synccursors.json) inside it - and
/// LegacyStatics re-asserts that on every entry into a device, so a change in the
/// frozen code that reached for %LOCALAPPDATA% or Documents would throw rather than
/// touch the owner's data. The harness never reads or writes the owner's real
/// folders (Documents\Quill, %LOCALAPPDATA%\LectureInk, %LOCALAPPDATA%\Quill).
/// </summary>
internal static class Guard
{
    private const string Marker = ".syncsim-owned";
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;

    public static string Root { get; private set; } = "";

    public static void Init(string name)
    {
        var tmp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\', '/');
        var root = Path.GetFullPath(Path.Combine(tmp, "quill-syncsim", name));
        if (!root.StartsWith(tmp + "\\", Ic))
            throw new InvalidOperationException("SyncSim refuses a scratch folder outside %TEMP%: " + root);
        foreach (var bad in Forbidden())
            if (root.StartsWith(bad, Ic))
                throw new InvalidOperationException("SyncSim refuses to work under a folder that holds the owner's data: " + bad);
        if (Directory.Exists(root))
            throw new InvalidOperationException("SyncSim wants a FRESH scratch folder, but this one exists: " + root);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, Marker), "made by tools/SyncSim; safe to delete\n");
        Root = root;
    }

    private static IEnumerable<string> Forbidden()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        yield return Path.GetFullPath(Path.Combine(local, "Quill"));
        yield return Path.GetFullPath(Path.Combine(local, "LectureInk"));
        yield return Path.GetFullPath(Path.Combine(docs, "Quill"));
        yield return Path.GetFullPath(Path.Combine(docs, "LectureInk"));
    }

    public static bool Inside(string path)
    {
        if (Root.Length == 0) return false;
        string full;
        try { full = Path.GetFullPath(path); } catch { return false; }
        return full.Equals(Root, Ic) || full.StartsWith(Root + "\\", Ic);
    }

    /// <summary>Returns the full path, or throws when it lies outside the scratch folder.</summary>
    public static string P(string path)
    {
        var full = Path.GetFullPath(path);
        if (!Inside(full))
            throw new InvalidOperationException("SyncSim refuses a path outside its scratch folder: " + full);
        return full;
    }

    // ---- thin wrappers: every harness file operation goes through one of these ----

    public static byte[] Read(string path)
    {
        using var fs = new FileStream(P(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    public static string ReadText(string path) => Encoding.UTF8.GetString(Read(path));

    public static string[] ReadLines(string path) => File.ReadAllLines(P(path));

    public static void Write(string path, byte[] data)
    {
        var p = P(path);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, data);
    }

    public static void WriteText(string path, string text) => Write(path, new UTF8Encoding(false).GetBytes(text));

    public static void WriteLines(string path, IEnumerable<string> lines)
    {
        var p = P(path);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllLines(p, lines, new UTF8Encoding(false));
    }

    public static bool Exists(string path) => File.Exists(P(path));

    public static void Delete(string path)
    {
        var p = P(path);
        if (File.Exists(p)) File.Delete(p);
    }

    public static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    /// <summary>Removes a folder this process made inside the scratch root (and only
    /// there). A folder without the ownership marker at the scratch root is never removed.</summary>
    public static void RemoveTree(string dir)
    {
        var p = P(dir);
        if (!Directory.Exists(p)) return;
        if (p.Equals(Root, Ic) && !File.Exists(Path.Combine(Root, Marker)))
            throw new InvalidOperationException("SyncSim will not remove a folder it did not make: " + p);
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Directory.Delete(p, true);
                return;
            }
            catch (IOException) when (i < 4) { Thread.Sleep(15); }
            catch (UnauthorizedAccessException) when (i < 4) { Thread.Sleep(15); }
        }
    }

    public static void Cleanup()
    {
        if (Root.Length == 0 || !Directory.Exists(Root)) return;
        if (!File.Exists(Path.Combine(Root, Marker))) return;
        try { Directory.Delete(Root, true); } catch { /* best effort: it is all scratch */ }
    }
}
