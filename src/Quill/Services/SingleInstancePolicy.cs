using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Quill.Services;

// =============================================================================
// DATA SAFETY, AUDIT FINDING 9: two Quill windows overwrite each other.
//
// The owner's ruling: ONE QUILL PER LIBRARY. A second launch on the same library
// brings the first window forward and exits; two different libraries (including a
// scratch one chosen with QUILL_DATA_FOLDER) run side by side.
//
// Owner rulings (2026-10-29):
//   1. Start anyway: if the single-instance identification or the AppInstance API
//      throws, Quill starts anyway (today's behaviour) on every path.
//   2. Translations: the storage-folder refusal message goes into the Loc tables
//      (en-US, tr, it) under Status.StorageOpenElsewhere; the not-responding box
//      runs before Loc loads and uses a small built-in table (en, tr, it) chosen
//      from CultureInfo.CurrentUICulture, falling back to English for any other.
//   3. Network share reached by two names counts as two libraries (accepted).
//   4. The rest of audit finding 9 (close-save skipped when nothing changed,
//      re-check for another writer before promoting, rotating conflict archives,
//      settings merge) is queued as a later job.
//
// This file holds the DECISIONS as plain static functions over strings and
// files, with no WinUI and no WinRT, so tools/SingleInstanceProof links the
// shipping code. The WIRING (Program.Main, AppInstance, the window handle, the
// activation handler) is in src/Quill/Program.cs, SingleInstance.cs and
// MainWindow.SingleInstance.cs and is NOT reachable from a console.
//
// THE ONE INVARIANT: nothing in this file creates, writes, deletes, renames or
// touches the timestamp of any file or folder. Every read goes through the
// FileReader seam so the harness can prove it, and the only other disk contact
// is a read-only directory-handle open in FolderCanonicaliser.
// =============================================================================

/// <summary>How a library-folder decision reads a file. Missing and Error are kept
/// apart exactly as <c>LibraryStore.Settings</c> keeps them (finding 17): a file
/// that is not there is not a file that could not be read.</summary>
public enum SettingsFileRead { Missing, Ok, Error }

/// <summary>What <c>JsonSerializer.Deserialize&lt;AppSettings&gt;</c> made of a
/// settings file: it parsed (Ok), what DataFolder it named, and what Language
/// setting (if any) was mirrored in Settings.</summary>
public readonly record struct SettingsParse(bool Ok, string? DataFolder, string? Language = null);

/// <summary>Where the library folder came from, for the report and the harness.</summary>
public enum FolderSource
{
    /// <summary>QUILL_DATA_FOLDER.</summary>
    Environment,
    /// <summary>DataFolder in Documents\Quill\settings.json.</summary>
    Settings,
    /// <summary>DataFolder in settings.json.bak (settings.json did not PARSE).</summary>
    SettingsBackup,
    /// <summary>DataFolder in the pre-rename Documents\LectureInk\settings.json,
    /// adopted only when neither settings.json nor its .bak exists.</summary>
    LegacySettings,
    /// <summary>The default anchor, Documents\Quill.</summary>
    Default,
    /// <summary>settings.json is there but could not be read or parsed: the app
    /// fails closed on its veil and opens NO library, so the launch is keyed on
    /// the anchor.</summary>
    SettingsUnusable,
}

public readonly record struct FolderResolution(string RawFolder, FolderSource Source, string? Language = null);

/// <summary>What a launch does once it knows whether another Quill owns its key.</summary>
public enum LaunchAction
{
    /// <summary>Nobody owns the key: this process is the first and starts the app.</summary>
    StartAsFirst,
    /// <summary>Another responsive Quill owns it: hand over, let it come forward, exit.</summary>
    RedirectAndExit,
    /// <summary>Another Quill owns it and does not answer: say so, exit, write nothing.
    /// NEVER start anyway: two writers on one library is the defect.</summary>
    RefuseNotResponding,
}

public static class SingleInstancePolicy
{
    public const string EnvVarName = "QUILL_DATA_FOLDER";

    /// <summary>Owner ruling 2026-10-27, shown by the second launch when the first
    /// does not answer (English / fallback).</summary>
    public const string NotRespondingMessage =
        "Quill is already open with this library but is not responding. Close it first.";

    public const string NotRespondingMessageTr =
        "Quill bu kitaplıkla zaten açık ancak yanıt vermiyor. Önce onu kapatın.";

