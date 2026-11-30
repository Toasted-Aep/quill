using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Quill.Services;

namespace Quill;

/// <summary>The WinRT wiring of the one-Quill-per-library rule (audit finding 9).
/// Every DECISION is in <see cref="SingleInstancePolicy"/> and is proven headless;
/// this class only asks Windows the questions and acts on the answers, and is
/// proven by the on-screen check (ag-reports/single-instance.md).
///
/// <para><b>Nothing here may write before the decision.</b> No folder, file,
/// setting or log is created by <see cref="ClaimOrHandOver"/>: it reads
/// settings.json (never rewrites it), asks AppInstance, and either returns true
/// (start the app as before) or exits through the caller without a window.</para></summary>
internal static class SingleInstance
{
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private const uint MB_OK = 0, MB_ICONWARNING = 0x30, MB_SETFOREGROUND = 0x10000;

    /// <summary>How long the second launch waits for the first to take the hand-over.
    /// Longer than a busy first instance needs, short enough that nobody stares at nothing.</summary>
    private const int RedirectTimeoutMs = 5000;

    private static AppInstance? _self;
    private static string? _ownKey;
    private static string? _startupWarning;

    /// <summary>The key this process holds, or null when it holds none (fail-open path).</summary>
    public static string? OwnKey => _ownKey;

    /// <summary>Returns and clears any fail-open warning captured before startup
    /// so the window can write it to <c>crash.log</c> once logging is ready.</summary>
    public static string? TakeStartupWarning() => Interlocked.Exchange(ref _startupWarning, null);

    /// <summary>The same folder identity the key is made from: used for the key and
    /// by the storage-folder picker.</summary>
    public static string NormaliseFolder(string folder) =>
        SingleInstancePolicy.NormaliseFolder(folder, FolderCanonicaliser.Canonicalise);

    private static SettingsParse ParseAppSettings(string text)
    {
        try
        {
            var s = System.Text.Json.JsonSerializer.Deserialize<LibraryStore.AppSettings>(text);
            if (s == null) return default;
            string? lang = null;
            if (s.Settings != null && s.Settings.TryGetValue("Language", out var el) &&
                el.ValueKind == System.Text.Json.JsonValueKind.String)
                lang = el.GetString();
            return new SettingsParse(true, s.DataFolder, lang);
        }
        catch { return default; }
    }

