using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quill.Models;

namespace Quill.Services;

public static class LibraryStore
{
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = false };

    // A small settings file lives at a FIXED anchor (Documents\Quill) and
    // records the chosen central storage folder, so every build/version reads and
    // writes the same notebooks (universal sync) (#settings).
    public sealed class AppSettings
    {
        public string? DataFolder { get; set; }
        public bool ImportedLegacy { get; set; }
        // Mirror of the few library fields the window needs BEFORE the library
        // has finished loading. Without them the window would paint light and
        // snap to dark, and open at the default size before jumping to the
        // remembered one (#roadmap: async library load, phase 2).
        public UiHints Ui { get; set; } = new();
        // Full mirror of every library-level SETTING (see SettingFields).
        // library.json is a 53 MB whole-file overwrite, so any instance that has
        // it open rewrites the settings block from the snapshot it loaded and
        // silently reverts changes made anywhere else. Settings therefore live
        // here too, in a file small enough to rewrite the moment one changes.
        // null = never mirrored, which SEEDS from the library instead of
        // overwriting it (so adding this could not wipe existing settings).
        public Dictionary<string, JsonElement>? Settings { get; set; }
    }

    public sealed class UiHints
    {
        public string Theme { get; set; } = "Dark";
        public bool OledBlack { get; set; }
        public string Accent { get; set; } = "#D97757";
        public double WinX { get; set; }
        public double WinY { get; set; }
        public double WinW { get; set; }
        public double WinH { get; set; }
        public bool WinMaximized { get; set; } = true;
        public bool StartMaximised { get; set; } = true;
        /// <summary>Pre-rename key. Nullable, null-getter, never written back —
        /// see <see cref="Library.StartFullscreen"/> for why it has to be all
        /// three.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? StartFullscreen
        {
            get => null;
            set { if (value is bool v) StartMaximised = v; }
        }
    }

    private static AppSettings? _settings;

    // Test seam. The save-path harness redirects the FIXED anchor into a scratch
    // folder so settings.json, the library and the trash can all be exercised for
    // real without going anywhere near the user's actual notes. Nothing in the app
    // ever assigns this: it is private, has no setter, no env var and no config
    // key, and is reachable only by reflection from the harness.
    private static string? _anchorOverride = null;

    /// <summary>The FIXED anchor: where settings.json lives, and the default home
    /// for the library.
    ///
    /// <para><b>QUILL_DATA_FOLDER moves this too, and that is the point.</b> The
    /// variable used to redirect only <see cref="Dir"/>, so an isolated test
    /// process still read AND REWROTE the real user's
    /// <c>Documents\Quill\settings.json</c> — its window geometry, its theme
    /// mirror, all of it — every time it ran. That is a live file belonging to
    /// somebody who is not running the test. Isolation that leaves one foot in
    /// the user's folder is not isolation, so the anchor follows the variable
    /// and an isolated instance now touches nothing outside its own folder.
    /// DataFolder inside an isolated settings.json is simply ignored, because
    /// <see cref="Dir"/> checks the variable first.</para></summary>
    private static string AnchorDir =>
        _anchorOverride ?? EnvFolder ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Quill");
    private static string SettingsPath => Path.Combine(AnchorDir, "settings.json");

    // Pre-rename anchor (the app used to be called LectureInk) — adopted once,
    // then kept as a read fallback so no notes are ever lost by the rename.
    private static string OldAnchorDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LectureInk");
    private static string OldSettingsPath => Path.Combine(OldAnchorDir, "settings.json");

    /// <summary>True when a settings file EXISTS but neither it nor its backup
    /// could be parsed. settings.json records DataFolder — i.e. WHERE the library
    /// lives — so silently falling back to defaults would point the app at an
    /// empty Documents\Quill and let it seed a fresh library there while the real
    /// notes sit in a folder nothing references any more. Load fails closed on it.</summary>
    public static bool SettingsUnreadable { get; private set; }

    /// <summary>Finding 17 (orchestrator default 5): settings.json is THERE but
    /// could not be READ (held open by another program, an offline cloud
    /// placeholder). That is not a parse failure, so its ".bak" - the PREVIOUS
    /// version, which may still name an older storage folder - is NOT consulted;
    /// the load fails closed and "Try again" re-reads. Cleared by
    /// <see cref="ResetPendingLoad"/>.</summary>
    public static bool SettingsReadError { get; private set; }
    private static string? _settingsReadError;

    /// <summary>Finding 17: settings.json did not PARSE and settings.json.bak did,
    /// so the backup is in use. The user is told (<see cref="LoadNotice"/>).</summary>
    public static bool SettingsFromBackup { get; private set; }

    /// <summary>Round 2 (reviewer K8): settings.json was NOT THERE at all (as opposed to
    /// there and unparsable). Only meaningful together with <see cref="SettingsFromBackup"/>:
    /// the notice must say which of the two happened.</summary>
    public static bool SettingsPrimaryMissing { get; private set; }

    public static AppSettings Settings
    {
        get
        {
            if (_settings != null) return _settings;
            SettingsPrimaryMissing = false;
            // Same-lineage first: settings.json, then the ".bak" SaveSettings
            // rotates beside it.
            bool sawFile = false;
            foreach (var p in new[] { SettingsPath, SettingsPath + ".bak" })
            {
                // Two different failures, kept apart (finding 17): a file that
                // cannot be READ (I/O) versus a file that does not PARSE. Only a
                // parse failure may fall through to the backup. The old loop put
                // both in one catch, so a read error on settings.json silently
                // loaded settings.json.bak - the previous version, with perhaps an
                // older DataFolder - and the next SaveSettings wrote it over the
                // newer file.
                string text;
                try
                {
                    if (!File.Exists(p)) { if (p == SettingsPath) SettingsPrimaryMissing = true; continue; }
                    sawFile = true;
                    text = File.ReadAllText(p);
                }
                catch (Exception ex)
                {
                    SettingsReadError = true;
                    _settingsReadError = $"{ex.GetType().Name}: {ex.Message}";
                    break;
                }
                try
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(text);
                    if (s != null)
                    {
                        _settings = s;
                        SettingsFromBackup = p != SettingsPath;
                        if (!SettingsFromBackup) _settingsMerge.Saw(text, JsonSerializer.Serialize(s, Opts));
                        break;
                    }
                }
                catch { /* does not parse: try the backup, then decide below */ }
            }
            // The pre-rename anchor holds a DIFFERENT lineage's settings, with its
            // OWN DataFolder. Adopting it on a genuine first run is the migration
            // it was written for; adopting it because the current settings.json is
            // sitting right there and merely failed to parse would silently point
            // the app at another folder — exactly the cross-location trap the
            // library load path closes. So only migrate when nothing is here.
            // ...and NOT when QUILL_DATA_FOLDER is redirecting us (#2.0). This
            // read is the reason five scratch runs looked isolated and were not:
            // an empty scratch folder has no settings.json, so it adopted the
            // REAL user's Documents\LectureInk\settings.json - which happens to
            // carry ImportedLegacy=true, so the merge below was skipped and the
            // leak stayed hidden. Seed a settings.json (run 16 did, for the
            // theme) and the adoption stops, the flag reverts to false, and the
            // merge runs. An isolated instance must read no file of the user's.
            if (_settings == null && !sawFile && !IsIsolated)
            {
                try
                {
                    if (File.Exists(OldSettingsPath))
                    {
                        // adopt the old settings (incl. any custom storage folder)
                        _settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(OldSettingsPath));
                        if (_settings != null) { SaveSettings(); return _settings; }
                    }
                }
                catch { }
            }
            // A file was there and nothing came out of it: do NOT quietly become
            // a first run. Defaults here would relocate the whole library.
            if (_settings == null && sawFile && !SettingsReadError) SettingsUnreadable = true;
            return _settings ??= new AppSettings();
        }
    }

    private static readonly object _settingsLock = new();

    // 78.8: what another program wrote into settings.json since this one read it.
    private static readonly SettingsMerge _settingsMerge = new();

    /// <summary>Persists the anchor settings. This used to be a plain
    /// File.WriteAllText — the ONE remaining write in the app that opened a file
    /// the app cannot do without for truncation, with no flush, no backup and no
    /// retry. A crash or a second instance mid-write emptied it, DataFolder was
    /// lost, and the next launch seeded a brand-new library in the default folder.
    /// Same temp + Flush(true) + File.Replace path as the library now.</summary>
    public static void SaveSettings()
    {
        if (SettingsUnreadable || SettingsReadError) return;   // never overwrite a file we failed to read
        lock (_settingsLock)
        {
            string json;
            try { json = JsonSerializer.Serialize(Settings, Opts); }
            catch (Exception ex) { LogProblem($"settings.json could not be serialised, not written: {ex.Message}"); return; }
            string? onDisk = null;
            try { if (File.Exists(SettingsPath)) onDisk = File.ReadAllText(SettingsPath); } catch { }
            json = _settingsMerge.Merge(json, onDisk, Opts);
            try { Directory.CreateDirectory(AnchorDir); } catch { }
            Exception? lastEx = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { WriteAtomic(SettingsPath, json); return; }
                catch (Exception ex) { lastEx = ex; if (attempt < 2) Thread.Sleep(80 * (attempt + 1)); }
            }
            LogProblem($"settings.json could not be written after 3 attempts, it keeps its old content: {lastEx?.GetType().Name}: {lastEx?.Message}");
            // never leave a stale ".tmp" behind; settings.json keeps its old content
            try { if (File.Exists(SettingsPath + ".tmp")) File.Delete(SettingsPath + ".tmp"); } catch { }
        }
    }

    // The central, user-configurable storage folder (default Documents\Quill).
    // An out-of-process override, checked before the saved setting. Automated
    // tests need an isolated library WITHOUT rewriting the user's settings.json
    // - doing that repointed the real app at a throwaway folder twice, and the
    // user opened Quill to an empty gallery both times. Set QUILL_DATA_FOLDER
    // for the child process instead; nothing on disk changes.
    private static string? EnvFolder
    {
        get
        {
            try
            {
                var v = Environment.GetEnvironmentVariable("QUILL_DATA_FOLDER");
                return string.IsNullOrWhiteSpace(v) ? null : v;
            }
            catch { return null; }
        }
    }

    public static string Dir
    {
        get
        {
            var e = EnvFolder;
            if (e != null) return e;
            var f = Settings.DataFolder;
            return !string.IsNullOrWhiteSpace(f) ? f! : AnchorDir;
        }
    }

    /// <summary>True when QUILL_DATA_FOLDER is redirecting this process, which
    /// is this app's one signal for "an isolated instance, not the user's".
    ///
    /// <para>Exists so that state kept OUTSIDE the data folder can follow the
    /// isolation too. <see cref="SyncLog"/> keeps its per-device read cursors in
    /// %LOCALAPPDATA% on purpose, and <see cref="Save"/> writes them on every
    /// save — so a headless harness was rewriting the real user's cursors from
    /// its own empty copy, which is the roadmap's replay risk arriving by the
    /// front door. Isolation that leaves one foot in the user's folder is not
    /// isolation; the same sentence already justifies the anchor following this
    /// variable (see <see cref="AnchorDir"/>).</para></summary>
    // The harness's anchor seam counts too (data-safety wave A): a process that has
    // redirected the ANCHOR into a scratch folder must not read the real user's
    // pre-rename or legacy folders either, and before this nothing but the
    // environment variable could say so.
    public static bool IsIsolated => EnvFolder != null || _anchorOverride != null;

    // Old hidden location (from the LectureInk era) — migrated/imported once,
    // then kept as a read fallback. Deliberately NOT renamed to Quill.
    public static string LegacyDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LectureInk");

    public static string FilePath => Path.Combine(Dir, "library.json");
    private static string LegacyFilePath => Path.Combine(LegacyDir, "library.json");

    // Async library load (#roadmap): App.OnLaunched starts deserialising on a
    // worker thread BEFORE the window is constructed, so JSON parsing overlaps
    // the XAML build instead of running after it. The window then joins the
    // already-running task instead of loading again.
    private static Task<Library>? _pending;
    public static void BeginLoad() { _pending ??= Task.Run(Load); }

    /// <summary>Phase 2 (#roadmap): the window is shown while this is still
    /// running and adopts the result when it arrives, so startup no longer
    /// blocks on JSON parsing.</summary>
    public static Task<Library> LoadAsync()
    {
        BeginLoad();
        return _pending!;
    }

    /// <summary>Drops the cached load so the error state's "Try again" really
    /// re-reads the disk (the user may have restored a backup meanwhile).</summary>
    // It also forgets what was read from settings.json. That file is read once and
    // cached, and when it was the thing that failed ("could not read" or
    // "unreadable") the cache held a DEFAULT AppSettings and the failure flags, so
    // "Try again" re-ran the load against the same cached failure and could never
    // succeed until the app was restarted.
    public static void ResetPendingLoad()
    {
        _pending = null;
        _settings = null;
        _settingsMerge.Forget();
        SettingsUnreadable = false;
        SettingsReadError = false;
        SettingsFromBackup = false;
        SettingsPrimaryMissing = false;
        _settingsReadError = null;
    }

    /// <summary>True when a library file was present but nothing readable came
    /// out of it. The returned Library is then an EMPTY placeholder that must
    /// never reach disk — see <see cref="EnableSaving"/>.</summary>
    public static bool LoadFailed { get; private set; }
    public static string? LoadError { get; private set; }

    /// <summary>Set when the one-time legacy import actually merged something.
    /// Load runs before saving is enabled, so the write is deferred to the
    /// window instead of being silently dropped by the save gate.</summary>
    public static bool PendingImportSave { get; private set; }

    // Every path Load reads from, newest-first. Used to tell "first run"
    // (nothing exists) apart from "the file is there and we could not read it".
    private static IEnumerable<string> SourcePaths()
    {
        yield return FilePath;
        yield return FilePath + ".bak";
        // An isolated instance has no lineage older than its own folder. Leaving
        // the legacy paths in here would also make `anySource` true for an EMPTY
        // scratch folder, so Load would report "found a library and could not
        // read it" instead of seeding - a harness that cannot start.
        if (IsIsolated) yield break;
        yield return Path.Combine(OldAnchorDir, "library.json");
        yield return Path.Combine(OldAnchorDir, "library.json.bak");
        yield return LegacyFilePath;
        yield return LegacyFilePath + ".bak";
    }

    /// <summary>What kind of stop a failed load is, so the window can show the
    /// right words and the right buttons. <see cref="LoadError"/> carries the text.</summary>
    public enum LoadIssueKind
    {
        None,
        /// <summary>settings.json exists but neither it nor its backup parses.</summary>
        SettingsUnreadable,
        /// <summary>settings.json (or its backup) exists but could not be READ (finding 17).</summary>
        SettingsReadError,
        /// <summary>The storage folder in settings.json is missing, or holds no library (finding 12).</summary>
        FolderNotFound,
        /// <summary>library.pending.json is newer than library.json (finding 8).</summary>
        ParkedCopyNewer,
        /// <summary>library.json exists but could not be READ; its backup was not tried (finding 17).</summary>
        ReadError,
        /// <summary>A library exists but neither it nor any backup parses.</summary>
        Unreadable,
        /// <summary>Anything else that threw.</summary>
        Other,
    }

    /// <summary>Why the last <see cref="Load"/> failed closed (None when it did not).</summary>
    public static LoadIssueKind LoadIssue { get; private set; }

    /// <summary>Set when the last load SUCCEEDED but not from the primary file: a
    /// backup was opened instead (finding 17: "tell the user whenever a backup was
    /// loaded"). The window shows it once, in a dialog.</summary>
    public static string? LoadNotice { get; private set; }

    /// <summary>What the load did with audio takes no page pointed at (finding 11).</summary>
    public static AudioTakeAdoption.Result? RecoveredTakes { get; private set; }

    private static Library FailLoad(LoadIssueKind kind, string message)
    {
        LoadFailed = true;
        LoadIssue = kind;
        LoadError = message + SafetyCopyNote();
        return new Library();
    }

    // The user explicitly chose this folder after a "folder not found" stop, so a
    // fresh library MAY be created in it if it holds none (finding 12). Never set
    // by anything else.
    private static string? _seedAllowedFolder;

    private static string NormalizeFolder(string f)
    {
        try { return Path.GetFullPath(f).TrimEnd('\\', '/'); }
        catch { return f.Trim().TrimEnd('\\', '/'); }
    }

    /// <summary>True when <paramref name="folder"/> holds a library, a library
    /// backup or a parked save - anything Quill would open rather than replace.
    /// The rolling snapshots in backups are deliberately NOT counted: Quill never
    /// opens one by itself, so a folder that holds only those still gets no library
    /// opened from it. They are reported separately (<see cref="SnapshotsIn"/>).</summary>
    public static bool HasLibraryIn(string folder)
    {
        try
        {
            return File.Exists(Path.Combine(folder, "library.json")) ||
                   File.Exists(Path.Combine(folder, "library.json.bak")) ||
                   File.Exists(Path.Combine(folder, "library.pending.json"));
        }
        catch { return false; }
    }

    /// <summary>How many rolling snapshots (backups, library-*.json, with content)
    /// <paramref name="folder"/> holds, and the newest one's time. Round 2 (reviewer K6):
    /// a folder holding only these used to be reported as "no library in it", and the
    /// dialog that offers a new library there said the existing notebooks "are not
    /// touched" - not quite true, because the snapshot rotation (TrySnapshot) keeps only
    /// the 12 newest, so the new library's own snapshots eventually remove the old ones.
    /// Reading only; never creates anything.</summary>
    public static int SnapshotsIn(string folder, out DateTime newestLocal)
    {
        newestLocal = DateTime.MinValue;
        try
        {
            var d = new DirectoryInfo(Path.Combine(folder, "backups"));
            if (!d.Exists) return 0;
            int n = 0;
            foreach (var f in d.GetFiles("library-*.json"))
            {
                if (f.Length <= 0) continue;
                n++;
                if (f.LastWriteTime > newestLocal) newestLocal = f.LastWriteTime;
            }
            return n;
        }
        catch { return 0; }
    }

    /// <summary>The words of the confirmation that comes before a NEW library is
    /// created in a folder that holds none. True for both kinds of folder: an empty
    /// one (nothing else there), and one with saved snapshots in its backups folder
    /// (which are not deleted by this step, but are rotated away as the new library
    /// saves, 12 being kept).</summary>
    public static string NewLibraryHereText(string folder)
    {
        int n = SnapshotsIn(folder, out var newest);
        if (n == 0)
            return folder + "\n\nQuill will create a new, empty library here and use this folder from now on. " +
                   "Your existing notebooks are not touched: they stay wherever they are now.";
        return folder + "\n\nThis folder has no library.json, but its backups folder holds " +
               $"{n} saved cop{(n == 1 ? "y" : "ies")} of a library (the newest from {newest:yyyy-MM-dd HH:mm}). " +
               "Quill does not open those by itself: it would create a new, empty library here and use this folder from now on. " +
               "Those saved copies are not deleted by that step, but Quill keeps only the 12 newest copies in the backups folder, " +
               "so as the new library saves, older copies - these included - are removed.\n\n" +
               "To get your notebooks back instead, press Cancel, copy the newest saved copy from the backups folder " +
               "into the folder as library.json, and choose the folder again.";
    }

    /// <summary>The folder the last <see cref="CheckConfiguredFolder"/> stopped on, and whether it
    /// exists (the veil can then open it so the user can look).</summary>
    public static string? FolderStopPath { get; private set; }
    public static bool FolderStopExists { get; private set; }

    /// <summary>Finding 12 (orchestrator default 3). A storage folder that settings
    /// say is the library's home but which is missing - or exists and holds no
    /// library - used to be treated as a first run: Load seeded a fresh library and
    /// the window autosaved it 1.5 s after launch. If the folder was merely
    /// unreachable (an unplugged or locked drive, a share that was not up yet) and
    /// came back during the session, the next save rotated the REAL library.json
    /// into .bak and the save after destroyed it, with the conflict guard disarmed
    /// because Load had armed it against a file that was not there.
    ///
    /// <para>Now the load FAILS CLOSED instead. Only a folder the user picked after
    /// such a stop (<see cref="UseDataFolderAfterFailure"/>) may be seeded. A first
    /// run - no DataFolder in settings at all - is unaffected.</para>
    ///
    /// <para>Under QUILL_DATA_FOLDER <see cref="Dir"/> ignores settings.json's
    /// DataFolder, but this check still reads it, and checks only that the folder
    /// EXISTS: that is how a scratch settings.json can reproduce the stop without
    /// touching the user's own settings.</para></summary>
    private static string? CheckConfiguredFolder()
    {
        FolderStopPath = null; FolderStopExists = false;
        var f = Settings.DataFolder;
        if (string.IsNullOrWhiteSpace(f)) return null;
        bool exists;
        try { exists = Directory.Exists(f); } catch { exists = false; }
        if (!exists)
        {
            FolderStopPath = f;
            return $"Quill could not find the folder where your notebooks are stored:\n{f}\n\n" +
                   "It may be on a drive or network share that is not connected, or on a volume that is " +
                   "locked. Quill has stopped rather than start a new, empty library there: if that folder " +
                   "comes back later, a new library could take the place of your real one.\n\n" +
                   "Reconnect it and press Try again, or choose a different folder.";
        }
        if (EnvFolder != null) return null;
        bool chosen = _seedAllowedFolder != null &&
                      string.Equals(NormalizeFolder(_seedAllowedFolder), NormalizeFolder(f), StringComparison.OrdinalIgnoreCase);
        if (chosen || HasLibraryIn(f)) return null;
        FolderStopPath = f; FolderStopExists = true;
        int snaps = SnapshotsIn(f, out var newestSnap);
        return $"The folder where your notebooks are stored exists, but there is no library in it:\n{f}\n\n" +
               (snaps == 0 ? "" :
                $"Its backups folder does hold {snaps} saved cop{(snaps == 1 ? "y" : "ies")} of a library (the newest from {newestSnap:yyyy-MM-dd HH:mm}). " +
                "Quill does not open those by itself. To use one, press Open the folder, copy it into the folder as library.json, then press Try again.\n\n") +
               "Quill has stopped rather than start a new, empty library there: your notebooks may be on a " +
               "drive that has not finished connecting, or in a folder that was emptied. " +
               "Reconnect it and press Try again, or choose a different folder.";
    }

    // Finding 8: the user said "keep library.json" for THIS parked copy; the stamp
    // pins the decision to this exact copy, so a newer park asks again.
    private static (string Path, DateTime Stamp)? _declinedParked;
    private static ParkedCopyState _parkedState;
    private static bool _parkedUnreadable;

    /// <summary>Round 2 (reviewer K4): the parked copy that stopped the load is not a
    /// readable library AND there is no library.json beside it. "Use the newer copy"
    /// would be refused and "Keep library.json" has nothing to keep, so the veil offers
    /// neither: it says what to do by hand (Open the folder, Try again). Quill writes
    /// nothing until the user has put a library.json there.</summary>
    public static bool ParkedCopyUnreadable => _parkedUnreadable;

    /// <summary>True while a parked-copy stop is showing AND a library.json exists
    /// to keep. With no library.json "keep" would mean "start a new library", which
    /// is not an offer worth making.</summary>
    public static bool ParkedCopyHasLibrary => _parkedState.LibraryWrittenUtc != null;

    /// <summary>Round 3 (reviewer minor 4): what the veil shows for the stop the last <see cref="Load"/> ended in.
    /// The facts are this class's own; the decision is <see cref="LoadStopVeil.Decide"/>. The window calls this and
    /// nothing else to choose its title, hint and buttons.</summary>
    public static VeilChoices VeilFor(LoadIssueKind kind) => LoadStopVeil.Decide(
        folder: kind == LoadIssueKind.FolderNotFound,
        parked: kind == LoadIssueKind.ParkedCopyNewer,
        readError: kind == LoadIssueKind.ReadError || kind == LoadIssueKind.SettingsReadError,
        parkedHasLibrary: ParkedCopyHasLibrary,
        parkedUnreadable: ParkedCopyUnreadable,
        folderStopExists: FolderStopExists,
        safetyCopy: SafetyCopyPath != null);

    /// <summary>Finding 8 (orchestrator default 4). A parked save newer than
    /// library.json is the user's latest work and was never loaded; the next good
    /// save used to delete it. Now the load stops and asks.</summary>
    private static string? CheckParkedCopy()
    {
        var state = ParkedCopy.Inspect(FilePath, PendingPath);
        _parkedState = state;
        _parkedUnreadable = false;
        if (state.Kind != ParkedCopyKind.Newer) return null;
        if (_declinedParked is { } d &&
            string.Equals(d.Path, PendingPath, StringComparison.OrdinalIgnoreCase) && d.Stamp == state.PendingWrittenUtc)
            return null;
        // With no library.json beside it the parked copy is the ONLY candidate, so if it
        // is not a library the user would have no way in (round 2, K4). Reading it here
        // writes nothing (preserveCorrupt: false) and costs a parse only in this rare stop.
        // Round 3 (K28): noteRepairs: false as well. The load-time repair of a page size would
        // append to crash.log in the user's folder BEFORE the user has chosen (LoadFailed is
        // still false at this point); the repair is noted when the chosen copy is really loaded.
        if (state.LibraryWrittenUtc == null)
        {
            var pr = Read(PendingPath, preserveCorrupt: false, noteRepairs: false);
            if (pr.Kind == ReadKind.Unparsable)
            {
                _parkedUnreadable = true;
                return UnreadableParkedCopyText(pr.Error);
            }
        }
        string Stamp(DateTime? u) => u == null || u.Value == DateTime.MinValue ? "unknown time" : u.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        return "The last time Quill saved, it could not finish updating\n" +
               $"{FilePath}\n(another program had it open, or Quill or the computer stopped just then). Your work was saved as\n{PendingPath}\ninstead.\n\n" +
               $"That saved copy is newer ({Stamp(state.PendingWrittenUtc)}) than library.json " +
               $"({(state.LibraryWrittenUtc == null ? "not found" : Stamp(state.LibraryWrittenUtc))}). " +
               "Quill has not changed either file.\n\n" +
               "Use the newer copy: it becomes library.json, and the file it replaces is kept beside it.\n" +
               (state.LibraryWrittenUtc == null ? "" :
                "Keep library.json: Quill opens library.json as it is. The newer copy is left where it is, and is not deleted.");
    }

    /// <summary>CONCEPTS-REF 78.7. A save writes library.json.tmp, then swaps it in. If Quill
    /// is stopped between the two, the .tmp is the whole of the user's latest work, and the
    /// next save used to write over it without anyone having seen it. A .tmp that reads as a
    /// library is that case: it becomes a parked copy, which the load already asks about.
    /// One that was cut short reads as nothing and is left where it is; the next save reuses
    /// its name, so it does not stay.</summary>
    private static void KeepFinishedButUnpromotedSave()
    {
        try
        {
            var tmp = FilePath + ".tmp";
            if (!File.Exists(tmp)) return;
            var found = Read(tmp, preserveCorrupt: false, noteRepairs: false, hash: true);
            if (found.Kind != ReadKind.Ok) return;   // cut short, or somebody is writing it right now
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length == new FileInfo(tmp).Length &&
                found.Sha != null && found.Sha.AsSpan().SequenceEqual(ShaOfFile(FilePath))) return;   // it holds nothing library.json does not
            if (File.Exists(PendingPath)) SetAsideEarlierParkedCopy();
            File.Move(tmp, PendingPath);   // never over a file; keeps the time it was written
        }
        catch { }
    }

    private static string UnreadableParkedCopyText(string? why)
    {
        bool bak = false;
        try { bak = File.Exists(FilePath + ".bak"); } catch { }
        int snaps = SnapshotsIn(Dir, out var newest);
        return "Quill found a saved copy of your library that it cannot read, and there is no library.json beside it:\n" +
               PendingPath + (string.IsNullOrWhiteSpace(why) ? "" : "\n(" + why + ")") + "\n\n" +
               "That file is what Quill saves when another program has library.json open. This one is not a readable " +
               "library (it may have been cut short), so Quill cannot use it. Quill has not changed anything.\n\n" +
               (bak ? "library.json.bak, the copy Quill kept before the last save, is in the same folder. " : "") +
               (snaps > 0 ? $"The backups folder holds {snaps} saved cop{(snaps == 1 ? "y" : "ies")} of a library (the newest from {newest:yyyy-MM-dd HH:mm}). " : "") +
               (!bak && snaps == 0 ? "Quill found no backup copy next to it. " : "") +
               "\n\nWhat to do: press Open the folder, " +
               (bak ? "copy library.json.bak to library.json"
                    : snaps > 0 ? "copy the newest file from the backups folder to library.json"
                    : "put a copy of your library there as library.json") +
               ", then press Try again. If Quill then asks about library.pending.json, choose Keep library.json. " +
               "Quill does not delete or rename these files itself.";
    }

    /// <summary>The user chose "use the newer copy". Verifies it reads as a
    /// library, then swaps it in for library.json; the file it replaces is kept as
    /// library.before-adopt-*.json. The caller then reloads.</summary>
    public static bool AdoptParkedCopy(out string message)
    {
        message = "";
        // Follow-up (round 3 minor 1, reviewer K28c): noteRepairs: false. This read only checks that the copy is a
        // library; if the swap below is refused the copy is NEVER loaded, and a repair noted here would reach the screen
        // ("Quill repaired a number ... Details are in crash.log") for a page that is not in the library on screen, with
        // no crash.log line behind it. The repair is noted when the adopted file is really loaded (the reload's Read).
        var pending = Read(PendingPath, preserveCorrupt: false, noteRepairs: false);
        if (pending.Kind != ReadKind.Ok)
        {
            message = pending.Kind == ReadKind.IoError
                ? $"The saved copy could not be read ({pending.Error}). Nothing was changed; try again."
                : "The saved copy is not a readable library. Nothing was changed; it was left where it is.";
            return false;
        }
        try
        {
            if (File.Exists(FilePath))
            {
                var keep = Path.Combine(Dir, $"library.before-adopt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                for (int i = 2; File.Exists(keep) && i < 100; i++)
                    keep = Path.Combine(Dir, $"library.before-adopt-{DateTime.Now:yyyyMMdd-HHmmss}-{i}.json");
                File.Replace(PendingPath, FilePath, keep);
            }
            else File.Move(PendingPath, FilePath);
            return true;
        }
        catch (Exception ex)
        {
            message = $"library.json could not be replaced ({ex.Message}). Another program may still have it open. " +
                      "Nothing was changed; close it and try again.";
            return false;
        }
    }

    /// <summary>The user chose "keep library.json". The parked copy is NOT deleted.</summary>
    public static void KeepLibraryOverParkedCopy() =>
        _declinedParked = (PendingPath, _parkedState.PendingWrittenUtc);

    /// <summary>Finding 12: the user picked a folder after a "folder not found"
    /// stop. Remembers it as the data folder (verified by reading settings.json
    /// back) and allows a fresh library there if it holds none. The caller reloads.</summary>
    public static bool UseDataFolderAfterFailure(string folder, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(folder)) { error = "No folder was chosen."; return false; }
        if (SettingsUnreadable || SettingsReadError)
        {
            error = "Quill's settings file could not be read, so the choice cannot be remembered.";
            return false;
        }
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) { error = $"That folder cannot be used: {ex.Message}"; return false; }
        Settings.DataFolder = folder;
        SaveSettings();
        try
        {
            var back = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
            if (back?.DataFolder != folder) throw new IOException("settings.json does not hold the new folder");
        }
        catch (Exception ex)
        {
            error = $"Quill could not remember the folder ({ex.Message}).";
            return false;
        }
        _seedAllowedFolder = folder;
        return true;
    }

    private static string ReadErrorText(string path, string? why, bool afterPrimaryFailed, bool primaryExists = true) =>
        $"Quill could not read your library file\n{path}\n{why}\n\n" +
        "The file is there, but Windows would not let Quill read it: another program may be holding " +
        "it open, or a sync client may not have finished with it. " +
        (afterPrimaryFailed
            ? (primaryExists
                ? "(library.json itself did not parse, and its backup could not be read either.) "
                : "(library.json is missing, and its backup could not be read.) ")
            : "Quill did NOT open the older backup (library.json.bak) instead: that would show older notes, " +
              "and the next save would replace the newer file with them. ") +
        "Close whatever is using it, or wait for the sync to finish, then press Try again.";

    public static Library Load()
    {
        LoadFailed = false;
        LoadError = null;
        LoadIssue = LoadIssueKind.None;
        LoadNotice = null;
        SafetyCopyPath = null;
        RecoveredTakes = null;
        PendingImportSave = false;
        try
        {
            // Touch the settings getter FIRST. SettingsUnreadable starts false and is
            // only ever set by that getter, so checking it before anything has read
            // settings.json made this whole guard dead code - the worker thread got
            // here ten lines before the first read, saw false, and sailed past.
            _ = Settings;

            // Where the library lives comes out of settings.json. If that file is
            // there but unreadable we do not know the answer, and guessing means
            // opening the DEFAULT folder, finding nothing, seeding a fresh library
            // and autosaving it — with the user's real notes intact but orphaned in
            // a folder nothing points at. Fail closed exactly like a bad library.
            if (SettingsUnreadable)
                return FailLoad(LoadIssueKind.SettingsUnreadable,
                    $"Quill could not read its settings file\n{SettingsPath}\n" +
                    "It records which folder your notebooks are stored in, so Quill has " +
                    "stopped rather than risk creating an empty library somewhere else.\n\n" +
                    "Restore it from settings.json.bak next to it, or delete it if you have " +
                    "never changed the storage folder.");
            if (SettingsReadError)
                return FailLoad(LoadIssueKind.SettingsReadError,
                    $"Quill could not read its settings file\n{SettingsPath}\n{_settingsReadError}\n\n" +
                    "The file is there, but Windows would not let Quill read it (another program may be " +
                    "holding it open). It records which folder your notebooks are stored in, and Quill did " +
                    "NOT fall back to settings.json.bak: that is the previous version and may name an older " +
                    "folder. Close whatever is using it and press Try again.");

            // Finding 12, then finding 8: both stop the load BEFORE anything is
            // read, copied or created in the folder.
            var folderStop = CheckConfiguredFolder();
            if (folderStop != null) return FailLoad(LoadIssueKind.FolderNotFound, folderStop);
            KeepFinishedButUnpromotedSave();
            var parkedStop = CheckParkedCopy();
            if (parkedStop != null) return FailLoad(LoadIssueKind.ParkedCopyNewer, parkedStop);

            MigrateFromLegacyIfNeeded();
            bool anySource = SourcePaths().Any(File.Exists);

            // Arm the foreign-write guard with the state we are ACTUALLY reading,
            // so the very first save of the session is checked against it too
            // (#52 — two instances used to overwrite each other's notes silently).
            ArmForeignWriteGuard();

            var notices = new List<string>();
            if (SettingsFromBackup)
                notices.Add((SettingsPrimaryMissing
                                ? "Quill's settings file (settings.json) was not found, so Quill used "
                                : "Quill's settings file (settings.json) could not be read as settings, so Quill used ") +
                            "its backup, settings.json.bak - the previous version. Settings changed since then, " +
                            "and the storage folder if it was changed, may have gone back to what they were.");

            // Same-lineage recovery only: library.json, then the ".bak" that
            // Save rotates beside it. The backup is consulted ONLY when library.json
            // does not PARSE (finding 17, orchestrator default 5): a file that
            // cannot be READ is not a bad file, and answering it with the older
            // backup is how the newer library gets replaced by the older one.
            bool primaryExists = File.Exists(FilePath);
            var primary = Read(FilePath, preserveCorrupt: true, hash: true);
            _landed = primary.Sha is { } sha ? (FilePath, sha, false) : null;   // 78.8
            SafetyCopyPath = primary.SafetyCopy;
            if (primary.Kind == ReadKind.IoError)
                return FailLoad(LoadIssueKind.ReadError, ReadErrorText(FilePath, primary.Error, afterPrimaryFailed: false));
            var lib = primary.Library;
            if (lib == null)
            {
                var bak = Read(FilePath + ".bak", preserveCorrupt: false);
                if (bak.Kind == ReadKind.IoError)
                    return FailLoad(LoadIssueKind.ReadError, ReadErrorText(FilePath + ".bak", bak.Error, afterPrimaryFailed: true, primaryExists: primaryExists));
                if (bak.Library != null)
                {
                    lib = bak.Library;
                    notices.Add(primaryExists
                        ? $"Quill could not read your library file ({FilePath}) as a library, so it opened " +
                          "library.json.bak - the save before the last one. Anything you did after that save is " +
                          "not in what you are looking at. " +
                          (primary.SafetyCopy != null
                              ? $"The file that would not read was kept as {Path.GetFileName(primary.SafetyCopy)} beside it, and the backups folder holds older copies."
                              : "The backups folder holds older copies.")
                        : $"Quill did not find {FilePath}, so it opened library.json.bak instead - the last copy " +
                          "it kept. Anything you did after that save is not in what you are looking at.");
                }
            }

            // The pre-rename / legacy locations hold a DIFFERENT (older) library.
            // Reaching for them is right on a genuine first run at this path, but
            // catastrophic when library.json is sitting right there and merely
            // failed to parse: the user would be shown stale notes, saving would
            // be enabled, and the next autosave would overwrite the real file
            // with them. So only migrate when there is nothing here at all.
            // ...and never under isolation, where "nothing here at all" means an
            // empty scratch folder, not a user who upgraded (#2.0).
            if (lib == null && !primaryExists && !IsIsolated)
            {
                lib = TryRead(Path.Combine(OldAnchorDir, "library.json"), preserveCorrupt: false)
                    ?? TryRead(Path.Combine(OldAnchorDir, "library.json.bak"), preserveCorrupt: false)
                    ?? TryRead(LegacyFilePath, preserveCorrupt: false)
                    ?? TryRead(LegacyFilePath + ".bak", preserveCorrupt: false);
            }

            bool seeded = false;
            if (lib == null)
            {
                // A library exists on disk but every copy failed to parse. Seeding
                // a fresh one here would look like an empty app that then autosaves
                // over the user's real notes, so report failure instead and leave
                // the save gate shut.
                if (anySource)
                    return FailLoad(LoadIssueKind.Unreadable,
                        $"Quill found a library at\n{FilePath}\nbut could not read it or any of its backups.");
                lib = Seed();   // genuine first run: nothing to lose
                seeded = true;
            }

            // One-time automatic recovery: pull in any notebooks that exist in the old
            // location but not in the current central library (this restores notebooks
            // that an earlier version left behind). Runs in the user's normal session
            // where the old location is fully visible.
            //
            // Gated on IsIsolated as well (#2.0). This is the path run 16 caught:
            // it is flag-driven, not File.Exists-driven, so pre-seeding the
            // scratch library.json - the gate that stops MigrateFromLegacyIfNeeded
            // - does not stop it, and three of the user's real notebooks were
            // merged into a scratch gallery that was supposed to be empty. The
            // flag is deliberately NOT set to true here under isolation: nothing
            // was imported, and recording that it was would be a lie the folder
            // carries forward.
            if (!IsIsolated && !Settings.ImportedLegacy)
            {
                var legacy = TryRead(LegacyFilePath, false) ?? TryRead(LegacyFilePath + ".bak", false);
                int added = legacy != null ? Merge(lib, legacy) : 0;
                Settings.ImportedLegacy = true;
                SaveSettings();
                if (added > 0) PendingImportSave = true;
            }

            // Finding 11 (orchestrator default 2): a recording taken when the window
            // closed (or Quill was killed) was never linked to its page. Re-attach
            // any such take to its page by file name; the window saves the result
            // (PendingImportSave is the existing "the load changed the model" flag).
            if (!seeded)
            {
                RecoveredTakes = AudioTakeAdoption.Adopt(lib, Path.Combine(Dir, "audio"));
                if (RecoveredTakes.ChangedModel) PendingImportSave = true;
            }

            LoadNotice = notices.Count == 0 ? null : string.Join("\n\n", notices);
            return lib;
        }
        catch (Exception ex)
        {
            return FailLoad(LoadIssueKind.Other, ex.Message);
        }
    }

    /// <summary>Copies every property of <paramref name="src"/> onto the live
    /// instance the window already holds. The UI is built around a single
    /// Library object — handlers, the op log and the calculator all capture it —
    /// so the loaded state is adopted in place rather than swapped in.</summary>
    public static void AdoptInPlace(Library target, Library src)
    {
        foreach (var p in typeof(Library).GetProperties())
            if (p.CanRead && p.CanWrite) p.SetValue(target, p.GetValue(src));
        _activePage = null;
        InvalidateAllPageCaches();
    }

    /// <summary>Loads a library from an arbitrary file (for the Settings "Import" action).</summary>
    public static Library? LoadFrom(string path) => TryRead(path, false);

    /// <summary>Adds every notebook (and folder) from <paramref name="source"/> that
    /// isn't already in <paramref name="target"/> (matched by Id). Returns how many
    /// notebooks were added.</summary>
    public static int Merge(Library target, Library source)
    {
        int added = 0;
        var have = new HashSet<Guid>(target.Notebooks.Select(n => n.Id));
        foreach (var nb in source.Notebooks)
        {
            if (have.Contains(nb.Id)) continue;
            // deep clone via JSON so the two libraries never share references
            var clone = JsonSerializer.Deserialize<Notebook>(JsonSerializer.Serialize(nb, Opts), Opts);
            if (clone != null)
            {
                InvalidatePages(clone.Sections.SelectMany(s => s.Pages));
                target.Notebooks.Add(clone);
                have.Add(clone.Id);
                added++;
            }
        }
        foreach (var f in source.Folders)
            if (!target.Folders.Contains(f)) target.Folders.Add(f);
        return added;
    }

    /// <summary>Changes the central storage folder, copying the current library and
    /// backups into it. Returns the new folder path.</summary>
    public static void SetDataFolder(string newFolder, Library current)
    {
        // Dir prefers QUILL_DATA_FOLDER, but SettingsPath is always the real
        // anchor - so in a test process this would persist newFolder into the
        // USER'S settings.json while writing the library into the env folder,
        // leaving newFolder empty. The next real launch would then find nothing
        // there, seed a fresh library and autosave it over the top. The env
        // override exists to keep tests away from the user's data; it must not
        // become another route into it.
        if (EnvFolder != null)
        {
            WriteError = "Storage folder cannot be changed while QUILL_DATA_FOLDER is set.";
            return;
        }
        try
        {
            Directory.CreateDirectory(newFolder);
            // The destination may already hold a DIFFERENT library, and the Save
            // below is about to write straight over it — the one write in the app
            // that legitimately replaces somebody else's whole library. Keep a copy.
            var dest = Path.Combine(newFolder, "library.json");
            if (File.Exists(dest))
                try
                {
                    File.Copy(dest, Path.Combine(newFolder,
                        $"library.replaced-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true);
                }
                catch { }
            Settings.DataFolder = newFolder;
            SaveSettings();
            // Re-arm the foreign-write guard against the NEW path. It was holding
            // the old folder's timestamp, which says nothing about this file, so
            // the next save would compare across two unrelated libraries.
            ArmForeignWriteGuard();
            _landed = null;   // what this file holds is not what this window last wrote
            Save(current); // writes the library (and a snapshot) into the new folder
        }
        catch { }
    }

    // One-time copy of the old AppData library (and its backups) into the new
    // central folder. Copy-only: the originals are never deleted.
    private static void MigrateFromLegacyIfNeeded()
    {
        try
        {
            if (File.Exists(FilePath)) return;          // already on the new path
            // An isolated instance (QUILL_DATA_FOLDER) has nothing to migrate
            // FROM: the legacy folders are the real user's (#2.0). This gate used
            // to be File.Exists(FilePath) alone, which a harness satisfied by
            // pre-seeding a library - fine until a SECOND import path turned up
            // that a seeded library does not gate.
            if (IsIsolated) return;

            // prefer the pre-rename Documents\LectureInk library, then the old
            // hidden AppData location
            string srcDir;
            if (File.Exists(Path.Combine(OldAnchorDir, "library.json"))) srcDir = OldAnchorDir;
            else if (File.Exists(LegacyFilePath)) srcDir = LegacyDir;
            else return;                                // nothing to migrate

            var srcFile = Path.Combine(srcDir, "library.json");
            Directory.CreateDirectory(Dir);
            // Copy through a temp and rename. A half-finished File.Copy straight to
            // FilePath leaves a truncated library.json, and Load now (correctly)
            // refuses to fall back to the legacy folder once the primary exists —
            // so a torn copy would lock the user out of a library that is sitting
            // right there, intact, in the old location.
            var seedTmp = FilePath + ".migrating";
            File.Copy(srcFile, seedTmp, true);
            File.Move(seedTmp, FilePath);
            if (File.Exists(srcFile + ".bak"))
                try { File.Copy(srcFile + ".bak", FilePath + ".bak", false); } catch { }

            var srcBackups = Path.Combine(srcDir, "backups");
            if (Directory.Exists(srcBackups))
            {
                Directory.CreateDirectory(BackupDir);
                foreach (var f in Directory.GetFiles(srcBackups, "library-*.json"))
                    try { File.Copy(f, Path.Combine(BackupDir, Path.GetFileName(f)), false); } catch { }
            }
            foreach (var f in Directory.GetFiles(srcDir, "library.recovery-*.json"))
                try { File.Copy(f, Path.Combine(Dir, Path.GetFileName(f)), false); } catch { }
        }
        catch { /* migration is best-effort; the legacy copy stays intact */ }
    }

    private enum ReadKind { Ok, Missing, Unparsable, IoError }
    private readonly record struct ReadOutcome(ReadKind Kind, Library? Library, string? Error, string? SafetyCopy = null, byte[]? Sha = null);

    /// <summary>Reads one library file and says WHY it did not produce a library
    /// (finding 17): <see cref="ReadKind.Missing"/> (no such file),
    /// <see cref="ReadKind.Unparsable"/> (it was read but is not a library: bad
    /// JSON, or a stub such as "{}") or <see cref="ReadKind.IoError"/> (the bytes
    /// could not be read at all). The old TryRead returned null for all three and
    /// the caller answered every null with the older backup.</summary>
    private static ReadOutcome Read(string path, bool preserveCorrupt, bool noteRepairs = true, bool hash = false)
    {
        string text;
        try
        {
            if (!File.Exists(path)) return new ReadOutcome(ReadKind.Missing, null, null);
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            return new ReadOutcome(ReadKind.IoError, null, $"{ex.GetType().Name}: {ex.Message}");
        }
        try
        {
            var lib = JsonSerializer.Deserialize<Library>(text, Opts);
            if (lib == null) return new ReadOutcome(ReadKind.Unparsable, null, "the file is empty or null");
            // A page size carried over from an earlier session (an extreme value, an
            // overflow once converted to world units) is repaired in memory, loudly,
            // so it can neither draw wrongly nor stop the first save.
            var loadRepairs = RepairCheap(lib);   // (a different name from Save's local on purpose: SaveRepairProof's `silent` control matches Save's line by its text)
            if (noteRepairs) NoteRepairs(loadRepairs, "on load");
            byte[]? sha = hash ? ShaOfUtf8(text) : null;
            if (lib.Notebooks.Count > 0) return new ReadOutcome(ReadKind.Ok, lib, null, Sha: sha);
            // Zero notebooks is AMBIGUOUS: either the user really deleted the
            // last one, or the file is a stub ("{}", "null", a truncated write)
            // that merely deserialises to defaults. Treating both as a failure
            // locked the user out of their own app after deleting the last
            // notebook. Only a document that actually carries a "Notebooks"
            // array is a deliberate empty library; anything else still falls
            // through to the backups so a stub can never mask real notes.
            return HasNotebooksArray(text)
                ? new ReadOutcome(ReadKind.Ok, lib, null, Sha: sha)
                : new ReadOutcome(ReadKind.Unparsable, null, "no Notebooks array");
        }
        catch (Exception ex)
        {
            // corrupted file: preserve it for inspection without clobbering the
            // good ".bak" that Save keeps, then let the caller fall back. Only a
            // file that was READ and did not parse is "corrupt"; a read error never
            // reaches here.
            return new ReadOutcome(ReadKind.Unparsable, null, ex.Message,
                                   preserveCorrupt ? PreserveCorruptCopy(path) : null);
        }
    }

    /// <summary>Follow-up (round 3 minor 3, pre-existing on main; ORCHESTRATOR DEFAULT, not the owner's words): the safety
    /// copy of a library.json that was read and did not parse. It used to be <c>File.Copy(path, path + ".corrupt", true)</c>,
    /// made at the "could not open your library" stop BEFORE the user chose anything, replacing any earlier
    /// library.json.corrupt, while the veil said "Nothing has been changed on disk". Now: a copy is NEVER written over an
    /// existing file (<c>overwrite: false</c>; a name that is taken gets a dated one), a file whose bytes are already kept
    /// under a .corrupt name is not copied again (so Try again on the same stop adds nothing), and the veil and the
    /// message say a safety copy was made and name it (<see cref="SafetyCopyPath"/>). Returns the path of the copy that
    /// holds these bytes, or null when none could be made (nothing is then claimed).</summary>
    private static string? PreserveCorruptCopy(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path)!;
            var name = Path.GetFileName(path) + ".corrupt";
            var first = Path.Combine(dir, name);
            var bytes = File.ReadAllBytes(path);
            foreach (var existing in Directory.GetFiles(dir, name + "*"))
                if (new FileInfo(existing).Length == bytes.Length &&
                    File.ReadAllBytes(existing).AsSpan().SequenceEqual(bytes))
                    return existing;
            var target = File.Exists(first) ? NextFreeCorruptName(dir, name) : first;
            File.Copy(path, target, false);
            return target;
        }
        catch { return null; }
    }

    private static string NextFreeCorruptName(string dir, string name)
    {
        var stamp = $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}";
        var candidate = Path.Combine(dir, stamp);
        for (int i = 2; File.Exists(candidate) && i < 1000; i++)
            candidate = Path.Combine(dir, $"{stamp}-{i}");
        return candidate;
    }

    /// <summary>The safety copy the last <see cref="Load"/> made (or found already kept) of an unparsable library.json,
    /// or null. Set before the user is asked anything, so the veil can say so truthfully.</summary>
    public static string? SafetyCopyPath { get; private set; }

    private static string SafetyCopyNote() => SafetyCopyPath == null ? "" :
        "\n\nQuill has not changed or removed any of your files. It kept a safety copy of the unreadable library.json beside it, " +
        $"named {Path.GetFileName(SafetyCopyPath)}; an earlier safety copy is never replaced.";

    private static Library? TryRead(string path, bool preserveCorrupt) => Read(path, preserveCorrupt).Library;

    /// <summary>True when the JSON really is a library document carrying a
    /// Notebooks array — as opposed to a stub that just happens to deserialise
    /// into a Library with all-default values.</summary>
    private static bool HasNotebooksArray(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("Notebooks", out var el) &&
                   el.ValueKind == JsonValueKind.Array;
        }
        catch { return false; }
    }

    // Last time WE wrote library.json — used to notice external changes (sync
    // clients, other machines) before overwriting them (#52).
    private static DateTime _lastOwnWriteUtc = DateTime.MinValue;
    private static long _lastOwnLength = -1;

    /// <summary>78.8: takes library.json as it is on disk now for this window's own.</summary>
    private static void ArmForeignWriteGuard()
    {
        try
        {
            var f = new FileInfo(FilePath);
            _lastOwnWriteUtc = f.Exists ? f.LastWriteTimeUtc : DateTime.MinValue;
            _lastOwnLength = f.Exists ? f.Length : -1;
        }
        catch { _lastOwnWriteUtc = DateTime.MinValue; _lastOwnLength = -1; }
    }

    // 78.8: the content this window read from, or last put into, library.json, as a hash.
    // A save that would write exactly that again has nothing new in it. ByUs: this window
    // wrote it, so it may hold work that is in no other file.
    private static (string Path, byte[] Sha, bool ByUs)? _landed;

    private static bool IsLanded(byte[] sha) =>
        _landed is { } l && string.Equals(l.Path, FilePath, StringComparison.OrdinalIgnoreCase) && l.Sha.AsSpan().SequenceEqual(sha);

    private static byte[] ShaOf(SaveBytes json)
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var part in json.AsReadOnlySequence()) h.AppendData(part.Span);
        return h.GetHashAndReset();
    }

    private static byte[] ShaOfFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return System.Security.Cryptography.SHA256.HashData(fs);
    }

    private static byte[] ShaOfUtf8(string text)
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var enc = System.Text.Encoding.UTF8.GetEncoder();
        var buf = new byte[System.Text.Encoding.UTF8.GetMaxByteCount(16 * 1024)];
        for (int i = 0; i < text.Length;)
        {
            int n = Math.Min(16 * 1024, text.Length - i);
            int got = enc.GetBytes(text.AsSpan(i, n), buf, flush: i + n == text.Length);
            h.AppendData(buf, 0, got);
            i += n;
        }
        return h.GetHashAndReset();
    }
    private static readonly object _writeLock = new();

    private static Task _lastWrite = Task.CompletedTask;

    // Hard gate on every write of library.json. Startup shows the window before
    // the library has loaded, so until a window has adopted a REAL library there
    // is nothing in memory worth persisting — and after a failed load the gate
    // stays shut forever, which is what stops an autosave from replacing notes
    // we merely failed to parse (#roadmap).
    private static bool _savingEnabled;
    public static bool SavingEnabled => _savingEnabled;
    public static void EnableSaving() => _savingEnabled = true;

    // =======================================================================
    // NON-FINITE NUMBERS  (cloud data-safety audit, finding 1)
    // =======================================================================
    // System.Text.Json refuses to WRITE NaN or Infinity. Save used to swallow that
    // exception with a bare "return" - no WriteError, no log - so one bad double
    // anywhere in the model (the Artboard box's "∞" parsed as +Infinity; a
    // NotebookPanel height of NaN after a tap on its grip) stopped EVERY later
    // save, the close save and the op log included, for the rest of the session,
    // with nothing on screen. Now:
    //   * the cheap, always-on repairs (page sizes, the library's own settings
    //     doubles) run before every serialise, so the common cases never reach
    //     the catch at all;
    //   * a serialise failure is logged, repaired by a reflection walk over the
    //     WHOLE model (only ever run on the failure path), and retried;
    //   * if it still cannot be serialised, WriteError says so - never silence.
    // A repair is reported through <see cref="RepairNotice"/> and crash.log, with
    // the field's path, so the owner is told and the file stays savable.

    /// <summary>Non-null once this session has repaired invalid numbers in the
    /// model (on load or on save). Sticky: unlike <see cref="WriteError"/>, which the
    /// next successful write clears, a repair is information the user has to be
    /// able to see after the save that did it has already succeeded.</summary>
    public static string? RepairNotice { get; private set; }

    private static string? _serializeError;

    private static readonly Dictionary<string, DateTime> _loggedAt = new();

    /// <summary>For a catch on a path that runs every autosave: the same problem is
    /// written once, then again no sooner than five minutes later, so a standing
    /// fault cannot fill crash.log at one line per 1.5 s.</summary>
    public static void LogProblemOnce(string key, string msg)
    {
        lock (_loggedAt)
        {
            if (_loggedAt.TryGetValue(key, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(5)) return;
            _loggedAt[key] = DateTime.UtcNow;
        }
        LogProblem(msg);
    }

    /// <summary>For the window: a line in crash.log about something the wave
    /// recovered or left alone (a take it did not attach). Swallows its own errors.</summary>
    public static void LogNote(string msg) => LogProblem(msg);

    private static void LogProblem(string msg)
    {
        // A load that failed closed must not create anything: for "folder not found"
        // the CreateDirectory below would CREATE the very folder the stop is about.
        if (LoadFailed) return;
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }

    // ASCII on purpose: under ICU even the invariant culture spells infinity with
    // the infinity sign, which would put a character in crash.log that the next
    // reader cannot grep for.
    private static string Fmt(double v) =>
        double.IsNaN(v) ? "NaN" :
        double.IsPositiveInfinity(v) ? "Infinity" :
        double.IsNegativeInfinity(v) ? "-Infinity" :
        v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly System.Reflection.PropertyInfo[] LibraryDoubleProps =
        typeof(Library).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(double) && p.CanRead && p.CanWrite &&
                        p.GetIndexParameters().Length == 0)
            .ToArray();

    /// <summary>The library's own double SETTINGS (panel size, window placement,
    /// eraser size...) back to the shipped default when not finite. Cheap: about
    /// fifteen properties. Also run by <see cref="PersistSettings"/>, which
    /// serialises them into settings.json.</summary>
    private static void RepairLibraryDoubles(Library lib, List<string> into)
    {
        Library? fresh = null;
        foreach (var p in LibraryDoubleProps)
        {
            double v = (double)p.GetValue(lib)!;
            if (double.IsFinite(v)) continue;
            fresh ??= new Library();
            double d = (double)p.GetValue(fresh)!;
            if (!double.IsFinite(d)) d = 0;
            p.SetValue(lib, d);
            into.Add($"Library.{p.Name} {Fmt(v)} -> {Fmt(d)}");
        }
    }

    /// <summary>The always-on repairs: page sizes and the library's settings
    /// doubles. Walks pages, never strokes, so it is free next to the serialise.</summary>
    private static List<string> RepairCheap(Library lib)
    {
        var r = new List<string>();
        RepairLibraryDoubles(lib, r);
        foreach (var nb in lib.Notebooks)
        {
            if (nb?.Sections == null) continue;
            foreach (var sec in nb.Sections)
            {
                if (sec?.Pages == null) continue;
                foreach (var pg in sec.Pages)
                {
                    if (pg == null) continue;
                    var what = PageSizes.Repair(pg);
                    if (what != null)
                    {
                        InvalidatePage(pg);
                        r.Add($"{nb.Name} / {sec.Name} / {pg.Name} ({pg.Id}): {what}");
                    }
                }
            }
        }
        return r;
    }

    /// <summary>Records and announces repairs: crash.log gets every line, the
    /// user gets <see cref="RepairNotice"/> naming the first. Does nothing for an
    /// empty list.</summary>
    private static void NoteRepairs(List<string> repairs, string when)
    {
        if (repairs.Count == 0) return;
        foreach (var line in repairs) LogProblem($"library repair ({when}): {line}");
        RepairNotice = $"Quill repaired {repairs.Count} invalid number(s) in your notes ({when}) " +
                       $"so they could be saved - for example {repairs[0]}. Details are in crash.log.";
    }

    /// <summary>The failure path of <see cref="Save"/>: log why, repair every
    /// non-finite number in the whole model, serialise again. Returns false (with
    /// WriteError set) only if the model STILL cannot be serialised.</summary>
    private static bool RecoverFromSerializeFailure(Library lib, Exception ex, List<string> repairs, out SaveBytes json)
    {
        LogProblem($"library save: the library could not be serialised ({ex.GetType().Name}: {ex.Message}); " +
                   "repairing non-finite numbers and trying again");
        try { repairs.AddRange(RepairEverything(lib)); }
        catch (Exception walkEx) { LogProblem($"library save: the repair walk itself failed ({walkEx.GetType().Name}: {walkEx.Message})"); }
        InvalidateAllPageCaches(forceFullNextSave: true);
        PersistSettings(lib);
        try
        {
            json = SerializeForSave(lib);
            _serializeError = null;
            return true;
        }
        catch (Exception ex2)
        {
            LogProblem($"library save: STILL could not be serialised after the repair ({ex2.GetType().Name}: {ex2.Message}). " +
                       "Nothing was written; library.json keeps its last good content.");
            _serializeError = "Quill could not save your notes: they contain data that cannot be written " +
                              $"({ex2.Message}). Nothing new has reached library.json; see crash.log.";
            json = null!;
            return false;
        }
    }

    // ---- the whole-model walk (failure path only) --------------------------
    private enum NumKind { Double, Float, NullableDouble, NullableFloat, Struct, Child }

    /// <summary>A struct of the app's own (CanvasPoint: a vanishing point is a
    /// pair of doubles) that the walk must open up. Everything under System.* (Guid,
    /// DateTime, JsonElement, Nullable...) and every primitive or enum is left alone.</summary>
    private static bool IsWalkableStruct(Type t) =>
        t.IsValueType && !t.IsPrimitive && !t.IsEnum && !(t.Namespace ?? "").StartsWith("System", StringComparison.Ordinal);

    private sealed record NumProp(System.Reflection.PropertyInfo Info, NumKind Kind, object? Default);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, NumProp[]> NumProps = new();

    private static NumProp[] NumPropsOf(Type t) => NumProps.GetOrAdd(t, static type =>
    {
        object? fresh = null;
        try { fresh = Activator.CreateInstance(type); } catch { }
        var list = new List<NumProp>();
        foreach (var pi in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            // Settable, readable, not [JsonIgnore]d: exactly the properties the
            // serialiser writes AND this walk can repair. A computed getter has no
            // setter, so it is never called here.
            if (!pi.CanRead || !pi.CanWrite || pi.GetIndexParameters().Length != 0) continue;
            var ign = (JsonIgnoreAttribute?)Attribute.GetCustomAttribute(pi, typeof(JsonIgnoreAttribute));
            if (ign != null && ign.Condition == JsonIgnoreCondition.Always) continue;
            var pt = pi.PropertyType;
            NumKind kind;
            if (pt == typeof(double)) kind = NumKind.Double;
            else if (pt == typeof(float)) kind = NumKind.Float;
            else if (pt == typeof(double?)) kind = NumKind.NullableDouble;
            else if (pt == typeof(float?)) kind = NumKind.NullableFloat;
            else if (IsWalkableStruct(Nullable.GetUnderlyingType(pt) ?? pt)) kind = NumKind.Struct;
            else if (pt.IsValueType || pt == typeof(string)) continue;   // Guid, enums, JsonElement...
            else kind = NumKind.Child;
            object? def = null;
            if (kind != NumKind.Child && fresh != null)
                try { def = pi.GetValue(fresh); } catch { }
            list.Add(new NumProp(pi, kind, def));
        }
        return list.ToArray();
    });

    private sealed class NumberRepairWalk
    {
        private const int MaxReported = 40;
        private readonly List<(string Name, int Index)> _path = new();
        public readonly List<string> Repairs = new();
        public int Count;

        private string PathText(string tail)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var (name, index) in _path)
            {
                if (name.Length > 0) { if (sb.Length > 0) sb.Append('.'); sb.Append(name); }
                else sb.Append('[').Append(index).Append(']');
            }
            if (tail.Length > 0) { if (sb.Length > 0) sb.Append('.'); sb.Append(tail); }
            return sb.ToString();
        }

        private void Record(string prop, double was, string now)
        {
            Count++;
            if (Repairs.Count < MaxReported) Repairs.Add($"{PathText(prop)} {Fmt(was)} -> {now}");
        }

        public void Walk(object? o, int depth = 0)
        {
            if (o == null || depth > 40) return;
            if (o is System.Collections.IDictionary dict)
            {
                foreach (var v in dict.Values)
                    if (v != null && v is not string && !v.GetType().IsValueType) Walk(v, depth + 1);
                return;
            }
            if (o is System.Collections.IList list) { WalkList(list, depth); return; }
            foreach (var p in NumPropsOf(o.GetType()))
            {
                switch (p.Kind)
                {
                    case NumKind.Double:
                    {
                        double v = (double)p.Info.GetValue(o)!;
                        if (double.IsFinite(v)) break;
                        double d = p.Default is double dd && double.IsFinite(dd) ? dd : 0;
                        p.Info.SetValue(o, d);
                        Record(p.Info.Name, v, Fmt(d));
                        break;
                    }
                    case NumKind.Float:
                    {
                        float v = (float)p.Info.GetValue(o)!;
                        if (float.IsFinite(v)) break;
                        float d = p.Default is float ff && float.IsFinite(ff) ? ff : 0f;
                        p.Info.SetValue(o, d);
                        Record(p.Info.Name, v, Fmt(d));
                        break;
                    }
                    case NumKind.NullableDouble:
                    {
                        if (p.Info.GetValue(o) is double v && !double.IsFinite(v))
                        {
                            p.Info.SetValue(o, null);
                            Record(p.Info.Name, v, "null");
                        }
                        break;
                    }
                    case NumKind.NullableFloat:
                    {
                        if (p.Info.GetValue(o) is float v && !float.IsFinite(v))
                        {
                            p.Info.SetValue(o, null);
                            Record(p.Info.Name, v, "null");
                        }
                        break;
                    }
                    case NumKind.Struct:
                    {
                        // A struct comes back from GetValue as a boxed COPY: repair the
                        // copy, then write it back, or the repair is thrown away.
                        var box = p.Info.GetValue(o);
                        if (box == null) break;
                        int before = Count;
                        _path.Add((p.Info.Name, -1));
                        Walk(box, depth + 1);
                        _path.RemoveAt(_path.Count - 1);
                        if (Count != before) p.Info.SetValue(o, box);
                        break;
                    }
                    default:
                    {
                        var child = p.Info.GetValue(o);
                        if (child == null) break;
                        _path.Add((p.Info.Name, -1));
                        Walk(child, depth + 1);
                        _path.RemoveAt(_path.Count - 1);
                        break;
                    }
                }
            }
        }

        private void WalkList(System.Collections.IList list, int depth)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var it = list[i];
                if (it is double dv)
                {
                    if (double.IsFinite(dv)) continue;
                    _path.Add(("", i)); list[i] = 0.0; Record("", dv, "0"); _path.RemoveAt(_path.Count - 1);
                }
                else if (it is float fv)
                {
                    if (float.IsFinite(fv)) continue;
                    _path.Add(("", i)); list[i] = 0f; Record("", fv, "0"); _path.RemoveAt(_path.Count - 1);
                }
                else if (it != null && it is not string)
                {
                    if (it.GetType().IsValueType)
                    {
                        // List<CanvasPoint> (a perspective grid's vanishing points): the
                        // element is a boxed copy, repair it and write it back.
                        if (!IsWalkableStruct(it.GetType())) continue;
                        int before = Count;
                        _path.Add(("", i));
                        Walk(it, depth + 1);
                        _path.RemoveAt(_path.Count - 1);
                        if (Count != before) list[i] = it;
                    }
                    else
                    {
                        _path.Add(("", i));
                        Walk(it, depth + 1);
                        _path.RemoveAt(_path.Count - 1);
                    }
                }
            }
        }
    }

    /// <summary>Every non-finite double or float anywhere in the library back to
    /// the property's shipped default (0 when that is not finite either; a
    /// nullable is cleared to null), plus the cheap repairs. Slow on a 50 MB
    /// library, so only the serialise-failure path calls it.</summary>
    private static List<string> RepairEverything(Library lib)
    {
        var r = RepairCheap(lib);
        var walk = new NumberRepairWalk();
        walk.Walk(lib);
        r.AddRange(walk.Repairs);
        if (walk.Count > walk.Repairs.Count)
            r.Add($"... and {walk.Count - walk.Repairs.Count} more numbers repaired the same way");
        return r;
    }

    public static bool Save(Library lib)
    {
        if (!_savingEnabled) return false;
        var repairs = RepairCheap(lib);
        PersistSettings(lib);
        // Serialise on the caller's (UI) thread so the model can't mutate
        // mid-write, then push the actual file IO to a worker (#52). Straight to
        // pooled UTF-8 chunks (speed round 2, step 4, F7a) so a 51 MB save no
        // longer allocates a ~102 MB LOH UTF-16 string and re-encodes it on disk.
        SaveBytes json;
        try { json = SerializeForSave(lib); _serializeError = null; }
        catch (Exception ex)
        {
            // Never crash the app on save - and never be SILENT about it either:
            // this catch used to be a bare "return", which turned one bad number
            // into a session in which nothing was ever saved again.
            if (!RecoverFromSerializeFailure(lib, ex, repairs, out json)) return false;   // SAVE-RECOVERY
        }
        NoteRepairs(repairs, "on save");
        // Stage 0 op log: diff against the shadow and append change ops (#collab).
        // Pass the already-serialised UTF-8 chunks so SyncLog hashes elements in
        // one scan instead of serialising the whole library a second time.
        try { SyncLog.OnSaved(lib, Opts.Converters.Count == 0 ? json.AsReadOnlySequence() : default); }
        catch (Exception ex)
        {
            LogProblemOnce("SyncLog.OnSaved", $"op log (SyncLog.OnSaved) failed, the save itself goes on: {ex.GetType().Name}: {ex.Message}");
        }
        EnqueueWrite(json);
        return true;
    }

    // ---- pooled UTF-8 snapshot buffer (speed round 2, step 4, F7a) ------------------
    // Replaces the ~102 MB UTF-16 string (LOH + gen 2 GC) and the StreamWriter
    // UTF-16 -> UTF-8 re-encode on every library save. Utf8JsonWriter writes directly
    // into 64 KB chunks (below the 85 KB .NET LOH threshold) held in a bounded pool
    // (capped at 64 MB). The bytes written to disk are byte-identical to
    // JsonSerializer.Serialize(lib, Opts) + new StreamWriter(fs) (UTF-8, no BOM).
    //
    // OWNERSHIP: SerializeForSave returns a fresh snapshot; EnqueueWrite takes
    // ownership and releases any superseded pending snapshot; WriterLoop releases
    // each snapshot in finally after WriteAll finishes (including TrySnapshot).
    // A released snapshot throws ObjectDisposedException if read or written again.
    internal sealed class SaveBytes : IBufferWriter<byte>, IDisposable
    {
        internal const int ChunkSize = 64 * 1024;           // < 85 KB LOH threshold
        private const int MaxPooledChunks = 1024;           // at most 64 MB kept pooled
        private static readonly Stack<byte[]> _free = new();
        private static int _outstanding;
        private static readonly UTF8Encoding StrictUtf8NoBom = new(false, true);

        /// <summary>Pooled chunks currently checked out (0 when idle; verified by SaveCostProof).</summary>
        internal static int Outstanding => Volatile.Read(ref _outstanding);
        internal static int Pooled { get { lock (_free) return _free.Count; } }

        private readonly List<(byte[] Buf, int Used)> _parts = new();
        private byte[]? _cur;
        private int _curUsed;
        private int _rentedCount;
        private long _length;
        private int _released;

        public long Length => _length;

        internal static SaveBytes FromString(string text)
        {
            var b = new SaveBytes();
            try
            {
                int maxBytes = StrictUtf8NoBom.GetMaxByteCount(text.Length);
                if (maxBytes > 0)
                {
                    var span = b.GetSpan(maxBytes);
                    int written = StrictUtf8NoBom.GetBytes(text, span);
                    b.Advance(written);
                }
                return b;
            }
            catch { b.Release(); throw; }
        }

        private void ThrowIfReleased()
        {
            if (Volatile.Read(ref _released) != 0) throw new ObjectDisposedException(nameof(SaveBytes));
        }

        private byte[] RentStandard()
        {
            byte[]? a = null;
            lock (_free) { if (_free.Count > 0) a = _free.Pop(); }
            Interlocked.Increment(ref _outstanding);
            _rentedCount++;
            return a ?? new byte[ChunkSize];
        }

        private void ReturnStandard(byte[] buf)
        {
            lock (_free)
            {
                if (_free.Count < MaxPooledChunks) _free.Push(buf);
            }
            Interlocked.Decrement(ref _outstanding);
            _rentedCount--;
        }

        private void EnsureCapacity(int sizeHint)
        {
            ThrowIfReleased();
            if (sizeHint < 0) throw new ArgumentOutOfRangeException(nameof(sizeHint));
            int need = sizeHint == 0 ? 1 : sizeHint;
            if (_cur != null && _cur.Length - _curUsed >= need) return;
            if (_cur != null)
            {
                if (_curUsed > 0) _parts.Add((_cur, _curUsed));
                else if (_cur.Length == ChunkSize) ReturnStandard(_cur);
                _cur = null;
                _curUsed = 0;
            }
            _cur = need <= ChunkSize ? RentStandard() : new byte[need];
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _cur.AsMemory(_curUsed);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureCapacity(sizeHint);
            return _cur.AsSpan(_curUsed);
        }

        public void Advance(int count)
        {
            ThrowIfReleased();
            if (count < 0 || _cur == null || _curUsed + count > _cur.Length)
                throw new ArgumentOutOfRangeException(nameof(count));
            _curUsed += count;
            _length += count;
        }

        internal void WriteByte(byte b)
        {
            var span = GetSpan(1);
            span[0] = b;
            Advance(1);
        }

        /// <summary>Copies raw UTF-8 bytes directly into pooled 64 KB SOH chunks
        /// (speed round 2, step F7b), avoiding LOH allocations when splicing cached pages.</summary>
        internal void WriteBytes(ReadOnlySpan<byte> src)
        {
            ThrowIfReleased();
            int offset = 0;
            while (offset < src.Length)
            {
                if (_cur == null || _curUsed == _cur.Length)
                {
                    if (_cur != null && _curUsed > 0) _parts.Add((_cur, _curUsed));
                    _cur = RentStandard();
                    _curUsed = 0;
                }
                int space = _cur.Length - _curUsed;
                int take = Math.Min(space, src.Length - offset);
                src.Slice(offset, take).CopyTo(_cur.AsSpan(_curUsed, take));
                _curUsed += take;
                _length += take;
                offset += take;
            }
        }

        internal ReadOnlyMemory<byte> FirstChunkMemory()
        {
            ThrowIfReleased();
            for (int i = 0; i < _parts.Count; i++)
            {
                var (buf, used) = _parts[i];
                if (used > 0) return new ReadOnlyMemory<byte>(buf, 0, used);
            }
            if (_cur != null && _curUsed > 0) return new ReadOnlyMemory<byte>(_cur, 0, _curUsed);
            return ReadOnlyMemory<byte>.Empty;
        }

        /// <summary>Writes every byte in order to the destination stream.</summary>
        internal void WriteTo(Stream dest)
        {
            ThrowIfReleased();
            for (int i = 0; i < _parts.Count; i++)
            {
                var (buf, used) = _parts[i];
                if (used > 0) dest.Write(buf, 0, used);
            }
            if (_cur != null && _curUsed > 0)
                dest.Write(_cur, 0, _curUsed);
        }

        private sealed class ChunkSegment : ReadOnlySequenceSegment<byte>
        {
            public ChunkSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

            public ChunkSegment Append(ReadOnlyMemory<byte> memory)
            {
                var next = new ChunkSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
                Next = next;
                return next;
            }
        }

        /// <summary>Zero-copy multi-segment view over the written UTF-8 chunks
        /// (used by SyncLog.OnSaved while the snapshot is still owned by Save).</summary>
        internal ReadOnlySequence<byte> AsReadOnlySequence()
        {
            ThrowIfReleased();
            ChunkSegment? first = null, last = null;
            for (int i = 0; i < _parts.Count; i++)
            {
                var (buf, used) = _parts[i];
                if (used <= 0) continue;
                var mem = new ReadOnlyMemory<byte>(buf, 0, used);
                if (first == null) first = last = new ChunkSegment(mem);
                else last = last!.Append(mem);
            }
            if (_cur != null && _curUsed > 0)
            {
                var mem = new ReadOnlyMemory<byte>(_cur, 0, _curUsed);
                if (first == null) first = last = new ChunkSegment(mem);
                else last = last!.Append(mem);
            }
            return first == null
                ? ReadOnlySequence<byte>.Empty
                : new ReadOnlySequence<byte>(first, 0, last!, last!.Memory.Length);
        }

        internal byte[] ToArray()
        {
            ThrowIfReleased();
            var all = new byte[_length];
            int at = 0;
            for (int i = 0; i < _parts.Count; i++)
            {
                var (buf, used) = _parts[i];
                if (used > 0) { Buffer.BlockCopy(buf, 0, all, at, used); at += used; }
            }
            if (_cur != null && _curUsed > 0)
                Buffer.BlockCopy(_cur, 0, all, at, _curUsed);
            return all;
        }

        /// <summary>Returns pooled chunks to the pool. Safe to call more than once.</summary>
        internal void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            if (_rentedCount > 0)
            {
                lock (_free)
                {
                    for (int i = 0; i < _parts.Count; i++)
                    {
                        var buf = _parts[i].Buf;
                        if (buf.Length == ChunkSize && _free.Count < MaxPooledChunks) _free.Push(buf);
                    }
                    if (_cur != null && _cur.Length == ChunkSize && _free.Count < MaxPooledChunks)
                        _free.Push(_cur);
                }
                Interlocked.Add(ref _outstanding, -_rentedCount);
                _rentedCount = 0;
            }
            _parts.Clear();
            _cur = null;
            _curUsed = 0;
            _length = 0;
        }

        public void Dispose() => Release();
    }

    // ---- Per-page UTF-8 save cache (speed round 2, step F7b, Option A) --------
    // Strictly in-memory; zero file-format change. The active page is ALWAYS
    // re-serialised; non-active pages are cached as exact UTF-8 JSON bytes and
    // invalidated centrally through SetActivePage / InvalidatePage / InvalidatePages
    // / InvalidateAllPageCaches. Whenever anything is uncertain (no active page set,
    // RecoverFromSerializeFailure, SyncLog.MergeForeign, custom Opts.Converters,
    // indented writer, or non-default encoder), SerializeForSave falls back to a
    // full cold serialisation.
    private static NotePage? _activePage;
    private static WeakReference<Library>? _cachedLib;
    private static long _cacheEpoch = 1;
    private static bool _forceFullNextSave;

    private static ArrayBufferWriter<byte> _pageScratch = new(64 * 1024);
    private static Utf8JsonWriter? _pageWriter;
    private const int MaxRetainedPageScratchBytes = 4 * 1024 * 1024;

    private sealed class IncrementalSaveContext
    {
        public readonly SaveBytes Target;
        public readonly NotePage ActivePage;
        public readonly long Epoch;
        public readonly HashSet<NotePage> RebuiltPages = new();
        public int CachedHits;
        public int RebuiltCount;

        public IncrementalSaveContext(SaveBytes target, NotePage activePage, long epoch)
        {
            Target = target;
            ActivePage = activePage;
            Epoch = epoch;
        }
    }

    [ThreadStatic]
    private static IncrementalSaveContext? _saveCtx;

    private sealed class LastSaveIncrementalInfo
    {
        public readonly Library Lib;
        public readonly long ByteLength;
        public readonly ReadOnlyMemory<byte> FirstChunk;
        public readonly HashSet<NotePage> RebuiltPages;

        public LastSaveIncrementalInfo(Library lib, long byteLength, ReadOnlyMemory<byte> firstChunk,
            HashSet<NotePage> rebuiltPages)
        {
            Lib = lib;
            ByteLength = byteLength;
            FirstChunk = firstChunk;
            RebuiltPages = rebuiltPages;
        }
    }

    private static LastSaveIncrementalInfo? _lastSaveInfo;

    internal static int LastSaveCachedPages { get; private set; }
    internal static int LastSaveRebuiltPages { get; private set; }
    internal static bool LastSaveUsedIncremental { get; private set; }

    /// <summary>Registers the currently open page so incremental saves ALWAYS
    /// re-serialise it and never rely on per-edit dirty flags for active-page edits.
    /// Switching away from a previous active page marks that outgoing page dirty so
    /// any unsaved view/RefFrame/flush state from its visit is picked up on the next save.</summary>
    public static void SetActivePage(NotePage? page)
    {
        var prev = _activePage;
        if (prev != null && !ReferenceEquals(prev, page))
            prev.InvalidateSaveCache();
        _activePage = page;
        if (page != null)
            page.InvalidateSaveCache();
    }

    /// <summary>Central invalidation for a single page whose model was mutated
    /// while it may not be the active page.</summary>
    public static void InvalidatePage(NotePage? page)
    {
        page?.InvalidateSaveCache();
    }

    /// <summary>Central invalidation for a set of pages (e.g. delete, restore,
    /// merge, reorder, PDF import).</summary>
    public static void InvalidatePages(IEnumerable<NotePage>? pages)
    {
        if (pages == null) return;
        foreach (var pg in pages) pg?.InvalidateSaveCache();
    }

    /// <summary>Central whole-library cache invalidation (O(1) epoch bump).
    /// When <paramref name="forceFullNextSave"/> is true (used by
    /// <see cref="RecoverFromSerializeFailure"/> and <see cref="SyncLog.MergeForeign"/>),
    /// the next save falls back to a full cold serialisation.</summary>
    public static void InvalidateAllPageCaches(bool forceFullNextSave = false)
    {
        _cacheEpoch++;
        if (forceFullNextSave) _forceFullNextSave = true;
    }

    internal static bool TryConsumeIncrementalInfo(
        Library lib, in ReadOnlySequence<byte> libraryUtf8, out HashSet<NotePage>? rebuiltPages)
    {
        var info = _lastSaveInfo;
        _lastSaveInfo = null;
        if (info != null && ReferenceEquals(info.Lib, lib) &&
            !libraryUtf8.IsEmpty && libraryUtf8.Length == info.ByteLength &&
            libraryUtf8.First.Equals(info.FirstChunk))
        {
            rebuiltPages = info.RebuiltPages;
            return true;
        }
        rebuiltPages = null;
        return false;
    }

    private sealed class PagesListConverter : JsonConverter<List<NotePage>>
    {
        public override List<NotePage>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException("Incremental save converter is write-only.");

        public override void Write(Utf8JsonWriter writer, List<NotePage> value, JsonSerializerOptions options)
        {
            var ctx = _saveCtx ?? throw new InvalidOperationException("No active incremental save context.");
            writer.WriteStartArray();
            writer.Flush();
            for (int i = 0; i < value.Count; i++)
            {
                if (i > 0) ctx.Target.WriteByte((byte)',');
                var pg = value[i];
                if (pg == null)
                {
                    ctx.Target.WriteBytes("null"u8);
                    continue;
                }
                ReadOnlySpan<byte> bytes = GetOrSerializePageUtf8(pg, ctx);
                ctx.Target.WriteBytes(bytes);
            }
            writer.WriteEndArray();
        }
    }

    private static readonly JsonSerializerOptions IncrementalOpts = CreateIncrementalOpts();

    private static JsonSerializerOptions CreateIncrementalOpts()
    {
        var o = new JsonSerializerOptions { WriteIndented = false };
        o.Converters.Add(new PagesListConverter());
        return o;
    }

    private static ReadOnlySpan<byte> GetOrSerializePageUtf8(NotePage pg, IncrementalSaveContext ctx)
    {
        bool isActive = ReferenceEquals(pg, ctx.ActivePage);
        if (!isActive && !pg._saveCacheDirty && pg._saveCacheEpoch == ctx.Epoch &&
            pg._saveCacheBuf != null && pg._saveCacheLen > 0)
        {
            ctx.CachedHits++;
            return pg._saveCacheBuf.AsSpan(0, pg._saveCacheLen);
        }

        _pageScratch.Clear();
        if (_pageWriter == null)
            _pageWriter = new Utf8JsonWriter(_pageScratch, SaveWriterOptions());
        else
            _pageWriter.Reset(_pageScratch);
        JsonSerializer.Serialize(_pageWriter, pg, Opts);
        _pageWriter.Flush();
        var written = _pageScratch.WrittenSpan;

        StorePageCache(pg, written, ctx.Epoch);
        ctx.RebuiltPages.Add(pg);
        ctx.RebuiltCount++;
        return pg._saveCacheBuf.AsSpan(0, pg._saveCacheLen);
    }

    private static void StorePageCache(NotePage pg, ReadOnlySpan<byte> utf8, long epoch)
    {
        int len = utf8.Length;
        byte[]? buf = pg._saveCacheBuf;
        if (buf == null || buf.Length < len || (buf.Length > 4096 && buf.Length > len * 2))
        {
            int cap = len < 256 ? Math.Max(len, 64) : len + (len >> 3);
            buf = new byte[cap];
            pg._saveCacheBuf = buf;
        }
        utf8.CopyTo(buf);
        pg._saveCacheLen = len;
        pg._saveCacheEpoch = epoch;
        pg._saveCacheDirty = false;
    }

    private static void TrimPageScratchIfLarge()
    {
        if (_pageScratch.Capacity > MaxRetainedPageScratchBytes)
        {
            _pageScratch = new ArrayBufferWriter<byte>(64 * 1024);
            _pageWriter?.Dispose();
            _pageWriter = null;
        }
        else
        {
            _pageScratch.Clear();
        }
    }

    private static JsonWriterOptions SaveWriterOptions() => new()
    {
        Indented = Opts.WriteIndented,
        Encoder = Opts.Encoder
    };

    /// <summary>Serialises the whole library straight to pooled UTF-8 chunks, byte-identical
    /// to <c>JsonSerializer.Serialize(lib, Opts)</c> written as UTF-8 without BOM.
    /// Uses cached per-page UTF-8 bytes when an active page is registered and nothing is
    /// uncertain; otherwise falls back to a full cold serialisation.</summary>
    internal static SaveBytes SerializeForSave(Library lib) => SerializeForSave(lib, forceFull: false);

    internal static SaveBytes SerializeForSave(Library lib, bool forceFull)
    {
        var writerOpts = SaveWriterOptions();
        var active = _activePage;
        bool canIncremental = !forceFull && !_forceFullNextSave && active != null &&
                              Opts.Converters.Count == 0 && !writerOpts.Indented && writerOpts.Encoder == null;
        if (canIncremental)
            return SerializeIncremental(lib, active!, writerOpts);
        return SerializeFull(lib, writerOpts);
    }

    private static SaveBytes SerializeIncremental(Library lib, NotePage activePage, JsonWriterOptions writerOpts)
    {
        bool sameLib = _cachedLib != null && _cachedLib.TryGetTarget(out var prevLib) && ReferenceEquals(prevLib, lib);
        if (!sameLib)
        {
            _cacheEpoch++;
            _cachedLib = new WeakReference<Library>(lib);
        }

        var buf = new SaveBytes();
        var ctx = new IncrementalSaveContext(buf, activePage, _cacheEpoch);
        _saveCtx = ctx;
        try
        {
            using var w = new Utf8JsonWriter(buf, writerOpts);
            JsonSerializer.Serialize(w, lib, IncrementalOpts);
            w.Flush();
            LastSaveUsedIncremental = true;
            LastSaveCachedPages = ctx.CachedHits;
            LastSaveRebuiltPages = ctx.RebuiltCount;
            _lastSaveInfo = new LastSaveIncrementalInfo(lib, buf.Length, buf.FirstChunkMemory(), ctx.RebuiltPages);
            return buf;
        }
        catch
        {
            _lastSaveInfo = null;
            buf.Release();
            throw;
        }
        finally
        {
            _saveCtx = null;
            TrimPageScratchIfLarge();
        }
    }

    private static SaveBytes SerializeFull(Library lib, JsonWriterOptions writerOpts)
    {
        var buf = new SaveBytes();
        try
        {
            using var w = new Utf8JsonWriter(buf, writerOpts);
            JsonSerializer.Serialize(w, lib, Opts);
            w.Flush();
            _forceFullNextSave = false;
            _cacheEpoch++;
            _cachedLib = new WeakReference<Library>(lib);
            _lastSaveInfo = null;
            LastSaveUsedIncremental = false;
            LastSaveCachedPages = 0;
            int total = 0;
            foreach (var nb in lib.Notebooks)
                if (nb?.Sections != null)
                    foreach (var sec in nb.Sections)
                        if (sec?.Pages != null) total += sec.Pages.Count;
            LastSaveRebuiltPages = total;
            return buf;
        }
        catch
        {
            _lastSaveInfo = null;
            buf.Release();
            throw;
        }
    }

    // ---- the write queue (round 2, item 7) -----------------------------------------
    // ORCHESTRATOR DEFAULT (accepted by the owner on 2026-10-19): ONE write in flight
    // plus the LATEST snapshot waiting, never a growing chain.
    //
    // The 10 s autosave cap (finding 10) means continuous work now queues a full
    // library write every ~10 s, and the old queue (a ContinueWith chain) kept every
    // one of them: a 58 MB library is a 116 MB string per queued write. Measured
    // headless (docs/CONCEPTS-REF 62.12): on a healthy local disk a write lands in
    // 0.1-0.6 s and the queue stays at 1-3, but the depth is bounded by nothing, and
    // it grows without limit whenever a write is slower than the saves that arrive -
    // library.json held open by a scanner or sync client (a failed write spends about
    // 1 s in its retries before it parks: 0.9 s of sleeps, measured 1.05-1.1 s for a
    // 58 MB library), a slow or networked drive.
    //
    // A snapshot that has not started writing is superseded by a newer one: the file
    // only ever needs to end up holding the LATEST state, and each snapshot is the
    // whole library, so skipping an intermediate loses nothing the latest does not
    // contain. Order is preserved (one writer, snapshots handed over latest-wins), so
    // an older snapshot can still never land after a newer one. Flush waits for the
    // writer to drain, pending snapshot included.
    private static readonly object _queueLock = new();
    private static SaveBytes? _pendingJson;
    private static int _writesInFlight;       // 1 while the writer is running (or about to), else 0

    /// <summary>How many snapshots were dropped because a newer one replaced them
    /// before they started writing (diagnostic; the harness reads it).</summary>
    public static int SupersededWrites { get; private set; }

    private static void EnqueueWrite(SaveBytes json)
    {
        TaskCompletionSource? done = null;
        SaveBytes? superseded = null;
        lock (_queueLock)
        {
            superseded = _pendingJson;
            if (_pendingJson != null) SupersededWrites++;
            _pendingJson = json;
            if (ReferenceEquals(superseded, _pendingJson)) superseded = null;
            if (_writesInFlight == 0)
            {
                // The in-flight signal (finding 10) is raised BEFORE the write is queued
                // and dropped when the writer has drained, so "a write is in flight" is
                // true for the whole of the time library.json can still be behind the model.
                _writesInFlight = 1;
                done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _lastWrite = done.Task;
            }
        }
        superseded?.Release();
        if (done == null) return;            // the running writer will pick the new snapshot up
        RaiseWriteInFlight(true);
        var tcs = done;
        Task.Run(() => WriterLoop(tcs));
    }

    private static void WriterLoop(TaskCompletionSource done)
    {
        bool released = false;
        try
        {
            while (true)
            {
                SaveBytes? json;
                lock (_queueLock)
                {
                    json = _pendingJson;
                    _pendingJson = null;
                    if (json == null) { _writesInFlight = 0; released = true; break; }
                }
                try { WriteAll(json); }
                catch (Exception ex)
                {
                    WriteError = $"{ex.GetType().Name}: {ex.Message}";
                    LogProblemOnce("library write", $"a library write threw out of the write path: {ex.GetType().Name}: {ex.Message}");
                }
                finally { json.Release(); }
            }
        }
        finally
        {
            // This writer owns the flag until it releases it above. If something outside the
            // loop threw, release it here, or no later save would ever start a writer. (Never
            // after the normal release: a NEW writer may already own the flag by then.)
            if (!released) lock (_queueLock) { _writesInFlight = 0; }
            done.TrySetResult();
            RaiseWriteInFlight(false);
        }
    }

    /// <summary>True from the moment a library save is queued until it has landed
    /// (or failed). Finding 10, orchestrator default 1: the window asks Windows to
    /// wait for the user's notes (ShutdownBlockReason) ONLY while this is true.</summary>
    public static bool WriteInFlight => Volatile.Read(ref _writesInFlight) > 0;

    /// <summary>Raised with true when the first queued write starts being owed and
    /// false when the last one is done. Raised on the thread that caused it (the
    /// UI thread for true, a worker for false); handlers must not assume either.</summary>
    public static event Action<bool>? WriteInFlightChanged;

    private static void RaiseWriteInFlight(bool on)
    {
        try { WriteInFlightChanged?.Invoke(on); } catch { }
    }

    // Which Library properties are SETTINGS rather than note content. Everything
    // the user can change from the Settings panel (and the toolbars that write
    // back into the library) belongs here; notes, folders, recents and calculator
    // state stay in library.json alone.
    private static readonly string[] SettingFields =
    {
        "DefaultBackground", "DefaultGrid", "DefaultGridSpacing", "DefaultPaper",
        "Theme", "ThemeSource", "Language", "DefaultFont", "DefaultFontSize",
        "DefaultTextColor", "PenDock", "DialScale",
        "DialDragEnabled", "DialHoldTime", "DialAnchor", "DialRelX", "DialRelY",
        "NotebookPanelW", "NotebookPanelH", "StartMaximised", "StartOnGallery",
        "AccentColor", "TouchMode", "Liquidness", "RecentColors", "CustomColors",
        "Palettes", "ColorUses",
        "LastEraserMode", "LastEraserStyle", "EraserSize", "GlowMode",
        "AccentFollow", "KeyPreset", "OledBlack", "AutosaveSeconds",
        "PenRepair", "PenRepairDots", "PenRepairBridge", "MotionBlur", "PenQuality",
        "ShowCommentPins", "HiddenTools", "KeyOverrides", "Pens",
        "AiProvider", "AiModel", "AiEndpoint",
        "PanelFontScale", "PanelFontOverrides",
        "MeasureSystem", "MeasureUnit", "MeasureFormat", "MeasurePrecision",
        "ShowStrokeLength", "ShowSelectionScale", "CustomPageColor",
        "WinX", "WinY", "WinW", "WinH", "WinMaximized"
    };

    /// <summary>New name -> the name that key had in a settings.json written
    /// before it was renamed. The mirror is keyed by REFLECTION NAME, so a rename
    /// silently orphans the stored value: the new name misses, the setting falls
    /// back to whatever library.json holds, and since the mirror exists precisely
    /// because library.json can be a stale snapshot, that is the case where the
    /// user's choice is lost. <see cref="Library.StartFullscreen"/>'s legacy
    /// property covers library.json; this covers the mirror.
    ///
    /// <para>Read-only compatibility: <see cref="PersistSettings"/> builds a fresh
    /// dictionary from the CURRENT names, so the old key is gone from the file
    /// after the first save either way.</para></summary>
    private static readonly Dictionary<string, string> RenamedSettings = new()
    {
        ["StartMaximised"] = "StartFullscreen",
    };

    private static IEnumerable<System.Reflection.PropertyInfo> SettingProps()
    {
        foreach (var n in SettingFields)
        {
            var p = typeof(Library).GetProperty(n);
            if (p != null && p.CanRead && p.CanWrite) yield return p;
        }
    }

    /// <summary>Mirrors the library's settings into settings.json. Called on every
    /// save AND the moment a setting changes, so a settings change is durable
    /// without waiting for — or depending on — the debounced 53 MB library write.
    /// Writes only when a value actually changed, so a 1.5s autosave does not turn
    /// into a second file write.</summary>
    public static void PersistSettings(Library lib)
    {
        try
        {
            // The mirror serialises the same doubles; one NaN here used to stop
            // the mirror (and, via Save, the library) silently.
            var fixes = new List<string>();
            RepairLibraryDoubles(lib, fixes);
            NoteRepairs(fixes, "on save");
            var cur = Settings.Settings;
            var next = new Dictionary<string, JsonElement>();
            bool changed = cur == null;
            foreach (var p in SettingProps())
            {
                var el = JsonSerializer.SerializeToElement(p.GetValue(lib), Opts);
                next[p.Name] = el;
                if (!changed && (!cur!.TryGetValue(p.Name, out var old) ||
                                 old.GetRawText() != el.GetRawText())) changed = true;
            }
            if (!changed) return;
            Settings.Settings = next;
            SyncUiHints(lib);
            SaveSettings();
        }
        catch (Exception ex)
        {
            LogProblemOnce("PersistSettings", $"settings mirror (PersistSettings) failed, settings.json was not updated: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Applies the mirrored settings onto a freshly loaded library, so a
    /// library.json written by another instance from ITS stale snapshot cannot
    /// revert a setting. On the first run after the mirror was introduced nothing
    /// is stored yet, and then the library SEEDS the mirror rather than the other
    /// way round — adding this can never wipe settings the user already had.</summary>
    public static void ApplySettings(Library lib)
    {
        try
        {
            var stored = Settings.Settings;
            if (stored == null) { PersistSettings(lib); return; }
            foreach (var p in SettingProps())
            {
                if (!stored.TryGetValue(p.Name, out var el) &&
                    !(RenamedSettings.TryGetValue(p.Name, out var was) &&
                      stored.TryGetValue(was, out el))) continue;
                // a hand-edited or older settings.json must never break startup
                try { p.SetValue(lib, JsonSerializer.Deserialize(el.GetRawText(), p.PropertyType, Opts)); }
                catch { }
            }
        }
        catch { }
    }

    // The early-paint hints are read before library.json has parsed at all, so
    // they are kept in step whenever the mirror is written.
    private static void SyncUiHints(Library lib)
    {
        var h = Settings.Ui ??= new UiHints();
        h.Theme = lib.Theme; h.OledBlack = lib.OledBlack; h.Accent = lib.AccentColor;
        h.WinX = lib.WinX; h.WinY = lib.WinY; h.WinW = lib.WinW; h.WinH = lib.WinH;
        h.WinMaximized = lib.WinMaximized; h.StartMaximised = lib.StartMaximised;
    }

    /// <summary>Blocks briefly until the last queued write hits disk — called
    /// on app close so a fire-and-forget save can't be lost.</summary>
    public static void Flush()
    {
        // 53 MB plus a rolling snapshot does not always finish in 4s, and a
        // close that gives up early loses every change since the last save.
        try { _lastWrite.Wait(15000); } catch { }
    }

    /// <summary>Non-null when a foreign writer (a second Quill instance, a sync
    /// client, another machine) changed library.json under us. Their version was
    /// archived next to it before we wrote ours.</summary>
    public static string? ConflictWarning { get; private set; }

    // Conflict copies are 70 MB each; two instances ping-ponging once produced
    // twenty of them. One archive per 5 minutes, then. 78.8: a further version of
    // theirs inside those 5 minutes used to be written over; now ours is parked
    // beside it instead (one file, whatever its number), so neither is lost.
    private static DateTime _lastConflictCopyUtc = DateTime.MinValue;

    /// <summary>How many saves were not written because library.json already holds exactly
    /// what they would have written (diagnostic; the harness reads it).</summary>
    public static int UnchangedWrites { get; private set; }

    /// <summary>78.8: library.json is not what this window read or last wrote. Asked right
    /// before the swap, because writing a large library takes long enough for a sync client
    /// to get in between. A size or a date that differs EITHER way counts: a sync client
    /// keeps the other machine's date, which can be the older one. A date that moved over
    /// the same bytes does not. Without the bytes to compare, two seconds of difference
    /// are taken for the same file, as they always were.</summary>
    private static bool ForeignVersionOnDisk()
    {
        if (_lastOwnWriteUtc == DateTime.MinValue) return false;
        var f = new FileInfo(FilePath);
        if (!f.Exists) return false;
        var moved = (f.LastWriteTimeUtc - _lastOwnWriteUtc).Duration();
        if (_lastOwnLength >= 0 && f.Length != _lastOwnLength) return true;
        if (moved == TimeSpan.Zero) return false;
        return _landed == null ? moved > TimeSpan.FromSeconds(2) : !IsLanded(ShaOfFile(FilePath));
    }

    /// <summary>78.8: a save with nothing new in it may be left out. Yes while library.json is
    /// the file this window read or wrote. When somebody else's version has taken its place,
    /// only if this window never wrote anything (then theirs loses nothing of ours) and theirs
    /// reads as a library. Otherwise the save goes on: it puts this window's work back, and
    /// <see cref="KeepForeignVersion"/> keeps theirs.</summary>
    private static bool LandedStillStands()
    {
        try
        {
            if (!File.Exists(FilePath)) return false;
            if (!ForeignVersionOnDisk()) return true;
            return _landed is { ByUs: false } && Read(FilePath, preserveCorrupt: false, noteRepairs: false).Kind == ReadKind.Ok;
        }
        catch { return false; }
    }

    // The last version of somebody else's this session kept, so that the retries of one save
    // do not copy it again.
    private static (string Path, byte[] Sha)? _lastConflict;

    // Conflict guard: if another writer (sync client, second machine, second instance)
    // touched library.json since our last save, preserve their version before overwriting
    // it (#52). The baseline is armed by Load: it used to stay DateTime.MinValue until our
    // FIRST write, so the first save of a session, exactly the one that clobbers whatever
    // the other instance wrote while we were loading, skipped the check entirely.
    //
    // 78.8: THROWS when theirs is not kept, because the copy cannot be made or it is too
    // soon for another: the caller then parks our save instead of writing over theirs.
    private static void KeepForeignVersion()
    {
        if (!ForeignVersionOnDisk()) return;
        byte[] theirs = ShaOfFile(FilePath);
        if (_lastConflict is { } last && last.Sha.AsSpan().SequenceEqual(theirs) && File.Exists(last.Path)) return;
        if ((DateTime.UtcNow - _lastConflictCopyUtc).Duration() <= TimeSpan.FromMinutes(5))
            throw new IOException("Another Quill, or a sync client, changed it again within five minutes. Theirs was left as it is.");
        var archive = Path.Combine(Dir, $"library.conflict-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.Copy(FilePath, archive);
        _lastConflictCopyUtc = DateTime.UtcNow;
        _lastConflict = (archive, theirs);
        ConflictWarning =
            "Another Quill instance (or a sync client) changed\n" +
            $"{FilePath}\nwhile this window had it open. Their version was archived as\n" +
            $"{Path.GetFileName(archive)}\nbefore this window's copy was written. " +
            "Close the other instance — Quill cannot merge whole-library writes.";
    }

    private static void WriteAll(SaveBytes json)
    {
        lock (_writeLock)
        {
            // 78.8: nothing new since library.json was read or last written, so nothing is
            // written: not 50 MB on every close, and not over a version another machine put
            // there while this one only looked. Decided on the bytes themselves, so no edit can be missed by
            // forgetting to say that something changed.
            byte[] sha = ShaOf(json);
            if (_writeError == null && !_parkedThisSession && IsLanded(sha) && LandedStillStands())
            {
                UnchangedWrites++;
                TrySnapshot(json);
                return;
            }
            WriteCore(json);
            // The baseline was re-armed by WriteCore, and only if the write landed: after a
            // failed write the file on disk is still the foreign one, and
            // adopting its timestamp would silence the guard next time round.
            // The FILE outcome (_writeError), not the combined WriteError: a failed
            // serialise on the UI thread says nothing about this write, and reading it
            // here would skip the baseline and raise a false "another program
            // changed the file" warning on the next good save.
            if (_writeError == null) _landed = (FilePath, sha, true);
        }
    }

    /// <summary>Non-null when the last library write could not reach
    /// library.json. The work was parked in <see cref="PendingPath"/> instead —
    /// nothing was lost, but the live file is now behind.</summary>
    public static string? WriteError
    {
        // A failed SERIALISE (nothing reached the worker) is reported through the
        // same property the status bar already polls, and - unlike a file-write
        // failure, which the next good write clears - it is only cleared by the
        // next save that serialises.
        get => _writeError ?? _serializeError;
        private set => _writeError = value;
    }
    private static string? _writeError;

    /// <summary>Where a save goes when library.json cannot be replaced. A single
    /// stable name, so a locked file cannot fill the disk with 70 MB copies.</summary>
    public static string PendingPath => Path.Combine(Dir, "library.pending.json");

    // Temp file + flush + atomic replace. The destination is NEVER opened for
    // writing, so a failure or a crash at any point leaves the previous file
    // exactly as it was. Throws if it could not complete.
    private static void WriteAtomic(string path, SaveBytes json)
    {
        var tmp = path + ".tmp";
        WriteTemp(tmp, json);
        PromoteTemp(tmp, path);
    }

    /// <summary>Small text files (settings.json, trash.json): same atomic UTF-8 (no BOM) write.</summary>
    private static void WriteAtomic(string path, string json)
    {
        using var bytes = SaveBytes.FromString(json);
        WriteAtomic(path, bytes);
    }

    /// <summary>Writes the UTF-8 payload (no BOM, matching the previous StreamWriter default)
    /// to a scratch file and forces it all the way to the platter. Nothing is promoted until
    /// this has returned, so a partially written temp can never become the live file.</summary>
    private static void WriteTemp(string tmp, SaveBytes json)
    {
        using var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, SaveBytes.ChunkSize);
        json.WriteTo(fs);
        fs.Flush(true);   // to the physical disk, not just the OS cache
    }

    /// <summary>Swaps a finished temp in. Always with a backup name: Win32
    /// ReplaceFile only guarantees that the replaced file keeps its own name on a
    /// late failure when one is supplied — with a null backup a failure at the
    /// wrong moment can leave the destination gone entirely.</summary>
    private static void PromoteTemp(string tmp, string path)
    {
        if (File.Exists(path))
            File.Replace(tmp, path, path + ".bak");
        else
            File.Move(tmp, path);
    }

    // Set only when THIS session parked a save as library.pending.json (finding 8).
    private static bool _parkedThisSession;

    /// <summary>Renames a library.pending.json this session did not park to
    /// library.pending-{stamp}.json (never over anything). Best effort: if it cannot
    /// be moved the new park goes ahead, because refusing to park would lose the
    /// save in hand.</summary>
    private static void SetAsideEarlierParkedCopy()
    {
        try
        {
            if (!File.Exists(PendingPath)) return;
            var aside = Path.Combine(Dir, $"library.pending-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            for (int i = 2; File.Exists(aside) && i < 100; i++)
                aside = Path.Combine(Dir, $"library.pending-{DateTime.Now:yyyyMMdd-HHmmss}-{i}.json");
            File.Move(PendingPath, aside);
        }
        catch { }
    }

    private static void WriteCore(SaveBytes json)
    {
        Exception? last = null;
        try { Directory.CreateDirectory(Dir); } catch (Exception ex) { last = ex; }

        // Serialise to disk ONCE. The retry loop used to call WriteAtomic, which
        // re-wrote the whole payload on every attempt — five full copies of a
        // 70 MB library per save while the file was locked, and another one to
        // park it. Only the promote can realistically fail, so only it is retried.
        var tmp = FilePath + ".tmp";
        bool haveTemp = false;
        try { WriteTemp(tmp, json); haveTemp = true; }
        catch (Exception ex) { last = ex; }

        // File.Replace legitimately fails when a sync client, antivirus or a
        // second instance momentarily holds library.json open, and that is
        // almost always over within a second — so retry briefly first.
        if (haveTemp)
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    KeepForeignVersion();
                    // 78.8: from OUR file and before the swap. Read off library.json afterwards,
                    // a version that somebody put there in between would pass for ours.
                    var mine = new FileInfo(tmp);
                    var (when, size) = (mine.LastWriteTimeUtc, mine.Length);
                    PromoteTemp(tmp, FilePath);
                    (_lastOwnWriteUtc, _lastOwnLength) = (when, size);
                    WriteError = null;
                    // The live library is current again, so a parked copy THIS SESSION
                    // made is obsolete. One parked by an EARLIER session is not ours to
                    // delete (finding 8): it was either surfaced to the user at load
                    // (and they chose), or it is older than library.json already.
                    if (_parkedThisSession)
                    {
                        foreach (var stale in new[] { PendingPath, PendingPath + ".bak", PendingPath + ".tmp" })
                            try { if (File.Exists(stale)) File.Delete(stale); } catch { }
                        _parkedThisSession = false;
                    }
                    TrySnapshot(json);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (attempt < 3) Thread.Sleep(150 * (attempt + 1));
                }
            }

        // Still failing. The old fallback here was File.WriteAllText(FilePath, …),
        // which OPENS THE LIVE LIBRARY FOR TRUNCATION — a crash or a second
        // failure part-way through that write destroys the notes. Never do that:
        // park the save under a distinct name and report the failure instead.
        // library.json keeps its last good content either way.
        // A parked copy from an EARLIER session that the user chose not to adopt
        // (finding 8) is not this session's to overwrite: Move(.., true) below and
        // File.Replace in WriteAtomic both would. Set it aside under its own name first.
        if (!_parkedThisSession) SetAsideEarlierParkedCopy();
        bool parked = false;
        try
        {
            // The temp is already written AND flushed, so parking it is a rename,
            // not another full-size write. MoveFileEx(REPLACE_EXISTING) swaps the
            // directory entry; it never opens the destination for truncation.
            if (haveTemp && File.Exists(tmp)) { File.Move(tmp, PendingPath, true); parked = true; }
        }
        catch (Exception ex) { last = ex; }
        if (!parked)
        {
            try { WriteAtomic(PendingPath, json); parked = true; }
            catch (Exception ex)
            {
                WriteError = $"Quill could not save to\n{FilePath}\nor to\n{PendingPath}\n\n{ex.Message}";
            }
        }
        if (parked)
        {
            _parkedThisSession = true;
            // At close the window is gone before ReportStorageProblems can speak, so
            // the record has to be in the log too (finding 8).
            LogProblemOnce("library parked", $"library save parked as {PendingPath}: library.json could not be replaced ({last?.GetType().Name}: {last?.Message})");
        }
        if (parked)
            WriteError = $"Quill could not update\n{FilePath}\n" +
                         "(another program has it open). Your work was saved to\n" +
                         $"{PendingPath}\ninstead — close the other program, or rename that " +
                         $"file to library.json to recover it.\n\n{last?.Message}";
        // don't leave a stale ".tmp" (containing note data) behind.
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        try { if (File.Exists(PendingPath + ".tmp")) File.Delete(PendingPath + ".tmp"); } catch { }

        TrySnapshot(json);
    }

    /// <summary>Folder of timestamped rolling backups, kept so a single bad save
    /// can never silently erase note history.</summary>
    public static string BackupDir => Path.Combine(Dir, "backups");

    // Keep periodic timestamped snapshots (throttled to one per 15 min, newest 12
    // retained). These are the safety net behind "library.json" + "library.json.bak".
    private static void TrySnapshot(SaveBytes json)
    {
        try
        {
            Directory.CreateDirectory(BackupDir);
            var existing = new DirectoryInfo(BackupDir)
                .GetFiles("library-*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            if (existing.Count > 0 &&
                DateTime.UtcNow - existing[0].LastWriteTimeUtc < TimeSpan.FromMinutes(15))
                return; // throttle: don't snapshot on every debounced save

            var name = $"library-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            // A snapshot is a RECOVERY file, so it must never be a half-written one
            // that still looks restorable: same temp + flush + rename. The temp is
            // deliberately named so the "library-*.json" scan above cannot see it.
            var snapTmp = Path.Combine(BackupDir, "snapshot.writing.tmp");
            WriteTemp(snapTmp, json);
            File.Move(snapTmp, Path.Combine(BackupDir, name), true);

            // keep the newest 12 snapshots (existing 11 + the new one)
            foreach (var old in existing.Skip(11))
            {
                try { old.Delete(); } catch { }
            }
        }
        catch { /* backups are best-effort; never disrupt a save */ }
    }

    private static Library Seed()
    {
        var lib = new Library();
        var nb = new Notebook { Name = "My Notebook" };
        var sec = new Section { Name = "Lecture 1" };
        sec.Pages.Add(new NotePage { Name = "Page 1", Background = "#FAF9F5" });
        nb.Sections.Add(sec);
        lib.Notebooks.Add(nb);
        return lib;
    }

    // =======================================================================
    // TRASH BIN (#trash)
    // A deleted notebook drags all of its strokes with it, and library.json is
    // already 53 MB and rewritten on every 1.5 s autosave — so the bin is a
    // SEPARATE document (trash.json, next to library.json) written only when
    // something is actually deleted, restored or purged. Retention lives on the
    // bin (TrashBin.RetentionDays, default 30) so it is trivial to change.
    // =======================================================================
    private static string TrashPath => Path.Combine(Dir, "trash.json");
    private static TrashBin? _trash;
    private static readonly object _trashLock = new();

    /// <summary>The lazily-loaded trash bin. Reads trash.json (then its ".bak")
    /// once; a missing or unreadable file yields an empty bin, never an error —
    /// losing the bin must never take the library down with it.</summary>
    public static TrashBin Trash => _trash ??= LoadTrash();

    private static TrashBin LoadTrash()
    {
        foreach (var p in new[] { TrashPath, TrashPath + ".bak" })
        {
            try
            {
                if (File.Exists(p))
                {
                    var bin = JsonSerializer.Deserialize<TrashBin>(File.ReadAllText(p), Opts);
                    if (bin != null) return bin;
                }
            }
            catch { /* try the backup, then fall through to an empty bin */ }
        }
        return new TrashBin();
    }

    // Crash-safe write of trash.json: temp file, atomic replace (rotating the
    // previous good copy into ".bak"), never an in-place overwrite. Gated on the
    // same save switch as the library so a failed library load can never cause a
    // trash write. Deletes are deliberate and infrequent, so this stays synchronous.
    /// <summary>The reason the last trash write failed, for the caller to show.</summary>
    public static string? TrashError { get; private set; }

    /// <summary>Persists the bin. Returns false if it could NOT reach the disk —
    /// callers must not commit a destructive change on a false.</summary>
    private static bool SaveTrash()
    {
        if (!_savingEnabled) { TrashError = "saving is not enabled yet"; return false; }
        if (_trash == null) { TrashError = "the trash bin is not loaded"; return false; }
        string json;
        try { json = JsonSerializer.Serialize(_trash, Opts); }
        catch (Exception ex) { TrashError = ex.Message; return false; }
        lock (_trashLock)
        {
            Exception? last = null;
            try { Directory.CreateDirectory(Dir); } catch (Exception ex) { last = ex; }
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    // temp + flush + atomic replace; trash.json is never opened
                    // for truncation, so a failure leaves the old bin intact.
                    WriteAtomic(TrashPath, json);
                    TrashError = null;
                    return true;
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (attempt < 2) Thread.Sleep(120 * (attempt + 1));
                }
            }
            // The old code fell back to File.WriteAllText(TrashPath, …) here,
            // truncating the live bin. Report the failure instead: the caller
            // aborts the delete, so nothing is lost.
            try { if (File.Exists(TrashPath + ".tmp")) File.Delete(TrashPath + ".tmp"); } catch { }
            TrashError = last?.Message ?? "the trash file could not be written";
            return false;
        }
    }

    /// <summary>Files an entry in the bin and makes sure it is ON DISK. Returns
    /// false (leaving the in-memory bin exactly as it was) if it could not be
    /// persisted, so the caller can abort rather than destroy the item.</summary>
    private static bool PushTrash(TrashEntry e)
    {
        var bin = Trash;
        List<TrashEntry> trimmed = new();
        lock (_trashLock)
        {
            bin.Items.Insert(0, e);                 // newest first
            // Hard cap so a bin left untended cannot grow without bound; oldest go first.
            while (bin.Items.Count > TrashBin.MaxItems)
            {
                trimmed.Add(bin.Items[bin.Items.Count - 1]);
                bin.Items.RemoveAt(bin.Items.Count - 1);
            }
        }
        if (SaveTrash()) return true;

        // roll the bin back so memory matches what is actually on disk
        lock (_trashLock)
        {
            bin.Items.Remove(e);
            for (int i = trimmed.Count - 1; i >= 0; i--) bin.Items.Add(trimmed[i]);
        }
        return false;
    }

    // A soft delete is only soft if the bin write actually lands. These used to
    // remove the item from the library FIRST and then push to the trash with a
    // SaveTrash that swallowed every error — so a locked or full disk turned a
    // "move to trash" into permanent destruction. The bin write now happens
    // first and the removal is committed only once it has reached the disk.

    /// <summary>Soft-deletes a notebook: files it in the bin with its original
    /// index so Restore can put it back, then removes it from the library.
    /// Returns false (leaving the notebook in place) if the bin write failed.</summary>
    public static bool DeleteNotebook(Library lib, Notebook nb)
    {
        int idx = lib.Notebooks.IndexOf(nb);
        if (idx < 0) return false;
        if (!PushTrash(new TrashEntry
        {
            Kind = TrashItemKind.Notebook,
            Name = nb.Name,
            OriginalIndex = idx,
            Notebook = nb
        })) return false;
        lib.Notebooks.RemoveAt(idx);
        InvalidatePages(nb.Sections.SelectMany(s => s.Pages));
        PruneRecents(lib);   // its pages are gone from the tree now
        Save(lib);
        // 4.2: every page under this notebook just left the live tree for
        // certain (it is still intact inside the trash entry above, for
        // Restore, but no longer reachable from the gallery) - reclaim their
        // cached thumbs/ PNGs now rather than leaving them for ever. If the
        // notebook is later restored, GetAsync just re-renders on next ask.
        ThumbnailCache.Forget(nb.Sections.SelectMany(s => s.Pages).Select(p => p.Id));
        return true;
    }

    /// <summary>Soft-deletes a section, remembering its parent notebook and index.
    /// Returns false (leaving the section in place) if the bin write failed.</summary>
    public static bool DeleteSection(Library lib, Notebook parent, Section sec)
    {
        int idx = parent.Sections.IndexOf(sec);
        if (idx < 0) return false;
        if (!PushTrash(new TrashEntry
        {
            Kind = TrashItemKind.Section,
            Name = sec.Name,
            ParentNotebookId = parent.Id,
            OriginalIndex = idx,
            Section = sec
        })) return false;
        parent.Sections.RemoveAt(idx);
        InvalidatePages(sec.Pages);
        PruneRecents(lib);
        Save(lib);
        // 4.2: same reasoning as DeleteNotebook - these pages are confirmed
        // gone from the live tree right now, not inferred from a page list
        // that could be stale.
        ThumbnailCache.Forget(sec.Pages.Select(p => p.Id));
        return true;
    }

    /// <summary>Soft-deletes a page, remembering its notebook, section and index.
    /// Returns false (leaving the page in place) if the bin write failed.</summary>
    public static bool DeletePage(Library lib, Notebook nb, Section sec, NotePage page)
    {
        int idx = sec.Pages.IndexOf(page);
        if (idx < 0) return false;
        if (!PushTrash(new TrashEntry
        {
            Kind = TrashItemKind.Page,
            Name = page.Name,
            ParentNotebookId = nb.Id,
            ParentSectionId = sec.Id,
            OriginalIndex = idx,
            Page = page
        })) return false;
        sec.Pages.RemoveAt(idx);
        InvalidatePage(page);
        PruneRecents(lib);
        Save(lib);
        // 4.2 ("thumbs/ keeps PNGs of deleted pages indefinitely"): this page
        // is confirmed gone from the live tree at this exact line - reclaim
        // its cached thumbnail now instead of leaving it in thumbs/ forever.
        ThumbnailCache.Forget(page.Id);
        return true;
    }

    /// <summary>Restores a bin entry to its original location. If the original
    /// parent is gone, it falls back to a sensible home (an existing container,
    /// or a freshly-made "Recovered" one) rather than dropping the item. Returns
    /// false if the entry is missing or already back in the tree.</summary>
    public static bool Restore(Library lib, Guid entryId)
    {
        if (!_savingEnabled) return false;   // nothing may be moved while writes are gated
        var bin = Trash;
        TrashEntry? e;
        lock (_trashLock) { e = bin.Items.FirstOrDefault(x => x.Id == entryId); }
        if (e == null) return false;

        bool ok = e.Kind switch
        {
            TrashItemKind.Notebook => RestoreNotebook(lib, e),
            TrashItemKind.Section  => RestoreSection(lib, e),
            TrashItemKind.Page     => RestorePage(lib, e),
            _ => false
        };
        if (ok)
        {
            // The mirror image of the delete ordering, and it was missing: while a
            // restore is in flight the item exists ONLY in the bin. Dropping the
            // bin entry and then firing a library save that is merely QUEUED — and
            // that can end up parked in library.pending.json — leaves the item in
            // neither file on the next launch. So commit the library write and
            // confirm it landed before forgetting the bin copy; if it did not, the
            // entry stays put and the worst case is a harmless duplicate.
            Save(lib);
            Flush();
            if (WriteError == null)
            {
                lock (_trashLock) { bin.Items.Remove(e); }
                SaveTrash();
            }
        }
        return ok;
    }

    private static bool RestoreNotebook(Library lib, TrashEntry e)
    {
        var nb = e.Notebook;
        if (nb == null) return false;
        if (lib.Notebooks.Any(n => n.Id == nb.Id)) return false;   // already present
        int idx = Math.Clamp(e.OriginalIndex, 0, lib.Notebooks.Count);
        InvalidatePages(nb.Sections.SelectMany(s => s.Pages));
        lib.Notebooks.Insert(idx, nb);
        return true;
    }

    private static bool RestoreSection(Library lib, TrashEntry e)
    {
        var sec = e.Section;
        if (sec == null) return false;
        var parent = lib.Notebooks.FirstOrDefault(n => n.Id == e.ParentNotebookId)
                     ?? EnsureRecoveryNotebook(lib);
        if (parent.Sections.Any(s => s.Id == sec.Id)) return false;
        int idx = Math.Clamp(e.OriginalIndex, 0, parent.Sections.Count);
        InvalidatePages(sec.Pages);
        parent.Sections.Insert(idx, sec);
        return true;
    }

    private static bool RestorePage(Library lib, TrashEntry e)
    {
        var page = e.Page;
        if (page == null) return false;
        // Prefer the exact original section; then the section by id anywhere it may
        // have moved to; finally a recovery home so the page is never lost.
        Section? sec = lib.Notebooks.FirstOrDefault(n => n.Id == e.ParentNotebookId)
                          ?.Sections.FirstOrDefault(s => s.Id == e.ParentSectionId)
                       ?? lib.Notebooks.SelectMany(n => n.Sections)
                             .FirstOrDefault(s => s.Id == e.ParentSectionId)
                       ?? EnsureRecoverySection(lib);
        if (sec.Pages.Any(p => p.Id == page.Id)) return false;
        int idx = Math.Clamp(e.OriginalIndex, 0, sec.Pages.Count);
        InvalidatePage(page);
        sec.Pages.Insert(idx, page);
        return true;
    }

    private static Notebook EnsureRecoveryNotebook(Library lib)
    {
        var nb = lib.Notebooks.FirstOrDefault();
        if (nb != null) return nb;
        nb = new Notebook { Name = "Recovered" };
        lib.Notebooks.Add(nb);
        return nb;
    }

    private static Section EnsureRecoverySection(Library lib)
    {
        var nb = EnsureRecoveryNotebook(lib);
        var sec = nb.Sections.FirstOrDefault();
        if (sec != null) return sec;
        sec = new Section { Name = "Recovered" };
        nb.Sections.Add(sec);
        return sec;
    }

    /// <summary>Permanently removes one bin entry. Returns true if it existed.</summary>
    public static bool Purge(Guid entryId)
    {
        bool removed;
        lock (_trashLock) { removed = Trash.Items.RemoveAll(x => x.Id == entryId) > 0; }
        if (removed) SaveTrash();
        return removed;
    }

    /// <summary>Empties the bin permanently.</summary>
    public static void PurgeAll()
    {
        lock (_trashLock)
        {
            if (Trash.Items.Count == 0) return;
            Trash.Items.Clear();
        }
        SaveTrash();
    }

    /// <summary>Age-based auto-purge (default 30 days, see TrashBin.RetentionDays).
    /// Deliberately gated on the save switch AND a clean load: after a failed or
    /// empty library load the gate is shut, so a parse failure can never silently
    /// empty the user's trash. Call after the window has adopted a real library.
    /// RetentionDays &lt;= 0 disables age purging (MaxItems still caps the bin).</summary>
    public static int AutoPurgeExpired()
    {
        if (!_savingEnabled || LoadFailed) return 0;
        var bin = Trash;
        int days = bin.RetentionDays;
        if (days <= 0) return 0;
        long cutoff = DateTime.UtcNow.AddDays(-days).Ticks;
        int removed;
        lock (_trashLock) { removed = bin.Items.RemoveAll(x => x.DeletedTicks < cutoff); }
        if (removed > 0) SaveTrash();
        return removed;
    }

    // =======================================================================
    // RECENTLY OPENED (#recents)
    // Small enough to ride inside Library.Recents (a few KB at the cap) and thus
    // persisted with the library's own crash-safe write. Newest first, deduped
    // by page id, capped at RecentPage.MaxRecents, and pruned of dead pages.
    // =======================================================================

    /// <summary>Records a page open at the top of the recents list, de-duplicating
    /// by page id and capping the length. Names are cached so the gallery row can
    /// render without walking the tree.</summary>
    public static void RecordRecent(Library lib, Notebook nb, Section sec, NotePage page)
    {
        var list = lib.Recents ??= new();
        list.RemoveAll(r => r.PageId == page.Id);   // dedupe: an old entry moves to the top
        list.Insert(0, new RecentPage
        {
            PageId = page.Id,
            SectionId = sec.Id,
            NotebookId = nb.Id,
            PageName = page.Name,
            NotebookName = nb.Name,
            OpenedTicks = DateTime.UtcNow.Ticks
        });
        while (list.Count > RecentPage.MaxRecents)
            list.RemoveAt(list.Count - 1);
        // persistence rides the caller's debounced save - a page flip must not
        // trigger a full multi-MB library write by itself
    }

    /// <summary>Drops recents whose page no longer exists anywhere in the library
    /// (deleted or purged). Returns how many were removed. Does not itself save —
    /// callers that mutate the tree (the Delete* methods) save right after; the
    /// load path prunes before saving is even enabled.</summary>
    public static int PruneRecents(Library lib)
    {
        var list = lib.Recents;
        if (list == null || list.Count == 0) return 0;
        var live = new HashSet<Guid>(
            lib.Notebooks.SelectMany(n => n.Sections).SelectMany(s => s.Pages).Select(p => p.Id));
        return list.RemoveAll(r => !live.Contains(r.PageId));
    }
}