    public const string NotRespondingMessageIt =
        "Quill è già aperto con questa libreria ma non risponde. Chiudilo prima.";

    private static readonly IReadOnlyDictionary<string, string> NotRespondingMessages =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = NotRespondingMessage,
            ["tr"] = NotRespondingMessageTr,
            ["it"] = NotRespondingMessageIt,
        };

    /// <summary>Picks the not-responding box text from the Windows display language
    /// (<see cref="CultureInfo.CurrentUICulture"/> when <paramref name="uiCulture"/> is
    /// null), falling back to English for any language other than en, tr or it.</summary>
    public static string GetNotRespondingMessage(CultureInfo? uiCulture = null) =>
        GetNotRespondingMessage(null, uiCulture);

    /// <summary>Picks the not-responding box text from Quill's configured in-app
    /// language (<paramref name="appLanguage"/>), mapping en / tr / it and falling
    /// back to the Windows display language (<paramref name="uiCulture"/> or
    /// <see cref="CultureInfo.CurrentUICulture"/>) when missing, empty, unreadable
    /// or unknown, and finally to English (owner ruling 2026-11-13; runs before Loc loads).</summary>
    public static string GetNotRespondingMessage(string? appLanguage, CultureInfo? uiCulture = null)
    {
        if (TryGetNotRespondingMessageForTag(appLanguage, out var appMsg))
            return appMsg;
        try
        {
            var c = uiCulture ?? CultureInfo.CurrentUICulture;
            if (NotRespondingMessages.TryGetValue(c.TwoLetterISOLanguageName, out var msg))
                return msg;
        }
        catch { }
        return NotRespondingMessage;
    }

    private static bool TryGetNotRespondingMessageForTag(string? tag, out string msg)
    {
        msg = string.Empty;
        if (string.IsNullOrWhiteSpace(tag)) return false;
        string t = tag.Trim();
        if (NotRespondingMessages.TryGetValue(t, out var exact)) { msg = exact; return true; }
        int sep = t.IndexOfAny(new[] { '-', '_' });
        if (sep > 0 && NotRespondingMessages.TryGetValue(t.Substring(0, sep), out var prefix))
        {
            msg = prefix;
            return true;
        }
        return false;
    }

    /// <summary>Formats a single-line problem-log entry when startup single-instance
    /// protection failed open (identification or AppInstance registration threw).</summary>
    public static string FormatFailOpenMessage(Exception ex)
    {
        string msg = (ex.Message ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return string.IsNullOrEmpty(msg)
            ? $"single-instance protection was off for this launch: {ex.GetType().Name}"
            : $"single-instance protection was off for this launch: {ex.GetType().Name}: {msg}";
    }

    /// <summary>Loc key for the storage-folder picker refusal (owner ruling 2026-10-29:
    /// translated in Strings/en-US, Strings/tr and Strings/it Resources.resw).</summary>
    public const string FolderOpenElsewhereKey = "Status.StorageOpenElsewhere";

    /// <summary>Owner ruling 2026-10-27, shown when the storage folder picker names a
    /// library another Quill window already has open.</summary>
    public const string FolderOpenElsewhereMessage =
        "That storage folder is already open in another Quill window. Nothing was changed.";

    // -------------------------------------------------------------------------
    // 1. WHICH LIBRARY THIS LAUNCH WOULD OPEN. READ ONLY.
    // -------------------------------------------------------------------------

    /// <summary>Mirrors <c>LibraryStore.Dir</c> / <c>LibraryStore.Settings</c> without
    /// their writes: QUILL_DATA_FOLDER first (it also moves the anchor, so no
    /// settings file is read at all), then DataFolder from
    /// <c>anchor\settings.json</c> (then its .bak ONLY when the primary does not
    /// parse; an unreadable primary stops, finding 17), then - only when neither
    /// file exists - the pre-rename <c>oldAnchor\settings.json</c>, then the anchor.</summary>
    /// <param name="parse">The real AppSettings deserialiser in the app; <see cref="ParseDataFolder"/> in a console.</param>
    public static FolderResolution ResolveLibraryFolder(
        string? envFolder, string anchor, string oldAnchor,
        Func<string, (SettingsFileRead Status, string? Text)> read,
        Func<string, SettingsParse> parse)
    {
        if (!string.IsNullOrWhiteSpace(envFolder))
            return new FolderResolution(envFolder!, FolderSource.Environment);

        string settingsPath = Path.Combine(anchor, "settings.json");
        bool sawFile = false, readError = false;
        SettingsParse found = default;
        bool haveSettings = false, fromBackup = false;
        foreach (var p in new[] { settingsPath, settingsPath + ".bak" })
        {
            var (status, text) = read(p);
            if (status == SettingsFileRead.Missing) continue;
            sawFile = true;
            if (status == SettingsFileRead.Error || text == null) { readError = true; break; }
            var r = parse(text);
            if (r.Ok) { found = r; haveSettings = true; fromBackup = p != settingsPath; break; }
            // does not parse: try the backup, then decide below
        }

        if (haveSettings)
            return !string.IsNullOrWhiteSpace(found.DataFolder)
                ? new FolderResolution(found.DataFolder!, fromBackup ? FolderSource.SettingsBackup : FolderSource.Settings, found.Language)
                : new FolderResolution(anchor, FolderSource.Default, found.Language);

        if (readError || sawFile)
            return new FolderResolution(anchor, FolderSource.SettingsUnusable);

        // Neither file exists: a genuine first run adopts the pre-rename settings.
        var (oStatus, oText) = read(Path.Combine(oldAnchor, "settings.json"));
        if (oStatus == SettingsFileRead.Ok && oText != null)
        {
            var o = parse(oText);
            if (o.Ok && !string.IsNullOrWhiteSpace(o.DataFolder))
                return new FolderResolution(o.DataFolder!, FolderSource.LegacySettings, o.Language);
            if (o.Ok)
                return new FolderResolution(anchor, FolderSource.Default, o.Language);
        }
        return new FolderResolution(anchor, FolderSource.Default);
    }

    /// <summary>Reads only <c>anchor\settings.json</c> (and its <c>.bak</c> on a parse
    /// failure, never on a read error) to get Quill's configured Language after a
    /// refusal decision when <c>QUILL_DATA_FOLDER</c> bypassed settings reading
    /// before the decision.</summary>
    public static string? ResolveLanguageFromFolder(
        string anchor,
        Func<string, (SettingsFileRead Status, string? Text)> read,
        Func<string, SettingsParse> parse)
    {
        string settingsPath = Path.Combine(anchor, "settings.json");
        foreach (var p in new[] { settingsPath, settingsPath + ".bak" })
        {
            var (status, text) = read(p);
            if (status == SettingsFileRead.Missing) continue;
            if (status == SettingsFileRead.Error || text == null) return null;
            var r = parse(text);
            if (r.Ok) return r.Language;
        }
        return null;
    }

    /// <summary>The console stand-in for deserialising AppSettings: an object whose
    /// DataFolder is a string or null. Anything else does not parse, which is what
    /// the serialiser does with it (it throws, or returns null for the literal
    /// <c>null</c>). The app passes the real deserialiser instead, so a type error
    /// in some OTHER settings field is judged the way the app judges it.</summary>
    public static SettingsParse ParseDataFolder(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return default;
            string? lang = null;
            if (doc.RootElement.TryGetProperty("Settings", out var sEl))
            {
                if (sEl.ValueKind == JsonValueKind.Object)
                {
                    if (sEl.TryGetProperty("Language", out var lEl) && lEl.ValueKind == JsonValueKind.String)
                        lang = lEl.GetString();
                }
                else if (sEl.ValueKind != JsonValueKind.Null)
                {
                    return default;
                }
            }
            if (!doc.RootElement.TryGetProperty("DataFolder", out var p)) return new SettingsParse(true, null, lang);
            return p.ValueKind switch
            {
                JsonValueKind.String => new SettingsParse(true, p.GetString(), lang),
                JsonValueKind.Null => new SettingsParse(true, null, lang),
                _ => default,
            };
        }
        catch { return default; }
    }

    /// <summary>The real file reader: File.ReadAllText with the three outcomes kept apart.</summary>
    public static (SettingsFileRead, string?) ReadFileReadOnly(string path)
    {
        try
        {
            if (!File.Exists(path)) return (SettingsFileRead.Missing, null);
            return (SettingsFileRead.Ok, File.ReadAllText(path));
        }
        catch { return (SettingsFileRead.Error, null); }
    }

    // -------------------------------------------------------------------------
    // 2. THE KEY. Same library, same key, however it was spelled.
    // -------------------------------------------------------------------------

    /// <summary>The identity of a library folder: full path, 8.3 / junction / drive
    /// aliases resolved where Windows can say so without writing, the \\?\ prefix
    /// gone, trailing separators gone (the root keeps its one), upper-cased
    /// (NTFS is case-insensitive).</summary>
    public static string NormaliseFolder(string raw, Func<string, string>? canonicalise = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string full;
        try { full = Path.GetFullPath(raw); }
        catch { full = raw; }
        full = StripExtendedPrefix(full);
        if (canonicalise != null)
        {
            try { full = StripExtendedPrefix(canonicalise(full)); } catch { }
        }
        string root = Path.GetPathRoot(full) ?? string.Empty;
        if (full.Length > root.Length) full = full.TrimEnd('\\', '/');
        else full = root;
        return full.ToUpperInvariant();
    }

    private static string StripExtendedPrefix(string p)
    {
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + p.Substring(8);
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
            return p.Substring(4);
        return p;
    }

    /// <summary>The AppInstance key for a NORMALISED folder. Hashed so a folder name
    /// with odd characters or a long path cannot trip a key limit; 128 bits of
    /// SHA-256 is far beyond any collision worry.</summary>
    public static string InstanceKey(string normalisedFolder)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalisedFolder));
        return "Quill.Library." + Convert.ToHexString(hash, 0, 16);
    }

    /// <summary>Whole pipeline for a launch: which library, which key.</summary>
    public static (FolderResolution Folder, string Normalised, string Key) Identify(
        string? envFolder, string anchor, string oldAnchor,
        Func<string, (SettingsFileRead, string?)> read, Func<string, SettingsParse> parse,
        Func<string, string>? canonicalise)
    {
        var f = ResolveLibraryFolder(envFolder, anchor, oldAnchor, read, parse);
        string n = NormaliseFolder(f.RawFolder, canonicalise);
        return (f, n, InstanceKey(n));
    }

    // -------------------------------------------------------------------------
    // 3. WHAT TO DO ABOUT IT.
    // -------------------------------------------------------------------------

    /// <param name="keyOwnedByAnotherProcess">FindOrRegisterForKey came back with an instance that is not this one.</param>
    /// <param name="ownerResponsive">null = could not tell (no window yet, the loading veil's first moments); true = answers; false = hung or did not take the hand-over in time.</param>
    public static LaunchAction Decide(bool keyOwnedByAnotherProcess, bool? ownerResponsive)
    {
        if (!keyOwnedByAnotherProcess) return LaunchAction.StartAsFirst;
        return ownerResponsive == false ? LaunchAction.RefuseNotResponding : LaunchAction.RedirectAndExit;
    }

    /// <summary>Runs the full startup claim-or-hand-over sequence over caller-supplied
    /// identification and AppInstance seams. Returns true when this process should
    /// start the app (either because it claimed the key as the first instance, or
    /// fail-open because identification or AppInstance registration threw — reported
    /// via <paramref name="onFailOpen"/>); false when it handed over to the existing
    /// instance or refused (owner hung, redirect timed out, or another owner was
    /// confirmed and redirect threw on all 3 attempts — owner ruling 2026-11-13).</summary>
    public static bool ClaimOrHandOver<TInstance>(
        Func<string> identifyKey,
        Func<string, TInstance> findOrRegister,
        Func<TInstance, bool> isCurrent,
        Action<TInstance, string> onClaimedAsFirst,
        Func<TInstance, bool?> isOwnerResponsive,
        Action<TInstance> allowForeground,
        Func<TInstance, bool> redirectActivation,
        Action refuseNotResponding,
        Action<Exception>? onFailOpen = null)
    {
        string key;
        try { key = identifyKey(); }
        catch (Exception ex) { TryReportFailOpen(onFailOpen, ex); return true; }   // identification threw: start anyway

        for (int attempt = 0; attempt < 3; attempt++)
        {
            TInstance owner;
            bool current;
            try
            {
                owner = findOrRegister(key);
                current = isCurrent(owner);
                if (current)
                {
                    onClaimedAsFirst(owner, key);
                    return true;
                }
            }
            catch (Exception ex) { TryReportFailOpen(onFailOpen, ex); return true; }   // AppInstance claim/registration threw: start anyway

            bool? responsive;
            try { responsive = isOwnerResponsive(owner); }
            catch { responsive = null; }

            var action = Decide(true, responsive);
            if (action == LaunchAction.RefuseNotResponding) { refuseNotResponding(); return false; }

            try { allowForeground(owner); } catch { }
            try
            {
                bool done = redirectActivation(owner);
                if (!done) { refuseNotResponding(); return false; }   // took no hand-over: not responding
                return false;                                         // handed over: exit, window-less, write nothing
            }
            catch
            {
                // The owner went away between the lookup and the hand-over (its key is
                // free again, or about to be), or the redirect API threw: look again.
                continue;
            }
        }
        // Another Quill was confirmed to own the key on all 3 attempts and every
        // redirect threw: message and stop, never start a second writer (owner ruling 2026-11-13).
        refuseNotResponding();
        return false;
    }

    private static void TryReportFailOpen(Action<Exception>? onFailOpen, Exception ex)
    {
        try { onFailOpen?.Invoke(ex); } catch { }
    }

    /// <summary>The storage-folder picker: may this Quill switch to
    /// <paramref name="newKey"/>? Not when ANOTHER instance holds it. Switching to
    /// the key this very instance already holds is a no-op, not a collision.</summary>
    public static bool MaySwitchTo(string newKey, string? ownKey, IEnumerable<string> keysHeldByOtherInstances)
    {
        if (ownKey != null && string.Equals(newKey, ownKey, StringComparison.Ordinal)) return true;
        foreach (var k in keysHeldByOtherInstances)
            if (string.Equals(k, newKey, StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>Storage-folder picker guard with fail-open (owner ruling 2026-10-29):
    /// if folder normalisation or AppInstance.GetInstances() throws, allow the switch
    /// rather than blocking the user.</summary>
    public static bool MaySwitchTo(
        Func<string> computeNewKey,
        string? ownKey,
        Func<IEnumerable<string>> getKeysHeldByOtherInstances)
    {
        try
        {
            return MaySwitchTo(computeNewKey(), ownKey, getKeysHeldByOtherInstances());
        }
        catch { return true; }
    }

    /// <summary>After a successful storage-folder change: does the registration move?</summary>
    public static bool NeedsRekey(string? ownKey, string newKey) =>
        !string.Equals(ownKey, newKey, StringComparison.Ordinal);
}

/// <summary>Resolves what Windows can resolve about a folder's identity WITHOUT
/// writing: 8.3 short names, junctions and symlinks, subst and mapped drives (the
/// final path of a directory handle). It opens a directory handle with no access
/// rights beyond attribute reads and share-everything, which creates nothing and
/// touches no timestamp. A folder that does not exist yet is resolved through its
/// nearest existing ancestor.
///
/// <para><b>Cannot do:</b> two different network shares that happen to be the same
/// folder (\\server\a and \\server\a$ via another name, an IP versus a host name), a
/// path on a drive that is offline, a case-sensitive directory (WSL), and anything
/// when the ancestor cannot be opened (access denied): those fall back to the plain
/// full path and two spellings may then count as two libraries.</para></summary>
public static class FolderCanonicaliser
{
    private const uint FILE_READ_ATTRIBUTES = 0x80;
    private const uint FILE_SHARE_ALL = 7;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr h, StringBuilder buf, uint len, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    public static string Canonicalise(string fullPath)
    {
        if (!OperatingSystem.IsWindows()) return fullPath;
        string tail = string.Empty;
        string cur = fullPath;
        for (int guard = 0; guard < 64 && !string.IsNullOrEmpty(cur); guard++)
        {
            string? resolved = FinalPath(cur);
            if (resolved != null) return string.IsNullOrEmpty(tail) ? resolved : System.IO.Path.Combine(resolved, tail);
            string? parent = System.IO.Path.GetDirectoryName(cur.TrimEnd('\\', '/'));
            string leaf = System.IO.Path.GetFileName(cur.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf)) break;
            tail = string.IsNullOrEmpty(tail) ? leaf : System.IO.Path.Combine(leaf, tail);
            cur = parent;
        }
        return fullPath;
    }

    private static string? FinalPath(string dir)
    {
        IntPtr h = CreateFileW(dir, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0) return null;
            if (n >= sb.Capacity) { sb = new StringBuilder((int)n + 1); n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0); if (n == 0) return null; }
            return sb.ToString();
        }
        finally { CloseHandle(h); }
    }
}