    /// <summary>Which library this launch would open, exactly as the app works it
    /// out (QUILL_DATA_FOLDER, then settings.json, then the default) but read-only.</summary>
    private static (FolderResolution Folder, string Normalised, string Key) IdentifyThisLaunch()
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return SingleInstancePolicy.Identify(
            Environment.GetEnvironmentVariable(SingleInstancePolicy.EnvVarName),
            Path.Combine(docs, "Quill"),
            Path.Combine(docs, "LectureInk"),
            SingleInstancePolicy.ReadFileReadOnly,
            // the app's own deserialiser, so a settings file is judged the way
            // LibraryStore.Settings judges it
            ParseAppSettings,
            FolderCanonicaliser.Canonicalise);
    }

    /// <summary>Returns true when this process is the first Quill on its library (or
    /// when identification or AppInstance registration threw) and should start the
    /// app; false when it has handed over (or refused) and must exit without
    /// creating a window.</summary>
    public static bool ClaimOrHandOver()
    {
        FolderResolution? resolved = null;
        return SingleInstancePolicy.ClaimOrHandOver(
            identifyKey: () =>
            {
                var id = IdentifyThisLaunch();
                resolved = id.Folder;
                return id.Key;
            },
            findOrRegister: key => AppInstance.FindOrRegisterForKey(key),
            isCurrent: owner => owner.IsCurrent,
            onClaimedAsFirst: (owner, key) =>
            {
                _self = owner;
                _ownKey = key;
                owner.Activated += OnRedirectedActivation;
            },
            isOwnerResponsive: OwnerResponsive,
            allowForeground: owner => AllowSetForegroundWindow(owner.ProcessId),
            redirectActivation: owner =>
            {
                var args = AppInstance.GetCurrent().GetActivatedEventArgs();
                return Task.Run(async () => await owner.RedirectActivationToAsync(args)).Wait(RedirectTimeoutMs);
            },
            refuseNotResponding: () => Refuse(resolved),
            onFailOpen: ex => _startupWarning = SingleInstancePolicy.FormatFailOpenMessage(ex));
    }

    private static bool? OwnerResponsive(AppInstance owner)
    {
        try
        {
            using var p = Process.GetProcessById((int)owner.ProcessId);
            var h = p.MainWindowHandle;
            if (h == IntPtr.Zero) return null;   // no window yet (loading veil's first moments): cannot tell
            return !IsHungAppWindow(h);
        }
        catch { return null; }
    }

    private static void Refuse(FolderResolution? resolved)
    {
        try
        {
            string? appLang = resolved is { Source: FolderSource.Environment } envRes
                ? SingleInstancePolicy.ResolveLanguageFromFolder(envRes.RawFolder, SingleInstancePolicy.ReadFileReadOnly, ParseAppSettings)
                : resolved?.Language;
            string msg = SingleInstancePolicy.GetNotRespondingMessage(appLang, CultureInfo.CurrentUICulture);
            MessageBoxW(IntPtr.Zero, msg, "Quill", MB_OK | MB_ICONWARNING | MB_SETFOREGROUND);
        }
        catch { }
    }

    private static void OnRedirectedActivation(object? sender, AppActivationArguments e)
    {
        // Runs on a thread-pool thread, possibly before the window exists (the
        // window is created by OnLaunched, which activates it anyway).
        (App.MainWindowInstance as MainWindow)?.HandleExternalActivation();
    }

    // ---- storage folder changed while Quill runs -------------------------------

    /// <summary>The picker asks before it writes anything: is this folder already
    /// open in another Quill window? Read-only. When the instance list cannot be
    /// read the answer is "no" (the same as before this feature).</summary>
    public static bool MaySwitchTo(string newFolder) =>
        SingleInstancePolicy.MaySwitchTo(
            () => SingleInstancePolicy.InstanceKey(NormaliseFolder(newFolder)),
            _ownKey,
            () => AppInstance.GetInstances().Where(i => !i.IsCurrent).Select(i => i.Key).ToList());

    /// <summary>After the folder really changed (LibraryStore.Dir is the truth): move
    /// this process's registration to the new library. If someone took the new key in
    /// the meantime the old key is put back; the window's data has already moved, so
    /// the only honest outcome is to keep holding something.</summary>
    public static void Rekey(string currentLibraryDir)
    {
        try
        {
            if (_ownKey == null) return;   // never registered: nothing to move
            string newKey = SingleInstancePolicy.InstanceKey(NormaliseFolder(currentLibraryDir));
            if (!SingleInstancePolicy.NeedsRekey(_ownKey, newKey)) return;
            string oldKey = _ownKey;
            AppInstance.GetCurrent().UnregisterKey();
            var inst = AppInstance.FindOrRegisterForKey(newKey);
            if (!inst.IsCurrent)
            {
                var back = AppInstance.FindOrRegisterForKey(oldKey);
                if (back.IsCurrent && !ReferenceEquals(back, _self)) { back.Activated += OnRedirectedActivation; _self = back; }
                return;
            }
            _ownKey = newKey;
            if (!ReferenceEquals(inst, _self)) { inst.Activated += OnRedirectedActivation; _self = inst; }
        }
        catch { }
    }

    // ---- closing ---------------------------------------------------------------

    /// <summary>Called at the END of the window's Closed handler, after every flush:
    /// only now may a new Quill claim the library.</summary>
    public static void ReleaseAfterClose()
    {
        try { AppInstance.GetCurrent().UnregisterKey(); } catch { }
        _ownKey = null;
    }

    /// <summary>Starts a fresh Quill (for a launch that arrived while this one was
    /// saving). The new process reads the same QUILL_DATA_FOLDER by inheritance.</summary>
    public static void Respawn()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (string.IsNullOrEmpty(path)) return;
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = false });
        }
        catch { }
    }
}
